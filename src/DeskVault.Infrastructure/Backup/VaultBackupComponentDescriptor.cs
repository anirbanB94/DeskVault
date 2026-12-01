namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Describes one protected component included in a vault backup.
/// </summary>
/// <remarks>
/// Relative paths use forward-slash separators independently of the
/// operating system.
///
/// Document identity is represented by DocumentId. Key identity is
/// represented by KeyId and KeyVersion, with the component kind defining
/// the expected key purpose.
///
/// Legacy encryption keys retain KeyVersion zero.
/// </remarks>
public sealed record VaultBackupComponentDescriptor
{
    /// <summary>
    /// Gets the logical type of the backup component.
    /// </summary>
    public VaultBackupComponentKind Kind { get; init; }

    /// <summary>
    /// Gets the component location relative to the backup root.
    /// </summary>
    /// <remarks>
    /// Absolute paths, traversal segments and ambiguous path representations
    /// are prohibited by the backup manifest validation contract.
    /// </remarks>
    public string RelativePath { get; init; } = string.Empty;

    /// <summary>
    /// Gets the exact stored component size in bytes.
    /// </summary>
    public long SizeBytes { get; init; }

    /// <summary>
    /// Gets the SHA-256 digest of the exact stored component bytes,
    /// represented as 64 hexadecimal characters.
    /// </summary>
    /// <remarks>
    /// This digest provides component-integrity evidence against the
    /// descriptor. It is not a digital signature or independent proof
    /// that the manifest itself is authentic.
    /// </remarks>
    public string Sha256 { get; init; } = string.Empty;

    /// <summary>
    /// Gets the document identifier for a document-artifact component.
    /// </summary>
    public Guid? DocumentId { get; init; }

    /// <summary>
    /// Gets the non-secret key-lineage identifier for a key-recovery component.
    /// </summary>
    public Guid? KeyId { get; init; }

    /// <summary>
    /// Gets the key lifecycle version for a key-recovery component.
    /// </summary>
    /// <remarks>
    /// Version zero represents an existing legacy key artifact.
    /// Positive values represent versioned key material.
    /// </remarks>
    public int? KeyVersion { get; init; }
}
