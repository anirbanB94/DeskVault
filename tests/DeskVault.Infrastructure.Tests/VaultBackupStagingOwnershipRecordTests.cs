using DeskVault.Infrastructure.Backup;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the durable backup staging-ownership record invariants.
/// </summary>
public sealed class VaultBackupStagingOwnershipRecordTests
{
    private static readonly DateTimeOffset CreatedAtUtc =
        new(2026, 12, 7, 4, 0, 0, TimeSpan.Zero);

    /// <summary>
    /// Verifies that a new record reserves its backup identity without
    /// claiming that the document inventory has already been captured.
    /// </summary>
    [Fact]
    public void Create_WhenArgumentsAreValid_ReturnsUncapturedOwnershipRecord()
    {
        // Arrange
        Guid backupId = Guid.NewGuid();

        // Act
        VaultBackupStagingOwnershipRecord record =
            VaultBackupStagingOwnershipRecord.Create(
                backupId,
                CreatedAtUtc);

        // Assert
        Assert.Equal(
            VaultBackupStagingOwnershipRecord.CurrentFormatVersion,
            record.FormatVersion);

        Assert.Equal(
            backupId,
            record.BackupId);

        Assert.Equal(
            CreatedAtUtc,
            record.CreatedAtUtc);

        Assert.False(
            record.DocumentInventoryCaptured);

        Assert.Empty(
            record.DocumentIds);
    }

    /// <summary>
    /// Verifies that inventory capture sorts identities deterministically.
    /// </summary>
    [Fact]
    public void WithDocumentInventory_WhenIdentitiesAreUnsorted_ReturnsSortedInventory()
    {
        // Arrange
        Guid firstDocumentId =
            Guid.Parse("00000000-0000-0000-0000-000000000001");

        Guid secondDocumentId =
            Guid.Parse("00000000-0000-0000-0000-000000000002");

        VaultBackupStagingOwnershipRecord record =
            CreateRecord();

        Guid[] documentIds =
        [
            secondDocumentId,
            firstDocumentId
        ];

        // Act
        VaultBackupStagingOwnershipRecord updatedRecord =
            record.WithDocumentInventory(
                documentIds);

        // Assert
        Assert.True(
            updatedRecord.DocumentInventoryCaptured);

        Assert.Equal(
            [
                firstDocumentId,
                secondDocumentId
            ],
            updatedRecord.DocumentIds);

        Assert.False(
            record.DocumentInventoryCaptured);
    }

    /// <summary>
    /// Verifies that a captured empty inventory differs from an
    /// inventory that has not yet been captured.
    /// </summary>
    [Fact]
    public void WithDocumentInventory_WhenNoDocumentsExist_MarksEmptyInventoryAsCaptured()
    {
        // Arrange
        VaultBackupStagingOwnershipRecord record =
            CreateRecord();

        // Act
        VaultBackupStagingOwnershipRecord updatedRecord =
            record.WithDocumentInventory(
                []);

        // Assert
        Assert.True(
            updatedRecord.DocumentInventoryCaptured);

        Assert.Empty(
            updatedRecord.DocumentIds);
    }

    /// <summary>
    /// Verifies that an empty document identity cannot enter the inventory.
    /// </summary>
    [Fact]
    public void WithDocumentInventory_WhenIdentityIsEmpty_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupStagingOwnershipRecord record =
            CreateRecord();

        // Act and Assert
        Assert.Throws<InvalidDataException>(
            () => record.WithDocumentInventory(
                [Guid.Empty]));
    }

    /// <summary>
    /// Verifies that duplicate document identities cannot enter the inventory.
    /// </summary>
    [Fact]
    public void WithDocumentInventory_WhenIdentityIsDuplicated_ThrowsInvalidDataException()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        VaultBackupStagingOwnershipRecord record =
            CreateRecord();

        // Act and Assert
        Assert.Throws<InvalidDataException>(
            () => record.WithDocumentInventory(
                [
                    documentId,
                    documentId
                ]));
    }

    /// <summary>
    /// Verifies that inventory cannot be captured more than once.
    /// </summary>
    [Fact]
    public void WithDocumentInventory_WhenInventoryWasAlreadyCaptured_ThrowsInvalidOperationException()
    {
        // Arrange
        VaultBackupStagingOwnershipRecord record =
            CreateRecord()
                .WithDocumentInventory(
                    []);

        // Act and Assert
        Assert.Throws<InvalidOperationException>(
            () => record.WithDocumentInventory(
                []));
    }

    /// <summary>
    /// Verifies that an unsupported record format is rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenFormatVersionIsUnsupported_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupStagingOwnershipRecord record =
            CreateRecord() with
            {
                FormatVersion =
                    VaultBackupStagingOwnershipRecord.CurrentFormatVersion + 1
            };

        // Act and Assert
        Assert.Throws<InvalidDataException>(
            () => record.Validate());
    }

    /// <summary>
    /// Verifies that a record cannot use an empty backup identity.
    /// </summary>
    [Fact]
    public void Validate_WhenBackupIdentityIsEmpty_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupStagingOwnershipRecord record =
            CreateRecord() with
            {
                BackupId = Guid.Empty
            };

        // Act and Assert
        Assert.Throws<InvalidDataException>(
            () => record.Validate());
    }

    /// <summary>
    /// Verifies that a non-UTC timestamp is rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenTimestampIsNotUtc_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupStagingOwnershipRecord record =
            CreateRecord() with
            {
                CreatedAtUtc =
                    new DateTimeOffset(
                        2026,
                        12,
                        7,
                        4,
                        0,
                        0,
                        TimeSpan.FromHours(5.5))
            };

        // Act and Assert
        Assert.Throws<InvalidDataException>(
            () => record.Validate());
    }

    /// <summary>
    /// Verifies that an incomplete inventory cannot contain document IDs.
    /// </summary>
    [Fact]
    public void Validate_WhenInventoryIsNotCapturedButContainsIds_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupStagingOwnershipRecord record =
            CreateRecord() with
            {
                DocumentInventoryCaptured = false,
                DocumentIds = [Guid.NewGuid()]
            };

        // Act and Assert
        Assert.Throws<InvalidDataException>(
            () => record.Validate());
    }

    /// <summary>
    /// Verifies that a captured inventory must be strictly ordered.
    /// </summary>
    [Fact]
    public void Validate_WhenCapturedInventoryIsUnsorted_ThrowsInvalidDataException()
    {
        // Arrange
        Guid firstDocumentId =
            Guid.Parse("00000000-0000-0000-0000-000000000001");

        Guid secondDocumentId =
            Guid.Parse("00000000-0000-0000-0000-000000000002");

        VaultBackupStagingOwnershipRecord record =
            CreateRecord() with
            {
                DocumentInventoryCaptured = true,
                DocumentIds =
                [
                    secondDocumentId,
                    firstDocumentId
                ]
            };

        // Act and Assert
        Assert.Throws<InvalidDataException>(
            () => record.Validate());
    }

    private static VaultBackupStagingOwnershipRecord CreateRecord()
    {
        return VaultBackupStagingOwnershipRecord.Create(
            Guid.NewGuid(),
            CreatedAtUtc);
    }
}
