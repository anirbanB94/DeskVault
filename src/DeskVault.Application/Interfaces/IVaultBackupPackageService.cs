using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;

namespace DeskVault.Application.Interfaces;

/// <summary>
/// Defines the Application-facing capability for creating a validated,
/// encrypted DeskVault backup as a versioned single-file package.
/// </summary>
/// <remarks>
/// Infrastructure owns source snapshotting, protected-artifact capture,
/// manifest validation, package serialization and atomic publication.
///
/// The package service must not expose plaintext document content,
/// encryption key material or protected key blobs through its result.
/// A successful result is returned only after the complete package has
/// been validated and published.
/// </remarks>
public interface IVaultBackupPackageService
{
    /// <summary>
    /// Creates and publishes a versioned single-file backup package
    /// beneath the supplied destination directory.
    /// </summary>
    /// <param name="destinationFilePath">
    /// The selected destination path, including the completed .dvaultbackup filename.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel package creation at supported safe boundaries.
    /// </param>
    /// <returns>The validated outcome of the package operation.</returns>
    Task<CreateVaultBackupPackageResult> CreatePackageAsync(
        string destinationFilePath,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Creates and publishes a versioned single-file backup package
    /// while reporting safe operation-stage progress.
    /// </summary>
    /// <param name="destinationFilePath">
    /// The selected destination path, including the completed .dvaultbackup filename.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel package creation at supported safe boundaries.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe backup-stage notifications.
    /// Notifications must not expose document content, key material,
    /// manifests or filesystem paths.
    /// </param>
    /// <returns>The validated outcome of the package operation.</returns>
    Task<CreateVaultBackupPackageResult> CreatePackageAsync(
        string destinationFilePath,
        CancellationToken cancellationToken,
        IProgress<VaultBackupProgress>? progress);
}