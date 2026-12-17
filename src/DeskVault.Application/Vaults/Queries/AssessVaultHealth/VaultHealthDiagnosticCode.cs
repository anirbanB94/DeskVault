namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Defines stable, controlled diagnostic codes supported by
/// the vault-health capability.
/// </summary>
/// <remarks>
/// These identifiers must never contain arbitrary provider output,
/// exception messages, paths, document identities or protected data.
/// </remarks>
public enum VaultHealthDiagnosticCode
{
    /// <summary>
    /// The active encrypted database integrity check established
    /// an integrity failure.
    /// </summary>
    DatabaseIntegrityCheckFailed = 1,

    /// <summary>
    /// The active encrypted database could not be accessed reliably.
    /// </summary>
    DatabaseAccessUnavailable = 2,

    /// <summary>
    /// Strict retrieval of the established database encryption key
    /// was unavailable.
    /// </summary>
    DatabaseKeyUnavailable = 3,

    /// <summary>
    /// The database integrity check could not complete reliably.
    /// </summary>
    DatabaseIntegrityCheckIncomplete = 4,

    /// <summary>
    /// A persisted document record has no corresponding encrypted artifact.
    /// </summary>
    DocumentArtifactMissing = 10,

    /// <summary>
    /// An encrypted artifact has no corresponding persisted document record.
    /// </summary>
    DocumentArtifactOrphaned = 11,

    /// <summary>
    /// An encrypted document artifact could not be read or validated.
    /// </summary>
    DocumentArtifactUnreadable = 12,

    /// <summary>
    /// A persisted document record and its artifact ownership or path
    /// do not agree.
    /// </summary>
    DocumentArtifactPathMismatch = 13,

    /// <summary>
    /// An encrypted artifact does not match the persisted content identity.
    /// </summary>
    DocumentArtifactContentMismatch = 14,

    /// <summary>
    /// An artifact observation could not be associated reliably
    /// with a document identity.
    /// </summary>
    DocumentArtifactUnassociated = 15,

    /// <summary>
    /// A verified residual plaintext migration backup remains after
    /// successful encrypted database initialization.
    /// </summary>
    MigrationPlaintextBackupRetained = 20,

    /// <summary>
    /// Migration evidence is ambiguous or cannot be interpreted reliably.
    /// </summary>
    MigrationArtifactAmbiguous = 21,

    /// <summary>
    /// Restore lifecycle evidence contradicts the established
    /// successful active-vault admission state.
    /// </summary>
    RestoreLifecycleStateUnexpected = 30,

    /// <summary>
    /// Restore lifecycle evidence could not be established reliably.
    /// </summary>
    RestoreLifecycleEvidenceUnavailable = 31
}
