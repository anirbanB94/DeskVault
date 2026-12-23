using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Chunking;
using DeskVault.Application.Documents.Commands.ProcessDocument;
using DeskVault.Application.Documents.Extraction;
using DeskVault.Application.Documents.Normalization;
using DeskVault.Application.Documents.Processing;
using DeskVault.Application.Interfaces;
using DeskVault.Domain.Documents;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies the typed outcome operation exposed by
/// <see cref="DocumentProcessingService"/>.
/// </summary>
/// <remarks>
/// These tests exercise the real processing handler with focused repository
/// and processing-store substitutes. The service must preserve the handler's
/// existing exception and cancellation behavior.
/// </remarks>
public sealed class DocumentProcessingServiceOutcomeTests
{
    /// <summary>
    /// Verifies that a missing document record is returned as a typed
    /// not-found outcome rather than thrown as a generic file exception.
    /// </summary>
    [Fact]
    public async Task ProcessWithOutcomeAsync_WhenDocumentDoesNotExist_ReturnsNotFoundOutcome()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((Document?)null);

        DocumentProcessingService service =
            CreateService(repository);

        // Act
        DocumentProcessingOutcome outcome =
            await service.ProcessWithOutcomeAsync(
                documentId,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.NotFound,
            outcome.Status);

        DocumentProcessingDiagnostic diagnostic =
            Assert.IsType<DocumentProcessingDiagnostic>(
                outcome.Diagnostic);

        Assert.Equal(
            DocumentProcessingDiagnosticCode.DocumentNotFound,
            diagnostic.Code);

        Assert.Equal(
            "The document could not be found for processing.",
            diagnostic.Description);

