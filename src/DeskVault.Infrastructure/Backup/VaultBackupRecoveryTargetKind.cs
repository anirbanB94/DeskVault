namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Identifies the Windows security context required to recover a vault backup.
/// </summary>
/// <remarks>
/// The initial backup format supports recovery under the original Windows
/// DPAPI CurrentUser security context only.
///
/// Copying DPAPI-protected key artifacts to an unrelated Windows profile
/// or device does not establish that those artifacts can be unprotected.
/// Additional recovery targets require a separately protected recovery
/// representation and an explicit versioned contract extension.
/// </remarks>
public enum VaultBackupRecoveryTargetKind
{
    /// <summary>
    /// Requires the original Windows DPAPI CurrentUser security context
    /// that protected the canonical document and database key artifacts.
    /// </summary>
    OriginalWindowsDpapiCurrentUser = 1
}
