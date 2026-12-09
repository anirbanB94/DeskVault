using DeskVault.Infrastructure.Restore;

namespace DeskVault.Infrastructure.Tests;

public sealed class VaultRestoreCandidateStagingOwnershipRecordTests
{
    [Fact]
    public void Create_WhenValuesAreValid_ReturnsValidatedRecord()
    {
        // Arrange
        Guid candidateDirectoryId = Guid.NewGuid();
        Guid backupId = Guid.NewGuid();
        DateTimeOffset createdAtUtc = DateTimeOffset.UtcNow;

        // Act
        VaultRestoreCandidateStagingOwnershipRecord record =
            VaultRestoreCandidateStagingOwnershipRecord.Create(
                candidateDirectoryId,
                backupId,
                createdAtUtc);

        // Assert
        Assert.Equal(
            VaultRestoreCandidateStagingOwnershipRecord.CurrentFormatVersion,
            record.FormatVersion);

        Assert.Equal(
            candidateDirectoryId,
            record.CandidateDirectoryId);

        Assert.Equal(
            backupId,
            record.BackupId);

        Assert.Equal(
            createdAtUtc,
            record.CreatedAtUtc);

        record.Validate();
    }

    [Fact]
    public void Create_WhenCandidateDirectoryIdIsEmpty_ThrowsArgumentException()
    {
        // Arrange
        Guid backupId = Guid.NewGuid();

        // Act
        ArgumentException exception =
            Assert.Throws<ArgumentException>(
                () => VaultRestoreCandidateStagingOwnershipRecord.Create(
                    Guid.Empty,
                    backupId,
                    DateTimeOffset.UtcNow));

        // Assert
        Assert.Equal(
            "candidateDirectoryId",
            exception.ParamName);
    }

    [Fact]
    public void Create_WhenBackupIdIsEmpty_ThrowsArgumentException()
    {
        // Arrange
        Guid candidateDirectoryId = Guid.NewGuid();

        // Act
        ArgumentException exception =
            Assert.Throws<ArgumentException>(
                () => VaultRestoreCandidateStagingOwnershipRecord.Create(
                    candidateDirectoryId,
                    Guid.Empty,
                    DateTimeOffset.UtcNow));

        // Assert
        Assert.Equal(
            "backupId",
            exception.ParamName);
    }

    [Fact]
    public void Create_WhenTimestampIsNotUtc_ThrowsInvalidDataException()
    {
        // Arrange
        DateTimeOffset localTimestamp =
            new(
                2026,
                12,
                7,
                10,
                0,
                0,
                TimeSpan.FromHours(5.5));

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => VaultRestoreCandidateStagingOwnershipRecord.Create(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    localTimestamp));

        // Assert
        Assert.Contains(
            "UTC",
            exception.Message);
    }

    [Fact]
    public void Create_WhenTimestampIsDefault_ThrowsInvalidDataException()
    {
        // Arrange
        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => VaultRestoreCandidateStagingOwnershipRecord.Create(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    default));

        // Assert
        Assert.Contains(
            "timestamp",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_WhenFormatVersionIsUnsupported_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreCandidateStagingOwnershipRecord record =
            CreateValidRecord() with
            {
                FormatVersion =
                    VaultRestoreCandidateStagingOwnershipRecord.CurrentFormatVersion + 1
            };

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                record.Validate);

        // Assert
        Assert.Contains(
            "format version",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_WhenCandidateDirectoryIdIsEmpty_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreCandidateStagingOwnershipRecord record =
            CreateValidRecord() with
            {
                CandidateDirectoryId = Guid.Empty
            };

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                record.Validate);

        // Assert
        Assert.Contains(
            "empty identity",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_WhenBackupIdIsEmpty_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreCandidateStagingOwnershipRecord record =
            CreateValidRecord() with
            {
                BackupId = Guid.Empty
            };

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                record.Validate);

        // Assert
        Assert.Contains(
            "empty identity",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_WhenTimestampHasNonUtcOffset_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreCandidateStagingOwnershipRecord record =
            CreateValidRecord() with
            {
                CreatedAtUtc = new DateTimeOffset(
                    2026,
                    12,
                    7,
                    10,
                    0,
                    0,
                    TimeSpan.FromHours(5.5))
            };

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                record.Validate);

        // Assert
        Assert.Contains(
            "UTC",
            exception.Message);
    }

    private static VaultRestoreCandidateStagingOwnershipRecord CreateValidRecord()
    {
        return VaultRestoreCandidateStagingOwnershipRecord.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            DateTimeOffset.UtcNow);
    }
}
