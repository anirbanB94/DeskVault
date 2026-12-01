using DeskVault.Application.Documents.Chunking;
using DeskVault.Application.Documents.Exceptions;
using DeskVault.Application.Documents.Processing;
using DeskVault.Domain.Documents;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Persistence.Entities;
using DeskVault.Infrastructure.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskVault.Infrastructure.Tests;

public sealed class SqliteDocumentProcessingStoreTests
{
    [Fact]
    public async Task AcquireProcessingGenerationAsync_WhenDocumentExists_ReturnsFirstGeneration()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long generation =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        Assert.Equal(
            1L,
            generation);

        long persistedGeneration =
            await GetProcessingGenerationAsync(
                connection,
                document.Id);

        Assert.Equal(
            1L,
            persistedGeneration);
    }

    [Fact]
    public async Task AcquireProcessingGenerationAsync_WhenCalledAgain_ReturnsNextGeneration()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long firstGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        long secondGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        Assert.Equal(
            1L,
            firstGeneration);

        Assert.Equal(
            2L,
            secondGeneration);

        long persistedGeneration =
            await GetProcessingGenerationAsync(
                connection,
                document.Id);

        Assert.Equal(
            2L,
            persistedGeneration);
    }

    [Fact]
    public async Task AcquireProcessingGenerationAsync_WhenDocumentDoesNotExist_ThrowsInvalidOperationException()
    {
        await using SqliteConnection connection =
            CreateConnection();

        var store =
            CreateStore(connection);

        Guid documentId =
            Guid.NewGuid();

        InvalidOperationException exception =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () =>
                    store.AcquireProcessingGenerationAsync(documentId, TestContext.Current.CancellationToken));

        Assert.Contains(
            documentId.ToString(),
            exception.Message);
    }

    [Fact]
    public async Task AcquireProcessingGenerationAsync_WhenCancellationRequested_ThrowsOperationCanceledException()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () =>
                store.AcquireProcessingGenerationAsync(
                    document.Id,
                    cancellationTokenSource.Token));

        long persistedGeneration =
            await GetProcessingGenerationAsync(
                connection,
                document.Id);

        Assert.Equal(
            0L,
            persistedGeneration);
    }

    [Fact]
    public async Task AcquireProcessingGenerationAsync_WhenCalledConcurrently_ReturnsUniqueSequentialGenerations()
    {
        string databaseName =
            $"DeskVaultProcessingGeneration-{Guid.NewGuid():N}";

        await using SqliteConnection setupConnection =
            CreateSharedMemoryConnection(
                databaseName);

        CreateDatabase(
            setupConnection);

        Document document =
            CreateAndPersistDocument(
                setupConnection);

        await using SqliteConnection firstConnection =
            CreateSharedMemoryConnection(
                databaseName);

        await using SqliteConnection secondConnection =
            CreateSharedMemoryConnection(
                databaseName);

        var firstStore =
            CreateStore(firstConnection);

        var secondStore =
            CreateStore(secondConnection);

        Task<long> firstTask =
            firstStore.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        Task<long> secondTask =
            secondStore.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        long[] generations =
            await Task.WhenAll(
                firstTask,
                secondTask);

        Assert.Equal(
            2,
            generations.Length);

        Assert.Contains(
            1L,
            generations);

        Assert.Contains(
            2L,
            generations);

        long persistedGeneration =
            await GetProcessingGenerationAsync(
                setupConnection,
                document.Id);

        Assert.Equal(
            2L,
            persistedGeneration);
    }

    [Fact]
    public async Task PublishProcessingStateAsync_WhenGenerationIsCurrent_PersistsState()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long generation =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishProcessingStateAsync(document.Id, generation, DocumentProcessingState.Processing, TestContext.Current.CancellationToken);

        DocumentStatus persistedStatus =
            await GetDocumentStatusAsync(
                connection,
                document.Id);

        DocumentProcessingState persistedProcessingState =
            await GetDocumentProcessingStateAsync(
                connection,
                document.Id);

        Assert.Equal(
            DocumentProcessingState.Processing,
            persistedProcessingState);

        Assert.Equal(
            DocumentStatus.Processing,
            persistedStatus);
    }

    [Fact]
    public async Task PublishProcessingStateAsync_WhenGenerationIsStale_ThrowsAndPreservesExistingState()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long firstGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishProcessingStateAsync(document.Id, firstGeneration, DocumentProcessingState.Processing, TestContext.Current.CancellationToken);

        long secondGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        Assert.Equal(
            2L,
            secondGeneration);

        await store.PublishProcessingStateAsync(document.Id, secondGeneration, DocumentProcessingState.Processing, TestContext.Current.CancellationToken);

        DocumentStaleProcessingGenerationException exception =
            await Assert.ThrowsAsync<DocumentStaleProcessingGenerationException>(
                () =>
                    store.PublishProcessingStateAsync(document.Id, firstGeneration, DocumentProcessingState.Failed, TestContext.Current.CancellationToken));

        Assert.Equal(
            document.Id,
            exception.DocumentId);

        Assert.Equal(
            firstGeneration,
            exception.ProcessingGeneration);

        Assert.Equal(
            secondGeneration,
            exception.CurrentGeneration);

        DocumentStatus persistedStatus =
            await GetDocumentStatusAsync(
                connection,
                document.Id);

        DocumentProcessingState persistedProcessingState =
            await GetDocumentProcessingStateAsync(
                connection,
                document.Id);

        Assert.Equal(
            DocumentProcessingState.Processing,
            persistedProcessingState);

        Assert.Equal(
            DocumentStatus.Processing,
            persistedStatus);
    }

    [Fact]
    public async Task PublishProcessingStateAsync_WhenDocumentDoesNotExist_ThrowsInvalidOperationException()
    {
        await using SqliteConnection connection =
            CreateConnection();

        var store =
            CreateStore(connection);

        Guid documentId =
            Guid.NewGuid();

        InvalidOperationException exception =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () =>
                    store.PublishProcessingStateAsync(documentId, 1L, DocumentProcessingState.Processing, TestContext.Current.CancellationToken));

        Assert.Contains(
            documentId.ToString(),
            exception.Message);
    }

    [Fact]
    public async Task PublishProcessingStateAsync_WhenCancellationRequested_DoesNotChangeState()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long generation =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () =>
                store.PublishProcessingStateAsync(
                    document.Id,
                    generation,
                    DocumentProcessingState.Processing,
                    cancellationTokenSource.Token));

        DocumentStatus persistedStatus =
            await GetDocumentStatusAsync(
                connection,
                document.Id);

        Assert.Equal(
            DocumentStatus.Imported,
            persistedStatus);
    }

    [Fact]
    public async Task PublishProcessingStateAsync_WhenKnowledgeAlreadyExists_PreservesKnowledgeAvailability()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        await using (DeskVaultDbContext setupContext =
            CreateContext(connection))
        {
            setupContext.DocumentKnowledgeAvailabilities.Add(
                new DocumentKnowledgeAvailabilityEntity
                {
                    DocumentId = document.Id,
                    Representation =
                        (int)DocumentKnowledgeRepresentationKind.KeywordSearch,
                    State =
                        (int)DocumentKnowledgeAvailabilityState.Available,
                    LastAvailableProcessingGeneration = 0L
                });

            await setupContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var store =
            CreateStore(connection);

        long processingGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishProcessingStateAsync(document.Id, processingGeneration, DocumentProcessingState.Processing, TestContext.Current.CancellationToken);

        DocumentKnowledgeAvailabilityEntity? availability =
            await GetKnowledgeAvailabilityAsync(
                connection,
                document.Id);

        Assert.NotNull(
            availability);

        Assert.Equal(
            DocumentKnowledgeAvailabilityState.Available,
            (DocumentKnowledgeAvailabilityState)
                availability!.State);

        Assert.Equal(
            0L,
            availability.LastAvailableProcessingGeneration);
    }

    [Fact]
    public async Task PublishProcessingStateAsync_WhenProcessingFails_PreservesExistingKeywordSearchAvailability()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long firstGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishSuccessfulProcessingAsync(document.Id, firstGeneration, new DocumentProcessingRuleVersion(
                "processing-v1"), [
                new DocumentChunk(
                0,
                "Established searchable content.",
                ChunkingRuleVersion:
                    new DocumentChunkingRuleVersion(
                        "chunking-v1"))
            ], TestContext.Current.CancellationToken);

        long secondGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishProcessingStateAsync(document.Id, secondGeneration, DocumentProcessingState.Failed, TestContext.Current.CancellationToken);

        DocumentKnowledgeAvailabilityEntity? availability =
            await GetKnowledgeAvailabilityAsync(
                connection,
                document.Id);

        Assert.NotNull(
            availability);

        Assert.Equal(
            DocumentKnowledgeAvailabilityState.Available,
            (DocumentKnowledgeAvailabilityState)
                availability!.State);

        Assert.Equal(
            firstGeneration,
            availability.LastAvailableProcessingGeneration);

        DocumentProcessingState processingState =
            await GetDocumentProcessingStateAsync(
                connection,
                document.Id);

        Assert.Equal(
            DocumentProcessingState.Failed,
            processingState);

        long lastSuccessfulProcessingGeneration =
            await GetLastSuccessfulProcessingGenerationAsync(
                connection,
                document.Id);

        Assert.Equal(
            firstGeneration,
            lastSuccessfulProcessingGeneration);
    }

    [Fact]
    public async Task PublishSuccessfulProcessingAsync_WhenGenerationIsCurrent_PublishesAvailableAndRecordsSuccessfulGeneration()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long generation =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        DocumentProcessingRuleVersion processingRuleVersion =
            new("processing-v1");

        DocumentChunkingRuleVersion chunkingRuleVersion =
            new("chunking-v1");

        IReadOnlyList<DocumentChunk> chunks =
        [
            new DocumentChunk(
                0,
                "Successful processing result.",
                ChunkingRuleVersion: chunkingRuleVersion)
        ];

        await store.PublishSuccessfulProcessingAsync(document.Id, generation, processingRuleVersion, chunks, TestContext.Current.CancellationToken);

        DocumentStatus persistedStatus =
            await GetDocumentStatusAsync(
                connection,
                document.Id);

        long persistedSuccessfulGeneration =
            await GetLastSuccessfulProcessingGenerationAsync(
                connection,
                document.Id);

        string? persistedProcessingRuleVersion =
            await GetLastSuccessfulProcessingRuleVersionAsync(
                connection,
                document.Id);

        List<DocumentChunkEntity> persistedChunks =
            await GetChunksAsync(connection);

        DocumentChunkEntity chunk =
            Assert.Single(
                persistedChunks);

        Assert.Equal(
            DocumentStatus.Available,
            persistedStatus);

        Assert.Equal(
            generation,
            persistedSuccessfulGeneration);

        Assert.Equal(
            processingRuleVersion.Value,
            persistedProcessingRuleVersion);

        Assert.Equal(
            document.Id,
            chunk.DocumentId);

        Assert.Equal(
            0,
            chunk.Order);

        Assert.Equal(
            "Successful processing result.",
            chunk.Text);

        Assert.Equal(
            generation,
            chunk.ProcessingGeneration);

        Assert.Equal(
            chunkingRuleVersion.Value,
            chunk.ChunkingRuleVersion);
    }

    [Fact]
    public async Task PublishSuccessfulProcessingAsync_WhenGenerationIsStale_ThrowsAndPreservesExistingSuccessfulGeneration()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        DocumentProcessingRuleVersion processingRuleVersion =
            new("processing-v1");

        DocumentChunkingRuleVersion chunkingRuleVersion =
            new("chunking-v1");

        long firstGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishSuccessfulProcessingAsync(document.Id, firstGeneration, processingRuleVersion, [
                new DocumentChunk(
                    0,
                    "FIRST SUCCESSFUL RESULT.",
                    ChunkingRuleVersion: chunkingRuleVersion)
            ], TestContext.Current.CancellationToken);

        long secondGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        Assert.Equal(
            2L,
            secondGeneration);

        DocumentStaleProcessingGenerationException exception =
            await Assert.ThrowsAsync<DocumentStaleProcessingGenerationException>(
                () =>
                    store.PublishSuccessfulProcessingAsync(document.Id, firstGeneration, processingRuleVersion, [
                            new DocumentChunk(
                                0,
                                "STALE RESULT.",
                                ChunkingRuleVersion: chunkingRuleVersion)
                        ], TestContext.Current.CancellationToken));

        Assert.Equal(
            document.Id,
            exception.DocumentId);

        Assert.Equal(
            firstGeneration,
            exception.ProcessingGeneration);

        Assert.Equal(
            secondGeneration,
            exception.CurrentGeneration);

        DocumentStatus persistedStatus =
            await GetDocumentStatusAsync(
                connection,
                document.Id);

        long persistedSuccessfulGeneration =
            await GetLastSuccessfulProcessingGenerationAsync(
                connection,
                document.Id);

        string? persistedProcessingRuleVersion =
            await GetLastSuccessfulProcessingRuleVersionAsync(
                connection,
                document.Id);

        List<DocumentChunkEntity> persistedChunks =
            await GetChunksAsync(connection);

        DocumentChunkEntity chunk =
            Assert.Single(
                persistedChunks);

        Assert.Equal(
            DocumentStatus.Available,
            persistedStatus);

        Assert.Equal(
            firstGeneration,
            persistedSuccessfulGeneration);

        Assert.Equal(
            processingRuleVersion.Value,
            persistedProcessingRuleVersion);

        Assert.Equal(
            "FIRST SUCCESSFUL RESULT.",
            chunk.Text);

        Assert.Equal(
            firstGeneration,
            chunk.ProcessingGeneration);

        Assert.Equal(
            chunkingRuleVersion.Value,
            chunk.ChunkingRuleVersion);
    }

    [Fact]
    public async Task PublishSuccessfulProcessingAsync_PersistsSucceededProcessingStateAndKeywordSearchAvailability()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long processingGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishProcessingStateAsync(document.Id, processingGeneration, DocumentProcessingState.Processing, TestContext.Current.CancellationToken);

        await store.PublishSuccessfulProcessingAsync(document.Id, processingGeneration, new DocumentProcessingRuleVersion(
                "processing-v1"), [
                new DocumentChunk(
                    0,
                    "Successful processing result.")
            ], TestContext.Current.CancellationToken);

        DocumentProcessingState persistedProcessingState =
            await GetDocumentProcessingStateAsync(
                connection,
                document.Id);

        Assert.Equal(
            DocumentProcessingState.Succeeded,
            persistedProcessingState);

        DocumentStatus persistedStatus =
            await GetDocumentStatusAsync(
                connection,
                document.Id);

        Assert.Equal(
            DocumentStatus.Available,
            persistedStatus);

        long persistedSuccessfulGeneration =
            await GetLastSuccessfulProcessingGenerationAsync(
                connection,
                document.Id);

        Assert.Equal(
            processingGeneration,
            persistedSuccessfulGeneration);

        DocumentKnowledgeAvailabilityEntity? availability =
            await GetKnowledgeAvailabilityAsync(
                connection,
                document.Id);

        Assert.NotNull(
            availability);

        Assert.Equal(
            (int)DocumentKnowledgeRepresentationKind.KeywordSearch,
            availability!.Representation);

        Assert.Equal(
            DocumentKnowledgeAvailabilityState.Available,
            (DocumentKnowledgeAvailabilityState)
                availability.State);

        Assert.Equal(
            processingGeneration,
            availability.LastAvailableProcessingGeneration);
    }

    [Fact]
    public async Task PublishSuccessfulProcessingAsync_WhenKeywordSearchAvailabilityAlreadyExists_ReplacesItWithSuccessfulGeneration()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        await using (DeskVaultDbContext setupContext =
            CreateContext(connection))
        {
            setupContext.DocumentKnowledgeAvailabilities.Add(
                new DocumentKnowledgeAvailabilityEntity
                {
                    DocumentId = document.Id,
                    Representation =
                        (int)DocumentKnowledgeRepresentationKind.KeywordSearch,
                    State =
                        (int)DocumentKnowledgeAvailabilityState.Stale,
                    LastAvailableProcessingGeneration = 0L
                });

            await setupContext.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        var store =
            CreateStore(connection);

        long processingGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishSuccessfulProcessingAsync(document.Id, processingGeneration, new DocumentProcessingRuleVersion(
                "processing-v1"), [
                new DocumentChunk(
                    0,
                    "Successful processing result.")
            ], TestContext.Current.CancellationToken);

        DocumentKnowledgeAvailabilityEntity? availability =
            await GetKnowledgeAvailabilityAsync(
                connection,
                document.Id);

        Assert.NotNull(
            availability);

        Assert.Equal(
            DocumentKnowledgeAvailabilityState.Available,
            (DocumentKnowledgeAvailabilityState)
                availability!.State);

        Assert.Equal(
            processingGeneration,
            availability.LastAvailableProcessingGeneration);
    }

    [Fact]
    public async Task PublishSuccessfulProcessingAsync_WhenCancellationRequested_DoesNotChangeStateOrSuccessfulGeneration()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long generation =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        DocumentProcessingRuleVersion processingRuleVersion =
            new("processing-v1");

        DocumentChunkingRuleVersion chunkingRuleVersion =
            new("chunking-v1");

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () =>
                store.PublishSuccessfulProcessingAsync(
                    document.Id,
                    generation,
                    processingRuleVersion,
                    [
                        new DocumentChunk(
                            0,
                            "Cancelled candidate.",
                            ChunkingRuleVersion: chunkingRuleVersion)
                    ],
                    cancellationTokenSource.Token));

        DocumentStatus persistedStatus =
            await GetDocumentStatusAsync(
                connection,
                document.Id);

        long persistedSuccessfulGeneration =
            await GetLastSuccessfulProcessingGenerationAsync(
                connection,
                document.Id);

        string? persistedProcessingRuleVersion =
            await GetLastSuccessfulProcessingRuleVersionAsync(
                connection,
                document.Id);

        List<DocumentChunkEntity> persistedChunks =
            await GetChunksAsync(connection);

        Assert.Equal(
            DocumentStatus.Imported,
            persistedStatus);

        Assert.Equal(
            0L,
            persistedSuccessfulGeneration);

        Assert.Null(
            persistedProcessingRuleVersion);

        Assert.Empty(
            persistedChunks);
    }

    [Fact]
    public async Task RecoverCancelledProcessingAsync_WhenNoSuccessfulProcessingExists_RestoresImported()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long generation =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishProcessingStateAsync(document.Id, generation, DocumentProcessingState.Processing, TestContext.Current.CancellationToken);

        await store.RecoverCancelledProcessingAsync(
            document.Id,
            generation,
            CancellationToken.None);

        DocumentStatus persistedStatus =
            await GetDocumentStatusAsync(
                connection,
                document.Id);

        long persistedSuccessfulGeneration =
            await GetLastSuccessfulProcessingGenerationAsync(
                connection,
                document.Id);

        Assert.Equal(
            DocumentStatus.Imported,
            persistedStatus);

        Assert.Equal(
            0L,
            persistedSuccessfulGeneration);
    }

    [Fact]
    public async Task RecoverCancelledProcessingAsync_WhenSuccessfulProcessingExists_RestoresAvailableAndPreservesSuccessfulGeneration()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        DocumentProcessingRuleVersion processingRuleVersion =
            new("processing-v1");

        DocumentChunkingRuleVersion chunkingRuleVersion =
            new("chunking-v1");

        long firstGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishSuccessfulProcessingAsync(document.Id, firstGeneration, processingRuleVersion, [
                new DocumentChunk(
                    0,
                    "PREVIOUS SUCCESSFUL RESULT.",
                    ChunkingRuleVersion: chunkingRuleVersion)
            ], TestContext.Current.CancellationToken);

        long secondGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishProcessingStateAsync(document.Id, secondGeneration, DocumentProcessingState.Processing, TestContext.Current.CancellationToken);

        await store.RecoverCancelledProcessingAsync(
            document.Id,
            secondGeneration,
            CancellationToken.None);

        DocumentStatus persistedStatus =
            await GetDocumentStatusAsync(
                connection,
                document.Id);

        long persistedGeneration =
            await GetProcessingGenerationAsync(
                connection,
                document.Id);

        long persistedSuccessfulGeneration =
            await GetLastSuccessfulProcessingGenerationAsync(
                connection,
                document.Id);

        string? persistedProcessingRuleVersion =
            await GetLastSuccessfulProcessingRuleVersionAsync(
                connection,
                document.Id);

        List<DocumentChunkEntity> persistedChunks =
            await GetChunksAsync(connection);

        DocumentChunkEntity chunk =
            Assert.Single(
                persistedChunks);

        Assert.Equal(
            DocumentStatus.Available,
            persistedStatus);

        Assert.Equal(
            secondGeneration,
            persistedGeneration);

        Assert.Equal(
            firstGeneration,
            persistedSuccessfulGeneration);

        Assert.Equal(
            processingRuleVersion.Value,
            persistedProcessingRuleVersion);

        Assert.Equal(
            "PREVIOUS SUCCESSFUL RESULT.",
            chunk.Text);

        Assert.Equal(
            firstGeneration,
            chunk.ProcessingGeneration);

        Assert.Equal(
            chunkingRuleVersion.Value,
            chunk.ChunkingRuleVersion);
    }

    [Fact]
    public async Task RecoverCancelledProcessingAsync_WhenGenerationIsStale_ThrowsAndPreservesCurrentState()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long firstGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishProcessingStateAsync(document.Id, firstGeneration, DocumentProcessingState.Processing, TestContext.Current.CancellationToken);

        long secondGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishProcessingStateAsync(document.Id, secondGeneration, DocumentProcessingState.Processing, TestContext.Current.CancellationToken);

        DocumentStaleProcessingGenerationException exception =
            await Assert.ThrowsAsync<DocumentStaleProcessingGenerationException>(
                () =>
                    store.RecoverCancelledProcessingAsync(
                        document.Id,
                        firstGeneration,
                        CancellationToken.None));

        Assert.Equal(
            document.Id,
            exception.DocumentId);

        Assert.Equal(
            firstGeneration,
            exception.ProcessingGeneration);

        Assert.Equal(
            secondGeneration,
            exception.CurrentGeneration);

        DocumentStatus persistedStatus =
            await GetDocumentStatusAsync(
                connection,
                document.Id);

        long persistedGeneration =
            await GetProcessingGenerationAsync(
                connection,
                document.Id);

        Assert.Equal(
            DocumentStatus.Processing,
            persistedStatus);

        Assert.Equal(
            secondGeneration,
            persistedGeneration);
    }

    [Fact]
    public async Task RecoverCancelledProcessingAsync_WhenCancellationRequested_DoesNotChangeState()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long generation =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishProcessingStateAsync(document.Id, generation, DocumentProcessingState.Processing, TestContext.Current.CancellationToken);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () =>
                store.RecoverCancelledProcessingAsync(
                    document.Id,
                    generation,
                    cancellationTokenSource.Token));

        DocumentStatus persistedStatus =
            await GetDocumentStatusAsync(
                connection,
                document.Id);

        long persistedSuccessfulGeneration =
            await GetLastSuccessfulProcessingGenerationAsync(
                connection,
                document.Id);

        Assert.Equal(
            DocumentStatus.Processing,
            persistedStatus);

        Assert.Equal(
            0L,
            persistedSuccessfulGeneration);
    }

    [Fact]
    public async Task RecoverCancelledProcessingAsync_PersistsCancelledProcessingStateAndPreservesSuccessfulLineage()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        long processingGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.PublishProcessingStateAsync(document.Id, processingGeneration, DocumentProcessingState.Processing, TestContext.Current.CancellationToken);

        await store.RecoverCancelledProcessingAsync(document.Id, processingGeneration, TestContext.Current.CancellationToken);

        DocumentProcessingState persistedProcessingState =
            await GetDocumentProcessingStateAsync(
                connection,
                document.Id);

        Assert.Equal(
            DocumentProcessingState.Cancelled,
            persistedProcessingState);

        long persistedSuccessfulGeneration =
            await GetLastSuccessfulProcessingGenerationAsync(
                connection,
                document.Id);

        Assert.Equal(
            0L,
            persistedSuccessfulGeneration);

        DocumentStatus persistedStatus =
            await GetDocumentStatusAsync(
                connection,
                document.Id);

        Assert.Equal(
            DocumentStatus.Imported,
            persistedStatus);
    }

    [Fact]
    public async Task ReplaceChunksAsync_PersistsChunks()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        await store.ReplaceChunksAsync(document.Id, document.ProcessingGeneration, [
                new DocumentChunk(
                    0,
                    "First chunk."),

                new DocumentChunk(
                    1,
                    "Second chunk.")
            ], TestContext.Current.CancellationToken);

        List<DocumentChunkEntity> chunks =
            await GetChunksAsync(connection);

        Assert.Equal(
            2,
            chunks.Count);

        Assert.Equal(
            document.Id,
            chunks[0].DocumentId);

        Assert.Equal(
            0,
            chunks[0].Order);

        Assert.Equal(
            "First chunk.",
            chunks[0].Text);

        Assert.Equal(
            document.Id,
            chunks[1].DocumentId);

        Assert.Equal(
            1,
            chunks[1].Order);

        Assert.Equal(
            "Second chunk.",
            chunks[1].Text);
    }

    [Fact]
    public async Task ReplaceChunksAsync_WhenGenerationIsStale_ThrowsAndPreservesExistingChunks()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        await store.ReplaceChunksAsync(document.Id, 1L, [
                new DocumentChunk(
                    0,
                    "CURRENT RESULT")
            ], TestContext.Current.CancellationToken);

        long newerGeneration =
            await store.AcquireProcessingGenerationAsync(document.Id, TestContext.Current.CancellationToken);

        Assert.Equal(
            2L,
            newerGeneration);

        await Assert.ThrowsAsync<DocumentStaleProcessingGenerationException>(
            () =>
                store.ReplaceChunksAsync(document.Id, 1L, [
                        new DocumentChunk(
                            0,
                            "STALE RESULT")
                    ], TestContext.Current.CancellationToken));

        List<DocumentChunkEntity> chunks =
            await GetChunksAsync(connection);

        DocumentChunkEntity chunk =
            Assert.Single(chunks);

        Assert.Equal(
            "CURRENT RESULT",
            chunk.Text);
    }

    [Fact]
    public async Task ReplaceChunksAsync_WhenCalledAgain_ReplacesPreviousChunks()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        await store.ReplaceChunksAsync(document.Id, document.ProcessingGeneration, [
                new DocumentChunk(
                    0,
                    "Old first chunk."),

                new DocumentChunk(
                    1,
                    "Old second chunk.")
            ], TestContext.Current.CancellationToken);

        await store.ReplaceChunksAsync(document.Id, document.ProcessingGeneration, [
                new DocumentChunk(
                    0,
                    "New first chunk."),

                new DocumentChunk(
                    1,
                    "New second chunk."),

                new DocumentChunk(
                    2,
                    "New third chunk.")
            ], TestContext.Current.CancellationToken);

        List<DocumentChunkEntity> chunks =
            await GetChunksAsync(connection);

        Assert.Equal(
            3,
            chunks.Count);

        Assert.Equal(
            0,
            chunks[0].Order);

        Assert.Equal(
            "New first chunk.",
            chunks[0].Text);

        Assert.Equal(
            1,
            chunks[1].Order);

        Assert.Equal(
            "New second chunk.",
            chunks[1].Text);

        Assert.Equal(
            2,
            chunks[2].Order);

        Assert.Equal(
            "New third chunk.",
            chunks[2].Text);

        Assert.DoesNotContain(
            chunks,
            chunk =>
                chunk.Text == "Old first chunk.");

        Assert.DoesNotContain(
            chunks,
            chunk =>
                chunk.Text == "Old second chunk.");
    }

    [Fact]
    public async Task ReplaceChunksAsync_WhenReplacementFails_RollsBackToPreviousChunks()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        await store.ReplaceChunksAsync(document.Id, document.ProcessingGeneration, [
                new DocumentChunk(
                    0,
                    "Original first chunk."),

                new DocumentChunk(
                    1,
                    "Original second chunk.")
            ], TestContext.Current.CancellationToken);

        await Assert.ThrowsAnyAsync<Exception>(
            () =>
                store.ReplaceChunksAsync(document.Id, document.ProcessingGeneration, [
                        new DocumentChunk(
                            0,
                            "Replacement chunk."),

                        new DocumentChunk(
                            0,
                            "Duplicate order chunk.")
                    ], TestContext.Current.CancellationToken));

        List<DocumentChunkEntity> chunks =
            await GetChunksAsync(connection);

        Assert.Equal(
            2,
            chunks.Count);

        Assert.Equal(
            0,
            chunks[0].Order);

        Assert.Equal(
            "Original first chunk.",
            chunks[0].Text);

        Assert.Equal(
            1,
            chunks[1].Order);

        Assert.Equal(
            "Original second chunk.",
            chunks[1].Text);
    }

    [Fact]
    public async Task ReplaceChunksAsync_PreservesChunkOrderAndText()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        IReadOnlyList<DocumentChunk> expected =
        [
            new DocumentChunk(
                0,
                "Introduction."),

            new DocumentChunk(
                1,
                "Architecture and design."),

            new DocumentChunk(
                2,
                "Implementation details.")
        ];

        await store.ReplaceChunksAsync(document.Id, document.ProcessingGeneration, expected, TestContext.Current.CancellationToken);

        List<DocumentChunkEntity> chunks =
            await GetChunksAsync(connection);

        Assert.Equal(
            expected.Count,
            chunks.Count);

        for (int index = 0;
             index < expected.Count;
             index++)
        {
            Assert.Equal(
                document.Id,
                chunks[index].DocumentId);

            Assert.Equal(
                expected[index].Order,
                chunks[index].Order);

            Assert.Equal(
                expected[index].Text,
                chunks[index].Text);
        }
    }

    [Fact]
    public async Task ReplaceChunksAsync_WhenChunksAreEmpty_RemovesExistingChunks()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        await store.ReplaceChunksAsync(document.Id, document.ProcessingGeneration, [
                new DocumentChunk(
                    0,
                    "Existing chunk.")
            ], TestContext.Current.CancellationToken);

        await store.ReplaceChunksAsync(document.Id, document.ProcessingGeneration, [], TestContext.Current.CancellationToken);

        List<DocumentChunkEntity> chunks =
            await GetChunksAsync(connection);

        Assert.Empty(
            chunks);
    }

    [Fact]
    public async Task ReplaceChunksAsync_WhenCancellationRequested_ThrowsOperationCanceledException()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var store =
            CreateStore(connection);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () =>
                store.ReplaceChunksAsync(
                    document.Id,
                    document.ProcessingGeneration,
                    [
                        new DocumentChunk(
                            0,
                            "Cancelled chunk.")
                    ],
                    cancellationTokenSource.Token));
    }

    [Fact]
    public async Task DeleteDocument_WhenChunksExist_CascadesToChunks()
    {
        await using SqliteConnection connection =
            CreateConnection();

        Document document =
            CreateAndPersistDocument(connection);

        var processingStore =
            CreateStore(connection);

        var documentRepository =
            new SqliteDocumentRepository(
                CreateFactory(connection),
                NullLogger<SqliteDocumentRepository>.Instance);

        await processingStore.ReplaceChunksAsync(document.Id, document.ProcessingGeneration, [
                new DocumentChunk(
                    0,
                    "First chunk."),

                new DocumentChunk(
                    1,
                    "Second chunk.")
            ], TestContext.Current.CancellationToken);

        List<DocumentChunkEntity> beforeDelete =
            await GetChunksAsync(connection);

        Assert.Equal(
            2,
            beforeDelete.Count);

        await documentRepository.DeleteAsync(document.Id, TestContext.Current.CancellationToken);

        List<DocumentChunkEntity> afterDelete =
            await GetChunksAsync(connection);

        Assert.Empty(
            afterDelete);
    }

    private static SqliteDocumentProcessingStore CreateStore(
        SqliteConnection connection)
    {
        return new SqliteDocumentProcessingStore(
            CreateFactory(connection),
            NullLogger<SqliteDocumentProcessingStore>.Instance);
    }

    private static Document CreateAndPersistDocument(
        SqliteConnection connection)
    {
        Document document =
            Document.Create(
                Guid.NewGuid(),
                "document.txt",
                "Test Document",
                $"hash-{Guid.NewGuid():N}",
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
                LifecycleState = (int)document.LifecycleState,
                ProcessingState = (int)document.ProcessingState,
                StoredFilePath = document.StoredFilePath,
                ProcessingGeneration = document.ProcessingGeneration,
                LastSuccessfulProcessingGeneration =
                    document.LastSuccessfulProcessingGeneration
            });

        context.SaveChanges();

        return document;
    }

    private static async Task<long> GetProcessingGenerationAsync(
        SqliteConnection connection,
        Guid documentId)
    {
        await using DeskVaultDbContext context =
            CreateContext(connection);

        return await context.Documents
            .Where(
                document => document.Id == documentId)
            .Select(
                document => document.ProcessingGeneration)
            .SingleAsync();
    }

    private static async Task<long> GetLastSuccessfulProcessingGenerationAsync(
        SqliteConnection connection,
        Guid documentId)
    {
        await using DeskVaultDbContext context =
            CreateContext(connection);

        return await context.Documents
            .Where(
                document => document.Id == documentId)
            .Select(
                document => document.LastSuccessfulProcessingGeneration)
            .SingleAsync();
    }

    private static async Task<string?> GetLastSuccessfulProcessingRuleVersionAsync(
        SqliteConnection connection,
        Guid documentId)
    {
        await using DeskVaultDbContext context =
            CreateContext(connection);

        return await context.Documents
            .Where(
                document => document.Id == documentId)
            .Select(
                document => document.LastSuccessfulProcessingRuleVersion)
            .SingleAsync();
    }

    private static async Task<DocumentProcessingState>
        GetDocumentProcessingStateAsync(
            SqliteConnection connection,
            Guid documentId)
    {
        await using DeskVaultDbContext context =
            CreateContext(connection);

        int processingState =
            await context.Documents
                .Where(
                    document =>
                        document.Id == documentId)
                .Select(
                    document =>
                        document.ProcessingState)
                .SingleAsync();

        return (DocumentProcessingState)processingState;
    }

    private static async Task<DocumentStatus> GetDocumentStatusAsync(
        SqliteConnection connection,
        Guid documentId)
    {
        await using DeskVaultDbContext context =
            CreateContext(connection);

        int status =
            await context.Documents
                .Where(
                    document => document.Id == documentId)
                .Select(
                    document => document.Status)
                .SingleAsync();

        return (DocumentStatus)status;
    }

    private static async Task<DocumentKnowledgeAvailabilityEntity?>
        GetKnowledgeAvailabilityAsync(
            SqliteConnection connection,
            Guid documentId)
    {
        await using DeskVaultDbContext context =
            CreateContext(connection);

        return await context.DocumentKnowledgeAvailabilities
            .AsNoTracking()
            .SingleOrDefaultAsync(
                availability =>
                    availability.DocumentId == documentId &&
                    availability.Representation ==
                    (int)DocumentKnowledgeRepresentationKind.KeywordSearch);
    }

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

    private static SqliteConnection CreateSharedMemoryConnection(
        string databaseName)
    {
        var connection =
            new SqliteConnection(
                $"Data Source=file:{databaseName}?mode=memory&cache=shared");

        connection.Open();

        return connection;
    }

    private static void CreateDatabase(
        SqliteConnection connection)
    {
        using var context =
            CreateContext(connection);

        context.Database.EnsureCreated();
    }

    private static IDbContextFactory<DeskVaultDbContext> CreateFactory(
        SqliteConnection connection)
    {
        return new TestDbContextFactory(
            connection);
    }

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

    private sealed class TestDbContextFactory
        : IDbContextFactory<DeskVaultDbContext>
    {
        private readonly SqliteConnection _connection;

        public TestDbContextFactory(
            SqliteConnection connection)
        {
            _connection = connection;
        }

        public DeskVaultDbContext CreateDbContext()
        {
            return CreateContext();
        }

        public Task<DeskVaultDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(
                CreateContext());
        }

        private DeskVaultDbContext CreateContext()
        {
            return SqliteDocumentProcessingStoreTests.CreateContext(
                _connection);
        }
    }
}
