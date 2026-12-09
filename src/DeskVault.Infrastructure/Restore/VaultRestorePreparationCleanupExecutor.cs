using DeskVault.Infrastructure.Services;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Executes a durable cleanup plan for an interrupted restore preparation.
/// </summary>
/// <remarks>
/// The cleanup plan is the authorization boundary for deletion. When no plan
/// exists, candidate and rollback ownership inventories are combined and
/// persisted before any filesystem entry is removed. When a plan already
/// exists, it is reused without rediscovering ownership so cleanup can resume
/// after process termination.
///
/// The executor never recursively deletes directories. It removes only
/// regular files and empty directories explicitly listed in the validated plan.
/// </remarks>
internal sealed class VaultRestorePreparationCleanupExecutor : IVaultRestorePreparationCleanupExecutor
{
    private readonly VaultRestoreJournalStore _journalStore;
    private readonly VaultRestoreOperationPathResolver _pathResolver;
    private readonly IVaultRestoreCheckpoint _checkpoint;

    /// <summary>
    /// Initializes the executor with the durable plan store and path resolver.
    /// </summary>
    /// <param name="journalStore">Persists, reads, and retires preparation cleanup metadata.</param>
    /// <param name="pathResolver">Resolves operation-owned directories from the durable intent.</param>
    /// <exception cref="ArgumentNullException">A dependency is null.</exception>
    public VaultRestorePreparationCleanupExecutor(
        VaultRestoreJournalStore journalStore,
        VaultRestoreOperationPathResolver pathResolver)
        : this(
            journalStore,
            pathResolver,
            new NoOpVaultRestoreCheckpoint())
    {
    }

    /// <summary>
    /// Initializes the executor with durable storage, path resolution and checkpoint observation.
    /// </summary>
    /// <param name="journalStore">Persists, reads and retires preparation cleanup metadata.</param>
    /// <param name="pathResolver">Resolves operation-owned directories from the durable intent.</param>
    /// <param name="checkpoint">Observes durable cleanup and deletion boundaries.</param>
    /// <exception cref="ArgumentNullException">A dependency is null.</exception>
    public VaultRestorePreparationCleanupExecutor(
        VaultRestoreJournalStore journalStore,
        VaultRestoreOperationPathResolver pathResolver,
        IVaultRestoreCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(journalStore);
        ArgumentNullException.ThrowIfNull(pathResolver);
        ArgumentNullException.ThrowIfNull(checkpoint);

        _journalStore = journalStore;
        _pathResolver = pathResolver;
        _checkpoint = checkpoint;
    }

    /// <summary>
    /// Executes or resumes cleanup for a no-journal preparation intent.
    /// </summary>
    /// <param name="intent">The durable intent identifying the operation-owned artifacts.</param>
    /// <param name="cancellationToken">Cancels inventory construction or cleanup execution.</param>
    /// <returns>A task representing cleanup completion and metadata retirement.</returns>
    /// <exception cref="InvalidDataException">The plan or filesystem contains an unowned or unsafe entry.</exception>
    /// <exception cref="IOException">A listed entry cannot be removed or verified.</exception>
    /// <exception cref="OperationCanceledException">Cancellation occurs before cleanup completes.</exception>
    public async Task ExecuteAsync(
        VaultRestorePreparationIntent intent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);

        intent.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        VaultRestoreOperationPaths paths = _pathResolver.Resolve(intent);

        VaultRestorePreparationCleanupPlan plan =
            await CreateOrReadPlanAsync(
                intent,
                paths,
                cancellationToken).ConfigureAwait(false);

        plan.Validate(intent);

        // The persisted plan must be authoritative before any deletion begins.
        EnsureFilesystemMatchesPlan(
            paths,
            plan,
            cancellationToken);

        await DeletePlanEntriesAsync(
            paths,
            plan,
            cancellationToken).ConfigureAwait(false);

        VerifyCleanupCompleted(
            paths,
            plan);

