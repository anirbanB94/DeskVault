namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Identifies the shared filesystem root against which a preparation-cleanup
/// inventory entry is resolved.
/// </summary>
internal enum VaultRestorePreparationCleanupRoot
{
    RestoreStagingRoot = 1,
    RollbackBackupRoot = 2
}

/// <summary>
/// Identifies one regular file or directory authorized for interrupted
/// preparation cleanup.
/// </summary>
/// <remarks>
/// The relative path is stored with forward slashes and is never an absolute
/// filesystem path. The root is resolved independently from the validated
/// preparation intent during cleanup.
/// </remarks>
internal sealed record VaultRestorePreparationCleanupEntry(
    VaultRestorePreparationCleanupRoot Root,
    string RelativePath,
    bool IsDirectory);

/// <summary>
/// Contains the immutable, validated inventory for one interrupted
/// restore-preparation cleanup operation.
/// </summary>
/// <remarks>
/// The plan is a durable cleanup authorization record, not an ownership
/// discovery mechanism. It must be created only after the corresponding
/// filesystem state has been validated. Once persisted, it allows cleanup
/// to resume after process termination without rediscovering ownership from
/// a partially deleted directory tree.
/// </remarks>
internal sealed record VaultRestorePreparationCleanupPlan
{
    /// <summary>
    /// Gets the current cleanup-plan format version.
    /// </summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>
    /// Gets the fixed filename used to persist the cleanup plan.
    /// </summary>
    public const string FileName =
        "restore.preparation.cleanup";

    /// <summary>
    /// Gets the maximum number of filesystem entries in one plan.
    /// </summary>
    public const int MaximumEntries = 100_000;

    /// <summary>
    /// Gets the maximum supported relative path length.
    /// </summary>
    private const int MaximumRelativePathLength = 4096;

    /// <summary>
    /// Gets the serialized cleanup-plan format version.
    /// </summary>
    public int FormatVersion { get; init; } =
        CurrentFormatVersion;

    /// <summary>
    /// Gets the restore operation identity.
    /// </summary>
    public Guid OperationId { get; init; }

    /// <summary>
    /// Gets the requested candidate-directory identity.
    /// </summary>
    public Guid RequestedCandidateDirectoryId { get; init; }

    /// <summary>
    /// Gets the previous candidate-directory identity.
    /// </summary>
    public Guid PreviousCandidateDirectoryId { get; init; }

    /// <summary>
    /// Gets the previous-state backup identity.
    /// </summary>
    public Guid PreviousBackupId { get; init; }

    /// <summary>
    /// Gets the canonical database fingerprint captured by the preparation intent.
    /// </summary>
    public string CanonicalDatabaseSha256 { get; init; } =
        string.Empty;

    /// <summary>
    /// Gets the UTC time when the cleanup plan was created.
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>
    /// Gets the deterministic list of authorized filesystem entries.
    /// </summary>
    public IReadOnlyList<VaultRestorePreparationCleanupEntry> Entries { get; init; } =
        [];

    /// <summary>
    /// Creates and validates an immutable cleanup plan for the supplied intent.
    /// </summary>
    public static VaultRestorePreparationCleanupPlan Create(
        VaultRestorePreparationIntent intent,
        IReadOnlyCollection<VaultRestorePreparationCleanupEntry> entries,
        DateTimeOffset createdAtUtc)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(entries);

        intent.Validate();

        if (createdAtUtc == default ||
            createdAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException(
                "The cleanup-plan timestamp must be a non-default UTC value.",
                nameof(createdAtUtc));
        }

        if (entries.Count > MaximumEntries)
        {
            throw new InvalidDataException(
                "The preparation cleanup inventory exceeds its supported entry limit.");
        }

