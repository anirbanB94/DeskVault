using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SQLitePCL;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies manifest creation from an encrypted database snapshot,
/// its authoritative document inventory and the original protected key files.
/// </summary>
public sealed class VaultBackupManifestFactoryTests
{
    /// <summary>
    /// Verifies that a valid manifest records the database, exact document
    /// inventory and both protected key artifacts, and that the real
    /// recovery boundary accepts the captured key pair.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenVaultComponentsAreValid_CreatesRecoverableManifestSnapshot()
    {
        // Arrange
        Guid documentId =
            Guid.Parse(
                "00000000-0000-0000-0000-000000000001");

        using var fixture =
            await ManifestFactoryTestFixture.CreateAsync(
                [documentId]);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        byte[] expectedDocumentKeyArtifact =
            await File.ReadAllBytesAsync(
                fixture.DocumentKeyArtifactPath,
                cancellationToken);

        byte[] expectedDatabaseKeyArtifact =
            await File.ReadAllBytesAsync(
                fixture.DatabaseKeyArtifactPath,
                cancellationToken);

        EncryptedDocumentArtifactSnapshot documentArtifact =
            ManifestFactoryTestFixture.CreateDocumentArtifactSnapshot(
                documentId);

        Guid backupId =
            Guid.NewGuid();

        DateTimeOffset createdAtUtc =
            DateTimeOffset.UtcNow;

        VaultBackupManifestFactory factory =
            fixture.CreateFactory();

        try
        {
            // Act
            using VaultBackupManifestSnapshot snapshot =
                await factory.CreateAsync(
                    backupId,
                    createdAtUtc,
                    fixture.SnapshotDatabasePath,
                    [documentId],
                    [documentArtifact],
                    cancellationToken);

            // Assert
            VaultBackupManifest manifest =
                snapshot.Manifest;

            VaultBackupManifestValidator.Validate(
                manifest);

            Assert.Equal(
                VaultBackupManifest.CurrentFormatVersion,
                manifest.FormatVersion);

            Assert.Equal(
                backupId,
                manifest.BackupId);

            Assert.Equal(
                createdAtUtc,
                manifest.CreatedAtUtc);

            Assert.Equal(
                VaultBackupIdentity.Create(
                    fixture.DocumentKeyId,
                    fixture.DatabaseKeyId),
                manifest.VaultIdentity);

            Assert.Equal(
                VaultBackupRecoveryTargetKind.OriginalWindowsDpapiCurrentUser,
                manifest.RecoveryTarget);

            Assert.Equal(
                VaultBackupKeyProtectionKind.WindowsDpapi,
                manifest.KeyRecovery.ProtectionKind);

            Assert.Equal(
                VaultBackupKeyProtectionScope.CurrentUser,
                manifest.KeyRecovery.ProtectionScope);

            Assert.Equal(
                4,
                manifest.Components.Count);

            VaultBackupComponentDescriptor databaseComponent =
                Assert.Single(
                    manifest.Components,
                    component =>
                        component.Kind ==
                        VaultBackupComponentKind.DatabaseSnapshot);

            Assert.Equal(
                VaultBackupComponentPaths.DatabaseSnapshot,
                databaseComponent.RelativePath);

            Assert.Equal(
                new FileInfo(fixture.SnapshotDatabasePath).Length,
                databaseComponent.SizeBytes);

            Assert.Equal(
                await ComputeSha256Async(
                    fixture.SnapshotDatabasePath,
                    cancellationToken),
                databaseComponent.Sha256);

            VaultBackupComponentDescriptor documentComponent =
                Assert.Single(
                    manifest.Components,
                    component =>
                        component.Kind ==
                        VaultBackupComponentKind.DocumentArtifact);

            Assert.Equal(
                documentId,
                documentComponent.DocumentId);

            Assert.Equal(
                documentArtifact.RelativePath,
                documentComponent.RelativePath);

            Assert.Equal(
                documentArtifact.Length,
                documentComponent.SizeBytes);

            Assert.Equal(
                documentArtifact.Sha256Hash,
                documentComponent.Sha256);

            VaultBackupComponentDescriptor documentKeyComponent =
                Assert.Single(
                    manifest.Components,
                    component =>
                        component.Kind ==
                        VaultBackupComponentKind.DocumentEncryptionKeyRecovery);

            Assert.Equal(
                VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,
                documentKeyComponent.RelativePath);

            Assert.Equal(
                fixture.DocumentKeyId,
                documentKeyComponent.KeyId);

            Assert.Equal(
                fixture.DocumentKeyVersion,
                documentKeyComponent.KeyVersion);

            Assert.Equal(
                expectedDocumentKeyArtifact.LongLength,
                documentKeyComponent.SizeBytes);

            Assert.Equal(
                Convert.ToHexString(
                    SHA256.HashData(expectedDocumentKeyArtifact)),
                documentKeyComponent.Sha256);

            VaultBackupComponentDescriptor databaseKeyComponent =
                Assert.Single(
                    manifest.Components,
                    component =>
                        component.Kind ==
                        VaultBackupComponentKind.DatabaseEncryptionKeyRecovery);

            Assert.Equal(
                VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery,
                databaseKeyComponent.RelativePath);

            Assert.Equal(
                fixture.DatabaseKeyId,
                databaseKeyComponent.KeyId);

            Assert.Equal(
                fixture.DatabaseKeyVersion,
                databaseKeyComponent.KeyVersion);

            Assert.Equal(
                expectedDatabaseKeyArtifact.LongLength,
                databaseKeyComponent.SizeBytes);

            Assert.Equal(
                Convert.ToHexString(
                    SHA256.HashData(expectedDatabaseKeyArtifact)),
                databaseKeyComponent.Sha256);

            // Verify that the factory preserved the original protected
            // files instead of reconstructing or re-protecting their bytes.
            Assert.Equal(
                expectedDocumentKeyArtifact,
                snapshot.ProtectedDocumentKeyArtifact.ToArray());

            Assert.Equal(
                expectedDatabaseKeyArtifact,
                snapshot.ProtectedDatabaseKeyArtifact.ToArray());

            // The serialized manifest contains component descriptors,
            // not the protected key artifact payloads.
            string serializedManifest =
                Encoding.UTF8.GetString(
                    snapshot.SerializedManifest.Span);

            Assert.DoesNotContain(
                Convert.ToBase64String(expectedDocumentKeyArtifact),
                serializedManifest,
                StringComparison.Ordinal);

            Assert.DoesNotContain(
                Convert.ToBase64String(expectedDatabaseKeyArtifact),
                serializedManifest,
                StringComparison.Ordinal);

            VaultBackupManifest deserializedManifest =
                VaultBackupManifestSerializer.Deserialize(
                    snapshot.SerializedManifest.Span);

            VaultBackupManifestValidator.Validate(
                deserializedManifest);

            // Compare the manifest's values rather than record collection
            // references, which are independently materialized by JSON.
            Assert.Equal(
                manifest.FormatVersion,
                deserializedManifest.FormatVersion);

            Assert.Equal(
                manifest.BackupId,
                deserializedManifest.BackupId);

            Assert.Equal(
                manifest.VaultIdentity,
                deserializedManifest.VaultIdentity);

            Assert.Equal(
                manifest.CreatedAtUtc,
                deserializedManifest.CreatedAtUtc);

            Assert.Equal(
                manifest.RecoveryTarget,
                deserializedManifest.RecoveryTarget);

            Assert.Equal(
                manifest.KeyRecovery,
                deserializedManifest.KeyRecovery);

            Assert.Equal(
                manifest.Components.ToArray(),
                deserializedManifest.Components.ToArray());
        }
        finally
        {
            // The test retains these protected-artifact copies only for
            // comparison. Clear them when the assertions have completed.
            CryptographicOperations.ZeroMemory(
                expectedDocumentKeyArtifact);

            CryptographicOperations.ZeroMemory(
                expectedDatabaseKeyArtifact);
        }
    }

