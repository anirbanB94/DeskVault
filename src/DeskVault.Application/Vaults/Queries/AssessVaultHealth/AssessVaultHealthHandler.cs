using DeskVault.Application.Documents.Queries.ReconcileDocumentArtifacts;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Shared.Extensions;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;
using System.Collections.ObjectModel;
using System.Data.Common;
using System.Security;
using System.Security.Cryptography;

namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Coordinates the required read-only sources into one immutable vault-health assessment.
/// </summary>
/// <remarks>
/// The database, document-artifact, migration-lifecycle and restore-lifecycle
/// sources run sequentially in stable source-identifier order. The existing
/// document reconciliation handler remains the only document/artifact scanner
/// and is invoked in its explicit coordinated-assessment mode.
///
/// The handler requires an authenticated session at entry and verifies that
/// the same available session revision remains current before returning.
/// It does not acquire whole-vault maintenance admission, perform recovery,
/// repair artifacts, or claim an atomic snapshot across the database and filesystem.
/// </remarks>
public sealed class AssessVaultHealthHandler
{
    /// <summary>
    /// Defines the deterministic evaluation order, including the authoritative
    /// document-artifact reconciliation source.
    /// </summary>
    private static readonly ReadOnlyCollection<VaultHealthSourceId> OrderedSourceIds =
        Array.AsReadOnly<VaultHealthSourceId>(
        [
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceId.DocumentArtifactReconciliation,
            VaultHealthSourceId.MigrationLifecycle,
            VaultHealthSourceId.RestoreLifecycle
        ]);

    /// <summary>
    /// Stores the registered non-document health sources by their stable identity.
    /// Missing registrations are intentionally left absent for the aggregator to classify.
    /// </summary>
    private readonly ReadOnlyDictionary<VaultHealthSourceId, IVaultHealthCheckSource>
        _healthCheckSources;

    /// <summary>
    /// Invokes the authoritative #102 document-artifact reconciliation capability.
    /// </summary>
    private readonly ReconcileDocumentArtifactsHandler _reconciliationHandler;

    /// <summary>
    /// Reads the safe process-local startup observations without consuming them.
    /// </summary>
    private readonly IVaultStartupObservationReader _startupObservationReader;

    /// <summary>
    /// Supplies the authoritative application security-session revision.
    /// </summary>
    private readonly IApplicationSecuritySession _applicationSecuritySession;

    /// <summary>
    /// Records expected operational failures without exposing their details.
    /// </summary>
    private readonly ILogger<AssessVaultHealthHandler> _logger;

