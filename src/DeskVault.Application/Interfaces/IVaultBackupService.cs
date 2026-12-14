using DeskVault.Application.Vaults.Commands.CreateVaultBackup;

namespace DeskVault.Application.Interfaces;

/// <summary>
/// Defines the Application-facing capability for creating a validated
/// encrypted backup of the configured DeskVault vault.
/// </summary>
/// <remarks>
/// Infrastructure owns database snapshotting, protected artifact capture,
/// document coordination, integrity validation and publication.
///
/// The service must not expose plaintext document content or encryption
/// key material through its result.
///
/// A completed result may only be returned after the complete backup
/// has been validated and published. Expected operational failures
/// must be represented by the corresponding result status.
/// </remarks>
public interface IVaultBackupService
{
    /// <summary>
    /// Creates a complete encrypted vault backup beneath the supplied
    /// destination directory.
    /// </summary>
    /// <param name="destinationDirectory">
    /// The existing parent directory under which a uniquely named
    /// completed backup directory will be published.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel backup creation at supported safe
    /// operation boundaries.
    /// </param>
    /// <returns>
    /// The validated outcome of the backup operation.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents a completed backup from
    /// being published.
    /// </exception>
    Task<CreateVaultBackupResult> CreateAsync(
        string destinationDirectory,
        CancellationToken cancellationToken = default);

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
    /// Notifications must not expose document content, key material,
    /// manifests or filesystem paths.
    /// </param>
    /// <returns>
    /// The validated outcome of the backup operation.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents a completed backup from
    /// being published.
    /// </exception>
    Task<CreateVaultBackupResult> CreateAsync(
        string destinationDirectory,
        CancellationToken cancellationToken,
        IProgress<VaultBackupProgress>? progress);

    /// <summary>
    /// Creates a complete encrypted vault backup using a caller-reserved
    /// backup identity. This is used when a durable operation must know the
    /// identity before backup filesystem artifacts are created.
    /// </summary>
    /// <param name="destinationDirectory">
    /// The existing parent directory under which the completed backup is published.
    /// </param>
    /// <param name="backupId">
    /// The non-empty identity used for both staging and published backup names.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel backup creation at supported safe boundaries.
    /// </param>
    /// <returns>
    /// The validated outcome of the backup operation.
    /// </returns>
    Task<CreateVaultBackupResult> CreateWithIdAsync(
        string destinationDirectory,
        Guid backupId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates a complete encrypted vault backup using a caller-reserved
    /// backup identity while reporting meaningful operation-stage progress.
    /// </summary>
    /// <param name="destinationDirectory">
    /// The existing parent directory under which the completed backup is published.
    /// </param>
    /// <param name="backupId">
    /// The non-empty identity used for both staging and published backup names.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel backup creation at supported safe boundaries.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe backup-stage notifications.
    /// Notifications must not expose document content, key material,
    /// manifests or filesystem paths.
    /// </param>
    /// <returns>
    /// The validated outcome of the backup operation.
    /// </returns>
    Task<CreateVaultBackupResult> CreateWithIdAsync(
        string destinationDirectory,
        Guid backupId,
        CancellationToken cancellationToken,
        IProgress<VaultBackupProgress>? progress);
}
