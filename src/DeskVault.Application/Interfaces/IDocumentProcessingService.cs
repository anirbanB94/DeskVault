using DeskVault.Application.Documents.Processing;

namespace DeskVault.Application.Interfaces;

/// <summary>
/// Defines the Application boundary for executing document processing.
/// </summary>
/// <remarks>
/// The original exception-based operation remains available for existing
/// consumers. Consumers that require a stable processing result should use
/// <see cref="ProcessWithOutcomeAsync"/>.
/// </remarks>
public interface IDocumentProcessingService
{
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
    /// <exception cref="OperationCanceledException">
    /// The operation was cancelled.
    /// </exception>
    /// <remarks>
    /// This operation is retained for existing consumers. New presentation
    /// integrations that need a safe document-processing outcome should use
    /// <see cref="ProcessWithOutcomeAsync"/>.
    /// </remarks>
    Task ProcessAsync(
        Guid documentId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Processes a document and returns its safe Application-facing outcome
    /// when the handler completes normally.
    /// </summary>
    /// <param name="documentId">
    /// The identifier of the document to process.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the processing operation.
    /// </param>
    /// <returns>
    /// A successful or document-not-found outcome from the processing handler.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// The operation was cancelled. Cancellation is propagated unchanged.
    /// </exception>
    /// <exception cref="Exception">
    /// A processing failure occurred. The original exception is propagated
    /// after the handler has performed its existing lifecycle recovery or
    /// failure-state publication.
    /// </exception>
    /// <remarks>
    /// This operation does not catch or translate processing exceptions.
    /// Consumers may use <see cref="DocumentProcessingOutcomeMapper"/> to
    /// obtain safe diagnostic information while preserving exception flow.
    /// </remarks>
    Task<DocumentProcessingOutcome> ProcessWithOutcomeAsync(
        Guid documentId,
        CancellationToken cancellationToken = default);
}