        Assert.DoesNotContain(
            repository.Invocations,
            invocation =>
                invocation.Method.Name == nameof(IDocumentRepository.UpdateAsync));
    }

    /// <summary>
    /// Verifies that cancellation requested before handler execution
    /// propagates unchanged and does not initiate repository access.
    /// </summary>
    [Fact]
    public async Task ProcessWithOutcomeAsync_WhenCancellationIsRequestedBeforeExecution_PropagatesCancellation()
    {
        // Arrange
        var repository =
            new Mock<IDocumentRepository>();

        DocumentProcessingService service =
            CreateService(repository);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () =>
                service.ProcessWithOutcomeAsync(
                    Guid.NewGuid(),
                    cancellationTokenSource.Token));

        // Assert
        repository.Verify(
            x => x.GetByIdAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a processing failure is not converted into a normal
    /// outcome and that the handler publishes the failed state first.
    /// </summary>
    [Fact]
    public async Task ProcessWithOutcomeAsync_WhenProcessingFails_PropagatesExceptionAfterFailurePublication()
    {
        // Arrange
        Document document =
            Document.Create(
                Guid.NewGuid(),
                "document.unsupported",
                "Test Document",
                "sha256-test-hash",
                "document.dvault");

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetByIdAsync(
                document.Id,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var processingStore =
            new Mock<IDocumentProcessingStore>();

        processingStore
            .Setup(x => x.AcquireProcessingGenerationAsync(
                document.Id,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(1L);

        processingStore
            .Setup(x => x.PublishProcessingStateAsync(
                document.Id,
                1L,
                It.IsAny<DocumentProcessingState>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        DocumentProcessingService service =
            CreateService(
                repository,
                processingStore);

        // Act
        NotSupportedException exception =
            await Assert.ThrowsAsync<NotSupportedException>(
                () =>
                    service.ProcessWithOutcomeAsync(
                        document.Id,
                        TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            DocumentProcessingState.Failed,
            document.ProcessingState);

        processingStore.Verify(
            x => x.PublishProcessingStateAsync(
                document.Id,
                1L,
                DocumentProcessingState.Processing,
                It.IsAny<CancellationToken>()),
            Times.Once);

        processingStore.Verify(
            x => x.PublishProcessingStateAsync(
                document.Id,
                1L,
                DocumentProcessingState.Failed,
                CancellationToken.None),
            Times.Once);

        // The exception is still available to the consumer for safe
        // classification, but its message is not copied into the diagnostic.
        DocumentProcessingOutcome mappedOutcome =
            DocumentProcessingOutcomeMapper.FromException(
                exception);

        Assert.Equal(
            DocumentProcessingOutcomeStatus.Failed,
            mappedOutcome.Status);

        Assert.Equal(
            DocumentProcessingDiagnosticCode.ProcessingFailed,
            mappedOutcome.Diagnostic!.Code);

        Assert.Equal(
            "The document could not be processed because an unexpected error occurred.",
            mappedOutcome.Diagnostic.Description);

        Assert.DoesNotContain(
            document.FileName,
            mappedOutcome.Diagnostic.Description);
    }

    /// <summary>
    /// Verifies that successful typed processing returns a success outcome
    /// without a diagnostic and publishes the successful result exactly once.
    /// </summary>
    [Fact]
    public async Task ProcessWithOutcomeAsync_WhenProcessingSucceeds_ReturnsSuccessOutcomeAndPublishesOnce()
    {
        // Arrange
        Document document =
            Document.Create(
                Guid.NewGuid(),
                "document.txt",
                "Test Document",
                "sha256-test-hash",
                "document.dvault");

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetByIdAsync(
                document.Id,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var documentReader =
            new Mock<IDocumentReader>();

        documentReader
            .Setup(x => x.OpenReadAsync(
                document.Id,
                document.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream());

        var extractor =
            new Mock<IDocumentTextExtractor>();

        extractor
            .SetupGet(x => x.RuleVersion)
            .Returns("test-extractor-v1");

        extractor
            .Setup(x => x.CanExtract(
                document.FileName))
            .Returns(true);

        extractor
            .Setup(x => x.ExtractAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new DocumentTextExtractionResult(
                    "First paragraph.\n\nSecond paragraph."));

        var processingStore =
            new Mock<IDocumentProcessingStore>();

        processingStore
            .Setup(x => x.AcquireProcessingGenerationAsync(
                document.Id,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(1L);

        processingStore
            .Setup(x => x.PublishProcessingStateAsync(
                document.Id,
                1L,
                It.IsAny<DocumentProcessingState>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        processingStore
            .Setup(x => x.PublishSuccessfulProcessingAsync(
                document.Id,
                1L,
                It.IsAny<DocumentProcessingRuleVersion>(),
                It.IsAny<IReadOnlyList<DocumentChunk>>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        DocumentProcessingService service =
            CreateService(
                repository,
                processingStore,
                documentReader.Object,
                [extractor.Object]);

        // Act
        DocumentProcessingOutcome outcome =
            await service.ProcessWithOutcomeAsync(
                document.Id,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.Succeeded,
            outcome.Status);

        Assert.Null(
            outcome.Diagnostic);

        Assert.Equal(
            DocumentProcessingState.Succeeded,
            document.ProcessingState);

        repository.Verify(
            x => x.GetByIdAsync(
                document.Id,
                It.IsAny<CancellationToken>()),
            Times.Once);

        documentReader.Verify(
            x => x.OpenReadAsync(
                document.Id,
                document.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        extractor.Verify(
            x => x.CanExtract(
                document.FileName),
            Times.Once);

        extractor.Verify(
            x => x.ExtractAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()),
            Times.Once);

        processingStore.Verify(
            x => x.AcquireProcessingGenerationAsync(
                document.Id,
                It.IsAny<CancellationToken>()),
            Times.Once);

        processingStore.Verify(
            x => x.PublishProcessingStateAsync(
                document.Id,
                1L,
                DocumentProcessingState.Processing,
                It.IsAny<CancellationToken>()),
            Times.Once);

        processingStore.Verify(
            x => x.PublishSuccessfulProcessingAsync(
                document.Id,
                1L,
                It.IsAny<DocumentProcessingRuleVersion>(),
                It.IsAny<IReadOnlyList<DocumentChunk>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Creates a processing service backed by the supplied repository and
    /// optional processing dependencies.
    /// </summary>
    /// <param name="repository">
    /// The repository substitute used by the processing handler.
    /// </param>
    /// <param name="processingStore">
    /// An optional processing-store substitute. A default substitute is used
    /// when the scenario does not enter the processing lifecycle.
    /// </param>
    /// <param name="documentReader">
    /// An optional document reader. A default substitute is used when the
    /// scenario does not open document content.
    /// </param>
    /// <param name="extractors">
    /// The text extractors made available to the processing handler.
    /// </param>
    /// <returns>
    /// A processing service using the real application handler.
    /// </returns>
    private static DocumentProcessingService CreateService(
        Mock<IDocumentRepository> repository,
        Mock<IDocumentProcessingStore>? processingStore = null,
        IDocumentReader? documentReader = null,
        IEnumerable<IDocumentTextExtractor>? extractors = null)
    {
        DocumentProcessingOptions options =
            new();

        var handler =
            new ProcessDocumentHandler(
                repository.Object,
                documentReader ?? Mock.Of<IDocumentReader>(),
                new DocumentTextExtractorResolver(
                    extractors ?? []),
                new DocumentTextNormalizer(options),
                new DocumentTextChunker(
                    options.MaxChunkSize,
                    options.ChunkOverlap),
                processingStore?.Object
                    ?? Mock.Of<IDocumentProcessingStore>(),
                options,
                NullLogger<ProcessDocumentHandler>.Instance);

        return new DocumentProcessingService(
            handler);
    }
}
