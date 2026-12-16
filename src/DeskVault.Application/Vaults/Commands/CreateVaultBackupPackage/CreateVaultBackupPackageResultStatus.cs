namespace DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;

/// <summary>
/// Defines the possible outcomes of a versioned single-file
/// vault-backup package operation.
/// </summary>
public enum CreateVaultBackupPackageResultStatus
{
    /// <summary>
    /// The complete package was validated and published successfully.
    /// </summary>
    Completed = 0,

    /// <summary>
    /// The operation was cancelled without publishing an incomplete package.
    /// </summary>
    Cancelled = 1,

    /// <summary>
    /// The current vault contains missing, inconsistent or otherwise
    /// invalid source state that prevents safe package creation.
    /// </summary>
    InvalidSourceState = 2,

    /// <summary>
    /// The requested destination does not satisfy the supported
    /// package-destination requirements.
    /// </summary>
    UnsupportedDestination = 3,

    /// <summary>
    /// A required filesystem, persistence or security operation failed
    /// and prevented successful package publication.
    /// </summary>
    IoOrSecurityFailure = 4
}