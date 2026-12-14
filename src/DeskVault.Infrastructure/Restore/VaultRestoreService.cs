using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Infrastructure.Services;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Runtime.ExceptionServices;
using System.Security;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Orchestrates complete vault restoration from a validated encrypted backup.
/// </summary>
/// <remarks>
/// The operation preparer acquires and retains exclusive whole-vault
/// maintenance ownership while it stages the requested candidate and the
/// previous authoritative state.
///
/// This service retains that lease while promoting, verifying and, when
/// necessary, rolling back the canonical vault. It returns success only
/// after the durable journal reaches Committed. A failed rollback or an
/// unreadable operation journal produces RecoveryRequired.
///
/// The service does not retrieve or provision encryption keys itself.
/// Key recovery and candidate validation remain in their dedicated
/// Infrastructure components.
/// </remarks>
internal sealed class VaultRestoreService : IVaultRestoreService
{
    private readonly VaultRestoreOperationPreparer _operationPreparer;
    private readonly VaultRestoreComponentPromotionCoordinator _promotionCoordinator;
    private readonly VaultRestorePostPromotionVerifier _postPromotionVerifier;
    private readonly VaultRestoreRollbackCoordinator _rollbackCoordinator;
    private readonly VaultRestoreJournalStore _journalStore;
    private readonly VaultRestoreTerminalCleanupExecutor _terminalCleanupExecutor;
    private readonly ILogger<VaultRestoreService> _logger;

    /// <summary>
    /// Initializes the restore orchestrator with the preparation,
    /// promotion, verification and rollback capabilities.
    /// </summary>
    /// <param name="operationPreparer">
    /// Acquires exclusive maintenance ownership and prepares both restore
    /// candidates and their durable operation journal.
    /// </param>
    /// <param name="promotionCoordinator">
    /// Performs the journaled canonical component promotion.
    /// </param>
    /// <param name="postPromotionVerifier">
    /// Verifies the complete promoted vault before it can be committed.
    /// </param>
    /// <param name="rollbackCoordinator">
    /// Restores and verifies the previous authoritative vault after failure.
    /// </param>
    /// <param name="journalStore">
    /// Reads and durably advances the operation journal.
    /// </param>
    /// <param name="terminalCleanupExecutor">
    /// Performs cleanup after a durable terminal restore decision.
    /// </param>
    /// <param name="logger">
    /// Records deferred cleanup without exposing internal diagnostics.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// A required dependency is null.
    /// </exception>
    public VaultRestoreService(
        VaultRestoreOperationPreparer operationPreparer,
        VaultRestoreComponentPromotionCoordinator promotionCoordinator,
        VaultRestorePostPromotionVerifier postPromotionVerifier,
        VaultRestoreRollbackCoordinator rollbackCoordinator,
        VaultRestoreJournalStore journalStore,
        VaultRestoreTerminalCleanupExecutor terminalCleanupExecutor,
        ILogger<VaultRestoreService> logger)
    {
        ArgumentNullException.ThrowIfNull(operationPreparer);
        ArgumentNullException.ThrowIfNull(promotionCoordinator);
        ArgumentNullException.ThrowIfNull(postPromotionVerifier);
        ArgumentNullException.ThrowIfNull(rollbackCoordinator);
        ArgumentNullException.ThrowIfNull(journalStore);
        ArgumentNullException.ThrowIfNull(terminalCleanupExecutor);
        ArgumentNullException.ThrowIfNull(logger);

        _operationPreparer = operationPreparer;
        _promotionCoordinator = promotionCoordinator;
        _postPromotionVerifier = postPromotionVerifier;
        _rollbackCoordinator = rollbackCoordinator;
        _journalStore = journalStore;
        _terminalCleanupExecutor = terminalCleanupExecutor;
        _logger = logger;
    }

    /// <inheritdoc />
    public Task<RestoreVaultResult> RestoreAsync(
        string backupDirectory,
        CancellationToken cancellationToken = default)
    {
        return RestoreAsync(
            backupDirectory,
            cancellationToken,
            progress: null);
    }

