namespace DeskVault.Application.Vaults.Commands.RestoreVault;

/// <summary>
/// Represents the outcome of a vault restore operation.
/// </summary>
/// <remarks>
/// The backup identity is available when the operation has established
/// the identity of the backup involved in a completed restoration,
/// rollback or recovery-required outcome.
///
/// Failure descriptions and failure reasons are deliberately generic
/// and must not expose raw exceptions, document content, protected key
/// material, journal contents or unnecessary local filesystem paths.
/// </remarks>
public sealed record RestoreVaultResult
{
    /// <summary>
    /// Initializes an immutable restore result.
    /// </summary>
    /// <param name="status">The outcome of the restore operation.</param>
    /// <param name="backupId">The established backup identity, when available.</param>
    /// <param name="message">The safe outcome description.</param>
    /// <param name="failureReason">The safe reason for a rejected request.</param>
    private RestoreVaultResult(
        RestoreVaultResultStatus status,
        Guid? backupId,
        string message,
        RestoreVaultFailureReason failureReason)
    {
        Status = status;
        BackupId = backupId;
        Message = message;
        FailureReason = failureReason;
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
    /// Gets the safe reason associated with a rejected restore request.
    /// </summary>
    /// <remarks>
    /// This property is <see cref="RestoreVaultFailureReason.None"/>
    /// for every result other than <see cref="RestoreVaultResultStatus.Rejected"/>.
    /// </remarks>
    public RestoreVaultFailureReason FailureReason { get; }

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
            "Vault restoration completed and the restored state was verified.",
            RestoreVaultFailureReason.None);
    }

    /// <summary>
    /// Creates a result representing a rejected backup or recovery prerequisite.
    /// </summary>
    /// <param name="failureReason">
    /// The safe reason why the selected backup or its recovery prerequisites
    /// were rejected. The default preserves the existing generic rejection
    /// behavior for callers that do not yet provide a more specific reason.
    /// </param>
    /// <returns>
    /// The rejected restore result.
    /// </returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="failureReason"/> is not a supported
    /// rejection reason.
    /// </exception>
    public static RestoreVaultResult Rejected(
        RestoreVaultFailureReason failureReason =
            RestoreVaultFailureReason.InvalidOrIncompleteBackup)
    {
        if (!Enum.IsDefined(failureReason) ||
            failureReason == RestoreVaultFailureReason.None)
        {
            throw new ArgumentOutOfRangeException(
                nameof(failureReason),
                failureReason,
                "A rejected restore result requires a supported failure reason.");
        }

        return new RestoreVaultResult(
            RestoreVaultResultStatus.Rejected,
            null,
            "The selected backup or its recovery prerequisites are not supported.",
            failureReason);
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
            "Vault restoration cannot proceed while active DeskVault sessions remain.",
            RestoreVaultFailureReason.None);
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
            "Vault restoration was cancelled.",
            RestoreVaultFailureReason.None);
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
            "A required operation prevented successful vault restoration.",
            RestoreVaultFailureReason.None);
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
            "Vault restoration failed, but the previous vault was successfully restored and verified.",
            RestoreVaultFailureReason.None);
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
            "Vault recovery is required before normal vault access can resume.",
            RestoreVaultFailureReason.None);
    }
}