        // Once all filesystem entries have been removed, complete metadata
        // retirement without allowing caller cancellation to strand the intent.
        await _journalStore.RetirePreparationCleanupPlanAndIntentWithoutJournalAsync(
            intent,
            plan,
            CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads an existing plan or builds and durably publishes a new one.
    /// </summary>
    /// <param name="intent">The durable preparation intent.</param>
    /// <param name="paths">The operation paths derived from that intent.</param>
    /// <param name="cancellationToken">Cancels inventory construction and plan publication.</param>
    /// <returns>The validated plan read back from durable storage.</returns>
    /// <exception cref="InvalidDataException">An inventory or persisted plan is invalid.</exception>
    private async Task<VaultRestorePreparationCleanupPlan> CreateOrReadPlanAsync(
        VaultRestorePreparationIntent intent,
        VaultRestoreOperationPaths paths,
        CancellationToken cancellationToken)
    {
        VaultRestorePreparationCleanupPlan? persistedPlan =
            await _journalStore.ReadPreparationCleanupPlanAsync(
                intent,
                cancellationToken).ConfigureAwait(false);

        if (persistedPlan is not null)
        {
            persistedPlan.Validate(intent);
            return persistedPlan;
        }

        IReadOnlyList<VaultRestorePreparationCleanupEntry> candidateEntries =
            await VaultRestorePreparationCandidateCleanupInventoryBuilder.BuildAsync(
                intent,
                paths.RestoreStagingRoot,
                paths.RequestedCandidateDirectory,
                paths.PreviousCandidateDirectory,
                cancellationToken: cancellationToken).ConfigureAwait(false);

        IReadOnlyList<VaultRestorePreparationCleanupEntry> rollbackEntries =
            await VaultRestorePreparationRollbackBackupCleanupInventoryBuilder.BuildAsync(
                intent,
                paths.RollbackBackupRoot,
                paths.RollbackBackupDestinationDirectory,
                cancellationToken).ConfigureAwait(false);

        var entries = new List<VaultRestorePreparationCleanupEntry>(
            candidateEntries.Count + rollbackEntries.Count);

        entries.AddRange(candidateEntries);
        entries.AddRange(rollbackEntries);

        VaultRestorePreparationCleanupPlan newPlan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                entries,
                DateTimeOffset.UtcNow);

        await _journalStore.CreatePreparationCleanupPlanAsync(
            intent,
            newPlan,
            cancellationToken).ConfigureAwait(false);

        persistedPlan =
            await _journalStore.ReadPreparationCleanupPlanAsync(
                intent,
                cancellationToken).ConfigureAwait(false);

        if (persistedPlan is null ||
            !HasSamePlanState(newPlan, persistedPlan))
        {
            throw new InvalidDataException(
                "The persisted preparation cleanup plan does not match the validated inventory.");
        }

        persistedPlan.Validate(intent);

        // The plan-publication boundary is reached only after durable read-back,
        // complete-state comparison and validation have succeeded.
        await _checkpoint.ReachAsync(
            new VaultRestoreCheckpoint(
                VaultRestoreCheckpointKind.PreparationCleanupPlanPublished),
            cancellationToken).ConfigureAwait(false);

        return persistedPlan;
    }

    /// <summary>
    /// Compares the immutable identity and ordered entries of two cleanup plans.
    /// </summary>
    /// <param name="first">The plan created from the validated inventories.</param>
    /// <param name="second">The plan read back from durable storage.</param>
    /// <returns>True when both plans describe exactly the same cleanup operation.</returns>
    private static bool HasSamePlanState(
        VaultRestorePreparationCleanupPlan first,
        VaultRestorePreparationCleanupPlan second)
    {
        return first.FormatVersion == second.FormatVersion &&
               first.OperationId == second.OperationId &&
               first.RequestedCandidateDirectoryId == second.RequestedCandidateDirectoryId &&
               first.PreviousCandidateDirectoryId == second.PreviousCandidateDirectoryId &&
               first.PreviousBackupId == second.PreviousBackupId &&
               string.Equals(
                   first.CanonicalDatabaseSha256,
                   second.CanonicalDatabaseSha256,
                   StringComparison.OrdinalIgnoreCase) &&
               first.CreatedAtUtc == second.CreatedAtUtc &&
               first.Entries.SequenceEqual(second.Entries);
    }

