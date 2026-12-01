namespace DeskVault.Application.Documents.Exceptions;

/// <summary>
/// Indicates that decrypted document content does not match its persisted
/// SHA-256 content identity.
/// </summary>
public sealed class DocumentContentIntegrityException : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the
    /// <see cref="DocumentContentIntegrityException"/> class.
    /// </summary>
    public DocumentContentIntegrityException()
        : base(
            "The decrypted document content does not match the persisted document content identity.")
    {
    }
}
