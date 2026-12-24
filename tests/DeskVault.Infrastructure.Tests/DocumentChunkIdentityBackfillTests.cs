using DeskVault.Application.Documents.Chunking;
using DeskVault.Domain.Documents;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Persistence.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the transactional backfill of historical document chunks
/// into their stable logical identities using a real SQLite database.
/// </summary>
public sealed class DocumentChunkIdentityBackfillTests
{
    /// <summary>
    /// Provides a deterministic document identity shared by the test scenarios.
    /// </summary>
    private static readonly Guid DocumentId =
        Guid.Parse(
            "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    /// <summary>
    /// Verifies that an eligible legacy chunk is replaced with its stable
    /// logical identity and canonical content hash.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_ConvertsLegacyChunksToStableIdentityAndProvenance()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(
                connection);

        Guid legacyId =
            Guid.Parse(
                "11111111-1111-1111-1111-111111111111");

        const string text =
            "Legacy canonical chunk.";

        await InsertChunkAsync(
            connection,
            new DocumentChunkEntity
            {
                Id = legacyId,
                DocumentId = document.Id,
                Order = 0,
                Text = text,
                ContentHash = string.Empty,
                ProcessingGeneration = 0L
            });

        var backfill =
            CreateBackfill(connection);

        // Act
        await backfill.BackfillAsync(
            TestContext.Current.CancellationToken);

        DocumentChunkEntity chunk =
            await GetSingleChunkAsync(
                connection);

        // Assert
        Assert.Equal(
            DocumentChunkIdentity.CreateLogicalId(
                document.Id,
                0),
            chunk.Id);

        Assert.NotEqual(
            legacyId,
            chunk.Id);

        Assert.Equal(
            document.Id,
            chunk.DocumentId);

        Assert.Equal(
            0,
            chunk.Order);

        Assert.Equal(
            text,
            chunk.Text);

        Assert.Equal(
            DocumentChunkIdentity.ComputeContentHash(
                text),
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
    }

