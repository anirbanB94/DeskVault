using DeskVault.Application.Vaults.Commands.RestoreVault;

namespace DeskVault.Application.Interfaces;

/// <summary>
/// Defines the Application-facing capability for restoring a DeskVault
/// vault from a previously published encrypted backup.
/// </summary>
/// <remarks>
/// Infrastructure owns backup validation, protected-key recovery,
/// candidate staging, database initialization, maintenance exclusion,
/// authority promotion, rollback and interrupted-restore recovery.
///
/// The service must not expose plaintext document content or encryption
/// key material through its result.
///
/// A completed result may only be returned after the complete candidate
/// has been validated, promoted and verified as the authoritative vault.
/// Expected operational outcomes must be represented by their corresponding
/// result status.
/// </remarks>
public interface IVaultRestoreService
{
    /// <summary>
    /// Restores the configured DeskVault vault from a published encrypted
    /// backup directory.
    /// </summary>
    /// <param name="backupDirectory">
    /// The existing directory containing the complete published backup set.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel restoration at supported safe operation
    /// boundaries.
    /// </param>
    /// <returns>
    /// The outcome of backup validation and the requested restore operation.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents the restore operation from
    /// reaching a safe terminal state.
    /// </exception>
    Task<RestoreVaultResult> RestoreAsync(
        string backupDirectory,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Restores the configured DeskVault vault from a published encrypted
    /// backup directory while reporting meaningful operation-stage progress.
    /// </summary>
    /// <param name="backupDirectory">
    /// The existing directory containing the complete published backup set.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel restoration at supported safe operation
    /// boundaries.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe restore-stage notifications.
    /// Notifications must not expose document content, key material,
    /// restore-journal contents or filesystem paths.
    /// </param>
    /// <returns>
    /// The outcome of backup validation and the requested restore operation.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents the restore operation from
    /// reaching a safe terminal state.
    /// </exception>
    Task<RestoreVaultResult> RestoreAsync(
        string backupDirectory,
        CancellationToken cancellationToken,
        IProgress<RestoreVaultProgress>? progress);
}
