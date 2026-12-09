using System.Text.Json.Serialization;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Identifies the durable phases of a vault restore authority transition.
/// </summary>
/// <remarks>
/// Journal phases are persisted as strings so the record remains readable
/// during restart recovery and future format inspection.
///
/// A phase is an explicit recovery decision. The restore implementation
/// must never infer authority from file timestamps or filesystem presence.
/// </remarks>
[JsonConverter(typeof(JsonStringEnumConverter<VaultRestoreJournalPhase>))]
internal enum VaultRestoreJournalPhase
{
    /// <summary>
    /// The requested candidate and the previous rollback candidate have
    /// both been fully staged and validated. Canonical state is unchanged.
    /// </summary>
    Prepared,

    /// <summary>
    /// The journal has durably recorded that canonical promotion is beginning.
    /// </summary>
    PromotionStarted,

    /// <summary>
    /// The database promotion operation is about to begin.
    /// </summary>
    DatabasePromotionStarted,

    /// <summary>
    /// The candidate database has been promoted to the canonical database path.
    /// </summary>
    DatabasePromoted,

    /// <summary>
    /// The document-directory promotion operation is about to begin.
    /// </summary>
    DocumentsPromotionStarted,

    /// <summary>
    /// The previous canonical document directory has been moved to its
    /// protected operation-owned location. The candidate document directory
    /// has not yet been installed at the canonical path.
    /// </summary>
    PreviousDocumentsPreserved,

    /// <summary>
    /// The candidate document directory has been promoted to the canonical path.
    /// </summary>
    DocumentsPromoted,

    /// <summary>
    /// The document-key promotion operation is about to begin.
    /// </summary>
    DocumentKeyPromotionStarted,

    /// <summary>
    /// The candidate protected document key has been promoted.
    /// </summary>
    DocumentKeyPromoted,

    /// <summary>
    /// The database-key promotion operation is about to begin.
    /// </summary>
    DatabaseKeyPromotionStarted,

    /// <summary>
    /// The candidate protected database key has been promoted.
    /// </summary>
    DatabaseKeyPromoted,

    /// <summary>
    /// Post-promotion verification is about to begin.
    /// </summary>
    PostPromotionVerificationStarted,

    /// <summary>
    /// The complete promoted database, document set and protected key set
    /// have passed post-promotion verification.
    /// </summary>
    PostPromotionVerified,

    /// <summary>
    /// The restored vault has reached the durable commit point.
    /// The previous rollback state may now be retired according to the
    /// configured cleanup policy.
    /// </summary>
    Committed,

    /// <summary>
    /// Rollback has been durably selected as the recovery action.
    /// </summary>
    RollbackStarted,

    /// <summary>
    /// The rollback database restoration operation is about to begin.
    /// </summary>
    DatabaseRollbackStarted,

    /// <summary>
    /// The previous database has been restored to the canonical path.
    /// </summary>
    DatabaseRolledBack,

    /// <summary>
    /// The rollback document-directory restoration operation is about to begin.
    /// </summary>
    DocumentsRollbackStarted,

    /// <summary>
    /// The uncommitted document directory has been moved to its protected
    /// operation-owned location. The previous document directory has not
    /// yet been restored to the canonical path.
    /// </summary>
    UncommittedDocumentsPreserved,

    /// <summary>
    /// The previous document directory has been restored to the canonical path.
    /// </summary>
    DocumentsRolledBack,

    /// <summary>
    /// The rollback document-key restoration operation is about to begin.
    /// </summary>
    DocumentKeyRollbackStarted,

    /// <summary>
    /// The previous protected document key has been restored.
    /// </summary>
    DocumentKeyRolledBack,

    /// <summary>
    /// The rollback database-key restoration operation is about to begin.
    /// </summary>
    DatabaseKeyRollbackStarted,

    /// <summary>
    /// The previous protected database key has been restored.
    /// </summary>
    DatabaseKeyRolledBack,

