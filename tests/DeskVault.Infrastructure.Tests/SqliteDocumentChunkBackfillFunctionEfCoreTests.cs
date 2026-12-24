using DeskVault.Application.Documents.Chunking;
using DeskVault.Domain.Documents;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Persistence.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies that the document-chunk legacy eligibility predicate is
/// registered with SQLite and translated correctly by EF Core.
/// </summary>
/// <remarks>
/// These tests use a real in-memory SQLite database to exercise the
/// database-function mapping, connection-level function registration,
/// and execution of the translated SQL queries.
/// </remarks>
public sealed class SqliteDocumentChunkBackfillFunctionEfCoreTests
{
    /// <summary>
    /// Verifies that EF Core translates the mapped SQLite function
    /// and identifies a generation-zero chunk with an incorrect logical identity.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task IsLegacyChunk_WhenMappedThroughEfCore_IdentifiesIncorrectLogicalIdentity()
    {
        // Arrange
        Guid documentId =
            Guid.NewGuid();

        const int order = 0;

        const string text =
            "SQLite logical identity mapping test.";

        string correctContentHash =
            DocumentChunkIdentity.ComputeContentHash(
                text);

        // Act
        bool result =
            await EvaluateLegacyPredicateAsync(
                documentId,
                Guid.Empty,
                order,
                0L,
                correctContentHash,
                text);

        // Assert
        Assert.True(
            result,
            "The mapped SQLite function should identify an incorrect logical identity.");
    }

    /// <summary>
    /// Verifies that EF Core translates the mapped SQLite function
    /// and identifies a canonical logical identity with an incorrect content hash.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task IsLegacyChunk_WhenMappedThroughEfCore_IdentifiesIncorrectContentHash()
    {
        // Arrange
        Guid documentId =
            Guid.NewGuid();

        const int order = 1;

        const string text =
            "SQLite content hash mapping test.";

        Guid logicalId =
            DocumentChunkIdentity.CreateLogicalId(
                documentId,
                order);

        // Act
        bool result =
            await EvaluateLegacyPredicateAsync(
                documentId,
                logicalId,
                order,
                0L,
                string.Empty,
                text);

        // Assert
        Assert.True(
            result,
            "The mapped SQLite function should identify an incorrect content hash.");
    }

    /// <summary>
    /// Verifies that a canonical historical generation-zero chunk
    /// is not classified as requiring backfill by the mapped function.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task IsLegacyChunk_WhenMappedThroughEfCore_HistoricalChunkIsCanonical_ReturnsFalse()
    {
        // Arrange
        Guid documentId =
            Guid.NewGuid();

        const int order = 2;

        const string text =
            "SQLite canonical historical chunk mapping test.";

        Guid logicalId =
            DocumentChunkIdentity.CreateLogicalId(
                documentId,
                order);

        string contentHash =
            DocumentChunkIdentity.ComputeContentHash(
                text);

        // Act
        bool result =
            await EvaluateLegacyPredicateAsync(
                documentId,
                logicalId,
                order,
                0L,
                contentHash,
                text);

        // Assert
        Assert.False(
            result,
            "A canonical historical chunk should not require backfill.");
    }

    /// <summary>
    /// Verifies that the mapped SQLite function excludes nonzero
    /// processing generations even when the persisted logical identity is incorrect.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task IsLegacyChunk_WhenMappedThroughEfCore_ProcessingGenerationIsNonzero_ReturnsFalse()
    {
        // Arrange
        Guid documentId =
            Guid.NewGuid();

        const int order = 3;

        const long processingGeneration = 7L;

        const string text =
            "SQLite current-generation chunk mapping test.";

        // Act
        bool result =
            await EvaluateLegacyPredicateAsync(
                documentId,
                Guid.Empty,
                order,
                processingGeneration,
                string.Empty,
                text);

        // Assert
        Assert.False(
            result,
            "A nonzero processing generation must remain outside the historical backfill boundary.");
    }

