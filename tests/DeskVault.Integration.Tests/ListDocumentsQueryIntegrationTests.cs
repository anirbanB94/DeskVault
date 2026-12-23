using DeskVault.Application.Documents.Queries.GetDocument;
using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Domain.Documents;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies that the document-list Application query exposes authoritative
/// lifecycle, processing, and KeywordSearch availability state persisted by SQLite.
/// </summary>
public sealed class ListDocumentsQueryIntegrationTests
{
    /// <summary>
    /// Verifies that independent persisted document states are projected by the
    /// list query and remain consistent with the document-detail query.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenSqliteContainsIndependentDocumentStates_ProjectsKeywordSearchAndMatchesDocumentDetails()
    {
        // Arrange
        string rootDirectory =
            CreateRootDirectory();

        byte[] encryptionKey =
            RandomNumberGenerator.GetBytes(32);

        try
        {
            string databasePath =
                Path.Combine(
                    rootDirectory,
                    "DeskVault.db");

            await using var harness =
                new DocumentPipelineTestHarness(
                    rootDirectory,
                    databasePath,
                    encryptionKey);

            IReadOnlyList<Document> expectedDocuments =
                CreateDocuments(
                    rootDirectory);

            foreach (Document document in expectedDocuments)
            {
                await harness.PersistDocumentAsync(
                    document);
            }

            // Act
            IReadOnlyList<ListDocumentResult> listResults =
                await harness.ListDocumentsHandler.HandleAsync(
                    new ListDocumentsQuery(),
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(
                expectedDocuments.Count,
                listResults.Count);

            string[] expectedPublicProperties =
            [
                "FileName",
                "Id",
                "ImportedAt",
                "KeywordSearchAvailability",
                "LifecycleState",
                "ProcessingState"
            ];

            string[] actualPublicProperties =
                [.. typeof(ListDocumentResult)
                    .GetProperties()
                    .Select(
                        property => property.Name)
                    .OrderBy(
                        name => name,
                        StringComparer.Ordinal)];

            Assert.Equal(
                expectedPublicProperties,
                actualPublicProperties);

            foreach (Document expectedDocument in expectedDocuments)
            {
                ListDocumentResult listResult =
                    Assert.Single(
                        listResults,
                        result =>
                            result.Id == expectedDocument.Id);

                DocumentKnowledgeAvailability expectedKeywordSearchAvailability =
                    expectedDocument.GetKnowledgeAvailability(
                        DocumentKnowledgeRepresentationKind.KeywordSearch);

                Assert.Equal(
                    expectedDocument.FileName,
                    listResult.FileName);

                Assert.Equal(
                    expectedDocument.ImportedAt,
                    listResult.ImportedAt);

                Assert.Equal(
                    expectedDocument.LifecycleState,
                    listResult.LifecycleState);

                Assert.Equal(
                    expectedDocument.ProcessingState,
                    listResult.ProcessingState);

                Assert.Equal(
                    expectedKeywordSearchAvailability,
                    listResult.KeywordSearchAvailability);

                GetDocumentResult detailResult =
                    await harness.GetDocumentHandler.HandleAsync(
                        new GetDocumentQuery(expectedDocument.Id),
                        TestContext.Current.CancellationToken);

                Assert.Equal(
                    listResult.Id,
                    detailResult.Id);

                Assert.Equal(
                    listResult.FileName,
                    detailResult.FileName);

                Assert.Equal(
                    listResult.ImportedAt,
                    detailResult.ImportedAt);

                Assert.Equal(
                    listResult.LifecycleState,
                    detailResult.LifecycleState);

                Assert.Equal(
                    listResult.ProcessingState,
                    detailResult.ProcessingState);

                DocumentKnowledgeAvailability detailKeywordSearchAvailability =
                    Assert.Single(
                        detailResult.KnowledgeAvailability,
                        availability =>
                            availability.Representation ==
                            DocumentKnowledgeRepresentationKind.KeywordSearch);

                Assert.Equal(
                    listResult.KeywordSearchAvailability,
                    detailKeywordSearchAvailability);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                encryptionKey);

            DeleteRootDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Creates documents with distinct lifecycle, processing, and
    /// KeywordSearch availability combinations for persistence verification.
    /// </summary>
    /// <param name="rootDirectory">The isolated integration-test root directory.</param>
    /// <returns>The documents to persist and retrieve through the Application queries.</returns>
    private static IReadOnlyList<Document> CreateDocuments(
        string rootDirectory)
    {
        DateTime importedAt =
            DateTime.UtcNow;

        return
        [
            CreateDocument(
                rootDirectory,
                "never-processed.txt",
                importedAt,
                DocumentStatus.Imported,
                DocumentLifecycleState.Active,
                DocumentProcessingState.NeverProcessed,
                0L,
                0L,
                DocumentKnowledgeAvailabilityState.Unavailable,
                null),

            CreateDocument(
                rootDirectory,
                "failed-without-previous-knowledge.txt",
                importedAt.AddMinutes(-1),
                DocumentStatus.Failed,
                DocumentLifecycleState.Active,
                DocumentProcessingState.Failed,
                1L,
                0L,
                DocumentKnowledgeAvailabilityState.Failed,
                null),

            CreateDocument(
                rootDirectory,
                "failed-with-stale-knowledge.txt",
                importedAt.AddMinutes(-2),
                DocumentStatus.Archived,
                DocumentLifecycleState.Archived,
                DocumentProcessingState.Failed,
                8L,
                7L,
                DocumentKnowledgeAvailabilityState.Stale,
                7L),

            CreateDocument(
                rootDirectory,
                "cancelled-with-stale-knowledge.txt",
                importedAt.AddMinutes(-3),
                DocumentStatus.Failed,
                DocumentLifecycleState.Active,
                DocumentProcessingState.Cancelled,
                5L,
                4L,
                DocumentKnowledgeAvailabilityState.Stale,
                4L),

            CreateDocument(
                rootDirectory,
                "processing-with-stale-knowledge.txt",
                importedAt.AddMinutes(-4),
                DocumentStatus.Processing,
                DocumentLifecycleState.Active,
                DocumentProcessingState.Processing,
                10L,
                9L,
                DocumentKnowledgeAvailabilityState.Stale,
                9L),

            CreateDocument(
                rootDirectory,
                "archived-with-available-knowledge.txt",
                importedAt.AddMinutes(-5),
                DocumentStatus.Archived,
                DocumentLifecycleState.Archived,
                DocumentProcessingState.Succeeded,
                11L,
                11L,
                DocumentKnowledgeAvailabilityState.Available,
                11L),

            CreateDocument(
                rootDirectory,
                "successful-processing-with-failed-keyword-search.txt",
                importedAt.AddMinutes(-6),
                DocumentStatus.Available,
                DocumentLifecycleState.Active,
                DocumentProcessingState.Succeeded,
                12L,
                12L,
                DocumentKnowledgeAvailabilityState.Failed,
                null)
        ];
    }

    /// <summary>
    /// Restores a document with the supplied independent state values
    /// and one KeywordSearch availability entry.
    /// </summary>
    /// <param name="rootDirectory">The isolated integration-test root directory.</param>
    /// <param name="fileName">The document file name.</param>
    /// <param name="importedAt">The document import timestamp.</param>
    /// <param name="legacyStatus">The legacy document status persisted for compatibility.</param>
    /// <param name="lifecycleState">The authoritative document lifecycle state.</param>
    /// <param name="processingState">The authoritative document processing state.</param>
    /// <param name="processingGeneration">The current processing generation.</param>
    /// <param name="lastSuccessfulProcessingGeneration">The last successful processing generation.</param>
    /// <param name="availabilityState">The KeywordSearch availability state.</param>
    /// <param name="lastAvailableProcessingGeneration">The generation associated with available or stale knowledge, when applicable.</param>
    /// <returns>The restored document aggregate.</returns>
    private static Document CreateDocument(
        string rootDirectory,
        string fileName,
        DateTime importedAt,
        DocumentStatus legacyStatus,
        DocumentLifecycleState lifecycleState,
        DocumentProcessingState processingState,
        long processingGeneration,
        long lastSuccessfulProcessingGeneration,
        DocumentKnowledgeAvailabilityState availabilityState,
        long? lastAvailableProcessingGeneration)
    {
        string sha256Hash =
            Convert.ToHexString(
                SHA256.HashData(
                    Encoding.UTF8.GetBytes(fileName)));

        string storedFilePath =
            Path.Combine(
                rootDirectory,
                fileName + ".encrypted");

        return Document.Restore(
            id: Guid.NewGuid(),
            fileName: fileName,
            displayName: Path.GetFileNameWithoutExtension(fileName),
            sha256Hash: sha256Hash,
            storedFilePath: storedFilePath,
            importedAt: importedAt,
            status: legacyStatus,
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
    /// Creates a unique temporary directory for the integration-test database.
    /// </summary>
    /// <returns>The created temporary directory path.</returns>
    private static string CreateRootDirectory()
    {
        string rootDirectory =
            Path.Combine(
                Path.GetTempPath(),
                "DeskVaultIntegrationTests",
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(
            rootDirectory);

        return rootDirectory;
    }

    /// <summary>
    /// Deletes the temporary integration-test directory and its contents.
    /// </summary>
    /// <param name="rootDirectory">The temporary directory to remove.</param>
    private static void DeleteRootDirectory(
        string rootDirectory)
    {
        if (Directory.Exists(
                rootDirectory))
        {
            Directory.Delete(
                rootDirectory,
                recursive: true);
        }
    }
}
