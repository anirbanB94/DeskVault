namespace DeskVault.Application.Vaults.Commands.RestoreVault;

/// <summary>
/// Defines the possible outcomes of a vault restore operation.
/// </summary>
public enum RestoreVaultResultStatus
{
    /// <summary>
    /// The backup was validated, promoted and verified as the
    /// authoritative vault.
    /// </summary>
    Completed = 0,

    /// <summary>
    /// The supplied backup or its recovery prerequisites were invalid
    /// and the authoritative vault was not modified.
    /// </summary>
    Rejected = 1,

    /// <summary>
    /// One or more active DeskVault sessions prevented exclusive
    /// whole-vault maintenance ownership from being acquired.
    /// </summary>
    ActiveSessionsRemain = 2,

    /// <summary>
    /// The operation was cancelled without leaving an ambiguous
    /// authoritative vault state.
    /// </summary>
    Cancelled = 3,

    /// <summary>
    /// An operational failure prevented successful restoration while
    /// the previous authoritative vault remained intact.
    /// </summary>
    Failed = 4,

    /// <summary>
    /// Restoration failed, but the previous authoritative vault was
    /// successfully restored and verified through rollback.
    /// </summary>
    RolledBack = 5,

    /// <summary>
    /// The authoritative state could not be established safely.
    /// Normal vault access must remain blocked pending recovery.
    /// </summary>
    RecoveryRequired = 6
}
