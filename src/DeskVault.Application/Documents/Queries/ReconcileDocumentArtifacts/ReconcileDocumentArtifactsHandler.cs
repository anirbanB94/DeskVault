using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Exceptions;
using DeskVault.Application.Interfaces;
using DeskVault.Domain.Documents;
using DeskVault.Shared.Extensions;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;
using System.Data.Common;
using System.Runtime.CompilerServices;
using System.Security;
using System.Security.Cryptography;

namespace DeskVault.Application.Documents.Queries.ReconcileDocumentArtifacts;

/// <summary>
/// Performs the authoritative read-only reconciliation of persisted document
/// records and encrypted document artifacts.
/// </summary>
/// <remarks>
/// The default query path preserves the established uncoordinated scan behavior.
/// Health assessment can explicitly opt into per-document coordination. In that
/// mode each metadata candidate is re-read after its lease is acquired, and each
/// enumerated artifact candidate is revalidated while its matching lease is held.
/// No vault-wide lock or repair operation is performed here.
/// </remarks>
public sealed class ReconcileDocumentArtifactsHandler
{
    /// <summary>
    /// Reads authoritative persisted document metadata, including post-lease revalidation.
    /// </summary>
    private readonly IDocumentRepository _repository;
    /// <summary>
    /// Checks encrypted artifact existence and enumerates stored document artifacts.
    /// </summary>
    private readonly IDocumentArtifactEnumerator _artifactEnumerator;
    /// <summary>
    /// Validates encrypted document content against its persisted content identity.
    /// </summary>
    private readonly IDocumentReader _documentReader;
    /// <summary>
    /// Validates canonical ownership of encrypted document artifact paths.
    /// </summary>
    private readonly IStorageService _storageService;
    /// <summary>
    /// Optionally coordinates document lifecycle access during health-specific scans.
    /// </summary>
    private readonly IDocumentArtifactCoordinator? _artifactCoordinator;
    /// <summary>
    /// Sets the maximum plaintext size permitted during document content validation.
    /// </summary>
    private readonly long _maximumPlaintextBytes;
    /// <summary>
    /// Records controlled diagnostics when reconciliation cannot establish reliable evidence.
    /// </summary>
    private readonly ILogger<ReconcileDocumentArtifactsHandler> _logger;

    /// <summary>
    /// Initializes the reconciliation handler with the authoritative metadata,
    /// artifact, content-validation, and optional coordination capabilities.
    /// </summary>
    /// <param name="repository">The repository of persisted document metadata.</param>
    /// <param name="artifactEnumerator">The capability for checking and enumerating encrypted artifacts.</param>
    /// <param name="documentReader">The capability for validating encrypted document content identity.</param>
    /// <param name="storageService">The capability for validating canonical artifact ownership.</param>
    /// <param name="processingOptions">The configured upper bound for plaintext validation.</param>
    /// <param name="logger">The logger used for controlled safe failure diagnostics.</param>
    /// <param name="artifactCoordinator">
    /// The existing per-document lifecycle coordinator. It is required only
    /// when a query explicitly opts into coordinated assessment.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a required dependency is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the configured plaintext validation limit is not positive.
    /// </exception>
    public ReconcileDocumentArtifactsHandler(
        IDocumentRepository repository,
        IDocumentArtifactEnumerator artifactEnumerator,
        IDocumentReader documentReader,
        IStorageService storageService,
        DocumentProcessingOptions processingOptions,
        ILogger<ReconcileDocumentArtifactsHandler> logger,
        IDocumentArtifactCoordinator? artifactCoordinator = null)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(artifactEnumerator);
        ArgumentNullException.ThrowIfNull(documentReader);
        ArgumentNullException.ThrowIfNull(storageService);
        ArgumentNullException.ThrowIfNull(processingOptions);
        ArgumentNullException.ThrowIfNull(logger);

