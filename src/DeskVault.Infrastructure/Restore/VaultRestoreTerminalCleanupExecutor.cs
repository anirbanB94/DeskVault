using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Executes the persisted cleanup authorization for a terminal restore operation.
/// </summary>
/// <remarks>
/// The terminal journal remains authoritative until every planned operation-owned
/// entry has been removed and the journal store retires the preparation intent,
/// cleanup plan and journal in its defined order.
/// </remarks>
internal sealed class VaultRestoreTerminalCleanupExecutor
{
    private static readonly HashSet<string> OperationDirectoryNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Documents.incoming",
            "Documents.previous",
            "Documents.uncommitted"
        };

    private static readonly HashSet<string> OperationTemporaryFileNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "Database.restore.tmp",
            "master-key.restore.tmp",
            "database-key.restore.tmp"
        };

    private readonly VaultRestoreJournalStore _journalStore;
    private readonly VaultRestoreOperationPathResolver _pathResolver;
    private readonly ILogger<VaultRestoreTerminalCleanupExecutor> _logger;
    private readonly IVaultRestoreCheckpoint _checkpoint;

    /// <summary>
    /// Initializes the terminal cleanup executor.
    /// </summary>
    /// <param name="journalStore">Persists and retires terminal cleanup authorization.</param>
    /// <param name="pathResolver">Reconstructs operation-owned paths from the journal.</param>
    /// <param name="logger">Writes non-secret cleanup diagnostics.</param>
    public VaultRestoreTerminalCleanupExecutor(
        VaultRestoreJournalStore journalStore,
        VaultRestoreOperationPathResolver pathResolver,
        ILogger<VaultRestoreTerminalCleanupExecutor> logger)
        : this(
            journalStore,
            pathResolver,
            logger,
            new NoOpVaultRestoreCheckpoint())
    {
    }

    /// <summary>
    /// Initializes terminal cleanup with durable storage, path resolution,
    /// diagnostics and checkpoint observation.
    /// </summary>
    /// <param name="journalStore">Persists and retires terminal cleanup authorization.</param>
    /// <param name="pathResolver">Reconstructs operation-owned paths from the journal.</param>
    /// <param name="logger">Writes non-secret cleanup diagnostics.</param>
    /// <param name="checkpoint">Observes durable cleanup and deletion boundaries.</param>
    public VaultRestoreTerminalCleanupExecutor(
        VaultRestoreJournalStore journalStore,
        VaultRestoreOperationPathResolver pathResolver,
        ILogger<VaultRestoreTerminalCleanupExecutor> logger,
        IVaultRestoreCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(journalStore);
        ArgumentNullException.ThrowIfNull(pathResolver);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(checkpoint);

        _journalStore = journalStore;
        _pathResolver = pathResolver;
        _logger = logger;
        _checkpoint = checkpoint;
    }

    /// <summary>
    /// Resumes or completes cleanup for one durably terminal restore operation.
    /// </summary>
    /// <param name="journal">The authoritative Committed or RolledBack journal snapshot.</param>
    /// <param name="cancellationToken">Cancels inventory and deletion before metadata retirement.</param>
    /// <returns>A task representing terminal cleanup.</returns>
    /// <exception cref="InvalidDataException">
    /// The journal, operation inventory or filesystem state is invalid or unowned.
    /// </exception>
    /// <exception cref="IOException">
    /// A planned file or empty directory cannot be removed.
    /// </exception>
    internal async Task ExecuteAsync(
        VaultRestoreJournal journal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(journal);

        journal.Validate();
        VaultRestoreTerminalCleanupPlan.EnsureTerminalJournal(journal);
        cancellationToken.ThrowIfCancellationRequested();

        VaultRestoreOperationPaths paths =
            _pathResolver.Resolve(journal);

        VaultRestoreTerminalCleanupPlan? plan =
            await _journalStore.ReadTerminalCleanupPlanAsync(
                journal,
                cancellationToken).ConfigureAwait(false);

        plan ??= await CreateAndPersistPlanAsync(
                journal,
                paths,
                cancellationToken).ConfigureAwait(false);

        plan.Validate(journal);

        // A persisted plan is the only deletion authority after the first
        // removal. Missing entries are therefore accepted, but new or
        // changed filesystem entries are never adopted.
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

        // Metadata retirement is a single safety sequence. Do not allow
        // caller cancellation to interrupt it after filesystem cleanup.
        await _journalStore.RetireTerminalCleanupPlanAndJournalAsync(
            journal,
            plan,
            CancellationToken.None).ConfigureAwait(false);

        if (_logger.IsEnabled(LogLevel.Information))
        {
            _logger.LogInformation(
                "Terminal restore cleanup completed. OperationId: {OperationId}; Phase: {Phase}; EntryCount: {EntryCount}",
                journal.OperationId,
                journal.Phase,
                plan.Entries.Count);
        }
    }

    /// <summary>
    /// Builds and durably publishes the first cleanup plan before any deletion.
    /// </summary>
    private async Task<VaultRestoreTerminalCleanupPlan> CreateAndPersistPlanAsync(
        VaultRestoreJournal journal,
        VaultRestoreOperationPaths paths,
        CancellationToken cancellationToken)
    {
        var intent =
            VaultRestorePreparationIntent.Create(
                journal.OperationId,
                journal.CandidateDirectoryId,
                journal.PreviousCandidateDirectoryId,
                journal.PreviousBackupId,
                journal.CanonicalDatabaseSha256,
                journal.CreatedAtUtc);

        VaultRestorePreparationCandidateCleanupInventoryBuilder.CandidateInventoryResult candidateInventory =
            await VaultRestorePreparationCandidateCleanupInventoryBuilder.BuildWithManifestsAsync(
                intent,
                paths.RestoreStagingRoot,
                paths.RequestedCandidateDirectory,
                paths.PreviousCandidateDirectory,
                additionalAllowedDirectoryId: journal.OperationId,
                cancellationToken: cancellationToken).ConfigureAwait(false);

        if ((candidateInventory.RequestedManifest is not null &&
             candidateInventory.RequestedManifest.BackupId != journal.RequestedBackupId) ||
            (candidateInventory.PreviousManifest is not null &&
             candidateInventory.PreviousManifest.BackupId != journal.PreviousBackupId))
        {
            throw new InvalidDataException(
                "A terminal cleanup candidate manifest does not match its journal-reserved backup identity.");
        }

        IReadOnlyList<VaultRestorePreparationCleanupEntry> candidateEntries =
            candidateInventory.Entries;

        IReadOnlyList<VaultRestorePreparationCleanupEntry> rollbackEntries =
            await VaultRestorePreparationRollbackBackupCleanupInventoryBuilder.BuildAsync(
                intent,
                paths.RollbackBackupRoot,
                paths.RollbackBackupDestinationDirectory,
                cancellationToken).ConfigureAwait(false);

        List<VaultRestoreTerminalCleanupEntry> operationEntries =
            BuildOperationWorkspaceInventory(
                journal,
                paths,
                candidateInventory,
                cancellationToken);

        var entries =
            new List<VaultRestoreTerminalCleanupEntry>(
                candidateEntries.Count +
                rollbackEntries.Count +
                operationEntries.Count);

        foreach (VaultRestorePreparationCleanupEntry entry in candidateEntries)
        {
            entries.Add(
                new VaultRestoreTerminalCleanupEntry(
                    VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                    entry.RelativePath,
                    entry.IsDirectory));
        }

        foreach (VaultRestorePreparationCleanupEntry entry in rollbackEntries)
        {
            entries.Add(
                new VaultRestoreTerminalCleanupEntry(
                    VaultRestoreTerminalCleanupRoot.RollbackBackupRoot,
                    entry.RelativePath,
                    entry.IsDirectory));
        }

        entries.AddRange(operationEntries);

        List<VaultRestoreTerminalCleanupEntry> fingerprintedEntries =
            await CaptureFileFingerprintsAsync(
                paths,
                entries,
                cancellationToken).ConfigureAwait(false);

        var newPlan =
            VaultRestoreTerminalCleanupPlan.Create(
                journal,
                fingerprintedEntries,
                DateTimeOffset.UtcNow);

        await _journalStore.CreateTerminalCleanupPlanAsync(
            journal,
            newPlan,
            cancellationToken).ConfigureAwait(false);

        VaultRestoreTerminalCleanupPlan? persistedPlan =
            await _journalStore.ReadTerminalCleanupPlanAsync(
                journal,
                cancellationToken).ConfigureAwait(false);

        if (persistedPlan is null ||
            !HasSamePlanState(newPlan, persistedPlan))
        {
            throw new InvalidDataException(
                "The persisted terminal cleanup plan does not match the validated operation inventory.");
        }

        persistedPlan.Validate(journal);

        // The publication checkpoint is emitted only after the terminal plan
        // has been durably read back, compared and validated.
        await _checkpoint.ReachAsync(
            new VaultRestoreCheckpoint(
                VaultRestoreCheckpointKind.TerminalCleanupPlanPublished),
            cancellationToken).ConfigureAwait(false);

        return persistedPlan;
    }

    /// <summary>
    /// Inventories the operation workspace without traversing candidate or rollback roots.
    /// </summary>
    private static List<VaultRestoreTerminalCleanupEntry>
        BuildOperationWorkspaceInventory(
            VaultRestoreJournal journal,
            VaultRestoreOperationPaths paths,
            VaultRestorePreparationCandidateCleanupInventoryBuilder.CandidateInventoryResult candidateInventory,
            CancellationToken cancellationToken)
    {
        string fullRestoreStagingRoot =
            NormalizeDirectoryPath(paths.RestoreStagingRoot);

        string fullOperationDirectory =
            NormalizeDirectoryPath(paths.OperationDirectory);

        string expectedOperationDirectory =
            NormalizeDirectoryPath(
                Path.Combine(
                    fullRestoreStagingRoot,
                    journal.OperationId.ToString("N")));

        if (!PathsEqual(
                fullOperationDirectory,
                expectedOperationDirectory) ||
            !PathsEqual(
                Path.GetDirectoryName(fullOperationDirectory)
                    ?? string.Empty,
                fullRestoreStagingRoot) ||
            !string.Equals(
                Path.GetFileName(fullOperationDirectory),
                journal.OperationId.ToString("N"),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The restore operation workspace does not match its journal-reserved identity.");
        }

        Dictionary<Guid, VaultBackupComponentDescriptor> requestedDocuments =
            CreateDocumentDescriptorMap(candidateInventory.RequestedManifest);

        Dictionary<Guid, VaultBackupComponentDescriptor> previousDocuments =
            CreateDocumentDescriptorMap(candidateInventory.PreviousManifest);

        if (!TryGetAttributes(
                fullOperationDirectory,
                out FileAttributes operationAttributes))
        {
            return [];
        }

        EnsurePhysicalDirectory(
            fullOperationDirectory,
            operationAttributes);

        var entries =
            new List<VaultRestoreTerminalCleanupEntry>
            {
                new(
                    VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                    journal.OperationId.ToString("N"),
                    true)
            };

        foreach (string childPath in Directory.GetFileSystemEntries(
                     fullOperationDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            FileAttributes attributes =
                File.GetAttributes(childPath);

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The restore operation workspace contains a reparse-point entry.");
            }

            string childName =
                Path.GetFileName(childPath) ?? string.Empty;

            string relativePath =
                $"{journal.OperationId:N}/{childName}";

            bool isDirectory =
                (attributes & FileAttributes.Directory) != 0;

            if (OperationDirectoryNames.Contains(childName))
            {
                if (!isDirectory)
                {
                    throw new InvalidDataException(
                        "An operation document workspace is not a directory.");
                }

                EnsurePhysicalDirectory(
                    childPath,
                    attributes);

                entries.Add(
                    new VaultRestoreTerminalCleanupEntry(
                        VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                        relativePath,
                        true));

                bool isIncomingWorkspace =
                    string.Equals(
                        childName,
                        "Documents.incoming",
                        StringComparison.OrdinalIgnoreCase);

                IReadOnlyDictionary<Guid, VaultBackupComponentDescriptor> expectedDocuments =
                    string.Equals(
                        childName,
                        "Documents.previous",
                        StringComparison.OrdinalIgnoreCase)
                        ? previousDocuments
                        : requestedDocuments;

                AddWorkspaceDirectoryFiles(
                    childPath,
                    relativePath,
                    expectedDocuments,
                    allowCompactOrCanonicalNames: isIncomingWorkspace,
                    verifyManifestContent: !isIncomingWorkspace,
                    entries,
                    cancellationToken);

                continue;
            }

            if (OperationTemporaryFileNames.Contains(childName))
            {
                EnsureRegularFile(
                    childPath,
                    attributes);

                entries.Add(
                    new VaultRestoreTerminalCleanupEntry(
                        VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                        relativePath,
                        false));

                continue;
            }

            throw new InvalidDataException(
                "The restore operation workspace contains an entry not reserved by the terminal cleanup contract.");
        }

        return entries;
    }

    /// <summary>
    /// Creates a document-identity map from a validated candidate manifest.
    /// </summary>
    /// <param name="manifest">The validated candidate manifest, if available.</param>
    /// <returns>The document descriptors indexed by their authoritative document identities.</returns>
    /// <exception cref="InvalidDataException">The manifest contains an invalid or duplicate document identity.</exception>
    private static Dictionary<Guid, VaultBackupComponentDescriptor> CreateDocumentDescriptorMap(
        VaultBackupManifest? manifest)
    {
        var documents =
            new Dictionary<Guid, VaultBackupComponentDescriptor>();

        if (manifest is null)
        {
            return documents;
        }

        foreach (VaultBackupComponentDescriptor component in manifest.Components)
        {
            if (component.Kind != VaultBackupComponentKind.DocumentArtifact)
            {
                continue;
            }

            if (component.DocumentId is not Guid documentId ||
                documentId == Guid.Empty ||
                !documents.TryAdd(documentId, component))
            {
                throw new InvalidDataException(
                    "A validated candidate manifest contains a missing or duplicate document identity.");
            }
        }

        return documents;
    }

    /// <summary>
    /// Inventories only direct regular document files declared by the owning candidate manifest.
    /// </summary>
    /// <param name="directoryPath">The operation-owned document workspace.</param>
    /// <param name="parentRelativePath">The workspace path relative to the restore staging root.</param>
    /// <param name="expectedDocuments">The manifest document descriptors authorized for this workspace.</param>
    /// <param name="allowCompactOrCanonicalNames">Allows either N or D GUID filename forms for incoming partial copies.</param>
    /// <param name="verifyManifestContent">Requires complete file size and digest to match its manifest descriptor.</param>
    /// <param name="entries">Receives the validated cleanup entries.</param>
    /// <param name="cancellationToken">Cancels filesystem inventory construction.</param>
    /// <exception cref="InvalidDataException">A nested directory, reparse point, unmanifested document, or content mismatch is found.</exception>
    private static void AddWorkspaceDirectoryFiles(
        string directoryPath,
        string parentRelativePath,
        IReadOnlyDictionary<Guid, VaultBackupComponentDescriptor> expectedDocuments,
        bool allowCompactOrCanonicalNames,
        bool verifyManifestContent,
        List<VaultRestoreTerminalCleanupEntry> entries,
        CancellationToken cancellationToken)
    {
        var inventoriedDocumentIds =
            new HashSet<Guid>();

        foreach (string childPath in Directory.GetFileSystemEntries(directoryPath))
        {
            cancellationToken.ThrowIfCancellationRequested();

            FileAttributes attributes =
                File.GetAttributes(childPath);

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "An operation document workspace contains a reparse-point entry.");
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                throw new InvalidDataException(
                    "An operation document workspace contains an unexpected nested directory.");
            }

            string childName =
                Path.GetFileName(childPath) ?? string.Empty;

            if (string.IsNullOrWhiteSpace(childName) ||
                childName is "." or ".." ||
                childName.Contains('/') ||
                childName.Contains('\\') ||
                !string.Equals(
                    Path.GetExtension(childName),
                    ".dvault",
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "An operation document workspace contains an invalid document-artifact filename.");
            }

            string documentIdText =
                Path.GetFileNameWithoutExtension(childName);

            bool hasValidDocumentId =
                Guid.TryParseExact(documentIdText, "D", out Guid documentId) ||
                (allowCompactOrCanonicalNames &&
                 Guid.TryParseExact(documentIdText, "N", out documentId));

            if (!hasValidDocumentId ||
                documentId == Guid.Empty ||
                !expectedDocuments.TryGetValue(
                    documentId,
                    out VaultBackupComponentDescriptor? descriptor))
            {
                throw new InvalidDataException(
                    "An operation document workspace contains a document not declared by its validated candidate manifest.");
            }

            if (!inventoriedDocumentIds.Add(documentId))
            {
                throw new InvalidDataException(
                    "An operation document workspace contains more than one filename for the same document identity.");
            }

            EnsureRegularFile(
                childPath,
                attributes);

            if (verifyManifestContent)
            {
                EnsureWorkspaceFileMatchesManifest(
                    childPath,
                    descriptor,
                    cancellationToken);
            }

            entries.Add(
                new VaultRestoreTerminalCleanupEntry(
                    VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                    $"{parentRelativePath}/{childName}",
                    false));
        }
    }

    /// <summary>
    /// Verifies a complete preserved document artifact against its validated manifest descriptor.
    /// </summary>
    /// <param name="filePath">The document artifact to verify.</param>
    /// <param name="descriptor">The validated manifest descriptor.</param>
    /// <param name="cancellationToken">Cancels verification before and after hashing.</param>
    /// <exception cref="InvalidDataException">The file length or SHA-256 digest differs from its descriptor.</exception>
    private static void EnsureWorkspaceFileMatchesManifest(
        string filePath,
        VaultBackupComponentDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using var stream =
            new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.SequentialScan);

        if (stream.Length != descriptor.SizeBytes)
        {
            throw new InvalidDataException(
                "An operation document workspace file has a size different from its validated manifest descriptor.");
        }

        byte[] digest =
            SHA256.HashData(stream);

        string actualSha256 =
            Convert.ToHexString(digest);

        cancellationToken.ThrowIfCancellationRequested();

        if (!string.Equals(
                actualSha256,
                descriptor.Sha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "An operation document workspace file does not match its validated manifest digest.");
        }
    }
    /// <summary>
    /// Verifies a regular file against its immutable terminal cleanup fingerprint.
    /// </summary>
    /// <param name="filePath">The regular file to verify.</param>
    /// <param name="expectedSizeBytes">The size captured in the persisted cleanup plan.</param>
    /// <param name="expectedSha256">The SHA-256 digest captured in the persisted cleanup plan.</param>
    /// <param name="cancellationToken">Cancels verification before and after hashing.</param>
    private static void EnsureFileMatchesFingerprint(
        string filePath,
        long? expectedSizeBytes,
        string? expectedSha256,
        CancellationToken cancellationToken)
    {
        if (expectedSizeBytes is null ||
            expectedSizeBytes < 0 ||
            !VaultRestoreDatabaseFingerprint.IsValidSha256(
                expectedSha256 ?? string.Empty))
        {
            throw new InvalidDataException(
                "A terminal cleanup file has no valid persisted fingerprint.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        using var stream =
            new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.SequentialScan);

        if (stream.Length != expectedSizeBytes.Value)
        {
            throw new InvalidDataException(
                "A terminal cleanup file has a size different from its persisted fingerprint.");
        }

        byte[] digest =
            SHA256.HashData(stream);

        string actualSha256 =
            Convert.ToHexString(digest);

        if (stream.Length != expectedSizeBytes.Value)
        {
            throw new InvalidDataException(
                "A terminal cleanup file changed length while its fingerprint was being verified.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        if (!string.Equals(
                actualSha256,
                expectedSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A terminal cleanup file does not match its persisted SHA-256 fingerprint.");
        }
    }

    /// <summary>
    /// Compares the complete immutable identity and ordered inventory of two plans.
    /// </summary>
    private static bool HasSamePlanState(
        VaultRestoreTerminalCleanupPlan first,
        VaultRestoreTerminalCleanupPlan second)
    {
        return
            first.FormatVersion == second.FormatVersion &&
            first.OperationId == second.OperationId &&
            first.RequestedBackupId == second.RequestedBackupId &&
            first.CandidateDirectoryId == second.CandidateDirectoryId &&
            first.PreviousBackupId == second.PreviousBackupId &&
            first.PreviousCandidateDirectoryId == second.PreviousCandidateDirectoryId &&
            string.Equals(
                first.VaultIdentity,
                second.VaultIdentity,
                StringComparison.Ordinal) &&
            string.Equals(
                first.CanonicalDatabaseSha256,
                second.CanonicalDatabaseSha256,
                StringComparison.OrdinalIgnoreCase) &&
            string.Equals(
                first.RequestedCandidateDatabaseSha256,
                second.RequestedCandidateDatabaseSha256,
                StringComparison.OrdinalIgnoreCase) &&
            string.Equals(
                first.PreviousCandidateDatabaseSha256,
                second.PreviousCandidateDatabaseSha256,
                StringComparison.OrdinalIgnoreCase) &&
            first.Phase == second.Phase &&
            first.JournalCreatedAtUtc == second.JournalCreatedAtUtc &&
            first.JournalUpdatedAtUtc == second.JournalUpdatedAtUtc &&
            first.CreatedAtUtc == second.CreatedAtUtc &&
            first.Entries.SequenceEqual(second.Entries);
    }

    /// <summary>
    /// Captures immutable size and SHA-256 fingerprints for every planned regular file.
    /// </summary>
    /// <param name="paths">The operation-owned filesystem roots.</param>
    /// <param name="entries">The validated candidate, rollback and operation inventory.</param>
    /// <param name="cancellationToken">Cancels file fingerprint capture.</param>
    /// <returns>The inventory with size and digest metadata attached to every regular file.</returns>
    private static async Task<List<VaultRestoreTerminalCleanupEntry>>
        CaptureFileFingerprintsAsync(
            VaultRestoreOperationPaths paths,
            List<VaultRestoreTerminalCleanupEntry> entries,
            CancellationToken cancellationToken)
    {
        var fingerprintedEntries =
            new List<VaultRestoreTerminalCleanupEntry>(entries.Count);

        foreach (VaultRestoreTerminalCleanupEntry entry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (entry.IsDirectory)
            {
                fingerprintedEntries.Add(entry);
                continue;
            }

            string fullPath =
                ResolveEntryPath(
                    GetRootPath(paths, entry.Root),
                    entry.RelativePath);

            if (!TryGetAttributes(fullPath, out FileAttributes attributes))
            {
                throw new InvalidDataException(
                    "A terminal cleanup file disappeared before its fingerprint could be captured.");
            }

            EnsureRegularFile(
                fullPath,
                attributes);

            await using var stream =
                new FileStream(
                    fullPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 81920,
                    FileOptions.Asynchronous | FileOptions.SequentialScan);

            long sizeBytes = stream.Length;

            byte[] digest =
                await SHA256.HashDataAsync(
                    stream,
                    cancellationToken).ConfigureAwait(false);

            if (stream.Length != sizeBytes)
            {
                throw new InvalidDataException(
                    "A terminal cleanup file changed length while its fingerprint was being captured.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            fingerprintedEntries.Add(
                entry with
                {
                    SizeBytes = sizeBytes,
                    Sha256 = Convert.ToHexString(digest)
                });
        }

        return fingerprintedEntries;
    }

    /// <summary>
    /// Verifies that each current filesystem entry is represented by the
    /// persisted plan. Missing planned entries are accepted for crash resume.
    /// </summary>
    private static void EnsureFilesystemMatchesPlan(
        VaultRestoreOperationPaths paths,
        VaultRestoreTerminalCleanupPlan plan,
        CancellationToken cancellationToken)
    {
        foreach (VaultRestoreTerminalCleanupRoot root in
                 Enum.GetValues<VaultRestoreTerminalCleanupRoot>())
        {
            cancellationToken.ThrowIfCancellationRequested();

            string rootPath =
                GetRootPath(paths, root);

            if (!TryGetAttributes(rootPath, out FileAttributes attributes))
            {
                continue;
            }

            EnsurePhysicalDirectory(
                rootPath,
                attributes);

            Dictionary<string, List<ExpectedChild>> expectedChildren =
                CreateExpectedChildren(plan, root);

            ValidateDirectoryContents(
                rootPath,
                string.Empty,
                expectedChildren,
                cancellationToken);
        }
    }

    /// <summary>
    /// Indexes planned entries by their immediate parent directory.
    /// </summary>
    private static Dictionary<string, List<ExpectedChild>> CreateExpectedChildren(
        VaultRestoreTerminalCleanupPlan plan,
        VaultRestoreTerminalCleanupRoot root)
    {
        var childrenByParent =
            new Dictionary<string, List<ExpectedChild>>(
                StringComparer.OrdinalIgnoreCase);

        foreach (VaultRestoreTerminalCleanupEntry entry in plan.Entries)
        {
            if (entry.Root != root)
            {
                continue;
            }

            string[] segments =
                entry.RelativePath.Split('/');

            string childName =
                segments[^1];

            string parentPath =
                segments.Length == 1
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
                    entry.IsDirectory,
                    entry.SizeBytes,
                    entry.Sha256));
        }

        return childrenByParent;
    }

    /// <summary>
    /// Recursively rejects entries not represented by the persisted plan.
    /// </summary>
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

            string name =
                Path.GetFileName(currentPath) ?? string.Empty;

            ExpectedChild? expectedChild =
                expectedChildren.FirstOrDefault(
                    child => string.Equals(
                        child.Name,
                        name,
                        StringComparison.OrdinalIgnoreCase)) ?? throw new InvalidDataException(
                    "A terminal restore cleanup directory contains an entry absent from its persisted plan.");
            FileAttributes attributes =
                File.GetAttributes(currentPath);

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "A terminal restore cleanup entry is an unsupported reparse point.");
            }

            bool isDirectory =
                (attributes & FileAttributes.Directory) != 0;

            if (isDirectory != expectedChild.IsDirectory)
            {
                throw new InvalidDataException(
                    "A terminal restore cleanup entry has a filesystem type different from its persisted plan.");
            }

            string relativePath =
                string.IsNullOrEmpty(parentRelativePath)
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

                EnsureFileMatchesFingerprint(
                    currentPath,
                    expectedChild.SizeBytes,
                    expectedChild.Sha256,
                    cancellationToken);
            }
        }
    }

    /// <summary>
    /// Deletes only files and empty directories authorized by the persisted plan.
    /// </summary>
    private async Task DeletePlanEntriesAsync(
        VaultRestoreOperationPaths paths,
        VaultRestoreTerminalCleanupPlan plan,
        CancellationToken cancellationToken)
    {
        // Carry the original immutable plan index through deterministic sorting.
        (VaultRestoreTerminalCleanupEntry Entry, int OriginalIndex)[] deletionOrder =
            [.. plan.Entries
                .Select((entry, index) => (Entry: entry, OriginalIndex: index))
                .OrderByDescending(
                    item => GetPathDepth(item.Entry.RelativePath))
                .ThenBy(item => item.Entry.IsDirectory)
                .ThenBy(item => item.Entry.Root)
                .ThenBy(
                    item => item.Entry.RelativePath,
                    StringComparer.OrdinalIgnoreCase)
                .ThenBy(
                    item => item.Entry.RelativePath,
                    StringComparer.Ordinal)];

        foreach ((VaultRestoreTerminalCleanupEntry Entry, int OriginalIndex) in deletionOrder)
        {
            VaultRestoreTerminalCleanupEntry entry = Entry;
            cancellationToken.ThrowIfCancellationRequested();

            string fullPath =
                ResolveEntryPath(
                    GetRootPath(paths, entry.Root),
                    entry.RelativePath);

            if (!TryGetAttributes(fullPath, out FileAttributes attributes))
            {
                // A missing entry is a completed deletion from an earlier
                // execution of the same immutable persisted plan.
                continue;
            }

            if (entry.IsDirectory)
            {
                EnsurePhysicalDirectory(
                    fullPath,
                    attributes);

                // Never recursively delete. Newly introduced or unplanned
                // content must remain untouched and cause the operation to fail.
                Directory.Delete(
                    fullPath,
                    recursive: false);
            }
            else
            {
                EnsureRegularFile(
                    fullPath,
                    attributes);

                EnsureFileMatchesFingerprint(
                    fullPath,
                    entry.SizeBytes,
                    entry.Sha256,
                    cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();

                File.Delete(fullPath);
            }

            if (TryGetAttributes(fullPath, out _))
            {
                throw new IOException(
                    "A planned terminal restore cleanup entry remains after its deletion was attempted.");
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
    /// Verifies every planned entry is absent and both shared roots are empty or missing.
    /// </summary>
    private static void VerifyCleanupCompleted(
        VaultRestoreOperationPaths paths,
        VaultRestoreTerminalCleanupPlan plan)
    {
        foreach (VaultRestoreTerminalCleanupEntry entry in plan.Entries)
        {
            string fullPath =
                ResolveEntryPath(
                    GetRootPath(paths, entry.Root),
                    entry.RelativePath);

            if (TryGetAttributes(fullPath, out _))
            {
                throw new IOException(
                    "A planned terminal restore cleanup entry remains after execution.");
            }
        }

        foreach (VaultRestoreTerminalCleanupRoot root in
                 Enum.GetValues<VaultRestoreTerminalCleanupRoot>())
        {
            string rootPath =
                GetRootPath(paths, root);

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
                    "A terminal restore cleanup root contains an entry after planned cleanup.");
            }
        }
    }

    /// <summary>
    /// Resolves a plan root to its operation-specific shared filesystem root.
    /// </summary>
    private static string GetRootPath(
        VaultRestoreOperationPaths paths,
        VaultRestoreTerminalCleanupRoot root)
    {
        return root switch
        {
            VaultRestoreTerminalCleanupRoot.RestoreStagingRoot =>
                paths.RestoreStagingRoot,

            VaultRestoreTerminalCleanupRoot.RollbackBackupRoot =>
                paths.RollbackBackupRoot,

            _ => throw new InvalidDataException(
                "The terminal cleanup plan contains an unsupported filesystem root.")
        };
    }

    /// <summary>
    /// Resolves a validated relative path and enforces containment beneath its root.
    /// </summary>
    private static string ResolveEntryPath(
        string rootPath,
        string relativePath)
    {
        string fullRoot =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(rootPath));

        string fullPath =
            Path.GetFullPath(
                Path.Combine(
                    fullRoot,
                    relativePath.Replace(
                        '/',
                        Path.DirectorySeparatorChar)));

        string rootPrefix =
            fullRoot + Path.DirectorySeparatorChar;

        if (!fullPath.StartsWith(
                rootPrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A terminal cleanup entry resolves outside its authorized filesystem root.");
        }

        return fullPath;
    }

    /// <summary>
    /// Normalizes a directory path without retaining a trailing separator.
    /// </summary>
    private static string NormalizeDirectoryPath(string path)
    {
        return Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(path));
    }

    /// <summary>
    /// Compares normalized paths using Windows path semantics.
    /// </summary>
    private static bool PathsEqual(
        string first,
        string second)
    {
        return string.Equals(
            NormalizeDirectoryPath(first),
            NormalizeDirectoryPath(second),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Computes the number of path segments in one plan entry.
    /// </summary>
    private static int GetPathDepth(string relativePath)
    {
        return relativePath.Count(character => character == '/') + 1;
    }

    /// <summary>
    /// Reads filesystem attributes while treating a missing path as already removed.
    /// </summary>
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
    private static void EnsurePhysicalDirectory(
        string path,
        FileAttributes attributes)
    {
        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A terminal cleanup directory is not a supported physical directory.");
        }

        string fullPath =
            NormalizeDirectoryPath(path);

        string physicalPath =
            CanonicalVaultDirectoryResolver.ResolveDirectory(fullPath);

        if (!string.Equals(
                fullPath,
                physicalPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A terminal cleanup directory resolves through an unsupported filesystem alias.");
        }
    }

    /// <summary>
    /// Requires an existing regular file without a directory or reparse-point attribute.
    /// </summary>
    private static void EnsureRegularFile(
        string path,
        FileAttributes attributes)
    {
        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A terminal cleanup file is not a supported regular file.");
        }

        // Re-read the attributes so a path replacement during inspection
        // cannot silently turn the file into a directory or reparse point.
        FileAttributes currentAttributes =
            File.GetAttributes(path);

        if ((currentAttributes & FileAttributes.Directory) != 0 ||
            (currentAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A terminal cleanup file changed into an unsupported filesystem entry.");
        }
    }

    private sealed record ExpectedChild(
        string Name,
        bool IsDirectory,
        long? SizeBytes,
        string? Sha256);
}
