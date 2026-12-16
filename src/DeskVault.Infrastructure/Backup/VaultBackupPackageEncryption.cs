using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Defines the authenticated encryption envelope used by version-two
/// single-file DeskVault backup packages.
/// </summary>
/// <remarks>
/// The envelope encrypts the complete inner ZIP archive, including its
/// format descriptor and logical manifest. Its content-encryption key is
/// generated independently for each package and protected using Windows
/// DPAPI CurrentUser scope.
///
/// The inner archive remains the existing version-one ZIP representation.
/// The envelope version is independent of that inner archive version.
///
/// Every data record uses AES-256-GCM with a fresh random 96-bit nonce.
/// Record associated data authenticates the complete envelope header,
/// record type, sequence number and declared plaintext length.
///
/// A final authenticated completion record binds the total record count
/// and plaintext length. An otherwise valid sequence of data records
/// without this final record is never accepted as a complete package.
/// </remarks>
internal static class VaultBackupPackageEncryption
{
    /// <summary>
    /// Gets the AES-GCM plaintext size used by each package data record.
    /// </summary>
    internal const int ChunkSize = 1024 * 1024;

    /// <summary>
    /// Gets the size of an AES-256 content-encryption key.
    /// </summary>
    internal const int KeySizeBytes = 32;

    /// <summary>
    /// Gets the size of a GCM nonce.
    /// </summary>
    internal const int NonceSizeBytes = 12;

    /// <summary>
    /// Gets the size of a GCM authentication tag.
    /// </summary>
    internal const int TagSizeBytes = 16;

    /// <summary>
    /// Gets the current physical encryption-envelope version.
    /// </summary>
    internal const uint CurrentFormatVersion = 2;

    /// <summary>
    /// Gets the maximum accepted DPAPI-protected package-key size.
    /// </summary>
    internal const int MaximumProtectedKeyBytes = 16 * 1024;

    /// <summary>
    /// Gets the fixed portion of the envelope header before the protected key.
    /// </summary>
    internal const int FixedHeaderLength = 8 + sizeof(uint) + sizeof(int) + sizeof(int);

    /// <summary>
    /// Gets the maximum plaintext ZIP length accepted by the envelope.
    /// This corresponds to the current package reader's archive-size policy.
    /// </summary>
    internal const long MaximumPlaintextBytes =
        (2L * 1024 * 1024 * 1024 * 1024) +
        (64L * 1024 * 1024);

    /// <summary>
    /// Gets a conservative maximum encrypted-envelope length, including
    /// per-record nonce, tag, length and fixed-header overhead.
    /// </summary>
    internal const long MaximumEnvelopeBytes =
        MaximumPlaintextBytes + (128L * 1024 * 1024);

    /// <summary>
    /// Identifies the physical encrypted-envelope representation.
    /// </summary>
    private static ReadOnlySpan<byte> EnvelopeMagic =>
        "DVLTENC2"u8;

    /// <summary>
    /// Separates package-content-key DPAPI protection from other DeskVault
    /// DPAPI-protected artifacts.
    /// </summary>
    private static readonly byte[] DpapiEntropy =
        "DeskVault.VaultBackupPackage.ContentKey.v2"u8.ToArray();

    /// <summary>
    /// Separates package-envelope record authentication from document
    /// encryption and other AES-GCM uses.
    /// </summary>
    private static readonly byte[] AssociatedDataDomain =
        "DeskVault.VaultBackupPackage.Record.v2"u8.ToArray();

    /// <summary>
    /// Identifies an encrypted data chunk.
    /// </summary>
    private const byte DataRecordType = 1;

    /// <summary>
    /// Identifies the authenticated terminal record.
    /// </summary>
    private const byte FinalRecordType = 2;

    /// <summary>
    /// Determines whether the supplied prefix identifies the encrypted
    /// version-two package envelope.
    /// </summary>
    /// <param name="prefix">The bytes available at the beginning of a package.</param>
    /// <returns>True when the complete envelope magic is present.</returns>
    internal static bool IsEncryptedEnvelope(
        ReadOnlySpan<byte> prefix)
    {
        return prefix.Length >= EnvelopeMagic.Length &&
               prefix[..EnvelopeMagic.Length].SequenceEqual(EnvelopeMagic);
    }

