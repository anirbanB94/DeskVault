namespace DeskVault.Application.Vaults.Commands.RestoreVault;

/// <summary>
/// Identifies why a restore request was rejected before it could
/// establish a new authoritative vault state.
/// </summary>
/// <remarks>
/// These values are safe Application-level classifications.
/// They do not contain exception messages, protected key details,
/// manifest data or filesystem paths.
/// </remarks>
public enum RestoreVaultFailureReason
{
    /// <summary>
    /// No rejection reason applies to the restore result.
    /// </summary>
    None = 0,

    /// <summary>
    /// The selected backup is invalid, incomplete, inconsistent
    /// or otherwise fails the supported backup contract.
    /// </summary>
    InvalidOrIncompleteBackup = 1,

    /// <summary>
    /// The backup declares a recovery target that the current
    /// application does not support.
    /// </summary>
    UnsupportedRecoveryTarget = 2,

    /// <summary>
    /// The protected key-recovery prerequisites could not be established
    /// under the supported recovery context.
    /// </summary>
    RecoveryPrerequisiteUnavailable = 3
}
