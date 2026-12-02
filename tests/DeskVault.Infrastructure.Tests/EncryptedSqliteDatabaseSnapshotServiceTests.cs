using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Moq;
using SQLitePCL;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies encrypted SQLite snapshot creation, snapshot inventory,
/// cancellation, destination protection and failure cleanup.
/// </summary>
public sealed class EncryptedSqliteDatabaseSnapshotServiceTests
{
    /// <summary>
    /// Verifies that an encrypted snapshot includes committed WAL data,
    /// remains encrypted and can be reopened through the configured provider.
    /// </summary>
    [Fact]
    public async Task CreateSnapshotAsync_WhenSourceIsEncryptedAndUsesWal_CreatesUsableEncryptedSnapshot()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        Guid firstDocumentId =
            Guid.NewGuid();

        Guid secondDocumentId =
            Guid.NewGuid();

        Guid thirdDocumentId =
            Guid.NewGuid();

        EncryptedSqliteDocumentSnapshot[] expectedDocumentSnapshots =
        [
            new(firstDocumentId, SnapshotTestFixture.CreateDocumentContentHash(firstDocumentId)),
            new(secondDocumentId, SnapshotTestFixture.CreateDocumentContentHash(secondDocumentId)),
            new(thirdDocumentId, SnapshotTestFixture.CreateDocumentContentHash(thirdDocumentId))
        ];

        await fixture.CreateEncryptedDatabaseAsync(
            [firstDocumentId, secondDocumentId]);

        byte[]? acquiredKeyBuffer = null;

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        var keyServiceMock =
            SnapshotTestFixture.CreateKeyServiceMock(
                fixture.DatabaseKey,
                cancellationToken,
                keyBuffer => acquiredKeyBuffer = keyBuffer);

        var service =
            new EncryptedSqliteDatabaseSnapshotService(
                fixture.DataPaths,
                keyServiceMock.Object);

        string snapshotPath =
            Path.Combine(
                fixture.SnapshotDirectory,
                "DeskVault.db");

        // Keep a live connection open so the snapshot must account
        // for committed data in the active WAL database.
        await using var liveVaultConnection =
            fixture.CreateEncryptedConnection(
                fixture.DataPaths.DatabasePath);

        await liveVaultConnection.OpenAsync(
            cancellationToken);

        await using (var journalModeCommand =
                     liveVaultConnection.CreateCommand())
        {
            journalModeCommand.CommandText =
                "PRAGMA journal_mode=WAL;";

            object? journalMode =
                await journalModeCommand.ExecuteScalarAsync(
                    cancellationToken);

            Assert.Equal(
                "wal",
                journalMode?.ToString(),
                StringComparer.OrdinalIgnoreCase);
        }

        await using (var insertCommand =
                     liveVaultConnection.CreateCommand())
        {
            insertCommand.CommandText =
                """
                INSERT INTO "Documents" ("Id", "Sha256Hash")
                VALUES ($documentId, $sha256Hash);
                """;

            insertCommand.Parameters.AddWithValue(
                "$documentId",
                thirdDocumentId.ToString("D"));

            insertCommand.Parameters.AddWithValue(
                "$sha256Hash",
                SnapshotTestFixture.CreateDocumentContentHash(thirdDocumentId));

            await insertCommand.ExecuteNonQueryAsync(
                cancellationToken);
        }

        Assert.True(
            File.Exists(
                fixture.DataPaths.DatabasePath + "-wal"));

        EncryptedSqliteDocumentSnapshot[] orderedExpectedDocumentSnapshots =
            [.. expectedDocumentSnapshots
                .OrderBy(
                    snapshot => snapshot.DocumentId.ToString("D"),
                    StringComparer.Ordinal)];

        // Act
        IReadOnlyList<EncryptedSqliteDocumentSnapshot> documentSnapshots =
            await service.CreateSnapshotAsync(
                snapshotPath,
                cancellationToken);

        // Assert
        Assert.Equal(
            orderedExpectedDocumentSnapshots,
            documentSnapshots);

