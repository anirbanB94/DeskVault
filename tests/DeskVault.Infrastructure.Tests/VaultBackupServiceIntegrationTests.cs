using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.VaultBackup.Commands.CreateVaultBackup;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies complete encrypted vault-backup creation through the
/// production Infrastructure dependency-injection composition.
/// </summary>
public sealed class VaultBackupServiceIntegrationTests
{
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
}
