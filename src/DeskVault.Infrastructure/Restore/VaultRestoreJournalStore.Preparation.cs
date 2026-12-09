using System.Text.Json;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Persists the write-ahead preparation intent alongside the authoritative
/// restore journal.
/// </summary>
/// <remarks>
/// The preparation intent is published with the same-directory,
/// write-through publication mechanism as the restore journal. Its presence
/// without a complete restore journal causes startup admission to fail closed.
/// </remarks>
public sealed partial class VaultRestoreJournalStore
{
    private const string PreparationIntentFileName =
        "restore.preparation";

    /// <summary>
    /// Creates the write-ahead preparation intent before restore-owned
    /// candidate or rollback artifacts are created.
    /// </summary>
    /// <exception cref="IOException">
    /// A restore journal or another preparation intent already exists.
    /// </exception>
    internal Task CreatePreparationIntentAsync(
        VaultRestorePreparationIntent intent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);

        cancellationToken.ThrowIfCancellationRequested();
        intent.Validate();

        // A terminal or nonterminal journal must never be replaced by a
        // new preparation attempt. Refuse before creating any new artifacts.
        string? existingDirectory =
            ResolveJournalDirectoryIfPresent();

        if (existingDirectory is not null)
        {
            string existingJournalPath =
                Path.Combine(
                    existingDirectory,
                    JournalFileName);

            string existingIntentPath =
                Path.Combine(
                    existingDirectory,
                    PreparationIntentFileName);

            if (FileSystemEntryExists(existingJournalPath) ||
                FileSystemEntryExists(existingIntentPath))
            {
                throw new IOException(
                    "A restore journal or preparation intent already exists. The existing operation must be resolved before another restore can begin.");
            }
        }

        string journalDirectory =
            ResolveJournalDirectory(
                createIfMissing: true);

        string intentPath =
            Path.Combine(
                journalDirectory,
                PreparationIntentFileName);

        byte[] serializedIntent =
            SerializePreparationIntent(intent);