        VaultRestorePreparationCleanupEntry[] orderedEntries =
            [.. entries
                .Select(
                    entry =>
                        entry ?? throw new InvalidDataException(
                            "The preparation cleanup inventory contains a null entry."))
                .OrderBy(entry => entry.Root)
                .ThenBy(
                    entry => entry.RelativePath,
                    StringComparer.OrdinalIgnoreCase)
                .ThenBy(
                    entry => entry.RelativePath,
                    StringComparer.Ordinal)];

        var plan =
            new VaultRestorePreparationCleanupPlan
            {
                FormatVersion =
                    CurrentFormatVersion,

                OperationId =
                    intent.OperationId,

                RequestedCandidateDirectoryId =
                    intent.RequestedCandidateDirectoryId,

                PreviousCandidateDirectoryId =
                    intent.PreviousCandidateDirectoryId,

                PreviousBackupId =
                    intent.PreviousBackupId,

                CanonicalDatabaseSha256 =
                    intent.CanonicalDatabaseSha256,

                CreatedAtUtc =
                    createdAtUtc,

                Entries =
                    Array.AsReadOnly(orderedEntries)
            };

        plan.Validate(intent);

        return plan;
    }

    /// <summary>
    /// Validates the complete plan and its identity binding to the preparation intent.
    /// </summary>
    public void Validate(
        VaultRestorePreparationIntent expectedIntent)
    {
        ArgumentNullException.ThrowIfNull(expectedIntent);

        expectedIntent.Validate();

        if (FormatVersion != CurrentFormatVersion)
        {
            throw new InvalidDataException(
                "The preparation cleanup-plan format version is unsupported.");
        }

        if (OperationId == Guid.Empty ||
            RequestedCandidateDirectoryId == Guid.Empty ||
            PreviousCandidateDirectoryId == Guid.Empty ||
            PreviousBackupId == Guid.Empty)
        {
            throw new InvalidDataException(
                "The preparation cleanup plan contains an empty identity.");
        }

        var identifiers =
            new HashSet<Guid>
            {
                OperationId,
                RequestedCandidateDirectoryId,
                PreviousCandidateDirectoryId,
                PreviousBackupId
            };

        if (identifiers.Count != 4)
        {
            throw new InvalidDataException(
                "Preparation cleanup-plan identifiers must be unique.");
        }

        if (OperationId != expectedIntent.OperationId ||
            RequestedCandidateDirectoryId != expectedIntent.RequestedCandidateDirectoryId ||
            PreviousCandidateDirectoryId != expectedIntent.PreviousCandidateDirectoryId ||
            PreviousBackupId != expectedIntent.PreviousBackupId ||
            !string.Equals(
                CanonicalDatabaseSha256,
                expectedIntent.CanonicalDatabaseSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The preparation cleanup plan does not match its durable intent.");
        }

        if (!VaultRestoreDatabaseFingerprint.IsValidSha256(
                CanonicalDatabaseSha256))
        {
            throw new InvalidDataException(
                "The preparation cleanup plan contains an invalid database fingerprint.");
        }

        if (CreatedAtUtc == default ||
            CreatedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new InvalidDataException(
                "The preparation cleanup-plan timestamp must be a non-default UTC value.");
        }

        if (Entries is null ||
            Entries.Count > MaximumEntries)
        {
            throw new InvalidDataException(
                "The preparation cleanup plan has an invalid entry collection.");
        }

        var uniqueEntries =
            new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

        var directoryEntries =
            new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

        foreach (VaultRestorePreparationCleanupEntry? entry in Entries)
        {
            if (entry is null)
            {
                throw new InvalidDataException(
                    "The preparation cleanup plan contains a null entry.");
            }

            ValidateEntryBoundary(
                entry,
                expectedIntent);

            string key =
                CreateEntryKey(
                    entry.Root,
                    entry.RelativePath);

            if (!uniqueEntries.Add(key))
            {
                throw new InvalidDataException(
                    "The preparation cleanup plan contains a duplicate filesystem entry.");
            }

            if (entry.IsDirectory)
            {
                directoryEntries.Add(key);
            }
        }

        foreach (VaultRestorePreparationCleanupEntry entry in Entries)
        {
            string[] segments =
                entry.RelativePath.Split('/');

            for (int index = 1; index < segments.Length; index++)
            {
                string parentPath =
                    string.Join(
                        "/",
                        segments.Take(index));

                string parentKey =
                    CreateEntryKey(
                        entry.Root,
                        parentPath);

                if (!directoryEntries.Contains(parentKey))
                {
                    throw new InvalidDataException(
                        "The preparation cleanup plan contains an entry without its parent directory.");
                }
            }
        }

        EnsureDeterministicOrder();
    }

    /// <summary>
    /// Validates one entry's path syntax and permitted ownership boundary.
    /// </summary>
    private static void ValidateEntryBoundary(
        VaultRestorePreparationCleanupEntry entry,
        VaultRestorePreparationIntent intent)
    {
        if (!Enum.IsDefined(entry.Root))
        {
            throw new InvalidDataException(
                "The preparation cleanup plan contains an unsupported filesystem root.");
        }

        string relativePath =
            entry.RelativePath;

        if (string.IsNullOrWhiteSpace(relativePath) ||
            relativePath.Length > MaximumRelativePathLength ||
            Path.IsPathRooted(relativePath) ||
            relativePath.Contains('\\') ||
            relativePath.Contains(':') ||
            relativePath.StartsWith('/') ||
            relativePath.EndsWith('/'))
        {
            throw new InvalidDataException(
                "The preparation cleanup plan contains an invalid relative path.");
        }

        string[] segments =
            relativePath.Split('/');

        foreach (string segment in segments)
        {
            if (segment.Length == 0 ||
                segment.Length > 255 ||
                segment is "." or ".." ||
                segment.Any(
                    character =>
                        char.IsControl(character) ||
                        Path.GetInvalidFileNameChars().Contains(character)))
            {
                throw new InvalidDataException(
                    "The preparation cleanup plan contains an unsafe path segment.");
            }
        }

        switch (entry.Root)
        {
            case VaultRestorePreparationCleanupRoot.RestoreStagingRoot:
                ValidateCandidateEntry(
                    entry,
                    intent,
                    segments);
                break;

            case VaultRestorePreparationCleanupRoot.RollbackBackupRoot:
                ValidateRollbackEntry(
                    entry,
                    intent,
                    segments);
                break;

            default:
                throw new InvalidDataException(
                    "The preparation cleanup plan contains an unsupported filesystem root.");
        }
    }

    private static void ValidateCandidateEntry(
        VaultRestorePreparationCleanupEntry entry,
        VaultRestorePreparationIntent intent,
        string[] segments)
    {
        string requestedCandidateId =
            intent.RequestedCandidateDirectoryId.ToString("N");

        string previousCandidateId =
            intent.PreviousCandidateDirectoryId.ToString("N");

        if (!string.Equals(
                segments[0],
                requestedCandidateId,
                StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(
                segments[0],
                previousCandidateId,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A cleanup entry is outside the candidate directories reserved by the preparation intent.");
        }

        if (segments.Length == 1)
        {
            if (!entry.IsDirectory)
            {
                throw new InvalidDataException(
                    "A candidate root cleanup entry must be a directory.");
            }

            return;
        }

        if (segments.Length == 2)
        {
            bool isComponentDirectory =
                IsComponentDirectory(segments[1]);

            bool isKnownRootFile =
                string.Equals(
                    segments[1],
                    "manifest.json",
                    StringComparison.Ordinal) ||
                string.Equals(
                    segments[1],
                    ".deskvault-candidate-ownership.json",
                    StringComparison.Ordinal) ||
                string.Equals(
                    segments[1],
                    VaultRestoreCandidateStagingOwnershipRecord.TemporaryOwnershipFileName,
                    StringComparison.Ordinal);

            if ((isComponentDirectory && !entry.IsDirectory) ||
                (isKnownRootFile && entry.IsDirectory) ||
                (!isComponentDirectory && !isKnownRootFile))
            {
                throw new InvalidDataException(
                    "A candidate cleanup entry has an unexpected root-level path.");
            }

            return;
        }

        if (segments.Length == 3 &&
            IsComponentDirectory(segments[1]) &&
            !entry.IsDirectory)
        {
            return;
        }

        throw new InvalidDataException(
            "A candidate cleanup entry has an unsupported nested path.");
    }

    private static void ValidateRollbackEntry(
        VaultRestorePreparationCleanupEntry entry,
        VaultRestorePreparationIntent intent,
        string[] segments)
    {
        string operationId =
            intent.OperationId.ToString("N");

        if (!string.Equals(
                segments[0],
                operationId,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A rollback cleanup entry is outside the operation directory reserved by the preparation intent.");
        }

        if (segments.Length == 1)
        {
            if (!entry.IsDirectory)
            {
                throw new InvalidDataException(
                    "The rollback operation root cleanup entry must be a directory.");
            }

            return;
        }

        string stagingDirectoryName =
            $".DeskVault-Backup-{intent.PreviousBackupId:N}.staging";

        string completedDirectoryName =
            $"DeskVault-Backup-{intent.PreviousBackupId:N}";

        bool isStagingDirectory =
            string.Equals(
                segments[1],
                stagingDirectoryName,
                StringComparison.OrdinalIgnoreCase);

        bool isCompletedDirectory =
            string.Equals(
                segments[1],
                completedDirectoryName,
                StringComparison.OrdinalIgnoreCase);

        if (!isStagingDirectory && !isCompletedDirectory)
        {
            throw new InvalidDataException(
                "A rollback cleanup entry is outside the backup directory reserved by the preparation intent.");
        }

        if (segments.Length == 2)
        {
            if (!entry.IsDirectory)
            {
                throw new InvalidDataException(
                    "A rollback backup root cleanup entry must be a directory.");
            }

            return;
        }

        if (segments.Length == 3)
        {
            bool isComponentDirectory =
                IsComponentDirectory(segments[2]);

            bool isKnownRootFile =
                string.Equals(
                    segments[2],
                    "manifest.json",
                    StringComparison.Ordinal) ||
                (isStagingDirectory &&
                 (string.Equals(
                      segments[2],
                      ".deskvault-staging-ownership.json",
                      StringComparison.Ordinal) ||
                  string.Equals(
                      segments[2],
                      ".deskvault-staging-ownership.tmp",
                      StringComparison.Ordinal)));

            if ((isComponentDirectory && !entry.IsDirectory) ||
                (isKnownRootFile && entry.IsDirectory) ||
                (!isComponentDirectory && !isKnownRootFile))
            {
                throw new InvalidDataException(
                    "A rollback backup cleanup entry has an unexpected root-level path.");
            }

            return;
        }

        if (segments.Length == 4 &&
            IsComponentDirectory(segments[2]) &&
            !entry.IsDirectory)
        {
            return;
        }

        throw new InvalidDataException(
            "A rollback backup cleanup entry has an unsupported nested path.");
    }

    private static bool IsComponentDirectory(
        string name)
    {
        return name is
            "Database" or
            "Documents" or
            "Security";
    }

    private static string CreateEntryKey(
        VaultRestorePreparationCleanupRoot root,
        string relativePath)
    {
        return $"{(int)root}|{relativePath}";
    }

    private void EnsureDeterministicOrder()
    {
        VaultRestorePreparationCleanupEntry[] ordered =
            [.. Entries
                .OrderBy(entry => entry.Root)
                .ThenBy(
                    entry => entry.RelativePath,
                    StringComparer.OrdinalIgnoreCase)
                .ThenBy(
                    entry => entry.RelativePath,
                    StringComparer.Ordinal)];

        if (!Entries.SequenceEqual(ordered))
        {
            throw new InvalidDataException(
                "The preparation cleanup-plan entries are not in deterministic order.");
        }
    }
}
