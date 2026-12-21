namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Identifies a meaningful stage in the sequential vault-health assessment.
/// </summary>
/// <remarks>
/// The values follow the deterministic source execution order defined by
/// the Application health orchestrator. They represent actual operation
/// boundaries and do not imply a completion percentage or estimated duration.
/// </remarks>
public enum VaultHealthProgressStage
{
    /// <summary>
    /// The active encrypted database integrity check is being performed.
    /// </summary>
    DatabaseIntegrity = 0,

    /// <summary>
    /// The authoritative document and artifact reconciliation assessment is being performed.
    /// </summary>
    DocumentArtifactReconciliation = 1,

    /// <summary>
    /// The supported database migration and initialization lifecycle is being assessed.
    /// </summary>
    MigrationLifecycle = 2,

    /// <summary>
    /// The supported vault restore and recovery lifecycle is being assessed.
    /// </summary>
    RestoreLifecycle = 3,

    /// <summary>
    /// The collected source results and startup observations are being synchronously aggregated.
    /// This finalization stage does not support user-requested cancellation.
    /// </summary>
    FinalizingAssessment = 4
}