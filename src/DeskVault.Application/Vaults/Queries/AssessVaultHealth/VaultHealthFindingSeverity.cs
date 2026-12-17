namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Defines the attention severity of a vault-health finding.
/// </summary>
public enum VaultHealthFindingSeverity
{
    /// <summary>
    /// Informational evidence that does not independently require
    /// warning or unsafe health precedence.
    /// </summary>
    Informational = 1,

    /// <summary>
    /// A condition that requires attention but may allow continued
    /// vault use with caution.
    /// </summary>
    Warning = 2,

    /// <summary>
    /// A condition for which the user should stop and investigate
    /// before continuing.
    /// </summary>
    Unsafe = 3
}
