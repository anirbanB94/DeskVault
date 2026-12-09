using DeskVault.Infrastructure.Restore;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the identity, terminal-phase and filesystem ownership boundaries
/// of the durable restore terminal-cleanup plan.
/// </summary>
public sealed class VaultRestoreTerminalCleanupPlanTests
{
    /// <summary>
    /// Verifies that a Committed journal authorizes a valid ordered plan.
    /// </summary>
    [Fact]
    public void Create_WhenJournalIsCommitted_ReturnsDeterministicallyOrderedPlan()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupEntry[] entries =
            CreateValidEntries(journal);

        // Act
        VaultRestoreTerminalCleanupPlan plan =
            VaultRestoreTerminalCleanupPlan.Create(
                journal,
                [.. entries.Reverse()],
                DateTimeOffset.UtcNow);

        // Assert
        Assert.Equal(
            entries.OrderBy(entry => entry.Root)
                .ThenBy(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.RelativePath, StringComparer.Ordinal),
            plan.Entries);

        plan.Validate(journal);
    }

    /// <summary>
    /// Verifies that a RolledBack journal also authorizes terminal cleanup.
    /// </summary>
    [Fact]
    public void Create_WhenJournalIsRolledBack_ReturnsValidPlan()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.RolledBack);

        // Act
        VaultRestoreTerminalCleanupPlan plan =
            VaultRestoreTerminalCleanupPlan.Create(
                journal,
                CreateValidEntries(journal),
                DateTimeOffset.UtcNow);

        // Assert
        Assert.Equal(VaultRestoreJournalPhase.RolledBack, plan.Phase);
        plan.Validate(journal);
    }

    /// <summary>
    /// Verifies that an empty inventory is valid when no operation-owned
    /// filesystem entries remain.
    /// </summary>
    [Fact]
    public void Create_WhenInventoryIsEmpty_ReturnsValidEmptyPlan()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        // Act
        VaultRestoreTerminalCleanupPlan plan =
            VaultRestoreTerminalCleanupPlan.Create(
                journal,
                [],
                DateTimeOffset.UtcNow);

        // Assert
        Assert.Empty(plan.Entries);
        plan.Validate(journal);
    }

    /// <summary>
    /// Verifies that a persisted version-1 plan is rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenPlanFormatVersionIsV1_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupPlan plan =
            VaultRestoreTerminalCleanupPlan.Create(
                journal,
                CreateValidEntries(journal),
                DateTimeOffset.UtcNow);

        VaultRestoreTerminalCleanupPlan legacyPlan =
            plan with
            {
                FormatVersion = 1
            };

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => legacyPlan.Validate(journal));
    }

    /// <summary>
    /// Verifies that a regular file entry cannot omit its captured fingerprint.
    /// </summary>
    [Fact]
    public void Create_WhenFileEntryHasNoFingerprint_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupEntry[] entries =
        [
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                journal.OperationId.ToString("N"),
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{journal.OperationId:N}/Database.restore.tmp",
                false)
        ];

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => VaultRestoreTerminalCleanupPlan.Create(
                journal,
                entries,
                DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Verifies that regular file entries reject negative captured lengths.
    /// </summary>
    [Fact]
    public void Create_WhenFileEntryHasNegativeSize_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupEntry[] entries =
        [
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                journal.OperationId.ToString("N"),
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{journal.OperationId:N}/Database.restore.tmp",
                false,
                -1,
                new string('A', 64))
        ];

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => VaultRestoreTerminalCleanupPlan.Create(
                journal,
                entries,
                DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Verifies that regular file entries reject malformed SHA-256 digests.
    /// </summary>
    [Fact]
    public void Create_WhenFileEntryHasInvalidSha256_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupEntry[] entries =
        [
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                journal.OperationId.ToString("N"),
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{journal.OperationId:N}/Database.restore.tmp",
                false,
                0,
                "not-a-sha256")
        ];

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => VaultRestoreTerminalCleanupPlan.Create(
                journal,
                entries,
                DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Verifies that directory entries cannot carry regular-file fingerprints.
    /// </summary>
    [Fact]
    public void Create_WhenDirectoryEntryHasFileFingerprint_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupEntry[] entries =
        [
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                journal.OperationId.ToString("N"),
                true,
                0,
                new string('A', 64))
        ];

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => VaultRestoreTerminalCleanupPlan.Create(
                journal,
                entries,
                DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Verifies that a nonterminal journal cannot authorize terminal cleanup.
    /// </summary>
    [Fact]
    public void Create_WhenJournalIsNonterminal_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Prepared);

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => VaultRestoreTerminalCleanupPlan.Create(
                journal,
                [],
                DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Verifies that an absolute path cannot enter the cleanup inventory.
    /// </summary>
    [Fact]
    public void Create_WhenEntryContainsAbsolutePath_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupEntry[] entries =
        [
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                journal.CandidateDirectoryId.ToString("N"),
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                Path.GetFullPath("outside.txt"),
                false,
                0,
                new string('A', 64))
        ];

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => VaultRestoreTerminalCleanupPlan.Create(
                journal,
                entries,
                DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Verifies that parent-directory traversal cannot enter the cleanup inventory.
    /// </summary>
    [Fact]
    public void Create_WhenEntryContainsTraversalSegment_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupEntry[] entries =
        [
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{journal.OperationId:N}",
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{journal.OperationId:N}/../outside.txt",
                false,
                0,
                new string('A', 64))
        ];

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => VaultRestoreTerminalCleanupPlan.Create(
                journal,
                entries,
                DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Verifies that an operation workspace cannot contain unreserved children.
    /// </summary>
    [Fact]
    public void Create_WhenOperationContainsUnreservedEntry_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupEntry[] entries =
        [
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                journal.OperationId.ToString("N"),
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{journal.OperationId:N}/unowned-directory",
                true)
        ];

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => VaultRestoreTerminalCleanupPlan.Create(
                journal,
                entries,
                DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Verifies that a candidate path cannot refer to an identity absent
    /// from the authoritative journal.
    /// </summary>
    [Fact]
    public void Create_WhenCandidateIdentityIsNotReserved_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        Guid unrelatedCandidateId = Guid.NewGuid();

        VaultRestoreTerminalCleanupEntry[] entries =
        [
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                unrelatedCandidateId.ToString("N"),
                true)
        ];

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => VaultRestoreTerminalCleanupPlan.Create(
                journal,
                entries,
                DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Verifies that duplicate filesystem entries are rejected.
    /// </summary>
    [Fact]
    public void Create_WhenInventoryContainsDuplicateEntries_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupEntry entry =
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                journal.CandidateDirectoryId.ToString("N"),
                true);

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => VaultRestoreTerminalCleanupPlan.Create(
                journal,
                [entry, entry],
                DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Verifies that nested entries require their parent directories
    /// to be explicitly inventoried.
    /// </summary>
    [Fact]
    public void Create_WhenEntryHasMissingParentDirectory_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupEntry[] entries =
        [
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{journal.CandidateDirectoryId:N}/Documents/file.dvault",
                false,
                0,
                new string('A', 64))
        ];

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => VaultRestoreTerminalCleanupPlan.Create(
                journal,
                entries,
                DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Verifies that a plan cannot be reused against a journal belonging
    /// to another restore operation.
    /// </summary>
    [Fact]
    public void Validate_WhenJournalBelongsToAnotherOperation_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupPlan plan =
            VaultRestoreTerminalCleanupPlan.Create(
                journal,
                CreateValidEntries(journal),
                DateTimeOffset.UtcNow);

        VaultRestoreJournal competingJournal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => plan.Validate(competingJournal));
    }

    /// <summary>
    /// Verifies that a plan cannot authorize a different terminal phase
    /// from the one originally recorded.
    /// </summary>
    [Fact]
    public void Validate_WhenJournalTerminalPhaseChanges_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupPlan plan =
            VaultRestoreTerminalCleanupPlan.Create(
                journal,
                CreateValidEntries(journal),
                DateTimeOffset.UtcNow);

        VaultRestoreJournal rolledBackJournal =
            journal with
            {
                Phase = VaultRestoreJournalPhase.RolledBack
            };

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => plan.Validate(rolledBackJournal));
    }

    /// <summary>
    /// Verifies that a missing rollback operation parent cannot be omitted
    /// from the inventory.
    /// </summary>
    [Fact]
    public void Create_WhenRollbackParentDirectoryIsMissing_ThrowsInvalidDataException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal(VaultRestoreJournalPhase.Committed);

        string backupName =
            $"DeskVault-Backup-{journal.PreviousBackupId:N}";

        VaultRestoreTerminalCleanupEntry[] entries =
        [
            new(
                VaultRestoreTerminalCleanupRoot.RollbackBackupRoot,
                $"{journal.OperationId:N}/{backupName}/Database",
                true)
        ];

        // Act and assert
        Assert.Throws<InvalidDataException>(
            () => VaultRestoreTerminalCleanupPlan.Create(
                journal,
                entries,
                DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Creates a valid journal with all operation identifiers distinct.
    /// </summary>
    private static VaultRestoreJournal CreateJournal(
        VaultRestoreJournalPhase phase)
    {
        VaultRestoreJournal journal =
            VaultRestoreJournal.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                new string('A', 64),
                new string('B', 64),
                new string('C', 64),
                new string('D', 64),
                DateTimeOffset.UtcNow);

        // The plan tests validate the terminal snapshot contract directly.
        return journal with
        {
            Phase = phase
        };
    }

    /// <summary>
    /// Creates a valid inventory spanning the candidate, operation-workspace
    /// and rollback-backup ownership boundaries.
    /// </summary>
    private static VaultRestoreTerminalCleanupEntry[] CreateValidEntries(
        VaultRestoreJournal journal)
    {
        string candidateId =
            journal.CandidateDirectoryId.ToString("N");

        string operationId =
            journal.OperationId.ToString("N");

        string backupDirectory =
            $"DeskVault-Backup-{journal.PreviousBackupId:N}";

        return
        [
            // Requested candidate directory and a known component.
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                candidateId,
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{candidateId}/Documents",
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{candidateId}/Documents/document.dvault",
                false,
                0,
                new string('A', 64)),

            // Operation workspace and its previous-document preservation area.
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                operationId,
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{operationId}/Documents.previous",
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{operationId}/Documents.previous/document.dvault",
                false,
                0,
                new string('B', 64)),

            // Independent rollback-backup ownership boundary.
            new(
                VaultRestoreTerminalCleanupRoot.RollbackBackupRoot,
                operationId,
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RollbackBackupRoot,
                $"{operationId}/{backupDirectory}",
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RollbackBackupRoot,
                $"{operationId}/{backupDirectory}/Database",
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RollbackBackupRoot,
                $"{operationId}/{backupDirectory}/Database/snapshot.db",
                false,
                0,
                new string('C', 64))
        ];
    }
}