    /// <summary>
    /// Verifies that a document artifact inventory that differs from
    /// the database snapshot inventory is rejected before key retrieval.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenDocumentInventoryDoesNotMatchSnapshot_RejectsBeforeKeyRetrieval()
    {
        // Arrange
        Guid snapshotDocumentId =
            Guid.NewGuid();

        using var fixture =
            await ManifestFactoryTestFixture.CreateAsync(
                [snapshotDocumentId]);

        var documentKeyServiceMock =
            new Mock<IEncryptionKeyService>(
                MockBehavior.Strict);

        var databaseKeyServiceMock =
            new Mock<IDatabaseEncryptionKeyService>(
                MockBehavior.Strict);

        var recoveryServiceMock =
            new Mock<IVaultKeyRecoveryService>(
                MockBehavior.Strict);

        var factory =
            new VaultBackupManifestFactory(
                fixture.DataPaths,
                fixture.VaultDirectoryResolver,
                documentKeyServiceMock.Object,
                databaseKeyServiceMock.Object,
                recoveryServiceMock.Object);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => factory.CreateAsync(
                Guid.NewGuid(),
                DateTimeOffset.UtcNow,
                fixture.SnapshotDatabasePath,
                [snapshotDocumentId],
                [],
                TestContext.Current.CancellationToken));