        try
        {
            PublishJournalAsync(
                journalDirectory,
                intentPath,
                serializedIntent,
                replaceExisting: false,
                cancellationToken);

            return Task.CompletedTask;
        }
        finally
        {
            Array.Clear(serializedIntent);
        }
    }

    /// <summary>
    /// Reads and validates the durable preparation intent, when present.
    /// </summary>
    internal Task<VaultRestorePreparationIntent?> ReadPreparationIntentAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? journalDirectory =
            ResolveJournalDirectoryIfPresent();

        if (journalDirectory is null)
        {
            return Task.FromResult<VaultRestorePreparationIntent?>(
                null);
        }

        return Task.FromResult(
            ReadPreparationIntentFileIfPresent(
                journalDirectory,
                cancellationToken));
    }

    /// <summary>
    /// Retires an interrupted preparation intent when no restore journal
    /// was published.
    /// </summary>
    /// <remarks>
    /// The method requires the exact persisted intent, an absent journal,
    /// and a journal directory containing no other entries. It removes only
    /// the intent file and then the now-empty journal directory. Parent
    /// coordination directories are retained.
    /// </remarks>
    internal Task RetirePreparationIntentWithoutJournalAsync(
        VaultRestorePreparationIntent intent,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);

        cancellationToken.ThrowIfCancellationRequested();
        intent.Validate();

        string? journalDirectory =
            ResolveJournalDirectoryIfPresent() ?? throw new InvalidOperationException(
                "The preparation-intent directory is no longer present.");
        EnsurePhysicalDirectory(journalDirectory);

        string journalPath =
            Path.Combine(
                journalDirectory,
                JournalFileName);

        if (FileSystemEntryExists(journalPath))
        {
            throw new InvalidOperationException(
                "A restore journal exists. The no-journal preparation-intent retirement path cannot be used.");
        }

        VaultRestorePreparationIntent? persistedIntent =
            ReadPreparationIntentFileIfPresent(
                journalDirectory,
                cancellationToken) ?? throw new InvalidOperationException(
                "The expected preparation intent is no longer persisted.");
        if (persistedIntent != intent)
        {
            throw new InvalidOperationException(
                "The persisted preparation intent does not match the expected operation.");
        }

        string intentPath =
            Path.Combine(
                journalDirectory,
                PreparationIntentFileName);

        string[] existingEntries =
            Directory.GetFileSystemEntries(journalDirectory);

        if (existingEntries.Length != 1 ||
            !string.Equals(
                Path.GetFullPath(existingEntries[0]),
                Path.GetFullPath(intentPath),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The restore-intent directory contains unexpected entries and cannot be safely retired.");
        }

        FileAttributes attributes =
            File.GetAttributes(intentPath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The restore preparation intent is not a regular physical file.");
        }

        // Recheck the journal boundary immediately before deleting the intent.
        if (FileSystemEntryExists(journalPath))
        {
            throw new InvalidOperationException(
                "A restore journal appeared before preparation-intent retirement.");
        }

        File.Delete(intentPath);

        if (FileSystemEntryExists(intentPath))
        {
            throw new IOException(
                "The restore preparation intent could not be retired.");
        }

        // Do not recursively delete. The directory must still be empty.
        if (Directory.EnumerateFileSystemEntries(journalDirectory).Any())
        {
            throw new InvalidDataException(
                "The restore-intent directory contains unexpected entries after intent retirement.");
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
    /// Retires the preparation intent only after a matching authoritative
    /// Prepared or terminal restore journal has been read from durable storage.
    /// </summary>
    /// <remarks>
    /// The operation is idempotent. A missing intent means that a previous
    /// invocation already retired it. A mismatched intent is never deleted.
    /// </remarks>
    internal Task RetirePreparationIntentAsync(
        VaultRestorePreparationIntent intent,
        VaultRestoreJournal expectedJournal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(intent);
        ArgumentNullException.ThrowIfNull(expectedJournal);

        cancellationToken.ThrowIfCancellationRequested();

        intent.Validate();
        expectedJournal.Validate();

        if (expectedJournal.Phase is not
            VaultRestoreJournalPhase.Prepared and not
            VaultRestoreJournalPhase.Committed and not
            VaultRestoreJournalPhase.RolledBack)
        {
            throw new InvalidDataException(
                "A preparation intent cannot be retired before the matching restore journal is Prepared or terminal.");
        }

        if (intent.OperationId != expectedJournal.OperationId ||
            intent.RequestedCandidateDirectoryId != expectedJournal.CandidateDirectoryId ||
            intent.PreviousCandidateDirectoryId != expectedJournal.PreviousCandidateDirectoryId ||
            !string.Equals(
                intent.CanonicalDatabaseSha256,
                expectedJournal.CanonicalDatabaseSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The preparation intent does not match the supplied restore journal.");
        }

        string journalDirectory =
            ResolveJournalDirectory(
                createIfMissing: false);

        string journalPath =
            Path.Combine(
                journalDirectory,
                JournalFileName);

        VaultRestoreJournal durableJournal =
            ReadJournalFile(
                journalPath,
                cancellationToken);

        if (durableJournal != expectedJournal)
        {
            throw new InvalidOperationException(
                "The durable restore journal no longer matches the expected state for preparation-intent retirement.");
        }

        VaultRestorePreparationIntent? persistedIntent =
            ReadPreparationIntentFileIfPresent(
                journalDirectory,
                cancellationToken);

        if (persistedIntent is null)
        {
            return Task.CompletedTask;
        }

        if (persistedIntent != intent)
        {
            throw new InvalidOperationException(
                "The persisted restore preparation intent no longer matches the expected operation.");
        }

        string intentPath =
            Path.Combine(
                journalDirectory,
                PreparationIntentFileName);

        FileAttributes attributes =
            File.GetAttributes(intentPath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The restore preparation intent is not a regular physical file.");
        }

        // Delete only the exact regular file whose contents were just
        // validated against the durable restore journal.
        File.Delete(intentPath);

        if (FileSystemEntryExists(intentPath))
        {
            throw new IOException(
                "The restore preparation intent could not be retired.");
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Serializes and validates a preparation intent before publication.
    /// </summary>
    private static byte[] SerializePreparationIntent(
        VaultRestorePreparationIntent intent)
    {
        byte[] serializedIntent =
            JsonSerializer.SerializeToUtf8Bytes(
                intent,
                SerializerOptions);

        if (serializedIntent.Length == 0 ||
            serializedIntent.LongLength > MaximumJournalBytes)
        {
            Array.Clear(serializedIntent);

            throw new InvalidDataException(
                "The serialized restore preparation intent exceeds its supported size boundary.");
        }

        return serializedIntent;
    }

    /// <summary>
    /// Reads a preparation intent only when its path exists as a regular
    /// filesystem entry. A reparse point or directory is rejected.
    /// </summary>
    private static VaultRestorePreparationIntent? ReadPreparationIntentFileIfPresent(
        string journalDirectory,
        CancellationToken cancellationToken)
    {
        string intentPath =
            Path.Combine(
                journalDirectory,
                PreparationIntentFileName);

        FileAttributes attributes;

        try
        {
            attributes = File.GetAttributes(intentPath);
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
                "The restore preparation intent is not a regular physical file.");
        }

        return ReadPreparationIntentFile(
            intentPath,
            cancellationToken);
    }

    /// <summary>
    /// Reads and strictly validates the serialized preparation-intent file.
    /// </summary>
    private static VaultRestorePreparationIntent ReadPreparationIntentFile(
        string intentPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using FileStream stream =
            OpenRegularJournalFile(intentPath);

        if (stream.Length <= 0 ||
            stream.Length > MaximumJournalBytes)
        {
            throw new InvalidDataException(
                "The restore preparation intent is empty or exceeds its supported size boundary.");
        }

        byte[] serializedIntent =
            new byte[checked((int)stream.Length)];

        ReadExactly(
            stream,
            serializedIntent,
            cancellationToken);

        if (stream.Position != stream.Length)
        {
            throw new InvalidDataException(
                "The restore preparation intent changed while it was being read.");
        }

        try
        {
            using JsonDocument document =
                JsonDocument.Parse(
                    serializedIntent,
                    new JsonDocumentOptions
                    {
                        AllowTrailingCommas = false,
                        CommentHandling = JsonCommentHandling.Disallow,
                        MaxDepth = 16
                    });

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(
                    "The restore preparation-intent root must be a JSON object.");
            }

            EnsureNoDuplicateProperties(
                document.RootElement);

            VaultRestorePreparationIntent intent;

            try
            {
                intent =
                    JsonSerializer.Deserialize<VaultRestorePreparationIntent>(
                        serializedIntent,
                        SerializerOptions)
                    ?? throw new InvalidDataException(
                        "The restore preparation intent did not contain a valid object.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The restore preparation-intent serialization is invalid or unsupported.",
                    exception);
            }

            intent.Validate();

            return intent;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The restore preparation intent contains invalid JSON.",
                exception);
        }
        finally
        {
            Array.Clear(serializedIntent);
        }
    }

    /// <summary>
    /// Determines whether any filesystem entry already occupies a path.
    /// Access and path errors other than a genuinely missing entry propagate.
    /// </summary>
    private static bool FileSystemEntryExists(
        string path)
    {
        try
        {
            _ = File.GetAttributes(path);
            return true;
        }
        catch (FileNotFoundException)
        {
            return false;
        }
        catch (DirectoryNotFoundException)
        {
            return false;
        }
    }
}
