using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Security.AccessControl;
using System.Security.Cryptography;
using System.Security.Principal;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies complete encrypted vault-backup creation through the
/// production Infrastructure dependency-injection composition.
/// </summary>
public sealed class VaultBackupServiceIntegrationTests
{
    /// <summary>
    /// Verifies that the production package service publishes one validated
    /// single-file backup package and reports the cancellable preparation
    /// stage and non-cancellable atomic publication boundary.
    /// </summary>
    [Fact]
    public async Task CreatePackageAsync_WhenPackageIsPublished_PublishesValidatedPackageAndReportsPublicationBoundary()
    {
        // Arrange
        string vaultRootDirectory =
            CreateTemporaryDirectory();

        string backupParentDirectory =
            CreateTemporaryDirectory();

        string destinationDirectory =
            Path.Combine(
                backupParentDirectory,
                "Backups");

        Directory.CreateDirectory(
            destinationDirectory);

        string destinationFilePath =
            Path.Combine(
                destinationDirectory,
                "DeskVault-Backup-Selected.dvaultbackup");

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        var progress =
            new RecordingProgress<VaultBackupProgress>();

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    vaultRootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(
                    cancellationToken);

            IVaultBackupService directoryBackupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            IVaultBackupPackageService packageBackupService =
                serviceProvider.GetRequiredService<IVaultBackupPackageService>();

            // The directory and package contracts must share one production instance.
            Assert.Same(
                directoryBackupService,
                packageBackupService);

            // Act
            var result =
                await packageBackupService.CreatePackageAsync(
                    destinationFilePath,
                    cancellationToken,
                    progress);

            // Assert
            Assert.Equal(
                DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage.CreateVaultBackupPackageResultStatus.Completed,
                result.Status);

            Guid backupId =
                Assert.IsType<Guid>(
                    result.BackupId);

            string packageFilePath =
                Assert.IsType<string>(
                    result.PackageFilePath);

            long packageFileLength =
                Assert.IsType<long>(
                    result.PackageFileLength);

            Assert.Equal(
                Path.GetFullPath(destinationFilePath),
                Path.GetFullPath(packageFilePath));

            Assert.True(
                File.Exists(packageFilePath));

            Assert.True(
                packageFileLength > 0);

            Assert.Equal(
                packageFileLength,
                new FileInfo(packageFilePath).Length);

            // Exactly one completed package must be visible in the destination.
            Assert.Single(
                Directory.EnumerateFileSystemEntries(
                    destinationDirectory));

            Assert.Empty(
                Directory.EnumerateDirectories(
                    destinationDirectory));

            // Open the published package through the production reader.
            // Successful opening authenticates the encrypted envelope and
            // validates the descriptor, manifest, complete entry inventory,
            // component lengths and declared component digests.
            await using VaultBackupPackageReadSession packageReadSession =
                await VaultBackupPackageReader.OpenAsync(
                    packageFilePath,
                    cancellationToken);

            Assert.Equal(
                backupId,
                packageReadSession.BackupId);

            Assert.Equal(
                VaultBackupPackageFormat.FormatIdentifier,
                packageReadSession.FormatDescriptor.FormatIdentifier);

            Assert.Equal(
                VaultBackupPackageFormat.CurrentFormatVersion,
                packageReadSession.FormatDescriptor.FormatVersion);

            Assert.Equal(
                backupId,
                packageReadSession.Manifest.BackupId);

            Assert.NotEmpty(
                packageReadSession.Manifest.Components);

            VaultBackupProgress[] publicationNotifications =
                [.. progress.Notifications
                    .Where(notification =>
                        notification.Stage == VaultBackupProgressStage.PublishingBackup)];

            // The writer reports cancellable package writing followed by
            // the non-cancellable publication boundary.
            Assert.Collection(
                publicationNotifications,
                notification => Assert.True(notification.CanCancel),
                notification => Assert.False(notification.CanCancel));
        }
        finally
        {
            DeleteTemporaryDirectory(
                backupParentDirectory);

            DeleteTemporaryDirectory(
                vaultRootDirectory);
        }
    }

    /// <summary>
    /// Verifies that the production backup service reports its actual
    /// operation stages in order and identifies the publication boundary
    /// as non-cancellable.
    /// </summary>
    [Fact]
    public async Task CreateWithIdAsync_WhenProgressObserverIsSupplied_ReportsOperationStagesInOrder()
    {
        // Arrange
        string vaultRootDirectory =
            CreateTemporaryDirectory();

        string backupParentDirectory =
            CreateTemporaryDirectory();

        string destinationDirectory =
            Path.Combine(
                backupParentDirectory,
                "Backups");

        Directory.CreateDirectory(
            destinationDirectory);

        Guid backupId =
            Guid.NewGuid();

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        var progress =
            new RecordingProgress<VaultBackupProgress>();

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    vaultRootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(
                    cancellationToken);

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            // Act
            CreateVaultBackupResult result =
                await backupService.CreateWithIdAsync(
                    destinationDirectory,
                    backupId,
                    cancellationToken,
                    progress);

            // Assert
            Assert.Equal(
                CreateVaultBackupResultStatus.Completed,
                result.Status);

            Assert.Equal(
                backupId,
                result.BackupId);

                        VaultBackupProgress[] stageNotifications =
                [.. progress.Notifications.Where(
                    notification => !notification.CompletedDocuments.HasValue)];

            Assert.Collection(
                stageNotifications,
                notification => Assert.Equal(
                    new VaultBackupProgress(
                        VaultBackupProgressStage.Preparing,
                        canCancel: true),
                    notification),
                notification => Assert.Equal(
                    new VaultBackupProgress(
                        VaultBackupProgressStage.CapturingDatabase,
                        canCancel: true),
                    notification),
                notification => Assert.Equal(
                    new VaultBackupProgress(
                        VaultBackupProgressStage.CapturingDocuments,
                        canCancel: true),
                    notification),
                notification => Assert.Equal(
                    new VaultBackupProgress(
                        VaultBackupProgressStage.ValidatingBackup,
                        canCancel: true),
                    notification),
                notification => Assert.Equal(
                    new VaultBackupProgress(
                        VaultBackupProgressStage.PublishingBackup,
                        canCancel: false),
                    notification));

            VaultBackupProgress[] documentProgress =
                [.. progress.Notifications.Where(
                    notification => notification.CompletedDocuments.HasValue)];

            Assert.NotEmpty(documentProgress);
            Assert.True(documentProgress[0].TotalDocuments.HasValue);
            int totalDocuments = documentProgress[0].TotalDocuments!.Value;
            Assert.All(
                documentProgress,
                notification => Assert.Equal(totalDocuments, notification.TotalDocuments));
            Assert.Equal(
                Enumerable.Range(0, totalDocuments + 1),
                documentProgress.Select(notification => notification.CompletedDocuments!.Value));
        }
        finally
        {
            DeleteTemporaryDirectory(
                vaultRootDirectory);

            DeleteTemporaryDirectory(
                backupParentDirectory);
        }
    }
    /// <summary>
    /// Verifies that backup ownership-record replacement succeeds when its
    /// source and destination paths exceed the legacy Win32 MAX_PATH boundary.
    /// The staging and component-directory paths remain below that boundary
    /// so the test isolates the native atomic-replacement operation.
    /// </summary>
    [Fact]
    public async Task CreateWithIdAsync_WhenOwnershipRecordPathExceedsLegacyMaxPath_PublishesBackup()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        string destinationBaseDirectory =
            Path.Combine(
                Path.GetTempPath(),
                "DeskVaultLongPath",
                Guid.NewGuid().ToString("N"));

        Guid reservedBackupId =
            Guid.NewGuid();

        const int legacyMaxPathLength = 260;
        const int targetStagingDirectoryLength = 229;

        string stagingDirectoryName =
            $".DeskVault-Backup-{reservedBackupId:N}.staging";

        int destinationDirectoryLength =
            targetStagingDirectoryLength -
            stagingDirectoryName.Length -
            1;

        int destinationLeafLength =
            destinationDirectoryLength -
            destinationBaseDirectory.Length -
            1;

        if (destinationLeafLength <= 0 ||
            destinationLeafLength > 255)
        {
            throw new InvalidOperationException(
                "The temporary root cannot provide the required isolated long-path test layout.");
        }

        string destinationDirectory =
            Path.Combine(
                destinationBaseDirectory,
                new string('d', destinationLeafLength));

        string stagingDirectory =
            Path.Combine(
                destinationDirectory,
                stagingDirectoryName);

        string ownershipRecordPath =
            Path.Combine(
                stagingDirectory,
                VaultBackupStagingOwnershipRecord.OwnershipFileName);

        string temporaryOwnershipRecordPath =
            Path.Combine(
                stagingDirectory,
                VaultBackupStagingOwnershipRecord.TemporaryOwnershipFileName);

        try
        {
            Directory.CreateDirectory(
                destinationDirectory);

            // The staging root and its component directories are intentionally
            // kept below MAX_PATH. Only the ownership-record paths cross it.
            Assert.Equal(
                targetStagingDirectoryLength,
                stagingDirectory.Length);

            Assert.True(
                stagingDirectory.Length < legacyMaxPathLength);

            Assert.True(
                Path.Combine(stagingDirectory, "Database").Length < legacyMaxPathLength);

            Assert.True(
                Path.Combine(stagingDirectory, "Documents").Length < legacyMaxPathLength);

            Assert.True(
                Path.Combine(stagingDirectory, "Security").Length < legacyMaxPathLength);

            string snapshotDatabasePath =
                Path.Combine(
                    stagingDirectory,
                    "Database",
                    "DeskVault.db");

            // SQLite may create these sidecars while producing the snapshot.
            // Keep every database-related path below MAX_PATH so this test
            // isolates the longer ownership-record replacement paths.
            foreach (string sqliteSuffix in new[]
                     {
                         string.Empty,
                         "-wal",
                         "-shm",
                         "-journal"
                     })
            {
                Assert.True(
                    (snapshotDatabasePath + sqliteSuffix).Length <
                        legacyMaxPathLength,
                    $"SQLite snapshot path must remain below MAX_PATH: {sqliteSuffix}");
            }

            Assert.True(
                ownershipRecordPath.Length > legacyMaxPathLength);

            Assert.True(
                temporaryOwnershipRecordPath.Length > legacyMaxPathLength);

            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    rootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(
                    TestContext.Current.CancellationToken);

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            // Act
            CreateVaultBackupResult result =
                await backupService.CreateWithIdAsync(
                    destinationDirectory,
                    reservedBackupId,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(
                CreateVaultBackupResultStatus.Completed,
                result.Status);

            Assert.Equal(
                reservedBackupId,
                result.BackupId);

            string expectedBackupDirectory =
                Path.Combine(
                    destinationDirectory,
                    $"DeskVault-Backup-{reservedBackupId:N}");

            Assert.Equal(
                expectedBackupDirectory,
                result.BackupDirectoryPath);

            Assert.True(
                Directory.Exists(expectedBackupDirectory));

            Assert.True(
                File.Exists(
                    Path.Combine(
                        expectedBackupDirectory,
                        VaultBackupStagedSetValidator.ManifestFileName)));

            Assert.False(
                File.Exists(
                    Path.Combine(
                        expectedBackupDirectory,
                        VaultBackupStagingOwnershipRecord.OwnershipFileName)));

            Assert.False(
                File.Exists(
                    Path.Combine(
                        expectedBackupDirectory,
                        VaultBackupStagingOwnershipRecord.TemporaryOwnershipFileName)));

            Assert.False(
                Directory.Exists(stagingDirectory));
        }
        finally
        {
            DeleteTemporaryDirectory(
                destinationBaseDirectory);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that a caller-reserved backup identity is used consistently
    /// by the published directory and the validated backup manifest.
    /// </summary>
    [Fact]
    public async Task CreateWithIdAsync_WhenReservedIdentityIsPublished_UsesIdentityForDirectoryAndManifest()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        string destinationDirectory =
            CreateTemporaryDirectory();

        Guid reservedBackupId =
            Guid.NewGuid();

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    rootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(
                    TestContext.Current.CancellationToken);

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            // Act
            CreateVaultBackupResult result =
                await backupService.CreateWithIdAsync(
                    destinationDirectory,
                    reservedBackupId,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(
                CreateVaultBackupResultStatus.Completed,
                result.Status);

            Assert.Equal(
                reservedBackupId,
                result.BackupId);

            string expectedBackupDirectory =
                Path.Combine(
                    destinationDirectory,
                    $"DeskVault-Backup-{reservedBackupId:N}");

            Assert.Equal(
                expectedBackupDirectory,
                result.BackupDirectoryPath);

            Assert.True(
                Directory.Exists(expectedBackupDirectory));

            Assert.False(
                File.Exists(
                    Path.Combine(
                        expectedBackupDirectory,
                        VaultBackupStagingOwnershipRecord.OwnershipFileName)));

            Assert.False(
                File.Exists(
                    Path.Combine(
                        expectedBackupDirectory,
                        VaultBackupStagingOwnershipRecord.TemporaryOwnershipFileName)));
            string manifestPath =
                Path.Combine(
                    expectedBackupDirectory,
                    VaultBackupStagedSetValidator.ManifestFileName);

            byte[] manifestBytes =
                await File.ReadAllBytesAsync(
                    manifestPath,
                    TestContext.Current.CancellationToken);

            VaultBackupManifest manifest =
                await VaultBackupStagedSetValidator.ValidateAsync(
                    expectedBackupDirectory,
                    manifestBytes,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                reservedBackupId,
                manifest.BackupId);
        }
        finally
        {
            if (Directory.Exists(destinationDirectory))
            {
                Directory.Delete(
                    destinationDirectory,
                    recursive: true);
            }

            if (Directory.Exists(rootDirectory))
            {
                Directory.Delete(
                    rootDirectory,
                    recursive: true);
            }
        }
    }

    /// <summary>
    /// Verifies that an empty caller-reserved identity is rejected before
    /// backup creation can begin.
    /// </summary>
    [Fact]
    public async Task CreateWithIdAsync_WhenBackupIdIsEmpty_ThrowsArgumentException()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        string destinationDirectory =
            CreateTemporaryDirectory();

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    rootDirectory);

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            // Act and Assert
            await Assert.ThrowsAsync<ArgumentException>(
                () => backupService.CreateWithIdAsync(
                    destinationDirectory,
                    Guid.Empty,
                    TestContext.Current.CancellationToken));

            Assert.Empty(
                Directory.EnumerateFileSystemEntries(
                    destinationDirectory));
        }
        finally
        {
            if (Directory.Exists(destinationDirectory))
            {
                Directory.Delete(
                    destinationDirectory,
                    recursive: true);
            }

            if (Directory.Exists(rootDirectory))
            {
                Directory.Delete(
                    rootDirectory,
                    recursive: true);
            }
        }
    }

    /// <summary>
    /// Verifies that a caller-reserved staging or completed-backup name
    /// collision fails without adopting, replacing or deleting existing content.
    /// </summary>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CreateWithIdAsync_WhenReservedNameAlreadyExists_FailsWithoutAdoptingOrReplacingExistingEntry(
        bool stagingNameAlreadyExists)
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        string destinationDirectory =
            CreateTemporaryDirectory();

        Guid reservedBackupId =
            Guid.NewGuid();

        const string markerFileName = "pre-existing-content.txt";
        const string markerContent = "Preserve this pre-existing entry.";

        string stagingDirectory =
            Path.Combine(
                destinationDirectory,
                $".DeskVault-Backup-{reservedBackupId:N}.staging");

        string completedBackupDirectory =
            Path.Combine(
                destinationDirectory,
                $"DeskVault-Backup-{reservedBackupId:N}");

        string conflictingDirectory =
            stagingNameAlreadyExists
                ? stagingDirectory
                : completedBackupDirectory;

        string otherDirectory =
            stagingNameAlreadyExists
                ? completedBackupDirectory
                : stagingDirectory;

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    rootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(
                    TestContext.Current.CancellationToken);

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            Directory.CreateDirectory(
                conflictingDirectory);

            string markerFilePath =
                Path.Combine(
                    conflictingDirectory,
                    markerFileName);

            await File.WriteAllTextAsync(
                markerFilePath,
                markerContent,
                TestContext.Current.CancellationToken);

            // Act
            CreateVaultBackupResult result =
                await backupService.CreateWithIdAsync(
                    destinationDirectory,
                    reservedBackupId,
                    TestContext.Current.CancellationToken);

            // Assert: the collision must not result in a completed backup.
            Assert.NotEqual(
                CreateVaultBackupResultStatus.Completed,
                result.Status);

            // The existing directory and its content must remain untouched.
            Assert.True(
                Directory.Exists(conflictingDirectory));

            Assert.Equal(
                markerContent,
                await File.ReadAllTextAsync(
                    markerFilePath,
                    TestContext.Current.CancellationToken));

            // The operation must not create the other reserved directory.
            Assert.False(
                Directory.Exists(otherDirectory));
        }
        finally
        {
            if (Directory.Exists(destinationDirectory))
            {
                Directory.Delete(
                    destinationDirectory,
                    recursive: true);
            }

            if (Directory.Exists(rootDirectory))
            {
                Directory.Delete(
                    rootDirectory,
                    recursive: true);
            }
        }
    }

    /// <summary>
    /// Verifies that an initialized vault containing a document can be
    /// captured, validated and published, and that a subsequent backup
    /// does not alter the earlier completed backup.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenVaultContainsDocument_PublishesValidatedBackupAndPreservesEarlierBackup()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        string destinationDirectory =
            CreateTemporaryDirectory();

        string sourceDirectory =
            CreateTemporaryDirectory();

        byte[]? originalDocumentKeyArtifact = null;
        byte[]? originalDatabaseKeyArtifact = null;

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    rootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(
                    TestContext.Current.CancellationToken);

            string sourceFilePath =
                Path.Combine(
                    sourceDirectory,
                    "vault-backup-integration-test.txt");

            await File.WriteAllTextAsync(
                sourceFilePath,
                """
                DeskVault encrypted vault backup integration testing.

                This document verifies that the database snapshot inventory
                and encrypted document artifact are included in the backup.
                """,
                TestContext.Current.CancellationToken);

            ImportDocumentResult importResult =
                await serviceProvider
                    .GetRequiredService<ImportDocumentHandler>()
                    .HandleAsync(
                        new ImportDocumentCommand(
                            sourceFilePath,
                            "Vault Backup Integration Test"),
                        TestContext.Current.CancellationToken);

            Assert.Equal(
                ImportDocumentResultStatus.Success,
                importResult.Status);

            Assert.NotNull(
                importResult.DocumentId);

            Guid documentId =
                importResult.DocumentId.Value;

            string originalDocumentKeyPath =
                Path.Combine(
                    rootDirectory,
                    "Security",
                    "master.key");

            string originalDatabaseKeyPath =
                Path.Combine(
                    rootDirectory,
                    "Security",
                    "database.key");

            originalDocumentKeyArtifact =
                await File.ReadAllBytesAsync(
                    originalDocumentKeyPath,
                    TestContext.Current.CancellationToken);

            originalDatabaseKeyArtifact =
                await File.ReadAllBytesAsync(
                    originalDatabaseKeyPath,
                    TestContext.Current.CancellationToken);

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            // Act: publish the first backup.
            CreateVaultBackupResult firstResult =
                await backupService.CreateAsync(
                    destinationDirectory,
                    TestContext.Current.CancellationToken);

            // Assert: the first backup is completely published.
            Assert.Equal(
                CreateVaultBackupResultStatus.Completed,
                firstResult.Status);

            Assert.NotNull(
                firstResult.BackupId);

            string firstBackupDirectory =
                Assert.IsType<string>(
                    firstResult.BackupDirectoryPath);

            Assert.True(
                Directory.Exists(firstBackupDirectory));

            string firstManifestPath =
                Path.Combine(
                    firstBackupDirectory,
                    VaultBackupStagedSetValidator.ManifestFileName);

            Assert.True(
                File.Exists(firstManifestPath));

            byte[] firstManifestBytes =
                await File.ReadAllBytesAsync(
                    firstManifestPath,
                    TestContext.Current.CancellationToken);

            VaultBackupManifest firstManifest =
                await VaultBackupStagedSetValidator.ValidateAsync(
                    firstBackupDirectory,
                    firstManifestBytes,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                firstResult.BackupId,
                firstManifest.BackupId);

            Assert.Equal(
                4,
                firstManifest.Components.Count);

            VaultBackupComponentDescriptor documentComponent =
                Assert.Single(
                    firstManifest.Components,
                    component =>
                        component.Kind == VaultBackupComponentKind.DocumentArtifact &&
                        component.DocumentId == documentId);

            Assert.Equal(
                VaultBackupComponentPaths.GetDocumentArtifactPath(
                    documentId),
                documentComponent.RelativePath);

            // The exact original DPAPI-protected artifacts must be retained.
            byte[] backedUpDocumentKeyArtifact =
                await File.ReadAllBytesAsync(
                    Path.Combine(
                        firstBackupDirectory,
                        "Security",
                        "master.key"),
                    TestContext.Current.CancellationToken);

            byte[] backedUpDatabaseKeyArtifact =
                await File.ReadAllBytesAsync(
                    Path.Combine(
                        firstBackupDirectory,
                        "Security",
                        "database.key"),
                    TestContext.Current.CancellationToken);

            Assert.True(
                originalDocumentKeyArtifact.SequenceEqual(
                    backedUpDocumentKeyArtifact));

            Assert.True(
                originalDatabaseKeyArtifact.SequenceEqual(
                    backedUpDatabaseKeyArtifact));

            CryptographicOperations.ZeroMemory(
                backedUpDocumentKeyArtifact);

            CryptographicOperations.ZeroMemory(
                backedUpDatabaseKeyArtifact);

            // Act: create a second backup in the same destination.
            CreateVaultBackupResult secondResult =
                await backupService.CreateAsync(
                    destinationDirectory,
                    TestContext.Current.CancellationToken);

            // Assert: a new completed backup is published.
            Assert.Equal(
                CreateVaultBackupResultStatus.Completed,
                secondResult.Status);

            Assert.NotNull(
                secondResult.BackupId);

            string secondBackupDirectory =
                Assert.IsType<string>(
                    secondResult.BackupDirectoryPath);

            Assert.NotEqual(
                firstBackupDirectory,
                secondBackupDirectory);

            Assert.True(
                Directory.Exists(firstBackupDirectory));

            Assert.True(
                Directory.Exists(secondBackupDirectory));

            // The earlier completed backup remains independently valid.
            VaultBackupManifest retainedFirstManifest =
                await VaultBackupStagedSetValidator.ValidateAsync(
                    firstBackupDirectory,
                    firstManifestBytes,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                firstResult.BackupId,
                retainedFirstManifest.BackupId);

            Assert.Single(
                retainedFirstManifest.Components,
                component =>
                    component.Kind == VaultBackupComponentKind.DocumentArtifact &&
                    component.DocumentId == documentId);
        }
        finally
        {
            if (originalDocumentKeyArtifact is not null)
            {
                CryptographicOperations.ZeroMemory(
                    originalDocumentKeyArtifact);
            }

            if (originalDatabaseKeyArtifact is not null)
            {
                CryptographicOperations.ZeroMemory(
                    originalDatabaseKeyArtifact);
            }

            DeleteTemporaryDirectory(
                sourceDirectory);

            DeleteTemporaryDirectory(
                destinationDirectory);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that a failure to retrieve an existing protected document
    /// key prevents publication and removes only the operation-owned
    /// staging directory.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenProtectedDocumentKeyIsMissing_ReturnsInvalidSourceStateAndCleansOwnedStagingDirectory()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        string destinationDirectory =
            CreateTemporaryDirectory();

        const string sentinelFileName = "preserve-existing-file.txt";
        const string sentinelContent = "Do not remove unrelated destination content.";

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    rootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(
                    TestContext.Current.CancellationToken);

            string documentKeyPath =
                Path.Combine(
                    rootDirectory,
                    "Security",
                    "master.key");

            Assert.True(
                File.Exists(documentKeyPath));

            await File.WriteAllTextAsync(
                Path.Combine(
                    destinationDirectory,
                    sentinelFileName),
                sentinelContent,
                TestContext.Current.CancellationToken);

            // Simulate an invalid source-vault state after initialization.
            File.Delete(
                documentKeyPath);

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            // Act
            CreateVaultBackupResult result =
                await backupService.CreateAsync(
                    destinationDirectory,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(
                CreateVaultBackupResultStatus.InvalidSourceState,
                result.Status);

            Assert.Null(
                result.BackupId);

            Assert.Null(
                result.BackupDirectoryPath);

            Assert.Empty(
                Directory.EnumerateDirectories(
                    destinationDirectory,
                    ".DeskVault-Backup-*.staging",
                    SearchOption.TopDirectoryOnly));

            Assert.Empty(
                Directory.EnumerateDirectories(
                    destinationDirectory,
                    "DeskVault-Backup-*",
                    SearchOption.TopDirectoryOnly));

            Assert.Equal(
                sentinelContent,
                await File.ReadAllTextAsync(
                    Path.Combine(
                        destinationDirectory,
                        sentinelFileName),
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            DeleteTemporaryDirectory(
                destinationDirectory);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that denying file creation in the package destination
    /// preserves an earlier completed package and returns a safe failure.
    /// </summary>
    [Fact]
    public async Task CreatePackageAsync_WhenDestinationDeniesPackageFileCreation_ReturnsIoOrSecurityFailureAndPreservesEarlierPackage()
    {
        // Arrange
        string vaultRootDirectory = CreateTemporaryDirectory();
        string backupParentDirectory = CreateTemporaryDirectory();

        string destinationDirectory =
            Path.Combine(backupParentDirectory, "Backups");

        Directory.CreateDirectory(destinationDirectory);

        var destinationInfo = new DirectoryInfo(destinationDirectory);
        DirectorySecurity? originalSecurity = null;
        bool fileCreationDenied = false;

        string existingPackagePath =
            Path.Combine(destinationDirectory, "earlier-completed.dvaultbackup");

        string failedPackagePath =
            Path.Combine(destinationDirectory, "denied-write.dvaultbackup");

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(vaultRootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(cancellationToken);

            IVaultBackupPackageService packageBackupService =
                serviceProvider.GetRequiredService<IVaultBackupPackageService>();

            // Establish a completed package before applying the restrictive ACL.
            var originalResult =
                await packageBackupService.CreatePackageAsync(
                    existingPackagePath,
                    cancellationToken);

            Assert.Equal(
                DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage.CreateVaultBackupPackageResultStatus.Completed,
                originalResult.Status);

            byte[] originalPackageBytes =
                await File.ReadAllBytesAsync(existingPackagePath, cancellationToken);

            // Preserve the destination DACL so it can be restored before cleanup.
            originalSecurity = destinationInfo.GetAccessControl();

            var progress =
                new RecordingProgress<VaultBackupProgress>(
                    notification =>
                    {
                        if (notification.Stage != VaultBackupProgressStage.ValidatingBackup ||
                            fileCreationDenied)
                        {
                            return;
                        }

                        // Staging is already populated. Deny file creation only
                        // at the destination root, without inheriting into staging.
                        DirectorySecurity deniedSecurity =
                            destinationInfo.GetAccessControl();

                        deniedSecurity.AddAccessRule(
                            new FileSystemAccessRule(
                                GetCurrentWindowsUserSid(),
                                FileSystemRights.CreateFiles,
                                InheritanceFlags.None,
                                PropagationFlags.None,
                                AccessControlType.Deny));

                        destinationInfo.SetAccessControl(deniedSecurity);

                        string probeFile =
                            Path.Combine(destinationDirectory, ".package-file-creation-probe");

                        try
                        {
                            using var probeStream =
                                new FileStream(
                                    probeFile,
                                    FileMode.CreateNew,
                                    FileAccess.Write,
                                    FileShare.None);

                            fileCreationDenied = false;
                        }
                        catch (UnauthorizedAccessException)
                        {
                            fileCreationDenied = true;
                        }
                        finally
                        {
                            if (File.Exists(probeFile))
                            {
                                File.Delete(probeFile);
                            }
                        }
                    });

            // Act
            var failedResult =
                await packageBackupService.CreatePackageAsync(
                    failedPackagePath,
                    cancellationToken,
                    progress);

            // Assert
            Assert.True(
                fileCreationDenied,
                "The destination ACL did not deny child-file creation.");

            Assert.Equal(
                DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage.CreateVaultBackupPackageResultStatus.IoOrSecurityFailure,
                failedResult.Status);

            Assert.False(File.Exists(failedPackagePath));

            Assert.Empty(
                Directory.EnumerateFiles(
                    destinationDirectory,
                    ".*.tmp",
                    SearchOption.TopDirectoryOnly));

            Assert.Empty(
                Directory.EnumerateDirectories(
                    destinationDirectory,
                    ".DeskVault-Backup-*.staging",
                    SearchOption.TopDirectoryOnly));

            Assert.Equal(
                existingPackagePath,
                Assert.Single(
                    Directory.EnumerateFiles(
                        destinationDirectory,
                        "*.dvaultbackup",
                        SearchOption.TopDirectoryOnly)),
                ignoreCase: true);

            Assert.Equal(
                originalPackageBytes,
                await File.ReadAllBytesAsync(
                    existingPackagePath,
                    cancellationToken));

            // The original package must remain independently readable.
            await using VaultBackupPackageReadSession originalReadSession =
                await VaultBackupPackageReader.OpenAsync(
                    existingPackagePath,
                    cancellationToken);

            Assert.Equal(
                originalResult.BackupId,
                originalReadSession.BackupId);
        }
        finally
        {
            // Restore the original ACL before deleting the isolated destination.
            try
            {
                if (originalSecurity is not null)
                {
                    destinationInfo.SetAccessControl(originalSecurity);
                }
            }
            finally
            {
                DeleteTemporaryDirectory(backupParentDirectory);
                DeleteTemporaryDirectory(vaultRootDirectory);
            }
        }
    }

    /// <summary>
    /// Verifies that cancellation after encrypted package writing begins
    /// prevents publication and removes all operation-owned unpublished output.
    /// </summary>
    [Fact]
    public async Task CreatePackageAsync_WhenCancelledAfterPackageWritingBegins_ReturnsCancelledAndCleansUnpublishedArtifacts()
    {
        // Arrange
        string vaultRootDirectory = CreateTemporaryDirectory();
        string backupParentDirectory = CreateTemporaryDirectory();

        string destinationDirectory =
            Path.Combine(backupParentDirectory, "Backups");

        Directory.CreateDirectory(destinationDirectory);

        string destinationFilePath =
            Path.Combine(destinationDirectory, "cancelled-package.dvaultbackup");

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        using var cancellationTokenSource =
            CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        var progress =
            new RecordingProgress<VaultBackupProgress>(
                notification =>
                {
                    if (notification.Stage == VaultBackupProgressStage.PublishingBackup &&
                        notification.CanCancel)
                    {
                        cancellationTokenSource.Cancel();
                    }
                });

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(vaultRootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(cancellationToken);

            IVaultBackupPackageService packageBackupService =
                serviceProvider.GetRequiredService<IVaultBackupPackageService>();

            // Act
            var result =
                await packageBackupService.CreatePackageAsync(
                    destinationFilePath,
                    cancellationTokenSource.Token,
                    progress);

            // Assert
            Assert.Equal(
                DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage.CreateVaultBackupPackageResultStatus.Cancelled,
                result.Status);

            Assert.Contains(
                progress.Notifications,
                notification =>
                    notification.Stage == VaultBackupProgressStage.PublishingBackup &&
                    notification.CanCancel);

            Assert.False(File.Exists(destinationFilePath));

            Assert.Empty(
                Directory.EnumerateFiles(
                    destinationDirectory,
                    ".*.tmp",
                    SearchOption.TopDirectoryOnly));

            Assert.Empty(
                Directory.EnumerateDirectories(
                    destinationDirectory,
                    ".DeskVault-Backup-*.staging",
                    SearchOption.TopDirectoryOnly));
        }
        finally
        {
            DeleteTemporaryDirectory(backupParentDirectory);
            DeleteTemporaryDirectory(vaultRootDirectory);
        }
    }

    /// <summary>
    /// Verifies that cancellation requested before backup creation
    /// returns a cancelled outcome without creating destination entries.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenAlreadyCancelled_ReturnsCancelledWithoutCreatingDestinationEntries()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        string destinationDirectory =
            CreateTemporaryDirectory();

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    rootDirectory);

            using var cancellationTokenSource =
                new CancellationTokenSource();

            await cancellationTokenSource.CancelAsync();

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            // Act
            CreateVaultBackupResult result =
                await backupService.CreateAsync(
                    destinationDirectory,
                    cancellationTokenSource.Token);

            // Assert
            Assert.Equal(
                CreateVaultBackupResultStatus.Cancelled,
                result.Status);

            Assert.Null(
                result.BackupId);

            Assert.Null(
                result.BackupDirectoryPath);

            Assert.Empty(
                Directory.EnumerateFileSystemEntries(
                    destinationDirectory));
        }
        finally
        {
            DeleteTemporaryDirectory(
                destinationDirectory);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that cancellation during encrypted database snapshot
    /// creation removes operation-owned staging entries but preserves
    /// any unexpected file that the operation did not create.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateAsync_WhenCancelledDuringDatabaseSnapshot_CleansOnlyOperationOwnedStagingEntries(
        bool addUnownedStagingFile)
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        string destinationDirectory =
            CreateTemporaryDirectory();

        byte[]? databaseKey = null;

        const string sentinelFileName = "preserve-existing-file.txt";
        const string sentinelContent = "Unrelated destination content.";
        const string unownedStagingFileName = "unexpected-external-file.txt";
        const string unownedStagingFileContent =
            "This file was not created by the backup operation.";

        try
        {
            await using (ServiceProvider initializationProvider =
                CreateProductionServiceProvider(
                    rootDirectory))
            {
                await initializationProvider
                    .GetRequiredService<DatabaseInitializer>()
                    .InitializeAsync(
                        TestContext.Current.CancellationToken);

                EncryptionKeyMaterial databaseKeyMaterial =
                    await initializationProvider
                        .GetRequiredService<IDatabaseEncryptionKeyService>()
                        .GetKeyAsync(
                            TestContext.Current.CancellationToken);

                try
                {
                    databaseKey =
                        [.. databaseKeyMaterial.KeyBytes];
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(
                        databaseKeyMaterial.KeyBytes);
                }
            }

            await File.WriteAllTextAsync(
                Path.Combine(
                    destinationDirectory,
                    sentinelFileName),
                sentinelContent,
                TestContext.Current.CancellationToken);

            using var cancellationTokenSource =
                new CancellationTokenSource();

            Action? beforeCancellation = null;

            if (addUnownedStagingFile)
            {
                beforeCancellation = () =>
                {
                    string stagingDirectory =
                        Assert.Single(
                            Directory.EnumerateDirectories(
                                destinationDirectory,
                                ".DeskVault-Backup-*.staging",
                                SearchOption.TopDirectoryOnly));

                    File.WriteAllText(
                        Path.Combine(
                            stagingDirectory,
                            unownedStagingFileName),
                        unownedStagingFileContent);
                };
            }

            var cancellingKeyService =
                new CancellingDatabaseEncryptionKeyService(
                    databaseKey!,
                    cancellationTokenSource,
                    beforeCancellation);

            await using ServiceProvider backupProvider =
                CreateProductionServiceProvider(
                    rootDirectory,
                    cancellingKeyService);

            IVaultBackupService backupService =
                backupProvider.GetRequiredService<IVaultBackupService>();

            // Act
            CreateVaultBackupResult result =
                await backupService.CreateAsync(
                    destinationDirectory,
                    cancellationTokenSource.Token);

            // Assert
            Assert.True(
                cancellationTokenSource.IsCancellationRequested);

            Assert.Equal(
                CreateVaultBackupResultStatus.Cancelled,
                result.Status);

            Assert.Null(
                result.BackupId);

            Assert.Null(
                result.BackupDirectoryPath);

            Assert.Empty(
                Directory.EnumerateDirectories(
                    destinationDirectory,
                    "DeskVault-Backup-*",
                    SearchOption.TopDirectoryOnly));

            string[] remainingStagingDirectories =
                Directory.GetDirectories(
                    destinationDirectory,
                    ".DeskVault-Backup-*.staging",
                    SearchOption.TopDirectoryOnly);

            if (addUnownedStagingFile)
            {
                string remainingStagingDirectory =
                    Assert.Single(
                        remainingStagingDirectories);

                // The operation-owned component directories must be removed.
                Assert.Empty(
                    Directory.EnumerateDirectories(
                        remainingStagingDirectory,
                        "*",
                        SearchOption.TopDirectoryOnly));

                // Cleanup must preserve the unowned file and leave the
                // staging directory rather than recursively deleting it.
                string unownedStagingFilePath =
                    Path.Combine(
                        remainingStagingDirectory,
                        unownedStagingFileName);

                Assert.Equal(
                    unownedStagingFileContent,
                    await File.ReadAllTextAsync(
                        unownedStagingFilePath,
                        TestContext.Current.CancellationToken));

                Assert.Single(
                    Directory.EnumerateFileSystemEntries(
                        remainingStagingDirectory));
            }
            else
            {
                // With no unexpected contents, all owned staging entries
                // must be removed.
                Assert.Empty(
                    remainingStagingDirectories);
            }

            Assert.Equal(
                sentinelContent,
                await File.ReadAllTextAsync(
                    Path.Combine(
                        destinationDirectory,
                        sentinelFileName),
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            if (databaseKey is not null)
            {
                CryptographicOperations.ZeroMemory(
                    databaseKey);
            }

            DeleteTemporaryDirectory(
                destinationDirectory);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }


    /// <summary>
    /// Verifies that a file supplied as the destination is rejected
    /// without modifying that file or publishing backup output.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenDestinationIsAFile_ReturnsUnsupportedDestinationAndPreservesFile()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        string destinationParentDirectory =
            CreateTemporaryDirectory();

        const string originalContent =
            "Existing destination file must remain unchanged.";

        string destinationFilePath =
            Path.Combine(
                destinationParentDirectory,
                "destination.txt");

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    rootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(
                    TestContext.Current.CancellationToken);

            await File.WriteAllTextAsync(
                destinationFilePath,
                originalContent,
                TestContext.Current.CancellationToken);

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            // Act
            CreateVaultBackupResult result =
                await backupService.CreateAsync(
                    destinationFilePath,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(
                CreateVaultBackupResultStatus.UnsupportedDestination,
                result.Status);

            Assert.Null(result.BackupId);
            Assert.Null(result.BackupDirectoryPath);

            Assert.Equal(
                originalContent,
                await File.ReadAllTextAsync(
                    destinationFilePath,
                    TestContext.Current.CancellationToken));

            Assert.Single(
                Directory.EnumerateFiles(
                    destinationParentDirectory));
        }
        finally
        {
            DeleteTemporaryDirectory(
                destinationParentDirectory);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that a missing document artifact represented by the database
    /// snapshot prevents publication, cleans the failed staging set, and
    /// preserves an earlier completed backup and unrelated destination content.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenRequiredDocumentArtifactIsMissing_FailsWithoutPublishingAndPreservesEarlierBackup()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        string destinationDirectory =
            CreateTemporaryDirectory();

        string sourceDirectory =
            CreateTemporaryDirectory();

        const string sentinelFileName =
            "preserve-existing-destination-file.txt";

        const string sentinelContent =
            "Unrelated destination content must remain unchanged.";

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    rootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(
                    TestContext.Current.CancellationToken);

            string sourceFilePath =
                Path.Combine(
                    sourceDirectory,
                    "required-backup-document.txt");

            await File.WriteAllTextAsync(
                sourceFilePath,
                """
            This document is represented by the encrypted database snapshot.
            Its canonical encrypted artifact is required for a valid backup.
            """,
                TestContext.Current.CancellationToken);

            ImportDocumentResult importResult =
                await serviceProvider
                    .GetRequiredService<ImportDocumentHandler>()
                    .HandleAsync(
                        new ImportDocumentCommand(
                            sourceFilePath,
                            "Required Backup Document"),
                        TestContext.Current.CancellationToken);

            Assert.Equal(
                ImportDocumentResultStatus.Success,
                importResult.Status);

            Assert.NotNull(
                importResult.DocumentId);

            Guid documentId =
                importResult.DocumentId.Value;

            // Resolve the active-vault artifact path through the production
            // resolver. Its canonical GUID format must not be reconstructed here.
            string sourceArtifactPath =
                serviceProvider
                    .GetRequiredService<DocumentArtifactPathResolver>()
                    .GetPath(documentId);

            IStorageService storageService =
                serviceProvider.GetRequiredService<IStorageService>();

            Assert.True(
                storageService.IsOwnedArtifactPath(
                    documentId,
                    sourceArtifactPath));

            Assert.True(
                File.Exists(sourceArtifactPath));

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            // Act 1: create a valid completed backup before introducing
            // the missing-source-artifact condition.
            CreateVaultBackupResult firstBackupResult =
                await backupService.CreateAsync(
                    destinationDirectory,
                    TestContext.Current.CancellationToken);

            // Assert: the original backup is fully published and validated.
            Assert.Equal(
                CreateVaultBackupResultStatus.Completed,
                firstBackupResult.Status);

            Assert.NotNull(
                firstBackupResult.BackupId);

            string firstBackupDirectory =
                Assert.IsType<string>(
                    firstBackupResult.BackupDirectoryPath);

            Assert.True(
                Directory.Exists(firstBackupDirectory));

            string firstManifestPath =
                Path.Combine(
                    firstBackupDirectory,
                    VaultBackupStagedSetValidator.ManifestFileName);

            byte[] firstManifestBytes =
                await File.ReadAllBytesAsync(
                    firstManifestPath,
                    TestContext.Current.CancellationToken);

            VaultBackupManifest firstManifest =
                await VaultBackupStagedSetValidator.ValidateAsync(
                    firstBackupDirectory,
                    firstManifestBytes,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                firstBackupResult.BackupId,
                firstManifest.BackupId);

            Assert.Equal(
                4,
                firstManifest.Components.Count);

            Assert.Single(
                firstManifest.Components,
                component =>
                    component.Kind ==
                        VaultBackupComponentKind.DocumentArtifact &&
                    component.DocumentId ==
                        documentId);

            string firstBackupDocumentPath =
                Path.Combine(
                    firstBackupDirectory,
                    "Documents",
                    $"{documentId:N}.dvault");

            Assert.True(
                File.Exists(firstBackupDocumentPath));

            // Preserve an unrelated destination entry to verify that failed
            // backup cleanup does not remove content it does not own.
            string sentinelPath =
                Path.Combine(
                    destinationDirectory,
                    sentinelFileName);

            await File.WriteAllTextAsync(
                sentinelPath,
                sentinelContent,
                TestContext.Current.CancellationToken);

            // Act 2: remove the canonical source artifact while retaining
            // the document metadata in the encrypted database.
            File.Delete(
                sourceArtifactPath);

            Assert.False(
                File.Exists(sourceArtifactPath));

            Assert.NotNull(
                await serviceProvider
                    .GetRequiredService<IDocumentRepository>()
                    .GetByIdAsync(
                        documentId,
                        TestContext.Current.CancellationToken));

            // Act 3: retry backup. The database snapshot still represents
            // the document, but its required canonical encrypted artifact
            // is no longer available.
            CreateVaultBackupResult failedBackupResult =
                await backupService.CreateAsync(
                    destinationDirectory,
                    TestContext.Current.CancellationToken);

            // Assert: the backup fails closed and reports no completed identity
            // or published directory.
            Assert.Equal(
                CreateVaultBackupResultStatus.InvalidSourceState,
                failedBackupResult.Status);

            Assert.Null(
                failedBackupResult.BackupId);

            Assert.Null(
                failedBackupResult.BackupDirectoryPath);

            // The earlier completed backup must remain the only published backup.
            string retainedBackupDirectory =
                Assert.Single(
                    Directory.EnumerateDirectories(
                        destinationDirectory,
                        "DeskVault-Backup-*",
                        SearchOption.TopDirectoryOnly));

            Assert.Equal(
                firstBackupDirectory,
                retainedBackupDirectory,
                ignoreCase: true);

            // The failed attempt must not leave an ambiguous staging directory.
            Assert.Empty(
                Directory.EnumerateDirectories(
                    destinationDirectory,
                    ".DeskVault-Backup-*.staging",
                    SearchOption.TopDirectoryOnly));

            // The original completed backup must remain independently valid
            // and retain its original component inventory.
            byte[] retainedManifestBytes =
                await File.ReadAllBytesAsync(
                    Path.Combine(
                        retainedBackupDirectory,
                        VaultBackupStagedSetValidator.ManifestFileName),
                    TestContext.Current.CancellationToken);

            Assert.True(
                firstManifestBytes.SequenceEqual(
                    retainedManifestBytes));

            VaultBackupManifest retainedManifest =
                await VaultBackupStagedSetValidator.ValidateAsync(
                    retainedBackupDirectory,
                    retainedManifestBytes,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                firstBackupResult.BackupId,
                retainedManifest.BackupId);

            Assert.Equal(
                4,
                retainedManifest.Components.Count);

            Assert.Single(
                retainedManifest.Components,
                component =>
                    component.Kind ==
                        VaultBackupComponentKind.DocumentArtifact &&
                    component.DocumentId ==
                        documentId);

            Assert.True(
                File.Exists(firstBackupDocumentPath));

            // Unrelated destination content must remain unchanged.
            Assert.Equal(
                sentinelContent,
                await File.ReadAllTextAsync(
                    sentinelPath,
                    TestContext.Current.CancellationToken));
        }
        finally
        {
            DeleteTemporaryDirectory(
                sourceDirectory);

            DeleteTemporaryDirectory(
                destinationDirectory);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that Windows ACL denial of destination directory creation
    /// produces a safe failure and preserves an earlier completed backup.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenDestinationDeniesDirectoryCreation_ReturnsIoOrSecurityFailureAndPreservesEarlierBackup()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        string destinationDirectory =
            CreateTemporaryDirectory();

        var destinationInfo =
            new DirectoryInfo(destinationDirectory);

        DirectorySecurity? originalSecurity = null;

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    rootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(
                    TestContext.Current.CancellationToken);

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            // Establish an earlier completed backup that must remain valid.
            CreateVaultBackupResult originalResult =
                await backupService.CreateAsync(
                    destinationDirectory,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                CreateVaultBackupResultStatus.Completed,
                originalResult.Status);

            string originalBackupDirectory =
                Assert.IsType<string>(
                    originalResult.BackupDirectoryPath);

            Dictionary<string, byte[]> originalFiles =
                await CaptureDirectoryFilesAsync(
                    originalBackupDirectory,
                    TestContext.Current.CancellationToken);

            Assert.Contains(
                VaultBackupStagedSetValidator.ManifestFileName,
                originalFiles.Keys);

            await VaultBackupStagedSetValidator.ValidateAsync(
                originalBackupDirectory,
                originalFiles[
                    VaultBackupStagedSetValidator.ManifestFileName],
                TestContext.Current.CancellationToken);

            // Preserve the original DACL independently so it can be restored
            // before temporary test-directory cleanup.
            originalSecurity =
                destinationInfo.GetAccessControl();

            DirectorySecurity deniedSecurity =
                destinationInfo.GetAccessControl();

            SecurityIdentifier currentUserSid =
                GetCurrentWindowsUserSid();

            // Deny creation of child directories without denying read access,
            // so existing completed backups remain inspectable.
            deniedSecurity.AddAccessRule(
                new FileSystemAccessRule(
                    currentUserSid,
                    FileSystemRights.CreateDirectories,
                    AccessControlType.Deny));

            destinationInfo.SetAccessControl(
                deniedSecurity);

            // Confirm that the Windows ACL actually denies directory creation.
            string deniedDirectoryProbe =
                Path.Combine(
                    destinationDirectory,
                    ".DeskVault-DeniedDirectory-Probe");

            Assert.Throws<UnauthorizedAccessException>(
                () => Directory.CreateDirectory(
                    deniedDirectoryProbe));

            Assert.False(
                Directory.Exists(deniedDirectoryProbe));

            // Act
            CreateVaultBackupResult failedResult =
                await backupService.CreateAsync(
                    destinationDirectory,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(
                CreateVaultBackupResultStatus.IoOrSecurityFailure,
                failedResult.Status);

            Assert.Null(failedResult.BackupId);
            Assert.Null(failedResult.BackupDirectoryPath);

            // Directory creation was denied at the destination root.
            Assert.Empty(
                Directory.EnumerateDirectories(
                    destinationDirectory,
                    ".DeskVault-Backup-*.staging",
                    SearchOption.TopDirectoryOnly));

            string retainedBackupDirectory =
                Assert.Single(
                    Directory.EnumerateDirectories(
                        destinationDirectory,
                        "DeskVault-Backup-*",
                        SearchOption.TopDirectoryOnly));

            Assert.Equal(
                originalBackupDirectory,
                retainedBackupDirectory,
                ignoreCase: true);

            // The earlier backup must retain its complete file inventory and
            // exact bytes, even while the restrictive destination ACL is active.
            await AssertDirectoryFilesUnchangedAsync(
                originalBackupDirectory,
                originalFiles,
                TestContext.Current.CancellationToken);

            await VaultBackupStagedSetValidator.ValidateAsync(
                originalBackupDirectory,
                originalFiles[
                    VaultBackupStagedSetValidator.ManifestFileName],
                TestContext.Current.CancellationToken);
        }
        finally
        {
            // Restore the original security descriptor before removing
            // the isolated destination directory.
            try
            {
                if (originalSecurity is not null)
                {
                    destinationInfo.SetAccessControl(
                        originalSecurity);
                }
            }
            finally
            {
                DeleteTemporaryDirectory(
                    destinationDirectory);

                DeleteTemporaryDirectory(
                    rootDirectory);
            }
        }
    }

    /// <summary>
    /// Verifies that an inherited Windows ACL denying file creation inside
    /// newly created staging directories causes a safe failure and preserves
    /// an earlier completed backup.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenStagingDirectoriesDenyFileCreation_ReturnsIoOrSecurityFailureAndPreservesEarlierBackup()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        string destinationDirectory =
            CreateTemporaryDirectory();

        var destinationInfo =
            new DirectoryInfo(destinationDirectory);

        DirectorySecurity? originalSecurity = null;

        try
        {
            await using ServiceProvider serviceProvider =
                CreateProductionServiceProvider(
                    rootDirectory);

            await serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(
                    TestContext.Current.CancellationToken);

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            // Establish an earlier completed backup before changing permissions.
            CreateVaultBackupResult originalResult =
                await backupService.CreateAsync(
                    destinationDirectory,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                CreateVaultBackupResultStatus.Completed,
                originalResult.Status);

            string originalBackupDirectory =
                Assert.IsType<string>(
                    originalResult.BackupDirectoryPath);

            Dictionary<string, byte[]> originalFiles =
                await CaptureDirectoryFilesAsync(
                    originalBackupDirectory,
                    TestContext.Current.CancellationToken);

            Assert.Contains(
                VaultBackupStagedSetValidator.ManifestFileName,
                originalFiles.Keys);

            await VaultBackupStagedSetValidator.ValidateAsync(
                originalBackupDirectory,
                originalFiles[
                    VaultBackupStagedSetValidator.ManifestFileName],
                TestContext.Current.CancellationToken);

            originalSecurity =
                destinationInfo.GetAccessControl();

            DirectorySecurity deniedSecurity =
                destinationInfo.GetAccessControl();

            SecurityIdentifier currentUserSid =
                GetCurrentWindowsUserSid();

            // Allow directory creation but deny file creation. Container
            // inheritance carries the denial into newly created staging
            // component directories such as Database.
            deniedSecurity.AddAccessRule(
                new FileSystemAccessRule(
                    currentUserSid,
                    FileSystemRights.CreateFiles,
                    InheritanceFlags.ContainerInherit,
                    PropagationFlags.None,
                    AccessControlType.Deny));

            destinationInfo.SetAccessControl(
                deniedSecurity);

            // Verify that directory creation is still allowed under this ACL.
            string probeDirectory =
                Path.Combine(
                    destinationDirectory,
                    ".DeskVault-FileCreation-Probe");

            Directory.CreateDirectory(
                probeDirectory);

            try
            {
                // Verify that a child directory inherits the actual file-
                // creation denial before testing the backup operation.
                string probeFile =
                    Path.Combine(
                        probeDirectory,
                        "probe.tmp");

                Assert.Throws<UnauthorizedAccessException>(
                    () =>
                    {
                        using var stream =
                            new FileStream(
                                probeFile,
                                FileMode.CreateNew,
                                FileAccess.ReadWrite,
                                FileShare.None);
                    });

                Assert.False(
                    File.Exists(probeFile));
            }
            finally
            {
                Directory.Delete(
                    probeDirectory);
            }

            // Act
            CreateVaultBackupResult failedResult =
                await backupService.CreateAsync(
                    destinationDirectory,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(
                CreateVaultBackupResultStatus.IoOrSecurityFailure,
                failedResult.Status);

            Assert.Null(failedResult.BackupId);
            Assert.Null(failedResult.BackupDirectoryPath);

            // The operation should have removed its staging directories because
            // it did not successfully reserve the database snapshot file.
            Assert.Empty(
                Directory.EnumerateDirectories(
                    destinationDirectory,
                    ".DeskVault-Backup-*.staging",
                    SearchOption.TopDirectoryOnly));

            string retainedBackupDirectory =
                Assert.Single(
                    Directory.EnumerateDirectories(
                        destinationDirectory,
                        "DeskVault-Backup-*",
                        SearchOption.TopDirectoryOnly));

            Assert.Equal(
                originalBackupDirectory,
                retainedBackupDirectory,
                ignoreCase: true);

            await AssertDirectoryFilesUnchangedAsync(
                originalBackupDirectory,
                originalFiles,
                TestContext.Current.CancellationToken);

            await VaultBackupStagedSetValidator.ValidateAsync(
                originalBackupDirectory,
                originalFiles[
                    VaultBackupStagedSetValidator.ManifestFileName],
                TestContext.Current.CancellationToken);
        }
        finally
        {
            try
            {
                if (originalSecurity is not null)
                {
                    destinationInfo.SetAccessControl(
                        originalSecurity);
                }
            }
            finally
            {
                DeleteTemporaryDirectory(
                    destinationDirectory);

                DeleteTemporaryDirectory(
                    rootDirectory);
            }
        }
    }

    /// <summary>
    /// Builds the production Application and Infrastructure registrations
    /// against an isolated temporary vault root.
    /// </summary>
    /// <param name="rootDirectory">
    /// The isolated root directory assigned to DeskVaultDataPaths.
    /// </param>
    /// <param name="databaseEncryptionKeyServiceOverride">
    /// An optional database-key retrieval override used to coordinate
    /// deterministic cancellation tests.
    /// </param>
    /// <returns>
    /// An authenticated production-composition service provider.
    /// </returns>
    private static ServiceProvider CreateProductionServiceProvider(
        string rootDirectory,
        IDatabaseEncryptionKeyService? databaseEncryptionKeyServiceOverride = null)
    {
        var services =
            new ServiceCollection();

        services.AddLogging();

        // Capture only the source-controlled safe backup diagnostics in
        // this integration-test fixture when a backup operation fails.
        services.AddSingleton<
            Microsoft.Extensions.Logging.ILoggerProvider,
            VaultBackupDiagnosticLoggerProvider>();

        IConfiguration configuration =
            new ConfigurationBuilder()
                .Build();

        services.AddSingleton(
            new DeskVaultDataPaths(
                rootDirectory));

        services.AddSingleton(
            new DocumentProcessingOptions());

        services.AddApplication();

        services.AddInfrastructure(
            configuration);

        if (databaseEncryptionKeyServiceOverride is not null)
        {
            // The last registration is resolved by the backup snapshot
            // service and allows deterministic cancellation at key retrieval.
            services.AddSingleton<IDatabaseEncryptionKeyService>(
                _ => databaseEncryptionKeyServiceOverride);
        }

        ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        AuthenticateSession(
            serviceProvider.GetRequiredService<IApplicationSecuritySession>());

        return serviceProvider;
    }

    /// <summary>
    /// Completes a successful authentication transition for the isolated
    /// application security session used by the integration test.
    /// </summary>
    private static void AuthenticateSession(
        IApplicationSecuritySession securitySession)
    {
        ApplicationSecuritySessionAttempt attempt =
            securitySession.BeginAuthentication();

        Assert.True(
            securitySession.TryCompleteAuthentication(
                attempt,
                ApplicationAuthenticationOutcome.Succeeded));
    }

    /// <summary>
    /// Creates an isolated temporary directory for one integration-test resource.
    /// </summary>
    private static string CreateTemporaryDirectory()
    {
        string directory =
            Path.Combine(
                Path.GetTempPath(),
                "DeskVaultVaultBackupIntegrationTests",
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(
            directory);

        return directory;
    }

    /// <summary>
    /// Removes an isolated temporary directory after its resources are disposed.
    /// </summary>
    private static void DeleteTemporaryDirectory(
        string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(
                directory,
                recursive: true);
        }
    }

    /// <summary>
    /// Gets the SID of the Windows account executing the current integration test.
    /// </summary>
    private static SecurityIdentifier GetCurrentWindowsUserSid()
    {
        using WindowsIdentity identity =
            WindowsIdentity.GetCurrent();

        return identity.User ??
               throw new InvalidOperationException(
                   "The current Windows user SID is unavailable.");
    }

    /// <summary>
    /// Captures every file beneath a directory using its relative path
    /// and exact contents.
    /// </summary>
    private static async Task<Dictionary<string, byte[]>>
        CaptureDirectoryFilesAsync(
            string directory,
            CancellationToken cancellationToken)
    {
        var snapshot =
            new Dictionary<string, byte[]>(
                StringComparer.OrdinalIgnoreCase);

        foreach (string filePath in Directory.EnumerateFiles(
                     directory,
                     "*",
                     SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string relativePath =
                Path.GetRelativePath(
                    directory,
                    filePath);

            byte[] content =
                await File.ReadAllBytesAsync(
                    filePath,
                    cancellationToken);

            snapshot.Add(
                relativePath,
                content);
        }

        return snapshot;
    }

    /// <summary>
    /// Verifies the exact file inventory and byte contents of a previously
    /// captured backup directory.
    /// </summary>
    private static async Task AssertDirectoryFilesUnchangedAsync(
        string directory,
        IReadOnlyDictionary<string, byte[]> expectedFiles,
        CancellationToken cancellationToken)
    {
        string[] actualRelativePaths =
            [.. Directory.EnumerateFiles(
                    directory,
                    "*",
                    SearchOption.AllDirectories)
                .Select(
                    path => Path.GetRelativePath(
                        directory,
                        path))
                .OrderBy(
                    path => path,
                    StringComparer.OrdinalIgnoreCase)];

        string[] expectedRelativePaths =
            [.. expectedFiles.Keys
                .OrderBy(
                    path => path,
                    StringComparer.OrdinalIgnoreCase)];

        Assert.Equal(
            expectedRelativePaths,
            actualRelativePaths);

        foreach (KeyValuePair<string, byte[]> expectedFile
                 in expectedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[] actualContent =
                await File.ReadAllBytesAsync(
                    Path.Combine(
                        directory,
                        expectedFile.Key),
                    cancellationToken);

            Assert.True(
                expectedFile.Value.SequenceEqual(actualContent),
                $"The completed backup file changed: {expectedFile.Key}");
        }
    }

    /// <summary>
    /// Supplies the existing database encryption key and requests
    /// cancellation immediately after the snapshot service retrieves it.
    /// </summary>
    private sealed class CancellingDatabaseEncryptionKeyService :
        IDatabaseEncryptionKeyService,
        IDisposable
    {
        private readonly CancellationTokenSource _cancellationTokenSource;
        private readonly Action? _beforeCancellation;

        private byte[]? _keyBytes;

        /// <summary>
        /// Initializes the cancellation-controlled key service.
        /// </summary>
        /// <param name="keyBytes">
        /// The existing database encryption key supplied to the snapshot service.
        /// </param>
        /// <param name="cancellationTokenSource">
        /// The token source cancelled after the optional callback completes.
        /// </param>
        /// <param name="beforeCancellation">
        /// An optional deterministic action performed after key retrieval
        /// and immediately before cancellation is requested.
        /// </param>
        public CancellingDatabaseEncryptionKeyService(
            byte[] keyBytes,
            CancellationTokenSource cancellationTokenSource,
            Action? beforeCancellation = null)
        {
            ArgumentNullException.ThrowIfNull(keyBytes);
            ArgumentNullException.ThrowIfNull(cancellationTokenSource);

            _keyBytes =
                [.. keyBytes];

            _cancellationTokenSource =
                cancellationTokenSource;

            _beforeCancellation =
                beforeCancellation;
        }

        /// <inheritdoc />
        public Task<EncryptionKeyMaterial> GetKeyAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[] keyBytes =
                Volatile.Read(ref _keyBytes)
                ?? throw new ObjectDisposedException(
                    nameof(CancellingDatabaseEncryptionKeyService));

            // Execute the optional test interleaving after the backup
            // staging root and component directories have been created.
            _beforeCancellation?.Invoke();

            // The awaited retrieval completes, then the snapshot service
            // observes cancellation at its next safe operation boundary.
            _cancellationTokenSource.Cancel();

            return Task.FromResult(
                new EncryptionKeyMaterial(
                    [.. keyBytes],
                    Guid.NewGuid(),
                    keyVersion: 1));
        }

        /// <summary>
        /// Clears the key buffer owned by this test service.
        /// </summary>
        public void Dispose()
        {
            byte[]? keyBytes =
                Interlocked.Exchange(
                    ref _keyBytes,
                    null);

            if (keyBytes is not null)
            {
                CryptographicOperations.ZeroMemory(
                    keyBytes);
            }
        }
    }
    /// <summary>
    /// Records progress notifications synchronously for deterministic
    /// operation-stage assertions.
    /// </summary>
    /// <typeparam name="TProgress">
    /// The type of progress notification being recorded.
    /// </typeparam>
    private sealed class RecordingProgress<TProgress> : IProgress<TProgress>
    {
        private readonly List<TProgress> _notifications = [];
        private readonly Action<TProgress>? _onReport;

        /// <summary>
        /// Initializes the progress recorder with an optional synchronous callback.
        /// </summary>
        /// <param name="onReport">The callback invoked after a notification is recorded.</param>
        public RecordingProgress(Action<TProgress>? onReport = null)
        {
            _onReport = onReport;
        }

        /// <summary>
        /// Gets the notifications received in their original reporting order.
        /// </summary>
        public IReadOnlyList<TProgress> Notifications =>
            _notifications;

        /// <summary>
        /// Records one notification without scheduling asynchronous work.
        /// </summary>
        /// <param name="value">
        /// The notification supplied by the operation.
        /// </param>
        public void Report(TProgress value)
        {
            _notifications.Add(value);
            _onReport?.Invoke(value);
        }
    }
}
