namespace DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;

/// <summary>
/// Represents the outcome of creating a versioned single-file
/// encrypted vault-backup package.
/// </summary>
/// <remarks>
/// The backup identity, published package path and package length
/// are available only after the complete package has been validated
/// and published successfully.
///
/// Failure descriptions are deliberately generic and must not expose
/// raw exceptions, document content or protected key material.
/// </remarks>
public sealed record CreateVaultBackupPackageResult
{
    /// <summary>
    /// Initializes a package-operation result.
    /// </summary>
    /// <param name="status">The terminal operation status.</param>
    /// <param name="backupId">The published backup identity, when successful.</param>
    /// <param name="packageFilePath">The published package path, when successful.</param>
    /// <param name="packageFileLength">The published package length, when successful.</param>
    /// <param name="message">The safe user-facing outcome description.</param>
    private CreateVaultBackupPackageResult(
        CreateVaultBackupPackageResultStatus status,
        Guid? backupId,
        string? packageFilePath,
        long? packageFileLength,
        string message)
    {
        Status = status;
        BackupId = backupId;
        PackageFilePath = packageFilePath;
        PackageFileLength = packageFileLength;
        Message = message;
    }

    /// <summary>
    /// Gets the outcome of the package operation.
    /// </summary>
    public CreateVaultBackupPackageResultStatus Status { get; }

    /// <summary>
    /// Gets the identity assigned to the published backup, when successful.
    /// </summary>
    public Guid? BackupId { get; }

    /// <summary>
    /// Gets the absolute path of the published package file, when successful.
    /// </summary>
    public string? PackageFilePath { get; }

    /// <summary>
    /// Gets the length in bytes of the published package file, when successful.
    /// </summary>
    public long? PackageFileLength { get; }

    /// <summary>
    /// Gets a safe, user-facing description of the operation outcome.
    /// </summary>
    public string Message { get; }

    /// <summary>
    /// Creates a successful result for a fully validated and published package.
    /// </summary>
    /// <param name="backupId">The non-empty identity assigned to the backup.</param>
    /// <param name="packageFilePath">The final published package file.</param>
    /// <param name="packageFileLength">The positive length of the published package.</param>
    /// <returns>The successful package result.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the backup identity or published package path is invalid.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the package length is not positive.
    /// </exception>
    public static CreateVaultBackupPackageResult Completed(
        Guid backupId,
        string packageFilePath,
        long packageFileLength)
    {
        if (backupId == Guid.Empty)
        {
            throw new ArgumentException(
                "A completed backup package must have a valid identity.",
                nameof(backupId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(
            packageFilePath);

        if (packageFileLength <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(packageFileLength),
                packageFileLength,
                "A completed backup package must have a positive file length.");
        }

        return new CreateVaultBackupPackageResult(
            CreateVaultBackupPackageResultStatus.Completed,
            backupId,
            packageFilePath,
            packageFileLength,
            "Vault backup package completed and validated.");
    }

    /// <summary>
    /// Creates a result representing safe cancellation.
    /// </summary>
    /// <returns>The cancelled package result.</returns>
    public static CreateVaultBackupPackageResult Cancelled()
    {
        return new CreateVaultBackupPackageResult(
            CreateVaultBackupPackageResultStatus.Cancelled,
            null,
            null,
            null,
            "Vault backup package creation was cancelled.");
    }

    /// <summary>
    /// Creates a result representing invalid source-vault state.
    /// </summary>
    /// <returns>The invalid-source result.</returns>
    public static CreateVaultBackupPackageResult InvalidSourceState()
    {
        return new CreateVaultBackupPackageResult(
            CreateVaultBackupPackageResultStatus.InvalidSourceState,
            null,
            null,
            null,
            "The current vault state could not be backed up safely.");
    }

    /// <summary>
    /// Creates a result representing an unsupported destination.
    /// </summary>
    /// <returns>The unsupported-destination result.</returns>
    public static CreateVaultBackupPackageResult UnsupportedDestination()
    {
        return new CreateVaultBackupPackageResult(
            CreateVaultBackupPackageResultStatus.UnsupportedDestination,
            null,
            null,
            null,
            "The selected backup destination is not supported.");
    }

    /// <summary>
    /// Creates a result representing an I/O or security failure.
    /// </summary>
    /// <returns>The I/O or security failure result.</returns>
    public static CreateVaultBackupPackageResult IoOrSecurityFailure()
    {
        return new CreateVaultBackupPackageResult(
            CreateVaultBackupPackageResultStatus.IoOrSecurityFailure,
            null,
            null,
            null,
            "A required vault or destination resource could not be accessed securely.");
    }
}