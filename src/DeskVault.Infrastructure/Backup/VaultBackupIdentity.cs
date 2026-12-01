using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Computes the stable logical identity of a protected DeskVault vault.
/// </summary>
/// <remarks>
/// The identity is derived from the document-encryption and database-encryption
/// key lineage identifiers.
///
/// The versioned domain separator prevents this identity calculation from
/// being confused with unrelated SHA-256 uses.
///
/// Key versions are deliberately excluded because they identify concrete
/// keys within a lineage rather than the logical vault itself.
///
/// This identifier is non-secret metadata. It does not authenticate a backup
/// or replace component-integrity validation.
/// </remarks>
public static class VaultBackupIdentity
{
    private const string IdentityDomain =
        "DeskVault.VaultBackupIdentity.v1";

    /// <summary>
    /// Computes the stable vault identity from its two key lineages.
    /// </summary>
    /// <param name="documentKeyId">
    /// The existing document-encryption key lineage identifier.
    /// </param>
    /// <param name="databaseKeyId">
    /// The existing database-encryption key lineage identifier.
    /// </param>
    /// <returns>
    /// An uppercase hexadecimal SHA-256 identity.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Either key-lineage identifier is empty.
    /// </exception>
    public static string Create(
        Guid documentKeyId,
        Guid databaseKeyId)
    {
        if (documentKeyId == Guid.Empty)
        {
            throw new ArgumentException(
                "The document key identity cannot be empty.",
                nameof(documentKeyId));
        }

        if (databaseKeyId == Guid.Empty)
        {
            throw new ArgumentException(
                "The database key identity cannot be empty.",
                nameof(databaseKeyId));
        }

        string canonicalIdentity =
            string.Concat(
                IdentityDomain,
                "\ndocument:",
                documentKeyId.ToString("N"),
                "\ndatabase:",
                databaseKeyId.ToString("N"));

        byte[] identityBytes =
            Encoding.UTF8.GetBytes(
                canonicalIdentity);

        byte[] digest = [];

        try
        {
            digest = SHA256.HashData(
                identityBytes);

            return Convert.ToHexString(digest);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                identityBytes);

            if (digest.Length > 0)
            {
                CryptographicOperations.ZeroMemory(
                    digest);
            }
        }
    }
}
