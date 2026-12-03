namespace DeskVault.Application.VaultBackup.Commands.CreateVaultBackup;

/// <summary>
/// Defines the possible outcomes of a vault backup operation.
/// </summary>
public enum CreateVaultBackupResultStatus
{
    /// <summary>
    /// The complete backup was validated and published successfully.
    /// </summary>
    Completed = 0,

    /// <summary>
    /// The backup operation was cancelled without publishing
    /// an incomplete backup as completed.
    /// </summary>
    Cancelled = 1,

    /// <summary>
    /// The current vault contains missing, inconsistent or otherwise
    /// invalid source state that prevents safe backup creation.
    /// </summary>
    InvalidSourceState = 2,

    /// <summary>
    /// The requested destination does not satisfy the supported
    /// backup destination requirements.
    /// </summary>
    UnsupportedDestination = 3,

    /// <summary>
    /// A required filesystem, persistence or security operation
    /// failed and prevented successful backup publication.
    /// </summary>
    IoOrSecurityFailure = 4
}
