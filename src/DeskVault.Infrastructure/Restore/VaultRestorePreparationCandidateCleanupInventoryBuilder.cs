using DeskVault.Infrastructure.Backup;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Builds a validated, non-destructive inventory of the two candidate
/// directories reserved by an interrupted restore preparation.
/// </summary>
/// <remarks>
/// The returned entries are not a cleanup authorization until they are
/// bound into a persisted VaultRestorePreparationCleanupPlan.
///
/// Candidate ownership evidence is interpreted according to the actual
/// staging publication order:
/// - the ownership record precedes component directories;
/// - the manifest precedes component copies;
/// - the ownership record is retired after all copies complete;
/// - database initialization and migration happen after marker retirement.
///
/// This builder never deletes or adopts filesystem entries.
/// </remarks>
internal static class VaultRestorePreparationCandidateCleanupInventoryBuilder
{
    private const long MaximumManifestBytes =
        16L * 1024 * 1024;

    private const long MaximumOwnershipRecordBytes =
        4096;

    private const string ManifestFileName =
        VaultBackupStagedSetValidator.ManifestFileName;

    private const string CandidateOwnershipFileName =
        VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName;

    private const string CandidateTemporaryOwnershipFileName =
        VaultRestoreCandidateStagingOwnershipRecord.TemporaryOwnershipFileName;

    private static readonly string[] ComponentDirectoryNames =
    [
        "Database",
        "Documents",
        "Security"
    ];

    private static readonly string[] DatabaseSidecarRelativePaths =
    [
        $"{VaultBackupComponentPaths.DatabaseSnapshot}-wal",
        $"{VaultBackupComponentPaths.DatabaseSnapshot}-shm",
        $"{VaultBackupComponentPaths.DatabaseSnapshot}-journal"
    ];

    private static readonly JsonSerializerOptions CandidateOwnershipSerializerOptions =
        new()
        {
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 16
        };

    /// <summary>
    /// Builds the exact candidate entries authorized for later cleanup.
    /// </summary>
    /// <param name="intent">
    /// The durable preparation intent reserving both candidate identities.
    /// </param>
    /// <param name="restoreStagingRoot">
    /// The shared .DeskVault-Restore directory.
    /// </param>
    /// <param name="requestedCandidateDirectory">
    /// The path derived from the requested candidate identity.
    /// </param>
    /// <param name="previousCandidateDirectory">
    /// The path derived from the previous candidate identity.
    /// </param>
    /// <param name="additionalAllowedDirectoryId">
    /// An optional operation directory identity permitted at the shared staging root.
    /// It must match the operation reserved by the preparation intent.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels inventory construction.
    /// </param>
    /// <returns>
    /// A deterministic collection of validated candidate cleanup entries.
    /// </returns>
    /// <summary>
    /// Builds candidate cleanup entries while retaining any validated candidate manifests.
    /// </summary>
    /// <param name="intent">The durable preparation intent reserving both candidate identities.</param>
    /// <param name="restoreStagingRoot">The shared restore-staging directory.</param>
    /// <param name="requestedCandidateDirectory">The requested candidate directory.</param>
    /// <param name="previousCandidateDirectory">The previous candidate directory.</param>
    /// <param name="additionalAllowedDirectoryId">An optional operation directory identity permitted at the staging root.</param>
    /// <param name="cancellationToken">Cancels inventory construction.</param>
    /// <returns>The validated candidate cleanup entries.</returns>
    internal static async Task<IReadOnlyList<VaultRestorePreparationCleanupEntry>>
        BuildAsync(
            VaultRestorePreparationIntent intent,
            string restoreStagingRoot,
            string requestedCandidateDirectory,
            string previousCandidateDirectory,
            Guid? additionalAllowedDirectoryId = null,
            CancellationToken cancellationToken = default)
    {
        CandidateInventoryResult inventory =
            await BuildWithManifestsAsync(
                intent,
                restoreStagingRoot,
                requestedCandidateDirectory,
                previousCandidateDirectory,
                additionalAllowedDirectoryId: additionalAllowedDirectoryId,
                cancellationToken: cancellationToken).ConfigureAwait(false);

        return inventory.Entries;
    }