    /// <summary>
    /// Creates a streaming encryption writer and writes its DPAPI-protected
    /// envelope header to the destination.
    /// </summary>
    /// <param name="destination">
    /// The output stream receiving the encrypted envelope. The caller retains
    /// ownership of this stream.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel header publication.
    /// </param>
    /// <returns>A writer that accepts the plaintext ZIP archive.</returns>
    /// <exception cref="PlatformNotSupportedException">
    /// The current operating system does not provide Windows DPAPI.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// The package key could not be protected.
    /// </exception>
    internal static async Task<VaultBackupPackageEncryptionWriteStream>
        CreateWriteStreamAsync(
            Stream destination,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(destination);

        if (!destination.CanWrite)
        {
            throw new ArgumentException(
                "The encrypted-package destination must be writable.",
                nameof(destination));
        }

        EnsureWindowsDpapiAvailable();

        cancellationToken.ThrowIfCancellationRequested();

        byte[]? packageKey = null;
        byte[]? protectedPackageKey = null;
        byte[]? serializedHeader = null;

        VaultBackupPackageEncryptionWriteStream? writer = null;

        try
        {
            packageKey =
                RandomNumberGenerator.GetBytes(
                    KeySizeBytes);

            protectedPackageKey =
                ProtectedData.Protect(
                    packageKey,
                    DpapiEntropy,
                    DataProtectionScope.CurrentUser);

            serializedHeader =
                CreateHeader(
                    protectedPackageKey);

            writer =
                new VaultBackupPackageEncryptionWriteStream(
                    destination,
                    packageKey,
                    serializedHeader);

            // Ownership of the key buffer has transferred to the writer.
            packageKey = null;

            await destination.WriteAsync(
                serializedHeader.AsMemory(),
                cancellationToken).ConfigureAwait(false);

            return writer;
        }
        catch
        {
            // A failed header write cannot leave a usable encryption writer.
            writer?.Dispose();
            throw;
        }
        finally
        {
            if (packageKey is not null)
            {
                CryptographicOperations.ZeroMemory(packageKey);
            }

            if (protectedPackageKey is not null)
            {
                CryptographicOperations.ZeroMemory(protectedPackageKey);
            }

            if (serializedHeader is not null)
            {
                CryptographicOperations.ZeroMemory(serializedHeader);
            }
        }
    }

    /// <summary>
    /// Creates the fixed envelope header followed by the DPAPI-protected
    /// package content key.
    /// </summary>
    /// <param name="protectedPackageKey">The DPAPI-protected content key.</param>
    /// <returns>The complete serialized envelope header.</returns>
    /// <summary>
    /// Unprotects the DPAPI-wrapped content-encryption key for a package.
    /// </summary>
    /// <param name="protectedPackageKey">
    /// The serialized DPAPI CurrentUser-protected package key.
    /// </param>
    /// <returns>The recovered 256-bit package content key.</returns>
    /// <exception cref="CryptographicException">
    /// Thrown when DPAPI cannot recover a valid package content key.
    /// </exception>
    internal static byte[] UnprotectPackageKey(
        byte[] protectedPackageKey)
    {
        ArgumentNullException.ThrowIfNull(protectedPackageKey);

        EnsureWindowsDpapiAvailable();

        byte[] packageKey =
            ProtectedData.Unprotect(
                protectedPackageKey,
                DpapiEntropy,
                DataProtectionScope.CurrentUser);

        if (packageKey.Length != KeySizeBytes)
        {
            CryptographicOperations.ZeroMemory(packageKey);

            throw new CryptographicException(
                "The recovered package content key has an invalid length.");
        }

        return packageKey;
    }
    private static byte[] CreateHeader(
        byte[] protectedPackageKey)
    {
        ArgumentNullException.ThrowIfNull(protectedPackageKey);

        if (protectedPackageKey.Length == 0 ||
            protectedPackageKey.Length > MaximumProtectedKeyBytes)
        {
            throw new CryptographicException(
                "The protected package content key has an unsupported size.");
        }

        byte[] header =
            new byte[checked(FixedHeaderLength + protectedPackageKey.Length)];

        EnvelopeMagic.CopyTo(
            header.AsSpan(0, EnvelopeMagic.Length));

        BinaryPrimitives.WriteUInt32LittleEndian(
            header.AsSpan(8, sizeof(uint)),
            CurrentFormatVersion);

        BinaryPrimitives.WriteInt32LittleEndian(
            header.AsSpan(12, sizeof(int)),
            ChunkSize);

        BinaryPrimitives.WriteInt32LittleEndian(
            header.AsSpan(16, sizeof(int)),
            protectedPackageKey.Length);

        protectedPackageKey.CopyTo(
            header,
            FixedHeaderLength);

        return header;
    }

