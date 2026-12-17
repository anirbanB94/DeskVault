namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Identifies an authoritative source of vault-health evidence.
/// </summary>
public enum VaultHealthSourceId
{
    /// <summary>
    /// Active encrypted SQLite database integrity assessment.
    /// </summary>
    DatabaseIntegrity = 1,

    /// <summary>
    /// Existing document-artifact reconciliation capability.
    /// </summary>
    DocumentArtifactReconciliation = 2,

    /// <summary>
    /// Existing database migration and initialization lifecycle.
    /// </summary>
    MigrationLifecycle = 3,

    /// <summary>
    /// Existing whole-vault restore and recovery lifecycle.
    /// </summary>
    RestoreLifecycle = 4
}
