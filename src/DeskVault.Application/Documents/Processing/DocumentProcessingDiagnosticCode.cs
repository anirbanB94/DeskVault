namespace DeskVault.Application.Documents.Processing;

/// <summary>
/// Identifies a safe, stable category of document-processing diagnostic.
/// </summary>
/// <remarks>
/// These numeric values and member names form part of the Application-facing
/// contract. Existing values must not be renumbered, renamed, or reused.
/// Presentation consumers should branch on this code rather than diagnostic
/// description text.
/// </remarks>
public enum DocumentProcessingDiagnosticCode
{
    /// <summary>
    /// The document record was not available to the processing operation.
    /// </summary>
    DocumentNotFound = 1,

    /// <summary>
    /// Processing exceeded a configured byte or resource limit.
    /// </summary>
    ResourceLimitExceeded = 2,

    /// <summary>
    /// Extraction exceeded a configured structural limit.
    /// </summary>
    StructureLimitExceeded = 3,

    /// <summary>
    /// The integrity of the document content could not be verified.
    /// </summary>
    ContentIntegrityFailure = 4,

    /// <summary>
    /// Processing failed for an unexpected or otherwise unclassified reason.
    /// </summary>
    ProcessingFailed = 5,

    /// <summary>
    /// Processing was cancelled.
    /// </summary>
    ProcessingCancelled = 6,

    /// <summary>
    /// The processing attempt was superseded by a newer attempt.
    /// </summary>
    ProcessingSuperseded = 7
}