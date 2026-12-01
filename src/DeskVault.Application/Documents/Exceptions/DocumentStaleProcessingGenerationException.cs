namespace DeskVault.Application.Documents.Exceptions;

/// <summary>
/// Indicates that a document-processing operation attempted to publish
/// state using a processing generation that is no longer current.
/// </summary>
/// <remarks>
/// Generation fencing prevents a stale processing operation from replacing
/// state published by a newer processing attempt.
/// </remarks>
public sealed class DocumentStaleProcessingGenerationException
    : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the
    /// <see cref="DocumentStaleProcessingGenerationException"/> class.
    /// </summary>
    /// <param name="documentId">
    /// The identifier of the document being processed.
    /// </param>
    /// <param name="processingGeneration">
    /// The processing generation associated with the stale operation.
    /// </param>
    /// <param name="currentGeneration">
    /// The current processing generation for the document.
    /// </param>
    public DocumentStaleProcessingGenerationException(
        Guid documentId,
        long processingGeneration,
        long currentGeneration)
        : base(
            $"Processing generation '{processingGeneration}' for document '{documentId}' is stale. " +
            $"The current generation is '{currentGeneration}'.")
    {
        DocumentId = documentId;
        ProcessingGeneration = processingGeneration;
        CurrentGeneration = currentGeneration;
    }

    /// <summary>
    /// Gets the identifier of the document being processed.
    /// </summary>
    public Guid DocumentId { get; }

    /// <summary>
    /// Gets the processing generation associated with the stale operation.
    /// </summary>
    public long ProcessingGeneration { get; }

    /// <summary>
    /// Gets the current processing generation for the document.
    /// </summary>
    public long CurrentGeneration { get; }
}
