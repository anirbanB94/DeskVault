using DeskVault.Application;
using DeskVault.Application.Documents.Chunking;
using DeskVault.Domain.Documents;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Persistence.Entities;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Globalization;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies that restore-candidate database initialization uses the
/// recovered candidate key and the existing schema migration and backfill
/// implementations without accessing canonical database state.
/// </summary>
public sealed class CandidateVaultDatabaseInitializerTests
{
    /// <summary>
    /// Verifies that an encrypted legacy candidate receives the current
    /// schema migrations and existing-vault backfills without retrieving
    /// the canonical database key.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenEncryptedLegacyCandidateIsValid_MigratesAndBackfillsWithoutCanonicalKeyRetrieval()
    {
        // Arrange
        using var fixture =
            new CandidateDatabaseTestFixture();

        await fixture.CreateLegacyDatabaseAsync(
            fixture.CandidateDatabasePath,
            encrypt: true);

        byte[] expectedDatabaseKey =
            [.. fixture.DatabaseKey];

        try
        {
            // Act
            await fixture.Initializer.InitializeAsync(
                fixture.CandidateDatabasePath,
                fixture.DatabaseKey,
                TestContext.Current.CancellationToken);

            await using var dbContext =
                EncryptedDeskVaultDbContextFactory.CreateDbContext(
                    fixture.CandidateDatabasePath,
                    fixture.DatabaseKey);

            IReadOnlyList<string> appliedMigrations =
                [.. await dbContext.Database.GetAppliedMigrationsAsync(
                    TestContext.Current.CancellationToken)];

            IReadOnlyList<string> pendingMigrations =
                [.. await dbContext.Database.GetPendingMigrationsAsync(
                    TestContext.Current.CancellationToken)];

            DocumentEntity document =
                await dbContext.Documents.SingleAsync(
                    document =>
                        document.Id == fixture.DocumentId,
                    TestContext.Current.CancellationToken);

            DocumentChunkEntity chunk =
                await dbContext.DocumentChunks.SingleAsync(
                    chunk =>
                        chunk.DocumentId == fixture.DocumentId,
                    TestContext.Current.CancellationToken);

            DocumentKnowledgeAvailabilityEntity availability =
                await dbContext.DocumentKnowledgeAvailabilities.SingleAsync(
                    item =>
                        item.DocumentId == fixture.DocumentId,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Contains(
                "20261130054400_AddWorkspaceRevision",
                appliedMigrations);

            Assert.Empty(pendingMigrations);

            Assert.Equal(
                (int)DocumentLifecycleState.Active,
                document.LifecycleState);

            Assert.Equal(
                (int)DocumentProcessingState.Succeeded,
                document.ProcessingState);

            Assert.Equal(
                DocumentChunkIdentity.CreateLogicalId(
                    fixture.DocumentId,
                    order: 0),
                chunk.Id);

            Assert.Equal(
                DocumentChunkIdentity.ComputeContentHash(
                    chunk.Text),
                chunk.ContentHash);

            Assert.Equal(
                (int)DocumentKnowledgeRepresentationKind.KeywordSearch,
                availability.Representation);

            Assert.Equal(
                (int)DocumentKnowledgeAvailabilityState.Available,
                availability.State);

            Assert.Equal(
                0L,
                availability.LastAvailableProcessingGeneration);

            // Candidate initialization must not create or migrate the
            // configured canonical database.
            Assert.False(
                File.Exists(
                    fixture.DataPaths.DatabasePath));

            // The supplied key remains caller-owned and unchanged.
            Assert.Equal(
                expectedDatabaseKey,
                fixture.DatabaseKey);

            fixture.DatabaseKeyService.Verify(
                service => service.GetKeyAsync(
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                expectedDatabaseKey);
        }
    }

    /// <summary>
    /// Verifies that an encrypted candidate containing only canonical
    /// generation-zero chunks initializes without rewriting those chunks.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenEncryptedCanonicalGenerationZeroCandidateIsValid_PreservesCanonicalChunkWithoutBackfill()
    {
        // Arrange
        using var fixture =
            new CandidateDatabaseTestFixture();

        const string canonicalChunkText =
            "Already canonical generation-zero knowledge in the restore candidate.";

        await fixture.CreateLegacyDatabaseAsync(
            fixture.CandidateDatabasePath,
            encrypt: true);

        await fixture.PrepareCanonicalCandidateDatabaseAsync(
            fixture.CandidateDatabasePath,
            canonicalChunkText);

        byte[] expectedDatabaseKey =
            [.. fixture.DatabaseKey];

        try
        {
            // Act
            await fixture.Initializer.InitializeAsync(
                fixture.CandidateDatabasePath,
                fixture.DatabaseKey,
                TestContext.Current.CancellationToken);

            await using var dbContext =
                EncryptedDeskVaultDbContextFactory.CreateDbContext(
                    fixture.CandidateDatabasePath,
                    fixture.DatabaseKey);

            IReadOnlyList<string> pendingMigrations =
                [.. await dbContext.Database.GetPendingMigrationsAsync(
                    TestContext.Current.CancellationToken)];

            DocumentChunkEntity chunk =
                await dbContext.DocumentChunks.SingleAsync(
                    item =>
                        item.DocumentId == fixture.DocumentId,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Empty(pendingMigrations);

            Assert.Equal(
                DocumentChunkIdentity.CreateLogicalId(
                    fixture.DocumentId,
                    order: 0),
                chunk.Id);

            Assert.Equal(
                fixture.DocumentId,
                chunk.DocumentId);

            Assert.Equal(
                0,
                chunk.Order);

            Assert.Equal(
                canonicalChunkText,
                chunk.Text);

            Assert.Equal(
                DocumentChunkIdentity.ComputeContentHash(
                    canonicalChunkText),
                chunk.ContentHash);

            Assert.Equal(
                0L,
                chunk.ProcessingGeneration);

            Assert.Null(
                chunk.ChunkingRuleVersion);

            Assert.Null(
                chunk.SourceLocationStartLine);

            Assert.Null(
                chunk.SourceLocationEndLine);

            // Candidate initialization must not create or migrate the
            // configured canonical database.
            Assert.False(
                File.Exists(
                    fixture.DataPaths.DatabasePath));

            // The supplied candidate key remains caller-owned and unchanged.
            Assert.Equal(
                expectedDatabaseKey,
                fixture.DatabaseKey);

            // Candidate initialization must not retrieve the canonical key.
            fixture.DatabaseKeyService.Verify(
                service => service.GetKeyAsync(
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                expectedDatabaseKey);
        }
    }
    /// <summary>
    /// Verifies that a plaintext SQLite candidate is rejected before
    /// schema migration or backfill changes its contents.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenCandidateIsPlaintext_RejectsWithoutChangingDatabase()
    {
        // Arrange
        using var fixture =
            new CandidateDatabaseTestFixture();

        await fixture.CreateLegacyDatabaseAsync(
            fixture.CandidateDatabasePath,
            encrypt: false);

        byte[] originalDatabase =
            await File.ReadAllBytesAsync(
                fixture.CandidateDatabasePath,
                TestContext.Current.CancellationToken);

        try
        {
            // Act
            await Assert.ThrowsAsync<InvalidDataException>(
                () =>
                    fixture.Initializer.InitializeAsync(
                        fixture.CandidateDatabasePath,
                        fixture.DatabaseKey,
                        TestContext.Current.CancellationToken));

            // Assert
            byte[] databaseAfterRejection =
                await File.ReadAllBytesAsync(
                    fixture.CandidateDatabasePath,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                originalDatabase,
                databaseAfterRejection);

            Assert.True(
                await new SqliteDatabaseFormatDetector()
                    .IsPlaintextSqliteAsync(
                        fixture.CandidateDatabasePath,
                        TestContext.Current.CancellationToken));

            fixture.DatabaseKeyService.Verify(
                service => service.GetKeyAsync(
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                originalDatabase);
        }
    }

    /// <summary>
    /// Verifies that candidate initialization cannot target the configured
    /// canonical database, even when the canonical database is encrypted
    /// and otherwise valid.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenCandidatePathIsCanonicalDatabase_RejectsWithoutChangingCanonicalDatabase()
    {
        // Arrange
        using var fixture =
            new CandidateDatabaseTestFixture();

        await fixture.CreateLegacyDatabaseAsync(
            fixture.DataPaths.DatabasePath,
            encrypt: true);

        byte[] originalDatabase =
            await File.ReadAllBytesAsync(
                fixture.DataPaths.DatabasePath,
                TestContext.Current.CancellationToken);

        try
        {
            // Act
            await Assert.ThrowsAsync<ArgumentException>(
                () =>
                    fixture.Initializer.InitializeAsync(
                        fixture.DataPaths.DatabasePath,
                        fixture.DatabaseKey,
                        TestContext.Current.CancellationToken));

            // Assert
            byte[] databaseAfterRejection =
                await File.ReadAllBytesAsync(
                    fixture.DataPaths.DatabasePath,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                originalDatabase,
                databaseAfterRejection);

            fixture.DatabaseKeyService.Verify(
                service => service.GetKeyAsync(
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                originalDatabase);
        }
    }

    /// <summary>
    /// Verifies that a missing candidate database is rejected without
    /// creating a new database at the requested path.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenCandidateDatabaseDoesNotExist_ThrowsFileNotFoundException()
    {
        // Arrange
        using var fixture =
            new CandidateDatabaseTestFixture();

        string missingDatabasePath =
            Path.Combine(
                Path.GetDirectoryName(
                    fixture.CandidateDatabasePath)!,
                "missing-candidate.db");

        // Act
        FileNotFoundException exception =
            await Assert.ThrowsAsync<FileNotFoundException>(
                () =>
                    fixture.Initializer.InitializeAsync(
                        missingDatabasePath,
                        fixture.DatabaseKey,
                        TestContext.Current.CancellationToken));

        // Assert
        Assert.NotNull(exception);

        Assert.False(
            File.Exists(missingDatabasePath));

        fixture.DatabaseKeyService.Verify(
            service => service.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that cancellation before candidate initialization leaves
    /// the encrypted candidate unchanged.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenCancellationIsRequestedBeforeInitialization_DoesNotChangeCandidate()
    {
        // Arrange
        using var fixture =
            new CandidateDatabaseTestFixture();

        await fixture.CreateLegacyDatabaseAsync(
            fixture.CandidateDatabasePath,
            encrypt: true);

        byte[] originalDatabase =
            await File.ReadAllBytesAsync(
                fixture.CandidateDatabasePath,
                TestContext.Current.CancellationToken);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        try
        {
            // Act
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () =>
                    fixture.Initializer.InitializeAsync(
                        fixture.CandidateDatabasePath,
                        fixture.DatabaseKey,
                        cancellationTokenSource.Token));

            // Assert
            byte[] databaseAfterCancellation =
                await File.ReadAllBytesAsync(
                    fixture.CandidateDatabasePath,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                originalDatabase,
                databaseAfterCancellation);

            fixture.DatabaseKeyService.Verify(
                service => service.GetKeyAsync(
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                originalDatabase);
        }
    }

    /// <summary>
    /// Verifies that Infrastructure registers the candidate initializer
    /// and restore candidate stager, and maps the standard database context
    /// factory to the same concrete encrypted factory instance.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersCandidateInitializerRestoreStagerAndSharedEncryptedContextFactory()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        try
        {
            var services =
                new ServiceCollection();

            services.AddLogging();

            services.AddApplication();

            services.AddSingleton(
                new DeskVaultDataPaths(
                    rootDirectory));

            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            using ServiceProvider serviceProvider =
                services.BuildServiceProvider(
                    validateScopes: true);

            // Act
            CandidateVaultDatabaseInitializer initializer =
                serviceProvider.GetRequiredService<
                    CandidateVaultDatabaseInitializer>();

            EncryptedDeskVaultDbContextFactory concreteFactory =
                serviceProvider.GetRequiredService<
                    EncryptedDeskVaultDbContextFactory>();

            IDbContextFactory<DeskVaultDbContext> contextFactory =
                serviceProvider.GetRequiredService<
                    IDbContextFactory<DeskVaultDbContext>>();

            VaultRestoreCandidateStager firstStager =
                serviceProvider.GetRequiredService<
                    VaultRestoreCandidateStager>();

            VaultRestoreCandidateStager secondStager =
                serviceProvider.GetRequiredService<
                    VaultRestoreCandidateStager>();

            // Assert
            Assert.NotNull(initializer);

            Assert.Same(
                concreteFactory,
                contextFactory);

            Assert.NotNull(firstStager);

            Assert.Same(
                firstStager,
                secondStager);
        }
        finally
        {
            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Creates a unique temporary directory for an Infrastructure test.
    /// </summary>
    /// <returns>
    /// The created directory path.
    /// </returns>
    private static string CreateTemporaryDirectory()
    {
        string directory =
            Path.Combine(
                Path.GetTempPath(),
                nameof(CandidateVaultDatabaseInitializerTests),
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(
            directory);

        return directory;
    }

    /// <summary>
    /// Removes a temporary test directory and its contents.
    /// </summary>
    /// <param name="directory">
    /// The temporary directory to remove.
    /// </param>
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
    /// Owns the temporary canonical and candidate roots and the recovered
    /// database-key buffer used by one test.
    /// </summary>
    private sealed class CandidateDatabaseTestFixture : IDisposable
    {
        private readonly string _temporaryDirectory;

        /// <summary>
        /// Gets the configured canonical vault paths.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the isolated staged candidate database path.
        /// </summary>
        public string CandidateDatabasePath { get; }

        /// <summary>
        /// Gets the recovered database key used by the candidate.
        /// </summary>
        public byte[] DatabaseKey { get; }

        /// <summary>
        /// Gets the candidate-specific encrypted context factory.
        /// </summary>
        public EncryptedDeskVaultDbContextFactory ContextFactory { get; }

        /// <summary>
        /// Gets the strict canonical database-key retrieval mock.
        /// </summary>
        public Mock<IDatabaseEncryptionKeyService> DatabaseKeyService { get; }

        /// <summary>
        /// Gets the candidate database initializer under test.
        /// </summary>
        public CandidateVaultDatabaseInitializer Initializer { get; }

        /// <summary>
        /// Gets the document identity used by the legacy database fixture.
        /// </summary>
        public Guid DocumentId { get; } = Guid.NewGuid();

        /// <summary>
        /// Gets the legacy chunk identity used by the database fixture.
        /// </summary>
        public Guid LegacyChunkId { get; } = Guid.NewGuid();

        /// <summary>
        /// Creates isolated canonical and candidate paths with a strict
        /// canonical database-key retrieval service.
        /// </summary>
        public CandidateDatabaseTestFixture()
        {
            SqliteProviderBootstrap.EnsureInitialized();

            _temporaryDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    nameof(CandidateVaultDatabaseInitializerTests),
                    Guid.NewGuid().ToString("N"));

            string canonicalVaultRoot =
                Path.Combine(
                    _temporaryDirectory,
                    "active-vault");

            string candidateDirectory =
                Path.Combine(
                    _temporaryDirectory,
                    "restore-candidate",
                    "Database");

            Directory.CreateDirectory(
                canonicalVaultRoot);

            Directory.CreateDirectory(
                candidateDirectory);

            DataPaths =
                new DeskVaultDataPaths(
                    canonicalVaultRoot);

            CandidateDatabasePath =
                Path.Combine(
                    candidateDirectory,
                    "DeskVault.db");

            DatabaseKey =
                RandomNumberGenerator.GetBytes(
                    EncryptionKeyMaterial.KeySizeBytes);

            DatabaseKeyService =
                new Mock<IDatabaseEncryptionKeyService>(
                    MockBehavior.Strict);

            ContextFactory =
                new EncryptedDeskVaultDbContextFactory(
                    DataPaths,
                    DatabaseKeyService.Object);

            Initializer =
                new CandidateVaultDatabaseInitializer(
                    DataPaths,
                    ContextFactory,
                    new SqliteDatabaseFormatDetector());
        }

        /// <summary>
        /// Creates a database using the initial DeskVault persistence schema
        /// and optionally encrypts it with the recovered candidate key.
        /// </summary>
        /// <param name="databasePath">
        /// The database file to create.
        /// </param>
        /// <param name="encrypt">
        /// True to encrypt the created database; false to leave it plaintext.
        /// </param>
        public async Task CreateLegacyDatabaseAsync(
            string databasePath,
            bool encrypt)
        {
            Directory.CreateDirectory(
                Path.GetDirectoryName(databasePath)!);

            await using var connection =
                new SqliteConnection(
                    $"Data Source={databasePath};Pooling=False");

            await connection.OpenAsync(
                TestContext.Current.CancellationToken);

            await using var command =
                connection.CreateCommand();

            command.CommandText =
                """
                CREATE TABLE "__EFMigrationsHistory" (
                    "MigrationId" TEXT NOT NULL
                        CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
                    "ProductVersion" TEXT NOT NULL
                );

                CREATE TABLE "Documents" (
                    "Id" TEXT NOT NULL
                        CONSTRAINT "PK_Documents" PRIMARY KEY,
                    "FileName" TEXT NOT NULL,
                    "DisplayName" TEXT NOT NULL,
                    "Sha256Hash" TEXT NOT NULL,
                    "ImportedAt" TEXT NOT NULL,
                    "Status" INTEGER NOT NULL,
                    "StoredFilePath" TEXT NOT NULL
                );

                CREATE TABLE "DocumentChunks" (
                    "Id" TEXT NOT NULL
                        CONSTRAINT "PK_DocumentChunks" PRIMARY KEY,
                    "DocumentId" TEXT NOT NULL,
                    "Order" INTEGER NOT NULL,
                    "Text" TEXT NOT NULL,
                    CONSTRAINT "FK_DocumentChunks_Documents_DocumentId"
                        FOREIGN KEY ("DocumentId")
                        REFERENCES "Documents" ("Id")
                        ON DELETE CASCADE
                );

                CREATE INDEX "IX_DocumentChunks_DocumentId"
                    ON "DocumentChunks" ("DocumentId");

                CREATE UNIQUE INDEX "IX_DocumentChunks_DocumentId_Order"
                    ON "DocumentChunks" ("DocumentId", "Order");

                CREATE INDEX "IX_Documents_ImportedAt"
                    ON "Documents" ("ImportedAt");

                CREATE UNIQUE INDEX "IX_Documents_Sha256Hash"
                    ON "Documents" ("Sha256Hash");

                INSERT INTO "__EFMigrationsHistory" (
                    "MigrationId",
                    "ProductVersion")
                VALUES (
                    '20260821094306_InitialCreate',
                    '10.0.11');

                INSERT INTO "Documents" (
                    "Id",
                    "FileName",
                    "DisplayName",
                    "Sha256Hash",
                    "ImportedAt",
                    "Status",
                    "StoredFilePath")
                VALUES (
                    $documentId,
                    'candidate-migration-test.txt',
                    'Candidate Migration Test',
                    $sha256Hash,
                    $importedAt,
                    $status,
                    $storedFilePath);

                INSERT INTO "DocumentChunks" (
                    "Id",
                    "DocumentId",
                    "Order",
                    "Text")
                VALUES (
                    $chunkId,
                    $documentId,
                    0,
                    $chunkText);
                """;

            command.Parameters.AddWithValue(
                "$documentId",
                DocumentId.ToString().ToUpperInvariant());

            command.Parameters.AddWithValue(
                "$sha256Hash",
                new string('a', 64));

            command.Parameters.AddWithValue(
                "$importedAt",
                DateTime.UtcNow.ToString(
                    "O",
                    CultureInfo.InvariantCulture));

            command.Parameters.AddWithValue(
                "$status",
                (int)DocumentStatus.Available);

            command.Parameters.AddWithValue(
                "$storedFilePath",
                Path.Combine(
                    Path.GetDirectoryName(databasePath)!,
                    "Documents",
                    $"{DocumentId:N}.dvault"));

            command.Parameters.AddWithValue(
                "$chunkId",
                LegacyChunkId.ToString().ToUpperInvariant());

            command.Parameters.AddWithValue(
                "$chunkText",
                "Candidate database migration preserves legacy searchable knowledge.");

            await command.ExecuteNonQueryAsync(
                TestContext.Current.CancellationToken);

            await connection.CloseAsync();

            if (encrypt)
            {
                await new SqliteDatabaseEncryptionMigrator()
                    .MigrateAsync(
                        databasePath,
                        DatabaseKey,
                        TestContext.Current.CancellationToken);
            }
        }

        /// <summary>
        /// Migrates an encrypted legacy candidate to the current schema and
        /// replaces its legacy chunk with an already-canonical generation-zero chunk.
        /// </summary>
        /// <param name="databasePath">
        /// The encrypted candidate database to prepare.
        /// </param>
        /// <param name="canonicalChunkText">
        /// The text stored in the canonical generation-zero chunk.
        /// </param>
        /// <returns>
        /// A task representing the asynchronous candidate preparation operation.
        /// </returns>
        public async Task PrepareCanonicalCandidateDatabaseAsync(
            string databasePath,
            string canonicalChunkText)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
            ArgumentException.ThrowIfNullOrWhiteSpace(canonicalChunkText);

            await using DeskVaultDbContext dbContext =
                EncryptedDeskVaultDbContextFactory.CreateDbContext(
                    databasePath,
                    DatabaseKey);

            // Apply schema migrations without invoking the candidate
            // initializer or the document-chunk identity backfill.
            await dbContext.Database.MigrateAsync(
                TestContext.Current.CancellationToken);

            DocumentChunkEntity legacyChunk =
                await dbContext.DocumentChunks.SingleAsync(
                    chunk =>
                        chunk.DocumentId == DocumentId,
                    TestContext.Current.CancellationToken);

            dbContext.DocumentChunks.Remove(
                legacyChunk);

            await dbContext.SaveChangesAsync(
                TestContext.Current.CancellationToken);

            dbContext.DocumentChunks.Add(
                new DocumentChunkEntity
                {
                    Id =
                        DocumentChunkIdentity.CreateLogicalId(
                            DocumentId,
                            order: 0),
                    DocumentId = DocumentId,
                    Order = 0,
                    Text = canonicalChunkText,
                    ContentHash =
                        DocumentChunkIdentity.ComputeContentHash(
                            canonicalChunkText),
                    ProcessingGeneration = 0L,
                    ChunkingRuleVersion = null,
                    SourceLocationStartLine = null,
                    SourceLocationEndLine = null
                });

            await dbContext.SaveChangesAsync(
                TestContext.Current.CancellationToken);
        }
        /// <summary>
        /// Clears the recovered key buffer and removes all temporary
        /// candidate and canonical test data.
        /// </summary>
        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(
                DatabaseKey);

            DeleteTemporaryDirectory(
                _temporaryDirectory);
        }
    }
}
