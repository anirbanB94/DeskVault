namespace DeskVault.Application.Documents.Exceptions;

/// <summary>
/// Indicates that document content changed during import and no longer
/// matches the SHA-256 content hash calculated for the source.
/// </summary>
public sealed class DocumentImportContentMismatchException
    : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the
    /// <see cref="DocumentImportContentMismatchException"/> class.
    /// </summary>
    public DocumentImportContentMismatchException()
        : base(
            "The document content changed during import and no longer matches the calculated content hash.")
    {
    }
}