        // Assert
        documentKeyServiceMock.Verify(
            service => service.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);

        databaseKeyServiceMock.Verify(
            service => service.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);

        recoveryServiceMock.Verify(
            service => service.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that corruption of a protected key artifact after strict
    /// retrieval is detected by the recovery boundary and both retrieved
    /// plaintext key buffers are cleared.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenProtectedKeyArtifactChangesAfterRetrieval_RejectsPairAndClearsRetrievedKeys()
    {
        // Arrange
        Guid documentId =
            Guid.NewGuid();

        using var fixture =
            await ManifestFactoryTestFixture.CreateAsync(
                [documentId]);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        EncryptionKeyMaterial? retrievedDocumentKey = null;
        EncryptionKeyMaterial? retrievedDatabaseKey = null;

        var documentKeyServiceMock =
            new Mock<IEncryptionKeyService>(
                MockBehavior.Strict);

        documentKeyServiceMock
            .Setup(service => service.GetKeyAsync(
                cancellationToken))
            .Returns(async () =>
            {
                // Retrieve the authentic key first, then simulate the
                // protected artifact changing before manifest capture.
                retrievedDocumentKey =
                    await fixture.DocumentKeyService.GetKeyAsync(
                        cancellationToken);

                byte[] changedArtifact =
                    await File.ReadAllBytesAsync(
                        fixture.DocumentKeyArtifactPath,
                        cancellationToken);

                try
                {
                    changedArtifact[0] ^= 0x01;

                    await File.WriteAllBytesAsync(
                        fixture.DocumentKeyArtifactPath,
                        changedArtifact,
                        cancellationToken);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(
                        changedArtifact);
                }

                return retrievedDocumentKey!;
            });

        var databaseKeyServiceMock =
            new Mock<IDatabaseEncryptionKeyService>(
                MockBehavior.Strict);

        databaseKeyServiceMock
            .Setup(service => service.GetKeyAsync(
                cancellationToken))
            .Returns(async () =>
            {
                retrievedDatabaseKey =
                    await fixture.DatabaseKeyService.GetKeyAsync(
                        cancellationToken);

                return retrievedDatabaseKey!;
            });

        var factory =
            fixture.CreateFactory(
                documentKeyServiceMock.Object,
                databaseKeyServiceMock.Object);

        // Act
        VaultKeyRecoveryPrerequisiteUnavailableException exception =
            await Assert.ThrowsAsync<VaultKeyRecoveryPrerequisiteUnavailableException>(
                () => factory.CreateAsync(
                    Guid.NewGuid(),
                    DateTimeOffset.UtcNow,
                    fixture.SnapshotDatabasePath,
                    [documentId],
                    [ManifestFactoryTestFixture.CreateDocumentArtifactSnapshot(documentId)],
                    cancellationToken));

        // The typed failure must retain the original DPAPI cryptographic cause.
        Assert.IsType<CryptographicException>(
            exception.InnerException);

        // Assert
        Assert.NotNull(retrievedDocumentKey);
        Assert.NotNull(retrievedDatabaseKey);

        Assert.All(
            retrievedDocumentKey!.KeyBytes,
            value => Assert.Equal(
                (byte)0,
                value));

        Assert.All(
            retrievedDatabaseKey!.KeyBytes,
            value => Assert.Equal(
                (byte)0,
                value));

        documentKeyServiceMock.Verify(
            service => service.GetKeyAsync(
                cancellationToken),
            Times.Once);

        databaseKeyServiceMock.Verify(
            service => service.GetKeyAsync(
                cancellationToken),
            Times.Once);
    }

    /// <summary>
    /// Verifies that cancellation before manifest creation prevents
    /// strict key retrieval and protected artifact access.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenAlreadyCancelled_DoesNotRetrieveKeys()
    {
        // Arrange
        Guid documentId =
            Guid.NewGuid();

        using var fixture =
            await ManifestFactoryTestFixture.CreateAsync(
                [documentId]);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        var documentKeyServiceMock =
            new Mock<IEncryptionKeyService>(
                MockBehavior.Strict);

        var databaseKeyServiceMock =
            new Mock<IDatabaseEncryptionKeyService>(
                MockBehavior.Strict);

        var recoveryServiceMock =
            new Mock<IVaultKeyRecoveryService>(
                MockBehavior.Strict);

        var factory =
            new VaultBackupManifestFactory(
                fixture.DataPaths,
                fixture.VaultDirectoryResolver,
                documentKeyServiceMock.Object,
                databaseKeyServiceMock.Object,
                recoveryServiceMock.Object);

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => factory.CreateAsync(
                Guid.NewGuid(),
                DateTimeOffset.UtcNow,
                fixture.SnapshotDatabasePath,
                [documentId],
                [ManifestFactoryTestFixture.CreateDocumentArtifactSnapshot(documentId)],
                cancellationTokenSource.Token));

        // Assert
        documentKeyServiceMock.Verify(
            service => service.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);

        databaseKeyServiceMock.Verify(
            service => service.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);

        recoveryServiceMock.Verify(
            service => service.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Computes the SHA-256 digest of a file using asynchronous streaming.
    /// </summary>
    private static async Task<string> ComputeSha256Async(
        string filePath,
        CancellationToken cancellationToken)
    {
        await using var stream =
            new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        byte[] digest =
            await SHA256.HashDataAsync(
                stream,
                cancellationToken);

        try
        {
            return Convert.ToHexString(digest);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                digest);
        }
    }

    /// <summary>
    /// Provides an isolated Windows DPAPI vault with real document and
    /// database protected key artifacts and an encrypted SQLite snapshot.
    /// </summary>
    private sealed class ManifestFactoryTestFixture : IDisposable
    {
        private readonly string _temporaryDirectory;
        private byte[]? _databaseKeyForSnapshot;

        /// <summary>
        /// Gets the configured test-vault data paths.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the canonical vault directory resolver.
        /// </summary>
        public CanonicalVaultDirectoryResolver VaultDirectoryResolver { get; }

        /// <summary>
        /// Gets the strict document-key service used by the factory.
        /// </summary>
        public WindowsEncryptionKeyService DocumentKeyService { get; }

        /// <summary>
        /// Gets the strict database-key service used by the factory.
        /// </summary>
        public WindowsDatabaseEncryptionKeyService DatabaseKeyService { get; }

        /// <summary>
        /// Gets the encrypted database snapshot path.
        /// </summary>
        public string SnapshotDatabasePath { get; }

        /// <summary>
        /// Gets the canonical protected document-key file path.
        /// </summary>
        public string DocumentKeyArtifactPath =>
            Path.Combine(
                DataPaths.SecurityDirectory,
                "master.key");

        /// <summary>
        /// Gets the canonical protected database-key file path.
        /// </summary>
        public string DatabaseKeyArtifactPath =>
            Path.Combine(
                DataPaths.SecurityDirectory,
                "database.key");

        /// <summary>
        /// Gets the document key identity provisioned for this test vault.
        /// </summary>
        public Guid DocumentKeyId { get; private set; }

        /// <summary>
        /// Gets the document key version provisioned for this test vault.
        /// </summary>
        public int DocumentKeyVersion { get; private set; }

        /// <summary>
        /// Gets the database key identity provisioned for this test vault.
        /// </summary>
        public Guid DatabaseKeyId { get; private set; }

        /// <summary>
        /// Gets the database key version provisioned for this test vault.
        /// </summary>
        public int DatabaseKeyVersion { get; private set; }

        /// <summary>
        /// Initializes the temporary vault and deterministic key metadata used by manifest-factory tests.
        /// </summary>
        private ManifestFactoryTestFixture()
        {
            _temporaryDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    "DeskVaultTests",
                    Guid.NewGuid().ToString("N"));

            string vaultDirectory =
                Path.Combine(
                    _temporaryDirectory,
                    "Vault");

            string snapshotsDirectory =
                Path.Combine(
                    _temporaryDirectory,
                    "Snapshots");

            Directory.CreateDirectory(
                Path.Combine(
                    vaultDirectory,
                    "Security"));

            Directory.CreateDirectory(
                Path.Combine(
                    vaultDirectory,
                    "Documents"));

            Directory.CreateDirectory(
                snapshotsDirectory);

            DataPaths =
                new DeskVaultDataPaths(
                    vaultDirectory);

            VaultDirectoryResolver =
                new CanonicalVaultDirectoryResolver(
                    DataPaths);

            DocumentKeyService =
                new WindowsEncryptionKeyService(
                    DataPaths,
                    NullLogger<WindowsEncryptionKeyService>.Instance);

            DatabaseKeyService =
                new WindowsDatabaseEncryptionKeyService(
                    DataPaths,
                    NullLogger<WindowsDatabaseEncryptionKeyService>.Instance);

            SnapshotDatabasePath =
                Path.Combine(
                    snapshotsDirectory,
                    "DeskVault.db");
        }

        /// <summary>
        /// Creates and initializes a test vault using real Windows DPAPI
        /// key provisioning and the production SQLite encryption migrator.
        /// </summary>
        public static async Task<ManifestFactoryTestFixture> CreateAsync(
            IReadOnlyCollection<Guid> documentIds)
        {
            var fixture =
                new ManifestFactoryTestFixture();

            try
            {
                await fixture.InitializeAsync(
                    documentIds,
                    TestContext.Current.CancellationToken);

                return fixture;
            }
            catch
            {
                fixture.Dispose();
                throw;
            }
        }

        /// <summary>
        /// Creates a manifest factory using the supplied retrieval services
        /// and the real Windows DPAPI recovery implementation.
        /// </summary>
        public VaultBackupManifestFactory CreateFactory(
            IEncryptionKeyService? documentKeyService = null,
            IDatabaseEncryptionKeyService? databaseKeyService = null)
        {
            return new VaultBackupManifestFactory(
                DataPaths,
                VaultDirectoryResolver,
                documentKeyService ?? DocumentKeyService,
                databaseKeyService ?? DatabaseKeyService,
                new WindowsVaultKeyRecoveryService(
                    NullLogger<WindowsVaultKeyRecoveryService>.Instance));
        }

        /// <summary>
        /// Creates representative encrypted-document metadata for the
        /// specified identity. The factory validates its relationship
        /// to the database inventory without rereading the document file.
        /// </summary>
        public static EncryptedDocumentArtifactSnapshot CreateDocumentArtifactSnapshot(
            Guid documentId)
        {
            byte[] encryptedBytes =
                RandomNumberGenerator.GetBytes(128);

            byte[] digest =
                SHA256.HashData(encryptedBytes);

            try
            {
                return new EncryptedDocumentArtifactSnapshot(
                    documentId,
                    VaultBackupComponentPaths.GetDocumentArtifactPath(
                        documentId),
                    encryptedBytes.LongLength,
                    Convert.ToHexString(digest));
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    encryptedBytes);

                CryptographicOperations.ZeroMemory(
                    digest);
            }
        }

