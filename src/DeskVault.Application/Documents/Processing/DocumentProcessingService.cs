using DeskVault.Application.Documents.Commands.ProcessDocument;
using DeskVault.Application.Interfaces;

namespace DeskVault.Application.Documents.Processing;

/// <summary>
/// Provides the Application service boundary for document-processing
/// operations.
/// </summary>
/// <remarks>
/// This service delegates execution to <see cref="ProcessDocumentHandler"/>.
/// It does not own processing lifecycle transitions, failure persistence,
/// cancellation recovery, generation fencing, or retry behavior.
/// </remarks>
public sealed class DocumentProcessingService
    : IDocumentProcessingService
{
    private readonly ProcessDocumentHandler _handler;

    /// <summary>
    /// Initializes the processing service with its processing handler.
    /// </summary>
    /// <param name="handler">
    /// The handler responsible for document-processing execution.
    /// </param>
    public DocumentProcessingService(
        ProcessDocumentHandler handler)
    {
        _handler = handler;
    }

    /// <summary>
    /// Processes a document using the existing exception-based operation
    /// contract.
    /// </summary>
    /// <param name="documentId">
    /// The identifier of the document to process.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the processing operation.
    /// </param>
    /// <returns>
    /// A task representing the processing operation.
    /// </returns>
    /// <exception cref="FileNotFoundException">
    /// The document record could not be found.
    /// </exception>
    /// <remarks>
    /// The existing not-found exception behavior is retained for consumers
    /// that have not yet adopted the typed outcome operation.
    /// </remarks>
    public async Task ProcessAsync(
        Guid documentId,
        CancellationToken cancellationToken = default)
    {
        ProcessDocumentResult result =
            await ExecuteProcessingAsync(
                documentId,
                cancellationToken);

        if (result.Status ==
            ProcessDocumentResultStatus.NotFound)
        {
            // Retain the existing exception contract for current callers.
            throw new FileNotFoundException(
                result.Description);
        }
    }

    /// <summary>
    /// Processes a document and maps a normal handler result into the safe
    /// Application-facing outcome contract.
    /// </summary>
    /// <param name="documentId">
    /// The identifier of the document to process.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the processing operation.
    /// </param>
    /// <returns>
    /// The mapped success or document-not-found outcome.
    /// </returns>
    /// <remarks>
    /// Processing exceptions and cancellation are deliberately not caught.
    /// The handler remains responsible for publishing durable failure state
    /// and recovering cancellation before the original exception propagates.
    /// </remarks>
    public async Task<DocumentProcessingOutcome> ProcessWithOutcomeAsync(
        Guid documentId,
        CancellationToken cancellationToken = default)
    {
        ProcessDocumentResult result =
            await ExecuteProcessingAsync(
                documentId,
                cancellationToken);

        return DocumentProcessingOutcomeMapper.FromResult(
            result);
    }

    /// <summary>
    /// Executes the existing processing handler for the specified document.
    /// </summary>
    /// <param name="documentId">
    /// The identifier of the document to process.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the processing operation.
    /// </param>
    /// <returns>
    /// The processing-handler result before Application-facing outcome mapping.
    /// </returns>
    /// <remarks>
    /// This private boundary keeps both service operations on the same
    /// processing execution path.
    /// </remarks>
    private Task<ProcessDocumentResult> ExecuteProcessingAsync(
        Guid documentId,
        CancellationToken cancellationToken)
    {
        return _handler.HandleAsync(
            new ProcessDocumentCommand(documentId),
            cancellationToken);
    }
}
