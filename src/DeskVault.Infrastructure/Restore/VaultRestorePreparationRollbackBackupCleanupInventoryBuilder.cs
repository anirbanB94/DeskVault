using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Builds a validated, non-destructive inventory of the rollback backup
/// reserved by an interrupted restore preparation.
/// </summary>
/// <remarks>
/// The operation directory and backup ID are reserved by the durable
/// preparation intent before this tree is created. A staging ownership record
/// authorizes cleanup of an incomplete backup; a completed manifest authorizes
/// cleanup only after the staged-set validator accepts the complete backup.
/// Unknown files, directories, identities and reparse points fail closed.
/// This builder never deletes or adopts filesystem entries.
/// </remarks>
internal static class VaultRestorePreparationRollbackBackupCleanupInventoryBuilder
{
    /// <summary>Sets the maximum manifest size accepted during inventory validation.</summary>
    private const long MaximumManifestBytes = 16L * 1024 * 1024;
    /// <summary>Sets the maximum serialized ownership-record size accepted during validation.</summary>
    private const long MaximumOwnershipRecordBytes = 64L * 1024 * 1024;

    /// <summary>Identifies incomplete rollback backup directories.</summary>
    private const string StagingDirectoryPrefix = ".DeskVault-Backup-";
    /// <summary>Identifies completed rollback backup directories.</summary>
    private const string CompletedDirectoryPrefix = "DeskVault-Backup-";

    /// <summary>Names the database component directory within a backup.</summary>
    private const string DatabaseDirectoryName = "Database";
    /// <summary>Names the document component directory within a backup.</summary>
    private const string DocumentsDirectoryName = "Documents";
    /// <summary>Names the security component directory within a backup.</summary>
    private const string SecurityDirectoryName = "Security";

    /// <summary>Lists the only component directories accepted in a rollback backup.</summary>
    private static readonly string[] ComponentDirectoryNames =
    [
        DatabaseDirectoryName,
        DocumentsDirectoryName,
        SecurityDirectoryName
    ];

    /// <summary>Lists SQLite sidecar files that may exist while the database snapshot is being staged.</summary>
    private static readonly string[] DatabaseSidecarPaths =
    [
        $"{VaultBackupComponentPaths.DatabaseSnapshot}-wal",
        $"{VaultBackupComponentPaths.DatabaseSnapshot}-shm",
        $"{VaultBackupComponentPaths.DatabaseSnapshot}-journal"
    ];

