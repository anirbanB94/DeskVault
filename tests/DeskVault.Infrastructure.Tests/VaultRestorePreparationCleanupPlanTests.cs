using DeskVault.Infrastructure.Restore;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the immutable inventory and path-boundary contract for
/// interrupted restore-preparation cleanup.
/// </summary>
public sealed class VaultRestorePreparationCleanupPlanTests
{
    [Fact]
    public void Create_WhenInventoryIsValid_ReturnsDeterministicallyOrderedPlan()
    {
        // Arrange
        VaultRestorePreparationIntent intent =
            CreateIntent();

        VaultRestorePreparationCleanupEntry[] entries =
            CreateValidEntries(intent);

        // Act
        VaultRestorePreparationCleanupPlan plan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                entries,
                DateTimeOffset.UtcNow);

        // Assert
        plan.Validate(intent);

        Assert.Equal(
            VaultRestorePreparationCleanupPlan.CurrentFormatVersion,
            plan.FormatVersion);

        Assert.Equal(
            intent.OperationId,
            plan.OperationId);

        Assert.Equal(
            intent.CanonicalDatabaseSha256,
            plan.CanonicalDatabaseSha256);

        VaultRestorePreparationCleanupEntry[] ordered =
            [.. plan.Entries
                .OrderBy(entry => entry.Root)
                .ThenBy(
                    entry => entry.RelativePath,
                    StringComparer.OrdinalIgnoreCase)
                .ThenBy(
                    entry => entry.RelativePath,
                    StringComparer.Ordinal)];

