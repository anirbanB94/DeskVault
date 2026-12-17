namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Defines the overall health state established by a vault assessment.
/// </summary>
/// <remarks>
/// Health state represents the diagnostic condition of the vault.
/// Assessment completeness is represented independently.
/// </remarks>
public enum VaultHealthState
{
    /// <summary>
    /// Every required check completed successfully without findings
    /// requiring attention.
    /// </summary>
    Healthy = 1,

    /// <summary>
    /// At least one verified finding requires the user to continue
    /// with caution.
    /// </summary>
    Warning = 2,

    /// <summary>
    /// At least one verified finding requires the user to stop
    /// and investigate.
    /// </summary>
    Unsafe = 3,

    /// <summary>
    /// Available evidence is insufficient to establish a verified
    /// healthy or warning-free state.
    /// </summary>
    Indeterminate = 4
}