    /// <summary>
    /// Creates an SQLite database, persists a document and document chunk,
    /// and evaluates the mapped legacy predicate through EF Core.
    /// </summary>
    /// <param name="documentId">
    /// The source document identity.
    /// </param>
    /// <param name="persistedChunkId">
    /// The logical identity currently persisted for the chunk.
    /// </param>
    /// <param name="order">
    /// The chunk position within the source document.
    /// </param>
    /// <param name="processingGeneration">
    /// The persisted processing generation.
    /// </param>
    /// <param name="persistedContentHash">
    /// The content hash currently persisted for the chunk.
    /// </param>
    /// <param name="text">
    /// The persisted chunk text.
    /// </param>
    /// <returns>
    /// True when the translated SQLite query identifies the chunk as legacy;
    /// otherwise, false.
    /// </returns>
    private static async Task<bool> EvaluateLegacyPredicateAsync(
        Guid documentId,
        Guid persistedChunkId,
        int order,
        long processingGeneration,
        string persistedContentHash,
        string text)
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using SqliteConnection connection =
            CreateConnection();

        await using DeskVaultDbContext context =
            CreateContext(connection);

        await context.Database.EnsureCreatedAsync(
            cancellationToken);

        // Persist the source document so the chunk satisfies its
        // configured document relationship.
        context.Documents.Add(
            new DocumentEntity
            {
                Id = documentId,
                FileName = "backfill-mapping.txt",
                DisplayName = "Backfill Mapping Test",
                Sha256Hash = new string('a', 64),
                ImportedAt = DateTime.UnixEpoch,
                Status = (int)DocumentStatus.Available,
                LifecycleState = (int)DocumentLifecycleState.Active,
                ProcessingState = (int)DocumentProcessingState.Succeeded,
                StoredFilePath = "backfill-mapping.dvault",
                ProcessingGeneration = 0L,
                LastSuccessfulProcessingGeneration = 0L,
                LastSuccessfulProcessingRuleVersion = null
            });

        context.DocumentChunks.Add(
            new DocumentChunkEntity
            {
                Id = persistedChunkId,
                DocumentId = documentId,
                Order = order,
                Text = text,
                ContentHash = persistedContentHash,
                ProcessingGeneration = processingGeneration
            });

        await context.SaveChangesAsync(
            cancellationToken);

        // Execute the predicate through EF Core rather than invoking
        // the CLR implementation directly. This verifies that the
        // database-function mapping and SQLite registration both work.
        return await context.DocumentChunks
            .AsNoTracking()
            .AnyAsync(
                chunk =>
                    chunk.DocumentId == documentId
                    && SqliteDocumentChunkBackfillFunctions.IsLegacyChunk(
                        chunk.ProcessingGeneration,
                        chunk.Id,
                        chunk.DocumentId,
                        chunk.Order,
                        chunk.ContentHash,
                        chunk.Text),
                cancellationToken);
    }

    /// <summary>
    /// Creates and opens an isolated in-memory SQLite connection.
    /// </summary>
    /// <returns>
    /// An open SQLite connection owned by the calling test.
    /// </returns>
    private static SqliteConnection CreateConnection()
    {
        var connection =
            new SqliteConnection(
                "Data Source=:memory:");

        connection.Open();

        return connection;
    }

    /// <summary>
    /// Creates a DeskVault persistence context over the supplied SQLite
    /// connection so that the registered scalar functions are available.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used by the test.
    /// </param>
    /// <returns>
    /// A configured DeskVault database context.
    /// </returns>
    private static DeskVaultDbContext CreateContext(
        SqliteConnection connection)
    {
        DbContextOptions<DeskVaultDbContext> options =
            new DbContextOptionsBuilder<DeskVaultDbContext>()
                .UseSqlite(connection)
                .Options;

        return new DeskVaultDbContext(
            options);
    }
}