    /// <summary>
    /// Verification of the complete rolled-back vault is about to begin.
    /// </summary>
    RollbackVerificationStarted,

    /// <summary>
    /// The previous database, document artifacts and protected keys have
    /// passed complete rollback verification.
    /// </summary>
    RollbackVerified,

    /// <summary>
    /// Rollback has reached its durable completion point.
    /// </summary>
    RolledBack,

    /// <summary>
    /// The operation cannot currently establish a safe authoritative vault.
    /// Normal vault access must remain blocked.
    /// </summary>
    RecoveryRequired
}

/// <summary>
/// Represents the durable, non-secret state of one vault restore operation.
/// </summary>
/// <remarks>
/// The journal identifies both the requested restore candidate and the
/// independently captured previous-state backup and candidate.
///
/// Directory paths are deliberately not persisted. They are derived from
/// validated operation and candidate identifiers using the configured
/// canonical vault paths.
///
/// The journal contains no plaintext encryption keys, protected key bytes,
/// document content, credentials or serialized exception details.
/// </remarks>
internal sealed record VaultRestoreJournal
{
    /// <summary>
    /// Gets the current supported journal format version.
    /// </summary>
    public const int CurrentFormatVersion = 2;

    /// <summary>
    /// Gets the journal format version.
    /// </summary>
    public int FormatVersion { get; init; } = CurrentFormatVersion;

    /// <summary>
    /// Gets the unique identity of this restore operation.
    /// </summary>
    public Guid OperationId { get; init; }

    /// <summary>
    /// Gets the backup identity of the requested restore candidate.
    /// </summary>
    public Guid RequestedBackupId { get; init; }

    /// <summary>
    /// Gets the unique staging-directory identity of the requested candidate.
    /// </summary>
    public Guid CandidateDirectoryId { get; init; }

    /// <summary>
    /// Gets the backup identity of the independently captured previous vault.
    /// </summary>
    public Guid PreviousBackupId { get; init; }

    /// <summary>
    /// Gets the unique staging-directory identity of the previous-state candidate.
    /// </summary>
    public Guid PreviousCandidateDirectoryId { get; init; }

    /// <summary>
    /// Gets the logical vault identity shared by the requested and previous
    /// recovery states.
    /// </summary>
    public string VaultIdentity { get; init; } =
        string.Empty;

    /// <summary>
    /// Gets the SHA-256 fingerprint of the canonical database captured
    /// around previous-state backup creation.
    /// </summary>
    public string CanonicalDatabaseSha256 { get; init; } =
        string.Empty;

    /// <summary>
    /// Gets the SHA-256 fingerprint of the migrated requested candidate database.
    /// </summary>
    public string RequestedCandidateDatabaseSha256 { get; init; } =
        string.Empty;

    /// <summary>
    /// Gets the SHA-256 fingerprint of the migrated previous-state candidate database.
    /// </summary>
    public string PreviousCandidateDatabaseSha256 { get; init; } =
        string.Empty;

    /// <summary>
    /// Gets the current durable restore phase.
    /// </summary>
    public VaultRestoreJournalPhase Phase { get; init; }

    /// <summary>
    /// Gets the UTC time when this journal was initially created.
    /// </summary>
    /// <remarks>
    /// This value is diagnostic metadata only. It must never be used to
    /// determine which vault state is authoritative.
    /// </remarks>
    public DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>
    /// Gets the UTC time when this journal was last transitioned.
    /// </summary>
    /// <remarks>
    /// This value is diagnostic metadata only. It must never be used to
    /// determine which vault state is authoritative.
    /// </remarks>
    public DateTimeOffset UpdatedAtUtc { get; init; }

