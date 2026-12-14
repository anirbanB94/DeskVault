namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Indicates that a backup declares a recovery target that the current
/// DeskVault restore implementation does not support.
/// </summary>
/// <remarks>
/// This exception is reserved for a syntactically readable recovery-target
/// declaration that differs from the supported Windows DPAPI CurrentUser
/// target. General manifest corruption remains an InvalidDataException.
/// </remarks>
internal sealed class UnsupportedVaultBackupRecoveryTargetException : Exception
{
    /// <summary>
    /// Initializes the exception for an unsupported backup recovery target.
    /// </summary>
    public UnsupportedVaultBackupRecoveryTargetException()
        : base(
            "The selected vault backup requires an unsupported recovery target.")
    {
    }
}