namespace DeskVault.Application.Vaults.Commands.RestoreVault;

/// <summary>
/// Represents the outcome of a vault restore operation.
/// </summary>
/// <remarks>
/// The backup identity is available when the operation has established
/// the identity of the backup involved in a completed restoration,
/// rollback or recovery-required outcome.
///
/// Failure descriptions are deliberately generic and must not expose
/// raw exceptions, document content, protected key material, journal
/// contents or unnecessary local filesystem paths.
/// </remarks>
public sealed record RestoreVaultResult
{
    private RestoreVaultResult(
        RestoreVaultResultStatus status,
        Guid? backupId,
        string message)
    {
        Status = status;
        BackupId = backupId;
        Message = message;
    }

    /// <summary>
    /// Gets the outcome of the restore operation.
    /// </summary>
    public RestoreVaultResultStatus Status { get; }

    /// <summary>
    /// Gets the identity of the backup involved in the operation
    /// when its identity was established.
    /// </summary>
    public Guid? BackupId { get; }

    /// <summary>
    /// Gets a safe description of the restore operation outcome.
    /// </summary>
    public string Message { get; }

    /// <summary>
    /// Creates a successful result for a fully validated and promoted vault.
    /// </summary>
    /// <param name="backupId">
    /// The non-empty identity of the restored backup.
    /// </param>
    /// <returns>
    /// The completed restore result.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the backup identity is empty.
    /// </exception>
    public static RestoreVaultResult Completed(
        Guid backupId)
    {
        if (backupId == Guid.Empty)
        {
            throw new ArgumentException(
                "A completed restore must have a valid backup identity.",
                nameof(backupId));
        }

        return new RestoreVaultResult(
            RestoreVaultResultStatus.Completed,
            backupId,
            "Vault restoration completed and the restored state was verified.");
    }

    /// <summary>
    /// Creates a result representing a rejected backup or recovery prerequisite.
    /// </summary>
    /// <returns>
    /// The rejected restore result.
    /// </returns>
    public static RestoreVaultResult Rejected()
    {
        return new RestoreVaultResult(
            RestoreVaultResultStatus.Rejected,
            null,
            "The selected backup or its recovery prerequisites are not supported.");
    }

    /// <summary>
    /// Creates a result representing contention with active vault sessions.
    /// </summary>
    /// <returns>
    /// The active-session contention result.
    /// </returns>
    public static RestoreVaultResult ActiveSessionsRemain()
    {
        return new RestoreVaultResult(
            RestoreVaultResultStatus.ActiveSessionsRemain,
            null,
            "Vault restoration cannot proceed while active DeskVault sessions remain.");
    }

    /// <summary>
    /// Creates a result representing safe cancellation.
    /// </summary>
    /// <returns>
    /// The cancelled restore result.
    /// </returns>
    public static RestoreVaultResult Cancelled()
    {
        return new RestoreVaultResult(
            RestoreVaultResultStatus.Cancelled,
            null,
            "Vault restoration was cancelled.");
    }

    /// <summary>
    /// Creates a result representing an operational restore failure.
    /// </summary>
    /// <returns>
    /// The failed restore result.
    /// </returns>
    public static RestoreVaultResult Failed()
    {
        return new RestoreVaultResult(
            RestoreVaultResultStatus.Failed,
            null,
            "A required operation prevented successful vault restoration.");
    }

    /// <summary>
    /// Creates a result representing a failed restoration followed by
    /// successful verification of the previous authoritative vault.
    /// </summary>
    /// <param name="backupId">
    /// The identity of the backup involved, when established.
    /// </param>
    /// <returns>
    /// The rolled-back restore result.
    /// </returns>
    public static RestoreVaultResult RolledBack(
        Guid? backupId = null)
    {
        return new RestoreVaultResult(
            RestoreVaultResultStatus.RolledBack,
            backupId,
            "Vault restoration failed, but the previous vault was successfully restored and verified.");
    }

    /// <summary>
    /// Creates a result representing an unresolved authoritative vault state.
    /// </summary>
    /// <param name="backupId">
    /// The identity of the backup involved, when established.
    /// </param>
    /// <returns>
    /// The recovery-required result.
    /// </returns>
    public static RestoreVaultResult RecoveryRequired(
        Guid? backupId = null)
    {
        return new RestoreVaultResult(
            RestoreVaultResultStatus.RecoveryRequired,
            backupId,
            "Vault recovery is required before normal vault access can resume.");
    }
}