    /// <summary>
    /// Creates the initial journal for a fully prepared restore operation.
    /// </summary>
    /// <param name="operationId">
    /// The unique identifier assigned to the restore operation.
    /// </param>
    /// <param name="requestedBackupId">
    /// The backup identity of the requested restore candidate.
    /// </param>
    /// <param name="candidateDirectoryId">
    /// The unique staging-directory identity of the requested candidate.
    /// </param>
    /// <param name="previousBackupId">
    /// The backup identity of the previous-state rollback backup.
    /// </param>
    /// <param name="previousCandidateDirectoryId">
    /// The unique staging-directory identity of the previous-state candidate.
    /// </param>
    /// <param name="vaultIdentity">
    /// The logical vault identity shared by both validated states.
    /// </param>
    /// <param name="canonicalDatabaseSha256">
    /// The fingerprint of the canonical database captured around rollback-backup creation.
    /// </param>
    /// <param name="requestedCandidateDatabaseSha256">
    /// The fingerprint of the migrated requested candidate database.
    /// </param>
    /// <param name="previousCandidateDatabaseSha256">
    /// The fingerprint of the migrated previous-state candidate database.
    /// </param>
    /// <param name="createdAtUtc">
    /// The UTC creation time.
    /// </param>
    /// <returns>
    /// A validated journal in the <see cref="VaultRestoreJournalPhase.Prepared"/>
    /// phase.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A required identifier, vault identity or UTC timestamp is invalid.
    /// </exception>
    public static VaultRestoreJournal Create(
        Guid operationId,
        Guid requestedBackupId,
        Guid candidateDirectoryId,
        Guid previousBackupId,
        Guid previousCandidateDirectoryId,
        string vaultIdentity,
        string canonicalDatabaseSha256,
        string requestedCandidateDatabaseSha256,
        string previousCandidateDatabaseSha256,
        DateTimeOffset createdAtUtc)
    {
        var journal =
            new VaultRestoreJournal
            {
                FormatVersion =
                    CurrentFormatVersion,

                OperationId =
                    operationId,

                RequestedBackupId =
                    requestedBackupId,

                CandidateDirectoryId =
                    candidateDirectoryId,

                PreviousBackupId =
                    previousBackupId,

                PreviousCandidateDirectoryId =
                    previousCandidateDirectoryId,

                VaultIdentity =
                    vaultIdentity,

                CanonicalDatabaseSha256 =
                    canonicalDatabaseSha256,

                RequestedCandidateDatabaseSha256 =
                    requestedCandidateDatabaseSha256,

                PreviousCandidateDatabaseSha256 =
                    previousCandidateDatabaseSha256,

                Phase =
                    VaultRestoreJournalPhase.Prepared,

                CreatedAtUtc =
                    createdAtUtc,

                UpdatedAtUtc =
                    createdAtUtc
            };

        journal.Validate();

        return journal;
    }

    /// <summary>
    /// Creates a new journal snapshot after a permitted phase transition.
    /// </summary>
    /// <param name="nextPhase">
    /// The phase to persist.
    /// </param>
    /// <param name="updatedAtUtc">
    /// The UTC time of this transition.
    /// </param>
    /// <returns>
    /// A new immutable journal snapshot containing the requested phase.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The supplied timestamp is not UTC.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The requested phase transition is not permitted.
    /// </exception>
    public VaultRestoreJournal TransitionTo(
        VaultRestoreJournalPhase nextPhase,
        DateTimeOffset updatedAtUtc)
    {
        Validate();

        if (updatedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException(
                "Restore journal timestamps must use UTC.",
                nameof(updatedAtUtc));
        }

        if (Phase == nextPhase)
        {
            // Repeating the current phase is safe for idempotent recovery
            // routines that may be retried after an interrupted write.
            return this;
        }

        if (!IsTransitionAllowed(
                Phase,
                nextPhase))
        {
            throw new InvalidOperationException(
                $"The restore journal cannot transition from '{Phase}' to '{nextPhase}'.");
        }

        VaultRestoreJournal transitionedJournal =
            this with
            {
                Phase = nextPhase,
                UpdatedAtUtc = updatedAtUtc
            };

        transitionedJournal.Validate();

        return transitionedJournal;
    }

