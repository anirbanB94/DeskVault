using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Restore;
using System.Text.Json;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies that rollback-backup cleanup inventories include only entries
/// owned by the operation and backup identities reserved in the preparation intent.
/// </summary>
public sealed class VaultRestorePreparationRollbackBackupCleanupInventoryBuilderTests
{
    /// <summary>Verifies that an empty reserved operation directory is the only inventoried entry.</summary>
    [Fact]
    public async Task BuildAsync_WhenOperationDirectoryIsEmpty_IncludesOnlyReservedOperationDirectory()
    {
        // Arrange
        using var fixture = new TestFixture();
        Directory.CreateDirectory(fixture.OperationDirectory);

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert
        VaultRestorePreparationCleanupEntry entry = Assert.Single(entries);
        Assert.Equal(VaultRestorePreparationCleanupRoot.RollbackBackupRoot, entry.Root);
        Assert.Equal(fixture.Intent.OperationId.ToString("N"), entry.RelativePath);
        Assert.True(entry.IsDirectory);
    }

    /// <summary>Verifies that a valid initial marker authorizes only known partial database files.</summary>
    [Fact]
    public async Task BuildAsync_WhenInitialOwnershipRecordAndPartialDatabaseExist_InventoriesOnlyReservedFiles()
    {
        // Arrange
        using var fixture = new TestFixture();
        fixture.CreateStagingDirectories();

        await fixture.WriteOwnershipRecordAsync(
            VaultBackupStagingOwnershipRecord.Create(
                fixture.Intent.PreviousBackupId,
                DateTimeOffset.UtcNow));

        string databasePath = Path.Combine(
            fixture.StagingDirectory,
            VaultBackupComponentPaths.DatabaseSnapshot.Replace('/', Path.DirectorySeparatorChar));
        await File.WriteAllTextAsync(
            databasePath,
            "partial snapshot",
            TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert
        Assert.Contains(
            entries,
            entry => entry.RelativePath ==
                $"{fixture.Intent.OperationId:N}/{fixture.StagingDirectoryName}/Database/DeskVault.db" &&
                !entry.IsDirectory);

        Assert.Contains(
            entries,
            entry => entry.RelativePath ==
                $"{fixture.Intent.OperationId:N}/{fixture.StagingDirectoryName}/Database" &&
                entry.IsDirectory);

        Assert.DoesNotContain(
            entries,
            entry => entry.RelativePath.Contains("Documents/", StringComparison.Ordinal));
    }

    /// <summary>Verifies that document files are inventoried only after their IDs are durably captured.</summary>
    [Fact]
    public async Task BuildAsync_WhenDocumentInventoryWasCaptured_IncludesOnlyReservedDocumentArtifactPaths()
    {
        // Arrange
        using var fixture = new TestFixture();
        fixture.CreateStagingDirectories();

        Guid documentId = Guid.NewGuid();
        VaultBackupStagingOwnershipRecord ownershipRecord =
            VaultBackupStagingOwnershipRecord.Create(
                fixture.Intent.PreviousBackupId,
                DateTimeOffset.UtcNow)
            .WithDocumentInventory([documentId]);

        await fixture.WriteOwnershipRecordAsync(ownershipRecord);

        string documentRelativePath =
            VaultBackupComponentPaths.GetDocumentArtifactPath(documentId);
        string documentPath = Path.Combine(
            fixture.StagingDirectory,
            documentRelativePath.Replace('/', Path.DirectorySeparatorChar));

        await File.WriteAllTextAsync(
            documentPath,
            "partial encrypted artifact",
            TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert
        Assert.Contains(
            entries,
            entry => entry.RelativePath ==
                $"{fixture.Intent.OperationId:N}/{fixture.StagingDirectoryName}/{documentRelativePath}" &&
                !entry.IsDirectory);
    }

    /// <summary>Verifies that an interrupted inventory-marker replacement does not authorize uncaptured document files.</summary>
    [Fact]
    public async Task BuildAsync_WhenInventoryMarkerTemporaryExistsBeforeAtomicReplace_IncludesOnlyCapturedKnownPaths()
    {
        // Arrange
        using var fixture = new TestFixture();
        fixture.CreateStagingDirectories();

        DateTimeOffset createdAt = DateTimeOffset.UtcNow;
        VaultBackupStagingOwnershipRecord originalRecord =
            VaultBackupStagingOwnershipRecord.Create(
                fixture.Intent.PreviousBackupId,
                createdAt);

        VaultBackupStagingOwnershipRecord nextRecord =
            originalRecord.WithDocumentInventory([Guid.NewGuid()]);

        await fixture.WriteOwnershipRecordAsync(originalRecord);
        await fixture.WriteTemporaryOwnershipRecordAsync(nextRecord);

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert
        Assert.Contains(
            entries,
            entry => entry.RelativePath ==
                $"{fixture.Intent.OperationId:N}/{fixture.StagingDirectoryName}/{VaultBackupStagingOwnershipRecord.TemporaryOwnershipFileName}" &&
                !entry.IsDirectory);

        Assert.DoesNotContain(
            entries,
            entry => entry.RelativePath.Contains("Documents/", StringComparison.Ordinal) &&
                !entry.IsDirectory);
    }

    /// <summary>Verifies that an unknown staging file fails closed and remains untouched.</summary>
    [Fact]
    public async Task BuildAsync_WhenStagingContainsUnreservedFile_ThrowsAndPreservesFile()
    {
        // Arrange
        using var fixture = new TestFixture();
        fixture.CreateStagingDirectories();

        await fixture.WriteOwnershipRecordAsync(
            VaultBackupStagingOwnershipRecord.Create(
                fixture.Intent.PreviousBackupId,
                DateTimeOffset.UtcNow));

        string unexpectedFile = Path.Combine(
            fixture.StagingDirectory,
            "unexpected.bin");
        await File.WriteAllTextAsync(
            unexpectedFile,
            "must remain untouched",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        // Assert
        Assert.True(File.Exists(unexpectedFile));
    }

    /// <summary>Verifies that a syntactically torn initial marker is recoverable only when it is the sole entry.</summary>
    [Fact]
    public async Task BuildAsync_WhenInitialOwnershipMarkerIsInterruptedAndNoComponentsExist_AllowsMarkerOnlyCleanup()
    {
        // Arrange
        using var fixture = new TestFixture();
        Directory.CreateDirectory(fixture.OperationDirectory);
        Directory.CreateDirectory(fixture.StagingDirectory);

        await File.WriteAllTextAsync(
            Path.Combine(
                fixture.StagingDirectory,
                VaultBackupStagingOwnershipRecord.OwnershipFileName),
            "{",
            TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert
        Assert.Contains(
            entries,
            entry => entry.RelativePath ==
                $"{fixture.Intent.OperationId:N}/{fixture.StagingDirectoryName}/{VaultBackupStagingOwnershipRecord.OwnershipFileName}" &&
                !entry.IsDirectory);
    }

    /// <summary>Verifies that a valid marker for a different backup ID fails closed and is preserved.</summary>
    [Fact]
    public async Task BuildAsync_WhenOwnershipRecordUsesUnreservedBackupId_ThrowsAndPreservesMarker()
    {
        // Arrange
        using var fixture = new TestFixture();
        fixture.CreateStagingDirectories();

        string markerPath = Path.Combine(
            fixture.StagingDirectory,
            VaultBackupStagingOwnershipRecord.OwnershipFileName);

        await fixture.WriteOwnershipRecordAsync(
            VaultBackupStagingOwnershipRecord.Create(
                Guid.NewGuid(),
                DateTimeOffset.UtcNow));

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        // Assert
        Assert.True(File.Exists(markerPath));
    }

    /// <summary>
    /// Verifies that a marker-retired rollback staging directory is accepted
    /// only when its complete manifest inventory matches the reserved backup.
    /// </summary>
    [Fact]
    public async Task BuildAsync_WhenStagingOwnershipMarkerWasRetiredAndManifestMatches_UsesManifestAsOwnershipProof()
    {
        // Arrange
        using var fixture = new TestFixture();

        (Guid documentId, string manifestPath) =
            await CreateMarkerRetiredBackupAsync(
                fixture.StagingDirectory,
                fixture.Intent.PreviousBackupId,
                TestContext.Current.CancellationToken);

        // The ownership marker is deliberately absent. The complete manifest
        // and exact staged component inventory must establish cleanup ownership.
        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.StagingDirectory,
                    VaultBackupStagingOwnershipRecord.OwnershipFileName)));

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert
        AssertExactManifestOwnedInventory(
            fixture,
            fixture.StagingDirectoryName,
            documentId,
            entries);

        Assert.True(File.Exists(manifestPath));
    }

    /// <summary>
    /// Verifies that a published completed rollback backup is inventoried
    /// from its validated manifest after the staging directory is renamed.
    /// </summary>
    [Fact]
    public async Task BuildAsync_WhenCompletedRollbackBackupHasMatchingManifest_IncludesOnlyValidatedInventory()
    {
        // Arrange
        using var fixture = new TestFixture();

        string completedDirectoryName =
            $"DeskVault-Backup-{fixture.Intent.PreviousBackupId:N}";

        string completedDirectory =
            Path.Combine(
                fixture.OperationDirectory,
                completedDirectoryName);

        (Guid documentId, string manifestPath) =
            await CreateMarkerRetiredBackupAsync(
                fixture.StagingDirectory,
                fixture.Intent.PreviousBackupId,
                TestContext.Current.CancellationToken);

        Directory.Move(
            fixture.StagingDirectory,
            completedDirectory);

        manifestPath =
            Path.Combine(
                completedDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert
        AssertExactManifestOwnedInventory(
            fixture,
            completedDirectoryName,
            documentId,
            entries);

        Assert.True(File.Exists(manifestPath));
        Assert.True(Directory.Exists(completedDirectory));
    }

    /// <summary>
    /// Verifies that a marker-retired rollback backup cannot be adopted when
    /// its manifest contains a different backup identity than the intent.
    /// </summary>
    [Fact]
    public async Task BuildAsync_WhenMarkerRetiredManifestUsesUnreservedBackupId_FailsClosed()
    {
        // Arrange
        using var fixture = new TestFixture();

        (_, string manifestPath) =
            await CreateMarkerRetiredBackupAsync(
                fixture.StagingDirectory,
                Guid.NewGuid(),
                TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        // Assert
        Assert.True(File.Exists(manifestPath));
        Assert.True(Directory.Exists(fixture.StagingDirectory));

        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.StagingDirectory,
                    VaultBackupStagingOwnershipRecord.OwnershipFileName)));
    }