        Assert.Equal(
            ordered,
            plan.Entries);
    }

    [Fact]
    public void Create_WhenInventoryIsEmpty_AllowsNoArtifactPreparationState()
    {
        // Arrange
        VaultRestorePreparationIntent intent =
            CreateIntent();

        // Act
        VaultRestorePreparationCleanupPlan plan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                [],
                DateTimeOffset.UtcNow);

        // Assert
        Assert.Empty(plan.Entries);
        plan.Validate(intent);
    }

    [Fact]
    public void Validate_WhenIntentIdentityDoesNotMatch_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestorePreparationIntent intent =
            CreateIntent();

        VaultRestorePreparationCleanupPlan plan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                CreateValidEntries(intent),
                DateTimeOffset.UtcNow);

        VaultRestorePreparationIntent otherIntent =
            CreateIntent();

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => plan.Validate(otherIntent));

        // Assert
        Assert.Contains(
            "does not match",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_WhenOperationAndCandidateIdentifiersCollide_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestorePreparationIntent intent =
            CreateIntent();

        VaultRestorePreparationCleanupPlan plan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                CreateValidEntries(intent),
                DateTimeOffset.UtcNow);

        VaultRestorePreparationCleanupPlan invalidPlan =
            plan with
            {
                RequestedCandidateDirectoryId =
                    plan.OperationId
            };

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => invalidPlan.Validate(intent));

        // Assert
        Assert.Contains(
            "identifiers must be unique",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_WhenEntryUsesPathTraversal_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestorePreparationIntent intent =
            CreateIntent();

        VaultRestorePreparationCleanupPlan plan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                CreateValidEntries(intent),
                DateTimeOffset.UtcNow);

        VaultRestorePreparationCleanupEntry[] invalidEntries =
        [
            new(
                VaultRestorePreparationCleanupRoot.RestoreStagingRoot,
                $"{intent.RequestedCandidateDirectoryId:N}/../outside.bin",
                false)
        ];

        VaultRestorePreparationCleanupPlan invalidPlan =
            plan with
            {
                Entries = invalidEntries
            };

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => invalidPlan.Validate(intent));

        // Assert
        Assert.Contains(
            "unsafe path segment",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_WhenEntryIsOutsideReservedCandidateDirectories_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestorePreparationIntent intent =
            CreateIntent();

        VaultRestorePreparationCleanupPlan plan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                CreateValidEntries(intent),
                DateTimeOffset.UtcNow);

        VaultRestorePreparationCleanupEntry[] invalidEntries =
        [
            new(
                VaultRestorePreparationCleanupRoot.RestoreStagingRoot,
                $"{Guid.NewGuid():N}",
                true)
        ];

        VaultRestorePreparationCleanupPlan invalidPlan =
            plan with
            {
                Entries = invalidEntries
            };

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => invalidPlan.Validate(intent));

        // Assert
        Assert.Contains(
            "outside the candidate directories",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_WhenRollbackBackupIdentityDoesNotMatch_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestorePreparationIntent intent =
            CreateIntent();

        VaultRestorePreparationCleanupPlan plan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                CreateValidEntries(intent),
                DateTimeOffset.UtcNow);

        VaultRestorePreparationCleanupEntry[] invalidEntries =
        [
            new(
                VaultRestorePreparationCleanupRoot.RollbackBackupRoot,
                $"{intent.OperationId:N}/DeskVault-Backup-{Guid.NewGuid():N}",
                true)
        ];

        VaultRestorePreparationCleanupPlan invalidPlan =
            plan with
            {
                Entries = invalidEntries
            };

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => invalidPlan.Validate(intent));

        // Assert
        Assert.Contains(
            "outside the backup directory",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_WhenParentDirectoryIsMissing_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestorePreparationIntent intent =
            CreateIntent();

        VaultRestorePreparationCleanupPlan plan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                CreateValidEntries(intent),
                DateTimeOffset.UtcNow);

        VaultRestorePreparationCleanupEntry[] invalidEntries =
        [
            new(
                VaultRestorePreparationCleanupRoot.RestoreStagingRoot,
                $"{intent.RequestedCandidateDirectoryId:N}/Database/DeskVault.db",
                false)
        ];

        VaultRestorePreparationCleanupPlan invalidPlan =
            plan with
            {
                Entries = invalidEntries
            };

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => invalidPlan.Validate(intent));

        // Assert
        Assert.Contains(
            "without its parent directory",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Validate_WhenEntryHasBackslash_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestorePreparationIntent intent =
            CreateIntent();

        VaultRestorePreparationCleanupPlan plan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                CreateValidEntries(intent),
                DateTimeOffset.UtcNow);

        VaultRestorePreparationCleanupEntry[] invalidEntries =
        [
            new(
                VaultRestorePreparationCleanupRoot.RestoreStagingRoot,
                $"{intent.RequestedCandidateDirectoryId:N}\\Database",
                true)
        ];

        VaultRestorePreparationCleanupPlan invalidPlan =
            plan with
            {
                Entries = invalidEntries
            };

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => invalidPlan.Validate(intent));

        // Assert
        Assert.Contains(
            "invalid relative path",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Create_WhenTimestampIsNotUtc_ThrowsArgumentException()
    {
        // Arrange
        VaultRestorePreparationIntent intent =
            CreateIntent();

        DateTimeOffset nonUtcTimestamp =
            new(
                2026,
                12,
                7,
                10,
                0,
                0,
                TimeSpan.FromHours(5.5));

        // Act
        ArgumentException exception =
            Assert.Throws<ArgumentException>(
                () => VaultRestorePreparationCleanupPlan.Create(
                    intent,
                    CreateValidEntries(intent),
                    nonUtcTimestamp));

        // Assert
        Assert.Equal(
            "createdAtUtc",
            exception.ParamName);
    }

    [Fact]
    public void Validate_WhenCleanupPlanFingerprintIsInvalid_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestorePreparationIntent intent =
            CreateIntent();

        VaultRestorePreparationCleanupPlan plan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                CreateValidEntries(intent),
                DateTimeOffset.UtcNow);

        VaultRestorePreparationCleanupPlan invalidPlan =
            plan with
            {
                CanonicalDatabaseSha256 = "invalid"
            };

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => invalidPlan.Validate(intent));

        // Assert
        Assert.Contains(
            "does not match its durable intent",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    private static VaultRestorePreparationIntent CreateIntent()
    {
        return VaultRestorePreparationIntent.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            new string('B', 64),
            DateTimeOffset.UtcNow);
    }

    private static VaultRestorePreparationCleanupEntry[] CreateValidEntries(
        VaultRestorePreparationIntent intent)
    {
        string candidateId =
            intent.RequestedCandidateDirectoryId.ToString("N");

        string operationId =
            intent.OperationId.ToString("N");

        string stagingBackupDirectory =
            $".DeskVault-Backup-{intent.PreviousBackupId:N}.staging";

        return
        [
            new(
                VaultRestorePreparationCleanupRoot.RollbackBackupRoot,
                operationId,
                true),

            new(
                VaultRestorePreparationCleanupRoot.RollbackBackupRoot,
                $"{operationId}/{stagingBackupDirectory}",
                true),

            new(
                VaultRestorePreparationCleanupRoot.RollbackBackupRoot,
                $"{operationId}/{stagingBackupDirectory}/Database",
                true),

            new(
                VaultRestorePreparationCleanupRoot.RollbackBackupRoot,
                $"{operationId}/{stagingBackupDirectory}/Database/DeskVault.db",
                false),

            new(
                VaultRestorePreparationCleanupRoot.RollbackBackupRoot,
                $"{operationId}/{stagingBackupDirectory}/manifest.json",
                false),

            new(
                VaultRestorePreparationCleanupRoot.RestoreStagingRoot,
                candidateId,
                true),

            new(
                VaultRestorePreparationCleanupRoot.RestoreStagingRoot,
                $"{candidateId}/Database",
                true),

            new(
                VaultRestorePreparationCleanupRoot.RestoreStagingRoot,
                $"{candidateId}/Database/DeskVault.db",
                false)
        ];
    }
}
