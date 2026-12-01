namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Describes the protection mechanism and scope required to recover the
/// protected encryption-key artifacts contained in a vault backup.
///
/// This metadata does not contain encryption keys or plaintext key material.
/// It describes the protection context of the original protected artifacts.
/// </summary>
public sealed record VaultBackupKeyRecoveryMetadata
{
    /// <summary>
    /// The current key-recovery metadata schema version.
    /// </summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>
    /// Gets the key-recovery metadata schema version.
    /// </summary>
    public int FormatVersion { get; init; } = CurrentFormatVersion;

    /// <summary>
    /// Gets the protection mechanism used for the original key artifacts.
    /// </summary>
    public VaultBackupKeyProtectionKind ProtectionKind { get; init; }
        = VaultBackupKeyProtectionKind.WindowsDpapi;

    /// <summary>
    /// Gets the protection scope used for the original key artifacts.
    /// </summary>
    public VaultBackupKeyProtectionScope ProtectionScope { get; init; }
        = VaultBackupKeyProtectionScope.CurrentUser;
}
