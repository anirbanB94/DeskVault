using DeskVault.Domain.Documents;

namespace DeskVault.Application.Documents.Queries.ListDocuments;

/// <summary>
/// Represents the document metadata and authoritative lifecycle,
/// processing, and KeywordSearch availability information returned
/// by the document-list query.
/// </summary>
/// <remarks>
/// This read-facing result excludes protected document content,
/// storage paths, persistence entities, and unrelated processing
/// implementation details.
/// </remarks>
public sealed record ListDocumentResult
{
    /// <summary>
    /// Initializes a document-list result with its authoritative
    /// lifecycle, processing, and KeywordSearch availability information.
    /// </summary>
    /// <param name="id">The unique document identifier.</param>
    /// <param name="fileName">The imported document filename.</param>
    /// <param name="importedAt">The document import timestamp.</param>
    /// <param name="lifecycleState">The authoritative document lifecycle state.</param>
    /// <param name="processingState">The authoritative processing execution state.</param>
    /// <param name="keywordSearchAvailability">
    /// The independently maintained KeywordSearch availability,
    /// including its associated processing generation when applicable.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The KeywordSearch availability value is <see langword="null"/>.
    /// </exception>
    public ListDocumentResult(
        Guid id,
        string fileName,
        DateTime importedAt,
        DocumentLifecycleState lifecycleState,
        DocumentProcessingState processingState,
        DocumentKnowledgeAvailability keywordSearchAvailability)
    {
        ArgumentNullException.ThrowIfNull(keywordSearchAvailability);

        Id = id;
        FileName = fileName;
        ImportedAt = importedAt;
        LifecycleState = lifecycleState;
        ProcessingState = processingState;
        KeywordSearchAvailability = keywordSearchAvailability;
    }

    /// <summary>
    /// Gets the unique document identifier.
    /// </summary>
    public Guid Id { get; }

    /// <summary>
    /// Gets the imported document filename.
    /// </summary>
    public string FileName { get; }

    /// <summary>
    /// Gets the document import timestamp.
    /// </summary>
    public DateTime ImportedAt { get; }

    /// <summary>
    /// Gets the authoritative document lifecycle state.
    /// </summary>
    public DocumentLifecycleState LifecycleState { get; }

    /// <summary>
    /// Gets the authoritative document-processing execution state.
    /// </summary>
    public DocumentProcessingState ProcessingState { get; }

    /// <summary>
    /// Gets the independently maintained KeywordSearch availability,
    /// including the generation associated with available or stale knowledge.
    /// </summary>
    public DocumentKnowledgeAvailability KeywordSearchAvailability { get; }
}