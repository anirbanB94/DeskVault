using DeskVault.Infrastructure.Restore;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the vault restore journal state machine, particularly the
/// durable document-directory promotion and rollback boundaries.
/// </summary>
public sealed class VaultRestoreJournalTests
{
    [Fact]
    public void TransitionTo_WhenPromotingDocuments_RequiresPreviousDocumentsPreserved()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournalAt(
                VaultRestoreJournalPhase.DocumentsPromotionStarted);

        // Act
        VaultRestoreJournal preserved =
            Transition(
                journal,
                VaultRestoreJournalPhase.PreviousDocumentsPreserved);

        VaultRestoreJournal promoted =
            Transition(
                preserved,
                VaultRestoreJournalPhase.DocumentsPromoted);

        // Assert
        Assert.Equal(
            VaultRestoreJournalPhase.PreviousDocumentsPreserved,
            preserved.Phase);

        Assert.Equal(
            VaultRestoreJournalPhase.DocumentsPromoted,
            promoted.Phase);
    }

    [Fact]
    public void TransitionTo_WhenPromotingDocumentsSkipsPreservation_ThrowsInvalidOperationException()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournalAt(
                VaultRestoreJournalPhase.DocumentsPromotionStarted);

        // Act
        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(
                () => Transition(
                    journal,
                    VaultRestoreJournalPhase.DocumentsPromoted));

        // Assert
        Assert.Contains(
            "cannot transition",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TransitionTo_WhenRollingBackPromotedDocuments_RequiresUncommittedDocumentsPreserved()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournalAt(
                VaultRestoreJournalPhase.DocumentsRollbackStarted);

        // Act
        VaultRestoreJournal preserved =
            Transition(
                journal,
                VaultRestoreJournalPhase.UncommittedDocumentsPreserved);

        VaultRestoreJournal rolledBack =
            Transition(
                preserved,
                VaultRestoreJournalPhase.DocumentsRolledBack);

        // Assert
        Assert.Equal(
            VaultRestoreJournalPhase.UncommittedDocumentsPreserved,
            preserved.Phase);

        Assert.Equal(
            VaultRestoreJournalPhase.DocumentsRolledBack,
            rolledBack.Phase);
    }

    [Fact]
    public void TransitionTo_WhenPreviousDocumentsAreAlreadyCanonical_AllowsDirectRollbackCompletion()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournalAt(
                VaultRestoreJournalPhase.DocumentsRollbackStarted);

        // Act
        VaultRestoreJournal rolledBack =
            Transition(
                journal,
                VaultRestoreJournalPhase.DocumentsRolledBack);

        // Assert
        Assert.Equal(
            VaultRestoreJournalPhase.DocumentsRolledBack,
            rolledBack.Phase);
    }

    [Fact]
    public void TransitionTo_WhenRecoveryIsRequired_AllowsRollbackButRejectsPromotionResume()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournalAt(
                VaultRestoreJournalPhase.RecoveryRequired);

        // Act
        VaultRestoreJournal rollbackStarted =
            Transition(
                journal,
                VaultRestoreJournalPhase.RollbackStarted);

        // Assert
        Assert.Equal(
            VaultRestoreJournalPhase.RollbackStarted,
            rollbackStarted.Phase);

        Assert.Throws<InvalidOperationException>(
            () => Transition(
                journal,
                VaultRestoreJournalPhase.DatabasePromotionStarted));
    }

    [Fact]
    public void Create_WhenAnyJournalIdentifiersCollide_ThrowsInvalidDataException()
    {
        // Arrange
        Guid operationId = Guid.NewGuid();
        Guid requestedBackupId = Guid.NewGuid();
        Guid previousBackupId = Guid.NewGuid();
        Guid previousCandidateDirectoryId = Guid.NewGuid();

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => VaultRestoreJournal.Create(
                    operationId,
                    requestedBackupId,
                    operationId,
                    previousBackupId,
                    previousCandidateDirectoryId,
                    new string('A', 64), // Vault identity
                    new string('B', 64), // Canonical database fingerprint
                    new string('C', 64), // Requested candidate database fingerprint
                    new string('D', 64), // Previous candidate database fingerprint
                    DateTimeOffset.UtcNow));

        // Assert
        Assert.Contains(
            "identifiers must be unique",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Creates a valid journal and advances it through the normal
    /// promotion phases to the requested phase.
    /// </summary>
    private static VaultRestoreJournal CreateJournalAt(
        VaultRestoreJournalPhase targetPhase)
    {
        VaultRestoreJournal journal =
            VaultRestoreJournal.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                new string('A', 64), // Vault identity
                new string('B', 64), // Canonical database fingerprint
                new string('C', 64), // Requested candidate database fingerprint
                new string('D', 64), // Previous candidate database fingerprint
                DateTimeOffset.UtcNow);

        VaultRestoreJournalPhase[] promotionPhases =
        [
            VaultRestoreJournalPhase.PromotionStarted,
            VaultRestoreJournalPhase.DatabasePromotionStarted,
            VaultRestoreJournalPhase.DatabasePromoted,
            VaultRestoreJournalPhase.DocumentsPromotionStarted,
            VaultRestoreJournalPhase.PreviousDocumentsPreserved,
            VaultRestoreJournalPhase.DocumentsPromoted,
            VaultRestoreJournalPhase.DocumentKeyPromotionStarted,
            VaultRestoreJournalPhase.DocumentKeyPromoted,
            VaultRestoreJournalPhase.DatabaseKeyPromotionStarted,
            VaultRestoreJournalPhase.DatabaseKeyPromoted,
            VaultRestoreJournalPhase.PostPromotionVerificationStarted,
            VaultRestoreJournalPhase.PostPromotionVerified,
            VaultRestoreJournalPhase.Committed
        ];

        if (targetPhase == VaultRestoreJournalPhase.Prepared)
        {
            return journal;
        }

        if (targetPhase == VaultRestoreJournalPhase.RecoveryRequired)
        {
            return Transition(
                journal,
                VaultRestoreJournalPhase.RecoveryRequired);
        }

        if (targetPhase is
            VaultRestoreJournalPhase.RollbackStarted or
            VaultRestoreJournalPhase.DatabaseRollbackStarted or
            VaultRestoreJournalPhase.DatabaseRolledBack or
            VaultRestoreJournalPhase.DocumentsRollbackStarted)
        {
            journal =
                Transition(
                    journal,
                    VaultRestoreJournalPhase.RollbackStarted);

            journal =
                Transition(
                    journal,
                    VaultRestoreJournalPhase.DatabaseRollbackStarted);

            journal =
                Transition(
                    journal,
                    VaultRestoreJournalPhase.DatabaseRolledBack);

            if (targetPhase ==
                VaultRestoreJournalPhase.DocumentsRollbackStarted)
            {
                return Transition(
                    journal,
                    VaultRestoreJournalPhase.DocumentsRollbackStarted);
            }

            if (targetPhase ==
                VaultRestoreJournalPhase.DatabaseRolledBack)
            {
                return journal;
            }

            if (targetPhase ==
                VaultRestoreJournalPhase.DatabaseRollbackStarted)
            {
                return Transition(
                    Transition(
                        CreateJournalForRollback(),
                        VaultRestoreJournalPhase.RollbackStarted),
                    VaultRestoreJournalPhase.DatabaseRollbackStarted);
            }

            return journal;
        }

        foreach (VaultRestoreJournalPhase phase in promotionPhases)
        {
            journal =
                Transition(
                    journal,
                    phase);

            if (phase == targetPhase)
            {
                return journal;
            }
        }

        throw new ArgumentOutOfRangeException(
            nameof(targetPhase),
            targetPhase,
            "The requested test phase is not supported by this helper.");
    }

    /// <summary>
    /// Creates a valid journal and selects rollback as its next phase.
    /// </summary>
    private static VaultRestoreJournal CreateJournalForRollback()
    {
        return Transition(
            VaultRestoreJournal.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                new string('A', 64), // Vault identity
                new string('B', 64), // Canonical database fingerprint
                new string('C', 64), // Requested candidate database fingerprint
                new string('D', 64), // Previous candidate database fingerprint
                DateTimeOffset.UtcNow),
            VaultRestoreJournalPhase.RollbackStarted);
    }

    /// <summary>
    /// Applies one journal transition using a UTC timestamp.
    /// </summary>
    private static VaultRestoreJournal Transition(
        VaultRestoreJournal journal,
        VaultRestoreJournalPhase nextPhase)
    {
        return journal.TransitionTo(
            nextPhase,
            DateTimeOffset.UtcNow);
    }
}
