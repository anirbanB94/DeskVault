namespace DeskVault.Application.Vaults.Commands.RestoreVault;

/// <summary>
/// Identifies a meaningful stage in the validation, preparation,
/// promotion and recovery of a DeskVault vault restore operation.
/// </summary>
/// <remarks>
/// The stages follow the restore workflow and distinguish normal
/// cancellable work from commit and rollback safety operations.
/// </remarks>
public enum RestoreVaultProgressStage
{
    /// <summary>
    /// The selected backup and the staged restore candidate components
    /// are being validated.
    /// </summary>
    ValidatingBackup = 0,

    /// <summary>
    /// The existing protected document and database keys are being recovered
    /// and validated as one coherent key pair.
    /// </summary>
    RecoveringKeys = 1,

    /// <summary>
    /// The previous authoritative vault is being captured and staged
    /// so it remains available for verified rollback.
    /// </summary>
    PreparingRollback = 2,

    /// <summary>
    /// The validated candidate components are being promoted while
    /// exclusive whole-vault maintenance ownership is retained.
    /// </summary>
    PromotingComponents = 3,

    /// <summary>
    /// The promoted vault is being checked before its authority transition
    /// can be committed.
    /// </summary>
    VerifyingRestoredVault = 4,

    /// <summary>
    /// The durable commit decision is being persisted.
    /// </summary>
    CommittingRestore = 5,

    /// <summary>
    /// The previous authoritative vault is being restored and verified
    /// after the requested restore could not safely complete.
    /// </summary>
    RollingBack = 6
}
