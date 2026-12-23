namespace DeskVault.Application.Documents.Processing;

/// <summary>
/// Identifies the outcome of a document-processing operation without exposing
/// processing implementation details to presentation consumers.
/// </summary>
/// <remarks>
/// These numeric values and member names form part of the Application-facing
/// contract. Existing values must not be renumbered, renamed, or reused.
/// </remarks>
public enum DocumentProcessingOutcomeStatus
{
    /// <summary>
    /// The document-processing operation completed successfully.
    /// </summary>
    Succeeded = 1,

    /// <summary>
    /// The document record could not be resolved for processing.
    /// </summary>
    NotFound = 2,

    /// <summary>
    /// Processing did not complete because an error occurred.
    /// </summary>
    Failed = 3,

    /// <summary>
    /// Processing was cancelled and must retain its cancellation semantics.
    /// </summary>
    Cancelled = 4,

    /// <summary>
    /// The processing attempt was superseded by a newer authoritative attempt.
    /// </summary>
    Superseded = 5
}