using DeskVault.Infrastructure.Backup;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the standalone authenticated encryption envelope used by
/// version-two single-file DeskVault backup packages.
/// </summary>
public sealed class VaultBackupPackageEncryptionTests
{
    /// <summary>
    /// Verifies that a payload spanning multiple records is encrypted and
    /// can be authenticated and recovered without changing its bytes.
    /// </summary>
    [Fact]
    public async Task EncryptOpenReadStream_WhenPayloadSpansMultipleChunks_RoundTripsExactly()
    {
        // Arrange
        byte[] plaintext =
            RandomNumberGenerator.GetBytes(
                (VaultBackupPackageEncryption.ChunkSize * 2) + 173);

        // Act
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(plaintext);

        byte[] decrypted =
            await ReadAuthenticatedEnvelopeAsync(encrypted);

        // Assert
        Assert.True(
            VaultBackupPackageEncryption.IsEncryptedEnvelope(encrypted));

        Assert.False(
            encrypted.AsSpan().StartsWith("PK"u8));

        Assert.Equal(
            plaintext,
            decrypted);
    }

    /// <summary>
    /// Verifies that an empty input still receives an authenticated
    /// completion record and can be recovered as an empty payload.
    /// </summary>
    [Fact]
    public async Task EncryptOpenReadStream_WhenPayloadIsEmpty_RoundTripsExactly()
    {
        // Arrange
        byte[] plaintext = [];

        // Act
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(plaintext);

        byte[] decrypted =
            await ReadAuthenticatedEnvelopeAsync(encrypted);

        // Assert
        Assert.True(
            VaultBackupPackageEncryption.IsEncryptedEnvelope(encrypted));

        Assert.Empty(decrypted);
    }

    /// <summary>
    /// Verifies that changing encrypted data is detected by GCM authentication.
    /// </summary>
    [Fact]
    public async Task OpenReadStream_WhenCiphertextIsModified_ThrowsCryptographicException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                RandomNumberGenerator.GetBytes(4096));

        int headerLength =
            GetHeaderLength(encrypted);

        int firstCiphertextOffset =
            headerLength +
            sizeof(int) +
            VaultBackupPackageEncryption.NonceSizeBytes +
            VaultBackupPackageEncryption.TagSizeBytes;

        encrypted[firstCiphertextOffset] ^= 0x40;

        // Act / Assert
        await Assert.ThrowsAnyAsync<CryptographicException>(
            () => ReadAuthenticatedEnvelopeAsync(encrypted));
    }

    /// <summary>
    /// Verifies that modification of the wrapped package key is rejected
    /// by DPAPI or by authenticated record verification.
    /// </summary>
    [Fact]
    public async Task OpenReadStream_WhenProtectedPackageKeyIsModified_RejectsEnvelope()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                RandomNumberGenerator.GetBytes(1024));

        int headerLength =
            GetHeaderLength(encrypted);

        Assert.True(
            headerLength > VaultBackupPackageEncryption.FixedHeaderLength);

        encrypted[VaultBackupPackageEncryption.FixedHeaderLength] ^= 0x01;

        // Act / Assert
        await Assert.ThrowsAsync<CryptographicException>(
            () => ReadAuthenticatedEnvelopeAsync(encrypted));
    }

    /// <summary>
    /// Verifies that modification of the terminal authentication tag
    /// prevents the package from being accepted as complete.
    /// </summary>
    [Fact]
    public async Task OpenReadStream_WhenFinalAuthenticationTagIsModified_ThrowsCryptographicException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                RandomNumberGenerator.GetBytes(2048));

        encrypted[^1] ^= 0x20;

        // Act / Assert
        await Assert.ThrowsAnyAsync<CryptographicException>(
            () => ReadAuthenticatedEnvelopeAsync(encrypted));
    }

    /// <summary>
    /// Verifies that removing the authenticated completion record causes
    /// a package rejection even when all preceding data records are intact.
    /// </summary>
    [Fact]
    public async Task OpenReadStream_WhenCompletionRecordIsMissing_ThrowsInvalidDataException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                RandomNumberGenerator.GetBytes(2048));

        // The terminal record is exactly: four-byte zero length,
        // twelve-byte nonce and sixteen-byte authentication tag.
        byte[] truncated =
            encrypted[..^(
                sizeof(int) +
                VaultBackupPackageEncryption.NonceSizeBytes +
                VaultBackupPackageEncryption.TagSizeBytes)];

        // Act / Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => ReadAuthenticatedEnvelopeAsync(truncated));
    }

    /// <summary>
    /// Verifies that a valid completion record followed by extra bytes
    /// is rejected rather than silently accepted.
    /// </summary>
    [Fact]
    public async Task OpenReadStream_WhenTrailingBytesArePresent_ThrowsInvalidDataException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                RandomNumberGenerator.GetBytes(2048));

        byte[] withTrailingBytes =
            [.. encrypted, 0xA5];

        // Act / Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => ReadAuthenticatedEnvelopeAsync(withTrailingBytes));
    }

    /// <summary>
    /// Verifies that cancellation before authenticated read-stream creation
    /// prevents a plaintext view from being exposed.
    /// </summary>
    [Fact]
    public async Task OpenReadStream_WhenCancellationIsRequested_ThrowsOperationCanceledException()
    {
        // Arrange
        byte[] encrypted =
            await CreateEncryptedEnvelopeAsync(
                RandomNumberGenerator.GetBytes(1024));

        using var cancellationSource =
            new CancellationTokenSource();

        await cancellationSource.CancelAsync();

        using var source =
            new MemoryStream(
                encrypted,
                writable: false);

        // Act / Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => VaultBackupPackageEncryptionReadStream.OpenAsync(
                source,
                cancellationSource.Token));

        // Cancellation occurred before ownership could transfer to a read session.
        Assert.True(source.CanRead);
    }
    /// <summary>
    /// Creates a complete encrypted envelope using the production writer.
    /// </summary>
    /// <param name="plaintext">The inner ZIP bytes to encrypt.</param>
    /// <returns>The complete envelope bytes.</returns>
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
    /// Decrypts a complete in-memory envelope using the production reader.
    /// </summary>
    /// <param name="encrypted">The encrypted envelope bytes.</param>
    /// <returns>The recovered plaintext bytes.</returns>
    /// <summary>
    /// Reads a complete authenticated encrypted envelope through the
    /// production seekable read stream.
    /// </summary>
    /// <param name="encrypted">The complete encrypted envelope bytes.</param>
    /// <returns>The exact authenticated plaintext payload.</returns>
    private static async Task<byte[]> ReadAuthenticatedEnvelopeAsync(
        byte[] encrypted)
    {
        using var source =
            new MemoryStream(
                encrypted,
                writable: false);

        // The read-stream factory authenticates the entire envelope,
        // including the terminal completion record, before returning.
        await using VaultBackupPackageEncryptionReadStream authenticatedStream =
            await VaultBackupPackageEncryptionReadStream.OpenAsync(
                source,
                CancellationToken.None);

        using var destination =
            new MemoryStream();

        await authenticatedStream.CopyToAsync(
            destination,
            CancellationToken.None);

        return destination.ToArray();
    }
    /// <summary>
    /// Reads the protected-key length from a test envelope header and
    /// calculates the first encrypted record's offset.
    /// </summary>
    /// <param name="encrypted">The complete encrypted envelope.</param>
    /// <returns>The serialized header length.</returns>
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
}
