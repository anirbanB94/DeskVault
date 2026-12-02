using DeskVault.Infrastructure.Services;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the ownership, disposal and key-separation guarantees
/// provided by <see cref="VaultKeyRecoveryMaterial"/>.
/// </summary>
public sealed class VaultKeyRecoveryMaterialTests
{
    /// <summary>
    /// Verifies that disposing the recovery result clears both owned
    /// key buffers and prevents subsequent access to either key.
    /// </summary>
    [Fact]
    public void Dispose_ClearsBothKeyBuffersAndRejectsFurtherAccess()
    {
        // Arrange
        var (DocumentKey, DatabaseKey, DocumentKeyBytes, DatabaseKeyBytes) = CreateKeyPair();

        var recoveryMaterial =
            new VaultKeyRecoveryMaterial(
                DocumentKey,
                DatabaseKey);

        // Act
        recoveryMaterial.Dispose();

        // Assert
        // The recovery result owns both buffers, so disposal must
        // clear the original arrays supplied during construction.
        AssertBufferCleared(
            DocumentKeyBytes);

        AssertBufferCleared(
            DatabaseKeyBytes);

        Assert.Throws<ObjectDisposedException>(
            () => _ = recoveryMaterial.DocumentKey);

        Assert.Throws<ObjectDisposedException>(
            () => _ = recoveryMaterial.DatabaseKey);
    }

    /// <summary>
    /// Verifies that repeated disposal is safe and does not leave
    /// either recovered key buffer uncleared.
    /// </summary>
    [Fact]
    public void Dispose_WhenCalledMultipleTimes_RemainsSafe()
    {
        // Arrange
        var (DocumentKey, DatabaseKey, DocumentKeyBytes, DatabaseKeyBytes) = CreateKeyPair();

        var recoveryMaterial =
            new VaultKeyRecoveryMaterial(
                DocumentKey,
                DatabaseKey);

        // Act
        recoveryMaterial.Dispose();
        recoveryMaterial.Dispose();

        // Assert
        AssertBufferCleared(
            DocumentKeyBytes);

        AssertBufferCleared(
            DatabaseKeyBytes);
    }

    /// <summary>
    /// Verifies that a recovery result cannot contain document and
    /// database keys with the same key identity.
    /// </summary>
    [Fact]
    public void Constructor_WhenKeyIdentitiesAreSame_RejectsRecoveryPair()
    {
        // Arrange
        Guid sharedKeyId =
            Guid.NewGuid();

        var (DocumentKey, DatabaseKey, DocumentKeyBytes, DatabaseKeyBytes) =
            CreateKeyPair(sharedKeyId);

        try
        {
            // Act
            void createRecoveryMaterial()
            {
                _ = new VaultKeyRecoveryMaterial(
                    DocumentKey,
                    DatabaseKey);
            }

            // Assert
            Assert.Throws<CryptographicException>(createRecoveryMaterial);
        }
        finally
        {
            // Construction failed, so ownership must remain with
            // the caller and both buffers must be cleared here.
            CryptographicOperations.ZeroMemory(
                DocumentKeyBytes);

            CryptographicOperations.ZeroMemory(
                DatabaseKeyBytes);
        }
    }

    /// <summary>
    /// Verifies that separate key identities and separate arrays do
    /// not permit identical underlying key material in the recovery pair.
    /// </summary>
    [Fact]
    public void Constructor_WhenKeyBytesAreIdentical_RejectsRecoveryPair()
    {
        // Arrange
        byte[] documentKeyBytes =
            RandomNumberGenerator.GetBytes(
                EncryptionKeyMaterial.KeySizeBytes);

        // Use a separate array with identical contents to verify that
        // the check detects duplicated key material, not just shared references.
        byte[] databaseKeyBytes =
            [.. documentKeyBytes];

        var documentKey =
            new EncryptionKeyMaterial(
                documentKeyBytes,
                Guid.NewGuid(),
                keyVersion: 1);

        var databaseKey =
            new EncryptionKeyMaterial(
                databaseKeyBytes,
                Guid.NewGuid(),
                keyVersion: 1);

        try
        {
            // Act
            void createRecoveryMaterial()
            {
                _ = new VaultKeyRecoveryMaterial(
                    documentKey,
                    databaseKey);
            }

            // Assert
            Assert.Throws<CryptographicException>(createRecoveryMaterial);
        }
        finally
        {
            // Neither buffer transfers ownership when construction fails.
            CryptographicOperations.ZeroMemory(
                documentKeyBytes);

            CryptographicOperations.ZeroMemory(
                databaseKeyBytes);
        }
    }

    /// <summary>
    /// Creates a pair of independent key materials with distinct
    /// identities and separately owned byte arrays.
    /// </summary>
    /// <param name="sharedKeyId">
    /// Optional identity to assign to both keys when testing rejection
    /// of duplicate key identities.
    /// </param>
    /// <returns>
    /// The two key materials and their original byte buffers.
    /// </returns>
    private static (
        EncryptionKeyMaterial DocumentKey,
        EncryptionKeyMaterial DatabaseKey,
        byte[] DocumentKeyBytes,
        byte[] DatabaseKeyBytes)
        CreateKeyPair(Guid? sharedKeyId = null)
    {
        byte[] documentKeyBytes =
            RandomNumberGenerator.GetBytes(
                EncryptionKeyMaterial.KeySizeBytes);

        byte[] databaseKeyBytes =
            RandomNumberGenerator.GetBytes(
                EncryptionKeyMaterial.KeySizeBytes);

        Guid documentKeyId =
            sharedKeyId ?? Guid.NewGuid();

        Guid databaseKeyId =
            sharedKeyId ?? Guid.NewGuid();

        var documentKey =
            new EncryptionKeyMaterial(
                documentKeyBytes,
                documentKeyId,
                keyVersion: 1);

        var databaseKey =
            new EncryptionKeyMaterial(
                databaseKeyBytes,
                databaseKeyId,
                keyVersion: 1);

        return (
            documentKey,
            databaseKey,
            documentKeyBytes,
            databaseKeyBytes);
    }

    /// <summary>
    /// Verifies that every byte in a key buffer has been zeroed.
    /// </summary>
    /// <param name="keyBytes">The key buffer to inspect.</param>
    private static void AssertBufferCleared(byte[] keyBytes)
    {
        Assert.All(
            keyBytes,
            value => Assert.Equal(0, value));
    }
}
