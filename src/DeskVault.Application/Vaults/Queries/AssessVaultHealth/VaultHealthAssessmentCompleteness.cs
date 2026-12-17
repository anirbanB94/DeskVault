namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Defines whether all required vault-health checks completed reliably.
/// </summary>
public enum VaultHealthAssessmentCompleteness
{
    /// <summary>
    /// Every required health-check source completed reliably.
    /// </summary>
    Complete = 1,

    /// <summary>
    /// At least one required health-check source did not establish
    /// reliable completion.
    /// </summary>
    Incomplete = 2
}