    /// <inheritdoc />
    public async Task<RestoreVaultResult> RestoreAsync(
        string backupDirectory,
        CancellationToken cancellationToken,
        IProgress<RestoreVaultProgress>? progress)
    {
        if (string.IsNullOrWhiteSpace(backupDirectory))
        {
            return RestoreVaultResult.Rejected();
        }

        VaultRestorePreparedOperation? preparedOperation = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Preparation acquires exclusive maintenance ownership before
            // inspecting or changing authoritative canonical components.
            preparedOperation =
                await _operationPreparer.PrepareAsync(
                    backupDirectory,
                    cancellationToken,
                    progress).ConfigureAwait(false);

            if (preparedOperation is null)
            {
                return RestoreVaultResult.ActiveSessionsRemain();
            }

            return await ExecutePreparedRestoreAsync(
                preparedOperation,
                cancellationToken,
                progress).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // When preparation did not transfer ownership to this service,
            // the preparer remains responsible for releasing its lease and
            // cleaning any candidate directories it created.
            if (preparedOperation is null)
            {
                return MapPreparationFailureAndLog(exception);
            }

            return await ResolvePreparedOperationFailureAsync(
                preparedOperation,
                exception,
                progress).ConfigureAwait(false);
        }
        finally
        {
            if (preparedOperation is not null)
            {
                // The prepared operation owns the exclusive maintenance
                // lease. Release it only after a terminal journal state has
                // been established or recovery has been required.
                try
                {
                    await preparedOperation.DisposeAsync().ConfigureAwait(false);
                }
                catch (Exception exception)
                {
                    LogRestoreFailure(
                        LogLevel.Error,
                        exception,
                        "restore.release-maintenance-lease");

                    throw;
                }
            }
        }
    }

    /// <summary>
    /// Executes component promotion, post-promotion verification and
    /// durable commit while the prepared operation retains its lease.
    /// </summary>
    /// <param name="preparedOperation">
    /// The fully prepared operation and its exclusive maintenance lease.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used at supported promotion and verification boundaries.
    /// </param>
    /// <returns>
    /// The completed restore result after the Committed phase is durable.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// A component coordinator returns an unexpected journal phase.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation is observed before the operation reaches its commit point.
    /// </exception>
    private async Task<RestoreVaultResult> ExecutePreparedRestoreAsync(
        VaultRestorePreparedOperation preparedOperation,
        CancellationToken cancellationToken,
        IProgress<RestoreVaultProgress>? progress)
    {
        VaultOperationProgressReporter.ReportSafely(
            progress,
            new RestoreVaultProgress(
                RestoreVaultProgressStage.PromotingComponents,
                canCancel: true),
            _logger,
            operationName: "Vault restore",
            stageName: nameof(RestoreVaultProgressStage.PromotingComponents));

        VaultRestoreJournal currentJournal =
            await _promotionCoordinator.PromoteAsync(
                preparedOperation.Journal,
                preparedOperation.RequestedCandidate,
                preparedOperation.PreviousCandidate,
                cancellationToken).ConfigureAwait(false);

        if (currentJournal.Phase !=
            VaultRestoreJournalPhase.DatabaseKeyPromoted)
        {
            throw new InvalidOperationException(
                "Component promotion did not reach its expected durable completion phase.");
        }

        currentJournal =
            await AdvanceJournalAsync(
                currentJournal,
                VaultRestoreJournalPhase.PostPromotionVerificationStarted,
                cancellationToken).ConfigureAwait(false);

        VaultOperationProgressReporter.ReportSafely(
            progress,
            new RestoreVaultProgress(
                RestoreVaultProgressStage.VerifyingRestoredVault,
                canCancel: true),
            _logger,
            operationName: "Vault restore",
            stageName: nameof(RestoreVaultProgressStage.VerifyingRestoredVault));

        await _postPromotionVerifier.VerifyAsync(
            currentJournal,
            preparedOperation.RequestedCandidate,
            preparedOperation.Paths,
            cancellationToken).ConfigureAwait(false);

        cancellationToken.ThrowIfCancellationRequested();

        currentJournal =
            await AdvanceJournalAsync(
                currentJournal,
                VaultRestoreJournalPhase.PostPromotionVerified,
                cancellationToken).ConfigureAwait(false);

        // Once post-promotion verification has passed and its result is
        // durable, commit must not be abandoned because a late cancellation
        // arrived between verification and the terminal journal write.
        VaultOperationProgressReporter.ReportSafely(
            progress,
            new RestoreVaultProgress(
                RestoreVaultProgressStage.CommittingRestore,
                canCancel: false),
            _logger,
            operationName: "Vault restore",
            stageName: nameof(RestoreVaultProgressStage.CommittingRestore));

        currentJournal =
            await AdvanceJournalAsync(
                currentJournal,
                VaultRestoreJournalPhase.Committed,
                CancellationToken.None).ConfigureAwait(false);

        if (currentJournal.Phase !=
            VaultRestoreJournalPhase.Committed)
        {
            throw new InvalidOperationException(
                "The restore operation did not reach its durable commit phase.");
        }

        await TryExecuteTerminalCleanupAsync(
            currentJournal).ConfigureAwait(false);

        return RestoreVaultResult.Completed(
            currentJournal.RequestedBackupId);
    }

    /// <summary>
    /// Resolves a failed prepared operation by inspecting the durable journal
    /// and restoring the previous candidate when the operation is not committed.
    /// </summary>
    /// <param name="preparedOperation">
    /// The operation retaining exclusive maintenance ownership.
    /// </param>
    /// <param name="originalFailure">
    /// The failure that interrupted promotion or verification.
    /// </param>
    /// <returns>
    /// A result representing completion, safe cancellation, rejection,
    /// verified rollback or a recovery-required state.
    /// </returns>
    private async Task<RestoreVaultResult> ResolvePreparedOperationFailureAsync(
        VaultRestorePreparedOperation preparedOperation,
        Exception originalFailure,
        IProgress<RestoreVaultProgress>? progress)
    {
        Guid requestedBackupId =
            preparedOperation.Journal.RequestedBackupId;


        VaultRestoreJournal? currentJournal;

        try
        {
            // Never use the caller's cancelled token to inspect or recover
            // the durable state after an operation has been prepared.
            currentJournal =
                await _journalStore.ReadAsync(
                    CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception journalReadException)
        {
            LogOriginalRestoreFailure(
                originalFailure,
                LogLevel.Error,
                "restore.execute");

            LogRestoreFailure(
                LogLevel.Error,
                journalReadException,
                "restore.recovery.read-journal");

            return RestoreVaultResult.RecoveryRequired(
                requestedBackupId);
        }

        if (currentJournal is null ||
            currentJournal.OperationId !=
                preparedOperation.Journal.OperationId)
        {
            LogOriginalRestoreFailure(
                originalFailure,
                LogLevel.Error,
                "restore.execute");

            LogRestoreFailure(
                LogLevel.Error,
                "InvalidOrMismatchedJournal",
                "restore.recovery.validate-journal");

            return RestoreVaultResult.RecoveryRequired(
                requestedBackupId);
        }

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.Committed)
        {
            LogOriginalRestoreFailure(
                originalFailure,
                LogLevel.Warning,
                "restore.recovery.confirm-committed");

            await TryExecuteTerminalCleanupAsync(
                currentJournal).ConfigureAwait(false);

            return RestoreVaultResult.Completed(
                requestedBackupId);
        }

        if (currentJournal.Phase ==
            VaultRestoreJournalPhase.RolledBack)
        {
            LogOriginalRestoreFailure(
                originalFailure,
                LogLevel.Error,
                "restore.execute");

            await TryExecuteTerminalCleanupAsync(
                currentJournal).ConfigureAwait(false);

            return originalFailure is OperationCanceledException
                ? RestoreVaultResult.Cancelled()
                : RestoreVaultResult.RolledBack(requestedBackupId);
        }

        bool promotionHadStarted =
            currentJournal.Phase !=
            VaultRestoreJournalPhase.Prepared;

        if (promotionHadStarted)
        {
            VaultOperationProgressReporter.ReportSafely(
                progress,
                new RestoreVaultProgress(
                    RestoreVaultProgressStage.RollingBack,
                    canCancel: false),
                _logger,
                operationName: "Vault restore",
                stageName: nameof(RestoreVaultProgressStage.RollingBack));
        }

        try
        {
            // Rollback is a safety operation. It must not be interrupted
            // by the token that cancelled or failed the requested restore.
            await _rollbackCoordinator.RollbackAsync(
                currentJournal,
                preparedOperation.RequestedCandidate,
                preparedOperation.PreviousCandidate,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception rollbackException)
        {
            LogOriginalRestoreFailure(
                originalFailure,
                LogLevel.Error,
                "restore.execute");

            LogRestoreFailure(
                LogLevel.Error,
                rollbackException,
                "restore.rollback");

            // A failed rollback cannot establish that the previous vault
            // remains authoritative. Keep the caller on the recovery-required
            // path without exposing internal rollback diagnostics.
            return RestoreVaultResult.RecoveryRequired(
                requestedBackupId);
        }

        VaultRestoreJournal? terminalJournal;

        try
        {
            terminalJournal =
                await _journalStore.ReadAsync(
                    CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception terminalJournalReadException)
        {
            LogOriginalRestoreFailure(
                originalFailure,
                LogLevel.Error,
                "restore.execute");

            LogRestoreFailure(
                LogLevel.Error,
                terminalJournalReadException,
                "restore.recovery.read-terminal-journal");

            return RestoreVaultResult.RecoveryRequired(
                requestedBackupId);
        }

        if (terminalJournal is null ||
            terminalJournal.OperationId !=
                preparedOperation.Journal.OperationId)
        {
            LogOriginalRestoreFailure(
                originalFailure,
                LogLevel.Error,
                "restore.execute");

            LogRestoreFailure(
                LogLevel.Error,
                "InvalidOrMismatchedTerminalJournal",
                "restore.recovery.validate-terminal-journal");

            return RestoreVaultResult.RecoveryRequired(
                requestedBackupId);
        }

        if (terminalJournal.Phase ==
            VaultRestoreJournalPhase.Committed)
        {
            LogOriginalRestoreFailure(
                originalFailure,
                LogLevel.Warning,
                "restore.recovery.confirm-committed");

            await TryExecuteTerminalCleanupAsync(
                terminalJournal).ConfigureAwait(false);

            return RestoreVaultResult.Completed(
                requestedBackupId);
        }

        if (terminalJournal.Phase !=
            VaultRestoreJournalPhase.RolledBack)
        {
            LogOriginalRestoreFailure(
                originalFailure,
                LogLevel.Error,
                "restore.execute");

            LogRestoreFailure(
                LogLevel.Error,
                "UnexpectedTerminalJournalPhase",
                "restore.recovery.validate-terminal-journal");

            return RestoreVaultResult.RecoveryRequired(
                requestedBackupId);
        }

        LogOriginalRestoreFailure(
            originalFailure,
            LogLevel.Error,
            "restore.execute");

        await TryExecuteTerminalCleanupAsync(
            terminalJournal).ConfigureAwait(false);

        if (originalFailure is OperationCanceledException)
        {
            return RestoreVaultResult.Cancelled();
        }

        // A failure while the journal was still Prepared occurred before
        // canonical promotion. The rollback coordinator has verified that
        // the previous authoritative vault remains usable.
        if (!promotionHadStarted)
        {
            return MapPreparationFailure(originalFailure);
        }

        return RestoreVaultResult.RolledBack(
            requestedBackupId);
    }

    /// <summary>
    /// Attempts terminal cleanup without changing an established restore result.
    /// </summary>
    /// <param name="terminalJournal">The durable terminal operation journal.</param>
    /// <returns>A task representing the best-effort cleanup attempt.</returns>
    private async Task TryExecuteTerminalCleanupAsync(
        VaultRestoreJournal terminalJournal)
    {
        try
        {
            await _terminalCleanupExecutor.ExecuteAsync(
                terminalJournal,
                CancellationToken.None).ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            // The durable terminal decision remains authoritative. The persisted
            // cleanup plan and journal allow a later recovery attempt to resume.
            _logger.LogWarning(
                "Terminal restore cleanup was deferred. OperationId: {OperationId}; Phase: {Phase}; FailureType: {FailureType}",
                terminalJournal.OperationId,
                terminalJournal.Phase,
                exception.GetType().Name);
        }
    }
    /// <summary>
    /// Persists one permitted journal transition with a non-decreasing
    /// UTC timestamp.
    /// </summary>
    /// <param name="currentJournal">
    /// The current durable journal state.
    /// </param>
    /// <param name="nextPhase">
    /// The permitted next phase.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used before the journal's atomic replacement boundary.
    /// </param>
    /// <returns>
    /// The newly persisted journal state.
    /// </returns>
    private Task<VaultRestoreJournal> AdvanceJournalAsync(
        VaultRestoreJournal currentJournal,
        VaultRestoreJournalPhase nextPhase,
        CancellationToken cancellationToken)
    {
        DateTimeOffset updatedAtUtc =
            DateTimeOffset.UtcNow;

        if (updatedAtUtc < currentJournal.UpdatedAtUtc)
        {
            // The timestamp is diagnostic metadata. A local clock adjustment
            // must not make the journal appear to move backwards.
            updatedAtUtc =
                currentJournal.UpdatedAtUtc;
        }

        VaultRestoreJournal nextJournal =
            currentJournal.TransitionTo(
                nextPhase,
                updatedAtUtc);

        return _journalStore.PersistTransitionAsync(
            currentJournal,
            nextJournal,
            cancellationToken);
    }

    /// <summary>
    /// Maps and logs a failure raised before the restore operation transfers
    /// exclusive maintenance ownership to this service.
    /// </summary>
    private RestoreVaultResult MapPreparationFailureAndLog(
        Exception exception)
    {
        RestoreVaultResult result =
            MapPreparationFailure(exception);

        if (result.Status == RestoreVaultResultStatus.Cancelled)
        {
            return result;
        }

        LogRestoreFailure(
            result.Status == RestoreVaultResultStatus.Rejected
                ? LogLevel.Warning
                : LogLevel.Error,
            exception,
            "restore.prepare");

        return result;
    }

    /// <summary>
    /// Logs an original restore execution failure after its durable outcome
    /// has been established. Expected cancellation is not an error.
    /// </summary>
    private void LogOriginalRestoreFailure(
        Exception originalFailure,
        LogLevel level,
        string restoreStage)
    {
        if (originalFailure is OperationCanceledException)
        {
            return;
        }

        LogRestoreFailure(
            level,
            originalFailure,
            restoreStage);
    }

    /// <summary>
    /// Logs a restore failure using only controlled diagnostic metadata.
    /// </summary>
    private void LogRestoreFailure(
        LogLevel level,
        Exception exception,
        string restoreStage)
    {
        ArgumentNullException.ThrowIfNull(exception);

        LogRestoreFailure(
            level,
            exception.GetType().Name,
            restoreStage,
            exception.HResult);
    }

    /// <summary>
    /// Logs a restore failure without attaching exception messages or paths.
    /// </summary>
    private void LogRestoreFailure(
        LogLevel level,
        string failureType,
        string restoreStage,
        int? failureHResult = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(failureType);
        ArgumentException.ThrowIfNullOrWhiteSpace(restoreStage);

        _logger.Log(
            level,
            "{SafeMessage} OperationCode={OperationCode} FailureType={FailureType} RestoreStage={RestoreStage} FailureHResult={FailureHResult}.",
            LogMessages.VaultRestoreOperationFailed,
            DiagnosticOperationCodes.VaultRestoreOperationFailure,
            failureType,
            restoreStage,
            failureHResult);
    }

    /// <summary>
    /// Converts failures that occur before a prepared operation is returned
    /// into safe Application-facing result statuses.
    /// </summary>
    /// <param name="exception">
    /// The failure raised during input validation or operation preparation.
    /// </param>
    /// <returns>
    /// A generic result that does not expose exception details or filesystem paths.
    /// </returns>
    internal static RestoreVaultResult MapPreparationFailure(
        Exception exception)
    {
        return exception switch
        {
            VaultRestorePreparationRecoveryRequiredException =>
                RestoreVaultResult.RecoveryRequired(),

            UnsupportedVaultBackupRecoveryTargetException =>
                RestoreVaultResult.Rejected(
                    RestoreVaultFailureReason.UnsupportedRecoveryTarget),

            VaultKeyRecoveryPrerequisiteUnavailableException =>
                RestoreVaultResult.Rejected(
                    RestoreVaultFailureReason.RecoveryPrerequisiteUnavailable),

            OperationCanceledException =>
                RestoreVaultResult.Cancelled(),

            ArgumentException =>
                RestoreVaultResult.Rejected(),

            InvalidDataException =>
                RestoreVaultResult.Rejected(),

            FileNotFoundException =>
                RestoreVaultResult.Rejected(),

            DirectoryNotFoundException =>
                RestoreVaultResult.Rejected(),

            CryptographicException =>
                RestoreVaultResult.Rejected(),

            UnauthorizedAccessException =>
                RestoreVaultResult.Failed(),

            SecurityException =>
                RestoreVaultResult.Failed(),

            Win32Exception =>
                RestoreVaultResult.Failed(),

            IOException =>
                RestoreVaultResult.Failed(),

            _ =>
                RethrowUnexpectedFailure(exception)
        };
    }

    /// <summary>
    /// Rethrows an unexpected preparation failure while preserving its
    /// original exception stack trace.
    /// </summary>
    /// <param name="exception">
    /// The unexpected failure that would otherwise be mapped to Failed.
    /// </param>
    /// <returns>
    /// This method never returns.
    /// </returns>
    private static RestoreVaultResult RethrowUnexpectedFailure(
        Exception exception)
    {
        ExceptionDispatchInfo
            .Capture(exception)
            .Throw();

        return RestoreVaultResult.Failed();
    }
}
