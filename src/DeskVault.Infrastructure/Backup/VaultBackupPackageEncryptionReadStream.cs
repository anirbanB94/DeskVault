using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Exposes an encrypted package envelope as a seekable plaintext stream
/// without persisting the decrypted package contents.
/// </summary>
/// <remarks>
/// The complete envelope is structurally checked and every AES-GCM data
/// record is authenticated before this stream is returned.
///
/// The encrypted source remains open and read-only for the lifetime of
/// this stream. A bounded one-megabyte plaintext buffer is used for
/// subsequent random-access reads.
///
/// The stream owns the supplied source after successful construction.
/// </remarks>
internal sealed class VaultBackupPackageEncryptionReadStream : Stream
{
    /// <summary>
    /// Limits the index to a bounded number of records, including
    /// additional partial records emitted when the writer flushes.
    /// </summary>
    private const int MaximumRecordCount = 2_250_000;

    private readonly Stream _source;
    private readonly byte[] _packageKey;
    private readonly byte[] _header;
    private readonly RecordIndex[] _records;
    private readonly AesGcm _aes;
    private readonly byte[] _plaintextBuffer;

    private readonly long _length;

    private long _position;
    private int _cachedRecordIndex = -1;
    private bool _disposed;

    /// <summary>
    /// Initializes a seekable plaintext view over an authenticated package envelope.
    /// </summary>
    /// <param name="source">
    /// The encrypted source stream whose ownership transfers to this instance.
    /// </param>
    /// <param name="packageKey">The recovered package content-encryption key.</param>
    /// <param name="header">The complete serialized envelope header.</param>
    /// <param name="records">The authenticated record index.</param>
    /// <param name="plaintextLength">The total authenticated plaintext length.</param>
    private VaultBackupPackageEncryptionReadStream(
        Stream source,
        byte[] packageKey,
        byte[] header,
        RecordIndex[] records,
        long plaintextLength)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(packageKey);
        ArgumentNullException.ThrowIfNull(header);
        ArgumentNullException.ThrowIfNull(records);

        _source = source;
        _packageKey = packageKey;
        _header = header;
        _records = records;
        _length = plaintextLength;

        _aes =
            new AesGcm(
                _packageKey,
                VaultBackupPackageEncryption.TagSizeBytes);

