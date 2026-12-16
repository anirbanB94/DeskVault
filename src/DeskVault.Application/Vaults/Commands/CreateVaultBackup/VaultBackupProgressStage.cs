namespace DeskVault.Application.Vaults.Commands.CreateVaultBackup;

/// <summary>
/// Identifies a meaningful stage in the creation and publication
/// of a complete encrypted DeskVault vault backup.
/// </summary>
/// <remarks>
/// The stages describe operation boundaries rather than estimated
/// completion percentages. Their order follows the backup workflow.
/// </remarks>
public enum VaultBackupProgressStage
{
    /// <summary>
    /// The source vault and destination are being checked and
    /// the operation is preparing its staging area.
    /// </summary>
    Preparing = 0,

    /// <summary>
    /// The encrypted SQLite database snapshot is being captured.
    /// </summary>
    CapturingDatabase = 1,

    /// <summary>
    /// The encrypted document artifacts referenced by the database
    /// snapshot are being captured.
    /// </summary>
    CapturingDocuments = 2,

    /// <summary>
    /// The staged backup components and their manifest are being validated.
    /// </summary>
    ValidatingBackup = 3,

    /// <summary>
    /// The validated staging set is being published as a completed directory backup or single-file package.
    /// </summary>
    PublishingBackup = 4
}
