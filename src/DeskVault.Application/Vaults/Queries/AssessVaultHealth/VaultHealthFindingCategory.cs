namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Defines the supported areas to which vault-health findings belong.
/// </summary>
public enum VaultHealthFindingCategory
{
    /// <summary>
    /// Encrypted SQLite database integrity and accessibility.
    /// </summary>
    DatabaseIntegrity = 1,

    /// <summary>
    /// Relationships between persisted documents and canonical
    /// encrypted document artifacts.
    /// </summary>
    DocumentArtifactConsistency = 2,

    /// <summary>
    /// Supported database migration and initialization lifecycle state.
    /// </summary>
    MigrationLifecycle = 3,

    /// <summary>
    /// Supported whole-vault restore and recovery lifecycle state.
    /// </summary>
    RestoreLifecycle = 4
}