        Assert.True(
            File.Exists(snapshotPath));

        Assert.NotNull(acquiredKeyBuffer);

        Assert.All(
            acquiredKeyBuffer!,
            value => Assert.Equal(
                (byte)0,
                value));

        keyServiceMock.Verify(
            keyService => keyService.GetKeyAsync(
                cancellationToken),
            Times.Once);

        byte[] snapshotHeader =
            SnapshotTestFixture.ReadDatabaseHeader(
                snapshotPath);

        Assert.False(
            snapshotHeader.AsSpan()
                .SequenceEqual(
                    "SQLite format 3\0"u8));

        // Reopen the snapshot through Microsoft.Data.Sqlite to verify
        // both its encryption key and the persisted document inventory.
        await using var snapshotConnection =
            fixture.CreateEncryptedConnection(
                snapshotPath);

        await snapshotConnection.OpenAsync(
            cancellationToken);

        await using var integrityCommand =
            snapshotConnection.CreateCommand();

        integrityCommand.CommandText =
            "PRAGMA integrity_check;";

        object? integrityResult =
            await integrityCommand.ExecuteScalarAsync(
                cancellationToken);

        Assert.Equal(
            "ok",
            integrityResult?.ToString());

        await using var inventoryCommand =
            snapshotConnection.CreateCommand();

        inventoryCommand.CommandText =
            """
            SELECT "Id", "Sha256Hash"
            FROM "Documents"
            ORDER BY "Id" COLLATE BINARY;
            """;

        await using SqliteDataReader reader =
            await inventoryCommand.ExecuteReaderAsync(
                cancellationToken);

        var reopenedDocumentSnapshots =
            new List<EncryptedSqliteDocumentSnapshot>();

        while (await reader.ReadAsync(cancellationToken))
        {
            reopenedDocumentSnapshots.Add(
                new EncryptedSqliteDocumentSnapshot(
                    Guid.Parse(reader.GetString(0)),
                    reader.GetString(1)));
        }

