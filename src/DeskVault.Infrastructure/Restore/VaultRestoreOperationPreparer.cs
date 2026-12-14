using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Infrastructure.Services;
using System.ComponentModel;
using System.Runtime.InteropServices;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Prepares a durable restore operation and independently captures
/// the complete previous authoritative state for rollback.
/// </summary>
/// <remarks>
/// The exclusive whole-vault maintenance lease is held while the requested
/// candidate is staged, the previous-state backup is created, canonical
/// database stability is checked, and the previous candidate and journal
/// are prepared.
///
/// The returned prepared operation owns the maintenance lease. The caller
/// must retain it throughout forward promotion, verification and any rollback.
/// </remarks>
internal sealed partial class VaultRestoreOperationPreparer
{
    private const string CompletedBackupDirectoryPrefix =
        "DeskVault-Backup-";

    private readonly IVaultMaintenanceCoordinator _maintenanceCoordinator;
    private readonly IVaultBackupService _backupService;
    private readonly IVaultRestoreCandidateStager _candidateStager;
    private readonly CanonicalVaultDirectoryResolver _directoryResolver;
    private readonly VaultRestoreJournalStore _journalStore;
    private readonly VaultRestoreOperationPathResolver _pathResolver;
    private readonly IVaultRestorePreparationCleanupExecutor _preparationCleanupExecutor;
    private readonly VaultRestoreTerminalCleanupExecutor _terminalCleanupExecutor;

    /// <summary>
    /// Initializes restore preparation and its durable failure-cleanup boundary.
    /// </summary>
    /// <param name="maintenanceCoordinator">Coordinates exclusive whole-vault ownership.</param>
    /// <param name="backupService">Creates the independent previous-state rollback backup.</param>
    /// <param name="candidateStager">Stages and validates restore candidates.</param>
    /// <param name="directoryResolver">Resolves the canonical vault directory.</param>
    /// <param name="journalStore">Persists the preparation intent and restore journal.</param>
    /// <param name="pathResolver">Resolves operation-owned filesystem paths.</param>
    /// <param name="preparationCleanupExecutor">Executes persisted cleanup plans after preparation failure.</param>
    /// <param name="terminalCleanupExecutor">Resumes cleanup for a durable terminal restore operation.</param>
    /// <exception cref="ArgumentNullException">A required dependency is null.</exception>
    public VaultRestoreOperationPreparer(
        IVaultMaintenanceCoordinator maintenanceCoordinator,
        IVaultBackupService backupService,
        IVaultRestoreCandidateStager candidateStager,
        CanonicalVaultDirectoryResolver directoryResolver,
        VaultRestoreJournalStore journalStore,
        VaultRestoreOperationPathResolver pathResolver,
        IVaultRestorePreparationCleanupExecutor preparationCleanupExecutor,
        VaultRestoreTerminalCleanupExecutor terminalCleanupExecutor)
    {
        ArgumentNullException.ThrowIfNull(maintenanceCoordinator);
        ArgumentNullException.ThrowIfNull(backupService);
        ArgumentNullException.ThrowIfNull(candidateStager);
        ArgumentNullException.ThrowIfNull(directoryResolver);
        ArgumentNullException.ThrowIfNull(journalStore);
        ArgumentNullException.ThrowIfNull(pathResolver);
        ArgumentNullException.ThrowIfNull(preparationCleanupExecutor);
        ArgumentNullException.ThrowIfNull(terminalCleanupExecutor);

        _maintenanceCoordinator = maintenanceCoordinator;
        _backupService = backupService;
        _candidateStager = candidateStager;
        _directoryResolver = directoryResolver;
        _journalStore = journalStore;
        _pathResolver = pathResolver;
        _preparationCleanupExecutor = preparationCleanupExecutor;
        _terminalCleanupExecutor = terminalCleanupExecutor;
    }

    /// <summary>
    /// Prepares both candidates and creates the initial durable restore journal.
    /// </summary>
    /// <param name="requestedBackupDirectory">
    /// The published backup selected for restoration.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel preparation before authority promotion.
    /// </param>
    /// <returns>
    /// A prepared operation retaining exclusive maintenance ownership,
    /// or null when active vault sessions prevent exclusive ownership.
    /// </returns>
    internal Task<VaultRestorePreparedOperation?> PrepareAsync(
        string requestedBackupDirectory,
        CancellationToken cancellationToken = default)
    {
        return PrepareAsync(
            requestedBackupDirectory,
            cancellationToken,
            progress: null);
    }

