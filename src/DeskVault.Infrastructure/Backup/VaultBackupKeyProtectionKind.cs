namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Identifies the protection mechanism used by the key-recovery artifacts
/// included in a vault backup.
/// </summary>
public enum VaultBackupKeyProtectionKind
{
    /// <summary>
    /// Windows Data Protection API (DPAPI).
    /// </summary>
    WindowsDpapi = 1
}