    /// <summary>
    /// Creates the associated data binding a record to the exact envelope
    /// header, record purpose, sequence number and declared length.
    /// </summary>
    /// <param name="header">The complete serialized envelope header.</param>
    /// <param name="recordType">The data or final record discriminator.</param>
    /// <param name="sequenceIndex">The zero-based record index.</param>
    /// <param name="declaredLength">The record's plaintext length or final total.</param>
    /// <returns>The associated-data buffer owned by the caller.</returns>
    internal static byte[] CreateRecordAssociatedData(
        byte[] header,
        byte recordType,
        long sequenceIndex,
        long declaredLength)
    {
        ArgumentNullException.ThrowIfNull(header);

        int domainOffset =
            AssociatedDataDomain.Length;

        int headerOffset =
            domainOffset + header.Length;

        int recordTypeOffset =
            headerOffset + sizeof(byte);

        int sequenceOffset =
            recordTypeOffset + sizeof(byte);

        int lengthOffset =
            sequenceOffset + sizeof(long);

        byte[] associatedData =
            new byte[
                AssociatedDataDomain.Length +
                header.Length +
                sizeof(byte) +
                sizeof(byte) +
                sizeof(long) +
                sizeof(long)];

        AssociatedDataDomain.CopyTo(
            associatedData,
            0);

        header.CopyTo(
            associatedData,
            domainOffset);

        // Reserve the first byte after the header for a stable record marker.
        // The second byte is the data/final record discriminator.
        associatedData[headerOffset] = 0x02;
        associatedData[recordTypeOffset] = recordType;

        BinaryPrimitives.WriteInt64LittleEndian(
            associatedData.AsSpan(sequenceOffset, sizeof(long)),
            sequenceIndex);

        BinaryPrimitives.WriteInt64LittleEndian(
            associatedData.AsSpan(lengthOffset, sizeof(long)),
            declaredLength);

        return associatedData;
    }

    /// <summary>
    /// Ensures that DPAPI-backed package encryption is used only on Windows.
    /// </summary>
    private static void EnsureWindowsDpapiAvailable()
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Encrypted DeskVault backup packages require Windows DPAPI CurrentUser protection.");
        }
    }
}

/// <summary>
/// Provides a non-seekable AES-256-GCM encryption stream for writing the
/// complete inner ZIP archive directly into an encrypted package envelope.
/// </summary>
/// <remarks>
/// The destination stream remains owned by the caller. The writer buffers at
/// most one plaintext chunk, emits authenticated records as chunks fill, and
/// writes the authenticated completion record only when CompleteAsync succeeds.
/// Disposing this stream without completion deliberately produces an
/// incomplete, non-restorable envelope.
/// </remarks>
internal sealed class VaultBackupPackageEncryptionWriteStream : Stream
{
    private readonly Stream _destination;
    private readonly byte[] _packageKey;
    private readonly byte[] _header;
    private readonly byte[] _buffer;
    private readonly AesGcm _aes;

    private int _bufferedLength;
    private long _chunkIndex;
    private long _totalPlaintextBytes;

    private bool _completed;
    private bool _faulted;
    private bool _disposed;