    /// <summary>
    /// Prepares both candidates and creates the initial durable restore journal
    /// while reporting the requested-restore and rollback-preparation stages.
    /// </summary>
    /// <param name="requestedBackupDirectory">
    /// The published backup selected for restoration.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel preparation before authority promotion.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe restore-stage notifications.
    /// </param>
    /// <returns>
    /// A prepared operation retaining exclusive maintenance ownership,
    /// or null when active vault sessions prevent exclusive ownership.
    /// </returns>
    internal async Task<VaultRestorePreparedOperation?> PrepareAsync(
        string requestedBackupDirectory,
        CancellationToken cancellationToken,
        IProgress<RestoreVaultProgress>? progress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            requestedBackupDirectory);

        cancellationToken.ThrowIfCancellationRequested();

        IAsyncDisposable? maintenanceLease =
            await _maintenanceCoordinator.TryAcquireExclusiveAsync(
                cancellationToken).ConfigureAwait(false);

        if (maintenanceLease is null)
        {
            return null;
        }

        bool leaseTransferred = false;
        bool journalPublicationAttempted = false;
        VaultRestorePreparationIntent? preparationIntent = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Resolve any operation left by an earlier process before
            // publishing a new preparation intent.
            VaultRestoreJournal? existingJournal =
                await _journalStore.ReadAsync(
                    CancellationToken.None).ConfigureAwait(false);

            if (existingJournal is not null)
            {
                if (existingJournal.Phase is
                    VaultRestoreJournalPhase.Committed or
                    VaultRestoreJournalPhase.RolledBack)
                {
                    await _terminalCleanupExecutor.ExecuteAsync(
                        existingJournal,
                        CancellationToken.None).ConfigureAwait(false);
                }
                else
                {
                    throw new IOException(
                        "A previous vault restore operation has not reached a terminal state.");
                }
            }
            else
            {
                VaultRestorePreparationIntent? interruptedPreparationIntent =
                    await _journalStore.ReadPreparationIntentAsync(
                        CancellationToken.None).ConfigureAwait(false);

                if (interruptedPreparationIntent is not null)
                {
                    await _preparationCleanupExecutor.ExecuteAsync(
                        interruptedPreparationIntent,
                        CancellationToken.None).ConfigureAwait(false);
                }
            }

            // Reject any stale or unowned restore artifacts that were not
            // removed by the operation-specific cleanup path.
            _pathResolver.EnsureNoOrphanedRestoreArtifacts();

            cancellationToken.ThrowIfCancellationRequested();

            Guid operationId = Guid.NewGuid();
            Guid requestedCandidateId = Guid.NewGuid();
            Guid previousCandidateId = Guid.NewGuid();
            Guid previousBackupId = Guid.NewGuid();

