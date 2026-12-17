namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Defines the controlled user-action guidance associated with
/// a vault-health finding.
/// </summary>
public enum VaultHealthRecommendedAction
{
    /// <summary>
    /// The finding does not prevent normal continued vault use.
    /// </summary>
    SafeToContinue = 1,

    /// <summary>
    /// Continued use may be possible, but the user should review
    /// the relevant warning and exercise caution.
    /// </summary>
    ContinueWithCaution = 2,

    /// <summary>
    /// The user should stop and investigate before continuing.
    /// </summary>
    StopAndInvestigate = 3
}
