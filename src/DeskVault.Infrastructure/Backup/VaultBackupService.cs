using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Services;
using DeskVault.Shared.Extensions;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Creates, validates and publishes complete encrypted DeskVault backup sets.
/// </summary>
/// <remarks>
/// The service coordinates the existing database snapshot, document-artifact
/// snapshot and manifest factory capabilities. It owns the destination-side
/// staging lifecycle and tracks each file and directory it creates so cleanup
/// never recursively adopts or removes unknown destination contents.
///
/// A candidate remains inside a clearly named staging directory until every
/// declared component and the serialized manifest have passed validation.
/// Directory-backed publication uses a same-parent directory move. Package
/// publication uses the validated package writer and then removes only the
/// staging entries explicitly owned by this operation.
/// </remarks>
public sealed partial class VaultBackupService : IVaultBackupService, IVaultBackupPackageService
{
    private const string CompletedBackupDirectoryPrefix = "DeskVault-Backup-";

    private const string StagingDirectoryPrefix = ".DeskVault-Backup-";

    private const string ManifestFileName = "manifest.json";

    private readonly EncryptedSqliteDatabaseSnapshotService _databaseSnapshotService;
    private readonly EncryptedDocumentArtifactSnapshotService _documentArtifactSnapshotService;
    private readonly VaultBackupManifestFactory _manifestFactory;
    private readonly CanonicalVaultDirectoryResolver _vaultDirectoryResolver;
    private readonly ILogger<VaultBackupService> _logger;

