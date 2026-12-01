namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Defines the canonical relative locations of the logical components
/// contained in a DeskVault backup set.
/// </summary>
public static class VaultBackupComponentPaths
{
    /// <summary>
    /// Gets the canonical relative path of the encrypted database snapshot.
    /// </summary>
    public const string DatabaseSnapshot =
        "Database/DeskVault.db";

    /// <summary>
    /// Gets the canonical relative path of the protected document-encryption key.
    /// </summary>
    public const string DocumentEncryptionKeyRecovery =
        "Security/master.key";

    /// <summary>
    /// Gets the canonical relative path of the protected database-encryption key.
    /// </summary>
    public const string DatabaseEncryptionKeyRecovery =
        "Security/database.key";

    /// <summary>
    /// Creates the canonical relative path for an encrypted document artifact.
    /// </summary>
    /// <param name="documentId">
    /// The authoritative document identity from the database snapshot.
    /// </param>
    /// <returns>
    /// The canonical relative path using the document identity and
    /// the <c>.dvault</c> extension.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when <paramref name="documentId"/> is empty.
    /// </exception>
    public static string GetDocumentArtifactPath(
        Guid documentId)
    {
        if (documentId == Guid.Empty)
        {
            throw new ArgumentException(
                "A document identity must not be empty.",
                nameof(documentId));
        }

        return $"Documents/{documentId:N}.dvault";
    }
}