    /// <summary>
    /// Initializes a package encryption writer after the caller has
    /// generated and protected the package content key.
    /// </summary>
    /// <param name="destination">The caller-owned encrypted output stream.</param>
    /// <param name="packageKey">The operation-owned 256-bit package key.</param>
    /// <param name="header">The complete authenticated package header.</param>
    internal VaultBackupPackageEncryptionWriteStream(
        Stream destination,
        byte[] packageKey,
        byte[] header)
    {
        ArgumentNullException.ThrowIfNull(destination);
        ArgumentNullException.ThrowIfNull(packageKey);
        ArgumentNullException.ThrowIfNull(header);

        if (!destination.CanWrite)
        {
            throw new ArgumentException(
                "The encrypted-package destination must be writable.",
                nameof(destination));
        }

        if (packageKey.Length != VaultBackupPackageEncryption.KeySizeBytes)
        {
            throw new CryptographicException(
                "The package content key has an invalid size.");
        }

        _destination = destination;
        _packageKey = packageKey;
        _header = [.. header];
        _buffer = new byte[VaultBackupPackageEncryption.ChunkSize];

        _aes =
            new AesGcm(
                _packageKey,
                VaultBackupPackageEncryption.TagSizeBytes);
    }

    /// <summary>
    /// Gets whether the stream supports reading. It does not.
    /// </summary>
    public override bool CanRead => false;

    /// <summary>
    /// Gets whether the stream supports seeking. It does not.
    /// </summary>
    public override bool CanSeek => false;

    /// <summary>
    /// Gets whether the stream can accept more plaintext bytes.
    /// </summary>
    public override bool CanWrite =>
        !_disposed &&
        !_completed &&
        !_faulted;

    /// <summary>
    /// Gets the length of the stream. The envelope is forward-only.
    /// </summary>
    public override long Length =>
        throw new NotSupportedException(
            "The encrypted package writer does not support seeking.");

    /// <summary>
    /// Gets or sets the current position. The envelope is forward-only.
    /// </summary>
    public override long Position
    {
        get => throw new NotSupportedException(
            "The encrypted package writer does not support seeking.");

        set => throw new NotSupportedException(
            "The encrypted package writer does not support seeking.");
    }

    /// <summary>
    /// Writes plaintext bytes into bounded authenticated records.
    /// </summary>
    public override void Write(
        byte[] buffer,
        int offset,
        int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        Write(
            buffer.AsSpan(offset, count));
    }

    /// <summary>
    /// Writes a plaintext span into bounded authenticated records.
    /// </summary>
    public override void Write(
        ReadOnlySpan<byte> source)
    {
        EnsureWritable();

        while (!source.IsEmpty)
        {
            int copyLength =
                Math.Min(
                    source.Length,
                    _buffer.Length - _bufferedLength);

            source[..copyLength].CopyTo(
                _buffer.AsSpan(_bufferedLength, copyLength));

            _bufferedLength += copyLength;
            source = source[copyLength..];

            if (_bufferedLength == _buffer.Length)
            {
                WriteChunk(
                    _bufferedLength);
            }
        }
    }

