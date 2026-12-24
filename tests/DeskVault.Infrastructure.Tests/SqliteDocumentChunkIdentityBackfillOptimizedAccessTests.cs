using DeskVault.Application.Documents.Chunking;
using DeskVault.Domain.Documents;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Persistence.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies bounded database access, selective legacy transformation,
/// target-identity conflict detection, and large-set batching.
/// </summary>
/// <remarks>
/// These tests use a real in-memory SQLite database to validate actual
/// EF Core query execution, transaction behavior, SQLite function
/// registration, and bounded database operations.
/// </remarks>
public sealed class SqliteDocumentChunkIdentityBackfillOptimizedAccessTests
{
    /// <summary>
    /// Exceeds the production batch size by one record to exercise
    /// the second conflict-query and deletion batches.
    /// </summary>
    private const int LargeLegacyChunkCount = 501;

    /// <summary>
    /// Verifies that only eligible legacy records are transformed when
    /// canonical historical and current-generation chunks coexist.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_WhenLegacyAndNonlegacyChunksCoexist_TransformsOnlyEligibleLegacyChunk()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        DocumentEntity document =
            await CreateAndPersistDocumentAsync(
                connection,
                "Mixed legacy document");

        const string legacyText =
            "Legacy chunk with an incorrect logical identity.";

        const string canonicalText =
            "Already canonical historical chunk.";

        const string currentText =
            "Current processed chunk.";

        Guid legacyId =
            Guid.Parse(
                "11111111-1111-1111-1111-111111111111");

        Guid canonicalId =
            DocumentChunkIdentity.CreateLogicalId(
                document.Id,
                1);

        Guid currentId =
            Guid.Parse(
                "33333333-3333-3333-3333-333333333333");