    /// <summary>
    /// Verifies that every current entry is represented by the durable cleanup plan.
    /// </summary>
    /// <param name="paths">The operation-owned filesystem roots.</param>
    /// <param name="plan">The persisted cleanup authorization.</param>
    /// <param name="cancellationToken">Cancels filesystem inspection.</param>
    /// <exception cref="InvalidDataException">An unplanned entry or unsafe filesystem object is found.</exception>
    private static void EnsureFilesystemMatchesPlan(
        VaultRestoreOperationPaths paths,
        VaultRestorePreparationCleanupPlan plan,
        CancellationToken cancellationToken)
    {
        foreach (VaultRestorePreparationCleanupRoot root in
                 Enum.GetValues<VaultRestorePreparationCleanupRoot>())
        {
            cancellationToken.ThrowIfCancellationRequested();

            string rootPath = GetRootPath(paths, root);

            if (!TryGetAttributes(rootPath, out FileAttributes attributes))
            {
                continue;
            }

            EnsurePhysicalDirectory(rootPath, attributes);

            Dictionary<string, List<ExpectedChild>> expectedChildren =
                CreateExpectedChildren(
                    plan,
                    root);

            ValidateDirectoryContents(
                rootPath,
                string.Empty,
                expectedChildren,
                cancellationToken);
        }
    }

    /// <summary>
    /// Indexes plan entries by their immediate parent directory.
    /// </summary>
    /// <param name="plan">The validated cleanup plan.</param>
    /// <param name="root">The shared root being indexed.</param>
    /// <returns>Expected direct children keyed by their relative parent path.</returns>
    private static Dictionary<string, List<ExpectedChild>> CreateExpectedChildren(
        VaultRestorePreparationCleanupPlan plan,
        VaultRestorePreparationCleanupRoot root)
    {
        var childrenByParent =
            new Dictionary<string, List<ExpectedChild>>(
                StringComparer.OrdinalIgnoreCase);

        foreach (VaultRestorePreparationCleanupEntry entry in plan.Entries)
        {
            if (entry.Root != root)
            {
                continue;
            }

            string[] segments = entry.RelativePath.Split('/');
            string childName = segments[^1];
            string parentPath = segments.Length == 1
                ? string.Empty
                : string.Join("/", segments[..^1]);

            if (!childrenByParent.TryGetValue(
                    parentPath,
                    out List<ExpectedChild>? children))
            {
                children = [];
                childrenByParent.Add(parentPath, children);
            }

            children.Add(
                new ExpectedChild(
                    childName,
                    entry.IsDirectory));
        }

        return childrenByParent;
    }