        if (processingOptions.MaxDecryptedDocumentBytes <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(processingOptions),
                "Maximum decrypted document bytes must be greater than zero.");
        }

        _repository = repository;
        _artifactEnumerator = artifactEnumerator;
        _documentReader = documentReader;
        _storageService = storageService;
        _artifactCoordinator = artifactCoordinator;
        _maximumPlaintextBytes =
            processingOptions.MaxDecryptedDocumentBytes;
        _logger = logger;
    }

    /// <summary>
    /// Reconciles all persisted document records and enumerated encrypted artifacts.
    /// </summary>
    /// <param name="query">The reconciliation options.</param>
    /// <param name="cancellationToken">The token used to cancel enumeration and validation.</param>
    /// <returns>
    /// The findings and completion status established by the selected scan mode.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the query is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when coordinated assessment is requested without a registered
    /// document-artifact coordinator.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation is requested. Cancellation is never converted
    /// into an incomplete result.
    /// </exception>
    public async Task<ReconcileDocumentArtifactsResult> HandleAsync(
        ReconcileDocumentArtifactsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);
        cancellationToken.ThrowIfCancellationRequested();

        if (query.UseDocumentArtifactCoordination &&
            _artifactCoordinator is null)
        {
            throw new InvalidOperationException(
                "Coordinated reconciliation requires the document-artifact coordinator.");
        }

        // Preserve confirmed findings independently of whether the complete scan succeeds.
        var findings =
            new List<DocumentArtifactReconciliationResult>();

        // Any skipped candidate or inaccessible evidence makes the scan incomplete.
        // Findings already established remain available to the aggregate assessment.
        bool isComplete = true;

        try
        {
            await foreach (
                Document pagedDocument in EnumerateDocumentsInPagesAsync(
                    cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!query.UseDocumentArtifactCoordination)
                {
                    // Preserve the established behavior for every default caller.
                    await ReconcileDocumentAsync(
                        pagedDocument,
                        findings,
                        cancellationToken);

                    continue;
                }

                IAsyncDisposable? documentLease =
                    await TryAcquireDocumentArtifactLeaseAsync(
                        pagedDocument.Id,
                        cancellationToken);

                if (documentLease is null)
                {
                    // A candidate that could not be coordinated is not evidence
                    // that its artifact is missing or inconsistent.
                    isComplete = false;
                    continue;
                }

                try
                {
                    // Restrict the lease to this document's re-read and validation.
                    // Disposal occurs before the next document candidate is processed.
                    await using (documentLease)
                    {
                        cancellationToken.ThrowIfCancellationRequested();

                        // A page is only a discovery snapshot. Lifecycle operations
                        // may have changed or removed the record while lease acquisition
                        // was waiting, so all validation uses the authoritative record.
                        Document? currentDocument =
                            await _repository.GetByIdAsync(
                                pagedDocument.Id,
                                cancellationToken);

                        if (currentDocument is null)
                        {
                            continue;
                        }

                        await ReconcileDocumentAsync(
                            currentDocument,
                            findings,
                            cancellationToken);
                    }
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception)
                    when (query.UseDocumentArtifactCoordination &&
                          IsExpectedCoordinatedEvidenceFailure(exception))
                {
                    LogIncompleteCoordinatedEvidence(exception);
                    isComplete = false;
                }
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
            when (query.UseDocumentArtifactCoordination &&
                  IsExpectedCoordinatedEvidenceFailure(exception))
        {
            LogIncompleteCoordinatedEvidence(exception);
            isComplete = false;
        }

        try
        {
            await foreach (
                string artifactPath in _artifactEnumerator.EnumerateIncrementallyAsync(
                    cancellationToken))
            {
                cancellationToken.ThrowIfCancellationRequested();

                string normalizedArtifactPath;

                try
                {
                    normalizedArtifactPath =
                        Path.GetFullPath(artifactPath);
                }
                catch (Exception exception)
                    when (query.UseDocumentArtifactCoordination &&
                          IsExpectedArtifactAccessFailure(exception))
                {
                    _logger.LogSafeFailure(
                        LogLevel.Warning,
                        DiagnosticOperationCodes.DocumentArtifactPathNormalizationFailure,
                        LogMessages.DocumentArtifactValidationFailed,
                        exception,
                        failureCategory: exception is UnauthorizedAccessException
                            or SecurityException
                                ? DiagnosticFailureCategory.AccessDenied
                                : DiagnosticFailureCategory.InvalidData);

                    isComplete = false;
                    continue;
                }

                cancellationToken.ThrowIfCancellationRequested();

                Guid? documentId =
                    TryGetDocumentId(normalizedArtifactPath);

                if (query.UseDocumentArtifactCoordination &&
                    documentId.HasValue)
                {
                    IAsyncDisposable? artifactLease =
                        await TryAcquireDocumentArtifactLeaseAsync(
                            documentId.Value,
                            cancellationToken);

                    if (artifactLease is null)
                    {
                        isComplete = false;
                        continue;
                    }

                    try
                    {
                        // Serialize artifact ownership and existence revalidation with its lifecycle.
                        await using (artifactLease)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            // Reconciliation discovery can become stale while the
                            // lease is being acquired. Re-read metadata only after
                            // the candidate's lifecycle boundary is held.
                            Document? currentDocument =
                                await _repository.GetByIdAsync(
                                    documentId.Value,
                                    cancellationToken);

                            bool isOwnedArtifactPath;

                            try
                            {
                                // A parseable filename is not sufficient evidence of
                                // ownership. Verify its canonical path under the lease.
                                isOwnedArtifactPath =
                                    _storageService.IsOwnedArtifactPath(
                                        documentId.Value,
                                        normalizedArtifactPath);
                            }
                            catch (Exception exception)
                                when (IsExpectedArtifactAccessFailure(exception))
                            {
                                _logger.LogSafeFailure(
                                    LogLevel.Warning,
                                    DiagnosticOperationCodes.DocumentArtifactPathNormalizationFailure,
                                    LogMessages.DocumentArtifactValidationFailed,
                                    exception,
                                    failureCategory: exception is UnauthorizedAccessException
                                        or SecurityException
                                            ? DiagnosticFailureCategory.AccessDenied
                                            : DiagnosticFailureCategory.InvalidData);

                                isComplete = false;
                                continue;
                            }

                            if (!isOwnedArtifactPath)
                            {
                                // Ownership could not be established. Do not convert
                                // an arbitrary path into an orphan-cleanup observation.
                                isComplete = false;
                                continue;
                            }

                            bool isCurrentlyAssociated =
                                currentDocument is not null &&
                                IsExpectedArtifactPath(
                                    currentDocument,
                                    normalizedArtifactPath);

                            cancellationToken.ThrowIfCancellationRequested();

                            if (isCurrentlyAssociated)
                            {
                                // The candidate is currently represented by metadata.
                                continue;
                            }

                            bool artifactStillExists;

                            try
                            {
                                artifactStillExists =
                                    _artifactEnumerator.ExistsForDocument(
                                        documentId.Value);
                            }
                            catch (Exception exception)
                                when (IsExpectedArtifactAccessFailure(exception))
                            {
                                _logger.LogSafeFailure(
                                    LogLevel.Warning,
                                    DiagnosticOperationCodes.DocumentArtifactReadValidationFailure,
                                    LogMessages.DocumentArtifactValidationFailed,
                                    exception,
                                    failureCategory: exception is UnauthorizedAccessException
                                        or SecurityException
                                            ? DiagnosticFailureCategory.AccessDenied
                                            : null);

                                isComplete = false;
                                continue;
                            }

                            cancellationToken.ThrowIfCancellationRequested();

                            if (!artifactStillExists)
                            {
                                // The enumerated artifact disappeared before its
                                // coordinated revalidation; discard the stale candidate.
                                continue;
                            }

                            findings.Add(
                                new DocumentArtifactReconciliationResult(
                                    DocumentArtifactReconciliationStatus.OrphanedArtifact,
                                    documentId,
                                    normalizedArtifactPath,
                                    "The encrypted artifact has no corresponding persisted document record."));
                        }
                    }
                    catch (OperationCanceledException)
                    {
                        throw;
                    }
                    catch (Exception exception)
                        when (IsExpectedCoordinatedEvidenceFailure(exception))
                    {
                        LogIncompleteCoordinatedEvidence(exception);
                        isComplete = false;
                        continue;
                    }

                    continue;
                }

                if (documentId.HasValue)
                {
                    // Existing non-coordinated behavior remains unchanged.
                    Document? document =
                        await _repository.GetByIdAsync(
                            documentId.Value,
                            cancellationToken);

                    if (document is not null &&
                        IsExpectedArtifactPath(
                            document,
                            normalizedArtifactPath))
                    {
                        continue;
                    }
                }

                // An unassociated artifact has no document identifier on which
                // the established per-document lease can be acquired. Preserve
                // it as an observation; this handler never authorizes cleanup.
                findings.Add(
                    new DocumentArtifactReconciliationResult(
                        DocumentArtifactReconciliationStatus.OrphanedArtifact,
                        documentId,
                        normalizedArtifactPath,
                        "The encrypted artifact has no corresponding persisted document record."));
            }
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
            when (query.UseDocumentArtifactCoordination &&
                  IsExpectedCoordinatedEvidenceFailure(exception))
        {
            LogIncompleteCoordinatedEvidence(exception);
            isComplete = false;
        }

        cancellationToken.ThrowIfCancellationRequested();

        return new ReconcileDocumentArtifactsResult(
            findings)
        {
            IsComplete = isComplete
        };
    }

    /// <summary>
    /// Validates one authoritative document record and its expected encrypted artifact.
    /// </summary>
    /// <param name="document">The current document record to assess.</param>
    /// <param name="findings">The scan findings to which any result is appended.</param>
    /// <param name="cancellationToken">The token used to cancel content validation.</param>
    /// <returns>A task representing the asynchronous content-validation operation.</returns>
    private async Task ReconcileDocumentAsync(
        Document document,
        List<DocumentArtifactReconciliationResult> findings,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string expectedArtifactPath;

        try
        {
            expectedArtifactPath =
                Path.GetFullPath(
                    document.StoredFilePath);
        }
        catch (Exception exception)
            when (exception is ArgumentException
                or NotSupportedException
                or PathTooLongException
                or SecurityException)
        {
            _logger.LogSafeFailure(
                LogLevel.Warning,
                DiagnosticOperationCodes.DocumentArtifactPathNormalizationFailure,
                LogMessages.DocumentArtifactValidationFailed,
                exception,
                failureCategory: exception is SecurityException
                    ? DiagnosticFailureCategory.AccessDenied
                    : DiagnosticFailureCategory.InvalidData);

            findings.Add(
                new DocumentArtifactReconciliationResult(
                    DocumentArtifactReconciliationStatus.PathMismatch,
                    document.Id,
                    document.StoredFilePath,
                    "The persisted document record contains an artifact path that cannot be safely normalized or validated."));

            return;
        }

        bool isOwnedArtifactPath =
            _storageService.IsOwnedArtifactPath(
                document.Id,
                expectedArtifactPath);

        cancellationToken.ThrowIfCancellationRequested();

        if (!isOwnedArtifactPath)
        {
            findings.Add(
                new DocumentArtifactReconciliationResult(
                    DocumentArtifactReconciliationStatus.PathMismatch,
                    document.Id,
                    expectedArtifactPath,
                    "The persisted document record points to an artifact path that is not owned by the document."));

            return;
        }

        bool artifactExists;

        try
        {
            artifactExists =
                _artifactEnumerator.ExistsForDocument(
                    document.Id);
        }
        catch (Exception exception)
            when (IsExpectedArtifactAccessFailure(exception))
        {
            _logger.LogSafeFailure(
                LogLevel.Warning,
                DiagnosticOperationCodes.DocumentArtifactReadValidationFailure,
                LogMessages.DocumentArtifactValidationFailed,
                exception,
                failureCategory: exception is UnauthorizedAccessException
                    or SecurityException
                        ? DiagnosticFailureCategory.AccessDenied
                        : DiagnosticFailureCategory.InvalidData);

            findings.Add(
                new DocumentArtifactReconciliationResult(
                    DocumentArtifactReconciliationStatus.UnreadableArtifact,
                    document.Id,
                    expectedArtifactPath,
                    "The expected encrypted artifact could not be accessed to determine whether it is available for validation."));

            return;
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (!artifactExists)
        {
            findings.Add(
                new DocumentArtifactReconciliationResult(
                    DocumentArtifactReconciliationStatus.MissingArtifact,
                    document.Id,
                    expectedArtifactPath,
                    "The persisted document record has no corresponding encrypted artifact."));

            return;
        }

        try
        {
            await _documentReader.ValidateContentHashAsync(
                document.Id,
                document.Sha256Hash,
                _maximumPlaintextBytes,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            findings.Add(
                new DocumentArtifactReconciliationResult(
                    DocumentArtifactReconciliationStatus.Matched,
                    document.Id,
                    expectedArtifactPath,
                    "The persisted document record has a readable encrypted artifact whose decrypted content matches the persisted document content identity."));
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (DocumentContentIntegrityException)
        {
            findings.Add(
                new DocumentArtifactReconciliationResult(
                    DocumentArtifactReconciliationStatus.ContentMismatch,
                    document.Id,
                    expectedArtifactPath,
                    "The encrypted artifact is readable but its decrypted content does not match the persisted document content identity."));
        }
        catch (Exception exception)
            when (exception is IOException
                or UnauthorizedAccessException
                or SecurityException
                or InvalidDataException
                or CryptographicException
                or DocumentResourceLimitExceededException)
        {
            _logger.LogSafeFailure(
                LogLevel.Warning,
                DiagnosticOperationCodes.DocumentArtifactReadValidationFailure,
                LogMessages.DocumentArtifactValidationFailed,
                exception,
                failureCategory: exception is UnauthorizedAccessException
                    or SecurityException
                        ? DiagnosticFailureCategory.AccessDenied
                        : null);

            findings.Add(
                new DocumentArtifactReconciliationResult(
                    DocumentArtifactReconciliationStatus.UnreadableArtifact,
                    document.Id,
                    expectedArtifactPath,
                    "The encrypted artifact exists but could not be validated or read."));
        }
    }

    /// <summary>
    /// Acquires the existing per-document artifact lease without converting
    /// operational acquisition failures into artifact findings.
    /// </summary>
    /// <param name="documentId">The document whose lifecycle is being assessed.</param>
    /// <param name="cancellationToken">The token used while waiting for the lease.</param>
    /// <returns>
    /// The acquired lease, or null when the lease could not be acquired and
    /// the caller must mark the reconciliation result incomplete.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Thrown when the lease wait is cancelled.
    /// </exception>
    private async Task<IAsyncDisposable?> TryAcquireDocumentArtifactLeaseAsync(
        Guid documentId,
        CancellationToken cancellationToken)
    {
        IAsyncDisposable? lease;

        try
        {
            lease =
                await _artifactCoordinator!.AcquireAsync(
                    documentId,
                    cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // A cancelled wait is cancellation, never an incomplete result.
            throw;
        }
        catch (Exception exception)
            when (IsExpectedCoordinationFailure(exception))
        {
            _logger.LogSafeFailure(
                LogLevel.Warning,
                DiagnosticOperationCodes.DocumentArtifactCoordinationFailure,
                LogMessages.DocumentArtifactCoordinationFailed,
                exception,
                failureCategory: exception is UnauthorizedAccessException
                    or SecurityException
                        ? DiagnosticFailureCategory.AccessDenied
                        : null);

            return null;
        }

        if (lease is null)
        {
            throw new InvalidOperationException(
                "The document-artifact coordinator returned a null lease.");
        }

        return lease;
    }

    /// <summary>
    /// Enumerates document metadata in bounded, deterministic repository pages.
    /// </summary>
    /// <param name="cancellationToken">The token used to cancel repository enumeration.</param>
    /// <returns>An asynchronous sequence of page-discovered document snapshots.</returns>
    private async IAsyncEnumerable<Document> EnumerateDocumentsInPagesAsync(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        const int pageSize =
            IDocumentRepository.MaximumDocumentPageSize;

        DocumentPageCursor? cursor = null;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IReadOnlyList<Document> documents =
                await _repository.GetPageAsync(
                    cursor,
                    pageSize,
                    cancellationToken);

            if (documents.Count == 0)
            {
                yield break;
            }

            foreach (Document document in documents)
            {
                cancellationToken.ThrowIfCancellationRequested();
                yield return document;
            }

            Document lastDocument = documents[^1];

            cursor = new DocumentPageCursor(
                lastDocument.ImportedAt,
                lastDocument.Id);

            if (documents.Count < pageSize)
            {
                yield break;
            }
        }
    }

    /// <summary>
    /// Determines whether an enumerated artifact is the current canonical
    /// artifact represented by the supplied document record.
    /// </summary>
    /// <param name="document">The current persisted document record.</param>
    /// <param name="artifactPath">The normalized enumerated artifact path.</param>
    /// <returns>
    /// True only when the path is owned by the document and matches its
    /// normalized persisted artifact path.
    /// </returns>
    private bool IsExpectedArtifactPath(
        Document document,
        string artifactPath)
    {
        if (!_storageService.IsOwnedArtifactPath(
                document.Id,
                artifactPath))
        {
            return false;
        }

        try
        {
            string expectedArtifactPath =
                Path.GetFullPath(
                    document.StoredFilePath);

            return string.Equals(
                expectedArtifactPath,
                artifactPath,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception)
            when (exception is ArgumentException
                or NotSupportedException
                or PathTooLongException
                or SecurityException)
        {
            return false;
        }
    }

    /// <summary>
    /// Parses the document identifier encoded in an encrypted artifact filename.
    /// </summary>
    /// <param name="artifactPath">The normalized artifact path.</param>
    /// <returns>The parsed document identifier, or null when the name is unassociated.</returns>
    private static Guid? TryGetDocumentId(
        string artifactPath)
    {
        string fileName =
            Path.GetFileNameWithoutExtension(
                artifactPath);

        return Guid.TryParse(
            fileName,
            out Guid documentId)
            ? documentId
            : null;
    }

    /// <summary>
    /// Records an expected coordinated-scan failure without discarding findings
    /// already established by independent candidates.
    /// </summary>
    /// <param name="exception">
    /// The operational failure to report through controlled safe logging.
    /// </param>
    private void LogIncompleteCoordinatedEvidence(
        Exception exception)
    {
        _logger.LogSafeFailure(
            LogLevel.Warning,
            DiagnosticOperationCodes.DocumentArtifactReadValidationFailure,
            LogMessages.DocumentArtifactValidationFailed,
            exception,
            failureCategory: exception is UnauthorizedAccessException
                or SecurityException
                    ? DiagnosticFailureCategory.AccessDenied
                    : null);
    }

    /// <summary>
    /// Determines whether a coordinated metadata or artifact operation failed
    /// for an expected access, filesystem, database-provider, cryptographic,
    /// or timeout reason. Unexpected programming and contract failures remain
    /// visible to the caller.
    /// </summary>
    /// <param name="exception">The exception raised by a coordinated scan operation.</param>
    /// <returns>True when the scan can safely report incomplete evidence.</returns>
    private static bool IsExpectedCoordinatedEvidenceFailure(
        Exception exception)
    {
        return IsExpectedArtifactAccessFailure(exception)
            || exception is DbException
                or CryptographicException
                or TimeoutException;
    }
    /// <summary>
    /// Determines whether a coordination exception represents an expected
    /// operational inability to acquire a document lease.
    /// </summary>
    /// <param name="exception">The exception returned by the coordinator.</param>
    /// <returns>True for access, I/O, or invalid coordination-resource failures.</returns>
    private static bool IsExpectedCoordinationFailure(
        Exception exception)
    {
        return exception is IOException
            or UnauthorizedAccessException
            or SecurityException
            or ArgumentException
            or NotSupportedException
            or DbException
            or CryptographicException
            or TimeoutException;
    }

    /// <summary>
    /// Determines whether an expected filesystem access failure prevents
    /// reliable artifact existence or content validation.
    /// </summary>
    /// <param name="exception">The filesystem or access exception.</param>
    /// <returns>True when the artifact evidence cannot be established reliably.</returns>
    private static bool IsExpectedArtifactAccessFailure(
        Exception exception)
    {
        return exception is IOException
            or UnauthorizedAccessException
            or SecurityException
            or ArgumentException
            or NotSupportedException;
    }
}