    /// <summary>Enforces the ownership-record JSON contract during deserialization.</summary>
    private static readonly JsonSerializerOptions OwnershipSerializerOptions =
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            MaxDepth = 16
        };

    /// <summary>
    /// Builds a deterministic inventory of entries owned by the interrupted preparation.
    /// </summary>
    /// <param name="intent">The durable intent that reserves the operation and prior backup identities.</param>
    /// <param name="rollbackBackupRoot">The dedicated root containing operation-specific rollback backups.</param>
    /// <param name="operationDirectory">The directory reserved for <paramref name="intent"/>.</param>
    /// <param name="cancellationToken">A token used to cancel filesystem inspection.</param>
    /// <returns>The exact files and directories authorized for a later cleanup plan.</returns>
    /// <exception cref="InvalidDataException">An entry is not proven to belong to the reserved rollback backup.</exception>
    /// <exception cref="OperationCanceledException">Filesystem inspection is cancelled.</exception>
    /// <remarks>
    /// This method only inventories entries. Deletion is performed later by the executor
    /// against a separately persisted cleanup plan.
    /// </remarks>
    internal static async Task<IReadOnlyList<VaultRestorePreparationCleanupEntry>>
        BuildAsync(
            VaultRestorePreparationIntent intent,
            string rollbackBackupRoot,
            string operationDirectory,
            CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentException.ThrowIfNullOrWhiteSpace(rollbackBackupRoot);
        ArgumentException.ThrowIfNullOrWhiteSpace(operationDirectory);

        intent.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        string fullRoot = NormalizeDirectoryPath(rollbackBackupRoot);
        string fullOperationDirectory = NormalizeDirectoryPath(operationDirectory);
        string expectedOperationDirectory = NormalizeDirectoryPath(
            Path.Combine(fullRoot, intent.OperationId.ToString("N")));

        if (!PathsEqual(fullOperationDirectory, expectedOperationDirectory) ||
            !string.Equals(
                Path.GetDirectoryName(fullOperationDirectory),
                fullRoot,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                Path.GetFileName(fullOperationDirectory),
                intent.OperationId.ToString("N"),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The rollback cleanup directory does not match the operation reserved by the preparation intent.");
        }

        if (!TryGetAttributes(fullRoot, out FileAttributes rootAttributes))
        {
            return [];
        }

        EnsurePhysicalDirectory(fullRoot, rootAttributes);

        // This shared root is dedicated to restore rollback backups. During
        // exclusive preparation recovery, it may contain only this operation.
        string[] rootEntries = Directory.GetFileSystemEntries(fullRoot);
        foreach (string rootEntry in rootEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileAttributes attributes = File.GetAttributes(rootEntry);
            if ((attributes & FileAttributes.Directory) == 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0 ||
                !string.Equals(
                    Path.GetFileName(rootEntry),
                    intent.OperationId.ToString("N"),
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "The rollback backup root contains an entry not reserved by the preparation intent.");
            }
        }

        if (!TryGetAttributes(
                fullOperationDirectory,
                out FileAttributes operationAttributes))
        {
            return [];
        }

        EnsurePhysicalDirectory(fullOperationDirectory, operationAttributes);

        string stagingName =
            $"{StagingDirectoryPrefix}{intent.PreviousBackupId:N}.staging";
        string completedName =
            $"{CompletedDirectoryPrefix}{intent.PreviousBackupId:N}";

        string stagingDirectory = Path.Combine(fullOperationDirectory, stagingName);
        string completedDirectory = Path.Combine(fullOperationDirectory, completedName);

        string[] operationEntries =
            Directory.GetFileSystemEntries(fullOperationDirectory);

        bool stagingExists = false;
        bool completedExists = false;

        foreach (string operationEntry in operationEntries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            FileAttributes attributes = File.GetAttributes(operationEntry);
            if ((attributes & FileAttributes.Directory) == 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The rollback operation directory contains an unexpected non-directory or reparse-point entry.");
            }

            string name = Path.GetFileName(operationEntry) ?? string.Empty;
            if (string.Equals(name, stagingName, StringComparison.OrdinalIgnoreCase))
            {
                stagingExists = true;
            }
            else if (string.Equals(name, completedName, StringComparison.OrdinalIgnoreCase))
            {
                completedExists = true;
            }
            else
            {
                throw new InvalidDataException(
                    "The rollback operation directory contains an unreserved backup directory.");
            }
        }

        if (stagingExists && completedExists)
        {
            throw new InvalidDataException(
                "The rollback operation contains both staging and completed backup directories.");
        }

        var entries = new List<VaultRestorePreparationCleanupEntry>();

        // The operation directory was created exclusively by the preparer
        // after its identity was persisted in the preparation intent.
        AddDirectoryEntry(entries, intent.OperationId.ToString("N"));

        if (stagingExists)
        {
            await AddStagingBackupInventoryAsync(
                intent,
                stagingDirectory,
                stagingName,
                entries,
                cancellationToken).ConfigureAwait(false);
        }
        else if (completedExists)
        {
            await AddCompletedBackupInventoryAsync(
                intent,
                completedDirectory,
                completedName,
                entries,
                cancellationToken).ConfigureAwait(false);
        }

        return Array.AsReadOnly(
            entries
                .OrderBy(entry => entry.Root)
                .ThenBy(entry => entry.RelativePath, StringComparer.OrdinalIgnoreCase)
                .ThenBy(entry => entry.RelativePath, StringComparer.Ordinal)
                .ToArray());
    }

    /// <summary>
    /// Adds cleanup entries for a staging backup after validating its ownership evidence.
    /// </summary>
    /// <param name="intent">The durable preparation intent that reserved the backup ID.</param>
    /// <param name="stagingDirectory">The physical staging directory to inspect.</param>
    /// <param name="stagingName">The reserved staging-directory name.</param>
    /// <param name="entries">The inventory being assembled for the operation.</param>
    /// <param name="cancellationToken">A token used to cancel filesystem inspection.</param>
    /// <returns>A task representing the asynchronous inventory operation.</returns>
    /// <exception cref="InvalidDataException">The tree contains unknown entries or invalid ownership state.</exception>
    private static async Task AddStagingBackupInventoryAsync(
        VaultRestorePreparationIntent intent,
        string stagingDirectory,
        string stagingName,
        List<VaultRestorePreparationCleanupEntry> entries,
        CancellationToken cancellationToken)
    {
        FileAttributes stagingAttributes = File.GetAttributes(stagingDirectory);
        EnsurePhysicalDirectory(stagingDirectory, stagingAttributes);

        BackupTree tree = ReadBackupTree(stagingDirectory, allowOwnershipFiles: true, cancellationToken);

        bool hasOwnershipRecord = tree.RootFiles.Contains(
            VaultBackupStagingOwnershipRecord.OwnershipFileName);
        bool hasTemporaryOwnershipRecord = tree.RootFiles.Contains(
            VaultBackupStagingOwnershipRecord.TemporaryOwnershipFileName);
        bool hasManifest = tree.RootFiles.Contains(
            VaultBackupStagedSetValidator.ManifestFileName);

        // A process can stop after exclusively creating the staging directory
        // but before publishing its first ownership record. Only a truly empty
        // directory is safe to remove without further ownership evidence.
        if (!hasOwnershipRecord && !hasTemporaryOwnershipRecord && !hasManifest &&
            tree.RootFiles.Count == 0 && tree.ComponentDirectories.Count == 0 &&
            tree.ComponentFiles.Count == 0)
        {
            AddDirectoryEntry(
                entries,
                $"{intent.OperationId:N}/{stagingName}");
            return;
        }

        if (!hasOwnershipRecord)
        {
            if (hasTemporaryOwnershipRecord)
            {
                throw new InvalidDataException(
                    "A rollback staging ownership temporary exists without its authoritative ownership record.");
            }

            if (!hasManifest)
            {
                throw new InvalidDataException(
                    "A non-empty rollback staging directory has neither an ownership record nor a completed manifest.");
            }

            await AddManifestOwnedInventoryAsync(
                intent,
                stagingDirectory,
                stagingName,
                tree,
                entries,
                cancellationToken).ConfigureAwait(false);
            return;
        }

        VaultBackupStagingOwnershipRecord ownershipRecord;
        try
        {
            ownershipRecord =
                await ReadOwnershipRecordAsync(
                    Path.Combine(
                        stagingDirectory,
                        VaultBackupStagingOwnershipRecord.OwnershipFileName),
                    cancellationToken).ConfigureAwait(false);
        }
        catch (InvalidDataException exception) when (exception.InnerException is JsonException)
        {
            // Only a syntactically torn JSON write is recoverable here.
            // Identity, schema, size, duplicate-property and file-type
            // failures remain fail-closed even when the marker is alone.
            // The initial marker is written before any component directory.
            // A process can be terminated while that first file is being
            // written. It is safe to retire only the marker and empty staging
            // root; any component content requires a valid ownership record.
            bool containsOnlyInitialOwnershipMarker =
                tree.RootFiles.SetEquals(
                    [VaultBackupStagingOwnershipRecord.OwnershipFileName]) &&
                tree.ComponentDirectories.Count == 0 &&
                tree.ComponentFiles.Count == 0;

            if (!containsOnlyInitialOwnershipMarker)
            {
                throw;
            }

            AddDirectoryEntry(
                entries,
                $"{intent.OperationId:N}/{stagingName}");
            AddFileEntry(
                entries,
                $"{intent.OperationId:N}/{stagingName}/{VaultBackupStagingOwnershipRecord.OwnershipFileName}");
            return;
        }

        if (ownershipRecord.BackupId != intent.PreviousBackupId)
        {
            throw new InvalidDataException(
                "The rollback staging ownership record does not match the backup identity reserved by the preparation intent.");
        }

        VaultBackupStagingOwnershipRecord? temporaryOwnershipRecord = null;
        if (hasTemporaryOwnershipRecord)
        {
            try
            {
                temporaryOwnershipRecord =
                    await ReadOwnershipRecordAsync(
                        Path.Combine(
                            stagingDirectory,
                            VaultBackupStagingOwnershipRecord.TemporaryOwnershipFileName),
                        cancellationToken).ConfigureAwait(false);
            }
            catch (InvalidDataException exception)
                when (!ownershipRecord.DocumentInventoryCaptured &&
                      exception.InnerException is JsonException)
            {
                // Document capture starts only after this replacement succeeds. A torn temporary marker is
                // discardable only while the original marker still records an uncaptured inventory.
                temporaryOwnershipRecord = null;
            }

            if (temporaryOwnershipRecord is not null &&
                (temporaryOwnershipRecord.BackupId != ownershipRecord.BackupId ||
                 temporaryOwnershipRecord.CreatedAtUtc != ownershipRecord.CreatedAtUtc ||
                 ownershipRecord.DocumentInventoryCaptured ||
                 !temporaryOwnershipRecord.DocumentInventoryCaptured))
            {
                throw new InvalidDataException(
                    "The rollback staging ownership temporary is not the permitted document-inventory transition.");
            }
        }

        ValidatePartialStagingTree(
            ownershipRecord,
            temporaryOwnershipRecord,
            tree);

        if (hasManifest && !ownershipRecord.DocumentInventoryCaptured)
        {
            throw new InvalidDataException(
                "A rollback staging manifest exists before its document inventory was captured.");
        }

        if (hasManifest)
        {
            VaultBackupManifest? manifest =
                await TryReadValidatedManifestAsync(
                    Path.Combine(
                        stagingDirectory,
                        VaultBackupStagedSetValidator.ManifestFileName),
                    cancellationToken).ConfigureAwait(false);

            // A torn or malformed manifest can occur while its file is being
            // written. The durable staging marker remains the ownership proof.
            // When the manifest is parseable and valid, additionally bind it
            // to the reserved backup and captured document inventory.
            if (manifest is not null)
            {
                ValidateManifestAgainstOwnership(
                    manifest,
                    intent,
                    ownershipRecord);

                var declaredFiles = new HashSet<string>(
                    manifest.Components.Select(component => component.RelativePath),
                    StringComparer.Ordinal);
                var actualComponentFiles = new HashSet<string>(
                    tree.ComponentFiles.Select(file => file.RelativePath),
                    StringComparer.Ordinal);

                if (!actualComponentFiles.SetEquals(declaredFiles))
                {
                    throw new InvalidDataException(
                        "A rollback staging backup with a valid manifest does not contain its complete declared component inventory.");
                }
            }
        }

        AddDirectoryEntry(
            entries,
            $"{intent.OperationId:N}/{stagingName}");

        foreach (string directoryName in tree.ComponentDirectories.OrderBy(
                     value => value,
                     StringComparer.Ordinal))
        {
            AddDirectoryEntry(
                entries,
                $"{intent.OperationId:N}/{stagingName}/{directoryName}");
        }

        foreach (string rootFile in tree.RootFiles.OrderBy(
                     value => value,
                     StringComparer.Ordinal))
        {
            AddFileEntry(
                entries,
                $"{intent.OperationId:N}/{stagingName}/{rootFile}");
        }

        foreach (BackupComponentFile file in tree.ComponentFiles.OrderBy(
                     file => file.RelativePath,
                     StringComparer.Ordinal))
        {
            AddFileEntry(
                entries,
                $"{intent.OperationId:N}/{stagingName}/{file.RelativePath}");
        }
    }

    /// <summary>
    /// Validates that a partial staging tree is bounded by its durable ownership record.
    /// </summary>
    /// <param name="ownershipRecord">The authoritative ownership record already validated against the intent.</param>
    /// <param name="temporaryOwnershipRecord">The optional next ownership record during atomic inventory replacement.</param>
    /// <param name="tree">The filesystem entries discovered beneath the staging directory.</param>
    /// <exception cref="InvalidDataException">A directory, file, or inventory transition is not reserved.</exception>
    private static void ValidatePartialStagingTree(
        VaultBackupStagingOwnershipRecord ownershipRecord,
        VaultBackupStagingOwnershipRecord? temporaryOwnershipRecord,
        BackupTree tree)
    {
        if (!tree.ComponentDirectories.All(
                name => ComponentDirectoryNames.Contains(name, StringComparer.Ordinal)))
        {
            throw new InvalidDataException(
                "The rollback staging backup contains an unexpected component directory.");
        }

        if (ownershipRecord.DocumentInventoryCaptured &&
            !tree.ComponentDirectories.SetEquals(ComponentDirectoryNames))
        {
            throw new InvalidDataException(
                "A rollback backup with a captured document inventory must contain all component directories.");
        }

        if (temporaryOwnershipRecord is not null &&
            !tree.ComponentDirectories.SetEquals(ComponentDirectoryNames))
        {
            throw new InvalidDataException(
                "The rollback ownership-inventory transition was interrupted before all component directories existed.");
        }

        var expectedFiles = new HashSet<string>(StringComparer.Ordinal)
        {
            VaultBackupComponentPaths.DatabaseSnapshot
        };

        foreach (string sidecarPath in DatabaseSidecarPaths)
        {
            expectedFiles.Add(sidecarPath);
        }

        if (ownershipRecord.DocumentInventoryCaptured)
        {
            expectedFiles.Add(
                VaultBackupComponentPaths.DocumentEncryptionKeyRecovery);
            expectedFiles.Add(
                VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery);

            foreach (Guid documentId in ownershipRecord.DocumentIds)
            {
                expectedFiles.Add(
                    VaultBackupComponentPaths.GetDocumentArtifactPath(documentId));
            }
        }

        foreach (BackupComponentFile file in tree.ComponentFiles)
        {
            if (!expectedFiles.Contains(file.RelativePath))
            {
                throw new InvalidDataException(
                    "The rollback staging backup contains a file outside its reserved component inventory.");
            }

            if (!ownershipRecord.DocumentInventoryCaptured &&
                file.RelativePath.StartsWith(
                    $"{DocumentsDirectoryName}/",
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "A rollback document artifact exists before its document inventory was durably captured.");
            }
        }

        // When the first inventory marker replacement is interrupted, the
        // new record is only in the temporary file. Document capture starts
        // after that atomic replacement succeeds, so no document may exist.
        if (temporaryOwnershipRecord is not null &&
            tree.ComponentFiles.Any(
                file => file.RelativePath.StartsWith(
                    $"{DocumentsDirectoryName}/",
                    StringComparison.Ordinal)))
        {
            throw new InvalidDataException(
                "Rollback document artifacts exist before the ownership inventory transition completed.");
        }

        if (tree.RootFiles.Any(
                name => name is not
                    VaultBackupStagingOwnershipRecord.OwnershipFileName and not
                    VaultBackupStagingOwnershipRecord.TemporaryOwnershipFileName and not
                    VaultBackupStagedSetValidator.ManifestFileName))
        {
            throw new InvalidDataException(
                "The rollback staging backup contains an unexpected root-level file.");
        }

        if (tree.ComponentDirectories.Any(
                name => !ComponentDirectoryNames.Contains(name, StringComparer.Ordinal)))
        {
            throw new InvalidDataException(
                "The rollback staging backup contains an unexpected component directory.");
        }
    }

    /// <summary>
    /// Adds entries for a completed staging set whose ownership marker has been retired.
    /// </summary>
    /// <param name="intent">The durable intent that reserves the expected backup identity.</param>
    /// <param name="backupDirectory">The physical staging directory containing the completed set.</param>
    /// <param name="backupDirectoryName">The reserved directory name used in relative cleanup paths.</param>
    /// <param name="tree">The already inspected backup tree.</param>
    /// <param name="entries">The inventory being assembled for the operation.</param>
    /// <param name="cancellationToken">A token used to cancel manifest validation.</param>
    /// <returns>A task representing the asynchronous validation and inventory operation.</returns>
    /// <exception cref="InvalidDataException">The manifest or component inventory does not match the reserved backup.</exception>
    private static async Task AddManifestOwnedInventoryAsync(
        VaultRestorePreparationIntent intent,
        string backupDirectory,
        string backupDirectoryName,
        BackupTree tree,
        List<VaultRestorePreparationCleanupEntry> entries,
        CancellationToken cancellationToken)
    {
        // Once the backup marker is retired, the manifest and strict staged-set
        // validator are the only accepted ownership proof for this complete set.
        if (tree.RootFiles.Count != 1 ||
            !tree.RootFiles.Contains(VaultBackupStagedSetValidator.ManifestFileName))
        {
            throw new InvalidDataException(
                "A marker-retired rollback staging backup contains unexpected root files.");
        }

        byte[] manifestBytes = await ReadRegularFileBytesAsync(
            Path.Combine(
                backupDirectory,
                VaultBackupStagedSetValidator.ManifestFileName),
            MaximumManifestBytes,
            cancellationToken).ConfigureAwait(false);

        try
        {
            try
            {
                EnsureNoDuplicateJsonProperties(manifestBytes);
                VaultBackupManifest manifest =
                    await VaultBackupStagedSetValidator.ValidateAsync(
                        backupDirectory,
                        manifestBytes,
                        cancellationToken).ConfigureAwait(false);

                if (manifest.BackupId != intent.PreviousBackupId)
                {
                    throw new InvalidDataException(
                        "The completed rollback staging manifest does not match the backup identity reserved by the preparation intent.");
                }
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The marker-retired rollback staging manifest contains invalid JSON or an unsupported serialized shape.",
                    exception);
            }
        }
        finally
        {
            // Clear the temporary manifest buffer after validation.
            CryptographicOperations.ZeroMemory(manifestBytes);
        }

        AddDirectoryEntry(
            entries,
            $"{intent.OperationId:N}/{backupDirectoryName}");

        foreach (string directoryName in tree.ComponentDirectories.OrderBy(
                     value => value,
                     StringComparer.Ordinal))
        {
            AddDirectoryEntry(
                entries,
                $"{intent.OperationId:N}/{backupDirectoryName}/{directoryName}");
        }

        AddFileEntry(
            entries,
            $"{intent.OperationId:N}/{backupDirectoryName}/{VaultBackupStagedSetValidator.ManifestFileName}");

        foreach (BackupComponentFile file in tree.ComponentFiles.OrderBy(
                     file => file.RelativePath,
                     StringComparer.Ordinal))
        {
            AddFileEntry(
                entries,
                $"{intent.OperationId:N}/{backupDirectoryName}/{file.RelativePath}");
        }
    }

    /// <summary>
    /// Adds entries for a completed rollback backup validated against its manifest.
    /// </summary>
    /// <param name="intent">The durable intent that reserves the expected backup identity.</param>
    /// <param name="completedDirectory">The physical completed-backup directory to inspect.</param>
    /// <param name="completedName">The reserved completed-backup directory name.</param>
    /// <param name="entries">The inventory being assembled for the operation.</param>
    /// <param name="cancellationToken">A token used to cancel filesystem inspection and validation.</param>
    /// <returns>A task representing the asynchronous validation and inventory operation.</returns>
    /// <exception cref="InvalidDataException">The completed backup is not an exact, valid staged set.</exception>
    private static async Task AddCompletedBackupInventoryAsync(
        VaultRestorePreparationIntent intent,
        string completedDirectory,
        string completedName,
        List<VaultRestorePreparationCleanupEntry> entries,
        CancellationToken cancellationToken)
    {
        FileAttributes attributes = File.GetAttributes(completedDirectory);
        EnsurePhysicalDirectory(completedDirectory, attributes);

        BackupTree tree = ReadBackupTree(
            completedDirectory,
            allowOwnershipFiles: false,
            cancellationToken);

        if (!tree.RootFiles.SetEquals(
                [VaultBackupStagedSetValidator.ManifestFileName]))
        {
            throw new InvalidDataException(
                "The completed rollback backup has an unexpected root-level inventory.");
        }

        byte[] manifestBytes = await ReadRegularFileBytesAsync(
            Path.Combine(
                completedDirectory,
                VaultBackupStagedSetValidator.ManifestFileName),
            MaximumManifestBytes,
            cancellationToken).ConfigureAwait(false);

        try
        {
            try
            {
                EnsureNoDuplicateJsonProperties(manifestBytes);
                VaultBackupManifest manifest =
                    await VaultBackupStagedSetValidator.ValidateAsync(
                        completedDirectory,
                        manifestBytes,
                        cancellationToken).ConfigureAwait(false);

                if (manifest.BackupId != intent.PreviousBackupId)
                {
                    throw new InvalidDataException(
                        "The completed rollback backup manifest does not match the backup identity reserved by the preparation intent.");
                }
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The completed rollback backup manifest contains invalid JSON or an unsupported serialized shape.",
                    exception);
            }
        }
        finally
        {
            // Clear the temporary manifest buffer after validation.
            CryptographicOperations.ZeroMemory(manifestBytes);
        }

        AddDirectoryEntry(
            entries,
            $"{intent.OperationId:N}/{completedName}");

        foreach (string directoryName in tree.ComponentDirectories.OrderBy(
                     value => value,
                     StringComparer.Ordinal))
        {
            AddDirectoryEntry(
                entries,
                $"{intent.OperationId:N}/{completedName}/{directoryName}");
        }

        AddFileEntry(
            entries,
            $"{intent.OperationId:N}/{completedName}/{VaultBackupStagedSetValidator.ManifestFileName}");

        foreach (BackupComponentFile file in tree.ComponentFiles.OrderBy(
                     file => file.RelativePath,
                     StringComparer.Ordinal))
        {
            AddFileEntry(
                entries,
                $"{intent.OperationId:N}/{completedName}/{file.RelativePath}");
        }
    }

    /// <summary>
    /// Attempts to read and validate a manifest while allowing an interrupted manifest write.
    /// </summary>
    /// <param name="manifestPath">The manifest file to inspect.</param>
    /// <param name="cancellationToken">A token used to cancel file access.</param>
    /// <returns>The validated manifest, or <see langword="null"/> when its contents are incomplete or invalid.</returns>
    /// <exception cref="InvalidDataException">The manifest path is not a regular file or exceeds the supported size.</exception>
    /// <exception cref="OperationCanceledException">File access is cancelled.</exception>
    private static async Task<VaultBackupManifest?> TryReadValidatedManifestAsync(
        string manifestPath,
        CancellationToken cancellationToken)
    {
        byte[] bytes = await ReadRegularFileBytesAsync(
            manifestPath,
            MaximumManifestBytes,
            cancellationToken,
            allowEmpty: true).ConfigureAwait(false);

        try
        {
            try
            {
                EnsureNoDuplicateJsonProperties(bytes);
                VaultBackupManifest manifest =
                    VaultBackupManifestSerializer.Deserialize(bytes);
                VaultBackupManifestValidator.Validate(manifest);
                return manifest;
            }
            catch (JsonException)
            {
                return null;
            }
            catch (InvalidDataException)
            {
                return null;
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>
    /// Confirms that a readable manifest describes exactly the components reserved by the ownership record.
    /// </summary>
    /// <param name="manifest">The manifest whose component inventory is being checked.</param>
    /// <param name="intent">The durable intent that reserves the backup identity.</param>
    /// <param name="ownershipRecord">The validated record of captured document identities.</param>
    /// <exception cref="InvalidDataException">The manifest identity or component list differs from the reserved inventory.</exception>
    private static void ValidateManifestAgainstOwnership(
        VaultBackupManifest manifest,
        VaultRestorePreparationIntent intent,
        VaultBackupStagingOwnershipRecord ownershipRecord)
    {
        if (manifest.BackupId != intent.PreviousBackupId ||
            manifest.BackupId != ownershipRecord.BackupId)
        {
            throw new InvalidDataException(
                "The rollback staging manifest does not match its reserved backup identity.");
        }

        var expected = new HashSet<string>(StringComparer.Ordinal)
        {
            VaultBackupComponentPaths.DatabaseSnapshot,
            VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,
            VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery
        };

        if (ownershipRecord.DocumentInventoryCaptured)
        {
            foreach (Guid documentId in ownershipRecord.DocumentIds)
            {
                expected.Add(
                    VaultBackupComponentPaths.GetDocumentArtifactPath(documentId));
            }
        }

        var actual = new HashSet<string>(
            manifest.Components.Select(component => component.RelativePath),
            StringComparer.Ordinal);

        if (!actual.SetEquals(expected))
        {
            throw new InvalidDataException(
                "The rollback staging manifest does not match its durably captured component inventory.");
        }
    }

    /// <summary>
    /// Reads the one-level backup layout and rejects unknown entries and reparse points.
    /// </summary>
    /// <param name="backupDirectory">The physical backup directory to enumerate.</param>
    /// <param name="allowOwnershipFiles">Whether staging ownership markers are allowed at the root.</param>
    /// <param name="cancellationToken">A token used to cancel directory enumeration.</param>
    /// <returns>The validated root files, component directories, and component files.</returns>
    /// <exception cref="InvalidDataException">The tree contains nested directories, reparse points, or unrecognized entries.</exception>
    private static BackupTree ReadBackupTree(
        string backupDirectory,
        bool allowOwnershipFiles,
        CancellationToken cancellationToken)
    {
        var rootFiles = new HashSet<string>(StringComparer.Ordinal);
        var componentDirectories = new HashSet<string>(StringComparer.Ordinal);
        var componentFiles = new List<BackupComponentFile>();

        foreach (string entryPath in Directory.EnumerateFileSystemEntries(backupDirectory))
        {
            cancellationToken.ThrowIfCancellationRequested();
            FileAttributes attributes = File.GetAttributes(entryPath);
            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The rollback backup contains an unsupported reparse point.");
            }

            string name = Path.GetFileName(entryPath) ?? string.Empty;
            if (string.IsNullOrWhiteSpace(name))
            {
                throw new InvalidDataException(
                    "The rollback backup contains an invalid filesystem entry name.");
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                if (!ComponentDirectoryNames.Contains(name, StringComparer.Ordinal) ||
                    !componentDirectories.Add(name))
                {
                    throw new InvalidDataException(
                        "The rollback backup contains an unexpected or duplicate component directory.");
                }

                EnsurePhysicalDirectory(entryPath, attributes);

                foreach (string childPath in Directory.EnumerateFileSystemEntries(entryPath))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    FileAttributes childAttributes = File.GetAttributes(childPath);
                    if ((childAttributes & FileAttributes.ReparsePoint) != 0 ||
                        (childAttributes & FileAttributes.Directory) != 0)
                    {
                        throw new InvalidDataException(
                            "Rollback backup component directories cannot contain nested directories or reparse points.");
                    }

                    EnsureRegularFile(childPath, childAttributes);
                    string childName = Path.GetFileName(childPath) ?? string.Empty;
                    componentFiles.Add(
                        new BackupComponentFile(
                            $"{name}/{childName}",
                            childPath));
                }

                continue;
            }

            EnsureRegularFile(entryPath, attributes);

            bool isAllowedRootFile = name == VaultBackupStagedSetValidator.ManifestFileName ||
                (allowOwnershipFiles &&
                 name is VaultBackupStagingOwnershipRecord.OwnershipFileName or
                     VaultBackupStagingOwnershipRecord.TemporaryOwnershipFileName);

            if (!isAllowedRootFile || !rootFiles.Add(name))
            {
                throw new InvalidDataException(
                    "The rollback backup contains an unexpected or duplicate root-level file.");
            }
        }

        return new BackupTree(
            rootFiles,
            componentDirectories,
            componentFiles);
    }

    /// <summary>
    /// Reads and validates a staging ownership record from a regular file.
    /// </summary>
    /// <param name="path">The ownership-record file path.</param>
    /// <param name="cancellationToken">A token used to cancel file access.</param>
    /// <returns>The deserialized and validated ownership record.</returns>
    /// <exception cref="InvalidDataException">The marker is invalid, oversized, or contains an unsupported JSON structure.</exception>
    /// <exception cref="OperationCanceledException">File access is cancelled.</exception>
    private static async Task<VaultBackupStagingOwnershipRecord> ReadOwnershipRecordAsync(
        string path,
        CancellationToken cancellationToken)
    {
        byte[] bytes = await ReadRegularFileBytesAsync(
            path,
            MaximumOwnershipRecordBytes,
            cancellationToken).ConfigureAwait(false);

        try
        {
            VaultBackupStagingOwnershipRecord record;
            try
            {
                EnsureNoDuplicateJsonProperties(bytes);

                record = JsonSerializer.Deserialize<VaultBackupStagingOwnershipRecord>(
                    bytes,
                    OwnershipSerializerOptions)
                    ?? throw new InvalidDataException(
                        "The rollback staging ownership record is empty.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The rollback staging ownership record contains invalid JSON.",
                    exception);
            }

            record.Validate();
            return record;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(bytes);
        }
    }

    /// <summary>
    /// Reads a bounded regular file and verifies that its length and type remain stable during the read.
    /// </summary>
    /// <param name="path">The file path to read.</param>
    /// <param name="maximumBytes">The maximum accepted file length.</param>
    /// <param name="cancellationToken">A token used to cancel the read.</param>
    /// <param name="allowEmpty">Whether a zero-length file is permitted.</param>
    /// <returns>The file contents; callers must clear the returned buffer after use.</returns>
    /// <exception cref="InvalidDataException">The path is not a regular file, its size is unsupported, or it changes while being read.</exception>
    /// <exception cref="OperationCanceledException">The read is cancelled.</exception>
    private static async Task<byte[]> ReadRegularFileBytesAsync(
        string path,
        long maximumBytes,
        CancellationToken cancellationToken,
        bool allowEmpty = false)
    {
        cancellationToken.ThrowIfCancellationRequested();

        FileAttributes attributes = File.GetAttributes(path);
        EnsureRegularFile(path, attributes);

        await using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            FileOptions.Asynchronous | FileOptions.SequentialScan);

        if ((!allowEmpty && stream.Length <= 0) ||
            stream.Length < 0 ||
            stream.Length > maximumBytes)
        {
            throw new InvalidDataException(
                "A rollback backup metadata file is empty or exceeds its supported size boundary.");
        }

        long length = stream.Length;
        byte[] bytes = new byte[checked((int)length)];
        try
        {
            await stream.ReadExactlyAsync(bytes.AsMemory(), cancellationToken)
                .ConfigureAwait(false);

            if (stream.Position != length || stream.Length != length)
            {
                throw new InvalidDataException(
                    "A rollback backup metadata file changed while it was being read.");
            }

            FileAttributes currentAttributes = File.GetAttributes(path);
            EnsureRegularFile(path, currentAttributes);
            return bytes;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(bytes);
            throw;
        }
    }

    /// <summary>
    /// Rejects duplicate property names at every object depth in a JSON document.
    /// </summary>
    /// <param name="utf8Json">The UTF-8 encoded JSON document to inspect.</param>
    /// <exception cref="JsonException">The supplied bytes are not valid JSON.</exception>
    /// <exception cref="InvalidDataException">An object contains a duplicate property name.</exception>
    private static void EnsureNoDuplicateJsonProperties(ReadOnlySpan<byte> utf8Json)
    {
        using JsonDocument document = JsonDocument.Parse(utf8Json.ToArray());
        Visit(document.RootElement);

        // Inspect nested objects and arrays so duplicate names cannot hide below the document root.
        static void Visit(JsonElement element)
        {
            if (element.ValueKind == JsonValueKind.Object)
            {
                var names = new HashSet<string>(StringComparer.Ordinal);
                foreach (JsonProperty property in element.EnumerateObject())
                {
                    if (!names.Add(property.Name))
                    {
                        throw new InvalidDataException(
                            "Rollback staging ownership metadata contains a duplicate JSON property.");
                    }

                    Visit(property.Value);
                }
            }
            else if (element.ValueKind == JsonValueKind.Array)
            {
                foreach (JsonElement item in element.EnumerateArray())
                {
                    Visit(item);
                }
            }
        }
    }

    /// <summary>
    /// Reads filesystem attributes while treating a missing path as an absent entry.
    /// </summary>
    /// <param name="path">The filesystem path to inspect.</param>
    /// <param name="attributes">The attributes read, or the default value when the path is absent.</param>
    /// <returns><see langword="true"/> when the path exists; otherwise, <see langword="false"/>.</returns>
    private static bool TryGetAttributes(string path, out FileAttributes attributes)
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
    /// Verifies that a directory is physical and does not resolve through a path alias.
    /// </summary>
    /// <param name="path">The directory path to validate.</param>
    /// <param name="attributes">The attributes observed during the initial enumeration.</param>
    /// <exception cref="InvalidDataException">The entry is not a stable physical directory.</exception>
    private static void EnsurePhysicalDirectory(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A rollback backup directory is not a supported physical directory.");
        }

        FileAttributes current = File.GetAttributes(path);
        if ((current & FileAttributes.Directory) == 0 ||
            (current & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A rollback backup directory changed into an unsupported filesystem entry.");
        }

        string fullPath = NormalizeDirectoryPath(path);
        string physicalPath = CanonicalVaultDirectoryResolver.ResolveDirectory(fullPath);
        if (!PathsEqual(fullPath, physicalPath))
        {
            throw new InvalidDataException(
                "A rollback backup directory resolves through an unsupported path alias.");
        }
    }

    /// <summary>
    /// Verifies that a file is neither a directory nor a reparse point.
    /// </summary>
    /// <param name="path">The file path to validate.</param>
    /// <param name="attributes">The attributes observed during the initial enumeration.</param>
    /// <exception cref="InvalidDataException">The entry is not a stable regular file.</exception>
    private static void EnsureRegularFile(string path, FileAttributes attributes)
    {
        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A rollback backup file is not a supported regular file.");
        }

        FileAttributes current = File.GetAttributes(path);
        if ((current & FileAttributes.Directory) != 0 ||
            (current & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A rollback backup file changed into an unsupported filesystem entry.");
        }
    }

    /// <summary>
    /// Appends a directory to the exact rollback-root cleanup inventory.
    /// </summary>
    /// <param name="entries">The inventory receiving the entry.</param>
    /// <param name="relativePath">The path relative to the rollback backup root.</param>
    private static void AddDirectoryEntry(
        List<VaultRestorePreparationCleanupEntry> entries,
        string relativePath)
    {
        entries.Add(
            new VaultRestorePreparationCleanupEntry(
                VaultRestorePreparationCleanupRoot.RollbackBackupRoot,
                relativePath,
                IsDirectory: true));
    }

    /// <summary>
    /// Appends a file to the exact rollback-root cleanup inventory.
    /// </summary>
    /// <param name="entries">The inventory receiving the entry.</param>
    /// <param name="relativePath">The path relative to the rollback backup root.</param>
    private static void AddFileEntry(
        List<VaultRestorePreparationCleanupEntry> entries,
        string relativePath)
    {
        entries.Add(
            new VaultRestorePreparationCleanupEntry(
                VaultRestorePreparationCleanupRoot.RollbackBackupRoot,
                relativePath,
                IsDirectory: false));
    }

    /// <summary>
    /// Resolves a directory path to a full path without a trailing separator.
    /// </summary>
    /// <param name="path">The directory path to normalize.</param>
    /// <returns>The normalized full directory path.</returns>
    private static string NormalizeDirectoryPath(string path)
    {
        return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
    }

    /// <summary>
    /// Compares normalized absolute paths using the filesystem's case-insensitive convention.
    /// </summary>
    /// <param name="first">The first path.</param>
    /// <param name="second">The second path.</param>
    /// <returns><see langword="true"/> when both paths identify the same normalized location.</returns>
    private static bool PathsEqual(string first, string second)
    {
        return string.Equals(
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(first)),
            Path.TrimEndingDirectorySeparator(Path.GetFullPath(second)),
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>Associates a validated component-relative path with its discovered filesystem path.</summary>
    /// <param name="RelativePath">The path within the backup, using forward slashes.</param>
    /// <param name="FullPath">The absolute path discovered during inventory.</param>
    private sealed record BackupComponentFile(string RelativePath, string FullPath);

    /// <summary>Captures the validated one-level layout of a rollback backup.</summary>
    /// <param name="RootFiles">The recognized files at the backup root.</param>
    /// <param name="ComponentDirectories">The recognized component directories.</param>
    /// <param name="ComponentFiles">The regular files found directly inside component directories.</param>
    private sealed record BackupTree(
        HashSet<string> RootFiles,
        HashSet<string> ComponentDirectories,
        List<BackupComponentFile> ComponentFiles);
}