    /// <summary>
    /// Initializes the vault backup service with its capture and validation
    /// dependencies.
    /// </summary>
    /// <param name="databaseSnapshotService">
    /// Creates a consistency-preserving encrypted SQLite snapshot.
    /// </param>
    /// <param name="documentArtifactSnapshotService">
    /// Captures the canonical encrypted artifacts represented by the
    /// database snapshot.
    /// </param>
    /// <param name="manifestFactory">
    /// Creates the validated manifest and owns the exact protected key
    /// artifact buffers until disposed.
    /// </param>
    /// <param name="vaultDirectoryResolver">
    /// Resolves the physical identity of the configured source vault.
    /// </param>
    /// <param name="logger">
    /// Writes safe operational diagnostics for backup outcomes.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a required dependency is null.
    /// </exception>
    public VaultBackupService(
        EncryptedSqliteDatabaseSnapshotService databaseSnapshotService,
        EncryptedDocumentArtifactSnapshotService documentArtifactSnapshotService,
        VaultBackupManifestFactory manifestFactory,
        CanonicalVaultDirectoryResolver vaultDirectoryResolver,
        ILogger<VaultBackupService> logger)
    {
        ArgumentNullException.ThrowIfNull(databaseSnapshotService);
        ArgumentNullException.ThrowIfNull(documentArtifactSnapshotService);
        ArgumentNullException.ThrowIfNull(manifestFactory);
        ArgumentNullException.ThrowIfNull(vaultDirectoryResolver);
        ArgumentNullException.ThrowIfNull(logger);

        _databaseSnapshotService = databaseSnapshotService;
        _documentArtifactSnapshotService =
            documentArtifactSnapshotService;
        _manifestFactory = manifestFactory;
        _vaultDirectoryResolver = vaultDirectoryResolver;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<CreateVaultBackupResult> CreateAsync(
        string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        return CreateWithIdAsync(
            destinationDirectory,
            Guid.NewGuid(),
            cancellationToken);
    }

    /// <summary>
    /// Creates a complete encrypted vault backup while reporting
    /// meaningful operation-stage progress.
    /// </summary>
    /// <param name="destinationDirectory">
    /// The existing parent directory under which a uniquely named
    /// completed backup directory will be published.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel backup creation at supported safe
    /// operation boundaries.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe backup-stage notifications.
    /// </param>
    /// <returns>
    /// The validated outcome of the backup operation.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents a completed backup from
    /// being published.
    /// </exception>
    public Task<CreateVaultBackupResult> CreateAsync(
        string destinationDirectory,
        CancellationToken cancellationToken,
        IProgress<VaultBackupProgress>? progress)
    {
        return CreateWithIdAsync(
            destinationDirectory,
            Guid.NewGuid(),
            cancellationToken,
            progress);
    }

    /// <summary>
    /// Creates and publishes a complete backup using the supplied stable identity.
    /// </summary>
    /// <param name="destinationDirectory">
    /// The existing parent directory under which the backup is published.
    /// </param>
    /// <param name="backupId">
    /// The identity used to derive both staging and completed backup directory names.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel backup creation at supported safe boundaries.
    /// </param>
    /// <returns>
    /// The validated outcome of the backup operation.
    /// </returns>
    public Task<CreateVaultBackupResult> CreateWithIdAsync(
        string destinationDirectory,
        Guid backupId,
        CancellationToken cancellationToken = default)
    {
        return CreateWithIdAsync(
            destinationDirectory,
            backupId,
            cancellationToken,
            progress: null);
    }

    /// <summary>
    /// Creates and publishes a complete backup using the supplied stable identity
    /// while reporting meaningful operation-stage progress.
    /// </summary>
    /// <param name="destinationDirectory">
    /// The existing parent directory under which the backup is published.
    /// </param>
    /// <param name="backupId">
    /// The identity used to derive both staging and completed backup directory names.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel backup creation at supported safe boundaries.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe backup-stage notifications.
    /// </param>
    /// <returns>
    /// The validated outcome of the backup operation.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the supplied backup identity is empty.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents a completed backup from being published.
    /// </exception>
    public async Task<CreateVaultBackupResult> CreateWithIdAsync(
        string destinationDirectory,
        Guid backupId,
        CancellationToken cancellationToken,
        IProgress<VaultBackupProgress>? progress)
    {
        VaultBackupOperationResult operationResult =
            await CreateBackupCoreAsync(
                destinationDirectory: destinationDirectory,
                packageFileName: null,
                backupId: backupId,
                publishAsPackage: false,
                progress: progress,
                cancellationToken: cancellationToken).ConfigureAwait(false);

        return operationResult.ToDirectoryResult();
    }

    /// <summary>
    /// Creates and publishes a versioned single-file package without
    /// reporting operation-stage progress.
    /// </summary>
    /// <param name="destinationFilePath">
    /// The selected destination path, including the .dvaultbackup filename.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel package creation at supported safe boundaries.
    /// </param>
    /// <returns>The validated outcome of the package operation.</returns>
    public Task<CreateVaultBackupPackageResult> CreatePackageAsync(
        string destinationFilePath,
        CancellationToken cancellationToken = default)
    {
        return CreatePackageAsync(
            destinationFilePath,
            cancellationToken,
            progress: null);
    }

    /// <summary>
    /// Creates and publishes a versioned single-file package while reporting
    /// safe operation-stage progress.
    /// </summary>
    /// <param name="destinationFilePath">
    /// The selected destination path, including the .dvaultbackup filename.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel package creation at supported safe boundaries.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe backup-stage notifications.
    /// </param>
    /// <returns>The validated outcome of the package operation.</returns>
    public async Task<CreateVaultBackupPackageResult> CreatePackageAsync(
        string destinationFilePath,
        CancellationToken cancellationToken,
        IProgress<VaultBackupProgress>? progress)
    {
        if (string.IsNullOrWhiteSpace(destinationFilePath))
        {
            _logger.LogWarning(
                LogMessages.VaultBackupDestinationRejected);

            return CreateVaultBackupPackageResult.UnsupportedDestination();
        }

        string normalizedDestinationFilePath;

        try
        {
            normalizedDestinationFilePath =
                Path.GetFullPath(destinationFilePath);
        }
        catch (Exception exception) when (
            exception is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            _logger.LogWarning(
                LogMessages.VaultBackupDestinationRejected);

            return CreateVaultBackupPackageResult.UnsupportedDestination();
        }

        string? destinationDirectory =
            Path.GetDirectoryName(
                normalizedDestinationFilePath);

        string packageFileName =
            Path.GetFileName(
                normalizedDestinationFilePath);

        // The Application boundary supplies a selected file path, not a folder.
        // Reject missing parent/name values and every extension except the
        // explicitly supported encrypted package extension before staging begins.
        if (string.IsNullOrWhiteSpace(destinationDirectory) ||
            string.IsNullOrWhiteSpace(packageFileName) ||
            !string.Equals(
                Path.GetExtension(packageFileName),
                VaultBackupPackageFormat.PackageFileExtension,
                StringComparison.OrdinalIgnoreCase))
        {
            _logger.LogWarning(
                LogMessages.VaultBackupDestinationRejected);

            return CreateVaultBackupPackageResult.UnsupportedDestination();
        }

        VaultBackupOperationResult operationResult =
            await CreateBackupCoreAsync(
                destinationDirectory: destinationDirectory,
                packageFileName: packageFileName,
                backupId: Guid.NewGuid(),
                publishAsPackage: true,
                progress: progress,
                cancellationToken: cancellationToken).ConfigureAwait(false);

        return operationResult.ToPackageResult();
    }
    /// <summary>
    /// Executes the shared vault-capture and staging pipeline and selects
    /// either directory publication or versioned package publication.
    /// </summary>
    /// <param name="destinationDirectory">
    /// The validated existing parent directory for package or directory publication.
    /// </param>
    /// <param name="packageFileName">
    /// The caller-selected .dvaultbackup filename, or null for directory publication.
    /// </param>
    /// <param name="backupId">The identity assigned to the backup operation.</param>
    /// <param name="publishAsPackage">Whether to publish a single-file package.</param>
    /// <param name="progress">The optional safe operation-progress observer.</param>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>The shared operation outcome mapped by the public service wrappers.</returns>
    private async Task<VaultBackupOperationResult> CreateBackupCoreAsync(
        string destinationDirectory,
        string? packageFileName,
        Guid backupId,
        bool publishAsPackage,
        IProgress<VaultBackupProgress>? progress,
        CancellationToken cancellationToken)
    {
        if (backupId == Guid.Empty)
        {
            throw new ArgumentException(
                "A backup requires a non-empty caller-supplied identity.",
                nameof(backupId));
        }

        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            _logger.LogWarning(
                LogMessages.VaultBackupDestinationRejected);

            return VaultBackupOperationResult.UnsupportedDestination();
        }

        if (cancellationToken.IsCancellationRequested)
        {
            _logger.LogInformation(
                LogMessages.VaultBackupCancelled);

            return VaultBackupOperationResult.Cancelled();
        }

        _logger.LogInformation(
            LogMessages.VaultBackupStarted);

        // Resolve the source vault separately so a missing or invalid source
        // is not incorrectly reported as an unsupported destination.
        string canonicalVaultRoot;

        try
        {
            canonicalVaultRoot =
                _vaultDirectoryResolver.Resolve();
        }
        catch (Exception exception) when (
            IsExpectedPathFailure(exception))
        {
            if (exception is UnauthorizedAccessException or SecurityException)
            {
                return CreateIoOrSecurityFailureResult(
                    exception,
                    "source-vault.resolve");
            }

            return CreateInvalidSourceStateResult(
                exception);
        }

        if (!TryResolveDestinationDirectory(
                destinationDirectory,
                canonicalVaultRoot,
                out string resolvedDestinationDirectory,
                out Exception? destinationResolutionFailure))
        {
            if (destinationResolutionFailure is not null)
            {
                return CreateIoOrSecurityFailureResult(
                    destinationResolutionFailure,
                    "destination.resolve");
            }

            _logger.LogWarning(
                LogMessages.VaultBackupDestinationRejected);

            return VaultBackupOperationResult.UnsupportedDestination();
        }

        // The caller reserves and persists this identity before any
        // backup staging or publication filesystem entries are created.

        DateTimeOffset createdAtUtc =
            DateTimeOffset.UtcNow;

        if (publishAsPackage &&
            string.IsNullOrWhiteSpace(packageFileName))
        {
            throw new InvalidOperationException(
                "A package publication requires a selected package filename.");
        }

        string publishedBackupPath =
            publishAsPackage
                ? Path.Combine(
                    resolvedDestinationDirectory,
                    packageFileName!)
                : Path.Combine(
                    resolvedDestinationDirectory,
                    $"{CompletedBackupDirectoryPrefix}{backupId:N}");

        string stagingDirectory =
            Path.Combine(
                resolvedDestinationDirectory,
                $"{StagingDirectoryPrefix}{backupId:N}.staging");

        List<string> ownedFiles = [];
        List<string> ownedDirectories = new(capacity: 4);
        bool ownsStagingDirectory = false;
        string backupStage = "backup.operation.initialize";

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            VaultOperationProgressReporter.ReportSafely(
                progress,
                new VaultBackupProgress(
                    VaultBackupProgressStage.Preparing,
                    canCancel: true),
                _logger,
                operationName: "Vault backup",
                stageName: nameof(VaultBackupProgressStage.Preparing));

            backupStage = "destination.check-generated-names";
            EnsureDestinationNamesAreAvailable(
                stagingDirectory,
                publishedBackupPath);

            // Each directory is recorded only after CreateDirectoryW
            // exclusively creates it. Pre-existing entries are never adopted.
            backupStage = "staging.create-root";
            CreateOwnedDirectory(
                stagingDirectory,
                ownedDirectories);

            ownsStagingDirectory = true;

            backupStage = "staging.validate-root";
            EnsureRegularDirectory(
                stagingDirectory,
                "The backup staging directory is not a supported directory.");

            VaultBackupStagingOwnershipRecord ownershipRecord =
                VaultBackupStagingOwnershipRecord.Create(
                    backupId,
                    createdAtUtc);

            // The durable ownership record must precede every component
            // directory and component file in the staging set.
            backupStage = "staging.write-ownership-record";
            await CreateStagingOwnershipRecordAsync(
                stagingDirectory,
                ownershipRecord,
                ownedFiles,
                cancellationToken).ConfigureAwait(false);
            string databaseDirectory =
                Path.Combine(
                    stagingDirectory,
                    "Database");

            string documentsDirectory =
                Path.Combine(
                    stagingDirectory,
                    "Documents");

            string securityDirectory =
                Path.Combine(
                    stagingDirectory,
                    "Security");

            backupStage = "staging.create-database-directory";
            CreateComponentDirectory(
                databaseDirectory,
                ownedDirectories);

            backupStage = "staging.create-documents-directory";
            CreateComponentDirectory(
                documentsDirectory,
                ownedDirectories);

            backupStage = "staging.create-security-directory";
            CreateComponentDirectory(
                securityDirectory,
                ownedDirectories);

            string snapshotDatabasePath =
                Path.Combine(
                    databaseDirectory,
                    "DeskVault.db");

            // The encrypted snapshot, not the live database file or a
            // directory scan, determines the required document identities.
            backupStage = "database.create-snapshot";

            VaultOperationProgressReporter.ReportSafely(
                progress,
                new VaultBackupProgress(
                    VaultBackupProgressStage.CapturingDatabase,
                    canCancel: true),
                _logger,
                operationName: "Vault backup",
                stageName: nameof(VaultBackupProgressStage.CapturingDatabase));

            IReadOnlyList<EncryptedSqliteDocumentSnapshot> snapshotDocuments =
                await _databaseSnapshotService.CreateSnapshotAsync(
                    snapshotDatabasePath,
                    cancellationToken).ConfigureAwait(false);

            // Keep the snapshot descriptors paired through artifact capture.
            // The manifest needs only the document identities because the
            // database component already contains the authoritative hashes.
            IReadOnlyList<Guid> snapshotDocumentIds =
                [.. snapshotDocuments.Select(document => document.DocumentId)];

            // The snapshot service owns and cleans partial output when it
            // throws. After success, track the snapshot and its possible
            // SQLite sidecars for this operation's eventual cleanup.
            ownedFiles.Add(snapshotDatabasePath);
            ownedFiles.Add($"{snapshotDatabasePath}-wal");
            ownedFiles.Add($"{snapshotDatabasePath}-shm");
            ownedFiles.Add($"{snapshotDatabasePath}-journal");

            VaultBackupStagingOwnershipRecord nextOwnershipRecord =
                ownershipRecord.WithDocumentInventory(
                    snapshotDocumentIds);

            // Persist the complete inventory before CaptureAsync can create
            // any document artifact in the staging directory.
            backupStage = "staging.update-ownership-inventory";
            await ReplaceStagingOwnershipRecordAsync(
                stagingDirectory,
                ownershipRecord,
                nextOwnershipRecord,
                ownedFiles,
                cancellationToken).ConfigureAwait(false);

            ownershipRecord = nextOwnershipRecord;

            cancellationToken.ThrowIfCancellationRequested();
            backupStage = "documents.capture-snapshots";

            VaultOperationProgressReporter.ReportSafely(
                progress,
                new VaultBackupProgress(
                    VaultBackupProgressStage.CapturingDocuments,
                    canCancel: true),
                _logger,
                operationName: "Vault backup",
                stageName: nameof(VaultBackupProgressStage.CapturingDocuments));

            IReadOnlyList<EncryptedDocumentArtifactSnapshot>
                documentArtifacts =
                    await _documentArtifactSnapshotService.CaptureAsync(
                        snapshotDocuments,
                        documentsDirectory,
                        progress,
                        cancellationToken).ConfigureAwait(false);

            // CaptureAsync cleans artifacts it created if it fails. Once it
            // succeeds, the returned snapshot inventory identifies the exact
            // document files owned by this backup operation.
            foreach (EncryptedDocumentArtifactSnapshot documentArtifact
                     in documentArtifacts)
            {
                ownedFiles.Add(
                    Path.Combine(
                        documentsDirectory,
                        $"{documentArtifact.DocumentId:N}.dvault"));
            }

            cancellationToken.ThrowIfCancellationRequested();

            backupStage = "manifest.create";
            using VaultBackupManifestSnapshot manifestSnapshot =
                await _manifestFactory.CreateAsync(
                    backupId,
                    createdAtUtc,
                    snapshotDatabasePath,
                    snapshotDocumentIds,
                    documentArtifacts,
                    cancellationToken).ConfigureAwait(false);

            if (manifestSnapshot.Manifest.BackupId != backupId)
            {
                throw new InvalidDataException(
                    "The generated backup manifest has an unexpected identity.");
            }

            // Key files retain their original protected bytes. The snapshot
            // owns and clears these buffers when the using scope ends.
            backupStage = "component.write-document-key";
            await WriteNewFileAsync(
                Path.Combine(
                    securityDirectory,
                    "master.key"),
                manifestSnapshot.ProtectedDocumentKeyArtifact,
                ownedFiles,
                cancellationToken).ConfigureAwait(false);

            backupStage = "component.write-database-key";
            await WriteNewFileAsync(
                Path.Combine(
                    securityDirectory,
                    "database.key"),
                manifestSnapshot.ProtectedDatabaseKeyArtifact,
                ownedFiles,
                cancellationToken).ConfigureAwait(false);

            // The manifest is written after all its declared components
            // have been captured, but it is not itself a logical component.
            backupStage = "manifest.write";
            await WriteNewFileAsync(
                Path.Combine(
                    stagingDirectory,
                    ManifestFileName),
                manifestSnapshot.SerializedManifest,
                ownedFiles,
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            // The final manifest is already durably written. Its exact
            // component inventory now supersedes the temporary ownership record.
            backupStage = "staging.retire-ownership-record";
            await RetireStagingOwnershipRecordAsync(
                stagingDirectory,
                ownershipRecord,
                ownedFiles,
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            backupStage = "staging.validate-complete-set";

            VaultOperationProgressReporter.ReportSafely(
                progress,
                new VaultBackupProgress(
                    VaultBackupProgressStage.ValidatingBackup,
                    canCancel: true),
                _logger,
                operationName: "Vault backup",
                stageName: nameof(VaultBackupProgressStage.ValidatingBackup));

            VaultBackupSet validatedBackupSet =
                await VaultBackupStagedSetValidator.ValidateSetAsync(
                    stagingDirectory,
                    manifestSnapshot.SerializedManifest,
                    cancellationToken).ConfigureAwait(false);

            if (validatedBackupSet.BackupId != backupId)
            {
                throw new InvalidDataException(
                    "The staged backup manifest identity does not match the backup operation.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Recheck the destination immediately before publication. The
            // staging and final directories remain siblings on the same volume.
            backupStage = "destination.revalidate-before-publication";
            if (!TryResolveDestinationDirectory(
                    destinationDirectory,
                    canonicalVaultRoot,
                    out string currentDestinationDirectory,
                    out Exception? currentDestinationResolutionFailure))
            {
                throw new IOException(
                    "The backup destination could not be revalidated during backup creation.",
                    currentDestinationResolutionFailure);
            }

            if (!string.Equals(
                    currentDestinationDirectory,
                    resolvedDestinationDirectory,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new IOException(
                    "The backup destination changed during backup creation.");
            }

            // The destination has been revalidated. Cancellation remains supported
            // until this final atomic publication boundary begins.
            cancellationToken.ThrowIfCancellationRequested();

            long? publishedPackageLength = null;

            if (publishAsPackage)
            {
                backupStage = "backup.publish-package";

                // The writer reports cancellable package writing after it emits
                // the encrypted descriptor and manifest.
                publishedPackageLength =
                    await VaultBackupPackageWriter.WriteAsync(
                        validatedBackupSet,
                        publishedBackupPath,
                        cancellationToken: cancellationToken,
                        packageWritingStarted: () =>
                            VaultOperationProgressReporter.ReportSafely(
                                progress,
                                new VaultBackupProgress(
                                    VaultBackupProgressStage.PublishingBackup,
                                    canCancel: true),
                                _logger,
                                operationName: "Vault backup",
                                stageName: nameof(VaultBackupProgressStage.PublishingBackup)),
                        publicationBoundaryStarting: () =>
                            VaultOperationProgressReporter.ReportSafely(
                                progress,
                                new VaultBackupProgress(
                                    VaultBackupProgressStage.PublishingBackup,
                                    canCancel: false),
                                _logger,
                                operationName: "Vault backup",
                                stageName: nameof(VaultBackupProgressStage.PublishingBackup)))
                        .ConfigureAwait(false);

                // Keep ownership of the staging directory. The existing finally
                // block removes only the tracked files and directories.
            }
            else
            {
                backupStage = "backup.publish-directory";

                VaultOperationProgressReporter.ReportSafely(
                    progress,
                    new VaultBackupProgress(
                        VaultBackupProgressStage.PublishingBackup,
                        canCancel: false),
                    _logger,
                    operationName: "Vault backup",
                    stageName: nameof(VaultBackupProgressStage.PublishingBackup));

                // Preserve the existing no-overwrite directory publication path.
                Directory.Move(
                    stagingDirectory,
                    publishedBackupPath);

                ownsStagingDirectory = false;
            }

            _logger.LogInformation(
                LogMessages.VaultBackupCompleted);

            return VaultBackupOperationResult.Completed(
                backupId,
                publishedBackupPath,
                publishedPackageLength);
        }
        catch (OperationCanceledException)
        {
            _logger.LogInformation(
                LogMessages.VaultBackupCancelled);

            return VaultBackupOperationResult.Cancelled();
        }
        catch (InvalidDataException exception)
        {
            return CreateInvalidSourceStateResult(
                exception);
        }
        catch (FileNotFoundException exception)
        {
            return CreateInvalidSourceStateResult(
                exception);
        }
        catch (DirectoryNotFoundException exception)
        {
            return CreateInvalidSourceStateResult(
                exception);
        }
        catch (CryptographicException exception)
        {
            return CreateInvalidSourceStateResult(
                exception);
        }
        catch (ArgumentException exception)
        {
            return CreateInvalidSourceStateResult(
                exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            return CreateIoOrSecurityFailureResult(
                exception,
                backupStage);
        }
        catch (SecurityException exception)
        {
            return CreateIoOrSecurityFailureResult(
                exception,
                backupStage);
        }
        catch (IOException exception)
        {
            return CreateIoOrSecurityFailureResult(
                exception,
                backupStage);
        }
        catch (NotSupportedException exception)
        {
            return CreateIoOrSecurityFailureResult(
                exception,
                backupStage);
        }
        finally
        {
            if (ownsStagingDirectory &&
                !TryDeleteOwnedStagingDirectory(
                    stagingDirectory,
                    ownedFiles,
                    ownedDirectories))
            {
                _logger.LogWarning(
                    LogMessages.VaultBackupStagingCleanupFailed);
            }
        }
    }

    /// <summary>
    /// Logs a safe source-state diagnostic and creates the corresponding
    /// Application-facing result.
    /// </summary>
    private VaultBackupOperationResult CreateInvalidSourceStateResult(
        Exception exception)
    {
        _logger.LogSafeFailure(
            LogLevel.Warning,
            DiagnosticOperationCodes.VaultBackupInvalidSourceState,
            LogMessages.VaultBackupInvalidSourceState,
            exception);

        return VaultBackupOperationResult.InvalidSourceState();
    }

    /// <summary>
    /// Logs a safe infrastructure diagnostic and creates the corresponding
    /// Application-facing failure result.
    /// </summary>
    private VaultBackupOperationResult CreateIoOrSecurityFailureResult(
        Exception exception,
        string backupStage)
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentException.ThrowIfNullOrWhiteSpace(backupStage);

        (string? SnapshotOperation, int? SqliteResultCode) =
            FindSnapshotFailureMetadata(exception);

        Win32Exception? nativeException =
            FindNativeFailure(exception);

        // Emit only controlled operation metadata and numeric OS error codes.
        // Exception messages, paths, keys and document data remain excluded.
        _logger.Log(
            LogLevel.Error,
            "{SafeMessage} OperationCode={OperationCode} FailureType={FailureType} FailureCategory={FailureCategory} BackupStage={BackupStage} FailureHResult={FailureHResult} NativeErrorCode={NativeErrorCode} SnapshotOperation={SnapshotOperation} SqliteResultCode={SqliteResultCode}.",
            LogMessages.VaultBackupOperationFailed,
            DiagnosticOperationCodes.VaultBackupOperationFailure,
            exception.GetType().Name,
            DiagnosticFailureClassifier.Classify(exception),
            backupStage,
            exception.HResult,
            nativeException?.NativeErrorCode,
            SnapshotOperation,
            SqliteResultCode);

        return VaultBackupOperationResult.IoOrSecurityFailure();
    }

    /// <summary>
    /// Finds the allowlisted snapshot diagnostics attached to the original failure.
    /// </summary>
    /// <param name="exception">The failure returned by the backup pipeline.</param>
    /// <returns>The controlled snapshot operation and numeric SQLite result code, when available.</returns>
    private static (string? SnapshotOperation, int? SqliteResultCode) FindSnapshotFailureMetadata(
        Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        for (Exception? current = exception;
             current is not null;
             current = current.InnerException)
        {
            if (current.Data["SnapshotOperation"] is not string snapshotOperation ||
                !IsKnownSnapshotOperation(snapshotOperation))
            {
                continue;
            }

            int? sqliteResultCode =
                current.Data["SqliteResultCode"] is int resultCode
                    ? resultCode
                    : null;

            return (snapshotOperation, sqliteResultCode);
        }

        return (null, null);
    }

    /// <summary>
    /// Determines whether a snapshot operation identifier belongs to the controlled diagnostic vocabulary.
    /// </summary>
    /// <param name="snapshotOperation">The operation identifier to validate.</param>
    /// <returns><see langword="true"/> when the identifier is explicitly allowlisted.</returns>
    private static bool IsKnownSnapshotOperation(
        string snapshotOperation)
    {
        return snapshotOperation is
            "backup.initialize" or
            "backup.finalize" or
            "backup.step" or
            "database.open.source" or
            "database.open.snapshot" or
            "database.apply-key.source" or
            "database.apply-key.snapshot" or
            "database.schema-query" or
            "database.integrity-check" or
            "database.document-inventory" or
            "database.close" or
            "destination.reserve" or
            "destination.validate-directory" or
            "destination.already-exists";
    }

    /// <summary>
    /// Finds a nested native Windows failure without inspecting its message.
    /// </summary>
    /// <param name="exception">The failure returned by the backup pipeline.</param>
    /// <returns>The first nested Win32 exception, when available.</returns>
    private static Win32Exception? FindNativeFailure(
        Exception exception)
    {
        for (Exception? current = exception;
             current is not null;
             current = current.InnerException)
        {
            if (current is Win32Exception nativeException)
            {
                return nativeException;
            }
        }

        return null;
    }

    /// <summary>
    /// Resolves and validates an existing destination directory, rejecting
    /// path aliases, reparse-point redirection and destinations inside the
    /// active vault.
    /// </summary>
    /// <param name="destinationDirectory">
    /// The caller-supplied destination parent directory.
    /// </param>
    /// <param name="canonicalVaultRoot">
    /// The already resolved physical source-vault directory.
    /// </param>
    /// <param name="resolvedDestinationDirectory">
    /// Receives the validated physical destination directory.
    /// </param>
    /// <param name="resolutionFailure">
    /// Receives an unexpected I/O or security exception when resolution
    /// fails because the destination cannot be accessed safely. A null
    /// value indicates an unsupported destination rather than an access
    /// failure.
    /// </param>
    /// <returns>
    /// True when the destination is supported; otherwise false.
    /// </returns>
    private static bool TryResolveDestinationDirectory(
        string destinationDirectory,
        string canonicalVaultRoot,
        out string resolvedDestinationDirectory,
        out Exception? resolutionFailure)
    {
        resolvedDestinationDirectory = string.Empty;
        resolutionFailure = null;

        string fullDestinationDirectory;

        try
        {
            fullDestinationDirectory =
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(
                        destinationDirectory));
        }
        catch (Exception exception) when (
            exception is ArgumentException
                or NotSupportedException
                or PathTooLongException)
        {
            return false;
        }
        catch (Exception exception) when (
            exception is UnauthorizedAccessException
                or SecurityException
                or IOException)
        {
            resolutionFailure = exception;

            return false;
        }

        FileAttributes attributes;

        try
        {
            attributes =
                File.GetAttributes(
                    fullDestinationDirectory);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception exception) when (
            exception is UnauthorizedAccessException
                or SecurityException
                or IOException)
        {
            resolutionFailure = exception;

            return false;
        }
        catch (Exception exception) when (
            exception is ArgumentException
                or NotSupportedException)
        {
            return false;
        }

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            return false;
        }

        string physicalDestinationDirectory;

        try
        {
            physicalDestinationDirectory =
                CanonicalVaultDirectoryResolver.ResolveDirectory(
                    fullDestinationDirectory);
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
        catch (Exception exception) when (
            exception is UnauthorizedAccessException
                or SecurityException
                or IOException)
        {
            resolutionFailure = exception;

            return false;
        }
        catch (Exception exception) when (
            exception is ArgumentException
                or NotSupportedException)
        {
            return false;
        }

        // Requiring the supplied path to resolve to itself rejects
        // junctions and symbolic-link aliases in the destination path.
        if (!string.Equals(
                fullDestinationDirectory,
                physicalDestinationDirectory,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (IsSameOrDescendant(
                physicalDestinationDirectory,
                canonicalVaultRoot))
        {
            return false;
        }

        resolvedDestinationDirectory =
            physicalDestinationDirectory;

        return true;
    }

    /// <summary>
    /// Determines whether a candidate path is the same as or nested beneath
    /// a specified parent directory.
    /// </summary>
    private static bool IsSameOrDescendant(
        string candidatePath,
        string parentDirectory)
    {
        string relativePath =
            Path.GetRelativePath(
                parentDirectory,
                candidatePath);

        return relativePath == "." ||
               (!Path.IsPathRooted(relativePath) &&
                relativePath != ".." &&
                !relativePath.StartsWith(
                    $"..{Path.DirectorySeparatorChar}",
                    StringComparison.Ordinal));
    }

    /// <summary>
    /// Ensures that neither the staging name nor the completed-backup path
    /// already identifies a filesystem entry.
    /// </summary>
    private static void EnsureDestinationNamesAreAvailable(
        string stagingDirectory,
        string completedBackupPath)
    {
        if (PathEntryExists(stagingDirectory) ||
            PathEntryExists(completedBackupPath))
        {
            throw new IOException(
                "The generated backup destination is already in use.");
        }
    }

    /// <summary>
    /// Creates and records a directory only when the operating system
    /// exclusively creates it for this backup operation.
    /// </summary>
    /// <param name="directoryPath">
    /// The directory path to create.
    /// </param>
    /// <param name="ownedDirectories">
    /// The operation-owned directories, in parent-before-child creation order.
    /// </param>
    /// <exception cref="IOException">
    /// Thrown when the operating system cannot create the directory
    /// exclusively.
    /// </exception>
    private static void CreateOwnedDirectory(
        string directoryPath,
        List<string> ownedDirectories)
    {
        if (CreateDirectoryNative(
                directoryPath,
                nint.Zero) == 0)
        {
            int errorCode =
                Marshal.GetLastPInvokeError();

            throw new IOException(
                "A backup directory could not be created exclusively.",
                new Win32Exception(errorCode));
        }

        // Record ownership only after the native exclusive create succeeds.
        ownedDirectories.Add(directoryPath);
    }

    /// <summary>
    /// Creates a directory using the Windows filesystem API.
    /// The call fails when any filesystem entry already occupies the path.
    /// </summary>
    /// <param name="directoryPath">
    /// The directory path to create.
    /// </param>
    /// <param name="securityAttributes">
    /// A pointer to optional security attributes. Zero uses the default
    /// security attributes inherited from the destination parent directory.
    /// </param>
    /// <returns>
    /// A non-zero value when the directory was created; otherwise zero.
    /// </returns>
    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "CreateDirectoryW",
        StringMarshalling = StringMarshalling.Utf16,
        SetLastError = true)]
    private static partial int CreateDirectoryNative(
        string directoryPath,
        nint securityAttributes);

    /// <summary>
    /// Checks whether a file or directory currently occupies a path.
    /// </summary>
    private static bool PathEntryExists(
        string path)
    {
        try
        {
            _ = File.GetAttributes(path);

            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }

    /// <summary>
    /// Creates one component directory beneath the staging root without
    /// adopting a directory or filesystem entry created by another actor.
    /// </summary>
    private static void CreateComponentDirectory(
        string directoryPath,
        List<string> ownedDirectories)
    {
        CreateOwnedDirectory(
            directoryPath,
            ownedDirectories);

        EnsureRegularDirectory(
            directoryPath,
            "A backup component directory is not a supported regular directory.");
    }

    /// <summary>
    /// Verifies that a path is an existing directory and not a reparse point.
    /// </summary>
    private static void EnsureRegularDirectory(
        string directoryPath,
        string failureMessage)
    {
        FileAttributes attributes =
            File.GetAttributes(directoryPath);

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                failureMessage);
        }
    }

    /// <summary>
    /// Writes a new component file without replacing an existing entry and
    /// flushes its contents to the destination device.
    /// </summary>
    private static async Task WriteNewFileAsync(
        string filePath,
        ReadOnlyMemory<byte> content,
        List<string> ownedFiles,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var stream =
            new FileStream(
                filePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 81920,
                FileOptions.Asynchronous |
                FileOptions.WriteThrough);

        // FileMode.CreateNew establishes ownership. Register the path before
        // writing so cancellation or an I/O failure still cleans partial data.
        ownedFiles.Add(filePath);

        await stream.WriteAsync(
            content,
            cancellationToken).ConfigureAwait(false);

        await stream.FlushAsync(
            cancellationToken).ConfigureAwait(false);

        // Flush(true) requests that buffered file data be flushed to disk
        // before the staging set is validated and published.
        stream.Flush(
            flushToDisk: true);
    }

    /// <summary>
    /// Removes only the files and empty directories explicitly recorded as
    /// created by this backup operation. Unknown entries are never traversed
    /// or deleted and therefore keep the staging directory for investigation.
    /// </summary>
    private static bool TryDeleteOwnedStagingDirectory(
        string stagingDirectory,
        List<string> ownedFiles,
        List<string> ownedDirectories)
    {
        if (ownedDirectories.Count == 0 ||
            !string.Equals(
                ownedDirectories[0],
                stagingDirectory,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        // Validate the complete known directory chain before deleting any
        // tracked file. A missing directory is safe; a file or reparse point
        // at an owned directory path is not.
        if (!AreOwnedDirectoriesSafe(
                ownedDirectories))
        {
            return false;
        }

        bool filesDeleted =
            TryDeleteOwnedFiles(
                ownedFiles,
                ownedDirectories);

        bool directoriesDeleted =
            TryDeleteOwnedDirectories(
                ownedDirectories);

        return filesDeleted && directoriesDeleted;
    }

    /// <summary>
    /// Confirms that every surviving operation-owned directory is still a
    /// regular directory and not a reparse point. Missing directories are
    /// treated as already cleaned.
    /// </summary>
    private static bool AreOwnedDirectoriesSafe(
        List<string> ownedDirectories)
    {
        foreach (string directoryPath in ownedDirectories)
        {
            FileAttributes attributes;

            try
            {
                attributes =
                    File.GetAttributes(directoryPath);
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (DirectoryNotFoundException)
            {
                continue;
            }
            catch
            {
                return false;
            }

            if ((attributes & FileAttributes.Directory) == 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Deletes only explicitly recorded regular files. A directory or reparse
    /// point at a recorded file path is left untouched and reported as failure.
    /// </summary>
    private static bool TryDeleteOwnedFiles(
        List<string> ownedFiles,
        List<string> ownedDirectories)
    {
        bool succeeded = true;

        for (int index = ownedFiles.Count - 1;
             index >= 0;
             index--)
        {
            // Revalidate tracked directories before each deletion so a
            // replaced component directory is not knowingly traversed.
            if (!AreOwnedDirectoriesSafe(
                    ownedDirectories))
            {
                return false;
            }

            if (!TryDeleteOwnedFile(
                    ownedFiles[index]))
            {
                succeeded = false;
            }
        }

        return succeeded;
    }

    /// <summary>
    /// Deletes one recorded file only when its current entry is a regular
    /// file. Missing files are treated as already cleaned.
    /// </summary>
    private static bool TryDeleteOwnedFile(
        string filePath)
    {
        try
        {
            FileAttributes attributes =
                File.GetAttributes(filePath);

            if ((attributes & FileAttributes.Directory) != 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            File.Delete(filePath);

            return true;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes only recorded regular directories, in child-before-parent
    /// order. Directory.Delete is deliberately non-recursive: an unexpected
    /// entry makes deletion fail and is preserved.
    /// </summary>
    private static bool TryDeleteOwnedDirectories(
        List<string> ownedDirectories)
    {
        bool succeeded = true;

        for (int index = ownedDirectories.Count - 1;
             index >= 0;
             index--)
        {
            if (!AreOwnedDirectoriesSafe(
                    ownedDirectories))
            {
                succeeded = false;
                continue;
            }

            if (!TryDeleteOwnedDirectory(
                    ownedDirectories[index]))
            {
                succeeded = false;
            }
        }

        return succeeded;
    }

    /// <summary>
    /// Removes one recorded directory only when it remains a regular
    /// directory and is empty. Missing directories are already cleaned.
    /// </summary>
    private static bool TryDeleteOwnedDirectory(
        string directoryPath)
    {
        try
        {
            FileAttributes attributes =
                File.GetAttributes(directoryPath);

            if ((attributes & FileAttributes.Directory) == 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            // The default overload is non-recursive. Any untracked contents
            // keep this directory and its staging parent intact.
            Directory.Delete(
                directoryPath);

            return true;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Identifies expected path, filesystem and platform failures for
    /// source/destination validation.
    /// </summary>
    private static bool IsExpectedPathFailure(
        Exception exception)
    {
        return exception is ArgumentException
            or IOException
            or UnauthorizedAccessException
            or SecurityException
            or NotSupportedException;
    }
}
