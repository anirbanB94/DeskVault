using DeskVault.Infrastructure.Backup;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies that vault identity is derived deterministically from the
/// document-encryption and database-encryption key identities.
/// </summary>
public sealed class VaultBackupIdentityTests
{
    /// <summary>
    /// Confirms that the same pair of encryption-key identities always
    /// produces the same vault identity.
    /// </summary>
    [Fact]
    public void Create_WhenSameKeyPairIsSupplied_ReturnsDeterministicIdentity()
    {
        // Arrange
        Guid documentKeyId =
            Guid.Parse("11111111-1111-1111-1111-111111111111");

        Guid databaseKeyId =
            Guid.Parse("22222222-2222-2222-2222-222222222222");

        // Act
        string firstIdentity =
            VaultBackupIdentity.Create(
                documentKeyId,
                databaseKeyId);

        string secondIdentity =
            VaultBackupIdentity.Create(
                documentKeyId,
                databaseKeyId);

        // Assert
        // Repeating identity derivation must not create a new logical vault identity.
        Assert.Equal(
            firstIdentity,
            secondIdentity);

        Assert.Equal(
            64,
            firstIdentity.Length);
    }

    /// <summary>
    /// Confirms that document-key and database-key identities are not
    /// interchangeable when deriving the vault identity.
    /// </summary>
    [Fact]
    public void Create_WhenKeyIdentitiesAreReversed_ReturnsDifferentIdentity()
    {
        // Arrange
        Guid documentKeyId =
            Guid.Parse("11111111-1111-1111-1111-111111111111");

        Guid databaseKeyId =
            Guid.Parse("22222222-2222-2222-2222-222222222222");

        // Act
        string originalIdentity =
            VaultBackupIdentity.Create(
                documentKeyId,
                databaseKeyId);

        string reversedIdentity =
            VaultBackupIdentity.Create(
                databaseKeyId,
                documentKeyId);

        // Assert
        // The key-purpose ordering is part of the identity contract.
        Assert.NotEqual(
            originalIdentity,
            reversedIdentity);
    }

    /// <summary>
    /// Confirms that an empty document-encryption key identity is rejected.
    /// </summary>
    [Fact]
    public void Create_WhenDocumentKeyIdIsEmpty_ThrowsArgumentException()
    {
        // Arrange
        Guid databaseKeyId =
            Guid.NewGuid();

        // Act
        void act() =>
            VaultBackupIdentity.Create(
                Guid.Empty,
                databaseKeyId);

        // Assert
        Assert.ThrowsAny<ArgumentException>(act);
    }

    /// <summary>
    /// Confirms that an empty database-encryption key identity is rejected.
    /// </summary>
    [Fact]
    public void Create_WhenDatabaseKeyIdIsEmpty_ThrowsArgumentException()
    {
        // Arrange
        Guid documentKeyId =
            Guid.NewGuid();

        // Act
        void act() =>
            VaultBackupIdentity.Create(
                documentKeyId,
                Guid.Empty);

        // Assert
        Assert.ThrowsAny<ArgumentException>(act);
    }
}