        _plaintextBuffer =
            new byte[VaultBackupPackageEncryption.ChunkSize];
    }

    /// <summary>
    /// Authenticates an entire encrypted envelope and creates a seekable
    /// plaintext stream over its encrypted source.
    /// </summary>
    /// <param name="source">
    /// A seekable encrypted package stream positioned at its beginning.
    /// Ownership transfers to the returned stream only when this method succeeds.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel envelope indexing and authentication.
    /// </param>
    /// <returns>A seekable stream exposing the authenticated inner ZIP bytes.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the source is not readable, seekable or positioned at zero.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when envelope framing, record lengths, completion or trailing-data
    /// boundaries are invalid.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// Thrown when DPAPI unprotection or any AES-GCM authentication fails.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation interrupts authentication.
    /// </exception>
    internal static async Task<VaultBackupPackageEncryptionReadStream> OpenAsync(
        Stream source,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(source);

        if (!source.CanRead || !source.CanSeek)
        {
            throw new ArgumentException(
                "The encrypted package source must be readable and seekable.",
                nameof(source));
        }

        if (source.Position != 0)
        {
            throw new ArgumentException(
                "The encrypted package source must be positioned at its beginning.",
                nameof(source));
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (source.Length <= 0 ||
            source.Length > VaultBackupPackageEncryption.MaximumEnvelopeBytes)
        {
            throw new InvalidDataException(
                "The encrypted backup package exceeds its supported size boundary.");
        }

        byte[] fixedHeader =
            new byte[VaultBackupPackageEncryption.FixedHeaderLength];

        byte[]? completeHeader = null;
        byte[]? protectedPackageKey = null;
        byte[]? packageKey = null;

        try
        {
            await ReadExactlyAsync(
                source,
                fixedHeader,
                cancellationToken).ConfigureAwait(false);

            if (!VaultBackupPackageEncryption.IsEncryptedEnvelope(fixedHeader))
            {
                throw new InvalidDataException(
                    "The selected file is not a supported encrypted backup envelope.");
            }

            uint formatVersion =
                BinaryPrimitives.ReadUInt32LittleEndian(
                    fixedHeader.AsSpan(8, sizeof(uint)));

            if (formatVersion != VaultBackupPackageEncryption.CurrentFormatVersion)
            {
                throw new InvalidDataException(
                    "The encrypted backup envelope version is not supported.");
            }

            int declaredChunkSize =
                BinaryPrimitives.ReadInt32LittleEndian(
                    fixedHeader.AsSpan(12, sizeof(int)));

            if (declaredChunkSize != VaultBackupPackageEncryption.ChunkSize)
            {
                throw new InvalidDataException(
                    "The encrypted backup envelope declares an unsupported chunk size.");
            }

            int protectedKeyLength =
                BinaryPrimitives.ReadInt32LittleEndian(
                    fixedHeader.AsSpan(16, sizeof(int)));

            if (protectedKeyLength <= 0 ||
                protectedKeyLength > VaultBackupPackageEncryption.MaximumProtectedKeyBytes)
            {
                throw new InvalidDataException(
                    "The encrypted backup envelope contains an invalid protected-key length.");
            }

            completeHeader =
                new byte[
                    checked(
                        VaultBackupPackageEncryption.FixedHeaderLength +
                        protectedKeyLength)];

            fixedHeader.CopyTo(
                completeHeader,
                0);

            await ReadExactlyAsync(
                source,
                completeHeader.AsMemory(
                    VaultBackupPackageEncryption.FixedHeaderLength),
                cancellationToken).ConfigureAwait(false);

            protectedPackageKey =
                completeHeader.AsSpan(
                    VaultBackupPackageEncryption.FixedHeaderLength,
                    protectedKeyLength).ToArray();

            packageKey =
                VaultBackupPackageEncryption.UnprotectPackageKey(
                    protectedPackageKey);

            using var aes =
                new AesGcm(
                    packageKey,
                    VaultBackupPackageEncryption.TagSizeBytes);

            var records =
                new List<RecordIndex>();

            byte[] recordLengthBuffer =
                new byte[sizeof(int)];

            byte[] nonce =
                new byte[VaultBackupPackageEncryption.NonceSizeBytes];

            byte[] tag =
                new byte[VaultBackupPackageEncryption.TagSizeBytes];

            long totalPlaintextBytes = 0;

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                long recordOffset =
                    source.Position;

                bool hasRecord =
                    await TryReadRecordLengthAsync(
                        source,
                        recordLengthBuffer,
                        cancellationToken).ConfigureAwait(false);

                if (!hasRecord)
                {
                    throw new InvalidDataException(
                        "The encrypted backup package is missing its authenticated completion record.");
                }

                int ciphertextLength =
                    BinaryPrimitives.ReadInt32LittleEndian(
                        recordLengthBuffer);

                if (ciphertextLength == 0)
                {
                    await ReadExactlyAsync(
                        source,
                        nonce,
                        cancellationToken).ConfigureAwait(false);

                    await ReadExactlyAsync(
                        source,
                        tag,
                        cancellationToken).ConfigureAwait(false);

                    byte[] finalAssociatedData =
                        VaultBackupPackageEncryption.CreateRecordAssociatedData(
                            completeHeader,
                            recordType: 2,
                            records.Count,
                            totalPlaintextBytes);

                    byte[] empty = [];

                    try
                    {
                        aes.Decrypt(
                            nonce,
                            empty,
                            tag,
                            empty,
                            finalAssociatedData);
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(
                            finalAssociatedData);
                    }

                    await EnsureEndOfStreamAsync(
                        source,
                        cancellationToken).ConfigureAwait(false);

                    // Ownership of the source and key transfers to the returned stream.
                    VaultBackupPackageEncryptionReadStream readStream =
                        new(
                            source,
                            packageKey,
                            completeHeader,
                            [.. records],
                            totalPlaintextBytes);

                    packageKey = null;
                    completeHeader = null;

                    return readStream;
                }

                if (ciphertextLength < 0 ||
                    ciphertextLength > VaultBackupPackageEncryption.ChunkSize)
                {
                    throw new InvalidDataException(
                        "The encrypted backup package contains an invalid record length.");
                }

                if (records.Count >= MaximumRecordCount ||
                    totalPlaintextBytes >
                    VaultBackupPackageEncryption.MaximumPlaintextBytes - ciphertextLength)
                {
                    throw new InvalidDataException(
                        "The decrypted backup package exceeds its supported size boundary.");
                }

                await ReadExactlyAsync(
                    source,
                    nonce,
                    cancellationToken).ConfigureAwait(false);

                await ReadExactlyAsync(
                    source,
                    tag,
                    cancellationToken).ConfigureAwait(false);

                byte[] ciphertext =
                    new byte[ciphertextLength];

                byte[] plaintext =
                    new byte[ciphertextLength];

                byte[] associatedData =
                    VaultBackupPackageEncryption.CreateRecordAssociatedData(
                        completeHeader,
                        recordType: 1,
                        records.Count,
                        ciphertextLength);

                try
                {
                    await ReadExactlyAsync(
                        source,
                        ciphertext,
                        cancellationToken).ConfigureAwait(false);

                    // Authenticate the complete record before exposing the seekable stream.
                    aes.Decrypt(
                        nonce,
                        ciphertext,
                        tag,
                        plaintext,
                        associatedData);

                    records.Add(
                        new RecordIndex(
                            recordOffset,
                            totalPlaintextBytes,
                            ciphertextLength));

                    totalPlaintextBytes =
                        checked(totalPlaintextBytes + ciphertextLength);
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(ciphertext);
                    CryptographicOperations.ZeroMemory(plaintext);
                    CryptographicOperations.ZeroMemory(nonce);
                    CryptographicOperations.ZeroMemory(tag);
                    CryptographicOperations.ZeroMemory(associatedData);
                }
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(fixedHeader);

            if (completeHeader is not null)
            {
                CryptographicOperations.ZeroMemory(completeHeader);
            }

            if (protectedPackageKey is not null)
            {
                CryptographicOperations.ZeroMemory(protectedPackageKey);
            }

            if (packageKey is not null)
            {
                CryptographicOperations.ZeroMemory(packageKey);
            }
        }
    }

    /// <summary>
    /// Gets whether the decrypted view supports reading.
    /// </summary>
    public override bool CanRead => !_disposed;

    /// <summary>
    /// Gets whether the decrypted view supports seeking.
    /// </summary>
    public override bool CanSeek => !_disposed;

    /// <summary>
    /// Gets whether the decrypted view supports writing.
    /// </summary>
    public override bool CanWrite => false;

    /// <summary>
    /// Gets the authenticated plaintext length.
    /// </summary>
    public override long Length
    {
        get
        {
            EnsureOpen();
            return _length;
        }
    }

    /// <summary>
    /// Gets or sets the current plaintext position.
    /// </summary>
    public override long Position
    {
        get
        {
            EnsureOpen();
            return _position;
        }

        set
        {
            EnsureOpen();

            ArgumentOutOfRangeException.ThrowIfNegative(value);

            _position = value;
        }
    }

    /// <summary>
    /// Reads plaintext bytes from the current logical position.
    /// </summary>
    public override int Read(
        byte[] buffer,
        int offset,
        int count)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        if (buffer.Length - offset < count)
        {
            throw new ArgumentException(
                "The destination range is outside the supplied buffer.");
        }

        return Read(
            buffer.AsSpan(offset, count));
    }

    /// <summary>
    /// Reads plaintext bytes from at most one authenticated record.
    /// </summary>
    public override int Read(
        Span<byte> buffer)
    {
        EnsureOpen();

        if (buffer.IsEmpty || _position >= _length)
        {
            return 0;
        }

        int recordIndex =
            FindRecordIndex(_position);

        LoadRecord(recordIndex);

        RecordIndex record =
            _records[recordIndex];

        int recordOffset =
            checked((int)(_position - record.PlaintextOffset));

        int bytesToCopy =
            Math.Min(
                buffer.Length,
                record.Length - recordOffset);

        _plaintextBuffer.AsSpan(
                recordOffset,
                bytesToCopy)
            .CopyTo(buffer);

        _position += bytesToCopy;

        return bytesToCopy;
    }

    /// <summary>
    /// Reads plaintext bytes asynchronously from the current logical position.
    /// </summary>
    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        EnsureOpen();

        cancellationToken.ThrowIfCancellationRequested();

        if (buffer.IsEmpty || _position >= _length)
        {
            return 0;
        }

        int recordIndex =
            FindRecordIndex(_position);

        await LoadRecordAsync(
            recordIndex,
            cancellationToken).ConfigureAwait(false);

        RecordIndex record =
            _records[recordIndex];

        int recordOffset =
            checked((int)(_position - record.PlaintextOffset));

        int bytesToCopy =
            Math.Min(
                buffer.Length,
                record.Length - recordOffset);

        _plaintextBuffer.AsMemory(
                recordOffset,
                bytesToCopy)
            .CopyTo(buffer);

        _position += bytesToCopy;

        return bytesToCopy;
    }

    /// <summary>
    /// Preserves the array-based asynchronous Stream contract.
    /// </summary>
    public override Task<int> ReadAsync(
        byte[] buffer,
        int offset,
        int count,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(buffer);
        ArgumentOutOfRangeException.ThrowIfNegative(offset);
        ArgumentOutOfRangeException.ThrowIfNegative(count);

        if (buffer.Length - offset < count)
        {
            throw new ArgumentException(
                "The destination range is outside the supplied buffer.");
        }

        return ReadAsync(
            buffer.AsMemory(offset, count),
            cancellationToken).AsTask();
    }

    /// <summary>
    /// Moves the logical plaintext position.
    /// </summary>
    public override long Seek(
        long offset,
        SeekOrigin origin)
    {
        EnsureOpen();

        long referencePosition =
            origin switch
            {
                SeekOrigin.Begin => 0,
                SeekOrigin.Current => _position,
                SeekOrigin.End => _length,
                _ => throw new ArgumentOutOfRangeException(nameof(origin))
            };

        long newPosition;

        try
        {
            newPosition =
                checked(referencePosition + offset);
        }
        catch (OverflowException exception)
        {
            throw new IOException(
                "The requested package position is outside the supported range.",
                exception);
        }

        if (newPosition < 0)
        {
            throw new IOException(
                "The requested package position cannot be negative.");
        }

        _position = newPosition;

        return _position;
    }

    /// <summary>
    /// Does nothing because the decrypted stream has no writable buffers.
    /// </summary>
    public override void Flush()
    {
        EnsureOpen();
    }

    /// <summary>
    /// Rejects changes to the authenticated plaintext length.
    /// </summary>
    public override void SetLength(long value)
    {
        throw new NotSupportedException(
            "The encrypted package read stream is read-only.");
    }

    /// <summary>
    /// Rejects attempts to write to the authenticated plaintext view.
    /// </summary>
    public override void Write(
        byte[] buffer,
        int offset,
        int count)
    {
        throw new NotSupportedException(
            "The encrypted package read stream is read-only.");
    }

    /// <summary>
    /// Releases the encrypted source, cryptographic state and plaintext buffer.
    /// </summary>
    protected override void Dispose(bool disposing)
    {
        if (_disposed)
        {
            base.Dispose(disposing);
            return;
        }

        _disposed = true;

        if (disposing)
        {
            try
            {
                _aes.Dispose();
            }
            finally
            {
                CryptographicOperations.ZeroMemory(_packageKey);
                CryptographicOperations.ZeroMemory(_header);
                CryptographicOperations.ZeroMemory(_plaintextBuffer);

                _source.Dispose();
            }
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Asynchronously releases the stream and its encrypted source.
    /// </summary>
    public override ValueTask DisposeAsync()
    {
        Dispose();

        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Loads and authenticates one record into the bounded plaintext cache.
    /// </summary>
    private void LoadRecord(int recordIndex)
    {
        if (_cachedRecordIndex == recordIndex)
        {
            return;
        }

        // Invalidate the previous cache before touching the new record.
        _cachedRecordIndex = -1;
        CryptographicOperations.ZeroMemory(_plaintextBuffer);

        RecordIndex record =
            _records[recordIndex];

        _source.Position =
            record.RecordOffset;

        Span<byte> recordLengthBuffer =
            stackalloc byte[sizeof(int)];

        ReadExactly(
            _source,
            recordLengthBuffer);

        int ciphertextLength =
            BinaryPrimitives.ReadInt32LittleEndian(
                recordLengthBuffer);

        if (ciphertextLength != record.Length)
        {
            throw new InvalidDataException(
                "An authenticated package record changed after envelope validation.");
        }

        byte[] nonce =
            new byte[VaultBackupPackageEncryption.NonceSizeBytes];

        byte[] tag =
            new byte[VaultBackupPackageEncryption.TagSizeBytes];

        byte[] ciphertext =
            new byte[record.Length];

        byte[] associatedData =
            VaultBackupPackageEncryption.CreateRecordAssociatedData(
                _header,
                recordType: 1,
                recordIndex,
                record.Length);

        try
        {
            ReadExactly(_source, nonce);
            ReadExactly(_source, tag);
            ReadExactly(_source, ciphertext);

            _aes.Decrypt(
                nonce,
                ciphertext,
                tag,
                _plaintextBuffer.AsSpan(0, record.Length),
                associatedData);

            _cachedRecordIndex =
                recordIndex;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(_plaintextBuffer);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(tag);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(associatedData);
        }
    }

    /// <summary>
    /// Loads and authenticates one record asynchronously into the bounded cache.
    /// </summary>
    private async Task LoadRecordAsync(
        int recordIndex,
        CancellationToken cancellationToken)
    {
        if (_cachedRecordIndex == recordIndex)
        {
            return;
        }

        // Invalidate the previous cache before touching the new record.
        _cachedRecordIndex = -1;
        CryptographicOperations.ZeroMemory(_plaintextBuffer);

        RecordIndex record =
            _records[recordIndex];

        _source.Position =
            record.RecordOffset;

        byte[] recordLengthBuffer =
            new byte[sizeof(int)];

        byte[] nonce =
            new byte[VaultBackupPackageEncryption.NonceSizeBytes];

        byte[] tag =
            new byte[VaultBackupPackageEncryption.TagSizeBytes];

        byte[] ciphertext =
            new byte[record.Length];

        byte[] associatedData =
            VaultBackupPackageEncryption.CreateRecordAssociatedData(
                _header,
                recordType: 1,
                recordIndex,
                record.Length);

        try
        {
            await ReadExactlyAsync(
                _source,
                recordLengthBuffer,
                cancellationToken).ConfigureAwait(false);

            int ciphertextLength =
                BinaryPrimitives.ReadInt32LittleEndian(
                    recordLengthBuffer);

            if (ciphertextLength != record.Length)
            {
                throw new InvalidDataException(
                    "An authenticated package record changed after envelope validation.");
            }

            await ReadExactlyAsync(
                _source,
                nonce,
                cancellationToken).ConfigureAwait(false);

            await ReadExactlyAsync(
                _source,
                tag,
                cancellationToken).ConfigureAwait(false);

            await ReadExactlyAsync(
                _source,
                ciphertext,
                cancellationToken).ConfigureAwait(false);

            _aes.Decrypt(
                nonce,
                ciphertext,
                tag,
                _plaintextBuffer.AsSpan(0, record.Length),
                associatedData);

            _cachedRecordIndex =
                recordIndex;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(_plaintextBuffer);
            throw;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(recordLengthBuffer);
            CryptographicOperations.ZeroMemory(nonce);
            CryptographicOperations.ZeroMemory(tag);
            CryptographicOperations.ZeroMemory(ciphertext);
            CryptographicOperations.ZeroMemory(associatedData);
        }
    }

    /// <summary>
    /// Finds the authenticated record containing a logical plaintext position.
    /// </summary>
    private int FindRecordIndex(long plaintextPosition)
    {
        int low = 0;
        int high = _records.Length - 1;

        while (low <= high)
        {
            int middle =
                low + ((high - low) / 2);

            RecordIndex record =
                _records[middle];

            if (plaintextPosition < record.PlaintextOffset)
            {
                high = middle - 1;
                continue;
            }

            long recordEnd =
                record.PlaintextOffset + record.Length;

            if (plaintextPosition >= recordEnd)
            {
                low = middle + 1;
                continue;
            }

            return middle;
        }

        throw new InvalidDataException(
            "The authenticated package record index is incomplete.");
    }

    /// <summary>
    /// Ensures the stream has not been disposed.
    /// </summary>
    private void EnsureOpen()
    {
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);
    }

    /// <summary>
    /// Reads a fixed-size field completely from a synchronous stream.
    /// </summary>
    private static void ReadExactly(
        Stream source,
        Span<byte> destination)
    {
        int totalBytesRead = 0;

        while (totalBytesRead < destination.Length)
        {
            int bytesRead =
                source.Read(
                    destination[totalBytesRead..]);

            if (bytesRead == 0)
            {
                throw new InvalidDataException(
                    "The encrypted backup package is truncated.");
            }

            totalBytesRead += bytesRead;
        }
    }

    /// <summary>
    /// Reads a fixed-size field completely from an asynchronous stream.
    /// </summary>
    private static async Task ReadExactlyAsync(
        Stream source,
        Memory<byte> destination,
        CancellationToken cancellationToken)
    {
        int totalBytesRead = 0;

        while (totalBytesRead < destination.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int bytesRead =
                await source.ReadAsync(
                    destination[totalBytesRead..],
                    cancellationToken).ConfigureAwait(false);

            if (bytesRead == 0)
            {
                throw new InvalidDataException(
                    "The encrypted backup package is truncated.");
            }

            totalBytesRead += bytesRead;
        }
    }

    /// <summary>
    /// Reads a record length while distinguishing clean end-of-stream
    /// from a partially written length field.
    /// </summary>
    private static async Task<bool> TryReadRecordLengthAsync(
        Stream source,
        byte[] lengthBuffer,
        CancellationToken cancellationToken)
    {
        int firstByteRead =
            await source.ReadAsync(
                lengthBuffer.AsMemory(0, 1),
                cancellationToken).ConfigureAwait(false);

        if (firstByteRead == 0)
        {
            return false;
        }

        await ReadExactlyAsync(
            source,
            lengthBuffer.AsMemory(1),
            cancellationToken).ConfigureAwait(false);

        return true;
    }

    /// <summary>
    /// Rejects any bytes following the authenticated completion record.
    /// </summary>
    private static async Task EnsureEndOfStreamAsync(
        Stream source,
        CancellationToken cancellationToken)
    {
        byte[] trailingByte = new byte[1];

        int bytesRead =
            await source.ReadAsync(
                trailingByte.AsMemory(),
                cancellationToken).ConfigureAwait(false);

        if (bytesRead != 0)
        {
            throw new InvalidDataException(
                "The encrypted backup package contains trailing data.");
        }
    }

    /// <summary>
    /// Stores the physical and logical positions for one authenticated record.
    /// </summary>
    private readonly record struct RecordIndex(
        long RecordOffset,
        long PlaintextOffset,
        int Length);
}
