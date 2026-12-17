namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Identifies controlled guidance associated with vault-health findings.
/// </summary>
/// <remarks>
/// The UI maps these identifiers to approved guidance. They are not
/// arbitrary instructions supplied by an individual health source.
/// </remarks>
public enum VaultHealthGuidanceId
{
    /// <summary>
    /// Guidance to stop and investigate database integrity concerns.
    /// </summary>
    InvestigateDatabaseIntegrity = 1,

    /// <summary>
    /// Guidance to repeat an assessment when database evidence
    /// could not be established.
    /// </summary>
    RetryDatabaseAssessment = 2,

    /// <summary>
    /// Guidance to review the affected document-artifact condition.
    /// </summary>
    ReviewDocumentArtifact = 10,

    /// <summary>
    /// Guidance to preserve an unverified artifact for investigation.
    /// </summary>
    PreserveUnverifiedArtifact = 11,

    /// <summary>
    /// Guidance to investigate migration lifecycle evidence.
    /// </summary>
    InvestigateMigrationState = 20,

    /// <summary>
    /// Guidance to investigate restore lifecycle evidence.
    /// </summary>
    InvestigateRestoreState = 30
}
