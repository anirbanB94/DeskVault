using System.Text.Json;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Persists, reads and retires the durable cleanup authorization associated
/// with a terminal restore journal.
/// </summary>
/// <remarks>
/// A terminal cleanup plan is always subordinate to its authoritative journal.
/// The journal is retained while the plan and operation-owned artifacts are
/// being cleaned. The plan is retired before the journal, which is the final
/// durable recovery authority for the operation.
///
/// This partial class deliberately keeps terminal cleanup metadata separate
/// from the no-journal preparation-cleanup contract.
/// </remarks>
public sealed partial class VaultRestoreJournalStore
{
    /// <summary>
    /// Creates or verifies a terminal cleanup plan bound to the exact
    /// persisted Committed or RolledBack journal.
    /// </summary>
    /// <param name="expectedJournal">
    /// The terminal journal snapshot that authorizes cleanup.
    /// </param>
    /// <param name="plan">
    /// The validated cleanup plan to publish.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the operation before atomic publication.
    /// </param>
    /// <returns>A task representing durable plan publication.</returns>
    /// <exception cref="InvalidDataException">
    /// The journal, plan, preparation intent or journal-directory contents
    /// are invalid.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The persisted journal differs from the expected terminal snapshot.
    /// </exception>
    internal Task CreateTerminalCleanupPlanAsync(
        VaultRestoreJournal expectedJournal,
        VaultRestoreTerminalCleanupPlan plan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedJournal);
        ArgumentNullException.ThrowIfNull(plan);

        cancellationToken.ThrowIfCancellationRequested();

        expectedJournal.Validate();
        VaultRestoreTerminalCleanupPlan.EnsureTerminalJournal(expectedJournal);
        plan.Validate(expectedJournal);

        string? journalDirectory =
            ResolveJournalDirectoryIfPresent() ?? throw new InvalidOperationException(
                "The terminal restore journal directory is not present.");
        EnsurePhysicalDirectory(journalDirectory);

        string journalPath =
            Path.Combine(
                journalDirectory,
                JournalFileName);

        VaultRestoreJournal persistedJournal =
            ReadJournalFile(
                journalPath,
                cancellationToken);

        EnsureExpectedTerminalJournal(
            persistedJournal,
            expectedJournal);

        string cleanupPlanPath =
            Path.Combine(
                journalDirectory,
                VaultRestoreTerminalCleanupPlan.FileName);

        string preparationIntentPath =
            Path.Combine(
                journalDirectory,
                PreparationIntentFileName);

        VaultRestorePreparationIntent? persistedIntent =
            ReadPreparationIntentFileIfPresent(
                journalDirectory,
                cancellationToken);

        EnsurePreparationIntentMatchesTerminalJournal(
            persistedIntent,
            expectedJournal);

        // Only the journal, the matching preparation intent (when present)
        // and the terminal plan may coexist in this directory.
        EnsureOnlyExpectedTerminalCleanupEntries(
            journalDirectory,
            journalPath,
            cleanupPlanPath,
            preparationIntentPath,
            allowPreparationIntent: persistedIntent is not null);

        VaultRestoreTerminalCleanupPlan? existingPlan =
            ReadTerminalCleanupPlanFileIfPresent(
                journalDirectory,
                expectedJournal,
                cancellationToken);