    /// <summary>
    /// Recursively inspects planned directories without adopting unlisted entries.
    /// </summary>
    /// <param name="directoryPath">The physical directory being inspected.</param>
    /// <param name="parentRelativePath">Its relative path beneath the shared root.</param>
    /// <param name="expectedChildrenByParent">The direct children authorized by the cleanup plan.</param>
    /// <param name="cancellationToken">Cancels directory enumeration.</param>
    /// <exception cref="InvalidDataException">A child is unlisted, has the wrong type, or is a reparse point.</exception>
    private static void ValidateDirectoryContents(
        string directoryPath,
        string parentRelativePath,
        IReadOnlyDictionary<string, List<ExpectedChild>> expectedChildrenByParent,
        CancellationToken cancellationToken)
    {
        if (!expectedChildrenByParent.TryGetValue(
                parentRelativePath,
                out List<ExpectedChild>? expectedChildren))
        {
            expectedChildren = [];
        }

        foreach (string currentPath in Directory.EnumerateFileSystemEntries(directoryPath))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string name = Path.GetFileName(currentPath) ?? string.Empty;

            ExpectedChild? expectedChild =
                expectedChildren.FirstOrDefault(
                    child => string.Equals(
                        child.Name,
                        name,
                        StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException(
                    "A restore cleanup directory contains an entry that is absent from the persisted cleanup plan.");
            FileAttributes attributes = File.GetAttributes(currentPath);

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "A restore cleanup entry is an unsupported reparse point.");
            }

            bool isDirectory =
                (attributes & FileAttributes.Directory) != 0;

            if (isDirectory != expectedChild.IsDirectory)
            {
                throw new InvalidDataException(
                    "A restore cleanup entry has a filesystem type different from its persisted plan.");
            }

            string relativePath = string.IsNullOrEmpty(parentRelativePath)
                ? name
                : $"{parentRelativePath}/{name}";

            if (isDirectory)
            {
                EnsurePhysicalDirectory(
                    currentPath,
                    attributes);

                ValidateDirectoryContents(
                    currentPath,
                    relativePath,
                    expectedChildrenByParent,
                    cancellationToken);
            }
            else
            {
                EnsureRegularFile(
                    currentPath,
                    attributes);
            }
        }
    }

    /// <summary>
    /// Deletes only the entries authorized by the persisted plan.
    /// </summary>
    /// <param name="paths">The operation-owned filesystem roots.</param>
    /// <param name="plan">The validated cleanup plan.</param>
    /// <param name="cancellationToken">Cancels cleanup between filesystem operations.</param>
    /// <exception cref="IOException">A file or directory cannot be removed.</exception>
    /// <exception cref="InvalidDataException">An entry changes to an unsafe filesystem type.</exception>
    private async Task DeletePlanEntriesAsync(
        VaultRestoreOperationPaths paths,
        VaultRestorePreparationCleanupPlan plan,
        CancellationToken cancellationToken)
    {
        // Carry the original immutable plan index through deterministic sorting.
        var deletionOrder =
            plan.Entries
                .Select((entry, index) => (Entry: entry, OriginalIndex: index))
                .OrderByDescending(
                    item => GetPathDepth(item.Entry.RelativePath))
                .ThenBy(
                    item => item.Entry.IsDirectory)
                .ThenBy(
                    item => item.Entry.Root)
                .ThenBy(
                    item => item.Entry.RelativePath,
                    StringComparer.OrdinalIgnoreCase)
                .ToArray();

        foreach (var (Entry, OriginalIndex) in deletionOrder)
        {
            VaultRestorePreparationCleanupEntry entry = Entry;
            cancellationToken.ThrowIfCancellationRequested();

            string rootPath = GetRootPath(
                paths,
                entry.Root);

            string fullPath = ResolveEntryPath(
                rootPath,
                entry.RelativePath);

            if (!TryGetAttributes(
                    fullPath,
                    out FileAttributes attributes))
            {
                // A missing entry is an already-completed deletion from
                // an earlier execution of this same persisted plan.
                continue;
            }

            if (entry.IsDirectory)
            {
                EnsurePhysicalDirectory(
                    fullPath,
                    attributes);

                // Recursive deletion is prohibited. Unexpected content
                // must remain untouched and cause cleanup to fail.
                Directory.Delete(
                    fullPath,
                    recursive: false);
            }
            else
            {
                EnsureRegularFile(
                    fullPath,
                    attributes);

                File.Delete(fullPath);
            }

            if (TryGetAttributes(fullPath, out _))
            {
                throw new IOException(
                    "A restore preparation cleanup entry remains after its deletion was attempted.");
            }

            // Report only after the physical entry is confirmed absent.
            // Missing entries from an earlier process execution are skipped above.
            await _checkpoint.ReachAsync(
                new VaultRestoreCheckpoint(
                    VaultRestoreCheckpointKind.CleanupEntryDeleted,
                    CleanupEntryIndex: OriginalIndex),
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Verifies every planned entry is absent and the shared roots contain no remaining entries.
    /// </summary>
    /// <param name="paths">The operation-owned filesystem roots.</param>
    /// <param name="plan">The plan whose entries must be absent.</param>
    /// <exception cref="InvalidDataException">A planned entry or an unplanned root entry remains.</exception>
    private static void VerifyCleanupCompleted(
        VaultRestoreOperationPaths paths,
        VaultRestorePreparationCleanupPlan plan)
    {
        foreach (VaultRestorePreparationCleanupEntry entry in plan.Entries)
        {
            string fullPath = ResolveEntryPath(
                GetRootPath(paths, entry.Root),
                entry.RelativePath);

            if (TryGetAttributes(fullPath, out _))
            {
                throw new IOException(
                    "A planned restore cleanup entry still exists after execution.");
            }
        }

        foreach (VaultRestorePreparationCleanupRoot root in
                 Enum.GetValues<VaultRestorePreparationCleanupRoot>())
        {
            string rootPath = GetRootPath(paths, root);

            if (!TryGetAttributes(rootPath, out FileAttributes attributes))
            {
                continue;
            }

            EnsurePhysicalDirectory(
                rootPath,
                attributes);

            if (Directory.EnumerateFileSystemEntries(rootPath).Any())
            {
                throw new InvalidDataException(
                    "A restore cleanup root contains entries after the operation-owned inventory was removed.");
            }
        }
    }

    /// <summary>
    /// Resolves the shared filesystem root represented by a cleanup-plan entry.
    /// </summary>
    /// <param name="paths">The paths reconstructed from the durable intent.</param>
    /// <param name="root">The root identifier stored in the cleanup entry.</param>
    /// <returns>The absolute physical root path.</returns>
    /// <exception cref="InvalidDataException">The root identifier is unsupported.</exception>
    private static string GetRootPath(
        VaultRestoreOperationPaths paths,
        VaultRestorePreparationCleanupRoot root)
    {
        return root switch
        {
            VaultRestorePreparationCleanupRoot.RestoreStagingRoot =>
                paths.RestoreStagingRoot,

            VaultRestorePreparationCleanupRoot.RollbackBackupRoot =>
                paths.RollbackBackupRoot,

            _ => throw new InvalidDataException(
                "The cleanup plan contains an unsupported filesystem root.")
        };
    }

    /// <summary>
    /// Resolves a validated relative cleanup path while enforcing containment beneath its root.
    /// </summary>
    /// <param name="rootPath">The shared physical root.</param>
    /// <param name="relativePath">The forward-slash relative path from the plan.</param>
    /// <returns>The normalized absolute entry path.</returns>
    /// <exception cref="InvalidDataException">The resolved path escapes the shared root.</exception>
    private static string ResolveEntryPath(
        string rootPath,
        string relativePath)
    {
        string fullRoot =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(rootPath));

        string platformRelativePath =
            relativePath.Replace(
                '/',
                Path.DirectorySeparatorChar);

        string fullPath =
            Path.GetFullPath(
                Path.Combine(
                    fullRoot,
                    platformRelativePath));

        string rootPrefix =
            fullRoot + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(
                rootPrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A cleanup entry resolves outside its authorized filesystem root.");
        }

        return fullPath;
    }

    /// <summary>
    /// Computes the number of path segments in a cleanup entry.
    /// </summary>
    /// <param name="relativePath">The validated relative path.</param>
    /// <returns>The number of path segments.</returns>
    private static int GetPathDepth(string relativePath)
    {
        return relativePath.Count(character => character == '/') + 1;
    }

    /// <summary>
    /// Reads filesystem attributes while treating an absent entry as completed cleanup.
    /// </summary>
    /// <param name="path">The filesystem path to inspect.</param>
    /// <param name="attributes">The attributes read, or the default value when absent.</param>
    /// <returns>True when the path exists; otherwise false.</returns>
    private static bool TryGetAttributes(
        string path,
        out FileAttributes attributes)
    {
        try
        {
            attributes = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            attributes = default;
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            attributes = default;
            return false;
        }
    }

    /// <summary>
    /// Requires an existing physical directory without a reparse-point alias.
    /// </summary>
    /// <param name="path">The directory path to validate.</param>
    /// <param name="attributes">The observed filesystem attributes.</param>
    /// <exception cref="InvalidDataException">The entry is not a supported physical directory.</exception>
    private static void EnsurePhysicalDirectory(
        string path,
        FileAttributes attributes)
    {
        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore cleanup directory is not a supported physical directory.");
        }

        string fullPath =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(path));

        string physicalPath =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                fullPath);

        if (!string.Equals(
                fullPath,
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(physicalPath)),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A restore cleanup directory resolves through an unsupported path alias.");
        }
    }

    /// <summary>
    /// Requires an existing regular file without a reparse-point alias.
    /// </summary>
    /// <param name="path">The file path to validate.</param>
    /// <param name="attributes">The observed filesystem attributes.</param>
    /// <exception cref="InvalidDataException">The entry is not a supported regular file.</exception>
    private static void EnsureRegularFile(
        string path,
        FileAttributes attributes)
    {
        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore cleanup file is not a supported regular file.");
        }

        // Re-read the attributes so a path replacement during inspection
        // cannot silently turn the file into a directory or reparse point.
        FileAttributes currentAttributes =
            File.GetAttributes(path);

        if ((currentAttributes & FileAttributes.Directory) != 0 ||
            (currentAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore cleanup file changed into an unsupported filesystem entry.");
        }
    }

    /// <summary>
    /// Describes one expected direct child from the durable cleanup plan.
    /// </summary>
    /// <param name="Name">The child filename or directory name.</param>
    /// <param name="IsDirectory">Whether the child must be a directory.</param>
    private sealed record ExpectedChild(
        string Name,
        bool IsDirectory);
}
