using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Moq;
using SQLitePCL;
using System.Diagnostics;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies active encrypted database health assessment, controlled failure
/// classification, cancellation, and preservation of authoritative state.
/// </summary>
public sealed class ActiveEncryptedDatabaseHealthCheckSourceTests
{
    /// <summary>
    /// Verifies that the source identifies itself as the database-integrity
    /// evidence source required by the Application contract.
    /// </summary>
    [Fact]
    public void SourceId_ReturnsDatabaseIntegrity()
    {
        // Arrange
        using var fixture = new HealthCheckTestFixture();

        var source = fixture.CreateSource(
            HealthCheckTestFixture.CreateKeyServiceMock(fixture.DatabaseKey));

        // Act
        VaultHealthSourceId sourceId = source.SourceId;

        // Assert
        Assert.Equal(
            VaultHealthSourceId.DatabaseIntegrity,
            sourceId);
    }

    /// <summary>
    /// Verifies that a healthy active encrypted database completes its
    /// integrity assessment without producing findings or modifying
    /// the canonical database.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenActiveEncryptedDatabaseIsHealthy_ReturnsCompletedWithoutFindings()
    {
        // Arrange
        using var fixture = new HealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        byte[] originalDatabaseHash =
            await fixture.ComputeDatabaseHashAsync();

        byte[]? acquiredKeyBuffer = null;

        Mock<IDatabaseEncryptionKeyService> keyServiceMock =
            HealthCheckTestFixture.CreateKeyServiceMock(
                fixture.DatabaseKey,
                keyBuffer => acquiredKeyBuffer = keyBuffer);

        ActiveEncryptedDatabaseHealthCheckSource source =
            fixture.CreateSource(keyServiceMock);

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        byte[] resultingDatabaseHash =
            await fixture.ComputeDatabaseHashAsync();

        // Assert
        Assert.Equal(
            VaultHealthSourceId.DatabaseIntegrity,
            result.SourceId);

        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            result.Completion);

        Assert.Empty(result.Findings);

        Assert.Equal(
            originalDatabaseHash,
            resultingDatabaseHash);

        Assert.NotNull(acquiredKeyBuffer);

        Assert.All(
            acquiredKeyBuffer!,
            value => Assert.Equal((byte)0, value));

        keyServiceMock.Verify(
            service => service.GetKeyAsync(
                TestContext.Current.CancellationToken),
            Times.Once);