        if (existingPlan is not null)
        {
            if (!HasSameTerminalCleanupPlanState(
                    existingPlan,
                    plan))
            {
                throw new InvalidOperationException(
                    "A different terminal cleanup plan is already persisted.");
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
                    "The serialized terminal cleanup plan exceeds its supported size boundary.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Recheck the journal immediately before publication so a stale
            // caller cannot publish authorization beside another operation.
            VaultRestoreJournal currentJournal =
                ReadJournalFile(
                    journalPath,
                    cancellationToken);

            EnsureExpectedTerminalJournal(
                currentJournal,
                expectedJournal);

            PublishJournalAsync(
                journalDirectory,
                cleanupPlanPath,
                serializedPlan,
                replaceExisting: false,
                cancellationToken);

            VaultRestoreTerminalCleanupPlan? persistedPlan =
                ReadTerminalCleanupPlanFileIfPresent(
                    journalDirectory,
                    expectedJournal,
                    cancellationToken);

            if (persistedPlan is null ||
                !HasSameTerminalCleanupPlanState(
                    persistedPlan,
                    plan))
            {
                throw new InvalidDataException(
                    "The published terminal cleanup plan could not be verified from durable storage.");
            }

            EnsureOnlyExpectedTerminalCleanupEntries(
                journalDirectory,
                journalPath,
                cleanupPlanPath,
                preparationIntentPath,
                allowPreparationIntent: persistedIntent is not null);
        }
        finally
        {
            Array.Clear(serializedPlan);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Reads and validates the terminal cleanup plan bound to the supplied
    /// exact terminal journal.
    /// </summary>
    /// <param name="expectedJournal">
    /// The terminal journal snapshot that must authorize the plan.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the operation before the plan is opened.
    /// </param>
    /// <returns>
    /// The validated plan, or null when no plan has yet been published.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The plan or journal-directory contents are malformed or unexpected.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The persisted journal does not match the expected snapshot.
    /// </exception>
    internal Task<VaultRestoreTerminalCleanupPlan?> ReadTerminalCleanupPlanAsync(
        VaultRestoreJournal expectedJournal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedJournal);

        cancellationToken.ThrowIfCancellationRequested();

        expectedJournal.Validate();
        VaultRestoreTerminalCleanupPlan.EnsureTerminalJournal(expectedJournal);

        string? journalDirectory =
            ResolveJournalDirectoryIfPresent();

        if (journalDirectory is null)
        {
            return Task.FromResult<VaultRestoreTerminalCleanupPlan?>(
                null);
        }

        EnsurePhysicalDirectory(journalDirectory);

        string journalPath =
            Path.Combine(
                journalDirectory,
                JournalFileName);

        VaultRestoreJournal persistedJournal =
            ReadJournalFile(
                journalPath,
                cancellationToken);

        EnsureExpectedTerminalJournal(
            persistedJournal,
            expectedJournal);

        string cleanupPlanPath =
            Path.Combine(
                journalDirectory,
                VaultRestoreTerminalCleanupPlan.FileName);

        string preparationIntentPath =
            Path.Combine(
                journalDirectory,
                PreparationIntentFileName);

        VaultRestorePreparationIntent? persistedIntent =
            ReadPreparationIntentFileIfPresent(
                journalDirectory,
                cancellationToken);

        EnsurePreparationIntentMatchesTerminalJournal(
            persistedIntent,
            expectedJournal);

        EnsureOnlyExpectedTerminalCleanupEntries(
            journalDirectory,
            journalPath,
            cleanupPlanPath,
            preparationIntentPath,
            allowPreparationIntent: persistedIntent is not null);

        VaultRestoreTerminalCleanupPlan? plan =
            ReadTerminalCleanupPlanFileIfPresent(
                journalDirectory,
                expectedJournal,
                cancellationToken);

        return Task.FromResult(plan);
    }

    /// <summary>
    /// Retires the completed terminal cleanup plan and then the exact
    /// authoritative terminal journal.
    /// </summary>
    /// <remarks>
    /// The optional matching preparation intent is retired first because
    /// it is subordinate to the already-published journal.
    ///
    /// The cleanup plan is deleted before the journal. If the process stops
    /// after plan deletion, the journal remains authoritative and startup can
    /// rebuild an inventory and publish a replacement plan.
    ///
    /// The journal is deleted only after the plan and optional preparation
    /// intent are absent and the directory contains no unexpected entries.
    /// If the process stops after journal deletion but before directory
    /// removal, the directory is empty and the journal store recognizes that
    /// state as a clean no-operation condition.
    /// </remarks>
    /// <param name="expectedJournal">
    /// The exact terminal journal that authorized the cleanup.
    /// </param>
    /// <param name="expectedPlan">
    /// The exact persisted plan whose cleanup has completed.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the operation before metadata retirement begins.
    /// </param>
    /// <returns>A task representing metadata retirement.</returns>
    /// <exception cref="InvalidDataException">
    /// The journal directory contains unexpected entries.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The persisted journal or cleanup plan differs from the expected state.
    /// </exception>
    /// <exception cref="IOException">
    /// A metadata file or empty journal directory cannot be retired.
    /// </exception>
    internal async Task RetireTerminalCleanupPlanAndJournalAsync(
        VaultRestoreJournal expectedJournal,
        VaultRestoreTerminalCleanupPlan expectedPlan,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(expectedJournal);
        ArgumentNullException.ThrowIfNull(expectedPlan);

        cancellationToken.ThrowIfCancellationRequested();

        expectedJournal.Validate();
        VaultRestoreTerminalCleanupPlan.EnsureTerminalJournal(expectedJournal);
        expectedPlan.Validate(expectedJournal);

        string? journalDirectory =
            ResolveJournalDirectoryIfPresent() ?? throw new InvalidOperationException(
                "The terminal restore journal directory is no longer present.");
        EnsurePhysicalDirectory(journalDirectory);

        string journalPath =
            Path.Combine(
                journalDirectory,
                JournalFileName);

        string cleanupPlanPath =
            Path.Combine(
                journalDirectory,
                VaultRestoreTerminalCleanupPlan.FileName);

        string preparationIntentPath =
            Path.Combine(
                journalDirectory,
                PreparationIntentFileName);

        VaultRestoreJournal persistedJournal =
            ReadJournalFile(
                journalPath,
                cancellationToken);

        EnsureExpectedTerminalJournal(
            persistedJournal,
            expectedJournal);

        VaultRestorePreparationIntent? persistedIntent =
            ReadPreparationIntentFileIfPresent(
                journalDirectory,
                cancellationToken);

        EnsurePreparationIntentMatchesTerminalJournal(
            persistedIntent,
            expectedJournal);

        VaultRestoreTerminalCleanupPlan? persistedPlan =
            ReadTerminalCleanupPlanFileIfPresent(
                journalDirectory,
                expectedJournal,
                cancellationToken);

        if (persistedPlan is null ||
            !HasSameTerminalCleanupPlanState(
                persistedPlan,
                expectedPlan))
        {
            throw new InvalidOperationException(
                "The persisted terminal cleanup plan does not match the expected completed plan.");
        }

        EnsureOnlyExpectedTerminalCleanupEntries(
            journalDirectory,
            journalPath,
            cleanupPlanPath,
            preparationIntentPath,
            allowPreparationIntent: persistedIntent is not null);

        cancellationToken.ThrowIfCancellationRequested();

        // From this point, finish metadata retirement without cancellation
        // leaving a partially retired terminal authority chain.
        if (persistedIntent is not null)
        {
            await RetirePreparationIntentAsync(
                persistedIntent,
                expectedJournal,
                CancellationToken.None).ConfigureAwait(false);
        }

        EnsureOnlyExpectedTerminalCleanupEntries(
            journalDirectory,
            journalPath,
            cleanupPlanPath,
            preparationIntentPath,
            allowPreparationIntent: false);

        EnsureRegularTerminalMetadataFile(cleanupPlanPath);

        // Retire the plan first. The terminal journal remains authoritative.
        File.Delete(cleanupPlanPath);

        if (FileSystemEntryExists(cleanupPlanPath))
        {
            throw new IOException(
                "The terminal cleanup plan could not be retired.");
        }

        VaultRestoreJournal journalBeforeRetirement =
            ReadJournalFile(
                journalPath,
                CancellationToken.None);

        EnsureExpectedTerminalJournal(
            journalBeforeRetirement,
            expectedJournal);

        EnsureOnlyExpectedTerminalCleanupEntries(
            journalDirectory,
            journalPath,
            cleanupPlanPath,
            preparationIntentPath,
            allowPreparationIntent: false);

        EnsureRegularTerminalMetadataFile(journalPath);

        // The journal is the final durable authority and is deleted last.
        File.Delete(journalPath);

        if (FileSystemEntryExists(journalPath))
        {
            throw new IOException(
                "The terminal restore journal could not be retired.");
        }

        if (Directory.EnumerateFileSystemEntries(journalDirectory).Any())
        {
            throw new InvalidDataException(
                "The terminal restore journal directory contains unexpected entries after cleanup retirement.");
        }

        Directory.Delete(
            journalDirectory,
            recursive: false);

        if (FileSystemEntryExists(journalDirectory))
        {
            throw new IOException(
                "The empty terminal restore journal directory could not be retired.");
        }
    }

    /// <summary>
    /// Reads and strictly validates a terminal cleanup-plan file when present.
    /// </summary>
    private static VaultRestoreTerminalCleanupPlan?
        ReadTerminalCleanupPlanFileIfPresent(
            string journalDirectory,
            VaultRestoreJournal expectedJournal,
            CancellationToken cancellationToken)
    {
        string cleanupPlanPath =
            Path.Combine(
                journalDirectory,
                VaultRestoreTerminalCleanupPlan.FileName);

        FileAttributes attributes;

        try
        {
            attributes = File.GetAttributes(cleanupPlanPath);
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
                "The terminal cleanup plan is not a regular physical file.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        using FileStream stream =
            OpenRegularJournalFile(cleanupPlanPath);

        if (stream.Length <= 0 ||
            stream.Length > MaximumJournalBytes)
        {
            throw new InvalidDataException(
                "The terminal cleanup plan is empty or exceeds its supported size boundary.");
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
                "The terminal cleanup plan changed while it was being read.");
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
                    "The terminal cleanup-plan root must be a JSON object.");
            }

            EnsureNoDuplicateProperties(document.RootElement);

            VaultRestoreTerminalCleanupPlan plan;

            try
            {
                plan =
                    JsonSerializer.Deserialize<VaultRestoreTerminalCleanupPlan>(
                        serializedPlan,
                        SerializerOptions)
                    ?? throw new InvalidDataException(
                        "The terminal cleanup plan did not contain a valid object.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The terminal cleanup-plan serialization is invalid or unsupported.",
                    exception);
            }

            plan.Validate(expectedJournal);

            return plan;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The terminal cleanup plan contains invalid JSON.",
                exception);
        }
        finally
        {
            Array.Clear(serializedPlan);
        }
    }

    /// <summary>
    /// Verifies that a persisted journal is the exact terminal snapshot
    /// expected by the caller.
    /// </summary>
    private static void EnsureExpectedTerminalJournal(
        VaultRestoreJournal actualJournal,
        VaultRestoreJournal expectedJournal)
    {
        if (actualJournal != expectedJournal)
        {
            throw new InvalidOperationException(
                "The persisted restore journal no longer matches the expected terminal state.");
        }

        VaultRestoreTerminalCleanupPlan.EnsureTerminalJournal(actualJournal);
    }

    /// <summary>
    /// Validates an optional preparation intent that remains beside a
    /// terminal journal after an interrupted intent-retirement step.
    /// </summary>
    private static void EnsurePreparationIntentMatchesTerminalJournal(
        VaultRestorePreparationIntent? intent,
        VaultRestoreJournal journal)
    {
        if (intent is null)
        {
            return;
        }

        intent.Validate();

        if (intent.OperationId != journal.OperationId ||
            intent.RequestedCandidateDirectoryId != journal.CandidateDirectoryId ||
            intent.PreviousCandidateDirectoryId != journal.PreviousCandidateDirectoryId ||
            intent.PreviousBackupId != journal.PreviousBackupId ||
            !string.Equals(
                intent.CanonicalDatabaseSha256,
                journal.CanonicalDatabaseSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The remaining preparation intent does not match the terminal restore journal.");
        }
    }

    /// <summary>
    /// Requires the journal directory to contain only the authoritative
    /// journal, the terminal plan when present and an optional matching
    /// preparation intent.
    /// </summary>
    private static void EnsureOnlyExpectedTerminalCleanupEntries(
        string journalDirectory,
        string journalPath,
        string cleanupPlanPath,
        string preparationIntentPath,
        bool allowPreparationIntent)
    {
        EnsurePhysicalDirectory(journalDirectory);

        string fullJournalPath =
            Path.GetFullPath(journalPath);

        string fullCleanupPlanPath =
            Path.GetFullPath(cleanupPlanPath);

        string fullPreparationIntentPath =
            Path.GetFullPath(preparationIntentPath);

        foreach (string entry in Directory.GetFileSystemEntries(journalDirectory))
        {
            string fullEntry =
                Path.GetFullPath(entry);

            bool isExpected =
                string.Equals(
                    fullEntry,
                    fullJournalPath,
                    StringComparison.OrdinalIgnoreCase) ||
                string.Equals(
                    fullEntry,
                    fullCleanupPlanPath,
                    StringComparison.OrdinalIgnoreCase) ||
                allowPreparationIntent &&
                string.Equals(
                    fullEntry,
                    fullPreparationIntentPath,
                    StringComparison.OrdinalIgnoreCase);

            if (!isExpected)
            {
                throw new InvalidDataException(
                    "The terminal restore journal directory contains unexpected entries.");
            }
        }
    }

    /// <summary>
    /// Confirms that one terminal metadata path is a regular physical file.
    /// </summary>
    private static void EnsureRegularTerminalMetadataFile(
        string path)
    {
        FileAttributes attributes =
            File.GetAttributes(path);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A terminal restore metadata entry is not a regular physical file.");
        }
    }

    /// <summary>
    /// Compares every persisted identity, journal snapshot and ordered
    /// inventory entry of two terminal cleanup plans.
    /// </summary>
    private static bool HasSameTerminalCleanupPlanState(
        VaultRestoreTerminalCleanupPlan actual,
        VaultRestoreTerminalCleanupPlan expected)
    {
        return
            actual.FormatVersion == expected.FormatVersion &&
            actual.OperationId == expected.OperationId &&
            actual.RequestedBackupId == expected.RequestedBackupId &&
            actual.CandidateDirectoryId == expected.CandidateDirectoryId &&
            actual.PreviousBackupId == expected.PreviousBackupId &&
            actual.PreviousCandidateDirectoryId == expected.PreviousCandidateDirectoryId &&
            actual.Phase == expected.Phase &&
            actual.JournalCreatedAtUtc == expected.JournalCreatedAtUtc &&
            actual.JournalUpdatedAtUtc == expected.JournalUpdatedAtUtc &&
            actual.CreatedAtUtc == expected.CreatedAtUtc &&
            string.Equals(
                actual.VaultIdentity,
                expected.VaultIdentity,
                StringComparison.Ordinal) &&
            string.Equals(
                actual.CanonicalDatabaseSha256,
                expected.CanonicalDatabaseSha256,
                StringComparison.OrdinalIgnoreCase) &&
            string.Equals(
                actual.RequestedCandidateDatabaseSha256,
                expected.RequestedCandidateDatabaseSha256,
                StringComparison.OrdinalIgnoreCase) &&
            string.Equals(
                actual.PreviousCandidateDatabaseSha256,
                expected.PreviousCandidateDatabaseSha256,
                StringComparison.OrdinalIgnoreCase) &&
            actual.Entries.SequenceEqual(expected.Entries);
    }
}
