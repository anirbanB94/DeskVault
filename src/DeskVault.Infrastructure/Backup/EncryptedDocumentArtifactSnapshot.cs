namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Describes an encrypted document artifact captured for a vault backup.
/// </summary>
/// <remarks>
/// The recorded digest and length describe the encrypted artifact bytes,
/// not decrypted document content. The relative path is rooted at the
/// backup directory and uses the canonical backup component naming scheme.
/// </remarks>
public sealed record EncryptedDocumentArtifactSnapshot
{
    /// <summary>
    /// Initializes metadata for one successfully captured document artifact.
    /// </summary>
    /// <param name="documentId">
    /// The identity of the document represented by the database snapshot.
    /// </param>
    /// <param name="relativePath">
    /// The canonical component path within the backup directory.
    /// </param>
    /// <param name="length">
    /// The number of encrypted bytes captured.
    /// </param>
    /// <param name="sha256Hash">
    /// The uppercase hexadecimal SHA-256 digest of the encrypted bytes.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when an identity, path, length or digest is invalid.
    /// </exception>
    public EncryptedDocumentArtifactSnapshot(
        Guid documentId,
        string relativePath,
        long length,
        string sha256Hash)
    {
        if (documentId == Guid.Empty)
        {
            throw new ArgumentException(
                "The document identity must not be empty.",
                nameof(documentId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(
            relativePath);

        if (length <= 0)
        {
            throw new ArgumentException(
                "The encrypted artifact length must be positive.",
                nameof(length));
        }

        if (sha256Hash is null ||
            sha256Hash.Length != 64 ||
            !sha256Hash.All(char.IsAsciiHexDigit))
        {
            throw new ArgumentException(
                "The encrypted artifact SHA-256 digest is invalid.",
                nameof(sha256Hash));
        }

        DocumentId = documentId;
        RelativePath = relativePath;
        Length = length;
        Sha256Hash = sha256Hash;
    }

    /// <summary>
    /// Gets the canonical identity of the captured document.
    /// </summary>
    public Guid DocumentId { get; }

    /// <summary>
    /// Gets the canonical relative component path within the backup.
    /// </summary>
    public string RelativePath { get; }

    /// <summary>
    /// Gets the number of encrypted bytes captured.
    /// </summary>
    public long Length { get; }

    /// <summary>
    /// Gets the uppercase hexadecimal SHA-256 digest of the encrypted bytes.
    /// </summary>
    public string Sha256Hash { get; }
}
