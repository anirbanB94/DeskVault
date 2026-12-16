using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Carries the common outcome of the shared backup-capture pipeline
/// until it is mapped to the directory or package Application contract.
/// </summary>
internal sealed record VaultBackupOperationResult
{
    /// <summary>
    /// Initializes an immutable shared backup-operation outcome.
    /// </summary>
    private VaultBackupOperationResult(
        CreateVaultBackupResultStatus status,
        Guid? backupId,
        string? publishedPath,
        long? packageFileLength)
    {
        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(
                nameof(status),
                status,
                "The supplied backup-operation status is not supported.");
        }

        Status = status;
        BackupId = backupId;
        PublishedPath = publishedPath;
        PackageFileLength = packageFileLength;
    }

    /// <summary>
    /// Gets the status shared by the directory and package result contracts.
    /// </summary>
    private CreateVaultBackupResultStatus Status { get; }

    /// <summary>
    /// Gets the identity of the completed backup, when publication succeeds.
    /// </summary>
    private Guid? BackupId { get; }

    /// <summary>
    /// Gets the published directory or package path, when publication succeeds.
    /// </summary>
    private string? PublishedPath { get; }

    /// <summary>
    /// Gets the published package length, or null for directory publication.
    /// </summary>
    private long? PackageFileLength { get; }

    /// <summary>
    /// Creates a successful shared outcome after validated publication.
    /// </summary>
    /// <param name="backupId">The non-empty identity assigned to the backup.</param>
    /// <param name="publishedPath">The final directory or package path.</param>
    /// <param name="packageFileLength">The package length, or null for directory mode.</param>
    /// <returns>The completed shared operation outcome.</returns>
    public static VaultBackupOperationResult Completed(
        Guid backupId,
        string publishedPath,
        long? packageFileLength)
    {
        if (backupId == Guid.Empty)
        {
            throw new ArgumentException(
                "A completed backup must have a valid identity.",
                nameof(backupId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(
            publishedPath);

        if (packageFileLength is long length && length <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(packageFileLength),
                packageFileLength,
                "A published package must have a positive file length.");
        }

        return new VaultBackupOperationResult(
            CreateVaultBackupResultStatus.Completed,
            backupId,
            publishedPath,
            packageFileLength);
    }

    /// <summary>
    /// Creates a cancelled shared outcome.
    /// </summary>
    /// <returns>The cancelled operation outcome.</returns>
    public static VaultBackupOperationResult Cancelled()
    {
        return new VaultBackupOperationResult(
            CreateVaultBackupResultStatus.Cancelled,
            null,
            null,
            null);
    }

    /// <summary>
    /// Creates an invalid-source shared outcome.
    /// </summary>
    /// <returns>The invalid-source operation outcome.</returns>
    public static VaultBackupOperationResult InvalidSourceState()
    {
        return new VaultBackupOperationResult(
            CreateVaultBackupResultStatus.InvalidSourceState,
            null,
            null,
            null);
    }

    /// <summary>
    /// Creates an unsupported-destination shared outcome.
    /// </summary>
    /// <returns>The unsupported-destination operation outcome.</returns>
    public static VaultBackupOperationResult UnsupportedDestination()
    {
        return new VaultBackupOperationResult(
            CreateVaultBackupResultStatus.UnsupportedDestination,
            null,
            null,
            null);
    }

    /// <summary>
    /// Creates an I/O or security-failure shared outcome.
    /// </summary>
    /// <returns>The I/O or security-failure operation outcome.</returns>
    public static VaultBackupOperationResult IoOrSecurityFailure()
    {
        return new VaultBackupOperationResult(
            CreateVaultBackupResultStatus.IoOrSecurityFailure,
            null,
            null,
            null);
    }

    /// <summary>
    /// Maps the shared outcome to the original directory-backup result contract.
    /// </summary>
    /// <returns>The directory-backup result.</returns>
    public CreateVaultBackupResult ToDirectoryResult()
    {
        return Status switch
        {
            CreateVaultBackupResultStatus.Completed =>
                CreateVaultBackupResult.Completed(
                    RequireBackupId(),
                    RequirePublishedPath()),

            CreateVaultBackupResultStatus.Cancelled =>
                CreateVaultBackupResult.Cancelled(),

            CreateVaultBackupResultStatus.InvalidSourceState =>
                CreateVaultBackupResult.InvalidSourceState(),

            CreateVaultBackupResultStatus.UnsupportedDestination =>
                CreateVaultBackupResult.UnsupportedDestination(),

            CreateVaultBackupResultStatus.IoOrSecurityFailure =>
                CreateVaultBackupResult.IoOrSecurityFailure(),

            _ => throw new InvalidOperationException(
                "The shared backup operation returned an unsupported status.")
        };
    }

    /// <summary>
    /// Maps the shared outcome to the versioned single-file package result contract.
    /// </summary>
    /// <returns>The package-backup result.</returns>
    public CreateVaultBackupPackageResult ToPackageResult()
    {
        return Status switch
        {
            CreateVaultBackupResultStatus.Completed =>
                CreateVaultBackupPackageResult.Completed(
                    RequireBackupId(),
                    RequirePublishedPath(),
                    RequirePackageFileLength()),

            CreateVaultBackupResultStatus.Cancelled =>
                CreateVaultBackupPackageResult.Cancelled(),

            CreateVaultBackupResultStatus.InvalidSourceState =>
                CreateVaultBackupPackageResult.InvalidSourceState(),

            CreateVaultBackupResultStatus.UnsupportedDestination =>
                CreateVaultBackupPackageResult.UnsupportedDestination(),

            CreateVaultBackupResultStatus.IoOrSecurityFailure =>
                CreateVaultBackupPackageResult.IoOrSecurityFailure(),

            _ => throw new InvalidOperationException(
                "The shared backup operation returned an unsupported status.")
        };
    }

    /// <summary>
    /// Retrieves the backup identity required by a successful result.
    /// </summary>
    /// <returns>The non-empty backup identity.</returns>
    private Guid RequireBackupId()
    {
        return BackupId is Guid backupId && backupId != Guid.Empty
            ? backupId
            : throw new InvalidOperationException(
                "A completed backup operation has no valid identity.");
    }

    /// <summary>
    /// Retrieves the published path required by a successful result.
    /// </summary>
    /// <returns>The non-empty published path.</returns>
    private string RequirePublishedPath()
    {
        return !string.IsNullOrWhiteSpace(PublishedPath)
            ? PublishedPath
            : throw new InvalidOperationException(
                "A completed backup operation has no published path.");
    }

    /// <summary>
    /// Retrieves the positive package length required by a successful package result.
    /// </summary>
    /// <returns>The published package length in bytes.</returns>
    private long RequirePackageFileLength()
    {
        return PackageFileLength is long length && length > 0
            ? length
            : throw new InvalidOperationException(
                "A completed package operation has no valid package length.");
    }
}