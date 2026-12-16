using DeskVault.Infrastructure.Backup;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the seekable authenticated read view over encrypted backup packages.
/// </summary>
/// <remarks>
/// Tests use the production envelope writer and reader over in-memory streams.
/// Every test follows Arrange, Act and Assert.
/// </remarks>
public sealed class VaultBackupPackageEncryptionReadStreamTests
{
    /// <summary>
    /// Verifies random-access reads across multiple authenticated records.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenEnvelopeIsValid_SupportsRandomSeekAndRead()
    {
        // Arrange
        byte[] plaintext =
            RandomNumberGenerator.GetBytes(
                (VaultBackupPackageEncryption.ChunkSize * 2) + 193);

        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(plaintext);

        var source =
            new MemoryStream(
                encrypted,
                writable: false);

        // Act
        await using VaultBackupPackageEncryptionReadStream readStream =
            await VaultBackupPackageEncryptionReadStream.OpenAsync(
                source,
                CancellationToken.None);

        readStream.Seek(
            VaultBackupPackageEncryption.ChunkSize + 37,
            SeekOrigin.Begin);

        byte[] randomAccessBuffer =
            new byte[4096];

        int randomAccessBytesRead =
            await readStream.ReadAsync(
                randomAccessBuffer,
                CancellationToken.None);

        readStream.Position = 0;

        using var completeContent =
            new MemoryStream();

        await readStream.CopyToAsync(
            completeContent,
            CancellationToken.None);

        // Assert
        Assert.True(readStream.CanRead);
        Assert.True(readStream.CanSeek);
        Assert.False(readStream.CanWrite);

        Assert.Equal(
            plaintext.LongLength,
            readStream.Length);

        Assert.Equal(
            4096,
            randomAccessBytesRead);

        Assert.Equal(
            plaintext.AsSpan(
                VaultBackupPackageEncryption.ChunkSize + 37,
                4096).ToArray(),
            randomAccessBuffer);

        Assert.Equal(
            plaintext,
            completeContent.ToArray());
    }

    /// <summary>
    /// Verifies an authenticated empty envelope exposes a zero-length stream.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenEnvelopeContainsEmptyPayload_ReturnsEmptyStream()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync([]);

        var source =
            new MemoryStream(
                encrypted,
                writable: false);

        // Act
        await using VaultBackupPackageEncryptionReadStream readStream =
            await VaultBackupPackageEncryptionReadStream.OpenAsync(
                source,
                CancellationToken.None);

        byte[] buffer = new byte[1];

        int bytesRead =
            await readStream.ReadAsync(
                buffer,
                CancellationToken.None);

