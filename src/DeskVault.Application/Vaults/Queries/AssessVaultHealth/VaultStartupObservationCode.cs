namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Identifies a controlled, non-secret outcome reported by an authoritative
/// vault startup lifecycle owner.
/// </summary>
/// <remarks>
/// These values describe completed lifecycle outcomes or a blocked startup
/// recovery boundary. They do not represent health findings and must not
/// independently determine the aggregate vault-health state.
///
/// The vocabulary intentionally excludes operation identities, filesystem
/// paths, journal payloads, exception details, document identities,
/// credentials, and protected key material.
/// </remarks>
public enum VaultStartupObservationCode
{
    /// <summary>
    /// The existing database initialization and migration operation completed.
    /// </summary>
    MigrationCompleted = 1,

    /// <summary>
    /// An interrupted restore was rolled back and its previous vault state verified.
    /// </summary>
    InterruptedRestoreRollbackCompleted = 2,

    /// <summary>
    /// Cleanup of an interrupted restore preparation completed.
    /// </summary>
    RestorePreparationCleanupCompleted = 3,

    /// <summary>
    /// Cleanup after a durable terminal restore decision completed.
    /// </summary>
    RestoreTerminalCleanupCompleted = 4,

    /// <summary>
    /// A startup recovery boundary prevented normal vault admission.
    /// </summary>
    StartupRecoveryBlocked = 5
}
