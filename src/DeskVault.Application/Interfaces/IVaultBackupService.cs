using DeskVault.Application.VaultBackup.Commands.CreateVaultBackup;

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
}
