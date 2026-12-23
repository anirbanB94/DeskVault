using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Documents.Exceptions;
using DeskVault.Application.Documents.Extraction;
using DeskVault.Application.Documents.Extraction.TextDocument;
using DeskVault.Application.Documents.Processing;
using DeskVault.Application.Documents.Queries.GetDocument;
using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Application.Documents.Queries.SearchDocuments;
using DeskVault.Domain.Documents;
using DeskVault.Infrastructure.Persistence.Entities;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies integrated document-processing outcomes against the real
/// encrypted-storage, SQLite-persistence, Application-query, and KeywordSearch
/// execution boundaries.
/// </summary>
/// <remarks>
/// Production text extraction is used for successful processing and
/// resource-limit scenarios. Controlled extractors are restricted to
/// deterministic failure, cancellation, and concurrency coordination.
/// Every test owns an isolated workspace beneath the repository's
/// <c>_task-review</c> directory.
/// </remarks>
public sealed class DocumentProcessingOutcomeIntegrationTests
{
    /// <summary>
    /// Identifies synthetic protected filesystem information used to verify
    /// that raw exception details are not exposed through diagnostics.
    /// </summary>
    private const string SensitivePathSentinel =
        @"C:\Synthetic\Protected\document.dvault";

    /// <summary>
    /// Identifies synthetic plaintext that must never appear in diagnostics.
    /// </summary>
    private const string PlaintextSentinel =
        "SYNTHETIC-PLAINTEXT-SENTINEL";

    /// <summary>
    /// Identifies synthetic key material that must never appear in diagnostics.
    /// </summary>
    private const string KeySentinel =
        "SYNTHETIC-KEY-SENTINEL";

    /// <summary>
    /// Represents an intentionally sensitive synthetic extractor failure.
    /// </summary>
    private const string RawFailureMessage =
        "PROCESSING-RAW-SENTINEL|" +
        SensitivePathSentinel +
        "|plaintext=" +
        PlaintextSentinel +
        "|key=" +
        KeySentinel;

    /// <summary>
    /// Identifies searchable knowledge retained from an earlier successful generation.
    /// </summary>
    private const string PreviousKnowledgeSearchToken =
        "previousknowledgeuniquetoken";

    /// <summary>
    /// Identifies the knowledge published by the newer authoritative processing attempt.
    /// </summary>
    private const string NewerKnowledgeSearchToken =
        "newerauthoritativeknowledgetoken";

    /// <summary>
    /// Verifies that an unresolved document produces the distinct safe
    /// not-found outcome without creating any document state.
    /// </summary>
    [Fact]
    public async Task ProcessWithOutcomeAsync_WhenDocumentDoesNotExist_ReturnsSafeNotFoundOutcome()
    {
        // Arrange
        await using var workspace =
            IntegrationTestWorkspace.Create();

        await using var harness =
            new DocumentPipelineTestHarness(
                workspace.RootDirectory,
                workspace.DatabasePath,
                workspace.EncryptionKey);

        Guid documentId =
            Guid.NewGuid();

        // Act
        DocumentProcessingOutcome outcome =
            await harness.ProcessingService.ProcessWithOutcomeAsync(
                documentId,
                TestContext.Current.CancellationToken);

        // Assert
        AssertSafeDiagnostic(
            outcome,
            DocumentProcessingOutcomeStatus.NotFound,
            DocumentProcessingDiagnosticCode.DocumentNotFound,
            documentId);

        IReadOnlyList<ListDocumentResult> documents =
            await harness.ListDocumentsHandler.HandleAsync(
                new ListDocumentsQuery(),
                TestContext.Current.CancellationToken);

        Assert.Empty(documents);
    }

