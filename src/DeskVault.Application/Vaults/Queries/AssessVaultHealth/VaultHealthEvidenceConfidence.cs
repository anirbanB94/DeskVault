namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Describes the confidence established for an individual health finding.
/// </summary>
public enum VaultHealthEvidenceConfidence
{
    /// <summary>
    /// The finding was established using the authoritative evidence
    /// and coordination required by its owning subsystem.
    /// </summary>
    Verified = 1,

    /// <summary>
    /// The observation could not be fully verified and must not
    /// be represented as confirmed corruption or inconsistency.
    /// </summary>
    Unverified = 2
}