    /// <summary>
    /// Initializes the Application health-assessment orchestrator.
    /// </summary>
    /// <param name="healthCheckSources">
    /// The registered database, migration and restore health-check sources.
    /// A required source may be absent; the aggregate assessment will then be incomplete.
    /// </param>
    /// <param name="reconciliationHandler">
    /// The existing authoritative document-artifact reconciliation handler.
    /// </param>
    /// <param name="startupObservationReader">
    /// The read-only process-local startup-observation reader.
    /// </param>
    /// <param name="applicationSecuritySession">
    /// The authoritative application security-session service.
    /// </param>
    /// <param name="logger">
    /// The logger used for safe operational-failure diagnostics.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a required dependency is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the source collection contains null, duplicate, or unsupported
    /// source registrations.
    /// </exception>
    public AssessVaultHealthHandler(
        IEnumerable<IVaultHealthCheckSource> healthCheckSources,
        ReconcileDocumentArtifactsHandler reconciliationHandler,
        IVaultStartupObservationReader startupObservationReader,
        IApplicationSecuritySession applicationSecuritySession,
        ILogger<AssessVaultHealthHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(healthCheckSources);
        ArgumentNullException.ThrowIfNull(reconciliationHandler);
        ArgumentNullException.ThrowIfNull(startupObservationReader);
        ArgumentNullException.ThrowIfNull(applicationSecuritySession);
        ArgumentNullException.ThrowIfNull(logger);

        var sourceMap =
            new Dictionary<VaultHealthSourceId, IVaultHealthCheckSource>();

        foreach (IVaultHealthCheckSource? source in healthCheckSources)
        {
            if (source is null)
            {
                throw new ArgumentException(
                    "Health-check source registrations cannot contain null entries.",
                    nameof(healthCheckSources));
            }

            VaultHealthSourceId sourceId =
                source.SourceId;

            if (sourceId is not (
                VaultHealthSourceId.DatabaseIntegrity or
                VaultHealthSourceId.MigrationLifecycle or
                VaultHealthSourceId.RestoreLifecycle))
            {
                throw new ArgumentException(
                    "Only the database, migration and restore source contracts may be registered through this collection.",
                    nameof(healthCheckSources));
            }

            if (!sourceMap.TryAdd(sourceId, source))
            {
                throw new ArgumentException(
                    "Each registered health-check source identity must be unique.",
                    nameof(healthCheckSources));
            }
        }

        _healthCheckSources =
            new ReadOnlyDictionary<VaultHealthSourceId, IVaultHealthCheckSource>(
                sourceMap);

        _reconciliationHandler = reconciliationHandler;
        _startupObservationReader = startupObservationReader;
        _applicationSecuritySession = applicationSecuritySession;
        _logger = logger;
    }

