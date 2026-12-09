using System.Text.Json;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Persists and retires the durable cleanup plan associated with an
/// interrupted restore preparation.
/// </summary>
public sealed partial class VaultRestoreJournalStore
{
    /// <summary>
    /// Creates or verifies the durable cleanup plan for a matching
    /// no-journal preparation intent.
    /// </summary>
    /// <remarks>
    /// Publication reuses the journal store's same-directory, write-through
    /// temporary-file publication mechanism. Existing temporary files and
    /// unexpected directory entries remain fail-closed.
    /// </remarks>
    internal Task CreatePreparationCleanupPlanAsync(
        VaultRestorePreparationIntent intent,
        VaultRestorePreparationCleanupPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(plan);

        cancellationToken.ThrowIfCancellationRequested();

        intent.Validate();
        plan.Validate(intent);

        string? journalDirectory =
            ResolveJournalDirectoryIfPresent();

        if (journalDirectory is null)
        {
            throw new InvalidOperationException(
                "The preparation-intent directory is not present.");
        }

        EnsurePhysicalDirectory(
            journalDirectory);

        string journalPath =
            Path.Combine(
                journalDirectory,
                JournalFileName);

        if (FileSystemEntryExists(journalPath))
        {
            throw new InvalidOperationException(
                "A restore journal exists. A no-journal cleanup plan cannot be published.");
        }

        VaultRestorePreparationIntent? persistedIntent =
            ReadPreparationIntentFileIfPresent(
                journalDirectory,
                cancellationToken);

        if (persistedIntent is null ||
            persistedIntent != intent)
        {
            throw new InvalidOperationException(
                "The durable preparation intent does not match the cleanup-plan operation.");
        }

        string intentPath =
            Path.Combine(
                journalDirectory,
                PreparationIntentFileName);

        string cleanupPlanPath =
            Path.Combine(
                journalDirectory,
                VaultRestorePreparationCleanupPlan.FileName);

        // Reject publication temporaries and unexpected siblings even when
        // an identical cleanup plan has already been published.
        EnsureOnlyExpectedPreparationEntries(
            journalDirectory,
            intentPath,
            cleanupPlanPath,
            requireCleanupPlan: false);

        VaultRestorePreparationCleanupPlan? existingPlan =
            ReadPreparationCleanupPlanFileIfPresent(
                journalDirectory,
                intent,
                cancellationToken);

        if (existingPlan is not null)
        {
            if (!HasSamePreparationCleanupPlanState(
                    existingPlan,
                    plan))
            {
                throw new InvalidOperationException(
                    "A different preparation cleanup plan is already persisted.");
            }

            return Task.CompletedTask;
        }

        byte[] serializedPlan =
            JsonSerializer.SerializeToUtf8Bytes(
                plan,
                SerializerOptions);

        try
        {
            if (serializedPlan.Length == 0 ||
                serializedPlan.LongLength > MaximumJournalBytes)
            {
                throw new InvalidDataException(
                    "The serialized preparation cleanup plan exceeds its supported size boundary.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            PublishJournalAsync(
                journalDirectory,
                cleanupPlanPath,
                serializedPlan,
                replaceExisting: false,
                cancellationToken);

            VaultRestorePreparationCleanupPlan? persistedPlan =
                ReadPreparationCleanupPlanFileIfPresent(
                    journalDirectory,
                    intent,
                    cancellationToken);

            if (persistedPlan is null ||
                !HasSamePreparationCleanupPlanState(
                    persistedPlan,
                    plan))
            {
                throw new InvalidDataException(
                    "The published preparation cleanup plan could not be verified from durable storage.");
            }
        }
        finally
        {
            Array.Clear(serializedPlan);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Reads the cleanup plan bound to the supplied durable preparation intent.
    /// </summary>
    /// <returns>
    /// The validated cleanup plan, or null when no plan has been published.
    /// </returns>
    internal Task<VaultRestorePreparationCleanupPlan?> ReadPreparationCleanupPlanAsync(
        VaultRestorePreparationIntent expectedIntent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedIntent);

        cancellationToken.ThrowIfCancellationRequested();
        expectedIntent.Validate();

        string? journalDirectory =
            ResolveJournalDirectoryIfPresent();

        if (journalDirectory is null)
        {
            return Task.FromResult<VaultRestorePreparationCleanupPlan?>(
                null);
        }

        EnsurePhysicalDirectory(
            journalDirectory);

        string journalPath =
            Path.Combine(
                journalDirectory,
                JournalFileName);

        if (FileSystemEntryExists(journalPath))
        {
            throw new InvalidOperationException(
                "A restore journal exists. The no-journal cleanup-plan read path cannot be used.");
        }

        VaultRestorePreparationIntent? persistedIntent =
            ReadPreparationIntentFileIfPresent(
                journalDirectory,
                cancellationToken);

        string intentPath =
            Path.Combine(
                journalDirectory,
                PreparationIntentFileName);

        string cleanupPlanPath =
            Path.Combine(
                journalDirectory,
                VaultRestorePreparationCleanupPlan.FileName);

        if (persistedIntent is null)
        {
            if (FileSystemEntryExists(cleanupPlanPath))
            {
                throw new InvalidDataException(
                    "A preparation cleanup plan exists without its durable preparation intent.");
            }

            if (Directory.EnumerateFileSystemEntries(journalDirectory).Any())
            {
                throw new InvalidDataException(
                    "The restore-intent directory contains unexpected entries.");
            }

            return Task.FromResult<VaultRestorePreparationCleanupPlan?>(
                null);
        }

        if (persistedIntent != expectedIntent)
        {
            throw new InvalidOperationException(
                "The persisted preparation intent does not match the expected cleanup-plan operation.");
        }

        EnsureOnlyExpectedPreparationEntries(
            journalDirectory,
            intentPath,
            cleanupPlanPath,
            requireCleanupPlan: false);

        VaultRestorePreparationCleanupPlan? plan =
            ReadPreparationCleanupPlanFileIfPresent(
                journalDirectory,
                expectedIntent,
                cancellationToken);

        return Task.FromResult(plan);
    }

    /// <summary>
    /// Retires a completed no-journal cleanup plan and its matching
    /// preparation intent.
    /// </summary>
    /// <remarks>
    /// The cleanup plan is deleted before the intent. If the process stops
    /// between those deletions, the remaining intent allows startup to
    /// reconstruct an empty cleanup plan and safely finish retirement.
    /// The journal directory is removed only after both files are absent
    /// and the directory is verified empty.
    /// </remarks>
    internal Task RetirePreparationCleanupPlanAndIntentWithoutJournalAsync(
        VaultRestorePreparationIntent intent,
        VaultRestorePreparationCleanupPlan expectedPlan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(expectedPlan);

        cancellationToken.ThrowIfCancellationRequested();

        intent.Validate();
        expectedPlan.Validate(intent);

        string? journalDirectory =
            ResolveJournalDirectoryIfPresent();

        if (journalDirectory is null)
        {
            throw new InvalidOperationException(
                "The preparation-intent directory is no longer present.");
        }

        EnsurePhysicalDirectory(
            journalDirectory);

        string journalPath =
            Path.Combine(
                journalDirectory,
                JournalFileName);

        if (FileSystemEntryExists(journalPath))
        {
            throw new InvalidOperationException(
                "A restore journal exists. The no-journal cleanup-plan retirement path cannot be used.");
        }

        VaultRestorePreparationIntent? persistedIntent =
            ReadPreparationIntentFileIfPresent(
                journalDirectory,
                cancellationToken);

        if (persistedIntent is null ||
            persistedIntent != intent)
        {
            throw new InvalidOperationException(
                "The persisted preparation intent does not match the expected operation.");
        }

        VaultRestorePreparationCleanupPlan? persistedPlan =
            ReadPreparationCleanupPlanFileIfPresent(
                journalDirectory,
                intent,
                cancellationToken);

        if (persistedPlan is null ||
            !HasSamePreparationCleanupPlanState(
                persistedPlan,
                expectedPlan))
        {
            throw new InvalidOperationException(
                "The persisted preparation cleanup plan does not match the expected completed plan.");
        }

        string intentPath =
            Path.Combine(
                journalDirectory,
                PreparationIntentFileName);

        string cleanupPlanPath =
            Path.Combine(
                journalDirectory,
                VaultRestorePreparationCleanupPlan.FileName);

        EnsureOnlyExpectedPreparationEntries(
            journalDirectory,
            intentPath,
            cleanupPlanPath,
            requireCleanupPlan: true);

        EnsureRegularPreparationFile(
            cleanupPlanPath);

        EnsureRegularPreparationFile(
            intentPath);

        if (FileSystemEntryExists(journalPath))
        {
            throw new InvalidOperationException(
                "A restore journal appeared before cleanup-plan retirement.");
        }

        // Retire the plan first. The intent remains the durable recovery
        // authority until the plan file has been removed successfully.
        File.Delete(cleanupPlanPath);

        if (FileSystemEntryExists(cleanupPlanPath))
        {
            throw new IOException(
                "The preparation cleanup plan could not be retired.");
        }

        if (FileSystemEntryExists(journalPath))
        {
            throw new InvalidOperationException(
                "A restore journal appeared before preparation-intent retirement.");
        }

        EnsureOnlyExpectedPreparationEntries(
            journalDirectory,
            intentPath,
            cleanupPlanPath,
            requireCleanupPlan: false);

        EnsureRegularPreparationFile(
            intentPath);

        File.Delete(intentPath);

        if (FileSystemEntryExists(intentPath))
        {
            throw new IOException(
                "The preparation intent could not be retired.");
        }

        if (Directory.EnumerateFileSystemEntries(journalDirectory).Any())
        {
            throw new InvalidDataException(
                "The restore-intent directory contains unexpected entries after cleanup-plan retirement.");
        }

        Directory.Delete(
            journalDirectory,
            recursive: false);

        if (FileSystemEntryExists(journalDirectory))
        {
            throw new IOException(
                "The empty restore-intent directory could not be retired.");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Reads and strictly validates a cleanup-plan file if it exists.
    /// </summary>
    private static VaultRestorePreparationCleanupPlan?
        ReadPreparationCleanupPlanFileIfPresent(
            string journalDirectory,
            VaultRestorePreparationIntent expectedIntent,
            CancellationToken cancellationToken)
    {
        string cleanupPlanPath =
            Path.Combine(
                journalDirectory,
                VaultRestorePreparationCleanupPlan.FileName);

        FileAttributes attributes;

        try
        {
            attributes =
                File.GetAttributes(cleanupPlanPath);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The preparation cleanup plan is not a regular physical file.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        using FileStream stream =
            OpenRegularJournalFile(
                cleanupPlanPath);

        if (stream.Length <= 0 ||
            stream.Length > MaximumJournalBytes)
        {
            throw new InvalidDataException(
                "The preparation cleanup plan is empty or exceeds its supported size boundary.");
        }

        byte[] serializedPlan =
            new byte[checked((int)stream.Length)];

        ReadExactly(
            stream,
            serializedPlan,
            cancellationToken);

        if (stream.Position != stream.Length)
        {
            Array.Clear(serializedPlan);

            throw new InvalidDataException(
                "The preparation cleanup plan changed while it was being read.");
        }

        try
        {
            using JsonDocument document =
                JsonDocument.Parse(
                    serializedPlan,
                    new JsonDocumentOptions
                    {
                        AllowTrailingCommas = false,
                        CommentHandling = JsonCommentHandling.Disallow,
                        MaxDepth = 64
                    });

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(
                    "The preparation cleanup-plan root must be a JSON object.");
            }

            EnsureNoDuplicateProperties(
                document.RootElement);

            VaultRestorePreparationCleanupPlan plan;

            try
            {
                plan =
                    JsonSerializer.Deserialize<VaultRestorePreparationCleanupPlan>(
                        serializedPlan,
                        SerializerOptions)
                    ?? throw new InvalidDataException(
                        "The preparation cleanup plan did not contain a valid object.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The preparation cleanup-plan serialization is invalid or unsupported.",
                    exception);
            }

            plan.Validate(
                expectedIntent);

            return plan;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The preparation cleanup plan contains invalid JSON.",
                exception);
        }
        finally
        {
            Array.Clear(serializedPlan);
        }
    }

    /// <summary>
    /// Requires the preparation directory to contain only the intent and,
    /// when requested, its cleanup plan.
    /// </summary>
    private static void EnsureOnlyExpectedPreparationEntries(
        string journalDirectory,
        string intentPath,
        string cleanupPlanPath,
        bool requireCleanupPlan)
    {
        EnsurePhysicalDirectory(
            journalDirectory);

        string fullIntentPath =
            Path.GetFullPath(intentPath);

        string fullCleanupPlanPath =
            Path.GetFullPath(cleanupPlanPath);

        string[] existingEntries =
            Directory.GetFileSystemEntries(
                journalDirectory);

        foreach (string entry in existingEntries)
        {
            string fullEntry =
                Path.GetFullPath(entry);

            if (!string.Equals(
                    fullEntry,
                    fullIntentPath,
                    StringComparison.OrdinalIgnoreCase) &&
                !string.Equals(
                    fullEntry,
                    fullCleanupPlanPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "The restore-intent directory contains unexpected entries.");
            }
        }

        if (!FileSystemEntryExists(fullIntentPath))
        {
            throw new InvalidDataException(
                "The restore preparation intent is missing.");
        }

        bool cleanupPlanExists =
            FileSystemEntryExists(fullCleanupPlanPath);

        if (requireCleanupPlan && !cleanupPlanExists)
        {
            throw new InvalidDataException(
                "The expected preparation cleanup plan is missing.");
        }
    }

    /// <summary>
    /// Confirms that one preparation metadata path is a regular file.
    /// </summary>
    private static void EnsureRegularPreparationFile(
        string path)
    {
        FileAttributes attributes =
            File.GetAttributes(path);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A preparation metadata entry is not a regular physical file.");
        }
    }

    /// <summary>
    /// Compares every persisted cleanup-plan field and ordered inventory entry.
    /// </summary>
    private static bool HasSamePreparationCleanupPlanState(
        VaultRestorePreparationCleanupPlan actual,
        VaultRestorePreparationCleanupPlan expected)
    {
        return
            actual.FormatVersion == expected.FormatVersion &&
            actual.OperationId == expected.OperationId &&
            actual.RequestedCandidateDirectoryId ==
                expected.RequestedCandidateDirectoryId &&
            actual.PreviousCandidateDirectoryId ==
                expected.PreviousCandidateDirectoryId &&
            actual.PreviousBackupId == expected.PreviousBackupId &&
            actual.CreatedAtUtc == expected.CreatedAtUtc &&
            string.Equals(
                actual.CanonicalDatabaseSha256,
                expected.CanonicalDatabaseSha256,
                StringComparison.OrdinalIgnoreCase) &&
            actual.Entries.SequenceEqual(
                expected.Entries);
    }
}