        // Assert
        Assert.Equal(0, readStream.Length);
        Assert.Equal(0, bytesRead);
    }

    /// <summary>
    /// Verifies all data records are authenticated before the stream is returned.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenCiphertextIsModified_ThrowsCryptographicException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                RandomNumberGenerator.GetBytes(4096));

        int headerLength =
            GetHeaderLength(encrypted);

        int ciphertextOffset =
            headerLength +
            sizeof(int) +
            VaultBackupPackageEncryption.NonceSizeBytes +
            VaultBackupPackageEncryption.TagSizeBytes;

        encrypted[ciphertextOffset] ^= 0x40;

        using var source =
            new MemoryStream(
                encrypted,
                writable: false);

        // Act / Assert
        await Assert.ThrowsAnyAsync<CryptographicException>(
            () => VaultBackupPackageEncryptionReadStream.OpenAsync(
                source,
                CancellationToken.None));
    }

    /// <summary>
    /// Verifies modification of the completion tag is detected.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenCompletionTagIsModified_ThrowsCryptographicException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                RandomNumberGenerator.GetBytes(4096));

        encrypted[^1] ^= 0x20;

        using var source =
            new MemoryStream(
                encrypted,
                writable: false);

        // Act / Assert
        await Assert.ThrowsAnyAsync<CryptographicException>(
            () => VaultBackupPackageEncryptionReadStream.OpenAsync(
                source,
                CancellationToken.None));
    }

    /// <summary>
    /// Verifies an envelope without its authenticated completion record is rejected.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenCompletionRecordIsMissing_ThrowsInvalidDataException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                RandomNumberGenerator.GetBytes(4096));

        byte[] truncated =
            encrypted[..^(
                sizeof(int) +
                VaultBackupPackageEncryption.NonceSizeBytes +
                VaultBackupPackageEncryption.TagSizeBytes)];

        using var source =
            new MemoryStream(
                truncated,
                writable: false);

        // Act / Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => VaultBackupPackageEncryptionReadStream.OpenAsync(
                source,
                CancellationToken.None));
    }

    /// <summary>
    /// Verifies bytes following the authenticated completion record are rejected.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenTrailingBytesArePresent_ThrowsInvalidDataException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                RandomNumberGenerator.GetBytes(4096));

        byte[] withTrailingData =
            [.. encrypted, 0xA5];

        using var source =
            new MemoryStream(
                withTrailingData,
                writable: false);

        // Act / Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => VaultBackupPackageEncryptionReadStream.OpenAsync(
                source,
                CancellationToken.None));
    }

    /// <summary>
    /// Verifies cancellation before envelope processing is observed immediately.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenCancellationIsRequested_ThrowsOperationCanceledException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                RandomNumberGenerator.GetBytes(1024));

        using var source =
            new MemoryStream(
                encrypted,
                writable: false);

        using var cancellationSource =
            new CancellationTokenSource();

        await cancellationSource.CancelAsync();

        // Act / Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => VaultBackupPackageEncryptionReadStream.OpenAsync(
                source,
                cancellationSource.Token));
    }

    /// <summary>
    /// Verifies a non-seekable encrypted source is rejected without taking ownership.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenSourceIsNotSeekable_ThrowsArgumentException()
    {
        // Arrange
        using var backingStream =
            new MemoryStream();

        await using (VaultBackupPackageEncryptionWriteStream writer =
            await VaultBackupPackageEncryption.CreateWriteStreamAsync(
                backingStream,
                CancellationToken.None))
        {
            await writer.WriteAsync(
                new byte[] { 0x01, 0x02, 0x03 },
                CancellationToken.None);

            await writer.CompleteAsync(
                CancellationToken.None);
        }

        using var source =
            new NonSeekableReadStream(
                backingStream.ToArray());

        // Act / Assert
        await Assert.ThrowsAsync<ArgumentException>(
            () => VaultBackupPackageEncryptionReadStream.OpenAsync(
                source,
                CancellationToken.None));

        Assert.True(source.CanRead);
    }

    /// <summary>
    /// Verifies that an unsupported physical envelope version is rejected before key recovery.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenPhysicalEnvelopeVersionIsUnsupported_ThrowsInvalidDataException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                [0x01, 0x02, 0x03]);

        BinaryPrimitives.WriteUInt32LittleEndian(
            encrypted.AsSpan(8, sizeof(uint)),
            VaultBackupPackageEncryption.CurrentFormatVersion + 1);

        using var source =
            new MemoryStream(
                encrypted,
                writable: false);

        // Act
        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(
                () => VaultBackupPackageEncryptionReadStream.OpenAsync(
                    source,
                    CancellationToken.None));

        // Assert
        Assert.Contains(
            "version",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that a declared chunk size different from the fixed protocol size is rejected.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenDeclaredChunkSizeIsUnsupported_ThrowsInvalidDataException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                [0x01, 0x02, 0x03]);

        BinaryPrimitives.WriteInt32LittleEndian(
            encrypted.AsSpan(12, sizeof(int)),
            VaultBackupPackageEncryption.ChunkSize + 1);

        using var source =
            new MemoryStream(
                encrypted,
                writable: false);

        // Act
        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(
                () => VaultBackupPackageEncryptionReadStream.OpenAsync(
                    source,
                    CancellationToken.None));

        // Assert
        Assert.Contains(
            "chunk size",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that zero or excessive protected-key lengths are rejected before DPAPI recovery.
    /// </summary>
    [Theory]
    [InlineData(0)]
    [InlineData(VaultBackupPackageEncryption.MaximumProtectedKeyBytes + 1)]
    public async Task OpenAsync_WhenProtectedKeyLengthIsOutsideSupportedBounds_ThrowsInvalidDataException(
        int protectedKeyLength)
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                [0x01, 0x02, 0x03]);

        BinaryPrimitives.WriteInt32LittleEndian(
            encrypted.AsSpan(16, sizeof(int)),
            protectedKeyLength);

        using var source =
            new MemoryStream(
                encrypted,
                writable: false);

        // Act
        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(
                () => VaultBackupPackageEncryptionReadStream.OpenAsync(
                    source,
                    CancellationToken.None));

        // Assert
        Assert.Contains(
            "protected-key length",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that negative or oversized data-record lengths are rejected.
    /// </summary>
    [Theory]
    [InlineData(-1)]
    [InlineData(VaultBackupPackageEncryption.ChunkSize + 1)]
    public async Task OpenAsync_WhenDataRecordLengthIsOutsideSupportedBounds_ThrowsInvalidDataException(
        int recordLength)
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                [0x01, 0x02, 0x03]);

        int headerLength =
            GetHeaderLength(encrypted);

        BinaryPrimitives.WriteInt32LittleEndian(
            encrypted.AsSpan(headerLength, sizeof(int)),
            recordLength);

        using var source =
            new MemoryStream(
                encrypted,
                writable: false);

        // Act / Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => VaultBackupPackageEncryptionReadStream.OpenAsync(
                source,
                CancellationToken.None));
    }

    /// <summary>
    /// Verifies that an incomplete record-length field is rejected as truncated input.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenRecordLengthFieldIsTruncated_ThrowsInvalidDataException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                [0x01, 0x02, 0x03]);

        int headerLength =
            GetHeaderLength(encrypted);

        byte[] truncatedEnvelope =
            encrypted[..(headerLength + sizeof(int) - 1)];

        using var source =
            new MemoryStream(
                truncatedEnvelope,
                writable: false);

        // Act / Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => VaultBackupPackageEncryptionReadStream.OpenAsync(
                source,
                CancellationToken.None));
    }

    /// <summary>
    /// Creates a complete production encrypted envelope for a plaintext payload.
    /// </summary>
    /// <param name="plaintext">The inner archive bytes.</param>
    /// <returns>The complete encrypted envelope.</returns>
    private static async Task<byte[]> CreateEncryptedEnvelopeAsync(
        byte[] plaintext)
    {
        using var destination =
            new MemoryStream();

        await using (VaultBackupPackageEncryptionWriteStream writer =
            await VaultBackupPackageEncryption.CreateWriteStreamAsync(
                destination,
                CancellationToken.None))
        {
            await writer.WriteAsync(
                plaintext.AsMemory(),
                CancellationToken.None);

            await writer.CompleteAsync(
                CancellationToken.None);
        }

        return destination.ToArray();
    }

    /// <summary>
    /// Calculates the complete serialized header length from an envelope.
    /// </summary>
    /// <param name="encrypted">The encrypted envelope.</param>
    /// <returns>The complete header length.</returns>
    private static int GetHeaderLength(
        byte[] encrypted)
    {
        Assert.True(
            encrypted.Length >= VaultBackupPackageEncryption.FixedHeaderLength);

        int protectedKeyLength =
            BinaryPrimitives.ReadInt32LittleEndian(
                encrypted.AsSpan(16, sizeof(int)));

        Assert.InRange(
            protectedKeyLength,
            1,
            VaultBackupPackageEncryption.MaximumProtectedKeyBytes);

        return checked(
            VaultBackupPackageEncryption.FixedHeaderLength +
            protectedKeyLength);
    }

    /// <summary>
    /// Provides a read-only stream that intentionally does not support seeking.
    /// </summary>
    private sealed class NonSeekableReadStream : Stream
    {
        private readonly MemoryStream _inner;

        /// <summary>
        /// Initializes the non-seekable test stream.
        /// </summary>
        internal NonSeekableReadStream(byte[] content)
        {
            _inner =
                new MemoryStream(
                    content,
                    writable: false);
        }

        public override bool CanRead => _inner.CanRead;
        public override bool CanSeek => false;
        public override bool CanWrite => false;
        public override long Length => throw new NotSupportedException();

        public override long Position
        {
            get => throw new NotSupportedException();
            set => throw new NotSupportedException();
        }

        public override int Read(
            byte[] buffer,
            int offset,
            int count)
        {
            return _inner.Read(
                buffer,
                offset,
                count);
        }

        public override ValueTask<int> ReadAsync(
            Memory<byte> buffer,
            CancellationToken cancellationToken = default)
        {
            return _inner.ReadAsync(
                buffer,
                cancellationToken);
        }

        public override void Flush()
        {
            throw new NotSupportedException();
        }

        public override long Seek(
            long offset,
            SeekOrigin origin)
        {
            throw new NotSupportedException();
        }

        public override void SetLength(long value)
        {
            throw new NotSupportedException();
        }

        public override void Write(
            byte[] buffer,
            int offset,
            int count)
        {
            throw new NotSupportedException();
        }

        protected override void Dispose(bool disposing)
        {
            if (disposing)
            {
                _inner.Dispose();
            }

            base.Dispose(disposing);
        }
    }
}
