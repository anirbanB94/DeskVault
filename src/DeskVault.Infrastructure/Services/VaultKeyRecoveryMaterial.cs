using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Services;

/// <summary>
/// Owns the recovered document-encryption and database-encryption
/// key material as one coherent, non-authoritative recovery unit.
/// </summary>
/// <remarks>
/// The buffers are transferred to this object only when construction
/// succeeds. The caller owns this result and must dispose it after
/// the recovery verification or consuming operation is complete.
///
/// Disposing the result clears both owned key buffers. Key material
/// must not be retained or used after the result is disposed.
/// </remarks>
public sealed class VaultKeyRecoveryMaterial : IDisposable
{
    private EncryptionKeyMaterial? _documentKey;
    private EncryptionKeyMaterial? _databaseKey;

    /// <summary>
    /// Creates an owned recovery result from the two validated keys.
    /// Ownership transfers to this instance only after validation succeeds.
    /// </summary>
    /// <param name="documentKey">Recovered document-encryption key.</param>
    /// <param name="databaseKey">Recovered database-encryption key.</param>
    /// <exception cref="ArgumentNullException">
    /// Either key is null.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// The two keys do not represent distinct key material.
    /// </exception>
    internal VaultKeyRecoveryMaterial(
        EncryptionKeyMaterial documentKey,
        EncryptionKeyMaterial databaseKey)
    {
        ArgumentNullException.ThrowIfNull(documentKey);
        ArgumentNullException.ThrowIfNull(databaseKey);

        if (ReferenceEquals(documentKey, databaseKey) ||
            ReferenceEquals(documentKey.KeyBytes, databaseKey.KeyBytes))
        {
            throw new CryptographicException(
                "Document and database recovery keys must own separate buffers.");
        }

        if (documentKey.KeyId == databaseKey.KeyId)
        {
            throw new CryptographicException(
                "Document and database recovery key identities must be distinct.");
        }

        if (CryptographicOperations.FixedTimeEquals(
                documentKey.KeyBytes,
                databaseKey.KeyBytes))
        {
            throw new CryptographicException(
                "Document and database recovery key material must be distinct.");
        }

        _documentKey = documentKey;
        _databaseKey = databaseKey;
    }

    /// <summary>
    /// Gets the recovered document-encryption key.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// The recovery result has been disposed.
    /// </exception>
    public EncryptionKeyMaterial DocumentKey =>
        Volatile.Read(ref _documentKey)
        ?? throw new ObjectDisposedException(
            nameof(VaultKeyRecoveryMaterial));

    /// <summary>
    /// Gets the recovered database-encryption key.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// The recovery result has been disposed.
    /// </exception>
    public EncryptionKeyMaterial DatabaseKey =>
        Volatile.Read(ref _databaseKey)
        ?? throw new ObjectDisposedException(
            nameof(VaultKeyRecoveryMaterial));

    /// <summary>
    /// Clears both recovered key buffers and releases ownership.
    /// Repeated disposal is safe.
    /// </summary>
    public void Dispose()
    {
        EncryptionKeyMaterial? documentKey =
            Interlocked.Exchange(
                ref _documentKey,
                null);

        EncryptionKeyMaterial? databaseKey =
            Interlocked.Exchange(
                ref _databaseKey,
                null);

        if (documentKey is not null)
        {
            CryptographicOperations.ZeroMemory(
                documentKey.KeyBytes);
        }

        if (databaseKey is not null)
        {
            CryptographicOperations.ZeroMemory(
                databaseKey.KeyBytes);
        }
    }
}
