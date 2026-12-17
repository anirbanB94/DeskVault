namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Identifies controlled presentation descriptions for health findings.
/// </summary>
/// <remarks>
/// Presentation identifiers allow the UI to map known-safe descriptions
/// without accepting arbitrary source-provided text.
/// </remarks>
public enum VaultHealthPresentationId
{
    /// <summary>
    /// Presentation for a verified database integrity failure.
    /// </summary>
    DatabaseIntegrityFailure = 1,

    /// <summary>
    /// Presentation for unavailable database evidence.
    /// </summary>
    DatabaseEvidenceUnavailable = 2,

    /// <summary>
    /// Presentation for unavailable strict database-key retrieval.
    /// </summary>
    DatabaseKeyUnavailable = 3,

    /// <summary>
    /// Presentation for a missing document artifact.
    /// </summary>
    DocumentArtifactMissing = 10,

    /// <summary>
    /// Presentation for an orphaned document artifact.
    /// </summary>
    DocumentArtifactOrphaned = 11,

    /// <summary>
    /// Presentation for an unreadable document artifact.
    /// </summary>
    DocumentArtifactUnreadable = 12,

    /// <summary>
    /// Presentation for a document artifact path or ownership mismatch.
    /// </summary>
    DocumentArtifactPathMismatch = 13,

    /// <summary>
    /// Presentation for a document artifact content mismatch.
    /// </summary>
    DocumentArtifactContentMismatch = 14,

    /// <summary>
    /// Presentation for an artifact that could not be associated reliably.
    /// </summary>
    DocumentArtifactUnassociated = 15,

    /// <summary>
    /// Presentation for a retained plaintext migration backup.
    /// </summary>
    ResidualPlaintextMigrationBackup = 20,

    /// <summary>
    /// Presentation for ambiguous migration evidence.
    /// </summary>
    AmbiguousMigrationArtifact = 21,

    /// <summary>
    /// Presentation for an unexpected restore lifecycle state.
    /// </summary>
    UnexpectedRestoreLifecycleState = 30,

    /// <summary>
    /// Presentation for unavailable restore lifecycle evidence.
    /// </summary>
    RestoreLifecycleEvidenceUnavailable = 31
}