    /// <summary>
    /// Executes the required health sources and returns one immutable assessment.
    /// </summary>
    /// <param name="query">The health-assessment request.</param>
    /// <param name="cancellationToken">Cancels the assessment and every active source.</param>
    /// <returns>
    /// The deterministic aggregate assessment, including any available startup
    /// observations as a separate collection.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the query is null.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// Thrown when protected access is unavailable or the authenticated session
    /// revision changes before the assessment can be returned.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when the assessment or one of its required sources is cancelled.
    /// No partial assessment is returned.
    /// </exception>
    public Task<VaultHealthAssessment> HandleAsync(
        AssessVaultHealthQuery query,
        CancellationToken cancellationToken = default)
    {
        return HandleAsync(
            query,
            progress: null,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Executes the required health sources while reporting each actual
    /// assessment stage to an optional progress observer.
    /// </summary>
    /// <param name="query">The health-assessment request.</param>
    /// <param name="progress">The optional observer receiving safe stage notifications.</param>
    /// <param name="cancellationToken">Cancels the assessment and every active source.</param>
    /// <returns>
    /// The deterministic aggregate assessment, including any available startup
    /// observations as a separate collection.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the query is null.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// Thrown when protected access is unavailable or the authenticated session
    /// revision changes before the assessment can be returned.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when the assessment or one of its required sources is cancelled.
    /// No partial assessment is returned.
    /// </exception>
    public async Task<VaultHealthAssessment> HandleAsync(
        AssessVaultHealthQuery query,
        IProgress<VaultHealthProgress>? progress,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(query);

        cancellationToken.ThrowIfCancellationRequested();

        ApplicationSecuritySessionSnapshot initialSessionSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        if (!initialSessionSnapshot.IsProtectedAccessAvailable)
        {
            throw new UnauthorizedAccessException(
                "An authenticated vault session is required to assess vault health.");
        }

        var sourceResults =
            new List<VaultHealthSourceResult>(
                OrderedSourceIds.Count);

        // Keep all source activity sequential. The document scan is inserted
        // at its stable source identity rather than run as a separate parallel pass.
        foreach (VaultHealthSourceId sourceId in OrderedSourceIds)
        {
            cancellationToken.ThrowIfCancellationRequested();


            if (sourceId == VaultHealthSourceId.DocumentArtifactReconciliation)
            {
                ReportProgress(progress, sourceId);

                sourceResults.Add(
                    await AssessDocumentArtifactsAsync(
                        cancellationToken).ConfigureAwait(false));

                continue;
            }

            if (_healthCheckSources.TryGetValue(
                    sourceId,
                    out IVaultHealthCheckSource? source)
                && source is not null)
            {
                ReportProgress(progress, sourceId);

                sourceResults.Add(
                    await AssessRegisteredSourceAsync(
                        sourceId,
                        source,
                        cancellationToken).ConfigureAwait(false));
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        IReadOnlyList<VaultStartupObservation> startupObservations =
            _startupObservationReader.ReadAll() ?? throw new InvalidOperationException(
                "The startup-observation reader returned no collection.");

        cancellationToken.ThrowIfCancellationRequested();

        // All source checks and process-local startup observations have now been collected.
        // Synchronous aggregation is the final stage and does not support user cancellation.
        ReportProgress(
            progress,
            VaultHealthProgressStage.FinalizingAssessment,
            canCancel: false);

        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(
                sourceResults,
                startupObservations);

        cancellationToken.ThrowIfCancellationRequested();

        ApplicationSecuritySessionSnapshot finalSessionSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        if (!finalSessionSnapshot.IsProtectedAccessAvailable ||
            finalSessionSnapshot.Revision != initialSessionSnapshot.Revision)
        {
            throw new UnauthorizedAccessException(
                "The authenticated vault session changed during health assessment.");
        }

        return assessment;
    }

    /// <summary>
    /// Resolves and reports the progress stage for a registered source that is
    /// about to execute. Missing optional sources are never reported.
    /// </summary>
    /// <param name="progress">The optional stage-progress observer.</param>
    /// <param name="sourceId">The registered source whose execution is about to begin.</param>
    private void ReportProgress(
        IProgress<VaultHealthProgress>? progress,
        VaultHealthSourceId sourceId)
    {
        if (progress is null)
        {
            return;
        }

        VaultHealthProgressStage stage =
            sourceId switch
            {
                VaultHealthSourceId.DatabaseIntegrity =>
                    VaultHealthProgressStage.DatabaseIntegrity,

                VaultHealthSourceId.DocumentArtifactReconciliation =>
                    VaultHealthProgressStage.DocumentArtifactReconciliation,

                VaultHealthSourceId.MigrationLifecycle =>
                    VaultHealthProgressStage.MigrationLifecycle,

                VaultHealthSourceId.RestoreLifecycle =>
                    VaultHealthProgressStage.RestoreLifecycle,

                _ => throw new ArgumentOutOfRangeException(
                    nameof(sourceId),
                    sourceId,
                    "The health source does not have a progress-stage mapping.")
            };

        ReportProgress(
            progress,
            stage,
            canCancel: true);
    }

    /// <summary>
    /// Publishes a validated assessment stage without allowing a presentation
    /// observer failure to change the read-only health assessment outcome.
    /// </summary>
    /// <param name="progress">The optional stage-progress observer.</param>
    /// <param name="stage">The actual assessment stage being entered.</param>
    /// <param name="canCancel">Whether user-requested cancellation is supported during this stage.</param>
    private void ReportProgress(
        IProgress<VaultHealthProgress>? progress,
        VaultHealthProgressStage stage,
        bool canCancel)
    {
        if (progress is null)
        {
            return;
        }

        try
        {
            progress.Report(
                new VaultHealthProgress(
                    stage,
                    canCancel));
        }
        catch (Exception observerException)
        {
            // Presentation telemetry must never change assessment execution or authority.
            _logger.LogWarning(
                "Vault-health progress observer failed. FailureType={FailureType}.",
                observerException.GetType().Name);
        }
    }

    /// <summary>
    /// Invokes one registered non-document health source and validates its result.
    /// Expected operational failures become controlled incomplete results.
    /// </summary>
    /// <param name="sourceId">The expected identity of the registered source.</param>
    /// <param name="source">The source implementation to invoke.</param>
    /// <param name="cancellationToken">Cancels the source operation.</param>
    /// <returns>The source result or a controlled incomplete fallback.</returns>
    private async Task<VaultHealthSourceResult> AssessRegisteredSourceAsync(
        VaultHealthSourceId sourceId,
        IVaultHealthCheckSource source,
        CancellationToken cancellationToken)
    {
        VaultHealthSourceResult? sourceResult;

        try
        {
            sourceResult =
                await source.AssessAsync(
                    cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            IsExpectedOperationalFailure(exception))
        {
            LogExpectedSourceFailure(
                sourceId,
                exception);

            return CreateIncompleteRegisteredSourceResult(sourceId);
        }

        if (sourceResult is null)
        {
            throw new InvalidOperationException(
                "A health-check source returned a null result.");
        }

        if (sourceResult.SourceId != sourceId)
        {
            throw new InvalidOperationException(
                "A health-check source returned a result for a different source identity.");
        }

        return sourceResult;
    }

    /// <summary>
    /// Invokes the authoritative document reconciliation handler in coordinated
    /// assessment mode and maps its findings to controlled health diagnostics.
    /// </summary>
    /// <param name="cancellationToken">Cancels reconciliation and lease acquisition.</param>
    /// <returns>The document-artifact source result.</returns>
    private async Task<VaultHealthSourceResult> AssessDocumentArtifactsAsync(
        CancellationToken cancellationToken)
    {
        ReconcileDocumentArtifactsResult? reconciliationResult;

        try
        {
            reconciliationResult =
                await _reconciliationHandler.HandleAsync(
                    new ReconcileDocumentArtifactsQuery(
                        UseDocumentArtifactCoordination: true),
                    cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            IsExpectedOperationalFailure(exception))
        {
            LogExpectedSourceFailure(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                exception);

            return new VaultHealthSourceResult(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthSourceCompletion.Incomplete,
                []);
        }

        if (reconciliationResult is null ||
            reconciliationResult.Findings is null)
        {
            throw new InvalidOperationException(
                "Document reconciliation returned an invalid result contract.");
        }

        var mappedFindings =
            new List<VaultHealthFinding>(
                reconciliationResult.Findings.Count);

        foreach (DocumentArtifactReconciliationResult? reconciliationFinding
            in reconciliationResult.Findings)
        {
            if (reconciliationFinding is null)
            {
                throw new InvalidOperationException(
                    "Document reconciliation returned a null finding.");
            }

            VaultHealthFinding? mappedFinding =
                MapDocumentArtifactFinding(reconciliationFinding);

            if (mappedFinding is not null)
            {
                mappedFindings.Add(mappedFinding);
            }
        }

        return new VaultHealthSourceResult(
            VaultHealthSourceId.DocumentArtifactReconciliation,
            reconciliationResult.IsComplete
                ? VaultHealthSourceCompletion.Completed
                : VaultHealthSourceCompletion.Incomplete,
            mappedFindings);
    }

    /// <summary>
    /// Maps one reconciliation status to its stable health diagnostic.
    /// No path, document identifier or reconciliation description is retained.
    /// </summary>
    /// <param name="reconciliationFinding">The authoritative reconciliation finding.</param>
    /// <returns>
    /// The controlled health finding, or null when the artifact matched successfully.
    /// </returns>
    private static VaultHealthFinding? MapDocumentArtifactFinding(
        DocumentArtifactReconciliationResult reconciliationFinding)
    {
        return reconciliationFinding.Status switch
        {
            DocumentArtifactReconciliationStatus.Matched =>
                null,

            DocumentArtifactReconciliationStatus.MissingArtifact =>
                CreateVerifiedDocumentArtifactFinding(
                    VaultHealthDiagnosticCode.DocumentArtifactMissing,
                    VaultHealthPresentationId.DocumentArtifactMissing),

            DocumentArtifactReconciliationStatus.OrphanedArtifact
                when reconciliationFinding.DocumentId.HasValue =>
                CreateVerifiedDocumentArtifactFinding(
                    VaultHealthDiagnosticCode.DocumentArtifactOrphaned,
                    VaultHealthPresentationId.DocumentArtifactOrphaned),

            DocumentArtifactReconciliationStatus.OrphanedArtifact =>
                new VaultHealthFinding(
                    VaultHealthSourceId.DocumentArtifactReconciliation,
                    VaultHealthFindingCategory.DocumentArtifactConsistency,
                    VaultHealthFindingSeverity.Informational,
                    VaultHealthEvidenceConfidence.Unverified,
                    VaultHealthDiagnosticCode.DocumentArtifactUnassociated,
                    VaultHealthPresentationId.DocumentArtifactUnassociated,
                    VaultHealthGuidanceId.PreserveUnverifiedArtifact,
                    VaultHealthRecommendedAction.SafeToContinue),

            DocumentArtifactReconciliationStatus.UnreadableArtifact =>
                CreateVerifiedDocumentArtifactFinding(
                    VaultHealthDiagnosticCode.DocumentArtifactUnreadable,
                    VaultHealthPresentationId.DocumentArtifactUnreadable),

            DocumentArtifactReconciliationStatus.PathMismatch =>
                CreateVerifiedDocumentArtifactFinding(
                    VaultHealthDiagnosticCode.DocumentArtifactPathMismatch,
                    VaultHealthPresentationId.DocumentArtifactPathMismatch),

            DocumentArtifactReconciliationStatus.ContentMismatch =>
                CreateVerifiedDocumentArtifactFinding(
                    VaultHealthDiagnosticCode.DocumentArtifactContentMismatch,
                    VaultHealthPresentationId.DocumentArtifactContentMismatch),

            _ => throw new ArgumentOutOfRangeException(
                nameof(reconciliationFinding),
                reconciliationFinding.Status,
                "The reconciliation status is not supported by the health contract.")
        };
    }

    /// <summary>
    /// Creates a verified document-artifact warning using the controlled
    /// diagnostic and presentation identifiers supplied by the mapping.
    /// </summary>
    /// <param name="diagnosticCode">The stable document-artifact diagnostic.</param>
    /// <param name="presentationId">The approved presentation identifier.</param>
    /// <returns>A verified warning requiring the user to review the document artifact.</returns>
    private static VaultHealthFinding CreateVerifiedDocumentArtifactFinding(
        VaultHealthDiagnosticCode diagnosticCode,
        VaultHealthPresentationId presentationId)
    {
        return new VaultHealthFinding(
            VaultHealthSourceId.DocumentArtifactReconciliation,
            VaultHealthFindingCategory.DocumentArtifactConsistency,
            VaultHealthFindingSeverity.Warning,
            VaultHealthEvidenceConfidence.Verified,
            diagnosticCode,
            presentationId,
            VaultHealthGuidanceId.ReviewDocumentArtifact,
            VaultHealthRecommendedAction.ContinueWithCaution);
    }

    /// <summary>
    /// Creates a controlled incomplete result for a registered source that
    /// failed with an expected operational exception.
    /// </summary>
    /// <param name="sourceId">The source whose evidence was unavailable.</param>
    /// <returns>An incomplete source result with an unverified diagnostic.</returns>
    private static VaultHealthSourceResult CreateIncompleteRegisteredSourceResult(
        VaultHealthSourceId sourceId)
    {
        VaultHealthFinding unavailableFinding =
            sourceId switch
            {
                VaultHealthSourceId.DatabaseIntegrity =>
                    new VaultHealthFinding(
                        sourceId,
                        VaultHealthFindingCategory.DatabaseIntegrity,
                        VaultHealthFindingSeverity.Informational,
                        VaultHealthEvidenceConfidence.Unverified,
                        VaultHealthDiagnosticCode.DatabaseIntegrityCheckIncomplete,
                        VaultHealthPresentationId.DatabaseEvidenceUnavailable,
                        VaultHealthGuidanceId.RetryDatabaseAssessment,
                        VaultHealthRecommendedAction.SafeToContinue),

                VaultHealthSourceId.MigrationLifecycle =>
                    new VaultHealthFinding(
                        sourceId,
                        VaultHealthFindingCategory.MigrationLifecycle,
                        VaultHealthFindingSeverity.Informational,
                        VaultHealthEvidenceConfidence.Unverified,
                        VaultHealthDiagnosticCode.MigrationArtifactAmbiguous,
                        VaultHealthPresentationId.AmbiguousMigrationArtifact,
                        VaultHealthGuidanceId.InvestigateMigrationState,
                        VaultHealthRecommendedAction.SafeToContinue),

                VaultHealthSourceId.RestoreLifecycle =>
                    new VaultHealthFinding(
                        sourceId,
                        VaultHealthFindingCategory.RestoreLifecycle,
                        VaultHealthFindingSeverity.Informational,
                        VaultHealthEvidenceConfidence.Unverified,
                        VaultHealthDiagnosticCode.RestoreLifecycleEvidenceUnavailable,
                        VaultHealthPresentationId.RestoreLifecycleEvidenceUnavailable,
                        VaultHealthGuidanceId.InvestigateRestoreState,
                        VaultHealthRecommendedAction.SafeToContinue),

                _ => throw new ArgumentOutOfRangeException(
                    nameof(sourceId),
                    sourceId,
                    "The source identity does not have a registered-source fallback.")
            };

        return new VaultHealthSourceResult(
            sourceId,
            VaultHealthSourceCompletion.Incomplete,
            [unavailableFinding]);
    }

    /// <summary>
    /// Logs an expected operational failure using only a controlled operation code,
    /// a source-controlled message and the exception type.
    /// </summary>
    /// <param name="sourceId">The source that could not complete.</param>
    /// <param name="exception">The operational exception; its message is not logged.</param>
    private void LogExpectedSourceFailure(
        VaultHealthSourceId sourceId,
        Exception exception)
    {
        _logger.LogSafeFailure(
            LogLevel.Warning,
            DiagnosticOperationCodes.VaultHealthAssessmentSourceFailure,
            GetSafeFailureMessage(sourceId),
            exception);
    }

    /// <summary>
    /// Selects a source-controlled failure message that contains no runtime data.
    /// </summary>
    /// <param name="sourceId">The stable identity of the affected source.</param>
    /// <returns>A safe, source-controlled diagnostic message.</returns>
    private static string GetSafeFailureMessage(
        VaultHealthSourceId sourceId)
    {
        return sourceId switch
        {
            VaultHealthSourceId.DatabaseIntegrity =>
                "Database-integrity health evidence could not be established.",

            VaultHealthSourceId.DocumentArtifactReconciliation =>
                "Document-artifact reconciliation could not complete reliably.",

            VaultHealthSourceId.MigrationLifecycle =>
                "Migration-lifecycle health evidence could not be established.",

            VaultHealthSourceId.RestoreLifecycle =>
                "Restore-lifecycle health evidence could not be established.",

            _ =>
                "A vault-health evidence source could not complete its assessment."
        };
    }

    /// <summary>
    /// Determines whether an exception represents an expected access,
    /// filesystem, cryptographic, provider or timeout failure.
    /// Cancellation and unexpected programming failures are excluded.
    /// </summary>
    /// <param name="exception">The exception raised by a source operation.</param>
    /// <returns>
    /// True when the failure can be represented as incomplete health evidence.
    /// </returns>
    private static bool IsExpectedOperationalFailure(
        Exception exception)
    {
        return exception is
            IOException or
            UnauthorizedAccessException or
            SecurityException or
            ArgumentException or
            NotSupportedException or
            CryptographicException or
            DbException or
            TimeoutException;
    }
}
