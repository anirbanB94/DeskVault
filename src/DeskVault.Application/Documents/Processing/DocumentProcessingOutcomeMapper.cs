using DeskVault.Application.Documents.Commands.ProcessDocument;
using DeskVault.Application.Documents.Exceptions;

namespace DeskVault.Application.Documents.Processing;

/// <summary>
/// Translates existing processing results and exceptions into the stable
/// Application-facing document-processing outcome contract.
/// </summary>
/// <remarks>
/// This mapper is deliberately stateless. It does not execute processing,
/// publish lifecycle state, recover cancellation, retry operations, or alter
/// exception propagation. A caller that maps an exception must preserve the
/// exception flow required by the processing lifecycle.
/// </remarks>
public static class DocumentProcessingOutcomeMapper
{
    /// <summary>
    /// Diagnostic used when the requested document record cannot be resolved.
    /// </summary>
    private static readonly DocumentProcessingDiagnostic DocumentNotFoundDiagnostic =
        new(
            DocumentProcessingDiagnosticCode.DocumentNotFound,
            "The document could not be found for processing.",
            "Refresh the document list and try again. If the document is still listed, verify that it remains available in the vault.");

    /// <summary>
    /// Diagnostic used when processing exceeds a configured byte limit.
    /// </summary>
    private static readonly DocumentProcessingDiagnostic ResourceLimitDiagnostic =
        new(
            DocumentProcessingDiagnosticCode.ResourceLimitExceeded,
            "The document exceeds the configured processing size limit.",
            "Use a smaller document or ask an administrator to review the processing size limit.");

    /// <summary>
    /// Diagnostic used when extraction exceeds a configured structural limit.
    /// </summary>
    private static readonly DocumentProcessingDiagnostic StructureLimitDiagnostic =
        new(
            DocumentProcessingDiagnosticCode.StructureLimitExceeded,
            "The document exceeds a structural limit supported by processing.",
            "Try a simplified version of the document. If the issue persists, contact support.");

    /// <summary>
    /// Diagnostic used when document-content integrity cannot be verified.
    /// </summary>
    private static readonly DocumentProcessingDiagnostic ContentIntegrityDiagnostic =
        new(
            DocumentProcessingDiagnosticCode.ContentIntegrityFailure,
            "The document content could not be verified, so processing was not completed.",
            "Re-import the original document from a trusted source before trying again.");

    /// <summary>
    /// Diagnostic used for processing exceptions without a supported specific
    /// classification.
    /// </summary>
    private static readonly DocumentProcessingDiagnostic ProcessingFailedDiagnostic =
        new(
            DocumentProcessingDiagnosticCode.ProcessingFailed,
            "The document could not be processed because an unexpected error occurred.",
            "Try processing again. If the issue persists, contact support.");

    /// <summary>
    /// Diagnostic used when processing is cancelled.
    /// </summary>
    private static readonly DocumentProcessingDiagnostic ProcessingCancelledDiagnostic =
        new(
            DocumentProcessingDiagnosticCode.ProcessingCancelled,
            "Document processing was cancelled.",
            "Start processing again when ready.");

    /// <summary>
    /// Diagnostic used when an older processing attempt loses authority.
    /// </summary>
    private static readonly DocumentProcessingDiagnostic ProcessingSupersededDiagnostic =
        new(
            DocumentProcessingDiagnosticCode.ProcessingSuperseded,
            "This processing attempt was superseded by a newer attempt.",
            "Refresh the document status to view the current processing result.");

    /// <summary>
    /// Maps the existing processing-handler result to an Application outcome.
    /// </summary>
    /// <param name="result">
    /// The result returned by <see cref="ProcessDocumentHandler"/>.
    /// </param>
    /// <returns>
    /// The corresponding safe Application-facing outcome.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The result is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The result contains an unsupported status.
    /// </exception>
    public static DocumentProcessingOutcome FromResult(
        ProcessDocumentResult result)
    {
        ArgumentNullException.ThrowIfNull(result);

        return result.Status switch
        {
            ProcessDocumentResultStatus.Success =>
                new DocumentProcessingOutcome(
                    DocumentProcessingOutcomeStatus.Succeeded),

            ProcessDocumentResultStatus.NotFound =>
                new DocumentProcessingOutcome(
                    DocumentProcessingOutcomeStatus.NotFound,
                    DocumentNotFoundDiagnostic),

            _ =>
                throw new ArgumentOutOfRangeException(
                    nameof(result),
                    result.Status,
                    "The processing result contains an unsupported status.")
        };
    }

    /// <summary>
    /// Classifies a processing exception into a safe outcome without changing
    /// the exception or the caller's exception-propagation behavior.
    /// </summary>
    /// <param name="exception">
    /// The exception observed by the processing caller.
    /// </param>
    /// <returns>
    /// A controlled outcome and diagnostic classification.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The exception is null.
    /// </exception>
    /// <remarks>
    /// The mapper does not catch or suppress exceptions from the processing
    /// pipeline. Callers remain responsible for preserving durable failure
    /// publication, cancellation recovery, and generation-fencing semantics.
    ///
    /// A generic <see cref="NotSupportedException"/> is not treated as proof
    /// that the document format is unsupported. Extractors may use that
    /// exception for unsupported content structures or operations after a
    /// format has already been selected. Such failures use the safe generic
    /// processing diagnostic.
    /// </remarks>
    public static DocumentProcessingOutcome FromException(
        Exception exception)
    {
        ArgumentNullException.ThrowIfNull(exception);

        // Check generation fencing before its InvalidOperationException base
        // type so a superseded attempt is not described as a current failure.
        return exception switch
        {
            DocumentStaleProcessingGenerationException =>
                new DocumentProcessingOutcome(
                    DocumentProcessingOutcomeStatus.Superseded,
                    ProcessingSupersededDiagnostic),

            // Cancellation remains distinct from ordinary processing failure.
            OperationCanceledException =>
                new DocumentProcessingOutcome(
                    DocumentProcessingOutcomeStatus.Cancelled,
                    ProcessingCancelledDiagnostic),

            DocumentResourceLimitExceededException =>
                new DocumentProcessingOutcome(
                    DocumentProcessingOutcomeStatus.Failed,
                    ResourceLimitDiagnostic),

            DocumentStructureLimitExceededException =>
                new DocumentProcessingOutcome(
                    DocumentProcessingOutcomeStatus.Failed,
                    StructureLimitDiagnostic),

            DocumentContentIntegrityException =>
                new DocumentProcessingOutcome(
                    DocumentProcessingOutcomeStatus.Failed,
                    ContentIntegrityDiagnostic),

            // Other exceptions, including NotSupportedException, must not be
            // assigned a more specific diagnostic without reliable evidence.
            _ =>
                new DocumentProcessingOutcome(
                    DocumentProcessingOutcomeStatus.Failed,
                    ProcessingFailedDiagnostic)
        };
    }
}