    /// <summary>
    /// Validates the journal's version, identities, vault identity and phase.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The journal contains unsupported or inconsistent state.
    /// </exception>
    public void Validate()
    {
        if (FormatVersion != CurrentFormatVersion)
        {
            throw new InvalidDataException(
                "The restore journal format version is unsupported.");
        }

        if (OperationId == Guid.Empty ||
            RequestedBackupId == Guid.Empty ||
            CandidateDirectoryId == Guid.Empty ||
            PreviousBackupId == Guid.Empty ||
            PreviousCandidateDirectoryId == Guid.Empty)
        {
            throw new InvalidDataException(
                "The restore journal contains an empty operation or candidate identity.");
        }

        var identifiers = new HashSet<Guid>
        {
            OperationId,
            RequestedBackupId,
            CandidateDirectoryId,
            PreviousBackupId,
            PreviousCandidateDirectoryId
        };

        if (identifiers.Count != 5)
        {
            throw new InvalidDataException(
                "Vault restore journal identifiers must be unique.");
        }

        if (!IsValidVaultIdentity(VaultIdentity))
        {
            throw new InvalidDataException(
                "The restore journal contains an invalid logical vault identity.");
        }

        if (!VaultRestoreDatabaseFingerprint.IsValidSha256(
            CanonicalDatabaseSha256) ||
            !VaultRestoreDatabaseFingerprint.IsValidSha256(
                RequestedCandidateDatabaseSha256) ||
            !VaultRestoreDatabaseFingerprint.IsValidSha256(
                PreviousCandidateDatabaseSha256))
        {
            throw new InvalidDataException(
                "The restore journal contains an invalid database fingerprint.");
        }

        if (CreatedAtUtc.Offset != TimeSpan.Zero ||
            UpdatedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new InvalidDataException(
                "The restore journal contains a non-UTC timestamp.");
        }

        if (!Enum.IsDefined(Phase))
        {
            throw new InvalidDataException(
                "The restore journal contains an unsupported phase.");
        }
    }

