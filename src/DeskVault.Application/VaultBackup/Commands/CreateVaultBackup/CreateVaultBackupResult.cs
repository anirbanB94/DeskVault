namespace DeskVault.Application.VaultBackup.Commands.CreateVaultBackup;

/// <summary>
/// Represents the outcome of a vault backup operation.
/// </summary>
/// <remarks>
/// Backup identity and the published directory path are available
/// only when the complete backup has been validated and published.
///
/// Failure descriptions are deliberately generic and must not expose
/// raw exceptions, document content, protected key material or
/// unnecessary local filesystem paths.
/// </remarks>
public sealed record CreateVaultBackupResult
{
    private CreateVaultBackupResult(
        CreateVaultBackupResultStatus status,
        Guid? backupId,
        string? backupDirectoryPath,
        string message)
    {
        Status = status;
        BackupId = backupId;
        BackupDirectoryPath = backupDirectoryPath;
        Message = message;
    }

    /// <summary>
    /// Gets the outcome of the backup operation.
    /// </summary>
    public CreateVaultBackupResultStatus Status { get; }

    /// <summary>
    /// Gets the identity of the published backup when successful.
    /// </summary>
    public Guid? BackupId { get; }

    /// <summary>
    /// Gets the absolute directory path of the published backup
    /// when successful.
    /// </summary>
    public string? BackupDirectoryPath { get; }

    /// <summary>
    /// Gets a safe, user-facing description of the operation outcome.
    /// </summary>
    public string Message { get; }

    /// <summary>
    /// Creates a successful result for a fully validated and published backup.
    /// </summary>
    /// <param name="backupId">
    /// The non-empty identity assigned to the completed backup.
    /// </param>
    /// <param name="backupDirectoryPath">
    /// The final published backup directory.
    /// </param>
    /// <returns>The successful backup result.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the backup identity or published path is invalid.
    /// </exception>
    public static CreateVaultBackupResult Completed(
        Guid backupId,
        string backupDirectoryPath)
    {
        if (backupId == Guid.Empty)
        {
            throw new ArgumentException(
                "A completed backup must have a valid identity.",
                nameof(backupId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(
            backupDirectoryPath);

        return new CreateVaultBackupResult(
            CreateVaultBackupResultStatus.Completed,
            backupId,
            backupDirectoryPath,
            "Vault backup completed and validated.");
    }

    /// <summary>
    /// Creates a result representing safe cancellation.
    /// </summary>
    /// <returns>The cancelled backup result.</returns>
    public static CreateVaultBackupResult Cancelled()
    {
        return new CreateVaultBackupResult(
            CreateVaultBackupResultStatus.Cancelled,
            null,
            null,
            "Vault backup was cancelled.");
    }

    /// <summary>
    /// Creates a result representing invalid source vault state.
    /// </summary>
    /// <returns>The invalid-source result.</returns>
    public static CreateVaultBackupResult InvalidSourceState()
    {
        return new CreateVaultBackupResult(
            CreateVaultBackupResultStatus.InvalidSourceState,
            null,
            null,
            "The current vault state could not be backed up safely.");
    }

    /// <summary>
    /// Creates a result representing an unsupported destination.
    /// </summary>
    /// <returns>The unsupported-destination result.</returns>
    public static CreateVaultBackupResult UnsupportedDestination()
    {
        return new CreateVaultBackupResult(
            CreateVaultBackupResultStatus.UnsupportedDestination,
            null,
            null,
            "The selected backup destination is not supported.");
    }

    /// <summary>
    /// Creates a result representing an I/O or security failure.
    /// </summary>
    /// <returns>The I/O or security failure result.</returns>
    public static CreateVaultBackupResult IoOrSecurityFailure()
    {
        return new CreateVaultBackupResult(
            CreateVaultBackupResultStatus.IoOrSecurityFailure,
            null,
            null,
            "A required vault or destination resource could not be accessed securely.");
    }
}
