using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Owns a validated vault backup manifest and the exact protected key
/// artifacts represented by that manifest.
/// </summary>
/// <remarks>
/// The protected document-key and database-key artifacts are retained
/// as their original DPAPI-protected bytes. The serialized manifest
/// contains component metadata only; it never contains plaintext key bytes.
///
/// The caller owns this result and must dispose it after writing or
/// otherwise consuming its buffers. Disposal clears all owned byte buffers.
/// </remarks>
public sealed class VaultBackupManifestSnapshot : IDisposable
{
    private byte[]? _protectedDocumentKeyArtifact;
    private byte[]? _protectedDatabaseKeyArtifact;
    private byte[]? _serializedManifest;

    /// <summary>
    /// Initializes an owned manifest snapshot.
    /// </summary>
    /// <param name="manifest">
    /// The validated manifest represented by this snapshot.
    /// </param>
    /// <param name="protectedDocumentKeyArtifact">
    /// The original protected document-key artifact bytes.
    /// </param>
    /// <param name="protectedDatabaseKeyArtifact">
    /// The original protected database-key artifact bytes.
    /// </param>
    /// <param name="serializedManifest">
    /// The UTF-8 serialized representation of the validated manifest.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a required argument is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when a protected artifact or serialized manifest is empty.
    /// </exception>
    internal VaultBackupManifestSnapshot(
        VaultBackupManifest manifest,
        byte[] protectedDocumentKeyArtifact,
        byte[] protectedDatabaseKeyArtifact,
        byte[] serializedManifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(protectedDocumentKeyArtifact);
        ArgumentNullException.ThrowIfNull(protectedDatabaseKeyArtifact);
        ArgumentNullException.ThrowIfNull(serializedManifest);

        if (protectedDocumentKeyArtifact.Length == 0)
        {
            throw new ArgumentException(
                "The protected document-key artifact must not be empty.",
                nameof(protectedDocumentKeyArtifact));
        }

        if (protectedDatabaseKeyArtifact.Length == 0)
        {
            throw new ArgumentException(
                "The protected database-key artifact must not be empty.",
                nameof(protectedDatabaseKeyArtifact));
        }

        if (serializedManifest.Length == 0)
        {
            throw new ArgumentException(
                "The serialized manifest must not be empty.",
                nameof(serializedManifest));
        }

        Manifest = manifest;
        _protectedDocumentKeyArtifact =
            protectedDocumentKeyArtifact;
        _protectedDatabaseKeyArtifact =
            protectedDatabaseKeyArtifact;
        _serializedManifest =
            serializedManifest;
    }

    /// <summary>
    /// Gets the validated manifest.
    /// </summary>
    public VaultBackupManifest Manifest { get; }

    /// <summary>
    /// Gets read-only access to the original protected document-key artifact.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this snapshot has been disposed.
    /// </exception>
    public ReadOnlyMemory<byte> ProtectedDocumentKeyArtifact =>
        GetOwnedBuffer(
            ref _protectedDocumentKeyArtifact);

    /// <summary>
    /// Gets read-only access to the original protected database-key artifact.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this snapshot has been disposed.
    /// </exception>
    public ReadOnlyMemory<byte> ProtectedDatabaseKeyArtifact =>
        GetOwnedBuffer(
            ref _protectedDatabaseKeyArtifact);

    /// <summary>
    /// Gets read-only access to the UTF-8 serialized manifest.
    /// </summary>
    /// <exception cref="ObjectDisposedException">
    /// Thrown after this snapshot has been disposed.
    /// </exception>
    public ReadOnlyMemory<byte> SerializedManifest =>
        GetOwnedBuffer(
            ref _serializedManifest);

    /// <summary>
    /// Clears all buffers owned by this snapshot.
    /// Repeated disposal is safe.
    /// </summary>
    public void Dispose()
    {
        ClearOwnedBuffer(
            ref _protectedDocumentKeyArtifact);

        ClearOwnedBuffer(
            ref _protectedDatabaseKeyArtifact);

        ClearOwnedBuffer(
            ref _serializedManifest);
    }

    /// <summary>
    /// Returns an owned buffer while rejecting access after disposal.
    /// </summary>
    private static ReadOnlyMemory<byte> GetOwnedBuffer(
        ref byte[]? buffer)
    {
        byte[] ownedBuffer =
            Volatile.Read(ref buffer)
            ?? throw new ObjectDisposedException(
                nameof(VaultBackupManifestSnapshot));

        return new ReadOnlyMemory<byte>(
            ownedBuffer);
    }

    /// <summary>
    /// Atomically detaches and clears a buffer owned by this snapshot.
    /// </summary>
    private static void ClearOwnedBuffer(
        ref byte[]? buffer)
    {
        byte[]? ownedBuffer =
            Interlocked.Exchange(
                ref buffer,
                null);

        if (ownedBuffer is not null)
        {
            CryptographicOperations.ZeroMemory(
                ownedBuffer);
        }
    }
}
