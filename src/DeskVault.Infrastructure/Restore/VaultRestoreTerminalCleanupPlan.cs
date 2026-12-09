using DeskVault.Infrastructure.Backup;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Identifies the shared filesystem root against which a terminal-cleanup
/// inventory entry is resolved.
/// </summary>
internal enum VaultRestoreTerminalCleanupRoot
{
    /// <summary>
    /// The root containing operation-owned restore candidates and workspace.
    /// </summary>
    RestoreStagingRoot = 1,

    /// <summary>
    /// The root containing operation-owned rollback backup material.
    /// </summary>
    RollbackBackupRoot = 2
}

/// <summary>
/// Identifies one regular file or directory authorized for terminal
/// restore-operation cleanup.
/// </summary>
/// <remarks>
/// Paths are relative to their declared root and use forward slashes.
/// Absolute paths and paths containing traversal segments are prohibited.
/// </remarks>
/// <param name="SizeBytes">The captured file length. Must be null for directories and non-negative for regular files.</param>
/// <param name="Sha256">The captured SHA-256 digest. Must be null for directories and a valid digest for regular files.</param>
internal sealed record VaultRestoreTerminalCleanupEntry(
    VaultRestoreTerminalCleanupRoot Root,
    string RelativePath,
    bool IsDirectory,
    long? SizeBytes = null,
    string? Sha256 = null);

/// <summary>
/// Contains the immutable, validated filesystem inventory for one
/// terminal restore-operation cleanup.
/// </summary>
/// <remarks>
/// A terminal cleanup plan is a durable deletion authorization record.
/// It is bound to the complete terminal journal identity and cannot be
/// reused by another restore operation or another journal phase.
///
/// The plan does not determine which vault is authoritative. That decision
/// has already been established by the durable Committed or RolledBack
/// journal transition.
///
/// Cleanup inventory construction and physical deletion are separate
/// responsibilities.
/// </remarks>
internal sealed record VaultRestoreTerminalCleanupPlan
{
    /// <summary>
    /// Gets the current supported cleanup-plan format version.
    /// </summary>
    public const int CurrentFormatVersion = 2;

    /// <summary>
    /// Gets the fixed filename used for durable terminal cleanup metadata.
    /// </summary>
    public const string FileName = "restore.terminal.cleanup";

    /// <summary>
    /// Gets the maximum number of filesystem entries permitted in one plan.
    /// </summary>
    public const int MaximumEntries = 100_000;

    private const int MaximumRelativePathLength = 4096;

    private const string IncomingDocumentsDirectory = "Documents.incoming";

    private const string PreviousDocumentsDirectory = "Documents.previous";

    private const string UncommittedDocumentsDirectory = "Documents.uncommitted";

    private const string DatabaseTemporaryFile = "Database.restore.tmp";

    private const string DocumentKeyTemporaryFile = "master-key.restore.tmp";

    private const string DatabaseKeyTemporaryFile = "database-key.restore.tmp";