        await InsertChunksAsync(
            connection,
            [
                new DocumentChunkEntity
                {
                    Id = legacyId,
                    DocumentId = document.Id,
                    Order = 0,
                    Text = legacyText,
                    ContentHash =
                        DocumentChunkIdentity.ComputeContentHash(
                            legacyText),
                    ProcessingGeneration = 0L
                },
                new DocumentChunkEntity
                {
                    Id = canonicalId,
                    DocumentId = document.Id,
                    Order = 1,
                    Text = canonicalText,
                    ContentHash =
                        DocumentChunkIdentity.ComputeContentHash(
                            canonicalText),
                    ProcessingGeneration = 0L
                },
                new DocumentChunkEntity
                {
                    Id = currentId,
                    DocumentId = document.Id,
                    Order = 2,
                    Text = currentText,
                    ContentHash = string.Empty,
                    ProcessingGeneration = 7L,
                    ChunkingRuleVersion = "chunking-rules-v7",
                    SourceLocationStartLine = 5,
                    SourceLocationEndLine = 8
                }
            ]);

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
            3,
            chunks.Count);

        DocumentChunkEntity transformedLegacyChunk =
            chunks[0];

        Assert.Equal(
            DocumentChunkIdentity.CreateLogicalId(
                document.Id,
                0),
            transformedLegacyChunk.Id);

        Assert.NotEqual(
            legacyId,
            transformedLegacyChunk.Id);

        Assert.Equal(
            document.Id,
            transformedLegacyChunk.DocumentId);

        Assert.Equal(
            0,
            transformedLegacyChunk.Order);

        Assert.Equal(
            legacyText,
            transformedLegacyChunk.Text);

        Assert.Equal(
            DocumentChunkIdentity.ComputeContentHash(
                legacyText),
            transformedLegacyChunk.ContentHash);

        Assert.Equal(
            0L,
            transformedLegacyChunk.ProcessingGeneration);

        DocumentChunkEntity canonicalChunk =
            chunks[1];

        Assert.Equal(
            canonicalId,
            canonicalChunk.Id);

        Assert.Equal(
            canonicalText,
            canonicalChunk.Text);

        Assert.Equal(
            0L,
            canonicalChunk.ProcessingGeneration);

        DocumentChunkEntity currentChunk =
            chunks[2];

        Assert.Equal(
            currentId,
            currentChunk.Id);

        Assert.Equal(
            currentText,
            currentChunk.Text);

        Assert.Equal(
            string.Empty,
            currentChunk.ContentHash);

        Assert.Equal(
            7L,
            currentChunk.ProcessingGeneration);

        Assert.Equal(
            "chunking-rules-v7",
            currentChunk.ChunkingRuleVersion);

        Assert.Equal(
            5,
            currentChunk.SourceLocationStartLine);

        Assert.Equal(
            8,
            currentChunk.SourceLocationEndLine);
    }

    /// <summary>
    /// Verifies that an existing nonlegacy row occupying a calculated
    /// target identity is detected before replacement and remains unchanged.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_WhenTargetIdentityConflictsWithExistingNonlegacyChunk_ThrowsAndPreservesBothRows()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        DocumentEntity legacyDocument =
            await CreateAndPersistDocumentAsync(
                connection,
                "Legacy conflict document");

        DocumentEntity existingDocument =
            await CreateAndPersistDocumentAsync(
                connection,
                "Existing conflict document");

        const int legacyOrder = 0;

        const string legacyText =
            "Legacy chunk requiring a target identity.";

        const string existingText =
            "Existing nonlegacy chunk occupying the target identity.";

        Guid legacyId =
            Guid.Parse(
                "11111111-1111-1111-1111-111111111111");

        Guid targetId =
            DocumentChunkIdentity.CreateLogicalId(
                legacyDocument.Id,
                legacyOrder);

        await InsertChunksAsync(
            connection,
            [
                new DocumentChunkEntity
                {
                    Id = targetId,
                    DocumentId = existingDocument.Id,
                    Order = 1,
                    Text = existingText,
                    ContentHash =
                        DocumentChunkIdentity.ComputeContentHash(
                            existingText),
                    ProcessingGeneration = 7L
                },
                new DocumentChunkEntity
                {
                    Id = legacyId,
                    DocumentId = legacyDocument.Id,
                    Order = legacyOrder,
                    Text = legacyText,
                    ContentHash = string.Empty,
                    ProcessingGeneration = 0L
                }
            ]);

        var backfill =
            CreateBackfill(connection);

        // Act
        InvalidOperationException exception =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () =>
                    backfill.BackfillAsync(
                        TestContext.Current.CancellationToken));

        // Assert
        Assert.Contains(
            legacyId.ToString(),
            exception.Message,
            StringComparison.Ordinal);

        Assert.Contains(
            targetId.ToString(),
            exception.Message,
            StringComparison.Ordinal);

        List<DocumentChunkEntity> chunks =
            await GetChunksAsync(
                connection);

        Assert.Equal(
            2,
            chunks.Count);

        Assert.Contains(
            chunks,
            chunk => chunk.Id == legacyId);

        DocumentChunkEntity existingChunk =
            Assert.Single(
                chunks,
                chunk => chunk.Id == targetId);

        Assert.Equal(
            existingDocument.Id,
            existingChunk.DocumentId);

        Assert.Equal(
            existingText,
            existingChunk.Text);

        Assert.Equal(
            7L,
            existingChunk.ProcessingGeneration);
    }

    /// <summary>
    /// Verifies that a canonical historical vault executes only the
    /// scalar existence query and does not retrieve chunk entities.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_WhenNoLegacyChunksExist_ExecutesOnlyScalarExistenceQuery()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        DocumentEntity document =
            await CreateAndPersistDocumentAsync(
                connection,
                "Canonical no-work document");

        const string text =
            "Canonical historical chunk for scalar query verification.";

        await InsertChunksAsync(
            connection,
            [
                new DocumentChunkEntity
                {
                    Id =
                        DocumentChunkIdentity.CreateLogicalId(
                            document.Id,
                            0),
                    DocumentId = document.Id,
                    Order = 0,
                    Text = text,
                    ContentHash =
                        DocumentChunkIdentity.ComputeContentHash(
                            text),
                    ProcessingGeneration = 0L
                }
            ]);

        // Intercept the actual provider command. A mocked DbSet would not
        // verify EF Core's generated SQL or establish that no entity query ran.
        var interceptor =
            new RecordingDbCommandInterceptor();

        var backfill =
            new DocumentChunkIdentityBackfill(
                new InterceptingTestDbContextFactory(
                    connection,
                    interceptor));

        // Act
        await backfill.BackfillAsync(
            TestContext.Current.CancellationToken);

        // Assert
        string executedCommand =
            Assert.Single(
                interceptor.CommandTexts);

        Assert.Contains(
            "EXISTS",
            executedCommand,
            StringComparison.OrdinalIgnoreCase);

        Assert.Contains(
            SqliteDocumentChunkBackfillFunctions.IsLegacyChunkFunctionName,
            executedCommand,
            StringComparison.Ordinal);

        Assert.DoesNotContain(
            "ORDER BY",
            executedCommand,
            StringComparison.OrdinalIgnoreCase);

        Assert.Equal(
            0,
            interceptor.DocumentChunkMaterializationCount);
    }

    /// <summary>
    /// Verifies that a generation-zero chunk with its correct logical identity
    /// but an incorrect content hash is detected and repaired.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_WhenLogicalIdentityIsCanonicalButContentHashIsIncorrect_RepairsContentHash()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        DocumentEntity document =
            await CreateAndPersistDocumentAsync(
                connection,
                "Incorrect content hash document");

        const string text =
            "Historical chunk with a canonical identity and incorrect content hash.";

        const string incorrectContentHash =
            "incorrect-content-hash";

        Guid logicalId =
            DocumentChunkIdentity.CreateLogicalId(
                document.Id,
                0);

        await InsertChunksAsync(
            connection,
            [
                new DocumentChunkEntity
                {
                    Id = logicalId,
                    DocumentId = document.Id,
                    Order = 0,
                    Text = text,
                    ContentHash = incorrectContentHash,
                    ProcessingGeneration = 0L
                }
            ]);

        var backfill =
            CreateBackfill(connection);

        // Act
        await backfill.BackfillAsync(
            TestContext.Current.CancellationToken);

        DocumentChunkEntity repairedChunk =
            Assert.Single(
                await GetChunksAsync(
                    connection));

        // Assert
        Assert.Equal(
            logicalId,
            repairedChunk.Id);

        Assert.Equal(
            document.Id,
            repairedChunk.DocumentId);

        Assert.Equal(
            0,
            repairedChunk.Order);

        Assert.Equal(
            text,
            repairedChunk.Text);

        Assert.Equal(
            DocumentChunkIdentity.ComputeContentHash(
                text),
            repairedChunk.ContentHash);

        Assert.NotEqual(
            incorrectContentHash,
            repairedChunk.ContentHash);

        Assert.Equal(
            0L,
            repairedChunk.ProcessingGeneration);

        Assert.Null(
            repairedChunk.ChunkingRuleVersion);

        Assert.Null(
            repairedChunk.SourceLocationStartLine);

        Assert.Null(
            repairedChunk.SourceLocationEndLine);
    }

    /// <summary>
    /// Verifies that conflict detection and legacy deletion are divided
    /// into bounded batches when the eligible set exceeds 500 records.
    /// </summary>
    /// <returns>
    /// A task representing the asynchronous test operation.
    /// </returns>
    [Fact]
    public async Task BackfillAsync_WhenMoreThan500LegacyChunksExist_BatchesConflictQueriesAndDeletion()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        DocumentEntity document =
            await CreateAndPersistDocumentAsync(
                connection,
                "Large legacy document");

        var persistedLegacyIds =
            new HashSet<Guid>();

        List<DocumentChunkEntity> legacyChunks =
            new(LargeLegacyChunkCount);

        for (int index = 0;
             index < LargeLegacyChunkCount;
             index++)
        {
            Guid targetId =
                DocumentChunkIdentity.CreateLogicalId(
                    document.Id,
                    index);

            Guid legacyId;

            do
            {
                legacyId = Guid.NewGuid();
            }
            while (
                legacyId == targetId ||
                !persistedLegacyIds.Add(legacyId));

            string text =
                $"Large-set legacy chunk {index:D4}.";

            legacyChunks.Add(
                new DocumentChunkEntity
                {
                    Id = legacyId,
                    DocumentId = document.Id,
                    Order = index,
                    Text = text,
                    ContentHash = string.Empty,
                    ProcessingGeneration = 0L
                });
        }

        await InsertChunksAsync(
            connection,
            legacyChunks);

        var interceptor =
            new RecordingDbCommandInterceptor();

        var backfill =
            new DocumentChunkIdentityBackfill(
                new InterceptingTestDbContextFactory(
                    connection,
                    interceptor));

        // Act
        await backfill.BackfillAsync(
            TestContext.Current.CancellationToken);

        // Assert
        List<DocumentChunkEntity> transformedChunks =
            await GetChunksAsync(
                connection);

        Assert.Equal(
            LargeLegacyChunkCount,
            transformedChunks.Count);

        Assert.All(
            transformedChunks,
            chunk =>
            {
                Assert.Equal(
                    DocumentChunkIdentity.CreateLogicalId(
                        chunk.DocumentId,
                        chunk.Order),
                    chunk.Id);

                Assert.Equal(
                    DocumentChunkIdentity.ComputeContentHash(
                        chunk.Text),
                    chunk.ContentHash);

                Assert.Equal(
                    0L,
                    chunk.ProcessingGeneration);
            });

        int conflictQueryCount =
            interceptor.CommandTexts.Count(
                command =>
                    command.TrimStart().StartsWith(
                        "SELECT",
                        StringComparison.OrdinalIgnoreCase)
                    && command.Contains(
                        "DocumentChunks",
                        StringComparison.OrdinalIgnoreCase)
                    && !command.Contains(
                        SqliteDocumentChunkBackfillFunctions.IsLegacyChunkFunctionName,
                        StringComparison.Ordinal));

        int deleteQueryCount =
            interceptor.CommandTexts.Count(
                command =>
                    command.TrimStart().StartsWith(
                        "DELETE",
                        StringComparison.OrdinalIgnoreCase)
                    && command.Contains(
                        "DocumentChunks",
                        StringComparison.OrdinalIgnoreCase));

        Assert.Equal(
            2,
            conflictQueryCount);

        Assert.Equal(
            2,
            deleteQueryCount);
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
    /// Creates and persists a document using the supplied SQLite connection.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used to persist the document.
    /// </param>
    /// <param name="displayName">
    /// The display name assigned to the test document.
    /// </param>
    /// <returns>
    /// The persisted document entity.
    /// </returns>
    private static async Task<DocumentEntity> CreateAndPersistDocumentAsync(
        SqliteConnection connection,
        string displayName)
    {
        DocumentEntity document =
            CreateDocumentEntity(
                displayName);

        await using DeskVaultDbContext context =
            CreateContext(connection);

        context.Documents.Add(
            document);

        await context.SaveChangesAsync(
            TestContext.Current.CancellationToken);

        return document;
    }

    /// <summary>
    /// Creates a valid document persistence entity with deterministic
    /// processing metadata and a unique document identity.
    /// </summary>
    /// <param name="displayName">
    /// The display name assigned to the document.
    /// </param>
    /// <returns>
    /// A document entity ready to be persisted.
    /// </returns>
    private static DocumentEntity CreateDocumentEntity(
        string displayName)
    {
        Guid documentId =
            Guid.NewGuid();

        return new DocumentEntity
        {
            Id = documentId,
            FileName = $"{documentId:N}.txt",
            DisplayName = displayName,
            Sha256Hash =
                $"{Guid.NewGuid():N}{Guid.NewGuid():N}",
            ImportedAt = DateTime.UnixEpoch,
            Status = (int)DocumentStatus.Available,
            LifecycleState = (int)DocumentLifecycleState.Active,
            ProcessingState = (int)DocumentProcessingState.Succeeded,
            StoredFilePath = $"{documentId:N}.dvault",
            ProcessingGeneration = 0L,
            LastSuccessfulProcessingGeneration = 0L,
            LastSuccessfulProcessingRuleVersion = null
        };
    }

    /// <summary>
    /// Inserts a collection of document chunks using a single persistence context.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used by the test.
    /// </param>
    /// <param name="chunks">
    /// The document chunks to persist.
    /// </param>
    /// <returns>
    /// A task representing the asynchronous insertion operation.
    /// </returns>
    private static async Task InsertChunksAsync(
        SqliteConnection connection,
        IReadOnlyCollection<DocumentChunkEntity> chunks)
    {
        await using DeskVaultDbContext context =
            CreateContext(connection);

        context.DocumentChunks.AddRange(
            chunks);

        await context.SaveChangesAsync(
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Retrieves all persisted document chunks ordered by their source
    /// document identity and chunk position.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used by the test.
    /// </param>
    /// <returns>
    /// A task containing the persisted chunks in deterministic order.
    /// </returns>
    private static async Task<List<DocumentChunkEntity>> GetChunksAsync(
        SqliteConnection connection)
    {
        await using DeskVaultDbContext context =
            CreateContext(connection);

        return await context.DocumentChunks
            .AsNoTracking()
            .OrderBy(chunk => chunk.DocumentId)
            .ThenBy(chunk => chunk.Order)
            .ToListAsync(
                TestContext.Current.CancellationToken);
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
    /// Creates a DeskVault persistence context using the supplied SQLite
    /// connection and optional database command interceptor.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used by the context.
    /// </param>
    /// <param name="interceptor">
    /// An optional interceptor used to observe database command execution.
    /// </param>
    /// <returns>
    /// A configured DeskVault database context.
    /// </returns>
    private static DeskVaultDbContext CreateContext(
        SqliteConnection connection,
        DbCommandInterceptor? interceptor = null)
    {
        DbContextOptionsBuilder<DeskVaultDbContext> optionsBuilder =
            new DbContextOptionsBuilder<DeskVaultDbContext>()
                .UseSqlite(connection);

        if (interceptor is not null)
        {
            optionsBuilder.AddInterceptors(
                interceptor);
        }

        return new DeskVaultDbContext(
            optionsBuilder.Options);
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
            return CreateContext(
                _connection);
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
        /// Thrown when cancellation is requested before context creation.
        /// </exception>
        public Task<DeskVaultDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(
                CreateDbContext());
        }
    }

    /// <summary>
    /// Supplies persistence contexts configured with a database command interceptor.
    /// </summary>
    private sealed class InterceptingTestDbContextFactory
        : IDbContextFactory<DeskVaultDbContext>
    {
        /// <summary>
        /// Holds the open SQLite connection shared by contexts created for the test.
        /// </summary>
        private readonly SqliteConnection _connection;

        /// <summary>
        /// Observes database commands executed by contexts created by this factory.
        /// </summary>
        private readonly DbCommandInterceptor _interceptor;

        /// <summary>
        /// Initializes the factory with the shared connection and command interceptor.
        /// </summary>
        /// <param name="connection">
        /// The open SQLite connection used by created contexts.
        /// </param>
        /// <param name="interceptor">
        /// The interceptor registered with every created context.
        /// </param>
        public InterceptingTestDbContextFactory(
            SqliteConnection connection,
            DbCommandInterceptor interceptor)
        {
            ArgumentNullException.ThrowIfNull(connection);
            ArgumentNullException.ThrowIfNull(interceptor);

            _connection = connection;
            _interceptor = interceptor;
        }

        /// <summary>
        /// Creates an intercepted persistence context using the shared SQLite connection.
        /// </summary>
        /// <returns>
        /// A new persistence context configured with the command interceptor.
        /// </returns>
        public DeskVaultDbContext CreateDbContext()
        {
            return CreateContext(
                _connection,
                _interceptor);
        }

        /// <summary>
        /// Asynchronously creates an intercepted persistence context.
        /// </summary>
        /// <param name="cancellationToken">
        /// The token used to cancel context creation.
        /// </param>
        /// <returns>
        /// A task containing the newly created persistence context.
        /// </returns>
        /// <exception cref="OperationCanceledException">
        /// Thrown when cancellation is requested before context creation.
        /// </exception>
        public Task<DeskVaultDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(
                CreateDbContext());
        }
    }

    /// <summary>
    /// Records SQLite database command text for assertions about
    /// the number and shape of executed database operations.
    /// </summary>
    private sealed class RecordingDbCommandInterceptor
        : DbCommandInterceptor, IMaterializationInterceptor
    {
        /// <summary>
        /// Stores the SQL command text in the order commands are executed.
        /// </summary>
        private readonly List<string> _commandTexts = [];

        /// <summary>
        /// Tracks the number of initialized document chunk entities.
        /// </summary>
        private int _documentChunkMaterializationCount;

        /// <summary>
        /// Gets the SQL command text recorded by the interceptor.
        /// </summary>
        public IReadOnlyList<string> CommandTexts =>
            _commandTexts;

        /// <summary>
        /// Gets the number of document chunk entities initialized by EF Core.
        /// </summary>
        public int DocumentChunkMaterializationCount =>
            Volatile.Read(
                ref _documentChunkMaterializationCount);

        /// <summary>
        /// Records each initialized document chunk entity materialized by EF Core.
        /// </summary>
        /// <param name="materializationData">
        /// Metadata describing the entity being initialized.
        /// </param>
        /// <param name="entity">
        /// The initialized entity instance.
        /// </param>
        /// <returns>
        /// The unchanged initialized entity instance.
        /// </returns>
        public object InitializedInstance(
            MaterializationInterceptionData materializationData,
            object entity)
        {
            if (materializationData.EntityType.ClrType ==
                typeof(DocumentChunkEntity))
            {
                Interlocked.Increment(
                    ref _documentChunkMaterializationCount);
            }

            return entity;
        }

        /// <summary>
        /// Records a database command executed through a reader operation.
        /// </summary>
        /// <param name="command">
        /// The database command being executed.
        /// </param>
        /// <param name="eventData">
        /// Diagnostic information associated with the command execution.
        /// </param>
        /// <param name="result">
        /// The interception result supplied by the EF Core pipeline.
        /// </param>
        /// <param name="cancellationToken">
        /// The token used to cancel command execution.
        /// </param>
        /// <returns>
        /// The unchanged interception result.
        /// </returns>
        public override ValueTask<InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            _commandTexts.Add(
                command.CommandText);

            return ValueTask.FromResult(
                result);
        }

        /// <summary>
        /// Records a database command executed through a scalar operation.
        /// </summary>
        /// <param name="command">
        /// The database command being executed.
        /// </param>
        /// <param name="eventData">
        /// Diagnostic information associated with the command execution.
        /// </param>
        /// <param name="result">
        /// The interception result supplied by the EF Core pipeline.
        /// </param>
        /// <param name="cancellationToken">
        /// The token used to cancel command execution.
        /// </param>
        /// <returns>
        /// The unchanged interception result.
        /// </returns>
        public override ValueTask<InterceptionResult<object>>
            ScalarExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<object> result,
                CancellationToken cancellationToken = default)
        {
            _commandTexts.Add(
                command.CommandText);

            return ValueTask.FromResult(
                result);
        }

        /// <summary>
        /// Records a database command executed through a non-query operation.
        /// </summary>
        /// <param name="command">
        /// The database command being executed.
        /// </param>
        /// <param name="eventData">
        /// Diagnostic information associated with the command execution.
        /// </param>
        /// <param name="result">
        /// The interception result supplied by the EF Core pipeline.
        /// </param>
        /// <param name="cancellationToken">
        /// The token used to cancel command execution.
        /// </param>
        /// <returns>
        /// The unchanged interception result.
        /// </returns>
        public override ValueTask<InterceptionResult<int>>
            NonQueryExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<int> result,
                CancellationToken cancellationToken = default)
        {
            _commandTexts.Add(
                command.CommandText);

            return ValueTask.FromResult(
                result);
        }
    }
}
