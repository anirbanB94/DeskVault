namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Identifies the Windows security scope under which the key-recovery
/// artifacts are protected.
/// </summary>
public enum VaultBackupKeyProtectionScope
{
    /// <summary>
    /// The original Windows user context using
    /// <see cref="System.Security.Cryptography.DataProtectionScope.CurrentUser"/>.
    /// </summary>
    CurrentUser = 1
}