        CryptographicOperations.ZeroMemory(originalDatabaseHash);
        CryptographicOperations.ZeroMemory(resultingDatabaseHash);
    }

    /// <summary>
    /// Verifies that a missing canonical database produces an access
    /// diagnostic without retrieving a key or creating a replacement database.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenCanonicalDatabaseIsMissing_ReturnsDatabaseAccessUnavailableWithoutRetrievingKey()
    {
        // Arrange
        using var fixture = new HealthCheckTestFixture();

        Mock<IDatabaseEncryptionKeyService> keyServiceMock =
            new(MockBehavior.Strict);

        ActiveEncryptedDatabaseHealthCheckSource source =
            fixture.CreateSource(keyServiceMock);

        Assert.False(
            File.Exists(fixture.DataPaths.DatabasePath));

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthSourceCompletion.Incomplete,
            result.Completion);

        AssertFinding(
            result,
            VaultHealthDiagnosticCode.DatabaseAccessUnavailable,
            VaultHealthEvidenceConfidence.Verified,
            VaultHealthFindingSeverity.Warning);

        Assert.False(
            File.Exists(fixture.DataPaths.DatabasePath));

        keyServiceMock.Verify(
            service => service.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that strict database-key retrieval failure is reported
    /// using the controlled key-unavailable diagnostic.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenStrictDatabaseKeyRetrievalFails_ReturnsDatabaseKeyUnavailable()
    {
        // Arrange
        using var fixture = new HealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        var keyServiceMock =
            new Mock<IDatabaseEncryptionKeyService>(
                MockBehavior.Strict);

        keyServiceMock
            .Setup(service => service.GetKeyAsync(
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new CryptographicException(
                    "Synthetic protected-key retrieval failure."));

        ActiveEncryptedDatabaseHealthCheckSource source =
            fixture.CreateSource(keyServiceMock);

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthSourceCompletion.Incomplete,
            result.Completion);

        AssertFinding(
            result,
            VaultHealthDiagnosticCode.DatabaseKeyUnavailable,
            VaultHealthEvidenceConfidence.Verified,
            VaultHealthFindingSeverity.Warning);

        keyServiceMock.Verify(
            service => service.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that an encrypted database which cannot be opened with
    /// the supplied key is not misclassified as confirmed corruption.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenRetrievedKeyCannotDecryptDatabase_ReturnsDatabaseAccessUnavailable()
    {
        // Arrange
        using var fixture = new HealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        byte[] incorrectKey =
            RandomNumberGenerator.GetBytes(
                EncryptionKeyMaterial.KeySizeBytes);

        byte[]? acquiredKeyBuffer = null;

        try
        {
            Mock<IDatabaseEncryptionKeyService> keyServiceMock =
                HealthCheckTestFixture.CreateKeyServiceMock(
                    incorrectKey,
                    keyBuffer => acquiredKeyBuffer = keyBuffer);

            ActiveEncryptedDatabaseHealthCheckSource source =
                fixture.CreateSource(keyServiceMock);

            // Act
            VaultHealthSourceResult result =
                await source.AssessAsync(
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(
                VaultHealthSourceCompletion.Incomplete,
                result.Completion);

            AssertFinding(
                result,
                VaultHealthDiagnosticCode.DatabaseAccessUnavailable,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthFindingSeverity.Warning);

            Assert.NotNull(acquiredKeyBuffer);

            Assert.All(
                acquiredKeyBuffer!,
                value => Assert.Equal((byte)0, value));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(incorrectKey);
        }
    }

    /// <summary>
    /// Verifies that a unique-index inconsistency in the active encrypted
    /// database produces the controlled verified unsafe diagnostic.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenIntegrityCheckDetectsUniqueIndexCorruption_ReturnsVerifiedIntegrityFailure()
    {
        // Arrange
        using var fixture = new HealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        // Insert a deliberately invalid row using SQLite's documented
        // constraint-check suppression so integrity_check can detect it.
        await fixture.InsertIntegrityViolationAsync();

        IReadOnlyList<string> fixtureIntegrityResults =
            await fixture.ReadIntegrityCheckResultsAsync();

        Assert.Contains(
            fixtureIntegrityResults,
            result => result.Contains(
                "non-unique entry in index",
                StringComparison.OrdinalIgnoreCase));

        byte[]? acquiredKeyBuffer = null;

        Mock<IDatabaseEncryptionKeyService> keyServiceMock =
            HealthCheckTestFixture.CreateKeyServiceMock(
                fixture.DatabaseKey,
                keyBuffer => acquiredKeyBuffer = keyBuffer);

        ActiveEncryptedDatabaseHealthCheckSource source =
            fixture.CreateSource(keyServiceMock);

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            result.Completion);

        AssertFinding(
            result,
            VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed,
            VaultHealthEvidenceConfidence.Verified,
            VaultHealthFindingSeverity.Unsafe);

        Assert.Equal(
            VaultHealthRecommendedAction.StopAndInvestigate,
            Assert.Single(result.Findings).RecommendedAction);

        Assert.NotNull(acquiredKeyBuffer);

        Assert.All(
            acquiredKeyBuffer!,
            value => Assert.Equal((byte)0, value));
    }

    /// <summary>
    /// Verifies that persistent SQLite locking produces an incomplete
    /// assessment after the configured provider busy timeout.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenDatabaseRemainsExclusivelyLocked_ReturnsIncompleteWithinBoundedWait()
    {
        // Arrange
        using var fixture = new HealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        byte[]? acquiredKeyBuffer = null;

        Mock<IDatabaseEncryptionKeyService> keyServiceMock =
            HealthCheckTestFixture.CreateKeyServiceMock(
                fixture.DatabaseKey,
                keyBuffer => acquiredKeyBuffer = keyBuffer);

        ActiveEncryptedDatabaseHealthCheckSource source =
            fixture.CreateSource(keyServiceMock);

        await using SqliteConnection lockConnection =
            fixture.CreateEncryptedConnection();

        await lockConnection.OpenAsync(
            TestContext.Current.CancellationToken);

        await lockConnection.ExecuteNonQueryAsync(
            "BEGIN EXCLUSIVE;",
            TestContext.Current.CancellationToken);

        Stopwatch stopwatch = Stopwatch.StartNew();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        stopwatch.Stop();

        // Assert
        Assert.Equal(
            VaultHealthSourceCompletion.Incomplete,
            result.Completion);

        AssertFinding(
            result,
            VaultHealthDiagnosticCode.DatabaseIntegrityCheckIncomplete,
            VaultHealthEvidenceConfidence.Unverified,
            VaultHealthFindingSeverity.Informational);

        Assert.True(
            stopwatch.Elapsed < TimeSpan.FromSeconds(8),
            $"The bounded database assessment took too long: {stopwatch.Elapsed}.");

        Assert.NotNull(acquiredKeyBuffer);

        Assert.All(
            acquiredKeyBuffer!,
            value => Assert.Equal((byte)0, value));

        // The test-held exclusive transaction is released when its
        // connection is disposed.
    }

    /// <summary>
    /// Verifies that an active normal WAL writer transaction can coexist
    /// with the health source's consistent read assessment.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenNormalWriterTransactionIsActive_CompletesAgainstConsistentWalSnapshot()
    {
        // Arrange
        using var fixture = new HealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Mock<IDatabaseEncryptionKeyService> keyServiceMock =
            HealthCheckTestFixture.CreateKeyServiceMock(
                fixture.DatabaseKey);

        ActiveEncryptedDatabaseHealthCheckSource source =
            fixture.CreateSource(keyServiceMock);

        await using SqliteConnection writerConnection =
            fixture.CreateEncryptedConnection();

        await writerConnection.OpenAsync(
            cancellationToken);

        await using (var journalModeCommand =
                     writerConnection.CreateCommand())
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

        // Keep a normal write transaction active while the health source
        // establishes and completes its own read snapshot.
        await writerConnection.ExecuteNonQueryAsync(
            "BEGIN IMMEDIATE;",
            cancellationToken);

        await writerConnection.ExecuteNonQueryAsync(
            """
            INSERT INTO HealthCheckFixture (Value)
            VALUES ('pending-write');
            """,
            cancellationToken);

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                cancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            result.Completion);

        Assert.Empty(result.Findings);

        // The writer's uncommitted data must remain available to its own
        // transaction and must commit successfully after the assessment.
        await using (var pendingWriteCommand =
                     writerConnection.CreateCommand())
        {
            pendingWriteCommand.CommandText =
                """
                SELECT COUNT(*)
                FROM HealthCheckFixture
                WHERE Value = 'pending-write';
                """;

            object? pendingWriteCount =
                await pendingWriteCommand.ExecuteScalarAsync(
                    cancellationToken);

            Assert.Equal(
                1L,
                Convert.ToInt64(pendingWriteCount));
        }

        await writerConnection.ExecuteNonQueryAsync(
            "COMMIT;",
            cancellationToken);

        keyServiceMock.Verify(
            service => service.GetKeyAsync(cancellationToken),
            Times.Once);
    }
    /// <summary>
    /// Verifies that cancellation during a blocked integrity operation
    /// propagates as cancellation and never becomes an incomplete result.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenCancelledDuringBusyWait_PropagatesCancellation()
    {
        // Arrange
        using var fixture = new HealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        byte[]? acquiredKeyBuffer = null;

        Mock<IDatabaseEncryptionKeyService> keyServiceMock =
            HealthCheckTestFixture.CreateKeyServiceMock(
                fixture.DatabaseKey,
                keyBuffer => acquiredKeyBuffer = keyBuffer);

        ActiveEncryptedDatabaseHealthCheckSource source =
            fixture.CreateSource(keyServiceMock);

        await using SqliteConnection lockConnection =
            fixture.CreateEncryptedConnection();

        await lockConnection.OpenAsync(
            TestContext.Current.CancellationToken);

        await lockConnection.ExecuteNonQueryAsync(
            "BEGIN EXCLUSIVE;",
            TestContext.Current.CancellationToken);

        using var cancellationTokenSource =
            new CancellationTokenSource(
                TimeSpan.FromMilliseconds(150));

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => source.AssessAsync(
                cancellationTokenSource.Token));

        // Assert
        Assert.NotNull(acquiredKeyBuffer);

        Assert.All(
            acquiredKeyBuffer!,
            value => Assert.Equal((byte)0, value));

        keyServiceMock.Verify(
            service => service.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that cancellation before assessment prevents database
    /// key retrieval and does not modify canonical database state.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenAlreadyCancelled_DoesNotRetrieveKey()
    {
        // Arrange
        using var fixture = new HealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        var keyServiceMock =
            new Mock<IDatabaseEncryptionKeyService>(
                MockBehavior.Strict);

        ActiveEncryptedDatabaseHealthCheckSource source =
            fixture.CreateSource(keyServiceMock);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => source.AssessAsync(
                cancellationTokenSource.Token));

        // Assert
        keyServiceMock.Verify(
            service => service.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);

        Assert.True(
            File.Exists(fixture.DataPaths.DatabasePath));
    }

    /// <summary>
    /// Verifies that the healthy assessment clears the returned key buffer
    /// while preserving the independent key-service backing state.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenKeyIsRetrieved_ClearsOnlyAcquiredKeyBuffer()
    {
        // Arrange
        using var fixture = new HealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        byte[] expectedBackingKey =
            [.. fixture.DatabaseKey];

        byte[]? acquiredKeyBuffer = null;

        Mock<IDatabaseEncryptionKeyService> keyServiceMock =
            HealthCheckTestFixture.CreateKeyServiceMock(
                fixture.DatabaseKey,
                keyBuffer => acquiredKeyBuffer = keyBuffer);

        ActiveEncryptedDatabaseHealthCheckSource source =
            fixture.CreateSource(keyServiceMock);

        // Act
        _ = await source.AssessAsync(
            TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(acquiredKeyBuffer);

        Assert.All(
            acquiredKeyBuffer!,
            value => Assert.Equal((byte)0, value));

        Assert.Equal(
            expectedBackingKey,
            fixture.DatabaseKey);

        CryptographicOperations.ZeroMemory(
            expectedBackingKey);
    }

    /// <summary>
    /// Verifies that the source never provisions, replaces or rotates
    /// database-key material through its strict retrieval dependency.
    /// </summary>
    [Fact]
    public async Task AssessAsync_UsesOnlyStrictExistingKeyRetrieval()
    {
        // Arrange
        using var fixture = new HealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        var keyServiceMock =
            HealthCheckTestFixture.CreateKeyServiceMock(
                fixture.DatabaseKey);

        ActiveEncryptedDatabaseHealthCheckSource source =
            fixture.CreateSource(keyServiceMock);

        // Act
        _ = await source.AssessAsync(
            TestContext.Current.CancellationToken);

        // Assert
        keyServiceMock.Verify(
            service => service.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies the controlled source finding and confidence values
    /// independently of provider-generated diagnostic messages.
    /// </summary>
    private static void AssertFinding(
        VaultHealthSourceResult result,
        VaultHealthDiagnosticCode expectedDiagnostic,
        VaultHealthEvidenceConfidence expectedConfidence,
        VaultHealthFindingSeverity expectedSeverity)
    {
        VaultHealthFinding finding =
            Assert.Single(result.Findings);

        Assert.Equal(
            VaultHealthSourceId.DatabaseIntegrity,
            finding.SourceId);

        Assert.Equal(
            VaultHealthFindingCategory.DatabaseIntegrity,
            finding.Category);

        Assert.Equal(
            expectedDiagnostic,
            finding.DiagnosticCode);

        Assert.Equal(
            expectedConfidence,
            finding.EvidenceConfidence);

        Assert.Equal(
            expectedSeverity,
            finding.Severity);
    }

    /// <summary>
    /// Provides an isolated encrypted vault, key material and strict
    /// database-key retrieval mock for one health-source test.
    /// </summary>
    private sealed class HealthCheckTestFixture : IDisposable
    {
        private readonly string _temporaryDirectory;

        /// <summary>
        /// Gets the isolated canonical vault data paths.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the fixture-owned database key.
        /// </summary>
        public byte[] DatabaseKey { get; }

        /// <summary>
        /// Initializes an isolated encrypted-database test fixture.
        /// </summary>
        public HealthCheckTestFixture()
        {
            SqliteProviderBootstrap.EnsureInitialized();

            _temporaryDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    "DeskVaultTests",
                    Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(
                _temporaryDirectory);

            DataPaths =
                new DeskVaultDataPaths(
                    _temporaryDirectory);

            DatabaseKey =
                RandomNumberGenerator.GetBytes(
                    EncryptionKeyMaterial.KeySizeBytes);
        }

        /// <summary>
        /// Constructs the health-check source using this fixture's paths.
        /// </summary>
        public ActiveEncryptedDatabaseHealthCheckSource CreateSource(
            Mock<IDatabaseEncryptionKeyService> keyServiceMock)
        {
            return new ActiveEncryptedDatabaseHealthCheckSource(
                DataPaths,
                keyServiceMock.Object);
        }

        /// <summary>
        /// Creates a strict key retrieval mock that returns a separate
        /// caller-owned key buffer for each retrieval.
        /// </summary>
        public static Mock<IDatabaseEncryptionKeyService> CreateKeyServiceMock(
            byte[] serviceBackingKey,
            Action<byte[]>? onAcquiredKeyBuffer = null)
        {
            var keyServiceMock =
                new Mock<IDatabaseEncryptionKeyService>(
                    MockBehavior.Strict);

            keyServiceMock
                .Setup(service => service.GetKeyAsync(
                    It.IsAny<CancellationToken>()))
                .Returns((CancellationToken _) =>
                {
                    byte[] acquiredKeyBuffer =
                        [.. serviceBackingKey];

                    onAcquiredKeyBuffer?.Invoke(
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
        /// Creates and encrypts an isolated database containing a table
        /// with an integrity-checkable database constraint.
        /// </summary>
        public async Task CreateEncryptedDatabaseAsync()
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
                        database!,
                        """
                        CREATE TABLE HealthCheckFixture (
                            Id INTEGER PRIMARY KEY,
                            Value TEXT NOT NULL,
                            CONSTRAINT CK_HealthCheck_Value
                                CHECK (length(Value) <= 16)
                        );
                        """);

                Assert.Equal(
                    raw.SQLITE_OK,
                    createResult);
            }
            finally
            {
                if (database is not null &&
                    !database.IsInvalid)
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
        /// Inserts a controlled CHECK-constraint violation through an
        /// encrypted connection for the integrity-check failure scenario.
        /// </summary>
        public async Task InsertIntegrityViolationAsync()
        {
            await using SqliteConnection connection =
                CreateEncryptedConnection();

            await connection.OpenAsync(
                TestContext.Current.CancellationToken);

            // Create a non-unique index and persist duplicate indexed values.
            // The index B-tree will contain duplicate entries, which are
            // permitted while the schema describes the index as non-unique.
            await connection.ExecuteNonQueryAsync(
                """
                CREATE INDEX IX_HealthCheckFixture_Value
                ON HealthCheckFixture (Value);
                """,
                TestContext.Current.CancellationToken);

            await connection.ExecuteNonQueryAsync(
                """
                INSERT INTO HealthCheckFixture (Value)
                VALUES ('duplicate'), ('duplicate');
                """,
                TestContext.Current.CancellationToken);

            // Deliberately change only the persisted schema declaration.
            // The existing index B-tree is not rebuilt. On the next database
            // connection, SQLite loads the same duplicate entries under a
            // UNIQUE index declaration, creating a controlled integrity error.
            await connection.ExecuteNonQueryAsync(
                "PRAGMA writable_schema = ON;",
                TestContext.Current.CancellationToken);

            int updatedSchemaRows =
                await connection.ExecuteNonQueryAsync(
                    """
                    UPDATE sqlite_schema
                    SET sql =
                        'CREATE UNIQUE INDEX IX_HealthCheckFixture_Value ON HealthCheckFixture (Value)'
                    WHERE type = 'index'
                      AND name = 'IX_HealthCheckFixture_Value';
                    """,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                1,
                updatedSchemaRows);

            await connection.ExecuteNonQueryAsync(
                "PRAGMA writable_schema = OFF;",
                TestContext.Current.CancellationToken);
        }

        /// <summary>
        /// Reads all rows returned by the encrypted fixture's full integrity check.
        /// </summary>
        /// <returns>
        /// The provider integrity-check result rows, retained only by this test.
        /// </returns>
        public async Task<IReadOnlyList<string>> ReadIntegrityCheckResultsAsync()
        {
            await using SqliteConnection connection =
                CreateEncryptedConnection();

            await connection.OpenAsync(
                TestContext.Current.CancellationToken);

            await using SqliteCommand command =
                connection.CreateCommand();

            command.CommandText = "PRAGMA integrity_check;";

            await using SqliteDataReader reader =
                await command.ExecuteReaderAsync(
                    TestContext.Current.CancellationToken);

            var results = new List<string>();

            while (await reader.ReadAsync(
                TestContext.Current.CancellationToken))
            {
                results.Add(reader.GetString(0));
            }

            return results;
        }

        /// <summary>
        /// Creates an encrypted SQLite connection to this fixture's
        /// canonical database.
        /// </summary>
        public SqliteConnection CreateEncryptedConnection()
        {
            var connectionStringBuilder =
                new SqliteConnectionStringBuilder
                {
                    DataSource = DataPaths.DatabasePath,
                    Password = Convert.ToBase64String(DatabaseKey),
                    Pooling = false
                };

            return new SqliteConnection(
                connectionStringBuilder.ToString());
        }

        /// <summary>
        /// Computes a SHA-256 digest of the canonical database file.
        /// </summary>
        public async Task<byte[]> ComputeDatabaseHashAsync()
        {
            byte[] databaseBytes =
                await File.ReadAllBytesAsync(
                    DataPaths.DatabasePath,
                    TestContext.Current.CancellationToken);

            try
            {
                return SHA256.HashData(databaseBytes);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    databaseBytes);
            }
        }

        /// <summary>
        /// Clears fixture-owned key material and removes the isolated
        /// temporary vault directory after all test operations finish.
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

/// <summary>
/// Provides concise execution of non-query SQL commands in the test fixture.
/// </summary>
internal static class ActiveDatabaseHealthCheckSqliteTestExtensions
{
    /// <summary>
    /// Executes one or more SQL statements using the supplied connection.
    /// </summary>
    /// <param name="connection">The open encrypted database connection.</param>
    /// <param name="commandText">The SQL command text.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>The number of affected rows reported by SQLite.</returns>
    public static async Task<int> ExecuteNonQueryAsync(
        this SqliteConnection connection,
        string commandText,
        CancellationToken cancellationToken)
    {
        await using var command =
            connection.CreateCommand();

        command.CommandText = commandText;

        return await command.ExecuteNonQueryAsync(
            cancellationToken);
    }
}