    /// <summary>
    /// Verifies successful processing with the production text extractor,
    /// including persisted processing state, independent KeywordSearch
    /// availability, consistent Application reads, and actual search results.
    /// </summary>
    [Fact]
    public async Task ProcessWithOutcomeAsync_WhenProcessingSucceeds_PublishesSearchableKnowledgeUsingProductionExtractor()
    {
        // Arrange
        await using var workspace =
            IntegrationTestWorkspace.Create();

        const string searchableText =
            "Successful processing publishes enterprise architecture knowledge.";

        await using var harness =
            new DocumentPipelineTestHarness(
                workspace.RootDirectory,
                workspace.DatabasePath,
                workspace.EncryptionKey);

        Guid documentId =
            await ImportDocumentAsync(
                harness,
                workspace,
                searchableText);

        // Act
        DocumentProcessingOutcome outcome =
            await harness.ProcessingService.ProcessWithOutcomeAsync(
                documentId,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            DocumentProcessingOutcomeStatus.Succeeded,
            outcome.Status);

        Assert.Null(outcome.Diagnostic);

        Document document =
            Assert.IsType<Document>(
                await harness.GetDocumentAsync(documentId));

        Assert.Equal(
            DocumentProcessingState.Succeeded,
            document.ProcessingState);

        Assert.Equal(
            1L,
            document.ProcessingGeneration);

        Assert.Equal(
            1L,
            document.LastSuccessfulProcessingGeneration);

        await AssertReadBoundaryAsync(
            harness,
            documentId,
            DocumentProcessingState.Succeeded,
            DocumentKnowledgeAvailabilityState.Available,
            1L);

        await AssertContentIsSearchableAsync(
            harness,
            documentId,
            "enterprise architecture",
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that a first-time processing failure is propagated,
    /// classified safely, and persisted without publishing KeywordSearch
    /// knowledge.
    /// </summary>
    [Fact]
    public async Task ProcessWithOutcomeAsync_WhenFirstAttemptFails_MapsSafeFailureAndLeavesKnowledgeUnavailable()
    {
        // Arrange
        await using var workspace =
            IntegrationTestWorkspace.Create();

        var extractor =
            new ControlledDocumentTextExtractor(
                ExtractorBehavior.Failure);

        await using var harness =
            new DocumentPipelineTestHarness(
                workspace.RootDirectory,
                workspace.DatabasePath,
                workspace.EncryptionKey,
                [extractor]);

        Guid documentId =
            await ImportDocumentAsync(
                harness,
                workspace,
                "Synthetic content firstfailureknowledgeuniquetoken.");

        // Act
        InvalidOperationException exception =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () =>
                    harness.ProcessingService.ProcessWithOutcomeAsync(
                        documentId,
                        TestContext.Current.CancellationToken));

        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(
                exception);

        // Assert
        Assert.Equal(
            RawFailureMessage,
            exception.Message);

        AssertSafeDiagnostic(
            outcome,
            DocumentProcessingOutcomeStatus.Failed,
            DocumentProcessingDiagnosticCode.ProcessingFailed,
            documentId);

        Document document =
            Assert.IsType<Document>(
                await harness.GetDocumentAsync(documentId));

        Assert.Equal(
            DocumentProcessingState.Failed,
            document.ProcessingState);

        Assert.Equal(
            1L,
            document.ProcessingGeneration);

        Assert.Equal(
            0L,
            document.LastSuccessfulProcessingGeneration);

        await AssertReadBoundaryAsync(
            harness,
            documentId,
            DocumentProcessingState.Failed,
            DocumentKnowledgeAvailabilityState.Unavailable,
            null);

        Assert.Empty(
            await harness.GetChunksAsync(documentId));

        await AssertContentIsNotSearchableAsync(
            harness,
            documentId,
            "firstfailureknowledgeuniquetoken",
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that cancellation during first-time processing propagates
    /// through the real processing lifecycle and leaves KeywordSearch
    /// knowledge unavailable.
    /// </summary>
    [Fact]
    public async Task ProcessWithOutcomeAsync_WhenFirstAttemptIsCancelled_MapsCancellationAndLeavesKnowledgeUnavailable()
    {
        // Arrange
        await using var workspace =
            IntegrationTestWorkspace.Create();

        var extractor =
            new ControlledDocumentTextExtractor(
                ExtractorBehavior.WaitForCancellation);

        await using var harness =
            new DocumentPipelineTestHarness(
                workspace.RootDirectory,
                workspace.DatabasePath,
                workspace.EncryptionKey,
                [extractor]);

        Guid documentId =
            await ImportDocumentAsync(
                harness,
                workspace,
                "Synthetic content firstcancellationknowledgetoken.");

        using var cancellationTokenSource =
            new CancellationTokenSource();

        Task<DocumentProcessingOutcome> processingTask =
            harness.ProcessingService.ProcessWithOutcomeAsync(
                documentId,
                cancellationTokenSource.Token);

        await extractor
            .WaitUntilExtractionStartedAsync()
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Act
        cancellationTokenSource.Cancel();

        OperationCanceledException exception =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => processingTask);

        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(
                exception);

        // Assert
        AssertSafeDiagnostic(
            outcome,
            DocumentProcessingOutcomeStatus.Cancelled,
            DocumentProcessingDiagnosticCode.ProcessingCancelled,
            documentId);

        Document document =
            Assert.IsType<Document>(
                await harness.GetDocumentAsync(documentId));

        Assert.Equal(
            DocumentProcessingState.Cancelled,
            document.ProcessingState);

        Assert.Equal(
            1L,
            document.ProcessingGeneration);

        Assert.Equal(
            0L,
            document.LastSuccessfulProcessingGeneration);

        await AssertReadBoundaryAsync(
            harness,
            documentId,
            DocumentProcessingState.Cancelled,
            DocumentKnowledgeAvailabilityState.Unavailable,
            null);

        Assert.Empty(
            await harness.GetChunksAsync(documentId));

        await AssertContentIsNotSearchableAsync(
            harness,
            documentId,
            "firstcancellationknowledgetoken",
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that a failed subsequent attempt retains the previous
    /// successful generation and its actual searchable content.
    /// The initial successful generation is created with the production
    /// text extractor in a separate harness instance.
    /// </summary>
    [Fact]
    public async Task ProcessWithOutcomeAsync_WhenSubsequentAttemptFails_PreservesPreviousKnowledgeAndSearchability()
    {
        // Arrange
        await using var workspace =
            IntegrationTestWorkspace.Create();

        Guid documentId =
            await ImportAndProcessWithProductionExtractorAsync(
                workspace,
                $"Synthetic content {PreviousKnowledgeSearchToken}.");

        var extractor =
            new ControlledDocumentTextExtractor(
                ExtractorBehavior.Failure);

        await using var harness =
            new DocumentPipelineTestHarness(
                workspace.RootDirectory,
                workspace.DatabasePath,
                workspace.EncryptionKey,
                [extractor]);

        List<DocumentChunkEntity> originalChunks =
            await harness.GetChunksAsync(documentId);

        Assert.NotEmpty(originalChunks);

        Assert.All(
            originalChunks,
            chunk =>
                Assert.Equal(
                    1L,
                    chunk.ProcessingGeneration));

        // Act
        InvalidOperationException exception =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () =>
                    harness.ProcessingService.ProcessWithOutcomeAsync(
                        documentId,
                        TestContext.Current.CancellationToken));

        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(
                exception);

        // Assert
        AssertSafeDiagnostic(
            outcome,
            DocumentProcessingOutcomeStatus.Failed,
            DocumentProcessingDiagnosticCode.ProcessingFailed,
            documentId);

        Document failedDocument =
            Assert.IsType<Document>(
                await harness.GetDocumentAsync(documentId));

        Assert.Equal(
            DocumentProcessingState.Failed,
            failedDocument.ProcessingState);

        Assert.Equal(
            2L,
            failedDocument.ProcessingGeneration);

        Assert.Equal(
            1L,
            failedDocument.LastSuccessfulProcessingGeneration);

        await AssertReadBoundaryAsync(
            harness,
            documentId,
            DocumentProcessingState.Failed,
            DocumentKnowledgeAvailabilityState.Available,
            1L);

        List<DocumentChunkEntity> retainedChunks =
            await harness.GetChunksAsync(documentId);

        Assert.NotEmpty(retainedChunks);

        Assert.Equal(
            originalChunks.Select(chunk => chunk.Id).Order(),
            retainedChunks.Select(chunk => chunk.Id).Order());

        Assert.All(
            retainedChunks,
            chunk =>
                Assert.Equal(
                    1L,
                    chunk.ProcessingGeneration));

        await AssertContentIsSearchableAsync(
            harness,
            documentId,
            PreviousKnowledgeSearchToken,
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that cancellation during a subsequent processing attempt
    /// retains the previous successful generation and its searchable content.
    /// The initial successful generation is produced by the production extractor.
    /// </summary>
    [Fact]
    public async Task ProcessWithOutcomeAsync_WhenSubsequentAttemptIsCancelled_PreservesPreviousKnowledgeAndSearchability()
    {
        // Arrange
        await using var workspace =
            IntegrationTestWorkspace.Create();

        Guid documentId =
            await ImportAndProcessWithProductionExtractorAsync(
                workspace,
                $"Synthetic content {PreviousKnowledgeSearchToken}.");

        var extractor =
            new ControlledDocumentTextExtractor(
                ExtractorBehavior.WaitForCancellation);

        await using var harness =
            new DocumentPipelineTestHarness(
                workspace.RootDirectory,
                workspace.DatabasePath,
                workspace.EncryptionKey,
                [extractor]);

        List<DocumentChunkEntity> originalChunks =
            await harness.GetChunksAsync(documentId);

        Assert.NotEmpty(originalChunks);

        Assert.All(
            originalChunks,
            chunk =>
                Assert.Equal(
                    1L,
                    chunk.ProcessingGeneration));

        using var cancellationTokenSource =
            new CancellationTokenSource();

        Task<DocumentProcessingOutcome> processingTask =
            harness.ProcessingService.ProcessWithOutcomeAsync(
                documentId,
                cancellationTokenSource.Token);

        await extractor
            .WaitUntilExtractionStartedAsync()
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Act
        cancellationTokenSource.Cancel();

        OperationCanceledException exception =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => processingTask);

        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(
                exception);

        // Assert
        AssertSafeDiagnostic(
            outcome,
            DocumentProcessingOutcomeStatus.Cancelled,
            DocumentProcessingDiagnosticCode.ProcessingCancelled,
            documentId);

        Document cancelledDocument =
            Assert.IsType<Document>(
                await harness.GetDocumentAsync(documentId));

        Assert.Equal(
            DocumentProcessingState.Cancelled,
            cancelledDocument.ProcessingState);

        Assert.Equal(
            2L,
            cancelledDocument.ProcessingGeneration);

        Assert.Equal(
            1L,
            cancelledDocument.LastSuccessfulProcessingGeneration);

        await AssertReadBoundaryAsync(
            harness,
            documentId,
            DocumentProcessingState.Cancelled,
            DocumentKnowledgeAvailabilityState.Available,
            1L);

        List<DocumentChunkEntity> retainedChunks =
            await harness.GetChunksAsync(documentId);

        Assert.Equal(
            originalChunks.Select(chunk => chunk.Id).Order(),
            retainedChunks.Select(chunk => chunk.Id).Order());

        Assert.All(
            retainedChunks,
            chunk =>
                Assert.Equal(
                    1L,
                    chunk.ProcessingGeneration));

        await AssertContentIsSearchableAsync(
            harness,
            documentId,
            PreviousKnowledgeSearchToken,
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the resource-limit diagnostic using the production text
    /// extractor configured with an intentionally small processed-text limit.
    /// The decrypted source-size limit remains large enough for import and reading.
    /// </summary>
    [Fact]
    public async Task ProcessWithOutcomeAsync_WhenProcessedTextLimitIsExceeded_MapsSafeDiagnosticAndPersistsFailure()
    {
        // Arrange
        await using var workspace =
            IntegrationTestWorkspace.Create();

        const long maximumProcessedTextBytes = 32L;

        var processingOptions =
            new DocumentProcessingOptions
            {
                MaxProcessedTextBytes =
                    maximumProcessedTextBytes
            };

        var productionExtractor =
            new TextDocumentTextExtractor(
                processingOptions);

        await using var harness =
            new DocumentPipelineTestHarness(
                workspace.RootDirectory,
                workspace.DatabasePath,
                workspace.EncryptionKey,
                [productionExtractor],
                processingOptions: processingOptions);

        Guid documentId =
            await ImportDocumentAsync(
                harness,
                workspace,
                "This synthetic source document intentionally exceeds the configured processed-text boundary by a substantial amount.");

        // Act
        DocumentResourceLimitExceededException exception =
            await Assert.ThrowsAsync<DocumentResourceLimitExceededException>(
                () =>
                    harness.ProcessingService.ProcessWithOutcomeAsync(
                        documentId,
                        TestContext.Current.CancellationToken));

        DocumentProcessingOutcome outcome =
            DocumentProcessingOutcomeMapper.FromException(
                exception);

        // Assert
        AssertSafeDiagnostic(
            outcome,
            DocumentProcessingOutcomeStatus.Failed,
            DocumentProcessingDiagnosticCode.ResourceLimitExceeded,
            documentId);

        Assert.Equal(
            maximumProcessedTextBytes,
            exception.LimitBytes);

        Assert.True(
            exception.AttemptedBytes > exception.LimitBytes);

        Document document =
            Assert.IsType<Document>(
                await harness.GetDocumentAsync(documentId));

        Assert.Equal(
            DocumentProcessingState.Failed,
            document.ProcessingState);

        Assert.Equal(
            1L,
            document.ProcessingGeneration);

        Assert.Equal(
            0L,
            document.LastSuccessfulProcessingGeneration);

        await AssertReadBoundaryAsync(
            harness,
            documentId,
            DocumentProcessingState.Failed,
            DocumentKnowledgeAvailabilityState.Unavailable,
            null);

        Assert.Empty(
            await harness.GetChunksAsync(documentId));
    }

    /// <summary>
    /// Verifies that an older attempt cannot overwrite a newer successful
    /// attempt. The older attempt is held at the extractor boundary while
    /// the newer attempt uses the production text extractor and publishes
    /// the authoritative result.
    /// </summary>
    [Fact]
    public async Task ProcessWithOutcomeAsync_WhenOlderAttemptFinishesAfterNewerSuccess_ReturnsSupersededAndPreservesNewerOutcome()
    {
        // Arrange
        await using var workspace =
            IntegrationTestWorkspace.Create();

        var extractor =
            new SupersedingDocumentTextExtractor();

        await using var harness =
            new DocumentPipelineTestHarness(
                workspace.RootDirectory,
                workspace.DatabasePath,
                workspace.EncryptionKey,
                [extractor]);

        Guid documentId =
            await ImportDocumentAsync(
                harness,
                workspace,
                $"Synthetic source used to validate processing generation fencing. {NewerKnowledgeSearchToken}.");

        Task<DocumentProcessingOutcome> olderAttemptTask =
            harness.ProcessingService.ProcessWithOutcomeAsync(
                documentId,
                TestContext.Current.CancellationToken);

        await extractor
            .WaitUntilFirstAttemptStartedAsync()
            .WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Complete the newer generation through the production text extractor
        // before allowing the older generation to attempt publication.
        DocumentProcessingOutcome newerOutcome =
            await harness.ProcessingService.ProcessWithOutcomeAsync(
                documentId,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            DocumentProcessingOutcomeStatus.Succeeded,
            newerOutcome.Status);

        Assert.Null(newerOutcome.Diagnostic);

        // Act
        extractor.ReleaseFirstAttempt();

        DocumentStaleProcessingGenerationException exception =
            await Assert.ThrowsAsync<DocumentStaleProcessingGenerationException>(
                () => olderAttemptTask);

        DocumentProcessingOutcome olderOutcome =
            DocumentProcessingOutcomeMapper.FromException(
                exception);

        // Assert
        AssertSafeDiagnostic(
            olderOutcome,
            DocumentProcessingOutcomeStatus.Superseded,
            DocumentProcessingDiagnosticCode.ProcessingSuperseded,
            documentId);

        Document document =
            Assert.IsType<Document>(
                await harness.GetDocumentAsync(documentId));

        Assert.Equal(
            DocumentProcessingState.Succeeded,
            document.ProcessingState);

        Assert.Equal(
            2L,
            document.ProcessingGeneration);

        Assert.Equal(
            2L,
            document.LastSuccessfulProcessingGeneration);

        await AssertReadBoundaryAsync(
            harness,
            documentId,
            DocumentProcessingState.Succeeded,
            DocumentKnowledgeAvailabilityState.Available,
            2L);

        List<DocumentChunkEntity> chunks =
            await harness.GetChunksAsync(documentId);

        Assert.NotEmpty(chunks);

        Assert.All(
            chunks,
            chunk =>
                Assert.Equal(
                    2L,
                    chunk.ProcessingGeneration));

        await AssertContentIsSearchableAsync(
            harness,
            documentId,
            NewerKnowledgeSearchToken,
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Imports a synthetic text document into the isolated integration vault.
    /// </summary>
    /// <param name="harness">The integration pipeline that owns the import operation.</param>
    /// <param name="workspace">The workspace receiving the synthetic source file.</param>
    /// <param name="sourceText">The synthetic source content.</param>
    /// <returns>The identifier assigned to the imported document.</returns>
    private static async Task<Guid> ImportDocumentAsync(
        DocumentPipelineTestHarness harness,
        IntegrationTestWorkspace workspace,
        string sourceText)
    {
        ArgumentNullException.ThrowIfNull(harness);
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceText);

        string sourceFilePath =
            Path.Combine(
                workspace.RootDirectory,
                $"source-{Guid.NewGuid():N}.txt");

        await File.WriteAllTextAsync(
            sourceFilePath,
            sourceText,
            Encoding.UTF8,
            TestContext.Current.CancellationToken);

        ImportDocumentResult importResult =
            await harness.ImportHandler.HandleAsync(
                new ImportDocumentCommand(
                    sourceFilePath,
                    "Processing Outcome Integration Document"),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            ImportDocumentResultStatus.Success,
            importResult.Status);

        Assert.NotNull(importResult.DocumentId);

        return importResult.DocumentId.Value;
    }

    /// <summary>
    /// Imports and processes a document using the default production extractor
    /// registration in the integration harness, then closes that harness
    /// before returning the persisted document identifier.
    /// </summary>
    /// <param name="workspace">The isolated vault workspace.</param>
    /// <param name="sourceText">The synthetic source text to import and process.</param>
    /// <returns>The identifier of the successfully processed document.</returns>
    private static async Task<Guid> ImportAndProcessWithProductionExtractorAsync(
        IntegrationTestWorkspace workspace,
        string sourceText)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceText);

        await using var harness =
            new DocumentPipelineTestHarness(
                workspace.RootDirectory,
                workspace.DatabasePath,
                workspace.EncryptionKey);

        Guid documentId =
            await ImportDocumentAsync(
                harness,
                workspace,
                sourceText);

        DocumentProcessingOutcome outcome =
            await harness.ProcessingService.ProcessWithOutcomeAsync(
                documentId,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            DocumentProcessingOutcomeStatus.Succeeded,
            outcome.Status);

        Assert.Null(outcome.Diagnostic);

        Document document =
            Assert.IsType<Document>(
                await harness.GetDocumentAsync(documentId));

        Assert.Equal(
            DocumentProcessingState.Succeeded,
            document.ProcessingState);

        Assert.Equal(
            1L,
            document.LastSuccessfulProcessingGeneration);

        return documentId;
    }

    /// <summary>
    /// Verifies that document-list and document-detail queries return
    /// consistent authoritative processing and KeywordSearch availability.
    /// </summary>
    /// <param name="harness">The integration harness providing the real read handlers.</param>
    /// <param name="documentId">The document identifier being verified.</param>
    /// <param name="expectedProcessingState">The expected processing state.</param>
    /// <param name="expectedAvailabilityState">The expected KeywordSearch availability state.</param>
    /// <param name="expectedLastAvailableGeneration">The expected associated successful generation.</param>
    private static async Task AssertReadBoundaryAsync(
        DocumentPipelineTestHarness harness,
        Guid documentId,
        DocumentProcessingState expectedProcessingState,
        DocumentKnowledgeAvailabilityState expectedAvailabilityState,
        long? expectedLastAvailableGeneration)
    {
        ArgumentNullException.ThrowIfNull(harness);

        IReadOnlyList<ListDocumentResult> documents =
            await harness.ListDocumentsHandler.HandleAsync(
                new ListDocumentsQuery(),
                TestContext.Current.CancellationToken);

        ListDocumentResult listResult =
            Assert.Single(
                documents,
                result => result.Id == documentId);

        Assert.Equal(
            expectedProcessingState,
            listResult.ProcessingState);

        Assert.Equal(
            expectedAvailabilityState,
            listResult.KeywordSearchAvailability.State);

        Assert.Equal(
            expectedLastAvailableGeneration,
            listResult.KeywordSearchAvailability.LastAvailableProcessingGeneration);

        GetDocumentResult detailResult =
            await harness.GetDocumentHandler.HandleAsync(
                new GetDocumentQuery(documentId),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            listResult.Id,
            detailResult.Id);

        Assert.Equal(
            listResult.FileName,
            detailResult.FileName);

        Assert.Equal(
            listResult.LifecycleState,
            detailResult.LifecycleState);

        Assert.Equal(
            listResult.ProcessingState,
            detailResult.ProcessingState);

        DocumentKnowledgeAvailability detailAvailability =
            Assert.Single(
                detailResult.KnowledgeAvailability,
                availability =>
                    availability.Representation ==
                    DocumentKnowledgeRepresentationKind.KeywordSearch);

        Assert.Equal(
            listResult.KeywordSearchAvailability.State,
            detailAvailability.State);

        Assert.Equal(
            listResult.KeywordSearchAvailability.LastAvailableProcessingGeneration,
            detailAvailability.LastAvailableProcessingGeneration);
    }

    /// <summary>
    /// Executes a real KeywordSearch query and verifies that processed content
    /// from the specified document is present in the search result.
    /// </summary>
    /// <param name="harness">The integration harness providing the production search handler.</param>
    /// <param name="documentId">The document expected to be searchable.</param>
    /// <param name="searchText">The unique synthetic search phrase.</param>
    /// <param name="cancellationToken">The cancellation token for the search operation.</param>
    private static async Task AssertContentIsSearchableAsync(
        DocumentPipelineTestHarness harness,
        Guid documentId,
        string searchText,
        CancellationToken cancellationToken)
    {
        SearchDocumentsPage searchPage =
            await harness.SearchHandler.HandleAsync(
                new SearchDocumentsQuery(searchText),
                cancellationToken);

        SearchDocumentsResult result =
            Assert.Single(
                searchPage.Results,
                item => item.DocumentId == documentId);

        Assert.Contains(
            result.Matches,
            match =>
                match.Source == SearchMatchSource.ProcessedContent &&
                match.Context.Contains(
                    searchText,
                    StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Verifies that unavailable KeywordSearch knowledge does not expose
    /// the supplied synthetic content through the real search handler.
    /// </summary>
    /// <param name="harness">The integration harness providing the production search handler.</param>
    /// <param name="documentId">The document that must not expose processed content.</param>
    /// <param name="searchText">The unique synthetic text that must remain unsearchable.</param>
    /// <param name="cancellationToken">The cancellation token for the search operation.</param>
    private static async Task AssertContentIsNotSearchableAsync(
        DocumentPipelineTestHarness harness,
        Guid documentId,
        string searchText,
        CancellationToken cancellationToken)
    {
        SearchDocumentsPage searchPage =
            await harness.SearchHandler.HandleAsync(
                new SearchDocumentsQuery(searchText),
                cancellationToken);

        Assert.DoesNotContain(
            searchPage.Results,
            result => result.DocumentId == documentId);
    }

    /// <summary>
    /// Verifies the outcome classification and ensures controlled diagnostic
    /// text does not expose raw exception details or synthetic sensitive values.
    /// </summary>
    /// <param name="outcome">The Application-facing processing outcome.</param>
    /// <param name="expectedStatus">The expected outcome status.</param>
    /// <param name="expectedCode">The expected stable diagnostic code.</param>
    /// <param name="documentId">The synthetic identifier that must not appear in the diagnostic.</param>
    private static void AssertSafeDiagnostic(
        DocumentProcessingOutcome outcome,
        DocumentProcessingOutcomeStatus expectedStatus,
        DocumentProcessingDiagnosticCode expectedCode,
        Guid documentId)
    {
        Assert.Equal(
            expectedStatus,
            outcome.Status);

        DocumentProcessingDiagnostic diagnostic =
            Assert.IsType<DocumentProcessingDiagnostic>(
                outcome.Diagnostic);

        Assert.Equal(
            expectedCode,
            diagnostic.Code);

        string combinedDiagnosticText =
            $"{diagnostic.Description} {diagnostic.NextAction}";

        Assert.DoesNotContain(
            RawFailureMessage,
            combinedDiagnosticText,
            StringComparison.Ordinal);

        Assert.DoesNotContain(
            SensitivePathSentinel,
            combinedDiagnosticText,
            StringComparison.OrdinalIgnoreCase);

        Assert.DoesNotContain(
            PlaintextSentinel,
            combinedDiagnosticText,
            StringComparison.Ordinal);

        Assert.DoesNotContain(
            KeySentinel,
            combinedDiagnosticText,
            StringComparison.Ordinal);

        Assert.DoesNotContain(
            documentId.ToString(),
            combinedDiagnosticText,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Defines the controlled behavior used when deterministic fault
    /// injection or cancellation coordination is required.
    /// </summary>
    private enum ExtractorBehavior
    {
        /// <summary>
        /// Throws a synthetic exception to exercise processing failure recovery.
        /// </summary>
        Failure = 1,

        /// <summary>
        /// Waits for the caller to cancel extraction.
        /// </summary>
        WaitForCancellation = 2
    }

    /// <summary>
    /// Provides deterministic failure and cancellation behavior at the
    /// document-extraction boundary without replacing the integration pipeline.
    /// </summary>
    private sealed class ControlledDocumentTextExtractor
        : IDocumentTextExtractor
    {
        /// <summary>
        /// Signals that extraction has reached the controlled wait state.
        /// </summary>
        private readonly TaskCompletionSource<bool> _extractionStarted =
            new(
                TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Contains the selected deterministic extractor behavior.
        /// </summary>
        private readonly ExtractorBehavior _behavior;

        /// <summary>
        /// Initializes the controlled extractor for one failure or cancellation scenario.
        /// </summary>
        /// <param name="behavior">The deterministic behavior for the extraction operation.</param>
        public ControlledDocumentTextExtractor(
            ExtractorBehavior behavior)
        {
            if (!Enum.IsDefined(behavior))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(behavior),
                    behavior,
                    "The controlled extractor behavior is not supported.");
            }

            _behavior = behavior;
        }

        /// <summary>
        /// Gets the stable extractor rule version used by this test double.
        /// </summary>
        public string RuleVersion =>
            "integration-controlled-extractor-v1";

        /// <summary>
        /// Determines whether the extractor supports the supplied TXT filename.
        /// </summary>
        /// <param name="fileName">The filename whose extension is evaluated.</param>
        /// <returns><see langword="true"/> when the filename has a TXT extension.</returns>
        public bool CanExtract(string fileName)
        {
            return string.Equals(
                Path.GetExtension(fileName),
                ".txt",
                StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// Executes the configured deterministic failure or cancellation behavior.
        /// </summary>
        /// <param name="documentStream">The decrypted document stream supplied by the real pipeline.</param>
        /// <param name="fileName">The source filename.</param>
        /// <param name="cancellationToken">The cancellation token supplied by the processing handler.</param>
        /// <returns>A task that always terminates through the selected test behavior.</returns>
        /// <exception cref="InvalidOperationException">The selected behavior represents a processing failure.</exception>
        /// <exception cref="OperationCanceledException">The selected cancellation behavior observes cancellation.</exception>
        public async Task<DocumentTextExtractionResult> ExtractAsync(
            Stream documentStream,
            string fileName,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(documentStream);
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

            cancellationToken.ThrowIfCancellationRequested();

            if (_behavior == ExtractorBehavior.Failure)
            {
                throw new InvalidOperationException(
                    RawFailureMessage);
            }

            _extractionStarted.TrySetResult(true);

            await Task.Delay(
                Timeout.InfiniteTimeSpan,
                cancellationToken);

            throw new InvalidOperationException(
                "The controlled extraction cancellation was not observed.");
        }

        /// <summary>
        /// Waits until the controlled extraction operation has started.
        /// </summary>
        /// <returns>A task completed when the extractor reaches its cancellation wait.</returns>
        public Task WaitUntilExtractionStartedAsync()
        {
            return _extractionStarted.Task;
        }
    }

    /// <summary>
    /// Coordinates two processing attempts so that the older attempt fails
    /// after the newer attempt has completed production text extraction.
    /// </summary>
    private sealed class SupersedingDocumentTextExtractor
        : IDocumentTextExtractor
    {
        /// <summary>
        /// Signals that the older attempt has reached extraction.
        /// </summary>
        private readonly TaskCompletionSource<bool> _firstAttemptStarted =
            new(
                TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Releases the older attempt after the newer attempt publishes successfully.
        /// </summary>
        private readonly TaskCompletionSource<bool> _releaseFirstAttempt =
            new(
                TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Performs the successful newer extraction using the production implementation.
        /// </summary>
        private readonly TextDocumentTextExtractor _productionExtractor =
            new();

        /// <summary>
        /// Tracks the order in which the processing attempts reach extraction.
        /// </summary>
        private int _extractionCallCount;

        /// <summary>
        /// Gets the controlled extractor rule version used by this concurrency scenario.
        /// </summary>
        public string RuleVersion =>
            "integration-superseding-extractor-v1";

        /// <summary>
        /// Determines whether the extractor supports the supplied TXT filename.
        /// </summary>
        /// <param name="fileName">The filename whose extension is evaluated.</param>
        /// <returns><see langword="true"/> when the filename has a TXT extension.</returns>
        public bool CanExtract(string fileName)
        {
            return _productionExtractor.CanExtract(
                fileName);
        }

        /// <summary>
        /// Holds the older attempt and delegates the newer attempt to
        /// the production text extractor.
        /// </summary>
        /// <param name="documentStream">The decrypted document stream supplied by the real pipeline.</param>
        /// <param name="fileName">The original document filename.</param>
        /// <param name="cancellationToken">The cancellation token for the current attempt.</param>
        /// <returns>The production extraction result for the newer attempt.</returns>
        /// <exception cref="InvalidOperationException">The released older attempt deliberately fails.</exception>
        public async Task<DocumentTextExtractionResult> ExtractAsync(
            Stream documentStream,
            string fileName,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(documentStream);
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

            cancellationToken.ThrowIfCancellationRequested();

            int extractionCall =
                Interlocked.Increment(
                    ref _extractionCallCount);

            if (extractionCall == 1)
            {
                _firstAttemptStarted.TrySetResult(true);

                await _releaseFirstAttempt.Task.WaitAsync(
                    cancellationToken);

                throw new InvalidOperationException(
                    RawFailureMessage);
            }

            if (extractionCall == 2)
            {
                return await _productionExtractor.ExtractAsync(
                    documentStream,
                    fileName,
                    cancellationToken);
            }

            throw new InvalidOperationException(
                "The superseding extractor received an unexpected additional call.");
        }

        /// <summary>
        /// Waits until the older processing attempt has entered extraction.
        /// </summary>
        /// <returns>A task completed when the older attempt is blocked.</returns>
        public Task WaitUntilFirstAttemptStartedAsync()
        {
            return _firstAttemptStarted.Task;
        }

        /// <summary>
        /// Releases the older processing attempt so its stale publication is exercised.
        /// </summary>
        public void ReleaseFirstAttempt()
        {
            _releaseFirstAttempt.TrySetResult(true);
        }
    }

    /// <summary>
    /// Owns an isolated synthetic vault, SQLite database, and encryption key
    /// for one integration test.
    /// </summary>
    private sealed class IntegrationTestWorkspace : IAsyncDisposable
    {
        /// <summary>
        /// Contains synthetic key material owned by this workspace.
        /// </summary>
        private readonly byte[] _encryptionKey;

        /// <summary>
        /// Initializes a workspace with its unique directory and key.
        /// </summary>
        /// <param name="rootDirectory">The directory owned by the workspace.</param>
        /// <param name="encryptionKey">The synthetic encryption key for the test vault.</param>
        private IntegrationTestWorkspace(
            string rootDirectory,
            byte[] encryptionKey)
        {
            RootDirectory =
                rootDirectory;

            DatabasePath =
                Path.Combine(
                    rootDirectory,
                    "DeskVault.db");

            _encryptionKey =
                encryptionKey;
        }

        /// <summary>
        /// Gets the isolated root directory for the vault and source files.
        /// </summary>
        public string RootDirectory { get; }

        /// <summary>
        /// Gets the SQLite database path.
        /// </summary>
        public string DatabasePath { get; }

        /// <summary>
        /// Gets the synthetic encryption key supplied to the integration harness.
        /// </summary>
        public byte[] EncryptionKey =>
            _encryptionKey;

        /// <summary>
        /// Creates a unique integration workspace beneath the repository review directory.
        /// </summary>
        /// <returns>The owner of the newly created workspace.</returns>
        public static IntegrationTestWorkspace Create()
        {
            string repositoryRoot =
                FindRepositoryRoot();

            string reviewRoot =
                Path.Combine(
                    repositoryRoot,
                    "_task-review",
                    "integration",
                    nameof(DocumentProcessingOutcomeIntegrationTests));

            Directory.CreateDirectory(reviewRoot);

            string rootDirectory =
                Path.Combine(
                    reviewRoot,
                    Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(rootDirectory);

            return new IntegrationTestWorkspace(
                rootDirectory,
                RandomNumberGenerator.GetBytes(32));
        }

        /// <summary>
        /// Clears synthetic key material and removes the isolated directory.
        /// </summary>
        /// <returns>A completed asynchronous disposal operation.</returns>
        public ValueTask DisposeAsync()
        {
            CryptographicOperations.ZeroMemory(
                _encryptionKey);

            if (Directory.Exists(RootDirectory))
            {
                Directory.Delete(
                    RootDirectory,
                    recursive: true);
            }

            return ValueTask.CompletedTask;
        }

        /// <summary>
        /// Locates the repository root using the solution file from the
        /// current working directory or test application base directory.
        /// </summary>
        /// <returns>The absolute repository root path.</returns>
        /// <exception cref="DirectoryNotFoundException">
        /// The solution file could not be found from either starting directory.
        /// </exception>
        private static string FindRepositoryRoot()
        {
            string[] startingPaths =
            [
                Directory.GetCurrentDirectory(),
                AppContext.BaseDirectory
            ];

            foreach (string startingPath in startingPaths)
            {
                DirectoryInfo? currentDirectory =
                    new(startingPath);

                while (currentDirectory is not null)
                {
                    string solutionPath =
                        Path.Combine(
                            currentDirectory.FullName,
                            "DeskVault.slnx");

                    if (File.Exists(solutionPath))
                    {
                        return currentDirectory.FullName;
                    }

                    currentDirectory =
                        currentDirectory.Parent;
                }
            }

            throw new DirectoryNotFoundException(
                "The DeskVault repository root could not be located from the integration-test process directories.");
        }
    }
}