    /// <summary>
    /// Verifies that all eligible legacy chunks are retained in their original
    /// document order after their identities and content hashes are backfilled.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_PreservesAllLegacyChunksAndTheirOrder()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(
                connection);

        const string firstText =
            "First legacy chunk.";

        const string secondText =
            "Second legacy chunk.";

        await InsertChunkAsync(
            connection,
            new DocumentChunkEntity
            {
                Id = Guid.NewGuid(),
                DocumentId = document.Id,
                Order = 0,
                Text = firstText,
                ContentHash = string.Empty,
                ProcessingGeneration = 0L
            });

        await InsertChunkAsync(
            connection,
            new DocumentChunkEntity
            {
                Id = Guid.NewGuid(),
                DocumentId = document.Id,
                Order = 1,
                Text = secondText,
                ContentHash = string.Empty,
                ProcessingGeneration = 0L
            });

        var backfill =
            CreateBackfill(connection);

        // Act
        await backfill.BackfillAsync(
            TestContext.Current.CancellationToken);

        List<DocumentChunkEntity> chunks =
            await GetChunksAsync(
                connection);

        // Assert
        Assert.Equal(
            2,
            chunks.Count);

        Assert.Equal(
            0,
            chunks[0].Order);

        Assert.Equal(
            firstText,
            chunks[0].Text);

        Assert.Equal(
            DocumentChunkIdentity.CreateLogicalId(
                document.Id,
                0),
            chunks[0].Id);

        Assert.Equal(
            DocumentChunkIdentity.ComputeContentHash(
                firstText),
            chunks[0].ContentHash);

        Assert.Equal(
            1,
            chunks[1].Order);

        Assert.Equal(
            secondText,
            chunks[1].Text);

        Assert.Equal(
            DocumentChunkIdentity.CreateLogicalId(
                document.Id,
                1),
            chunks[1].Id);

        Assert.Equal(
            DocumentChunkIdentity.ComputeContentHash(
                secondText),
            chunks[1].ContentHash);

        Assert.All(
            chunks,
            chunk =>
                Assert.Equal(
                    0L,
                    chunk.ProcessingGeneration));
    }

    /// <summary>
    /// Verifies that running the backfill repeatedly does not change an
    /// already canonicalized chunk.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_WhenRunAgain_IsIdempotent()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(
                connection);

        const string text =
            "Legacy canonical chunk.";

        await InsertChunkAsync(
            connection,
            new DocumentChunkEntity
            {
                Id = Guid.NewGuid(),
                DocumentId = document.Id,
                Order = 0,
                Text = text,
                ContentHash = string.Empty,
                ProcessingGeneration = 0L
            });

        var backfill =
            CreateBackfill(connection);

        await backfill.BackfillAsync(
            TestContext.Current.CancellationToken);

        DocumentChunkEntity firstChunk =
            await GetSingleChunkAsync(
                connection);

        // Act
        await backfill.BackfillAsync(
            TestContext.Current.CancellationToken);

        DocumentChunkEntity secondChunk =
            await GetSingleChunkAsync(
                connection);

        // Assert
        Assert.Equal(
            firstChunk.Id,
            secondChunk.Id);

        Assert.Equal(
            firstChunk.DocumentId,
            secondChunk.DocumentId);

        Assert.Equal(
            firstChunk.Order,
            secondChunk.Order);

        Assert.Equal(
            firstChunk.Text,
            secondChunk.Text);

        Assert.Equal(
            firstChunk.ContentHash,
            secondChunk.ContentHash);

        Assert.Equal(
            firstChunk.ProcessingGeneration,
            secondChunk.ProcessingGeneration);
    }

    /// <summary>
    /// Verifies that the backfill completes without creating rows when the
    /// document has no persisted chunks.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_WhenThereAreNoChunks_DoesNothing()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        CreateAndPersistDocument(
            connection);

        var backfill =
            CreateBackfill(connection);

        // Act
        await backfill.BackfillAsync(
            TestContext.Current.CancellationToken);

        List<DocumentChunkEntity> chunks =
            await GetChunksAsync(
                connection);

        // Assert
        Assert.Empty(
            chunks);
    }

    /// <summary>
    /// Verifies that a canonical historical generation-zero chunk
    /// remains unchanged when no legacy backfill work is required.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_WhenHistoricalGenerationZeroChunkIsCanonical_PreservesItsStoredState()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(
                connection);

        const int order = 0;

        const string text =
            "Canonical historical generation-zero chunk.";

        Guid logicalId =
            DocumentChunkIdentity.CreateLogicalId(
                document.Id,
                order);

        string contentHash =
            DocumentChunkIdentity.ComputeContentHash(
                text);

        await InsertChunkAsync(
            connection,
            new DocumentChunkEntity
            {
                Id = logicalId,
                DocumentId = document.Id,
                Order = order,
                Text = text,
                ContentHash = contentHash,
                ProcessingGeneration = 0L
            });

        var backfill =
            CreateBackfill(connection);

        // Act
        await backfill.BackfillAsync(
            TestContext.Current.CancellationToken);

        DocumentChunkEntity chunk =
            await GetSingleChunkAsync(
                connection);

        // Assert
        Assert.Equal(
            logicalId,
            chunk.Id);

        Assert.Equal(
            document.Id,
            chunk.DocumentId);

        Assert.Equal(
            order,
            chunk.Order);

        Assert.Equal(
            text,
            chunk.Text);

        Assert.Equal(
            contentHash,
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
    }

    /// <summary>
    /// Verifies that cancellation requested before the backfill starts is
    /// propagated as an operation-canceled exception.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_WhenCancelled_ThrowsOperationCanceledException()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(
                connection);

        await InsertChunkAsync(
            connection,
            new DocumentChunkEntity
            {
                Id = Guid.NewGuid(),
                DocumentId = document.Id,
                Order = 0,
                Text = "Legacy chunk.",
                ContentHash = string.Empty,
                ProcessingGeneration = 0L
            });

        var backfill =
            CreateBackfill(connection);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        // Act
        Task act() =>
            backfill.BackfillAsync(
                cancellationTokenSource.Token);

        // Assert
        await Assert.ThrowsAsync<OperationCanceledException>(
            act);
    }

    /// <summary>
    /// Verifies that a current processed chunk is not transformed and retains
    /// its identity, processing generation, and source-location provenance.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_WhenCurrentProcessedChunkExists_PreservesItsIdentityGenerationAndProvenance()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(
                connection);

        Guid chunkId =
            DocumentChunkIdentity.CreateLogicalId(
                document.Id,
                0);

        const string text =
            "Current processed chunk.";

        const long processingGeneration =
            7L;

        await InsertChunkAsync(
            connection,
            new DocumentChunkEntity
            {
                Id = chunkId,
                DocumentId = document.Id,
                Order = 0,
                Text = text,
                ContentHash =
                    DocumentChunkIdentity.ComputeContentHash(
                        text),
                ProcessingGeneration = processingGeneration,
                SourceLocationStartLine = 4,
                SourceLocationEndLine = 6
            });

        var backfill =
            CreateBackfill(connection);

        // Act
        await backfill.BackfillAsync(
            TestContext.Current.CancellationToken);

        DocumentChunkEntity chunk =
            await GetSingleChunkAsync(
                connection);

        // Assert
        Assert.Equal(
            chunkId,
            chunk.Id);

        Assert.Equal(
            document.Id,
            chunk.DocumentId);

        Assert.Equal(
            0,
            chunk.Order);

        Assert.Equal(
            text,
            chunk.Text);

        Assert.Equal(
            DocumentChunkIdentity.ComputeContentHash(
                text),
            chunk.ContentHash);

        Assert.Equal(
            processingGeneration,
            chunk.ProcessingGeneration);

        Assert.Equal(
            4,
            chunk.SourceLocationStartLine);

        Assert.Equal(
            6,
            chunk.SourceLocationEndLine);
    }

    /// <summary>
    /// Verifies that a failure during insertion rolls back the backfill
    /// transaction and that the operation succeeds when retried.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_WhenInterruptedMidBackfill_RollsBackAndCanRetry()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(
                connection);

        Guid firstLegacyId =
            Guid.Parse(
                "11111111-1111-1111-1111-111111111111");

        Guid secondLegacyId =
            Guid.Parse(
                "22222222-2222-2222-2222-222222222222");

        const string firstText =
            "First legacy chunk.";

        const string secondText =
            "Second legacy chunk.";

        await InsertChunkAsync(
            connection,
            new DocumentChunkEntity
            {
                Id = firstLegacyId,
                DocumentId = document.Id,
                Order = 0,
                Text = firstText,
                ContentHash = string.Empty,
                ProcessingGeneration = 0L
            });

        await InsertChunkAsync(
            connection,
            new DocumentChunkEntity
            {
                Id = secondLegacyId,
                DocumentId = document.Id,
                Order = 1,
                Text = secondText,
                ContentHash = string.Empty,
                ProcessingGeneration = 0L
            });

        await CreateBackfillInterruptionTriggerAsync(
            connection);

        var backfill =
            CreateBackfill(connection);

        // Act
        DbUpdateException exception =
            await Assert.ThrowsAsync<DbUpdateException>(
                () =>
                    backfill.BackfillAsync(
                        TestContext.Current.CancellationToken));

        // Assert
        Assert.IsType<SqliteException>(
            exception.InnerException);

        Assert.Contains(
            "Simulated backfill interruption",
            exception.InnerException!.Message,
            StringComparison.Ordinal);

        List<DocumentChunkEntity> afterFailure =
            await GetChunksAsync(
                connection);

        Assert.Equal(
            2,
            afterFailure.Count);

        Assert.Equal(
            firstLegacyId,
            afterFailure[0].Id);

        Assert.Equal(
            string.Empty,
            afterFailure[0].ContentHash);

        Assert.Equal(
            secondLegacyId,
            afterFailure[1].Id);

        Assert.Equal(
            string.Empty,
            afterFailure[1].ContentHash);

        await DropBackfillInterruptionTriggerAsync(
            connection);

        // Retry.
        await backfill.BackfillAsync(
            TestContext.Current.CancellationToken);

        List<DocumentChunkEntity> afterRetry =
            await GetChunksAsync(
                connection);

        Assert.Equal(
            2,
            afterRetry.Count);

        Assert.Equal(
            DocumentChunkIdentity.CreateLogicalId(
                document.Id,
                0),
            afterRetry[0].Id);

        Assert.Equal(
            DocumentChunkIdentity.ComputeContentHash(
                firstText),
            afterRetry[0].ContentHash);

        Assert.Equal(
            DocumentChunkIdentity.CreateLogicalId(
                document.Id,
                1),
            afterRetry[1].Id);

        Assert.Equal(
            DocumentChunkIdentity.ComputeContentHash(
                secondText),
            afterRetry[1].ContentHash);

        Assert.All(
            afterRetry,
            chunk =>
                Assert.Equal(
                    0L,
                    chunk.ProcessingGeneration));
    }

    /// <summary>
    /// Creates a backfill instance that uses the supplied open SQLite connection.
    /// </summary>
    /// <param name="connection">
    /// The open in-memory SQLite connection used by the test.
    /// </param>
    /// <returns>
    /// A backfill component backed by the test database context factory.
    /// </returns>
    private static DocumentChunkIdentityBackfill CreateBackfill(
        SqliteConnection connection)
    {
        return new DocumentChunkIdentityBackfill(
            new TestDbContextFactory(
                connection));
    }

    /// <summary>
    /// Creates and persists the document used by a backfill test.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used to persist the document.
    /// </param>
    /// <returns>
    /// The domain document corresponding to the persisted document row.
    /// </returns>
    private static Document CreateAndPersistDocument(
        SqliteConnection connection)
    {
        Document document =
            Document.Create(
                DocumentId,
                "document.txt",
                "Test Document",
                "hash-test",
                "document.dvault");

        using var context =
            CreateContext(connection);

        context.Documents.Add(
            new DocumentEntity
            {
                Id = document.Id,
                FileName = document.FileName,
                DisplayName = document.DisplayName,
                Sha256Hash = document.Sha256Hash,
                ImportedAt = document.ImportedAt,
                Status = (int)document.Status,
                StoredFilePath = document.StoredFilePath,
                ProcessingGeneration =
                    document.ProcessingGeneration,
                LastSuccessfulProcessingGeneration =
                    document.LastSuccessfulProcessingGeneration
            });

        context.SaveChanges();

        return document;
    }

    /// <summary>
    /// Persists a document chunk using the supplied SQLite connection.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used by the test.
    /// </param>
    /// <param name="chunk">
    /// The document chunk to persist.
    /// </param>
    /// <returns>
    /// A task representing the asynchronous insert operation.
    /// </returns>
    private static async Task InsertChunkAsync(
        SqliteConnection connection,
        DocumentChunkEntity chunk)
    {
        await using DeskVaultDbContext context =
            CreateContext(connection);

        context.DocumentChunks.Add(
            chunk);

        await context.SaveChangesAsync();
    }

    /// <summary>
    /// Retrieves the only persisted document chunk.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used by the test.
    /// </param>
    /// <returns>
    /// The single persisted document chunk.
    /// </returns>
    /// <remarks>
    /// The assertion fails when the database does not contain exactly one chunk.
    /// </remarks>
    private static async Task<DocumentChunkEntity> GetSingleChunkAsync(
        SqliteConnection connection)
    {
        List<DocumentChunkEntity> chunks =
            await GetChunksAsync(
                connection);

        return Assert.Single(
            chunks);
    }

    /// <summary>
    /// Retrieves all persisted document chunks in document order.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used by the test.
    /// </param>
    /// <returns>
    /// A task containing the persisted chunks ordered by their chunk position.
    /// </returns>
    private static async Task<List<DocumentChunkEntity>> GetChunksAsync(
        SqliteConnection connection)
    {
        await using DeskVaultDbContext context =
            CreateContext(connection);

        return await context.DocumentChunks
            .AsNoTracking()
            .OrderBy(
                chunk => chunk.Order)
            .ToListAsync();
    }

    /// <summary>
    /// Creates and initializes an open in-memory SQLite database connection.
    /// </summary>
    /// <returns>
    /// An open SQLite connection whose database schema has been created.
    /// </returns>
    private static SqliteConnection CreateConnection()
    {
        var connection =
            new SqliteConnection(
                "Data Source=:memory:");

        connection.Open();

        using var context =
            CreateContext(connection);

        context.Database.EnsureCreated();

        return connection;
    }

    /// <summary>
    /// Creates a persistence context that uses the supplied SQLite connection.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used by the context.
    /// </param>
    /// <returns>
    /// A persistence context configured for the in-memory test database.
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

    /// <summary>
    /// Supplies persistence contexts backed by the test's shared SQLite connection.
    /// </summary>
    private sealed class TestDbContextFactory
        : IDbContextFactory<DeskVaultDbContext>
    {
        /// <summary>
        /// Holds the open SQLite connection shared by contexts created for the test.
        /// </summary>
        private readonly SqliteConnection _connection;

        /// <summary>
        /// Initializes the factory with the shared in-memory SQLite connection.
        /// </summary>
        /// <param name="connection">
        /// The open SQLite connection used by created contexts.
        /// </param>
        public TestDbContextFactory(
            SqliteConnection connection)
        {
            ArgumentNullException.ThrowIfNull(connection);

            _connection = connection;
        }

        /// <summary>
        /// Creates a persistence context using the shared SQLite connection.
        /// </summary>
        /// <returns>
        /// A new persistence context.
        /// </returns>
        public DeskVaultDbContext CreateDbContext()
        {
            return CreateContext();
        }

        /// <summary>
        /// Asynchronously creates a persistence context using the shared SQLite connection.
        /// </summary>
        /// <param name="cancellationToken">
        /// The token used to cancel context creation.
        /// </param>
        /// <returns>
        /// A task containing the newly created persistence context.
        /// </returns>
        /// <exception cref="OperationCanceledException">
        /// Thrown when cancellation is requested before the context is created.
        /// </exception>
        public Task<DeskVaultDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(
                CreateContext());
        }

        /// <summary>
        /// Creates a persistence context through the test fixture's context factory.
        /// </summary>
        /// <returns>
        /// A new persistence context using the shared SQLite connection.
        /// </returns>
        private DeskVaultDbContext CreateContext()
        {
            return DocumentChunkIdentityBackfillTests
                .CreateContext(
                    _connection);
        }
    }

    /// <summary>
    /// Creates a SQLite trigger that aborts insertion of the replacement chunk at order one.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection containing the test database.
    /// </param>
    /// <returns>
    /// A task representing trigger creation.
    /// </returns>
    private static async Task CreateBackfillInterruptionTriggerAsync(
        SqliteConnection connection)
    {
        await using DeskVaultDbContext context =
            CreateContext(connection);

        await context.Database.ExecuteSqlRawAsync(
            """
        CREATE TRIGGER Test_Backfill_Interrupt
        AFTER INSERT ON DocumentChunks
        WHEN NEW."Order" = 1
        BEGIN
            SELECT RAISE(ABORT, 'Simulated backfill interruption');
        END;
        """);
    }

    /// <summary>
    /// Removes the trigger used to simulate an interrupted backfill.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection containing the test database.
    /// </param>
    /// <returns>
    /// A task representing trigger removal.
    /// </returns>
    private static async Task DropBackfillInterruptionTriggerAsync(
        SqliteConnection connection)
    {
        await using DeskVaultDbContext context =
            CreateContext(connection);

        await context.Database.ExecuteSqlRawAsync(
            """
        DROP TRIGGER Test_Backfill_Interrupt;
        """);
    }
}