    internal static async Task<CandidateInventoryResult>
        BuildWithManifestsAsync(
            VaultRestorePreparationIntent intent,
            string restoreStagingRoot,
            string requestedCandidateDirectory,
            string previousCandidateDirectory,
            Guid? additionalAllowedDirectoryId = null,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentException.ThrowIfNullOrWhiteSpace(restoreStagingRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(requestedCandidateDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(previousCandidateDirectory);

        intent.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        if (additionalAllowedDirectoryId is Guid additionalId &&
            (additionalId == Guid.Empty ||
             additionalId != intent.OperationId))
        {
            throw new ArgumentException(
                "An additional cleanup directory must match the operation reserved by the preparation intent.",
                nameof(additionalAllowedDirectoryId));
        }

        string fullRestoreStagingRoot =
            NormalizeDirectoryPath(restoreStagingRoot);

        string fullRequestedCandidateDirectory =
            NormalizeDirectoryPath(requestedCandidateDirectory);

        string fullPreviousCandidateDirectory =
            NormalizeDirectoryPath(previousCandidateDirectory);

        ValidateReservedCandidatePath(
            fullRestoreStagingRoot,
            fullRequestedCandidateDirectory,
            intent.RequestedCandidateDirectoryId);

        ValidateReservedCandidatePath(
            fullRestoreStagingRoot,
            fullPreviousCandidateDirectory,
            intent.PreviousCandidateDirectoryId);

        if (string.Equals(
                fullRequestedCandidateDirectory,
                fullPreviousCandidateDirectory,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The requested and previous candidate paths must be distinct.");
        }

        var entries =
            new List<VaultRestorePreparationCleanupEntry>();

        if (!TryGetAttributes(
                fullRestoreStagingRoot,
                out FileAttributes restoreRootAttributes))
        {
            return new CandidateInventoryResult([], null, null);
        }

        EnsurePhysicalDirectory(
            fullRestoreStagingRoot,
            restoreRootAttributes);

        // The shared staging root is not itself cleanup-owned by this
        // operation. It may contain the two candidate directories reserved
        // by the durable preparation intent and, when explicitly supplied,
        // the operation directory. The operation directory is inventoried
        // separately by terminal cleanup.
        string[] rootEntries =
            Directory.GetFileSystemEntries(
                fullRestoreStagingRoot);

        var allowedCandidateNames =
            new HashSet<string>(
                StringComparer.OrdinalIgnoreCase)
            {
                intent.RequestedCandidateDirectoryId.ToString("N"),
                intent.PreviousCandidateDirectoryId.ToString("N")
            };

        if (additionalAllowedDirectoryId is Guid operationDirectoryId)
        {
            allowedCandidateNames.Add(
                operationDirectoryId.ToString("N"));
        }

        foreach (string rootEntry in rootEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            FileAttributes attributes =
                File.GetAttributes(rootEntry);

            if ((attributes & FileAttributes.ReparsePoint) != 0 ||
                (attributes & FileAttributes.Directory) == 0)
            {
                throw new InvalidDataException(
                    "The restore staging root contains an unexpected non-directory or reparse-point entry.");
            }

            string entryName =
                Path.GetFileName(rootEntry) ?? string.Empty;

            if (!allowedCandidateNames.Contains(entryName))
            {
                throw new InvalidDataException(
                    "The restore staging root contains a candidate directory not reserved by the preparation intent.");
            }
        }

        VaultBackupManifest? requestedManifest =
            await AddCandidateInventoryAsync(
                intent,
                fullRequestedCandidateDirectory,
                intent.RequestedCandidateDirectoryId,
                isPreviousCandidate: false,
                entries,
                cancellationToken).ConfigureAwait(false);

        VaultBackupManifest? previousManifest =
            await AddCandidateInventoryAsync(
                intent,
                fullPreviousCandidateDirectory,
                intent.PreviousCandidateDirectoryId,
                isPreviousCandidate: true,
                entries,
                cancellationToken).ConfigureAwait(false);

        VaultRestorePreparationCleanupEntry[] orderedEntries =
            [.. entries
                .OrderBy(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.RelativePath, StringComparer.Ordinal)];

        return new CandidateInventoryResult(Array.AsReadOnly(orderedEntries), requestedManifest, previousManifest);
    }

    /// <summary>
    /// Validates and inventories one reserved candidate directory.
    /// </summary>
    private static async Task<VaultBackupManifest?> AddCandidateInventoryAsync(
        VaultRestorePreparationIntent intent,
        string candidateDirectory,
        Guid candidateDirectoryId,
        bool isPreviousCandidate,
        List<VaultRestorePreparationCleanupEntry> entries,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!TryGetAttributes(
                candidateDirectory,
                out FileAttributes candidateAttributes))
        {
            return null;
        }

        EnsurePhysicalDirectory(
            candidateDirectory,
            candidateAttributes);

        CandidateTree tree =
            ReadCandidateTree(
                candidateDirectory,
                cancellationToken);

        // The candidate directory is created exclusively after its identity
        // has been reserved in the durable preparation intent. A process may
        // terminate between directory creation and ownership-marker creation.
        // An entirely empty reserved directory therefore has no component
        // content to adopt or destroy.
        if (!tree.HasOwnershipRecord &&
            !tree.HasManifest &&
            tree.RootFiles.Count == 0 &&
            tree.ComponentDirectories.Count == 0 &&
            tree.ComponentFiles.Count == 0)
        {
            AddDirectoryEntry(
                entries,
                candidateDirectoryId.ToString("N"));

            return null;
        }

        // The ownership record is first created under a fixed temporary name.
        // Until the same-directory rename publishes the final marker, the only
        // state authorized for cleanup is that exact temporary file by itself
        // beneath the candidate directory reserved in the durable intent.
        if (tree.HasTemporaryOwnershipRecord)
        {
            if (tree.HasOwnershipRecord ||
                tree.HasManifest ||
                tree.RootFiles.Count != 1 ||
                tree.ComponentDirectories.Count != 0 ||
                tree.ComponentFiles.Count != 0)
            {
                throw new InvalidDataException(
                    "A temporary candidate ownership marker is accompanied by content outside its narrowly reserved publication state.");
            }

            string temporaryOwnershipRecordPath =
                Path.Combine(
                    candidateDirectory,
                    CandidateTemporaryOwnershipFileName);

            long temporaryOwnershipRecordBytes =
                new FileInfo(temporaryOwnershipRecordPath).Length;

            if (temporaryOwnershipRecordBytes > MaximumOwnershipRecordBytes)
            {
                throw new InvalidDataException(
                    "The temporary candidate ownership marker exceeds its supported size boundary.");
            }

            AddDirectoryEntry(
                entries,
                candidateDirectoryId.ToString("N"));

            AddFileEntry(
                entries,
                $"{candidateDirectoryId:N}/{CandidateTemporaryOwnershipFileName}");

            return null;
        }

        VaultRestoreCandidateStagingOwnershipRecord? ownershipRecord = null;

        if (tree.HasOwnershipRecord)
        {
            ownershipRecord =
                await ReadCandidateOwnershipRecordAsync(
                    Path.Combine(
                        candidateDirectory,
                        CandidateOwnershipFileName),
                    cancellationToken).ConfigureAwait(false);

            if (ownershipRecord.CandidateDirectoryId != candidateDirectoryId)
            {
                throw new InvalidDataException(
                    "The candidate ownership record does not match its reserved candidate-directory identity.");
            }

            if (isPreviousCandidate &&
                ownershipRecord.BackupId != intent.PreviousBackupId)
            {
                throw new InvalidDataException(
                    "The previous candidate ownership record does not match the reserved rollback backup identity.");
            }
        }

        ManifestReadResult manifestResult =
            tree.HasManifest
                ? await TryReadManifestAsync(
                    Path.Combine(
                        candidateDirectory,
                        ManifestFileName),
                    cancellationToken).ConfigureAwait(false)
                : ManifestReadResult.Absent;

        if (ownershipRecord is not null)
        {
            await ValidateMarkerPresentCandidateAsync(
                intent,
                isPreviousCandidate,
                ownershipRecord,
                tree,
                manifestResult,
                cancellationToken).ConfigureAwait(false);
        }
        else
        {
            await ValidateMarkerRetiredCandidateAsync(
                intent,
                isPreviousCandidate,
                tree,
                manifestResult,
                cancellationToken).ConfigureAwait(false);
        }

        AddDirectoryEntry(
            entries,
            candidateDirectoryId.ToString("N"));

        foreach (string directoryName in tree.ComponentDirectories.OrderBy(
                     value => value,
                     StringComparer.Ordinal))
        {
            AddDirectoryEntry(
                entries,
                $"{candidateDirectoryId:N}/{directoryName}");
        }

        if (tree.HasOwnershipRecord)
        {
            AddFileEntry(
                entries,
                $"{candidateDirectoryId:N}/{CandidateOwnershipFileName}");
        }

        if (tree.HasManifest)
        {
            AddFileEntry(
                entries,
                $"{candidateDirectoryId:N}/{ManifestFileName}");
        }

        foreach (CandidateFile file in tree.ComponentFiles)
        {
            AddFileEntry(
                entries,
                $"{candidateDirectoryId:N}/{file.RelativePath}");
        }

        return manifestResult.IsValid
            ? manifestResult.Manifest
            : null;
    }

    /// <summary>
    /// Validates a candidate whose ownership marker has not yet been retired.
    /// </summary>
    private static async Task ValidateMarkerPresentCandidateAsync(
        VaultRestorePreparationIntent intent,
        bool isPreviousCandidate,
        VaultRestoreCandidateStagingOwnershipRecord ownershipRecord,
        CandidateTree tree,
        ManifestReadResult manifestResult,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (isPreviousCandidate &&
            ownershipRecord.BackupId != intent.PreviousBackupId)
        {
            throw new InvalidDataException(
                "The previous candidate does not belong to the rollback backup reserved by the preparation intent.");
        }

        if (!tree.HasManifest)
        {
            // The candidate stager writes the manifest before it copies
            // any manifest-declared component.
            if (tree.ComponentFiles.Count != 0)
            {
                throw new InvalidDataException(
                    "A candidate contains component files without its staging manifest.");
            }

            return;
        }

        // The manifest is created after all three component directories.
        if (!HasExactComponentDirectories(tree))
        {
            throw new InvalidDataException(
                "A candidate with a manifest does not contain the complete canonical component-directory set.");
        }

        if (!manifestResult.IsValid ||
            manifestResult.Manifest is null)
        {
            // A process may stop while writing the manifest. At this point
            // no component copy can have started because the stager writes
            // and flushes the complete manifest before copying components.
            if (tree.ComponentFiles.Count != 0)
            {
                throw new InvalidDataException(
                    "A candidate contains component files beside an invalid or incomplete manifest.");
            }

            return;
        }

        VaultBackupManifest manifest =
            manifestResult.Manifest;

        if (manifest.BackupId != ownershipRecord.BackupId)
        {
            throw new InvalidDataException(
                "The candidate manifest does not match the backup identity in its ownership record.");
        }

        ValidateCandidateBackupIdentity(
            intent,
            manifest.BackupId,
            isPreviousCandidate);

        HashSet<string> expectedComponentFiles =
            new(
                manifest.Components.Select(component => component.RelativePath),
                StringComparer.Ordinal);

        foreach (CandidateFile file in tree.ComponentFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // While the marker exists, component copies may be incomplete.
            // Their paths must nevertheless be declared by the validated
            // manifest. Database sidecars cannot be present before the
            // ownership marker is retired and database initialization begins.
            if (!expectedComponentFiles.Contains(file.RelativePath))
            {
                throw new InvalidDataException(
                    "The candidate contains a file outside its validated manifest inventory.");
            }
        }
    }

    /// <summary>
    /// Validates a candidate whose ownership marker has already been retired.
    /// </summary>
    private static async Task ValidateMarkerRetiredCandidateAsync(
        VaultRestorePreparationIntent intent,
        bool isPreviousCandidate,
        CandidateTree tree,
        ManifestReadResult manifestResult,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!tree.HasManifest)
        {
            throw new InvalidDataException(
                "A candidate without an ownership record must retain its manifest.");
        }

        if (!manifestResult.IsValid ||
            manifestResult.Manifest is null)
        {
            throw new InvalidDataException(
                "A candidate without an ownership record has an invalid manifest.");
        }

        VaultBackupManifest manifest =
            manifestResult.Manifest;

        ValidateCandidateBackupIdentity(
            intent,
            manifest.BackupId,
            isPreviousCandidate);

        if (!HasExactComponentDirectories(tree))
        {
            throw new InvalidDataException(
                "A marker-retired candidate does not contain the canonical component-directory set.");
        }

        HashSet<string> expectedComponentFiles =
            new(
                manifest.Components.Select(component => component.RelativePath),
                StringComparer.Ordinal);

        HashSet<string> expectedFiles =
            new(expectedComponentFiles, StringComparer.Ordinal)
            {
                ManifestFileName
            };

        HashSet<string> actualFiles =
            new(
                tree.ComponentFiles.Select(file => file.RelativePath),
                StringComparer.Ordinal)
            {
                ManifestFileName
            };

        if (!expectedFiles.IsSubsetOf(actualFiles))
        {
            throw new InvalidDataException(
                "A marker-retired candidate is missing one or more manifest-declared component files.");
        }

        foreach (string actualFile in actualFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (expectedFiles.Contains(actualFile))
            {
                continue;
            }

            if (!DatabaseSidecarRelativePaths.Contains(
                    actualFile,
                    StringComparer.Ordinal))
            {
                throw new InvalidDataException(
                    "A marker-retired candidate contains an unexpected file.");
            }
        }

        // The database may have been opened and migrated after the ownership
        // marker was retired. Its original manifest hash is therefore not
        // applicable. The database must still be a regular non-empty file.
        VaultBackupComponentDescriptor databaseComponent =
            manifest.Components.Single(
                component =>
                    component.Kind == VaultBackupComponentKind.DatabaseSnapshot);

        CandidateFile databaseFile =
            tree.ComponentFiles.SingleOrDefault(
                file => string.Equals(
                    file.RelativePath,
                    databaseComponent.RelativePath,
                    StringComparison.Ordinal))
            ?? throw new InvalidDataException(
                "The marker-retired candidate database is missing.");

        var databaseInfo =
            new FileInfo(databaseFile.FullPath);

        if (databaseInfo.Length <= 0)
        {
            throw new InvalidDataException(
                "The marker-retired candidate database is empty.");
        }

        // All non-database components remain bound to their manifest hashes.
        foreach (VaultBackupComponentDescriptor component in manifest.Components)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (component.Kind == VaultBackupComponentKind.DatabaseSnapshot)
            {
                continue;
            }

            CandidateFile componentFile =
                tree.ComponentFiles.Single(
                    file => string.Equals(
                        file.RelativePath,
                        component.RelativePath,
                        StringComparison.Ordinal));

            await VerifyNonDatabaseComponentAsync(
                componentFile.FullPath,
                component,
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Reads the candidate's direct component directories and files.
    /// Nested directories and unrecognized root entries fail closed.
    /// </summary>
    private static CandidateTree ReadCandidateTree(
        string candidateDirectory,
        CancellationToken cancellationToken)
    {
        var rootFiles =
            new HashSet<string>(
                StringComparer.Ordinal);

        var componentDirectories =
            new HashSet<string>(
                StringComparer.Ordinal);

        var componentFiles =
            new List<CandidateFile>();

        foreach (string entryPath in Directory.EnumerateFileSystemEntries(
                     candidateDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();

            FileAttributes attributes =
                File.GetAttributes(entryPath);

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The candidate contains an unsupported reparse point.");
            }

            string entryName =
                Path.GetFileName(entryPath) ?? string.Empty;

            if (string.IsNullOrWhiteSpace(entryName))
            {
                throw new InvalidDataException(
                    "The candidate contains an invalid filesystem entry name.");
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                if (!ComponentDirectoryNames.Contains(
                        entryName,
                        StringComparer.Ordinal))
                {
                    throw new InvalidDataException(
                        "The candidate contains an unexpected component directory.");
                }

                if (!componentDirectories.Add(entryName))
                {
                    throw new InvalidDataException(
                        "The candidate contains a duplicate component directory.");
                }

                EnsurePhysicalDirectory(
                    entryPath,
                    attributes);

                foreach (string componentEntryPath in Directory.EnumerateFileSystemEntries(
                             entryPath))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    FileAttributes componentAttributes =
                        File.GetAttributes(componentEntryPath);

                    if ((componentAttributes & FileAttributes.ReparsePoint) != 0 ||
                        (componentAttributes & FileAttributes.Directory) != 0)
                    {
                        throw new InvalidDataException(
                            "Candidate component directories cannot contain nested directories or reparse points.");
                    }

                    string componentFileName =
                        Path.GetFileName(componentEntryPath) ?? string.Empty;

                    if (string.IsNullOrWhiteSpace(componentFileName))
                    {
                        throw new InvalidDataException(
                            "The candidate contains an invalid component filename.");
                    }

                    componentFiles.Add(
                        new CandidateFile(
                            $"{entryName}/{componentFileName}",
                            componentEntryPath));
                }

                continue;
            }

            EnsureRegularFile(
                entryPath,
                attributes);

            if (entryName is not ManifestFileName and
                not CandidateOwnershipFileName and
                not CandidateTemporaryOwnershipFileName)
            {
                throw new InvalidDataException(
                    "The candidate contains an unexpected root-level file.");
            }

            if (!rootFiles.Add(entryName))
            {
                throw new InvalidDataException(
                    "The candidate contains a duplicate root-level file.");
            }
        }

        return new CandidateTree(
            rootFiles.Contains(CandidateOwnershipFileName),
            rootFiles.Contains(CandidateTemporaryOwnershipFileName),
            rootFiles.Contains(ManifestFileName),
            rootFiles,
            componentDirectories,
            componentFiles);
    }

    /// <summary>
    /// Reads and validates the candidate ownership marker.
    /// </summary>
    private static async Task<VaultRestoreCandidateStagingOwnershipRecord>
        ReadCandidateOwnershipRecordAsync(
            string path,
            CancellationToken cancellationToken)
    {
        byte[] serializedRecord =
            await ReadRegularFileBytesAsync(
                path,
                MaximumOwnershipRecordBytes,
                allowEmpty: false,
                cancellationToken).ConfigureAwait(false);

        try
        {
            EnsureNoDuplicateJsonProperties(
                serializedRecord);

            VaultRestoreCandidateStagingOwnershipRecord record;

            try
            {
                record =
                    JsonSerializer.Deserialize<VaultRestoreCandidateStagingOwnershipRecord>(
                        serializedRecord,
                        CandidateOwnershipSerializerOptions)
                    ?? throw new InvalidDataException(
                        "The candidate ownership record did not contain an object.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The candidate ownership record contains invalid JSON.",
                    exception);
            }

            record.Validate();

            return record;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                serializedRecord);
        }
    }

    /// <summary>
    /// Reads and validates a candidate manifest when one exists.
    /// A malformed manifest is reported as invalid rather than absent.
    /// </summary>
    private static async Task<ManifestReadResult> TryReadManifestAsync(
        string path,
        CancellationToken cancellationToken)
    {
        byte[] serializedManifest =
            await ReadRegularFileBytesAsync(
                path,
                MaximumManifestBytes,
                allowEmpty: true,
                cancellationToken).ConfigureAwait(false);

        try
        {
            try
            {
                EnsureNoDuplicateJsonProperties(
                    serializedManifest);

                VaultBackupManifest manifest =
                    VaultBackupManifestSerializer.Deserialize(
                        serializedManifest);

                VaultBackupManifestValidator.Validate(
                    manifest);

                return new ManifestReadResult(
                    FileExists: true,
                    IsValid: true,
                    manifest);
            }
            catch (JsonException)
            {
                return new ManifestReadResult(
                    FileExists: true,
                    IsValid: false,
                    Manifest: null);
            }
            catch (InvalidDataException)
            {
                return new ManifestReadResult(
                    FileExists: true,
                    IsValid: false,
                    Manifest: null);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                serializedManifest);
        }
    }

    /// <summary>
    /// Rejects duplicate JSON properties recursively.
    /// </summary>
    private static void EnsureNoDuplicateJsonProperties(
        ReadOnlyMemory<byte> serializedJson)
    {
        JsonDocument document;

        try
        {
            document =
                JsonDocument.Parse(
                    serializedJson,
                    new JsonDocumentOptions
                    {
                        AllowTrailingCommas = false,
                        CommentHandling = JsonCommentHandling.Disallow,
                        MaxDepth = 64
                    });
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "Persisted metadata contains invalid JSON.",
                exception);
        }

        using (document)
        {
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(
                    "The persisted metadata root must be a JSON object.");
            }

            ValidateJsonElement(
                document.RootElement);
        }
    }

    /// <summary>
    /// Validates nested objects and arrays for duplicate property names.
    /// </summary>
    private static void ValidateJsonElement(
        JsonElement element)
    {
        if (element.ValueKind == JsonValueKind.Object)
        {
            var propertyNames =
                new HashSet<string>(
                    StringComparer.Ordinal);

            foreach (JsonProperty property in element.EnumerateObject())
            {
                if (!propertyNames.Add(property.Name))
                {
                    throw new InvalidDataException(
                        "Persisted metadata contains a duplicate JSON property.");
                }

                ValidateJsonElement(
                    property.Value);
            }

            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                ValidateJsonElement(item);
            }
        }
    }

    /// <summary>
    /// Reads a bounded regular file without following reparse points.
    /// </summary>
    private static async Task<byte[]> ReadRegularFileBytesAsync(
        string path,
        long maximumBytes,
        bool allowEmpty,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        FileAttributes originalAttributes =
            File.GetAttributes(path);

        EnsureRegularFile(
            path,
            originalAttributes);

        await using var stream =
            new FileStream(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        if ((!allowEmpty && stream.Length <= 0) ||
            stream.Length < 0 ||
            stream.Length > maximumBytes)
        {
            throw new InvalidDataException(
                "A candidate metadata file is empty or exceeds its supported size boundary.");
        }

        long originalLength =
            stream.Length;

        byte[] bytes =
            new byte[checked((int)originalLength)];

        try
        {
            await stream.ReadExactlyAsync(
                bytes.AsMemory(),
                cancellationToken).ConfigureAwait(false);

            if (stream.Position != originalLength ||
                stream.Length != originalLength)
            {
                throw new InvalidDataException(
                    "A candidate metadata file changed while it was being read.");
            }

            FileAttributes currentAttributes =
                File.GetAttributes(path);

            EnsureRegularFile(
                path,
                currentAttributes);

            return bytes;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
    }

    /// <summary>
    /// Verifies a manifest-declared non-database component's exact size
    /// and SHA-256 digest.
    /// </summary>
    private static async Task VerifyNonDatabaseComponentAsync(
        string componentPath,
        VaultBackupComponentDescriptor component,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        FileAttributes attributes =
            File.GetAttributes(componentPath);

        EnsureRegularFile(
            componentPath,
            attributes);

        await using var stream =
            new FileStream(
                componentPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        if (stream.Length != component.SizeBytes)
        {
            throw new InvalidDataException(
                "A marker-retired candidate component has an unexpected size.");
        }

        byte[] digest =
            await SHA256.HashDataAsync(
                stream,
                cancellationToken).ConfigureAwait(false);

        try
        {
            string actualSha256 =
                Convert.ToHexString(digest);

            if (!string.Equals(
                    actualSha256,
                    component.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "A marker-retired candidate component failed its SHA-256 integrity check.");
            }

            FileAttributes currentAttributes =
                File.GetAttributes(componentPath);

            EnsureRegularFile(
                componentPath,
                currentAttributes);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digest);
        }
    }

    /// <summary>
    /// Requires the exact three canonical component directories.
    /// </summary>
    private static bool HasExactComponentDirectories(
        CandidateTree tree)
    {
        return tree.ComponentDirectories.SetEquals(
            ComponentDirectoryNames);
    }

    /// <summary>
    /// Validates the backup identity represented by one candidate manifest.
    /// </summary>
    private static void ValidateCandidateBackupIdentity(
        VaultRestorePreparationIntent intent,
        Guid backupId,
        bool isPreviousCandidate)
    {
        if (backupId == Guid.Empty)
        {
            throw new InvalidDataException(
                "A candidate manifest contains an empty backup identity.");
        }

        if (isPreviousCandidate &&
            backupId != intent.PreviousBackupId)
        {
            throw new InvalidDataException(
                "The previous candidate manifest does not match the rollback backup reserved by the preparation intent.");
        }
    }

    /// <summary>
    /// Adds one candidate-directory entry to the cleanup inventory.
    /// </summary>
    private static void AddDirectoryEntry(
        List<VaultRestorePreparationCleanupEntry> entries,
        string relativePath)
    {
        entries.Add(
            new VaultRestorePreparationCleanupEntry(
                VaultRestorePreparationCleanupRoot.RestoreStagingRoot,
                relativePath,
                IsDirectory: true));
    }

    /// <summary>
    /// Adds one candidate-file entry to the cleanup inventory.
    /// </summary>
    private static void AddFileEntry(
        List<VaultRestorePreparationCleanupEntry> entries,
        string relativePath)
    {
        entries.Add(
            new VaultRestorePreparationCleanupEntry(
                VaultRestorePreparationCleanupRoot.RestoreStagingRoot,
                relativePath,
                IsDirectory: false));
    }

    /// <summary>
    /// Validates that a candidate path is the direct child reserved
    /// by the supplied identity.
    /// </summary>
    private static void ValidateReservedCandidatePath(
        string restoreStagingRoot,
        string candidateDirectory,
        Guid candidateDirectoryId)
    {
        if (!string.Equals(
                Path.GetDirectoryName(candidateDirectory),
                restoreStagingRoot,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                Path.GetFileName(candidateDirectory),
                candidateDirectoryId.ToString("N"),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A candidate cleanup path does not match its reserved preparation-intent identity.");
        }
    }

    /// <summary>
    /// Normalizes a directory path to an absolute path without a trailing separator.
    /// </summary>
    private static string NormalizeDirectoryPath(
        string path)
    {
        return Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(path));
    }

    /// <summary>
    /// Returns filesystem attributes when a path exists.
    /// </summary>
    private static bool TryGetAttributes(
        string path,
        out FileAttributes attributes)
    {
        try
        {
            attributes =
                File.GetAttributes(path);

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
    /// Rejects missing, non-directory and reparse-point directory entries.
    /// </summary>
    private static void EnsurePhysicalDirectory(
        string path,
        FileAttributes attributes)
    {
        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A candidate directory is not a regular physical directory.");
        }

        // Re-read the attributes so a path replacement during inspection
        // cannot silently turn the directory into a reparse point.
        FileAttributes currentAttributes =
            File.GetAttributes(path);

        if ((currentAttributes & FileAttributes.Directory) == 0 ||
            (currentAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A candidate directory changed into an unsupported filesystem entry.");
        }
    }

    /// <summary>
    /// Rejects directories and reparse points where a regular file is required.
    /// </summary>
    private static void EnsureRegularFile(
        string path,
        FileAttributes attributes)
    {
        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A candidate file entry is not a regular physical file.");
        }

        FileAttributes currentAttributes =
            File.GetAttributes(path);

        if ((currentAttributes & FileAttributes.Directory) != 0 ||
            (currentAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A candidate file changed into an unsupported filesystem entry.");
        }
    }

    /// <summary>
    /// Carries the validated cleanup inventory and candidate manifests needed
    /// to validate operation-owned document workspaces.
    /// </summary>
    internal sealed record CandidateInventoryResult(
        IReadOnlyList<VaultRestorePreparationCleanupEntry> Entries,
        VaultBackupManifest? RequestedManifest,
        VaultBackupManifest? PreviousManifest);
    private sealed record CandidateFile(
        string RelativePath,
        string FullPath);

    private sealed record CandidateTree(
        bool HasOwnershipRecord,
        bool HasTemporaryOwnershipRecord,
        bool HasManifest,
        HashSet<string> RootFiles,
        HashSet<string> ComponentDirectories,
        List<CandidateFile> ComponentFiles);

    private sealed record ManifestReadResult(
        bool FileExists,
        bool IsValid,
        VaultBackupManifest? Manifest)
    {
        public static ManifestReadResult Absent { get; } =
            new(
                FileExists: false,
                IsValid: false,
                Manifest: null);
    }
}