    /// <summary>
    /// Writes plaintext memory into bounded authenticated records.
    /// </summary>
    public override async ValueTask WriteAsync(
        ReadOnlyMemory<byte> source,
        CancellationToken cancellationToken = default)
    {
        EnsureWritable();

        int sourceOffset = 0;

        while (sourceOffset < source.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int copyLength =
                Math.Min(
                    source.Length - sourceOffset,
                    _buffer.Length - _bufferedLength);

            source.Slice(
                    sourceOffset,
                    copyLength)
                .CopyTo(
                    _buffer.AsMemory(
                        _bufferedLength,
                        copyLength));

            sourceOffset += copyLength;
            _bufferedLength += copyLength;

            if (_bufferedLength == _buffer.Length)
            {
                await WriteChunkAsync(
                    _bufferedLength,
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }

    /// <summary>
    /// Preserves Stream's array-based asynchronous write contract.
    /// </summary>
    public override Task WriteAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(buffer);

        return WriteAsync(
            buffer.AsMemory(offset, count),
            cancellationToken).AsTask();
    }

    /// <summary>
    /// Encrypts any pending plaintext and flushes the destination without
    /// declaring the package complete.
    /// </summary>
    public override void Flush()
    {
        EnsureWritable();

        if (_bufferedLength > 0)
        {
            WriteChunk(
                _bufferedLength);
        }

        _destination.Flush();
    }

    /// <summary>
    /// Encrypts any pending plaintext and asynchronously flushes the
    /// destination without declaring the package complete.
    /// </summary>
    public override async Task FlushAsync(
        CancellationToken cancellationToken)
    {
        EnsureWritable();

        if (_bufferedLength > 0)
        {
            await WriteChunkAsync(
                _bufferedLength,
                cancellationToken).ConfigureAwait(false);
        }

        await _destination.FlushAsync(
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes the final authenticated completion record and flushes the
    /// completed envelope to the destination.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token used to cancel pending record writes and final flush.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The writer was disposed, faulted or already completed.
    /// </exception>
    public async Task CompleteAsync(
        CancellationToken cancellationToken = default)
    {
        if (_completed)
        {
            return;
        }

        EnsureWritable();

        try
        {
            if (_bufferedLength > 0)
            {
                await WriteChunkAsync(
                    _bufferedLength,
                    cancellationToken).ConfigureAwait(false);
            }

            await WriteFinalRecordAsync(
                cancellationToken).ConfigureAwait(false);

            await _destination.FlushAsync(
                cancellationToken).ConfigureAwait(false);

            _completed = true;
        }
        catch
        {
            _faulted = true;
            throw;
        }
    }

    /// <summary>
    /// Rejects attempts to use operations that require seeking or reading.
    /// </summary>
    public override int Read(
        byte[] buffer,
        int offset,
        int count)
    {
        throw new NotSupportedException(
            "The encrypted package writer is write-only.");
    }

    /// <summary>
    /// Rejects seeking because authenticated records are emitted forward-only.
    /// </summary>
    public override long Seek(
        long offset,
        SeekOrigin origin)
    {
        throw new NotSupportedException(
            "The encrypted package writer does not support seeking.");
    }

    /// <summary>
    /// Rejects length changes because authenticated records cannot be rewritten.
    /// </summary>
    public override void SetLength(
        long value)
    {
        throw new NotSupportedException(
            "The encrypted package writer does not support changing its length.");
    }

    /// <summary>
    /// Releases cryptographic objects and clears operation-owned buffers.
    /// The destination remains owned by the caller.
    /// </summary>
    /// <param name="disposing">True when called from Dispose.</param>
    protected override void Dispose(
        bool disposing)
    {
        if (_disposed)
        {
            base.Dispose(disposing);
            return;
        }

        if (disposing)
        {
            _aes.Dispose();

            CryptographicOperations.ZeroMemory(
                _packageKey);

            CryptographicOperations.ZeroMemory(
                _header);

            CryptographicOperations.ZeroMemory(
                _buffer);
        }

        _disposed = true;

        base.Dispose(disposing);
    }

    /// <summary>
    /// Asynchronously releases the writer's resources.
    /// The destination remains owned by the caller.
    /// </summary>
    public override ValueTask DisposeAsync()
    {
        Dispose();

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Encrypts one complete record synchronously.
    /// </summary>
    /// <param name="plaintextLength">The number of buffered plaintext bytes.</param>
    private void WriteChunk(
        int plaintextLength)
    {
        EnsureRecordWithinBounds(
            plaintextLength);

        byte[] length =
            new byte[sizeof(int)];

        byte[] nonce =
            RandomNumberGenerator.GetBytes(
                VaultBackupPackageEncryption.NonceSizeBytes);

        byte[] tag =
            new byte[VaultBackupPackageEncryption.TagSizeBytes];

        byte[] ciphertext =
            new byte[plaintextLength];

        byte[] associatedData =
            VaultBackupPackageEncryption.CreateRecordAssociatedData(
                _header,
                recordType: 1,
                _chunkIndex,
                plaintextLength);

        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(
                length,
                plaintextLength);

            _aes.Encrypt(
                nonce,
                _buffer.AsSpan(0, plaintextLength),
                ciphertext,
                tag,
                associatedData);

            _destination.Write(length);
            _destination.Write(nonce);
            _destination.Write(tag);
            _destination.Write(ciphertext);

            _totalPlaintextBytes =
                checked(_totalPlaintextBytes + plaintextLength);

            _chunkIndex++;
        }
        catch
        {
            _faulted = true;
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(length);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(tag);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(associatedData);

            CryptographicOperations.ZeroMemory(
                _buffer.AsSpan(0, plaintextLength));

            _bufferedLength = 0;
        }
    }

    /// <summary>
    /// Encrypts one complete record asynchronously.
    /// </summary>
    /// <param name="plaintextLength">The number of buffered plaintext bytes.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    private async Task WriteChunkAsync(
        int plaintextLength,
        CancellationToken cancellationToken)
    {
        EnsureRecordWithinBounds(
            plaintextLength);

        cancellationToken.ThrowIfCancellationRequested();

        byte[] length =
            new byte[sizeof(int)];

        byte[] nonce =
            RandomNumberGenerator.GetBytes(
                VaultBackupPackageEncryption.NonceSizeBytes);

        byte[] tag =
            new byte[VaultBackupPackageEncryption.TagSizeBytes];

        byte[] ciphertext =
            new byte[plaintextLength];

        byte[] associatedData =
            VaultBackupPackageEncryption.CreateRecordAssociatedData(
                _header,
                recordType: 1,
                _chunkIndex,
                plaintextLength);

        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(
                length,
                plaintextLength);

            _aes.Encrypt(
                nonce,
                _buffer.AsSpan(0, plaintextLength),
                ciphertext,
                tag,
                associatedData);

            await _destination.WriteAsync(
                length,
                cancellationToken).ConfigureAwait(false);

            await _destination.WriteAsync(
                nonce,
                cancellationToken).ConfigureAwait(false);

            await _destination.WriteAsync(
                tag,
                cancellationToken).ConfigureAwait(false);

            await _destination.WriteAsync(
                ciphertext,
                cancellationToken).ConfigureAwait(false);

            _totalPlaintextBytes =
                checked(_totalPlaintextBytes + plaintextLength);

            _chunkIndex++;
        }
        catch
        {
            _faulted = true;
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(length);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(tag);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(associatedData);

            CryptographicOperations.ZeroMemory(
                _buffer.AsSpan(0, plaintextLength));

            _bufferedLength = 0;
        }
    }

    /// <summary>
    /// Writes a zero-length GCM record whose associated data authenticates
    /// the complete number of data chunks and total plaintext length.
    /// </summary>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    private async Task WriteFinalRecordAsync(
        CancellationToken cancellationToken)
    {
        byte[] length =
            new byte[sizeof(int)];

        byte[] nonce =
            RandomNumberGenerator.GetBytes(
                VaultBackupPackageEncryption.NonceSizeBytes);

        byte[] tag =
            new byte[VaultBackupPackageEncryption.TagSizeBytes];

        byte[] empty = [];

        byte[] associatedData =
            VaultBackupPackageEncryption.CreateRecordAssociatedData(
                _header,
                recordType: 2,
                _chunkIndex,
                _totalPlaintextBytes);

        try
        {
            BinaryPrimitives.WriteInt32LittleEndian(
                length,
                0);

            _aes.Encrypt(
                nonce,
                empty,
                empty,
                tag,
                associatedData);

            await _destination.WriteAsync(
                length,
                cancellationToken).ConfigureAwait(false);

            await _destination.WriteAsync(
                nonce,
                cancellationToken).ConfigureAwait(false);

            await _destination.WriteAsync(
                tag,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(length);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(tag);
            CryptographicOperations.ZeroMemory(associatedData);
        }
    }

    /// <summary>
    /// Rejects invalid chunk lengths and any package that exceeds the
    /// current inner-ZIP plaintext size boundary.
    /// </summary>
    /// <param name="plaintextLength">The pending chunk length.</param>
    private void EnsureRecordWithinBounds(
        int plaintextLength)
    {
        if (plaintextLength <= 0 ||
            plaintextLength > VaultBackupPackageEncryption.ChunkSize)
        {
            throw new InvalidDataException(
                "The encrypted backup package contains an unsupported plaintext chunk size.");
        }

        if (_chunkIndex == long.MaxValue ||
            _totalPlaintextBytes >
            VaultBackupPackageEncryption.MaximumPlaintextBytes - plaintextLength)
        {
            throw new InvalidDataException(
                "The encrypted backup package exceeds its supported size boundary.");
        }
    }

    /// <summary>
    /// Ensures that the writer is alive, not faulted and not completed.
    /// </summary>
    private void EnsureWritable()
    {
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);

        if (_completed || _faulted)
        {
            throw new InvalidOperationException(
                "The encrypted package writer is no longer accepting data.");
        }
    }
}
