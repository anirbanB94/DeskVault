namespace DeskVault.Application.Documents.Processing;

/// <summary>
/// Represents the safe Application-facing outcome of a document-processing
/// operation.
/// </summary>
/// <remarks>
/// Successful outcomes do not carry a diagnostic. Every non-success outcome
/// carries a controlled diagnostic. The contract does not own processing
/// execution, persistence, retries, cancellation recovery, or lifecycle state.
/// </remarks>
public sealed record DocumentProcessingOutcome
{
    /// <summary>
    /// Initializes a document-processing outcome.
    /// </summary>
    /// <param name="status">
    /// The outcome classification.
    /// </param>
    /// <param name="diagnostic">
    /// Controlled diagnostic information for a non-success outcome.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The outcome status is not defined.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// A successful outcome contains a diagnostic, or a non-success outcome
    /// does not contain one.
    /// </exception>
    internal DocumentProcessingOutcome(
        DocumentProcessingOutcomeStatus status,
        DocumentProcessingDiagnostic? diagnostic = null)
    {
        if (!Enum.IsDefined(status))
        {
            throw new ArgumentOutOfRangeException(
                nameof(status),
                status,
                "The document-processing outcome status is not defined.");
        }

        // A diagnostic is mandatory for every non-success outcome. This keeps
        // presentation consumers from having to invent missing failure text.
        if ((status == DocumentProcessingOutcomeStatus.Succeeded) !=
            (diagnostic is null))
        {
            throw new ArgumentException(
                "A successful outcome must not contain a diagnostic, and every non-success outcome must contain one.",
                nameof(diagnostic));
        }

        Status = status;
        Diagnostic = diagnostic;
    }

    /// <summary>
    /// Gets the document-processing outcome classification.
    /// </summary>
    public DocumentProcessingOutcomeStatus Status { get; }

    /// <summary>
    /// Gets the safe diagnostic associated with a non-success outcome.
    /// </summary>
    public DocumentProcessingDiagnostic? Diagnostic { get; }
}