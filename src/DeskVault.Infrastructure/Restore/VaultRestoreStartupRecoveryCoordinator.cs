using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using Microsoft.Extensions.Logging;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Establishes normal shared vault admission after checking for an
/// interrupted whole-vault restore operation.
/// </summary>
/// <remarks>
/// The coordinator uses shared admission as an inspection fence. It never
/// allows normal use while a nonterminal restore journal is present.
///
/// If recovery is required, it releases shared ownership and obtains
/// exclusive maintenance ownership. Nonterminal journals resume rollback
/// using retained candidates; terminal journals resume operation-owned
/// cleanup before normal admission is granted.
///
/// The returned shared lease belongs to the caller and must remain alive
/// throughout normal active-vault use.
/// </remarks>
internal sealed class VaultRestoreStartupRecoveryCoordinator
    : IVaultActiveUseAdmissionService
{
    /// <summary>
    /// Waits between exclusive-maintenance acquisition attempts when another owner
    /// still holds compatible or exclusive vault ownership.
    /// </summary>
    private static readonly TimeSpan ExclusiveRetryDelay =
        TimeSpan.FromMilliseconds(100);

    /// <summary>
    /// Publishes controlled, non-secret outcomes from the restore startup-recovery owner.
    /// </summary>
    private readonly IVaultStartupObservationPublisher _startupObservationPublisher;

    /// <summary>
    /// Coordinates shared active-use and exclusive maintenance ownership.
    /// </summary>
    private readonly IVaultMaintenanceCoordinator _maintenanceCoordinator;

    /// <summary>
    /// Reads and validates the durable restore journal and preparation intent.
    /// </summary>
    private readonly VaultRestoreJournalStore _journalStore;

    /// <summary>
    /// Resolves operation-owned paths and enforces the authoritative no-orphan rule.
    /// </summary>
    private readonly VaultRestoreOperationPathResolver _pathResolver;

    /// <summary>
    /// Resumes cleanup for an interrupted preparation that has no restore journal.
    /// </summary>
    private readonly IVaultRestorePreparationCleanupExecutor _preparationCleanupExecutor;

    /// <summary>
    /// Resumes cleanup after a durable committed or rolled-back restore decision.
    /// </summary>
    private readonly VaultRestoreTerminalCleanupExecutor _terminalCleanupExecutor;

    /// <summary>
    /// Rehydrates validated restore candidates for deterministic interrupted rollback.
    /// </summary>
    private readonly VaultRestoreCandidateStager _candidateStager;

    /// <summary>
    /// Executes the existing journaled rollback of the previous authoritative vault.
    /// </summary>
    private readonly VaultRestoreRollbackCoordinator _rollbackCoordinator;

    /// <summary>
    /// Writes non-secret startup recovery and admission diagnostics.
    /// </summary>
    private readonly ILogger<VaultRestoreStartupRecoveryCoordinator> _logger;

    /// <summary>
    /// Exposes deterministic startup-recovery boundaries to process-level tests.
    /// </summary>
    private readonly IVaultRestoreCheckpoint _checkpoint;

    /// <summary>
    /// Initializes startup admission and interrupted-restore recovery.
    /// </summary>
    /// <param name="maintenanceCoordinator">Coordinates shared and exclusive vault ownership.</param>
    /// <param name="journalStore">Reads and verifies durable restore metadata.</param>
    /// <param name="pathResolver">Resolves canonical and operation-owned restore paths.</param>
    /// <param name="preparationCleanupExecutor">Resumes cleanup for interrupted preparation without a journal.</param>
    /// <param name="terminalCleanupExecutor">Resumes cleanup after a durable Committed or RolledBack decision.</param>
    /// <param name="candidateStager">Rehydrates retained candidates for journaled rollback.</param>
    /// <param name="rollbackCoordinator">Restores the previous authoritative vault.</param>
    /// <param name="logger">Writes non-secret recovery diagnostics.</param>
    /// <param name="checkpoint">Observes deterministic startup-recovery boundaries.</param>
    /// <param name="startupObservationPublisher">Publishes controlled process-local startup recovery outcomes.</param>
    /// <exception cref="ArgumentNullException">A required dependency is null.</exception>
    public VaultRestoreStartupRecoveryCoordinator(
        IVaultMaintenanceCoordinator maintenanceCoordinator,
        VaultRestoreJournalStore journalStore,
        VaultRestoreOperationPathResolver pathResolver,
        IVaultRestorePreparationCleanupExecutor preparationCleanupExecutor,
        VaultRestoreTerminalCleanupExecutor terminalCleanupExecutor,
        VaultRestoreCandidateStager candidateStager,
        VaultRestoreRollbackCoordinator rollbackCoordinator,
        ILogger<VaultRestoreStartupRecoveryCoordinator> logger,
        IVaultRestoreCheckpoint checkpoint,
        IVaultStartupObservationPublisher startupObservationPublisher)
    {
        ArgumentNullException.ThrowIfNull(maintenanceCoordinator);
        ArgumentNullException.ThrowIfNull(journalStore);
        ArgumentNullException.ThrowIfNull(pathResolver);
        ArgumentNullException.ThrowIfNull(preparationCleanupExecutor);
        ArgumentNullException.ThrowIfNull(terminalCleanupExecutor);
        ArgumentNullException.ThrowIfNull(candidateStager);
        ArgumentNullException.ThrowIfNull(rollbackCoordinator);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(checkpoint);
        ArgumentNullException.ThrowIfNull(startupObservationPublisher);

        _maintenanceCoordinator = maintenanceCoordinator;
        _journalStore = journalStore;
        _pathResolver = pathResolver;
        _preparationCleanupExecutor = preparationCleanupExecutor;
        _terminalCleanupExecutor = terminalCleanupExecutor;
        _candidateStager = candidateStager;
        _rollbackCoordinator = rollbackCoordinator;
        _logger = logger;
        _checkpoint = checkpoint;
        _startupObservationPublisher = startupObservationPublisher;
    }

    /// <inheritdoc />
    public async Task<IAsyncDisposable> AcquireAsync(
        CancellationToken cancellationToken = default)
    {
        try
        {
            return await AcquireCoreAsync(
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancellation is not a failed startup-recovery outcome.
            throw;
        }
        catch (Exception)
        {
            // Publish a controlled blocked-admission outcome while preserving
            // the original owner exception and its existing propagation.
            PublishObservation(
                VaultStartupObservationCode.StartupRecoveryBlocked);
            throw;
        }
    }

    /// <summary>
    /// Executes the existing startup admission loop without changing its
    /// shared-admission, recovery or maintenance-ownership transitions.
    /// </summary>
    /// <param name="cancellationToken">Cancels this startup admission attempt.</param>
    /// <returns>The caller-owned shared active-use admission lease.</returns>
    private async Task<IAsyncDisposable> AcquireCoreAsync(
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            IAsyncDisposable sharedLease =
                await _maintenanceCoordinator.AcquireSharedAsync(
                    cancellationToken).ConfigureAwait(false);

            bool ownershipTransferred = false;

            try
            {
                VaultRestoreJournal? journal =
                    await _journalStore.ReadAsync(
                        cancellationToken).ConfigureAwait(false);

                if (journal is null)
                {
                    VaultRestorePreparationIntent? preparationIntent =
                        await _journalStore.ReadPreparationIntentAsync(
                            cancellationToken).ConfigureAwait(false);

                    if (preparationIntent is null)
                    {
                        // Empty shared restore roots may remain after a
                        // completed preparation cleanup. Any retained entry
                        // or unexpected metadata still blocks normal access.
                        _pathResolver.EnsureNoOrphanedRestoreArtifacts();

                        ownershipTransferred = true;
                        return sharedLease;
                    }

                    // A durable intent without a journal identifies an
                    // interrupted preparation. Release shared ownership in
                    // the finally block before attempting exclusive cleanup.
                }


            }
            finally
            {
                if (!ownershipTransferred)
                {
                    await sharedLease.DisposeAsync().ConfigureAwait(false);
                }
            }

            // Pause after detecting interrupted state and releasing initial
            // shared ownership, but before attempting exclusive recovery.
            // This boundary permits deterministic concurrent-startup testing.
            await _checkpoint.ReachAsync(
                new VaultRestoreCheckpoint(
                    VaultRestoreCheckpointKind.StartupRecoveryDetectedBeforeExclusiveAcquisition),
                cancellationToken).ConfigureAwait(false);

            // A competing startup process may have completed recovery before
            // this process obtains exclusive ownership. If so, the recovery
            // method returns a fresh shared inspection lease that can become
            // this process's normal active-use admission lease.
            IAsyncDisposable? concurrentAdmissionLease =
                await RecoverInterruptedOperationAsync(
                    cancellationToken).ConfigureAwait(false);

            if (concurrentAdmissionLease is not null)
            {
                return concurrentAdmissionLease;
            }

            // This process completed exclusive recovery. Re-enter the normal
            // admission loop and independently verify the durable state.
        }
    }

    /// <summary>
    /// Acquires exclusive maintenance ownership and resumes interrupted
    /// rollback or terminal cleanup before normal vault admission.
    /// </summary>
    private async Task<IAsyncDisposable?> RecoverInterruptedOperationAsync(
        CancellationToken cancellationToken)
    {
        IAsyncDisposable? exclusiveLease;

        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            exclusiveLease =
                await _maintenanceCoordinator.TryAcquireExclusiveAsync(
                    cancellationToken).ConfigureAwait(false);

            if (exclusiveLease is not null)
            {
                break;
            }

            // Exclusive contention may mean another startup process has
            // already completed recovery and retained shared admission.
            // Wait for any current exclusive owner to release, then inspect
            // durable state while holding a fresh compatible shared lease.
            IAsyncDisposable inspectionLease =
                await _maintenanceCoordinator.AcquireSharedAsync(
                    cancellationToken).ConfigureAwait(false);

            bool ownershipTransferred = false;

            try
            {
                VaultRestoreJournal? observedJournal =
                    await _journalStore.ReadAsync(
                        cancellationToken).ConfigureAwait(false);

                VaultRestorePreparationIntent? observedPreparationIntent = null;

                if (observedJournal is null)
                {
                    observedPreparationIntent =
                        await _journalStore.ReadPreparationIntentAsync(
                            cancellationToken).ConfigureAwait(false);
                }

                if (observedJournal is null &&
                    observedPreparationIntent is null)
                {
                    // The normal orphan check remains authoritative. A clean
                    // journal and intent read must not authorize access while
                    // unexpected or unowned restore artifacts remain.
                    _pathResolver.EnsureNoOrphanedRestoreArtifacts();

                    ownershipTransferred = true;
                    return inspectionLease;
                }
            }
            finally
            {
                if (!ownershipTransferred)
                {
                    await inspectionLease.DisposeAsync().ConfigureAwait(false);
                }
            }

            // Recovery is still required. Release shared ownership before
            // retrying exclusive acquisition.
            await Task.Delay(
                ExclusiveRetryDelay,
                cancellationToken).ConfigureAwait(false);
        }

        try
        {
            // Once exclusive ownership is acquired, recovery is a safety
            // operation and must not be interrupted by startup cancellation.
            VaultRestoreJournal? journal =
                await _journalStore.ReadAsync(
                    CancellationToken.None).ConfigureAwait(false);

            if (journal is null)
            {
                VaultRestorePreparationIntent? interruptedPreparationIntent =
                    await _journalStore.ReadPreparationIntentAsync(
                        CancellationToken.None).ConfigureAwait(false);

                if (interruptedPreparationIntent is not null)
                {
                    _logger.LogWarning(
                        "An interrupted vault restore preparation was detected. Startup is cleaning operation-owned artifacts before normal admission. OperationId: {OperationId}",
                        interruptedPreparationIntent.OperationId);

                    // Exclusive ownership is held. Cleanup must complete
                    // independently of startup cancellation.
                    await _preparationCleanupExecutor.ExecuteAsync(
                        interruptedPreparationIntent,
                        CancellationToken.None).ConfigureAwait(false);
                }

                // Recheck the no-journal boundary after cleanup. This rejects
                // any remaining unowned artifacts before shared admission.
                _pathResolver.EnsureNoOrphanedRestoreArtifacts();

                // Publish only when an actual durable preparation intent
                // was cleaned and the no-orphan boundary has been verified.
                if (interruptedPreparationIntent is not null)
                {
                    PublishObservation(
                        VaultStartupObservationCode.RestorePreparationCleanupCompleted);
                }

                return null;
            }

            if (IsTerminal(journal.Phase))
            {
                _logger.LogInformation(
                    "A terminal vault restore operation was detected. Startup is resuming operation-owned cleanup before normal admission. OperationId: {OperationId}; Phase: {Phase}",
                    journal.OperationId,
                    journal.Phase);

                await _terminalCleanupExecutor.ExecuteAsync(
                    journal,
                    CancellationToken.None).ConfigureAwait(false);

                _pathResolver.EnsureNoOrphanedRestoreArtifacts();

                // The durable terminal decision and operation-owned cleanup
                // are complete, and no orphaned restore artifacts remain.
                PublishObservation(
                    VaultStartupObservationCode.RestoreTerminalCleanupCompleted);

                return null;
            }

            _logger.LogWarning(
                "An interrupted vault restore was detected. Startup is attempting deterministic rollback. OperationId: {OperationId}; Phase: {Phase}",
                journal.OperationId,
                journal.Phase);

            VaultRestoreOperationPaths paths =
                _pathResolver.Resolve(journal);

            VaultRestoreCandidate requestedCandidate =
                await _candidateStager.RehydrateAsync(
                    paths.RequestedCandidateDirectory,
                    journal.CandidateDirectoryId,
                    journal.RequestedBackupId,
                    journal.VaultIdentity,
                    journal.RequestedCandidateDatabaseSha256,
                    CancellationToken.None).ConfigureAwait(false);

            VaultRestoreCandidate previousCandidate =
                await _candidateStager.RehydrateAsync(
                    paths.PreviousCandidateDirectory,
                    journal.PreviousCandidateDirectoryId,
                    journal.PreviousBackupId,
                    journal.VaultIdentity,
                    journal.PreviousCandidateDatabaseSha256,
                    CancellationToken.None).ConfigureAwait(false);

            VaultRestoreJournal rollbackResult =
                await _rollbackCoordinator.RollbackAsync(
                    journal,
                    requestedCandidate,
                    previousCandidate,
                    CancellationToken.None).ConfigureAwait(false);

            if (rollbackResult.Phase != VaultRestoreJournalPhase.RolledBack)
            {
                throw new InvalidOperationException(
                    "Interrupted restore recovery did not reach the RolledBack phase.");
            }

            // Verify the terminal state from durable storage, rather than
            // relying only on the returned in-memory journal snapshot.
            VaultRestoreJournal? durableJournal =
                await _journalStore.ReadAsync(
                    CancellationToken.None).ConfigureAwait(false);

            if (durableJournal is null ||
                durableJournal.OperationId != journal.OperationId ||
                durableJournal.Phase != VaultRestoreJournalPhase.RolledBack)
            {
                throw new InvalidDataException(
                    "The interrupted restore rollback was not durably completed.");
            }

            // A process may have terminated after publishing the Prepared
            // journal but before retiring its matching preparation intent.
            // Remove that intent only after the rollback journal is durable.
            VaultRestorePreparationIntent? preparationIntent =
                await _journalStore.ReadPreparationIntentAsync(
                    CancellationToken.None).ConfigureAwait(false);

            if (preparationIntent is not null)
            {
                if (preparationIntent.OperationId != journal.OperationId)
                {
                    throw new InvalidDataException(
                        "The retained preparation intent does not belong to the interrupted restore journal.");
                }

                await _journalStore.RetirePreparationIntentAsync(
                    preparationIntent,
                    durableJournal,
                    CancellationToken.None).ConfigureAwait(false);
            }

            // Rollback has reached the durable RolledBack phase and any
            // matching preparation intent has been safely retired.
            PublishObservation(
                VaultStartupObservationCode.InterruptedRestoreRollbackCompleted);

            _logger.LogInformation(
                "Interrupted vault restore recovery completed. The previous authoritative vault was restored and verified. OperationId: {OperationId}",
                journal.OperationId);
        }
        catch (Exception exception)
        {
            // Preserve only the non-secret failure classification in logs.
            // Raw exception messages and stack traces may contain internal
            // filesystem and restore-inventory diagnostic details.
            _logger.LogError(
                "Interrupted vault restore recovery failed. Normal vault access remains blocked. FailureType: {FailureType}",
                exception.GetType().Name);

            throw new InvalidOperationException(
                "An interrupted vault restore could not be recovered safely. Normal vault access remains blocked.");
        }
        finally
        {
            await exclusiveLease.DisposeAsync().ConfigureAwait(false);
        }

        // Null instructs AcquireAsync to reacquire shared admission through
        // its normal journal-inspection path after exclusive recovery.
        return null;
    }

    /// <summary>
    /// Publishes a controlled startup outcome without allowing observation
    /// delivery failures to change the restore owner's admission result.
    /// </summary>
    /// <param name="code">The non-secret startup outcome to publish.</param>
    private void PublishObservation(
        VaultStartupObservationCode code)
    {
        try
        {
            _startupObservationPublisher.Publish(
                new VaultStartupObservation(code));
        }
        catch (Exception exception)
        {
            // Do not let process-local diagnostic publication alter the
            // durable restore decision or the admission result.
            _logger.LogWarning(
                "A vault startup observation could not be published. ObservationCode: {ObservationCode}; FailureType: {FailureType}",
                code,
                exception.GetType().Name);
        }
    }

    /// <summary>
    /// Determines whether a journal phase records a durable terminal restore decision.
    /// </summary>
    /// <param name="phase">The durable phase read from the restore journal.</param>
    /// <returns>
    /// <see langword="true"/> for committed or rolled-back phases; otherwise,
    /// <see langword="false"/>.
    /// </returns>
    private static bool IsTerminal(
        VaultRestoreJournalPhase phase)
    {
        return phase is
            VaultRestoreJournalPhase.Committed or
            VaultRestoreJournalPhase.RolledBack;
    }
}