            // Capture canonical state before preparation creates any
            // operation-owned candidate or rollback artifacts.
            string canonicalDatabaseSha256AtPreparation =
                await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                    Path.Combine(
                        _directoryResolver.Resolve(),
                        "DeskVault.db"),
                    cancellationToken).ConfigureAwait(false);

            preparationIntent =
                VaultRestorePreparationIntent.Create(
                    operationId,
                    requestedCandidateId,
                    previousCandidateId,
                    previousBackupId,
                    canonicalDatabaseSha256AtPreparation,
                    DateTimeOffset.UtcNow);

            // This write-ahead intent must be durable before StageAsync
            // creates the first requested-candidate filesystem entry.
            await _journalStore.CreatePreparationIntentAsync(
                preparationIntent,
                cancellationToken).ConfigureAwait(false);

            VaultRestoreCandidate requestedCandidate;

            if (progress is null)
            {
                // Preserve the existing stager overload for callers that do not
                // request progress, including the existing maintenance tests.
                requestedCandidate =
                    await _candidateStager.StageAsync(
                        requestedBackupDirectory,
                        requestedCandidateId,
                        cancellationToken).ConfigureAwait(false);
            }
            else
            {
                requestedCandidate =
                    await _candidateStager.StageAsync(
                        requestedBackupDirectory,
                        requestedCandidateId,
                        cancellationToken,
                        progress).ConfigureAwait(false);
            }

            ValidateCandidateDirectoryIdentity(
                requestedCandidate,
                requestedCandidateId);

            ValidateCandidateManifestIdentity(
                requestedCandidate);

            VaultOperationProgressReporter.ReportSafely(
                progress,
                new RestoreVaultProgress(
                    RestoreVaultProgressStage.PreparingRollback,
                    canCancel: true),
                logger: null,
                operationName: "Vault restore",
                stageName: nameof(RestoreVaultProgressStage.PreparingRollback));

            string? rollbackDestinationDirectory =
        _pathResolver.ResolveRollbackBackupDestinationDirectory(
            operationId);

            CreateRollbackDestinationDirectory(
                rollbackDestinationDirectory);

            // Capture the exact canonical database bytes before backup creation.
            string canonicalDatabaseSha256BeforeBackup =
                await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                    Path.Combine(
                        _directoryResolver.Resolve(),
                        "DeskVault.db"),
                    cancellationToken).ConfigureAwait(false);

            EnsureCanonicalDatabaseUnchanged(
                canonicalDatabaseSha256AtPreparation,
                canonicalDatabaseSha256BeforeBackup);

            CreateVaultBackupResult backupResult =
                await _backupService.CreateWithIdAsync(
                    rollbackDestinationDirectory,
                    previousBackupId,
                    cancellationToken).ConfigureAwait(false);

            if (backupResult.Status ==
                CreateVaultBackupResultStatus.Cancelled)
            {
                throw new OperationCanceledException(
                    "Previous-state backup creation was cancelled.",
                    cancellationToken);
            }

            if (backupResult.Status !=
                CreateVaultBackupResultStatus.Completed)
            {
                throw new IOException(
                    "The previous authoritative vault could not be captured as a complete rollback backup.");
            }

            Guid publishedPreviousBackupId =
                backupResult.BackupId ??
                throw new InvalidDataException(
                    "A completed rollback backup did not contain a valid backup identity.");

            if (publishedPreviousBackupId != previousBackupId)
            {
                throw new InvalidDataException(
                    "The completed rollback backup identity does not match the durable preparation intent.");
            }

            string publishedBackupDirectory =
                backupResult.BackupDirectoryPath ??
                throw new InvalidDataException(
                    "A completed rollback backup did not contain a published directory path.");

            string expectedBackupDirectory =
                Path.Combine(
                    rollbackDestinationDirectory,
                    $"{CompletedBackupDirectoryPrefix}{previousBackupId:N}");

            ValidatePublishedBackupDirectory(
                publishedBackupDirectory,
                expectedBackupDirectory);

            // The durable preparation intent now authorizes cleanup if a later step fails.

            // A matching before/after fingerprint proves that the canonical
            // database file did not change while the rollback backup was captured.
            string canonicalDatabaseSha256AfterBackup =
                await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                    Path.Combine(
                        _directoryResolver.Resolve(),
                        "DeskVault.db"),
                    cancellationToken).ConfigureAwait(false);

            EnsureCanonicalDatabaseUnchanged(
                canonicalDatabaseSha256BeforeBackup,
                canonicalDatabaseSha256AfterBackup);

            VaultRestoreCandidate previousCandidate =
                await _candidateStager.StageAsync(
                    publishedBackupDirectory,
                    previousCandidateId,
                    cancellationToken).ConfigureAwait(false);

            ValidateCandidateDirectoryIdentity(
                previousCandidate,
                previousCandidateId);

            ValidateCandidateManifestIdentity(
                previousCandidate);

            if (previousCandidate.Manifest.BackupId != previousBackupId)
            {
                throw new InvalidDataException(
                    "The staged previous candidate does not match the rollback backup identity.");
            }

            if (!string.Equals(
                    requestedCandidate.Manifest.VaultIdentity,
                    previousCandidate.Manifest.VaultIdentity,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "The requested and previous candidates belong to different logical vault identities.");
            }

            // Recheck after previous-candidate staging as an additional
            // guard before the durable Prepared journal is published.
            string canonicalDatabaseSha256BeforeJournal =
                await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                    Path.Combine(
                        _directoryResolver.Resolve(),
                        "DeskVault.db"),
                    cancellationToken).ConfigureAwait(false);

            EnsureCanonicalDatabaseUnchanged(
                canonicalDatabaseSha256BeforeBackup,
                canonicalDatabaseSha256BeforeJournal);

            VaultRestoreJournal journal =
                VaultRestoreJournal.Create(
                    operationId,
                    requestedCandidate.Manifest.BackupId,
                    requestedCandidateId,
                    previousBackupId,
                    previousCandidateId,
                    requestedCandidate.Manifest.VaultIdentity,
                    canonicalDatabaseSha256AtPreparation,
                    requestedCandidate.DatabaseSha256,
                    previousCandidate.DatabaseSha256,
                    DateTimeOffset.UtcNow);

            VaultRestoreOperationPaths paths =
                _pathResolver.Resolve(journal);

            ValidateResolvedOperationPaths(
                paths,
                requestedCandidate,
                previousCandidate,
                publishedBackupDirectory);

            // Once journal creation is attempted, persistence may have succeeded
            // even if the call reports an error. Retain both candidates for recovery.
            journalPublicationAttempted = true;

            // The exclusive lease is held throughout journal creation.
            await _journalStore.CreateAsync(
                journal,
                cancellationToken).ConfigureAwait(false);

            // The Prepared journal is now authoritative. Retire the
            // write-ahead intent only after the store verifies that exact
            // journal snapshot from durable storage.
            await _journalStore.RetirePreparationIntentAsync(
                preparationIntent,
                journal,
                CancellationToken.None).ConfigureAwait(false);

            var preparedOperation =
                new VaultRestorePreparedOperation(
                    journal,
                    paths,
                    requestedCandidate,
                    previousCandidate,
                    maintenanceLease);

            leaseTransferred = true;

            return preparedOperation;
        }
        catch (Exception preparationException)
            when (!journalPublicationAttempted && preparationIntent is not null)
        {
            try
            {
                VaultRestorePreparationIntent? persistedIntent =
                    await _journalStore.ReadPreparationIntentAsync(
                        CancellationToken.None).ConfigureAwait(false);

                if (persistedIntent is not null)
                {
                    if (persistedIntent != preparationIntent)
                    {
                        throw new InvalidDataException(
                            "The persisted preparation intent does not match the failed restore operation.");
                    }

                    // Cleanup is part of the safety boundary, not optional
                    // best-effort work. Keep exclusive maintenance ownership
                    // until the persisted plan has been executed and retired.
                    await _preparationCleanupExecutor.ExecuteAsync(
                        persistedIntent,
                        CancellationToken.None).ConfigureAwait(false);
                }
            }
            catch (Exception cleanupException)
            {
                throw new VaultRestorePreparationRecoveryRequiredException(
                    preparationException,
                    cleanupException);
            }

            throw;
        }
        finally
        {
            if (!leaseTransferred)
            {
                await maintenanceLease.DisposeAsync().ConfigureAwait(false);
            }
        }
    }



    /// <summary>
    /// Creates a unique physical rollback destination outside the canonical vault.
    /// </summary>
    private static void CreateRollbackDestinationDirectory(
        string destinationDirectory)
    {
        string? rollbackRoot =
            Path.GetDirectoryName(destinationDirectory);

        if (string.IsNullOrWhiteSpace(rollbackRoot))
        {
            throw new InvalidDataException(
                "The rollback destination has no supported parent directory.");
        }

        Directory.CreateDirectory(rollbackRoot);

        EnsurePhysicalDirectory(rollbackRoot);

        if (!CreateDirectoryW(
                destinationDirectory,
                nint.Zero))
        {
            int errorCode =
                Marshal.GetLastWin32Error();

            throw new IOException(
                "The restore operation could not exclusively create its rollback destination.",
                new Win32Exception(errorCode));
        }

        EnsurePhysicalDirectory(destinationDirectory);
    }

    /// <summary>
    /// Validates a published backup directory against the exact path
    /// expected for its backup identity and operation destination.
    /// </summary>
    private static void ValidatePublishedBackupDirectory(
        string publishedDirectory,
        string expectedDirectory)
    {
        string actualPath =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(publishedDirectory));

        string expectedPath =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(expectedDirectory));

        if (!string.Equals(
                actualPath,
                expectedPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The backup service published the rollback backup outside its operation-owned destination.");
        }

        EnsurePhysicalDirectory(actualPath);

        string physicalPath =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                actualPath);

        if (!string.Equals(
                actualPath,
                physicalPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The rollback backup directory resolves through an unsupported path alias.");
        }
    }

    /// <summary>
    /// Ensures a candidate resides in the directory identified by its journal ID.
    /// </summary>
    private static void ValidateCandidateDirectoryIdentity(
        VaultRestoreCandidate candidate,
        Guid expectedId)
    {
        string directoryName =
            Path.GetFileName(
                Path.TrimEndingDirectorySeparator(
                    candidate.CandidateDirectory));

        if (!Guid.TryParseExact(
                directoryName,
                "N",
                out Guid actualId) ||
            actualId != expectedId)
        {
            throw new InvalidDataException(
                "A restore candidate does not match its assigned staging identity.");
        }
    }

    /// <summary>
    /// Validates the backup and logical vault identities of a candidate.
    /// </summary>
    private static void ValidateCandidateManifestIdentity(
        VaultRestoreCandidate candidate)
    {
        if (candidate.Manifest.BackupId == Guid.Empty ||
            !VaultRestoreDatabaseFingerprint.IsValidSha256(
                candidate.Manifest.VaultIdentity))
        {
            throw new InvalidDataException(
                "A restore candidate contains an invalid backup or vault identity.");
        }

        if (!VaultRestoreDatabaseFingerprint.IsValidSha256(
                candidate.DatabaseSha256))
        {
            throw new InvalidDataException(
                "A restore candidate contains an invalid database fingerprint.");
        }
    }

    /// <summary>
    /// Ensures the canonical database did not change across rollback backup creation.
    /// </summary>
    private static void EnsureCanonicalDatabaseUnchanged(
        string expectedFingerprint,
        string actualFingerprint)
    {
        if (!string.Equals(
                expectedFingerprint,
                actualFingerprint,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The canonical database changed while the previous-state rollback backup was being prepared.");
        }
    }

    /// <summary>
    /// Validates that the operation paths resolve to the staged candidates
    /// and the published rollback backup.
    /// </summary>
    private static void ValidateResolvedOperationPaths(
        VaultRestoreOperationPaths paths,
        VaultRestoreCandidate requestedCandidate,
        VaultRestoreCandidate previousCandidate,
        string publishedBackupDirectory)
    {
        if (!PathsEqual(
                paths.RequestedCandidateDirectory,
                requestedCandidate.CandidateDirectory) ||
            !PathsEqual(
                paths.PreviousCandidateDirectory,
                previousCandidate.CandidateDirectory) ||
            !PathsEqual(
                paths.PreviousBackupDirectory,
                publishedBackupDirectory))
        {
            throw new InvalidDataException(
                "The restore journal does not resolve to the prepared candidates and rollback backup.");
        }
    }

    /// <summary>
    /// Compares two normalized absolute filesystem paths.
    /// </summary>
    private static bool PathsEqual(
        string first,
        string second)
    {
        return string.Equals(
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(second)),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Ensures a path is an existing physical directory without a reparse alias.
    /// </summary>
    private static void EnsurePhysicalDirectory(
        string directoryPath)
    {
        FileAttributes attributes =
            File.GetAttributes(directoryPath);

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore operation directory is not a supported physical directory.");
        }

        string expectedPath =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(directoryPath));

        string physicalPath =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                expectedPath);

        if (!string.Equals(
                expectedPath,
                physicalPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A restore operation directory resolves through an unsupported path alias.");
        }
    }



    /// <summary>
    /// Creates a restore-operation directory using the supplied Win32 security attributes.
    /// </summary>
    /// <param name="path">
    /// The full path of the directory to create.
    /// </param>
    /// <param name="securityAttributes">
    /// The optional native security-attributes pointer.
    /// </param>
    /// <returns>
    /// true when the directory is created; otherwise false.
    /// </returns>
    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "CreateDirectoryW",
        StringMarshalling = StringMarshalling.Utf16,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateDirectoryW(
        string path,
        nint securityAttributes);
}