    /// <summary>
    /// Verifies that an unmanifested component file prevents marker-retired
    /// rollback staging cleanup and remains untouched.
    /// </summary>
    [Fact]
    public async Task BuildAsync_WhenMarkerRetiredBackupContainsUnreservedFile_FailsClosed()
    {
        // Arrange
        using var fixture = new TestFixture();

        (_, string manifestPath) =
            await CreateMarkerRetiredBackupAsync(
                fixture.StagingDirectory,
                fixture.Intent.PreviousBackupId,
                TestContext.Current.CancellationToken);

        string unexpectedFilePath =
            Path.Combine(
                fixture.StagingDirectory,
                "Documents",
                "unreserved-rollback-artifact.bin");

        await File.WriteAllTextAsync(
            unexpectedFilePath,
            "This file is not declared by the rollback manifest.",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        // Assert
        Assert.True(File.Exists(manifestPath));
        Assert.True(File.Exists(unexpectedFilePath));

        Assert.Equal(
            "This file is not declared by the rollback manifest.",
            await File.ReadAllTextAsync(
                unexpectedFilePath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a completed rollback backup missing a declared component
    /// is not accepted as an operation-owned cleanup inventory.
    /// </summary>
    [Fact]
    public async Task BuildAsync_WhenCompletedBackupIsMissingDeclaredComponent_FailsClosed()
    {
        // Arrange
        using var fixture = new TestFixture();

        string completedDirectoryName =
            $"DeskVault-Backup-{fixture.Intent.PreviousBackupId:N}";

        string completedDirectory =
            Path.Combine(
                fixture.OperationDirectory,
                completedDirectoryName);

        (_, string manifestPath) =
            await CreateMarkerRetiredBackupAsync(
                fixture.StagingDirectory,
                fixture.Intent.PreviousBackupId,
                TestContext.Current.CancellationToken);

        Directory.Move(
            fixture.StagingDirectory,
            completedDirectory);

        manifestPath =
            Path.Combine(
                completedDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        string missingComponentPath =
            Path.Combine(
                completedDirectory,
                VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery.Replace(
                    '/',
                    Path.DirectorySeparatorChar));

        File.Delete(missingComponentPath);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        // Assert
        Assert.True(File.Exists(manifestPath));
        Assert.False(File.Exists(missingComponentPath));
        Assert.True(Directory.Exists(completedDirectory));
    }

    /// <summary>
    /// Verifies that malformed manifest data cannot establish ownership
    /// of a marker-retired rollback staging directory.
    /// </summary>
    [Fact]
    public async Task BuildAsync_WhenMarkerRetiredBackupManifestIsMalformed_FailsClosed()
    {
        // Arrange
        using var fixture = new TestFixture();

        (_, string manifestPath) =
            await CreateMarkerRetiredBackupAsync(
                fixture.StagingDirectory,
                fixture.Intent.PreviousBackupId,
                TestContext.Current.CancellationToken);

        await File.WriteAllTextAsync(
            manifestPath,
            "{",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        // Assert
        Assert.True(File.Exists(manifestPath));
        Assert.True(Directory.Exists(fixture.StagingDirectory));
    }

    /// <summary>
    /// Verifies the exact directory and file inventory returned for a
    /// completed manifest-owned rollback backup.
    /// </summary>
    private static void AssertExactManifestOwnedInventory(
        TestFixture fixture,
        string backupDirectoryName,
        Guid documentId,
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries)
    {
        string operationPrefix =
            fixture.Intent.OperationId.ToString("N");

        string backupPrefix =
            $"{operationPrefix}/{backupDirectoryName}";

        string documentRelativePath =
            VaultBackupComponentPaths.GetDocumentArtifactPath(documentId);

        string[] expectedDirectoryPaths =
        [
            operationPrefix,
            backupPrefix,
            $"{backupPrefix}/Database",
            $"{backupPrefix}/Documents",
            $"{backupPrefix}/Security"
        ];

        string[] expectedFilePaths =
        [
            $"{backupPrefix}/{VaultBackupStagedSetValidator.ManifestFileName}",
            $"{backupPrefix}/{VaultBackupComponentPaths.DatabaseSnapshot}",
            $"{backupPrefix}/{documentRelativePath}",
            $"{backupPrefix}/{VaultBackupComponentPaths.DocumentEncryptionKeyRecovery}",
            $"{backupPrefix}/{VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery}"
        ];

        Assert.Equal(
            expectedDirectoryPaths.Length + expectedFilePaths.Length,
            entries.Count);

        Assert.All(
            entries,
            entry => Assert.Equal(
                VaultRestorePreparationCleanupRoot.RollbackBackupRoot,
                entry.Root));

        foreach (string expectedDirectoryPath in expectedDirectoryPaths)
        {
            Assert.Contains(
                entries,
                entry =>
                    entry.RelativePath == expectedDirectoryPath &&
                    entry.IsDirectory);
        }

        foreach (string expectedFilePath in expectedFilePaths)
        {
            Assert.Contains(
                entries,
                entry =>
                    entry.RelativePath == expectedFilePath &&
                    !entry.IsDirectory);
        }
    }

    /// <summary>
    /// Creates a complete manifest-owned backup tree with database, document
    /// and protected key-recovery components but no staging ownership marker.
    /// </summary>
    /// <param name="backupDirectory">The staging or completed directory to populate.</param>
    /// <param name="backupId">The backup identity recorded in the manifest.</param>
    /// <param name="cancellationToken">Cancels component and manifest file writes.</param>
    /// <returns>The document identity and manifest path.</returns>
    private static async Task<(Guid DocumentId, string ManifestPath)>
        CreateMarkerRetiredBackupAsync(
            string backupDirectory,
            Guid backupId,
            CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(backupDirectory);
        ArgumentOutOfRangeException.ThrowIfEqual(backupId, Guid.Empty);

        string databaseDirectory =
            Path.Combine(backupDirectory, "Database");

        string documentsDirectory =
            Path.Combine(backupDirectory, "Documents");

        string securityDirectory =
            Path.Combine(backupDirectory, "Security");

        Directory.CreateDirectory(databaseDirectory);
        Directory.CreateDirectory(documentsDirectory);
        Directory.CreateDirectory(securityDirectory);

        Guid documentId = Guid.NewGuid();
        Guid documentKeyId = Guid.NewGuid();
        Guid databaseKeyId = Guid.NewGuid();

        byte[] databaseContents =
            System.Text.Encoding.UTF8.GetBytes(
                "rollback-backup-database-snapshot");

        byte[] documentContents =
            System.Text.Encoding.UTF8.GetBytes(
                "rollback-backup-encrypted-document-artifact");

        byte[] documentKeyContents =
            System.Text.Encoding.UTF8.GetBytes(
                "rollback-backup-protected-document-key");

        byte[] databaseKeyContents =
            System.Text.Encoding.UTF8.GetBytes(
                "rollback-backup-protected-database-key");

        string documentRelativePath =
            VaultBackupComponentPaths.GetDocumentArtifactPath(
                documentId);

        string documentKeyRelativePath =
            VaultBackupComponentPaths.DocumentEncryptionKeyRecovery;

        string databaseKeyRelativePath =
            VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery;

        var componentContents =
            new Dictionary<string, byte[]>(StringComparer.Ordinal)
            {
                [VaultBackupComponentPaths.DatabaseSnapshot] = databaseContents,
                [documentRelativePath] = documentContents,
                [documentKeyRelativePath] = documentKeyContents,
                [databaseKeyRelativePath] = databaseKeyContents
            };

        foreach ((string relativePath, byte[] contents) in componentContents)
        {
            string componentPath =
                Path.Combine(
                    backupDirectory,
                    relativePath.Replace(
                        '/',
                        Path.DirectorySeparatorChar));

            string componentParent =
                Path.GetDirectoryName(componentPath)
                ?? throw new InvalidOperationException(
                    "A backup component path has no parent directory.");

            Directory.CreateDirectory(componentParent);

            await File.WriteAllBytesAsync(
                componentPath,
                contents,
                cancellationToken);
        }

        var components =
            new List<VaultBackupComponentDescriptor>
            {
                CreateManifestComponent(
                    VaultBackupComponentKind.DatabaseSnapshot,
                    VaultBackupComponentPaths.DatabaseSnapshot,
                    databaseContents),

                CreateManifestComponent(
                    VaultBackupComponentKind.DocumentArtifact,
                    documentRelativePath,
                    documentContents,
                    documentId: documentId),

                CreateManifestComponent(
                    VaultBackupComponentKind.DocumentEncryptionKeyRecovery,
                    documentKeyRelativePath,
                    documentKeyContents,
                    keyId: documentKeyId,
                    keyVersion: 0),

                CreateManifestComponent(
                    VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,
                    databaseKeyRelativePath,
                    databaseKeyContents,
                    keyId: databaseKeyId,
                    keyVersion: 1)
            };

        var manifest =
            new VaultBackupManifest
            {
                FormatVersion =
                    VaultBackupManifest.CurrentFormatVersion,

                BackupId =
                    backupId,

                VaultIdentity =
                    VaultBackupIdentity.Create(
                        documentKeyId,
                        databaseKeyId),

                CreatedAtUtc =
                    DateTimeOffset.UtcNow,

                RecoveryTarget =
                    VaultBackupRecoveryTargetKind.OriginalWindowsDpapiCurrentUser,

                KeyRecovery =
                    new VaultBackupKeyRecoveryMetadata
                    {
                        FormatVersion =
                            VaultBackupKeyRecoveryMetadata.CurrentFormatVersion,

                        ProtectionKind =
                            VaultBackupKeyProtectionKind.WindowsDpapi,

                        ProtectionScope =
                            VaultBackupKeyProtectionScope.CurrentUser
                    },

                Components =
                    components.AsReadOnly()
            };

        byte[] serializedManifest =
            VaultBackupManifestSerializer.Serialize(manifest);

        string manifestPath =
            Path.Combine(
                backupDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        try
        {
            await File.WriteAllBytesAsync(
                manifestPath,
                serializedManifest,
                cancellationToken);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(
                serializedManifest);
        }

        return (documentId, manifestPath);
    }

    /// <summary>
    /// Creates a manifest component with the exact size and SHA-256 digest
    /// of its staged bytes and the optional identity metadata for its kind.
    /// </summary>
    private static VaultBackupComponentDescriptor CreateManifestComponent(
        VaultBackupComponentKind kind,
        string relativePath,
        byte[] contents,
        Guid? documentId = null,
        Guid? keyId = null,
        int? keyVersion = null)
    {
        return new VaultBackupComponentDescriptor
        {
            Kind = kind,
            RelativePath = relativePath,
            SizeBytes = contents.LongLength,
            Sha256 = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(contents)),
            DocumentId = documentId,
            KeyId = keyId,
            KeyVersion = keyVersion
        };
    }
    /// <summary>Creates and owns an isolated filesystem layout for one inventory test.</summary>
    private sealed class TestFixture : IDisposable
    {
        private static readonly JsonSerializerOptions OwnershipRecordSerializerOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        /// <summary>Stores the isolated root removed when the fixture is disposed.</summary>
        private readonly string _temporaryRoot;

        /// <summary>Creates an isolated vault and operation identity for a single test.</summary>
        public TestFixture()
        {
            _temporaryRoot = Path.Combine(
                Path.GetTempPath(),
                nameof(VaultRestorePreparationRollbackBackupCleanupInventoryBuilderTests),
                Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(_temporaryRoot);

            string vaultRoot = Path.Combine(_temporaryRoot, "Vault");
            Directory.CreateDirectory(vaultRoot);
            RollbackBackupRoot = Path.Combine(
                _temporaryRoot,
                ".DeskVault-Restore-Rollback");

            PreviousBackupId = Guid.NewGuid();
            OperationId = Guid.NewGuid();

            Intent = VaultRestorePreparationIntent.Create(
                OperationId,
                Guid.NewGuid(),
                Guid.NewGuid(),
                PreviousBackupId,
                new string('A', 64),
                DateTimeOffset.UtcNow);

            OperationDirectory = Path.Combine(
                RollbackBackupRoot,
                OperationId.ToString("N"));

            StagingDirectoryName =
                $".DeskVault-Backup-{PreviousBackupId:N}.staging";

            StagingDirectory = Path.Combine(
                OperationDirectory,
                StagingDirectoryName);
        }

        /// <summary>Gets the backup identity reserved by the test intent.</summary>
        private Guid PreviousBackupId { get; }

        /// <summary>Gets the restore operation identity reserved by the test intent.</summary>
        private Guid OperationId { get; }

        /// <summary>Gets the dedicated rollback-backup root used by the builder.</summary>
        public string RollbackBackupRoot { get; }

        /// <summary>Gets the directory reserved for the test operation.</summary>
        public string OperationDirectory { get; }

        /// <summary>Gets the staging directory name derived from the reserved backup ID.</summary>
        public string StagingDirectoryName { get; }

        /// <summary>Gets the full path to the reserved staging directory.</summary>
        public string StagingDirectory { get; }

        /// <summary>Gets the durable preparation intent used as the inventory authority.</summary>
        public VaultRestorePreparationIntent Intent { get; }

        /// <summary>Creates the expected three component directories beneath the reserved staging directory.</summary>
        public void CreateStagingDirectories()
        {
            Directory.CreateDirectory(StagingDirectory);
            Directory.CreateDirectory(Path.Combine(StagingDirectory, "Database"));
            Directory.CreateDirectory(Path.Combine(StagingDirectory, "Documents"));
            Directory.CreateDirectory(Path.Combine(StagingDirectory, "Security"));
        }

        /// <summary>Writes the authoritative staging ownership record.</summary>
        /// <param name="record">The ownership state to serialize.</param>
        /// <returns>A task representing the file write.</returns>
        public Task WriteOwnershipRecordAsync(
            VaultBackupStagingOwnershipRecord record)
        {
            return WriteOwnershipRecordFileAsync(
                record,
                VaultBackupStagingOwnershipRecord.OwnershipFileName);
        }

        /// <summary>Writes the temporary ownership record used to model an interrupted atomic replacement.</summary>
        /// <param name="record">The next ownership state to serialize.</param>
        /// <returns>A task representing the file write.</returns>
        public Task WriteTemporaryOwnershipRecordAsync(
            VaultBackupStagingOwnershipRecord record)
        {
            return WriteOwnershipRecordFileAsync(
                record,
                VaultBackupStagingOwnershipRecord.TemporaryOwnershipFileName);
        }

        /// <summary>Serializes an ownership record to the specified marker file and clears its buffer.</summary>
        /// <param name="record">The ownership state to serialize.</param>
        /// <param name="fileName">The marker filename within the staging directory.</param>
        /// <returns>A task representing the asynchronous file write.</returns>
        private async Task WriteOwnershipRecordFileAsync(
            VaultBackupStagingOwnershipRecord record,
            string fileName)
        {
            byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(
                record,
                OwnershipRecordSerializerOptions);

            try
            {
                await File.WriteAllBytesAsync(
                    Path.Combine(StagingDirectory, fileName),
                    bytes,
                    TestContext.Current.CancellationToken);
            }
            finally
            {
                Array.Clear(bytes);
            }
        }

        /// <summary>Builds the cleanup inventory for this fixture's reserved operation.</summary>
        /// <returns>The exact entries produced by the production inventory builder.</returns>
        public Task<IReadOnlyList<VaultRestorePreparationCleanupEntry>> BuildAsync()
        {
            return VaultRestorePreparationRollbackBackupCleanupInventoryBuilder.BuildAsync(
                Intent,
                RollbackBackupRoot,
                OperationDirectory,
                TestContext.Current.CancellationToken);
        }

        /// <summary>Removes the isolated test directory and all files created beneath it.</summary>
        public void Dispose()
        {
            if (Directory.Exists(_temporaryRoot))
            {
                Directory.Delete(_temporaryRoot, recursive: true);
            }
        }
    }
}
