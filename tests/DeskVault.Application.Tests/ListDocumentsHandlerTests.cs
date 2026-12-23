using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Application.Interfaces;
using DeskVault.Domain.Documents;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies the Application document-list projection and its
/// preservation of independently maintained document states.
/// </summary>
public sealed class ListDocumentsHandlerTests
{
    /// <summary>
    /// Verifies that repository documents are projected without combining
    /// lifecycle state, processing state, and KeywordSearch availability.
    /// </summary>
    [Fact]
    public async Task HandleAsync_MapsIndependentLifecycleProcessingAndKeywordAvailability()
    {
        // Arrange
        DateTime importedAt =
            new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

        Document neverProcessed =
            CreateDocument(
                "never.txt",
                importedAt,
                DocumentLifecycleState.Active,
                DocumentProcessingState.NeverProcessed,
                processingGeneration: 0L,
                lastSuccessfulProcessingGeneration: 0L,
                DocumentKnowledgeAvailabilityState.Unavailable,
                lastAvailableProcessingGeneration: null);

        Document failedWithoutPreviousKnowledge =
            CreateDocument(
                "failed-new.txt",
                importedAt.AddMinutes(1),
                DocumentLifecycleState.Active,
                DocumentProcessingState.Failed,
                processingGeneration: 1L,
                lastSuccessfulProcessingGeneration: 0L,
                DocumentKnowledgeAvailabilityState.Unavailable,
                lastAvailableProcessingGeneration: null);

        Document failedWithPreviousKnowledge =
            CreateDocument(
                "failed-existing.txt",
                importedAt.AddMinutes(2),
                DocumentLifecycleState.Active,
                DocumentProcessingState.Failed,
                processingGeneration: 8L,
                lastSuccessfulProcessingGeneration: 7L,
                DocumentKnowledgeAvailabilityState.Available,
                lastAvailableProcessingGeneration: 7L);

        Document cancelledWithPreviousKnowledge =
            CreateDocument(
                "cancelled-existing.txt",
                importedAt.AddMinutes(3),
                DocumentLifecycleState.Active,
                DocumentProcessingState.Cancelled,
                processingGeneration: 5L,
                lastSuccessfulProcessingGeneration: 4L,
                DocumentKnowledgeAvailabilityState.Available,
                lastAvailableProcessingGeneration: 4L);

        Document processingWithStaleKnowledge =
            CreateDocument(
                "processing-stale.txt",
                importedAt.AddMinutes(4),
                DocumentLifecycleState.Active,
                DocumentProcessingState.Processing,
                processingGeneration: 8L,
                lastSuccessfulProcessingGeneration: 7L,
                DocumentKnowledgeAvailabilityState.Stale,
                lastAvailableProcessingGeneration: 7L);

        Document failedKeywordRepresentation =
            CreateDocument(
                "failed-keyword.txt",
                importedAt.AddMinutes(5),
                DocumentLifecycleState.Archived,
                DocumentProcessingState.Succeeded,
                processingGeneration: 9L,
                lastSuccessfulProcessingGeneration: 9L,
                DocumentKnowledgeAvailabilityState.Failed,
                lastAvailableProcessingGeneration: null);

        Document availableKnowledge =
            CreateDocument(
                "available.txt",
                importedAt.AddMinutes(6),
                DocumentLifecycleState.Active,
                DocumentProcessingState.Succeeded,
                processingGeneration: 10L,
                lastSuccessfulProcessingGeneration: 10L,
                DocumentKnowledgeAvailabilityState.Available,
                lastAvailableProcessingGeneration: 10L);

        Document[] expectedDocuments =
        [
            neverProcessed,
            failedWithoutPreviousKnowledge,
            failedWithPreviousKnowledge,
            cancelledWithPreviousKnowledge,
            processingWithStaleKnowledge,
            failedKeywordRepresentation,
            availableKnowledge
        ];

        var repository =
            new Mock<IDocumentRepository>(
                MockBehavior.Strict);

        repository
            .Setup(
                x => x.GetAllAsync(
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                (IReadOnlyList<Document>)expectedDocuments);

        ListDocumentsHandler handler =
            CreateHandler(repository);

        // Act
        IReadOnlyList<ListDocumentResult> results =
            await handler.HandleAsync(
                new ListDocumentsQuery(),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            expectedDocuments.Length,
            results.Count);

        Assert.Equal(
            expectedDocuments
                .Select(document => document.Id)
                .ToArray(),
            results
                .Select(result => result.Id)
                .ToArray());

        for (int index = 0; index < expectedDocuments.Length; index++)
        {
            AssertProjectionMatchesDocument(
                expectedDocuments[index],
                results[index]);
        }

        Assert.Equal(
            [
                DocumentProcessingState.NeverProcessed,
                DocumentProcessingState.Failed,
                DocumentProcessingState.Failed,
                DocumentProcessingState.Cancelled,
                DocumentProcessingState.Processing,
                DocumentProcessingState.Succeeded,
                DocumentProcessingState.Succeeded
            ],
            results
                .Select(result => result.ProcessingState)
                .ToArray());

        Assert.Equal(
            [
                DocumentKnowledgeAvailabilityState.Unavailable,
                DocumentKnowledgeAvailabilityState.Unavailable,
                DocumentKnowledgeAvailabilityState.Available,
                DocumentKnowledgeAvailabilityState.Available,
                DocumentKnowledgeAvailabilityState.Stale,
                DocumentKnowledgeAvailabilityState.Failed,
                DocumentKnowledgeAvailabilityState.Available
            ],
            results
                .Select(result => result.KeywordSearchAvailability.State)
                .ToArray());

        Assert.Equal(
            [
                null,
                null,
                7L,
                4L,
                7L,
                null,
                10L
            ],
            results
                .Select(
                    result =>
                        result.KeywordSearchAvailability.LastAvailableProcessingGeneration)
                .ToArray());

        Assert.Equal(
            DocumentLifecycleState.Archived,
            results[5].LifecycleState);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.GetByIdAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a null document-list query is rejected before repository retrieval.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenQueryIsNull_ThrowsArgumentNullException()
    {
        // Arrange
        var repository =
            new Mock<IDocumentRepository>(
                MockBehavior.Strict);

        ListDocumentsHandler handler =
            CreateHandler(repository);

        // Act
        ArgumentNullException exception =
            await Assert.ThrowsAsync<ArgumentNullException>(
                () =>
                    handler.HandleAsync(
                        null!,
                        TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            "query",
            exception.ParamName);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);
    }
    /// <summary>
    /// Verifies that cancellation before repository retrieval
    /// prevents an unnecessary document-list query.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenCancellationIsRequestedBeforeRetrieval_ThrowsOperationCanceledException()
    {
        // Arrange
        var repository =
            new Mock<IDocumentRepository>(
                MockBehavior.Strict);

        ListDocumentsHandler handler =
            CreateHandler(repository);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () =>
                handler.HandleAsync(
                    new ListDocumentsQuery(),
                    cancellationTokenSource.Token));

        // Assert
        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Creates a document-list handler using the supplied repository mock.
    /// </summary>
    /// <param name="repository">The repository mock used by the handler.</param>
    /// <returns>A handler configured with a non-recording logger.</returns>
    private static ListDocumentsHandler CreateHandler(
        Mock<IDocumentRepository> repository)
    {
        return new ListDocumentsHandler(
            repository.Object,
            NullLogger<ListDocumentsHandler>.Instance);
    }

    /// <summary>
    /// Creates a Domain document with explicitly independent lifecycle,
    /// processing, and KeywordSearch availability states.
    /// </summary>
    /// <param name="fileName">The document filename.</param>
    /// <param name="importedAt">The document import timestamp.</param>
    /// <param name="lifecycleState">The authoritative lifecycle state.</param>
    /// <param name="processingState">The processing execution state.</param>
    /// <param name="processingGeneration">The current processing generation.</param>
    /// <param name="lastSuccessfulProcessingGeneration">
    /// The last successfully published processing generation.
    /// </param>
    /// <param name="availabilityState">The KeywordSearch availability state.</param>
    /// <param name="lastAvailableProcessingGeneration">
    /// The generation associated with available or stale knowledge, when present.
    /// </param>
    /// <returns>A restored Domain document containing the requested states.</returns>
    private static Document CreateDocument(
        string fileName,
        DateTime importedAt,
        DocumentLifecycleState lifecycleState,
        DocumentProcessingState processingState,
        long processingGeneration,
        long lastSuccessfulProcessingGeneration,
        DocumentKnowledgeAvailabilityState availabilityState,
        long? lastAvailableProcessingGeneration)
    {
        return Document.Restore(
            Guid.NewGuid(),
            fileName,
            $"{fileName} display",
            $"{fileName}-hash",
            $"{fileName}.dvault",
            importedAt,
            DocumentStatus.Imported,
            processingGeneration: processingGeneration,
            lastSuccessfulProcessingGeneration: lastSuccessfulProcessingGeneration,
            lastSuccessfulProcessingRuleVersion: null,
            lifecycleState: lifecycleState,
            processingState: processingState,
            knowledgeAvailability:
            [
                new DocumentKnowledgeAvailability(
                    DocumentKnowledgeRepresentationKind.KeywordSearch,
                    availabilityState,
                    lastAvailableProcessingGeneration)
            ]);
    }

    /// <summary>
    /// Verifies that the Application result preserves every required
    /// read-facing value from the corresponding Domain document.
    /// </summary>
    /// <param name="expectedDocument">The source Domain document.</param>
    /// <param name="result">The projected Application result.</param>
    private static void AssertProjectionMatchesDocument(
        Document expectedDocument,
        ListDocumentResult result)
    {
        Assert.Equal(
            expectedDocument.Id,
            result.Id);

        Assert.Equal(
            expectedDocument.FileName,
            result.FileName);

        Assert.Equal(
            expectedDocument.ImportedAt,
            result.ImportedAt);

        Assert.Equal(
            expectedDocument.LifecycleState,
            result.LifecycleState);

        Assert.Equal(
            expectedDocument.ProcessingState,
            result.ProcessingState);

        Assert.Equal(
            expectedDocument.GetKnowledgeAvailability(
                DocumentKnowledgeRepresentationKind.KeywordSearch),
            result.KeywordSearchAvailability);

        Assert.Equal(
            DocumentKnowledgeRepresentationKind.KeywordSearch,
            result.KeywordSearchAvailability.Representation);
    }
}
