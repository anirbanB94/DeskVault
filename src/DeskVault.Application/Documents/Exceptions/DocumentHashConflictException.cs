namespace DeskVault.Application.Documents.Exceptions;

/// <summary>
/// Indicates that a document could not be persisted because another
/// document already uses the same SHA-256 content hash.
/// </summary>
public sealed class DocumentHashConflictException
    : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the
    /// <see cref="DocumentHashConflictException"/> class.
    /// </summary>
    /// <param name="innerException">
    /// The underlying persistence exception raised for the content-hash
    /// uniqueness conflict.
    /// </param>
    public DocumentHashConflictException(
        Exception innerException)
        : base(
            "The document could not be persisted because another document with the same content hash already exists.",
            innerException)
    {
    }
}