    /// <summary>
    /// Determines whether a phase transition is permitted by the restore
    /// authority state machine.
    /// </summary>
    private static bool IsTransitionAllowed(
        VaultRestoreJournalPhase currentPhase,
        VaultRestoreJournalPhase nextPhase)
    {
        if (nextPhase == VaultRestoreJournalPhase.RecoveryRequired)
        {
            return currentPhase is not
                VaultRestoreJournalPhase.Committed and not
                VaultRestoreJournalPhase.RolledBack;
        }

        if (nextPhase == VaultRestoreJournalPhase.RollbackStarted)
        {
            return currentPhase is not
                VaultRestoreJournalPhase.Committed and not
                VaultRestoreJournalPhase.RolledBack;
        }

        if (currentPhase == VaultRestoreJournalPhase.RecoveryRequired)
        {
            // Recovery may retry rollback after a prior failure. It must
            // never resume promotion from an ambiguous recovery-required state.
            return nextPhase ==
                   VaultRestoreJournalPhase.RollbackStarted;
        }

        return currentPhase switch
        {
            VaultRestoreJournalPhase.Prepared =>
                nextPhase ==
                VaultRestoreJournalPhase.PromotionStarted,

            VaultRestoreJournalPhase.PromotionStarted =>
                nextPhase ==
                VaultRestoreJournalPhase.DatabasePromotionStarted,

            VaultRestoreJournalPhase.DatabasePromotionStarted =>
                nextPhase ==
                VaultRestoreJournalPhase.DatabasePromoted,

            VaultRestoreJournalPhase.DatabasePromoted =>
                nextPhase ==
                VaultRestoreJournalPhase.DocumentsPromotionStarted,

            VaultRestoreJournalPhase.DocumentsPromotionStarted =>
                nextPhase ==
                VaultRestoreJournalPhase.PreviousDocumentsPreserved,

            VaultRestoreJournalPhase.PreviousDocumentsPreserved =>
                nextPhase ==
                VaultRestoreJournalPhase.DocumentsPromoted,

            VaultRestoreJournalPhase.DocumentsPromoted =>
                nextPhase ==
                VaultRestoreJournalPhase.DocumentKeyPromotionStarted,

            VaultRestoreJournalPhase.DocumentKeyPromotionStarted =>
                nextPhase ==
                VaultRestoreJournalPhase.DocumentKeyPromoted,

            VaultRestoreJournalPhase.DocumentKeyPromoted =>
                nextPhase ==
                VaultRestoreJournalPhase.DatabaseKeyPromotionStarted,

            VaultRestoreJournalPhase.DatabaseKeyPromotionStarted =>
                nextPhase ==
                VaultRestoreJournalPhase.DatabaseKeyPromoted,

            VaultRestoreJournalPhase.DatabaseKeyPromoted =>
                nextPhase ==
                VaultRestoreJournalPhase.PostPromotionVerificationStarted,

            VaultRestoreJournalPhase.PostPromotionVerificationStarted =>
                nextPhase ==
                VaultRestoreJournalPhase.PostPromotionVerified,

            VaultRestoreJournalPhase.PostPromotionVerified =>
                nextPhase ==
                VaultRestoreJournalPhase.Committed,

            VaultRestoreJournalPhase.RollbackStarted =>
                nextPhase ==
                VaultRestoreJournalPhase.DatabaseRollbackStarted,

            VaultRestoreJournalPhase.DatabaseRollbackStarted =>
                nextPhase ==
                VaultRestoreJournalPhase.DatabaseRolledBack,

            VaultRestoreJournalPhase.DatabaseRolledBack =>
                nextPhase ==
                VaultRestoreJournalPhase.DocumentsRollbackStarted,

            VaultRestoreJournalPhase.DocumentsRollbackStarted =>
                nextPhase is
                    VaultRestoreJournalPhase.UncommittedDocumentsPreserved or
                    VaultRestoreJournalPhase.DocumentsRolledBack,

            VaultRestoreJournalPhase.UncommittedDocumentsPreserved =>
                nextPhase ==
                VaultRestoreJournalPhase.DocumentsRolledBack,

            VaultRestoreJournalPhase.DocumentsRolledBack =>
                nextPhase ==
                VaultRestoreJournalPhase.DocumentKeyRollbackStarted,

            VaultRestoreJournalPhase.DocumentKeyRollbackStarted =>
                nextPhase ==
                VaultRestoreJournalPhase.DocumentKeyRolledBack,

            VaultRestoreJournalPhase.DocumentKeyRolledBack =>
                nextPhase ==
                VaultRestoreJournalPhase.DatabaseKeyRollbackStarted,

            VaultRestoreJournalPhase.DatabaseKeyRollbackStarted =>
                nextPhase ==
                VaultRestoreJournalPhase.DatabaseKeyRolledBack,

            VaultRestoreJournalPhase.DatabaseKeyRolledBack =>
                nextPhase ==
                VaultRestoreJournalPhase.RollbackVerificationStarted,

            VaultRestoreJournalPhase.RollbackVerificationStarted =>
                nextPhase ==
                VaultRestoreJournalPhase.RollbackVerified,

            VaultRestoreJournalPhase.RollbackVerified =>
                nextPhase ==
                VaultRestoreJournalPhase.RolledBack,

            _ => false
        };
    }

    /// <summary>
    /// Determines whether the logical vault identity is a 64-character
    /// hexadecimal SHA-256 representation.
    /// </summary>
    private static bool IsValidVaultIdentity(
        string? vaultIdentity)
    {
        return vaultIdentity is not null &&
               vaultIdentity.Length == 64 &&
               vaultIdentity.All(Uri.IsHexDigit);
    }
}