    private static readonly HashSet<string> CandidateComponentDirectories =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Database",
            "Documents",
            "Security"
        };

    private static readonly HashSet<string> OperationDirectories =
        new(StringComparer.OrdinalIgnoreCase)
        {
            IncomingDocumentsDirectory,
            PreviousDocumentsDirectory,
            UncommittedDocumentsDirectory
        };

    private static readonly HashSet<string> OperationTemporaryFiles =
        new(StringComparer.OrdinalIgnoreCase)
        {
            DatabaseTemporaryFile,
            DocumentKeyTemporaryFile,
            DatabaseKeyTemporaryFile
        };

    /// <summary>
    /// Gets the serialized cleanup-plan format version.
    /// </summary>
    public int FormatVersion { get; init; } = CurrentFormatVersion;

    /// <summary>
    /// Gets the unique restore-operation identity.
    /// </summary>
    public Guid OperationId { get; init; }

    /// <summary>
    /// Gets the requested backup identity.
    /// </summary>
    public Guid RequestedBackupId { get; init; }

    /// <summary>
    /// Gets the requested candidate-directory identity.
    /// </summary>
    public Guid CandidateDirectoryId { get; init; }

    /// <summary>
    /// Gets the previous-state backup identity.
    /// </summary>
    public Guid PreviousBackupId { get; init; }

    /// <summary>
    /// Gets the previous candidate-directory identity.
    /// </summary>
    public Guid PreviousCandidateDirectoryId { get; init; }

    /// <summary>
    /// Gets the logical vault identity.
    /// </summary>
    public string VaultIdentity { get; init; } = string.Empty;

    /// <summary>
    /// Gets the canonical database fingerprint captured before preparation.
    /// </summary>
    public string CanonicalDatabaseSha256 { get; init; } = string.Empty;

    /// <summary>
    /// Gets the requested candidate database fingerprint.
    /// </summary>
    public string RequestedCandidateDatabaseSha256 { get; init; } = string.Empty;

    /// <summary>
    /// Gets the previous candidate database fingerprint.
    /// </summary>
    public string PreviousCandidateDatabaseSha256 { get; init; } = string.Empty;

    /// <summary>
    /// Gets the terminal journal phase authorizing cleanup.
    /// </summary>
    public VaultRestoreJournalPhase Phase { get; init; }

    /// <summary>
    /// Gets the creation timestamp of the authoritative journal.
    /// </summary>
    public DateTimeOffset JournalCreatedAtUtc { get; init; }

    /// <summary>
    /// Gets the last-update timestamp of the authoritative terminal journal.
    /// </summary>
    public DateTimeOffset JournalUpdatedAtUtc { get; init; }

    /// <summary>
    /// Gets the UTC timestamp at which this cleanup plan was created.
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>
    /// Gets the deterministically ordered filesystem entries authorized
    /// for terminal cleanup.
    /// </summary>
    public IReadOnlyList<VaultRestoreTerminalCleanupEntry> Entries { get; init; } =
        [];

    /// <summary>
    /// Creates and validates a terminal cleanup plan bound to the supplied
    /// authoritative journal.
    /// </summary>
    /// <param name="journal">The authoritative terminal restore journal.</param>
    /// <param name="entries">The validated filesystem inventory.</param>
    /// <param name="createdAtUtc">The UTC plan-creation timestamp.</param>
    /// <returns>The immutable, validated cleanup plan.</returns>
    /// <exception cref="ArgumentNullException">
    /// A required argument is null.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The journal is nonterminal or the inventory is invalid.
    /// </exception>
    public static VaultRestoreTerminalCleanupPlan Create(
        VaultRestoreJournal journal,
        IReadOnlyCollection<VaultRestoreTerminalCleanupEntry> entries,
        DateTimeOffset createdAtUtc)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(entries);

        journal.Validate();

        EnsureTerminalJournal(journal);

        if (createdAtUtc == default ||
            createdAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException(
                "The terminal cleanup-plan timestamp must be a non-default UTC value.",
                nameof(createdAtUtc));
        }

        if (entries.Count > MaximumEntries)
        {
            throw new InvalidDataException(
                "The terminal cleanup inventory exceeds its supported entry limit.");
        }

        VaultRestoreTerminalCleanupEntry[] orderedEntries =
            [.. entries
                .Select(
                    entry =>
                        entry ?? throw new InvalidDataException(
                            "The terminal cleanup inventory contains a null entry."))
                .OrderBy(entry => entry.Root)
                .ThenBy(
                    entry => entry.RelativePath,
                    StringComparer.OrdinalIgnoreCase)
                .ThenBy(
                    entry => entry.RelativePath,
                    StringComparer.Ordinal)];

        var plan = new VaultRestoreTerminalCleanupPlan
        {
            FormatVersion = CurrentFormatVersion,

            OperationId = journal.OperationId,
            RequestedBackupId = journal.RequestedBackupId,
            CandidateDirectoryId = journal.CandidateDirectoryId,
            PreviousBackupId = journal.PreviousBackupId,
            PreviousCandidateDirectoryId = journal.PreviousCandidateDirectoryId,

            VaultIdentity = journal.VaultIdentity,

            CanonicalDatabaseSha256 = journal.CanonicalDatabaseSha256,
            RequestedCandidateDatabaseSha256 = journal.RequestedCandidateDatabaseSha256,
            PreviousCandidateDatabaseSha256 = journal.PreviousCandidateDatabaseSha256,

            Phase = journal.Phase,

            JournalCreatedAtUtc = journal.CreatedAtUtc,
            JournalUpdatedAtUtc = journal.UpdatedAtUtc,

            CreatedAtUtc = createdAtUtc,

            Entries = Array.AsReadOnly(orderedEntries)
        };

        plan.Validate(journal);

        return plan;
    }

    /// <summary>
    /// Validates the complete cleanup plan against the supplied authoritative
    /// terminal journal.
    /// </summary>
    /// <param name="expectedJournal">The journal that must authorize cleanup.</param>
    /// <exception cref="ArgumentNullException">
    /// The expected journal is null.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The journal or any cleanup-plan entry is invalid.
    /// </exception>
    public void Validate(
        VaultRestoreJournal expectedJournal)
    {
        ArgumentNullException.ThrowIfNull(expectedJournal);

        expectedJournal.Validate();

        EnsureTerminalJournal(expectedJournal);

        if (FormatVersion != CurrentFormatVersion)
        {
            throw new InvalidDataException(
                "The terminal cleanup-plan format version is unsupported.");
        }

        if (OperationId == Guid.Empty ||
            RequestedBackupId == Guid.Empty ||
            CandidateDirectoryId == Guid.Empty ||
            PreviousBackupId == Guid.Empty ||
            PreviousCandidateDirectoryId == Guid.Empty)
        {
            throw new InvalidDataException(
                "The terminal cleanup plan contains an empty identity.");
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
                "Terminal cleanup-plan identifiers must be unique.");
        }

        // Every identity and fingerprint must match the same durable journal.
        if (OperationId != expectedJournal.OperationId ||
            RequestedBackupId != expectedJournal.RequestedBackupId ||
            CandidateDirectoryId != expectedJournal.CandidateDirectoryId ||
            PreviousBackupId != expectedJournal.PreviousBackupId ||
            PreviousCandidateDirectoryId != expectedJournal.PreviousCandidateDirectoryId ||
            Phase != expectedJournal.Phase ||
            JournalCreatedAtUtc != expectedJournal.CreatedAtUtc ||
            JournalUpdatedAtUtc != expectedJournal.UpdatedAtUtc ||
            !string.Equals(
                VaultIdentity,
                expectedJournal.VaultIdentity,
                StringComparison.Ordinal) ||
            !string.Equals(
                CanonicalDatabaseSha256,
                expectedJournal.CanonicalDatabaseSha256,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                RequestedCandidateDatabaseSha256,
                expectedJournal.RequestedCandidateDatabaseSha256,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                PreviousCandidateDatabaseSha256,
                expectedJournal.PreviousCandidateDatabaseSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The terminal cleanup plan does not match its authoritative journal.");
        }

        if (!VaultRestoreDatabaseFingerprint.IsValidSha256(CanonicalDatabaseSha256) ||
            !VaultRestoreDatabaseFingerprint.IsValidSha256(RequestedCandidateDatabaseSha256) ||
            !VaultRestoreDatabaseFingerprint.IsValidSha256(PreviousCandidateDatabaseSha256))
        {
            throw new InvalidDataException(
                "The terminal cleanup plan contains an invalid database fingerprint.");
        }

        if (CreatedAtUtc == default ||
            CreatedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new InvalidDataException(
                "The terminal cleanup-plan timestamp must be a non-default UTC value.");
        }

        if (JournalCreatedAtUtc == default ||
            JournalUpdatedAtUtc == default ||
            JournalCreatedAtUtc.Offset != TimeSpan.Zero ||
            JournalUpdatedAtUtc.Offset != TimeSpan.Zero ||
            JournalUpdatedAtUtc < JournalCreatedAtUtc)
        {
            throw new InvalidDataException(
                "The terminal cleanup plan contains invalid journal timestamps.");
        }

        if (Entries is null ||
            Entries.Count > MaximumEntries)
        {
            throw new InvalidDataException(
                "The terminal cleanup plan contains an invalid entry collection.");
        }

        var uniqueEntries = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        var directoryEntries = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        var rollbackBackupDirectoryNames = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        foreach (VaultRestoreTerminalCleanupEntry? entry in Entries)
        {
            if (entry is null)
            {
                throw new InvalidDataException(
                    "The terminal cleanup plan contains a null entry.");
            }

            if (entry.IsDirectory)
            {
                if (entry.SizeBytes is not null ||
                    entry.Sha256 is not null)
                {
                    throw new InvalidDataException(
                        "A terminal cleanup directory entry must not contain file fingerprint metadata.");
                }
            }
            else if (entry.SizeBytes is null ||
                     entry.SizeBytes < 0 ||
                     !VaultRestoreDatabaseFingerprint.IsValidSha256(
                         entry.Sha256 ?? string.Empty))
            {
                throw new InvalidDataException(
                    "A terminal cleanup file entry must contain a non-negative size and valid SHA-256 fingerprint.");
            }

            ValidateEntryBoundary(
                entry,
                expectedJournal);

            string key = CreateEntryKey(
                entry.Root,
                entry.RelativePath);

            if (!uniqueEntries.Add(key))
            {
                throw new InvalidDataException(
                    "The terminal cleanup plan contains a duplicate filesystem entry.");
            }

            if (entry.IsDirectory)
            {
                directoryEntries.Add(key);
            }

            if (entry.Root == VaultRestoreTerminalCleanupRoot.RollbackBackupRoot)
            {
                string[] segments = entry.RelativePath.Split('/');

                if (segments.Length == 2)
                {
                    rollbackBackupDirectoryNames.Add(segments[1]);
                }
            }
        }

        string stagingBackupName =
            $".DeskVault-Backup-{PreviousBackupId:N}.staging";

        string completedBackupName =
            $"DeskVault-Backup-{PreviousBackupId:N}";

        if (rollbackBackupDirectoryNames.Contains(stagingBackupName) &&
            rollbackBackupDirectoryNames.Contains(completedBackupName))
        {
            throw new InvalidDataException(
                "The terminal cleanup plan contains both staging and completed rollback backups.");
        }

        // Every nested entry must have an explicitly inventoried physical parent.
        foreach (VaultRestoreTerminalCleanupEntry entry in Entries)
        {
            string[] segments = entry.RelativePath.Split('/');

            for (int index = 1; index < segments.Length; index++)
            {
                string parentPath = string.Join(
                    "/",
                    segments.Take(index));

                string parentKey = CreateEntryKey(
                    entry.Root,
                    parentPath);

                if (!directoryEntries.Contains(parentKey))
                {
                    throw new InvalidDataException(
                        "A terminal cleanup entry does not have its inventoried parent directory.");
                }
            }
        }

        EnsureDeterministicOrder();
    }

    /// <summary>
    /// Verifies that cleanup is authorized only by a successful terminal
    /// restore decision.
    /// </summary>
    /// <param name="journal">The journal being evaluated.</param>
    /// <exception cref="InvalidDataException">
    /// The journal is not Committed or RolledBack.
    /// </exception>
    internal static void EnsureTerminalJournal(
        VaultRestoreJournal journal)
    {
        if (journal.Phase is not
            VaultRestoreJournalPhase.Committed and not
            VaultRestoreJournalPhase.RolledBack)
        {
            throw new InvalidDataException(
                "Terminal cleanup requires an authoritative Committed or RolledBack journal.");
        }
    }

    /// <summary>
    /// Validates the path syntax and permitted operation ownership boundary
    /// of one filesystem entry.
    /// </summary>
    private static void ValidateEntryBoundary(
        VaultRestoreTerminalCleanupEntry entry,
        VaultRestoreJournal journal)
    {
        if (!Enum.IsDefined(entry.Root))
        {
            throw new InvalidDataException(
                "The terminal cleanup plan contains an unsupported filesystem root.");
        }

        string relativePath = entry.RelativePath;

        if (string.IsNullOrWhiteSpace(relativePath) ||
            relativePath.Length > MaximumRelativePathLength ||
            Path.IsPathRooted(relativePath) ||
            relativePath.Contains('\\') ||
            relativePath.Contains(':') ||
            relativePath.Contains('\0') ||
            relativePath.StartsWith('/') ||
            relativePath.EndsWith('/'))
        {
            throw new InvalidDataException(
                "The terminal cleanup plan contains an invalid relative path.");
        }

        string[] segments = relativePath.Split('/');

        foreach (string segment in segments)
        {
            if (string.IsNullOrWhiteSpace(segment) ||
                segment is "." or ".." ||
                segment.Contains('\0'))
            {
                throw new InvalidDataException(
                    "The terminal cleanup plan contains an invalid path segment.");
            }
        }

        if (entry.Root == VaultRestoreTerminalCleanupRoot.RestoreStagingRoot)
        {
            ValidateRestoreStagingEntry(
                entry,
                journal,
                segments);

            return;
        }

        ValidateRollbackBackupEntry(
            entry,
            journal,
            segments);
    }

    /// <summary>
    /// Restricts restore-staging entries to the operation workspace and its
    /// two journal-reserved candidate directories.
    /// </summary>
    private static void ValidateRestoreStagingEntry(
        VaultRestoreTerminalCleanupEntry entry,
        VaultRestoreJournal journal,
        string[] segments)
    {
        string operationId = journal.OperationId.ToString("N");
        string candidateId = journal.CandidateDirectoryId.ToString("N");
        string previousCandidateId = journal.PreviousCandidateDirectoryId.ToString("N");

        string firstSegment = segments[0];

        bool isOperationDirectory =
            string.Equals(firstSegment, operationId, StringComparison.OrdinalIgnoreCase);

        bool isCandidateDirectory =
            string.Equals(firstSegment, candidateId, StringComparison.OrdinalIgnoreCase) ||
            string.Equals(firstSegment, previousCandidateId, StringComparison.OrdinalIgnoreCase);

        if (!isOperationDirectory && !isCandidateDirectory)
        {
            throw new InvalidDataException(
                "A terminal cleanup entry is outside the paths reserved by its restore journal.");
        }

        if (segments.Length == 1)
        {
            if (!entry.IsDirectory)
            {
                throw new InvalidDataException(
                    "A reserved restore-staging root must be a directory.");
            }

            return;
        }

        string childName = segments[1];

        if (isOperationDirectory)
        {
            if (OperationDirectories.Contains(childName))
            {
                // The reserved workspace entry itself must be a directory.
                // Nested files and directories are validated by their own
                // entry types and the explicit parent-directory inventory.
                if (segments.Length == 2 && !entry.IsDirectory)
                {
                    throw new InvalidDataException(
                        "An operation document-workspace root must be a directory.");
                }

                return;
            }

            if (OperationTemporaryFiles.Contains(childName))
            {
                if (segments.Length != 2 || entry.IsDirectory)
                {
                    throw new InvalidDataException(
                        "An operation temporary file must be a regular file at its reserved root.");
                }

                return;
            }

            throw new InvalidDataException(
                "A terminal cleanup entry uses an unreserved operation-workspace name.");
        }

        if (CandidateComponentDirectories.Contains(childName))
        {
            if (segments.Length == 2 && !entry.IsDirectory)
            {
                throw new InvalidDataException(
                    "A candidate component root must be a directory.");
            }

            return;
        }

        bool isCandidateMetadataFile =
            string.Equals(
                childName,
                VaultBackupStagedSetValidator.ManifestFileName,
                StringComparison.Ordinal) ||
            string.Equals(
                childName,
                VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName,
                StringComparison.Ordinal);

        if (isCandidateMetadataFile &&
            segments.Length == 2 &&
            !entry.IsDirectory)
        {
            return;
        }

        throw new InvalidDataException(
            "A terminal cleanup entry uses an unreserved candidate path.");
    }

    /// <summary>
    /// Restricts rollback-backup entries to the operation and previous-backup
    /// identities recorded in the journal.
    /// </summary>
    private static void ValidateRollbackBackupEntry(
        VaultRestoreTerminalCleanupEntry entry,
        VaultRestoreJournal journal,
        string[] segments)
    {
        if (!string.Equals(
                segments[0],
                journal.OperationId.ToString("N"),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A terminal rollback cleanup entry is outside its reserved operation directory.");
        }

        if (segments.Length == 1)
        {
            if (!entry.IsDirectory)
            {
                throw new InvalidDataException(
                    "The rollback operation cleanup root must be a directory.");
            }

            return;
        }

        string stagingName =
            $".DeskVault-Backup-{journal.PreviousBackupId:N}.staging";

        string completedName =
            $"DeskVault-Backup-{journal.PreviousBackupId:N}";

        if (!string.Equals(
                segments[1],
                stagingName,
                StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(
                segments[1],
                completedName,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A terminal rollback cleanup entry does not match the reserved previous-backup identity.");
        }

        if (segments.Length == 2 && !entry.IsDirectory)
        {
            throw new InvalidDataException(
                "The reserved rollback backup root must be a directory.");
        }
    }

    /// <summary>
    /// Creates the case-insensitive uniqueness key for a filesystem entry.
    /// </summary>
    private static string CreateEntryKey(
        VaultRestoreTerminalCleanupRoot root,
        string relativePath)
    {
        return $"{(int)root}|{relativePath}";
    }

    /// <summary>
    /// Confirms that entries use the required deterministic ordering.
    /// </summary>
    private void EnsureDeterministicOrder()
    {
        VaultRestoreTerminalCleanupEntry[] orderedEntries =
            [.. Entries
                .OrderBy(entry => entry.Root)
                .ThenBy(
                    entry => entry.RelativePath,
                    StringComparer.OrdinalIgnoreCase)
                .ThenBy(
                    entry => entry.RelativePath,
                    StringComparer.Ordinal)];

        if (!Entries.SequenceEqual(orderedEntries))
        {
            throw new InvalidDataException(
                "The terminal cleanup-plan entries are not in deterministic order.");
        }
    }
}
