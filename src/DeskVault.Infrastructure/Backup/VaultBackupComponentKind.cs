namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Identifies a protected component in a DeskVault vault backup.
/// </summary>
public enum VaultBackupComponentKind
{
    /// <summary>
    /// The consistency-preserving encrypted SQLite database snapshot.
    /// </summary>
    DatabaseSnapshot = 1,

    /// <summary>
    /// A canonical encrypted document artifact identified by document ID.
    /// </summary>
    DocumentArtifact = 2,

    /// <summary>
    /// The protected recovery component for the document-encryption key.
    /// </summary>
    DocumentEncryptionKeyRecovery = 3,

    /// <summary>
    /// The protected recovery component for the database-encryption key.
    /// </summary>
    DatabaseEncryptionKeyRecovery = 4
}
