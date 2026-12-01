namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Represents the versioned descriptor for a complete DeskVault backup.
/// </summary>
/// <remarks>
/// The manifest describes the relationship between the encrypted database
/// snapshot, canonical encrypted document artifacts and both protected
/// key-recovery components.
///
/// VaultIdentity is derived from the document and database key lineage
/// identifiers. It is independent of the backup identifier and component
/// storage paths.
///
/// The manifest contains no plaintext document or encryption key material.
/// </remarks>
public sealed record VaultBackupManifest
{
    /// <summary>
    /// Gets the current supported manifest format version.
    /// </summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>
    /// Gets the backup descriptor format version.
    /// </summary>
    public int FormatVersion { get; init; } = CurrentFormatVersion;

    /// <summary>
    /// Gets the unique identifier of this backup.
    /// </summary>
    public Guid BackupId { get; init; }

    /// <summary>
    /// Gets the stable logical identity derived from both key lineages.
    /// </summary>
    public string VaultIdentity { get; init; } = string.Empty;

    /// <summary>
    /// Gets the UTC creation timestamp of the backup.
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>
    /// Gets the Windows security context required for recovery.
    /// </summary>
    public VaultBackupRecoveryTargetKind RecoveryTarget { get; init; }

    /// <summary>
    /// Gets the protection metadata required to interpret the key-recovery
    /// components included in this backup.
    /// </summary>
    public VaultBackupKeyRecoveryMetadata KeyRecovery { get; init; } = new();

    /// <summary>
    /// Gets the complete declared inventory of backup components.
    /// </summary>
    public IReadOnlyList<VaultBackupComponentDescriptor> Components { get; init; } = [];
}
