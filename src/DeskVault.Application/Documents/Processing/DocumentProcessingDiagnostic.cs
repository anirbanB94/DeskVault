namespace DeskVault.Application.Documents.Processing;

/// <summary>
/// Provides controlled diagnostic information suitable for presentation
/// consumers without exposing raw processing exceptions or protected data.
/// </summary>
public sealed record DocumentProcessingDiagnostic
{
    /// <summary>
    /// Initializes a diagnostic with a stable category, safe description,
    /// and applicable next-action guidance.
    /// </summary>
    /// <param name="code">
    /// The stable diagnostic category used by presentation consumers.
    /// </param>
    /// <param name="description">
    /// A safe description that does not contain exception or document details.
    /// </param>
    /// <param name="nextAction">
    /// Actionable guidance that does not expose internal implementation details.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The diagnostic code is not defined.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The description or next-action guidance is empty or consists only of
    /// white-space characters.
    /// </exception>
    internal DocumentProcessingDiagnostic(
        DocumentProcessingDiagnosticCode code,
        string description,
        string nextAction)
    {
        if (!Enum.IsDefined(code))
        {
            throw new ArgumentOutOfRangeException(
                nameof(code),
                code,
                "The diagnostic code is not defined.");
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentException.ThrowIfNullOrWhiteSpace(nextAction);

        Code = code;
        Description = description;
        NextAction = nextAction;
    }

    /// <summary>
    /// Gets the stable diagnostic category.
    /// </summary>
    public DocumentProcessingDiagnosticCode Code { get; }

    /// <summary>
    /// Gets the safe description intended for presentation consumers.
    /// </summary>
    public string Description { get; }

    /// <summary>
    /// Gets the applicable next-action guidance.
    /// </summary>
    public string NextAction { get; }
}