        /// <summary>
        /// Provisions both test keys, records their non-secret metadata,
        /// and creates an encrypted SQLite snapshot.
        /// </summary>
        private async Task InitializeAsync(
            IReadOnlyCollection<Guid> documentIds,
            CancellationToken cancellationToken)
        {
            SqliteProviderBootstrap.EnsureInitialized();

            EncryptionKeyMaterial documentKey =
                await DocumentKeyService.GetOrCreateKeyAsync(
                    cancellationToken);

            try
            {
                DocumentKeyId =
                    documentKey.KeyId;

                DocumentKeyVersion =
                    documentKey.KeyVersion;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    documentKey.KeyBytes);
            }

            EncryptionKeyMaterial databaseKey =
                await DatabaseKeyService.GetOrCreateKeyAsync(
                    cancellationToken);

            try
            {
                DatabaseKeyId =
                    databaseKey.KeyId;

                DatabaseKeyVersion =
                    databaseKey.KeyVersion;

                // The migrator needs a caller-owned copy to encrypt the
                // test database. The fixture clears the copy on disposal.
                _databaseKeyForSnapshot =
                    [.. databaseKey.KeyBytes];
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    databaseKey.KeyBytes);
            }

            CreatePlaintextDatabase(
                SnapshotDatabasePath,
                documentIds);

            var migrator =
                new SqliteDatabaseEncryptionMigrator();

            await migrator.MigrateAsync(
                SnapshotDatabasePath,
                _databaseKeyForSnapshot,
                cancellationToken);
        }

        /// <summary>
        /// Creates a minimal plaintext SQLite database containing the
        /// requested document identities before the encryption migrator runs.
        /// </summary>
        private static void CreatePlaintextDatabase(
            string databasePath,
            IReadOnlyCollection<Guid> documentIds)
        {
            sqlite3? database = null;

            try
            {
                int openResult =
                    raw.sqlite3_open(
                        databasePath,
                        out database);

                Assert.Equal(
                    raw.SQLITE_OK,
                    openResult);

                var sqlBuilder =
                    new StringBuilder();

                sqlBuilder.AppendLine(
                    """
                    CREATE TABLE Documents (
                        Id TEXT NOT NULL PRIMARY KEY
                    );
                    """);

                foreach (Guid documentId in documentIds)
                {
                    if (documentId == Guid.Empty)
                    {
                        throw new ArgumentException(
                            "Test document identities must not be empty.",
                            nameof(documentIds));
                    }

                    sqlBuilder.Append(
                        "INSERT INTO Documents (Id) VALUES ('");

                    sqlBuilder.Append(
                        documentId.ToString("D"));

                    sqlBuilder.AppendLine(
                        "');");
                }

                int executeResult =
                    raw.sqlite3_exec(
                        database,
                        sqlBuilder.ToString());

                Assert.Equal(
                    raw.SQLITE_OK,
                    executeResult);
            }
            finally
            {
                if (database is not null)
                {
                    Assert.Equal(
                        raw.SQLITE_OK,
                        raw.sqlite3_close_v2(database));
                }
            }
        }

        /// <summary>
        /// Clears fixture-owned database-key bytes and removes the isolated
        /// vault and snapshot files.
        /// </summary>
        public void Dispose()
        {
            if (_databaseKeyForSnapshot is not null)
            {
                CryptographicOperations.ZeroMemory(
                    _databaseKeyForSnapshot);

                _databaseKeyForSnapshot = null;
            }

            if (Directory.Exists(_temporaryDirectory))
            {
                Directory.Delete(
                    _temporaryDirectory,
                    recursive: true);
            }
        }
    }
}