        Assert.Equal(
            documentSnapshots,
            reopenedDocumentSnapshots);
    }

    /// <summary>
    /// Verifies that an existing destination is preserved and that
    /// key retrieval does not begin for an unsupported destination.
    /// </summary>
    [Fact]
    public async Task CreateSnapshotAsync_WhenDestinationAlreadyExists_PreservesExistingFile()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        await fixture.CreateEncryptedDatabaseAsync([]);

        string snapshotPath =
            Path.Combine(
                fixture.SnapshotDirectory,
                "DeskVault.db");

        byte[] existingContents =
        [
            0x44,
            0x65,
            0x73,
            0x6B,
            0x56,
            0x61,
            0x75,
            0x6C,
            0x74
        ];

        await File.WriteAllBytesAsync(
            snapshotPath,
            existingContents,
            TestContext.Current.CancellationToken);

        var keyServiceMock =
            new Mock<IDatabaseEncryptionKeyService>(
                MockBehavior.Strict);

        var service =
            new EncryptedSqliteDatabaseSnapshotService(
                fixture.DataPaths,
                keyServiceMock.Object);

        // Act
        await Assert.ThrowsAsync<IOException>(
            () => service.CreateSnapshotAsync(
                snapshotPath,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            existingContents,
            await File.ReadAllBytesAsync(
                snapshotPath,
                TestContext.Current.CancellationToken));

        keyServiceMock.Verify(
            keyService => keyService.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that cancellation before execution prevents
    /// key retrieval and destination creation.
    /// </summary>
    [Fact]
    public async Task CreateSnapshotAsync_WhenAlreadyCancelled_DoesNotCreateSnapshot()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        string snapshotPath =
            Path.Combine(
                fixture.SnapshotDirectory,
                "DeskVault.db");

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        var keyServiceMock =
            new Mock<IDatabaseEncryptionKeyService>(
                MockBehavior.Strict);

        var service =
            new EncryptedSqliteDatabaseSnapshotService(
                fixture.DataPaths,
                keyServiceMock.Object);

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.CreateSnapshotAsync(
                snapshotPath,
                cancellationTokenSource.Token));

        // Assert
        Assert.False(
            File.Exists(snapshotPath));

        keyServiceMock.Verify(
            keyService => keyService.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that an incorrect retrieved key prevents snapshot
    /// completion and that the partial destination is removed.
    /// </summary>
    [Fact]
    public async Task CreateSnapshotAsync_WhenRetrievedKeyCannotReadSource_RemovesPartialSnapshot()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        await fixture.CreateEncryptedDatabaseAsync(
            [Guid.NewGuid()]);

        byte[] incorrectDatabaseKey =
            RandomNumberGenerator.GetBytes(
                EncryptionKeyMaterial.KeySizeBytes);

        byte[]? acquiredKeyBuffer = null;

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        var keyServiceMock =
            SnapshotTestFixture.CreateKeyServiceMock(
                incorrectDatabaseKey,
                cancellationToken,
                keyBuffer => acquiredKeyBuffer = keyBuffer);

        var service =
            new EncryptedSqliteDatabaseSnapshotService(
                fixture.DataPaths,
                keyServiceMock.Object);

        string snapshotPath =
            Path.Combine(
                fixture.SnapshotDirectory,
                "DeskVault.db");

        try
        {
            // Act
            await Assert.ThrowsAsync<InvalidDataException>(
                () => service.CreateSnapshotAsync(
                    snapshotPath,
                    cancellationToken));

            // Assert
            Assert.False(
                File.Exists(snapshotPath));

            Assert.NotNull(acquiredKeyBuffer);

            Assert.All(
                acquiredKeyBuffer!,
                value => Assert.Equal(
                    (byte)0,
                    value));

            keyServiceMock.Verify(
                keyService => keyService.GetKeyAsync(
                    cancellationToken),
                Times.Once);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                incorrectDatabaseKey);
        }
    }

    /// <summary>
    /// Verifies that a missing source database is rejected before
    /// retrieving the database encryption key.
    /// </summary>
    [Fact]
    public async Task CreateSnapshotAsync_WhenSourceDatabaseIsMissing_DoesNotRetrieveKey()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        string snapshotPath =
            Path.Combine(
                fixture.SnapshotDirectory,
                "DeskVault.db");

        var keyServiceMock =
            new Mock<IDatabaseEncryptionKeyService>(
                MockBehavior.Strict);

        var service =
            new EncryptedSqliteDatabaseSnapshotService(
                fixture.DataPaths,
                keyServiceMock.Object);

        // Act
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => service.CreateSnapshotAsync(
                snapshotPath,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.False(
            File.Exists(snapshotPath));

        keyServiceMock.Verify(
            keyService => keyService.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Provides isolated database, destination and key-service
    /// resources for snapshot tests.
    /// </summary>
    private sealed class SnapshotTestFixture : IDisposable
    {
        private readonly string _temporaryDirectory;

        /// <summary>
        /// Gets the configured test-vault data paths.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the snapshot destination directory.
        /// </summary>
        public string SnapshotDirectory { get; }

        /// <summary>
        /// Gets the backing database key owned by this fixture.
        /// </summary>
        public byte[] DatabaseKey { get; }

        public SnapshotTestFixture()
        {
            SqliteProviderBootstrap.EnsureInitialized();

            _temporaryDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    "DeskVaultTests",
                    Guid.NewGuid().ToString("N"));

            string vaultDirectory =
                Path.Combine(
                    _temporaryDirectory,
                    "Vault");

            SnapshotDirectory =
                Path.Combine(
                    _temporaryDirectory,
                    "Snapshots");

            Directory.CreateDirectory(vaultDirectory);
            Directory.CreateDirectory(SnapshotDirectory);

            DataPaths =
                new DeskVaultDataPaths(
                    vaultDirectory);

            DatabaseKey =
                RandomNumberGenerator.GetBytes(
                    EncryptionKeyMaterial.KeySizeBytes);
        }

        /// <summary>
        /// Creates and encrypts a test database containing the supplied
        /// document identities.
        /// </summary>
        public async Task CreateEncryptedDatabaseAsync(
            IReadOnlyCollection<Guid> documentIds)
        {
            sqlite3? database = null;

            try
            {
                int openResult =
                    raw.sqlite3_open(
                        DataPaths.DatabasePath,
                        out database);

                Assert.Equal(
                    raw.SQLITE_OK,
                    openResult);

                int createResult =
                    raw.sqlite3_exec(
                        database,
                        """
                        CREATE TABLE Documents (
                            Id TEXT NOT NULL PRIMARY KEY,
                            Sha256Hash TEXT NOT NULL
                        );
                        """);

                Assert.Equal(
                    raw.SQLITE_OK,
                    createResult);

                foreach (Guid documentId in documentIds)
                {
                    int insertResult =
                        raw.sqlite3_exec(
                            database,
                            $"INSERT INTO Documents (Id, Sha256Hash) VALUES ('{documentId:D}', '{CreateDocumentContentHash(documentId)}');");

                    Assert.Equal(
                        raw.SQLITE_OK,
                        insertResult);
                }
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

            var migrator =
                new SqliteDatabaseEncryptionMigrator();

            await migrator.MigrateAsync(
                DataPaths.DatabasePath,
                DatabaseKey,
                TestContext.Current.CancellationToken);
        }

        /// <summary>
        /// Creates the deterministic, valid SHA-256 content digest stored
        /// with a test document in the database snapshot.
        /// </summary>
        public static string CreateDocumentContentHash(
            Guid documentId)
        {
            return Convert.ToHexString(
                SHA256.HashData(
                    Encoding.UTF8.GetBytes(
                        $"snapshot-document:{documentId:D}")));
        }

        /// <summary>
        /// Creates a connection string for an encrypted test database.
        /// </summary>
        public SqliteConnection CreateEncryptedConnection(
            string databasePath)
        {
            var connectionStringBuilder =
                new SqliteConnectionStringBuilder
                {
                    DataSource = databasePath,
                    Password = Convert.ToBase64String(DatabaseKey),
                    Pooling = false
                };

            return new SqliteConnection(
                connectionStringBuilder.ToString());
        }

        /// <summary>
        /// Creates a strict database-key service mock that returns
        /// a separate caller-owned key buffer.
        /// </summary>
        public static Mock<IDatabaseEncryptionKeyService> CreateKeyServiceMock(
            byte[] serviceBackingKey,
            CancellationToken expectedCancellationToken,
            Action<byte[]>? onKeyBufferCreated = null)
        {
            var keyServiceMock =
                new Mock<IDatabaseEncryptionKeyService>(
                    MockBehavior.Strict);

            keyServiceMock
                .Setup(service => service.GetKeyAsync(
                    expectedCancellationToken))
                .Returns(() =>
                {
                    // The service caller owns and clears this copy.
                    byte[] acquiredKeyBuffer =
                        [.. serviceBackingKey];

                    onKeyBufferCreated?.Invoke(
                        acquiredKeyBuffer);

                    return Task.FromResult(
                        new EncryptionKeyMaterial(
                            acquiredKeyBuffer,
                            Guid.NewGuid(),
                            keyVersion: 1));
                });

            return keyServiceMock;
        }

        /// <summary>
        /// Reads the first sixteen bytes of a database file.
        /// </summary>
        public static byte[] ReadDatabaseHeader(
            string databasePath)
        {
            byte[] header = new byte[16];

            using var stream =
                new FileStream(
                    databasePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read);

            int bytesRead =
                stream.Read(
                    header,
                    0,
                    header.Length);

            Assert.Equal(
                header.Length,
                bytesRead);

            return header;
        }

        /// <summary>
        /// Clears the fixture-owned database key and removes
        /// the isolated test directory.
        /// </summary>
        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(
                DatabaseKey);

            if (Directory.Exists(_temporaryDirectory))
            {
                Directory.Delete(
                    _temporaryDirectory,
                    recursive: true);
            }
        }
    }
}
