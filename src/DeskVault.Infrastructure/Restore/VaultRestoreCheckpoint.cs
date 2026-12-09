namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Identifies a deterministic boundary in the vault-restore state machine.
/// </summary>
/// <remarks>
/// These boundaries provide an internal fault-injection seam for process-level
/// recovery tests. Checkpoints must never expose filesystem paths, encryption
/// key material, document contents, or exception messages.
/// </remarks>
internal enum VaultRestoreCheckpointKind
{
    /// <summary>A restore journal phase has been durably published.</summary>
    JournalPhasePublished,

    /// <summary>The candidate database was promoted before its journal advancement.</summary>
    DatabasePromotionCompletedBeforeJournalAdvance,

    /// <summary>The previous document directory was preserved before journal advancement.</summary>
    PreviousDocumentsMovedBeforeJournalAdvance,

    /// <summary>The requested document directory was installed before journal advancement.</summary>
    RequestedDocumentsInstalledBeforeJournalAdvance,

    /// <summary>The document encryption key was promoted before journal advancement.</summary>
    DocumentEncryptionKeyPromotedBeforeJournalAdvance,

    /// <summary>The database encryption key was promoted before journal advancement.</summary>
    DatabaseEncryptionKeyPromotedBeforeJournalAdvance,

    /// <summary>The previous database was restored before journal advancement.</summary>
    DatabaseRollbackCompletedBeforeJournalAdvance,

    /// <summary>The uncommitted document directory was preserved before journal advancement.</summary>
    UncommittedDocumentsPreservedBeforeJournalAdvance,

    /// <summary>The previous document directory was restored before journal advancement.</summary>
    PreviousDocumentsRestoredBeforeJournalAdvance,

    /// <summary>The previous document encryption key was restored before journal advancement.</summary>
    DocumentEncryptionKeyRestoredBeforeJournalAdvance,

    /// <summary>The previous database encryption key was restored before journal advancement.</summary>
    DatabaseEncryptionKeyRestoredBeforeJournalAdvance,

    /// <summary>The preparation cleanup plan was durably published.</summary>
    PreparationCleanupPlanPublished,

    /// <summary>The terminal cleanup plan was durably published.</summary>
    TerminalCleanupPlanPublished,

    /// <summary>A single operation-owned cleanup entry was retired.</summary>
    CleanupEntryDeleted,

    /// <summary>
    /// Startup detected interrupted restore state and released shared
    /// admission before attempting exclusive recovery.
    /// </summary>
    StartupRecoveryDetectedBeforeExclusiveAcquisition,

    /// <summary>
    /// The candidate ownership temporary file was exclusively created,
    /// before any ownership-record bytes were written.
    /// </summary>
    CandidateOwnershipTemporaryFileCreated
}

/// <summary>
/// Describes a non-sensitive restore boundary reached by a production component.
/// </summary>
/// <param name="Kind">The deterministic checkpoint category.</param>
/// <param name="JournalPhase">
/// The phase associated with a journal-publication checkpoint; otherwise null.
/// </param>
/// <param name="CleanupEntryIndex">
/// The zero-based cleanup-plan entry index for a cleanup-entry checkpoint;
/// otherwise null.
/// </param>
internal readonly record struct VaultRestoreCheckpoint(
    VaultRestoreCheckpointKind Kind,
    VaultRestoreJournalPhase? JournalPhase = null,
    int? CleanupEntryIndex = null);

/// <summary>
/// Provides an internal observation and fault-injection seam for restore boundaries.
/// </summary>
internal interface IVaultRestoreCheckpoint
{
    /// <summary>
    /// Reaches a deterministic restore boundary.
    /// </summary>
    /// <param name="checkpoint">The non-sensitive boundary description.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>A value task representing completion of the checkpoint.</returns>
    ValueTask ReachAsync(
        VaultRestoreCheckpoint checkpoint,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Provides the production checkpoint implementation without introducing
/// additional restore behavior.
/// </summary>
internal sealed class NoOpVaultRestoreCheckpoint : IVaultRestoreCheckpoint
{
    /// <summary>
    /// Completes immediately without changing production restore behavior.
    /// </summary>
    /// <param name="checkpoint">The boundary reached by the caller.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>An already-completed value task.</returns>
    public ValueTask ReachAsync(
        VaultRestoreCheckpoint checkpoint,
        CancellationToken cancellationToken = default)
    {
        // The production no-op deliberately does not observe or alter
        // cancellation timing. The owning restore operation remains responsible
        // for applying its cancellation policy.
        return ValueTask.CompletedTask;
    }
}
