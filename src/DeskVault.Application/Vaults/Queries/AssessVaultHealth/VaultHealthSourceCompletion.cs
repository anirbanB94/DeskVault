namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Defines whether an individual vault-health source completed its check reliably.
/// </summary>
/// <remarks>
/// Source completion describes one source independently from the completeness
/// of the aggregate vault-health assessment.
/// </remarks>
public enum VaultHealthSourceCompletion
{
    /// <summary>
    /// The source completed its required check and established its evidence reliably.
    /// </summary>
    Completed = 1,

    /// <summary>
    /// The source could not complete its required check or establish all required
    /// evidence reliably.
    /// </summary>
    Incomplete = 2
}
