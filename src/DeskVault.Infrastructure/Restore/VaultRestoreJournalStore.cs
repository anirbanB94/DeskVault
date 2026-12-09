using DeskVault.Infrastructure.Services;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Persists and retrieves the durable state of a vault restore operation.
/// </summary>
/// <remarks>
/// The store uses one journal per canonical vault. The caller must hold
/// exclusive whole-vault maintenance ownership while creating or changing
/// the journal.
///
/// Journal updates are written to a uniquely created temporary file in the
/// journal directory, flushed to disk, and atomically renamed over the
/// previous journal. The rename uses the Windows write-through flag.
///
/// The journal contains only non-secret operation metadata. It must never
/// contain plaintext keys, protected key bytes, document content, credentials,
/// or serialized exception details.
/// </remarks>
public sealed partial class VaultRestoreJournalStore
{
    private const string SecurityDirectoryName =
        "Security";

    private const string CoordinationDirectoryName =
        "Coordination";

    private const string RestoreDirectoryName =
        "VaultRestore";

    private const string JournalFileName =
        "restore.journal";

    private const long MaximumJournalBytes =
        64 * 1024;

    private const int FileBufferSize =
        81920;

    private const uint GenericRead =
        0x80000000;

    private const uint FileShareRead =
        0x00000001;

    private const uint OpenExisting =
        3;

    private const uint FileFlagOpenReparsePoint =
        0x00200000;

    private const uint MoveFileReplaceExisting =
        0x00000001;

    private const uint MoveFileWriteThrough =
        0x00000008;

    private const int FileAttributeTagInfo =
        9;

    private const uint FileAttributeTagInformationSize =
        sizeof(uint) * 2;

    private const int ErrorFileNotFound = 2;

    private const int ErrorPathNotFound = 3;

    private readonly CanonicalVaultDirectoryResolver
        _vaultDirectoryResolver;

    private readonly IVaultRestoreCheckpoint
        _checkpoint;

    private static readonly JsonSerializerOptions SerializerOptions =
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            WriteIndented = true,
            MaxDepth = 16
        };

    /// <summary>
    /// Initializes the journal store for the configured canonical vault.
    /// </summary>
    /// <param name="vaultDirectoryResolver">
    /// Resolves the physical identity of the configured vault.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The supplied resolver is null.
    /// </exception>
    public VaultRestoreJournalStore(
        CanonicalVaultDirectoryResolver vaultDirectoryResolver)
        : this(
            vaultDirectoryResolver,
            new NoOpVaultRestoreCheckpoint())
    {
    }

    /// <summary>
    /// Initializes the journal store with its deterministic checkpoint observer.
    /// </summary>
    /// <param name="vaultDirectoryResolver">
    /// Resolves the physical identity of the configured vault.
    /// </param>
    /// <param name="checkpoint">
    /// Observes durable journal publications.
    /// </param>
    internal VaultRestoreJournalStore(
        CanonicalVaultDirectoryResolver vaultDirectoryResolver,
        IVaultRestoreCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(
            vaultDirectoryResolver);

        ArgumentNullException.ThrowIfNull(
            checkpoint);

        _vaultDirectoryResolver =
            vaultDirectoryResolver;

        _checkpoint =
            checkpoint;
    }

    /// <summary>
    /// Creates the initial durable journal for a fully prepared restore.
    /// </summary>
    /// <param name="journal">
    /// The validated journal in its initial Prepared phase.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the operation before journal publication.
    /// </param>
    /// <returns>
    /// A task representing journal creation.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The supplied journal is null.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The journal is invalid or is not in its initial Prepared phase.
    /// </exception>
    /// <exception cref="IOException">
    /// A journal already exists or a filesystem operation fails.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation occurs before the initial journal is published.
    /// </exception>
    internal async Task CreateAsync(
        VaultRestoreJournal journal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(
            journal);

        cancellationToken.ThrowIfCancellationRequested();

        journal.Validate();

        if (journal.Phase != VaultRestoreJournalPhase.Prepared)
        {
            throw new InvalidDataException(
                "A restore journal must be created in the Prepared phase.");
        }

        string journalDirectory =
            ResolveJournalDirectory(
                createIfMissing: true);

        string journalPath =
            Path.Combine(
                journalDirectory,
                JournalFileName);

        byte[] serializedJournal =
            SerializeJournal(journal);

        try
        {
            PublishJournalAsync(
                journalDirectory,
                journalPath,
                serializedJournal,
                replaceExisting: false,
                cancellationToken);
        }
        finally
        {
            Array.Clear(
                serializedJournal);
        }

        // The initial Prepared state is a durable restore-journal transition.
        // Publish the checkpoint only after the write-through rename succeeds.
        await _checkpoint.ReachAsync(
            new VaultRestoreCheckpoint(
                VaultRestoreCheckpointKind.JournalPhasePublished,
                journal.Phase),
            CancellationToken.None).ConfigureAwait(false);
    }

    /// <summary>
    /// Reads and validates the current durable restore journal, when present.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token used to cancel the read before opening the journal.
    /// </param>
    /// <returns>
    /// The validated journal, or null when no journal exists.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The journal is malformed, unsupported, oversized, or redirected
    /// through a reparse point.
    /// </exception>
    /// <exception cref="IOException">
    /// The journal cannot be read safely.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// Access to the journal or its containing directory is denied.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation is requested before the journal is opened.
    /// </exception>
    internal Task<VaultRestoreJournal?> ReadAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // A startup read must not create a journal directory merely because
        // the vault has never performed a restore.
        string? journalDirectory =
            ResolveJournalDirectoryIfPresent();

        if (journalDirectory is null)
        {
            return Task.FromResult<VaultRestoreJournal?>(
                null);
        }

        string journalPath =
            Path.Combine(
                journalDirectory,
                JournalFileName);

        VaultRestoreJournal? journal;

        try
        {
            journal =
                ReadJournalFile(
                    journalPath,
                    cancellationToken);
        }
        catch (FileNotFoundException exception)
        {
            // A preparation intent is the authoritative write-ahead record
            // until the complete Prepared journal has been published.
            if (ReadPreparationIntentFileIfPresent(
                    journalDirectory,
                    cancellationToken) is not null)
            {
                return Task.FromResult<VaultRestoreJournal?>(
                    null);
            }

            // Intent retirement and empty-directory removal are separate
            // filesystem operations. If the process stopped between them,
            // an empty journal directory is a clean no-operation state.
            if (!Directory.EnumerateFileSystemEntries(journalDirectory).Any())
            {
                return Task.FromResult<VaultRestoreJournal?>(
                    null);
            }

            throw new InvalidDataException(
                "The restore journal is missing from an existing restore-journal directory containing unexpected entries.",
                exception);
        }
        catch (DirectoryNotFoundException exception)
        {
            throw new InvalidDataException(
                "The restore-journal directory changed during startup inspection.",
                exception);
        }

        return Task.FromResult<VaultRestoreJournal?>(
            journal);
    }

    /// <summary>
    /// Durably persists one permitted transition from the expected current
    /// journal state to the supplied next state.
    /// </summary>
    /// <param name="expectedCurrent">
    /// The journal state that the caller previously read.
    /// </param>
    /// <param name="nextJournal">
    /// The next journal state produced by the current journal's
    /// <see cref="VaultRestoreJournal.TransitionTo"/> operation.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the operation before atomic replacement.
    /// </param>
    /// <returns>
    /// A task representing durable transition publication.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Either supplied journal is null.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The supplied transition changes immutable operation identity,
    /// uses a non-monotonic timestamp, or otherwise contains invalid state.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The persisted journal differs from the expected current state.
    /// </exception>
    /// <exception cref="IOException">
    /// The journal cannot be safely read or replaced.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation occurs before atomic replacement.
    /// </exception>
    internal async Task<VaultRestoreJournal> PersistTransitionAsync(
        VaultRestoreJournal expectedCurrent,
        VaultRestoreJournal nextJournal,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(
            expectedCurrent);

        ArgumentNullException.ThrowIfNull(
            nextJournal);

        cancellationToken.ThrowIfCancellationRequested();

        expectedCurrent.Validate();
        nextJournal.Validate();

        if (nextJournal.CreatedAtUtc != expectedCurrent.CreatedAtUtc ||
            nextJournal.OperationId != expectedCurrent.OperationId ||
            nextJournal.RequestedBackupId != expectedCurrent.RequestedBackupId ||
            nextJournal.CandidateDirectoryId != expectedCurrent.CandidateDirectoryId ||
            nextJournal.PreviousBackupId != expectedCurrent.PreviousBackupId ||
            nextJournal.PreviousCandidateDirectoryId !=
                expectedCurrent.PreviousCandidateDirectoryId ||
            !string.Equals(
                nextJournal.VaultIdentity,
                expectedCurrent.VaultIdentity,
                StringComparison.Ordinal) ||
            !string.Equals(
                nextJournal.CanonicalDatabaseSha256,
                expectedCurrent.CanonicalDatabaseSha256,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                nextJournal.RequestedCandidateDatabaseSha256,
                expectedCurrent.RequestedCandidateDatabaseSha256,
                StringComparison.OrdinalIgnoreCase) ||
            !string.Equals(
                nextJournal.PreviousCandidateDatabaseSha256,
                expectedCurrent.PreviousCandidateDatabaseSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A restore journal transition cannot change the operation's immutable identity.");
        }

        if (nextJournal.UpdatedAtUtc < expectedCurrent.UpdatedAtUtc)
        {
            throw new InvalidDataException(
                "A restore journal transition cannot move its UTC timestamp backwards.");
        }

        // Recompute the transition using the state machine instead of
        // trusting a caller-created record with arbitrary property changes.
        VaultRestoreJournal expectedNext =
            expectedCurrent.TransitionTo(
                nextJournal.Phase,
                nextJournal.UpdatedAtUtc);

        if (expectedNext != nextJournal)
        {
            throw new InvalidDataException(
                "The requested journal snapshot is not the permitted transition from the expected current state.");
        }

        string journalDirectory =
            ResolveJournalDirectory(
                createIfMissing: false);

        string journalPath =
            Path.Combine(
                journalDirectory,
                JournalFileName);

        VaultRestoreJournal persistedJournal =
            ReadJournalFile(
                journalPath,
                cancellationToken);

        // The caller cannot overwrite a journal that another transition
        // has already advanced, or one belonging to a different operation.
        if (persistedJournal != expectedCurrent)
        {
            throw new InvalidOperationException(
                "The persisted restore journal no longer matches the expected current state.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        byte[] serializedJournal =
            SerializeJournal(nextJournal);

        try
        {
            PublishJournalAsync(
                journalDirectory,
                journalPath,
                serializedJournal,
                replaceExisting: true,
                cancellationToken);
        }
        finally
        {
            Array.Clear(
                serializedJournal);
        }

        // Emit the checkpoint centrally so every production writer,
        // including startup recovery and service-owned transitions, observes
        // the same post-publication boundary.
        await _checkpoint.ReachAsync(
            new VaultRestoreCheckpoint(
                VaultRestoreCheckpointKind.JournalPhasePublished,
                nextJournal.Phase),
            CancellationToken.None).ConfigureAwait(false);

        return nextJournal;
    }

    /// <summary>
    /// Serializes and validates a journal before it is written.
    /// </summary>
    private static byte[] SerializeJournal(
        VaultRestoreJournal journal)
    {
        byte[] serializedJournal =
            JsonSerializer.SerializeToUtf8Bytes(
                journal,
                SerializerOptions);

        if (serializedJournal.Length == 0 ||
            serializedJournal.LongLength > MaximumJournalBytes)
        {
            Array.Clear(
                serializedJournal);

            throw new InvalidDataException(
                "The serialized restore journal exceeds its supported size boundary.");
        }

        return serializedJournal;
    }

    /// <summary>
    /// Reads a journal from an existing regular file using a handle that
    /// does not follow a final-component reparse point.
    /// </summary>
    private static VaultRestoreJournal ReadJournalFile(
        string journalPath,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using FileStream stream =
            OpenRegularJournalFile(
                journalPath);

        if (stream.Length <= 0 ||
            stream.Length > MaximumJournalBytes)
        {
            throw new InvalidDataException(
                "The restore journal is empty or exceeds its supported size boundary.");
        }

        byte[] serializedJournal =
            new byte[checked((int)stream.Length)];

        ReadExactly(
            stream,
            serializedJournal,
            cancellationToken);

        if (stream.Position != stream.Length)
        {
            throw new InvalidDataException(
                "The restore journal changed while it was being read.");
        }

        try
        {
            using JsonDocument document =
                JsonDocument.Parse(
                    serializedJournal,
                    new JsonDocumentOptions
                    {
                        AllowTrailingCommas = false,
                        CommentHandling = JsonCommentHandling.Disallow,
                        MaxDepth = 16
                    });

            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(
                    "The restore journal root must be a JSON object.");
            }

            EnsureNoDuplicateProperties(
                document.RootElement);

            VaultRestoreJournal journal;

            try
            {
                journal =
                    JsonSerializer.Deserialize<VaultRestoreJournal>(
                        serializedJournal,
                        SerializerOptions)
                    ?? throw new InvalidDataException(
                        "The restore journal did not contain a valid object.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The restore journal serialization is invalid or unsupported.",
                    exception);
            }

            journal.Validate();

            return journal;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The restore journal contains invalid JSON.",
                exception);
        }
        finally
        {
            Array.Clear(
                serializedJournal);
        }
    }

    /// <summary>
    /// Rejects duplicate property names at every object level in the
    /// serialized journal.
    /// </summary>
    private static void EnsureNoDuplicateProperties(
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
                        "The restore journal contains a duplicate JSON property.");
                }

                EnsureNoDuplicateProperties(
                    property.Value);
            }

            return;
        }

        if (element.ValueKind == JsonValueKind.Array)
        {
            foreach (JsonElement item in element.EnumerateArray())
            {
                EnsureNoDuplicateProperties(
                    item);
            }
        }
    }

    /// <summary>
    /// Creates a temporary journal file, flushes it to disk, and publishes
    /// it through a same-directory write-through rename.
    /// </summary>
    private static void PublishJournalAsync(
        string journalDirectory,
        string journalPath,
        ReadOnlyMemory<byte> serializedJournal,
        bool replaceExisting,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        EnsurePhysicalDirectory(
            journalDirectory);

        string temporaryFilePath =
            Path.Combine(
                journalDirectory,
                $".restore-journal-{Guid.NewGuid():N}.tmp");

        bool ownsTemporaryFile = false;

        try
        {
            // CreateNew prevents an existing filesystem entry from being
            // adopted or overwritten by this journal operation.
            using (var stream = new FileStream(
                       temporaryFilePath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       FileBufferSize,
                       FileOptions.Asynchronous |
                       FileOptions.WriteThrough))
            {
                // Ownership is established only after CreateNew succeeds.
                ownsTemporaryFile = true;

                stream.Write(
                    serializedJournal.Span);

                stream.Flush(
                    flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Revalidate the containing directory immediately before
            // publication. The temporary and durable files are siblings.
            EnsurePhysicalDirectory(
                journalDirectory);

            uint moveFlags =
                MoveFileWriteThrough;

            if (replaceExisting)
            {
                moveFlags |=
                    MoveFileReplaceExisting;
            }

            if (!MoveFileExW(
                    temporaryFilePath,
                    journalPath,
                    moveFlags))
            {
                int errorCode =
                    Marshal.GetLastPInvokeError();

                throw CreateJournalIoException(
                    "publish the durable restore journal",
                    errorCode);
            }
        }
        finally
        {
            // Never delete a path that this operation failed to create.
            if (ownsTemporaryFile)
            {
                TryDeleteOwnedTemporaryFile(
                    temporaryFilePath);
            }
        }
    }

    /// <summary>
    /// Resolves the journal directory and optionally creates its directory
    /// levels beneath the canonical vault root.
    /// </summary>
    private string ResolveJournalDirectory(
        bool createIfMissing)
    {
        string canonicalVaultRoot =
            _vaultDirectoryResolver.Resolve();

        EnsurePhysicalDirectory(
            canonicalVaultRoot);

        string currentDirectory =
            canonicalVaultRoot;

        string[] relativeDirectories =
        [
            SecurityDirectoryName,
            CoordinationDirectoryName,
            RestoreDirectoryName
        ];

        foreach (string directoryName in relativeDirectories)
        {
            currentDirectory =
                Path.Combine(
                    currentDirectory,
                    directoryName);

            if (createIfMissing)
            {
                Directory.CreateDirectory(
                    currentDirectory);
            }

            EnsurePhysicalDirectory(
                currentDirectory);
        }

        return currentDirectory;
    }

    /// <summary>
    /// Resolves the journal directory only when the complete directory chain
    /// already exists. It does not create directories during startup inspection.
    /// </summary>
    private string? ResolveJournalDirectoryIfPresent()
    {
        string canonicalVaultRoot =
            _vaultDirectoryResolver.Resolve();

        EnsurePhysicalDirectory(
            canonicalVaultRoot);

        string currentDirectory =
            canonicalVaultRoot;

        string[] relativeDirectories =
        [
            SecurityDirectoryName,
            CoordinationDirectoryName,
            RestoreDirectoryName
        ];

        foreach (string directoryName in relativeDirectories)
        {
            currentDirectory =
                Path.Combine(
                    currentDirectory,
                    directoryName);

            try
            {
                EnsurePhysicalDirectory(
                    currentDirectory);
            }
            catch (DirectoryNotFoundException)
            {
                return null;
            }
            catch (FileNotFoundException)
            {
                return null;
            }
        }

        return currentDirectory;
    }

    /// <summary>
    /// Validates that a directory is a regular physical directory and that
    /// resolving it does not redirect the path through a reparse point.
    /// </summary>
    private static void EnsurePhysicalDirectory(
        string directoryPath)
    {
        FileAttributes attributes;

        try
        {
            attributes =
                File.GetAttributes(
                    directoryPath);
        }
        catch (FileNotFoundException exception)
        {
            throw new DirectoryNotFoundException(
                "A required restore journal directory does not exist.",
                exception);
        }

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore journal directory is not a supported physical directory.");
        }

        string expectedPath =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(
                    directoryPath));

        string physicalPath =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                expectedPath);

        if (!string.Equals(
                expectedPath,
                physicalPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A restore journal directory resolves through an unsupported path alias.");
        }
    }

    /// <summary>
    /// Opens the journal as a regular file without following a final-component
    /// reparse point.
    /// </summary>
    private static FileStream OpenRegularJournalFile(
        string journalPath)
    {
        string? parentDirectory =
            Path.GetDirectoryName(
                journalPath);

        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            throw new InvalidDataException(
                "The restore journal path has no containing directory.");
        }

        EnsurePhysicalDirectory(
            parentDirectory);

        SafeFileHandle handle =
            CreateFileW(
                journalPath,
                GenericRead,
                FileShareRead,
                nint.Zero,
                OpenExisting,
                FileFlagOpenReparsePoint,
                nint.Zero);

        if (handle.IsInvalid)
        {
            int errorCode =
                Marshal.GetLastPInvokeError();

            handle.Dispose();

            var nativeException =
                new Win32Exception(errorCode);

            if (errorCode == ErrorFileNotFound)
            {
                throw new FileNotFoundException(
                    "The durable restore journal does not exist.",
                    journalPath,
                    nativeException);
            }

            if (errorCode == ErrorPathNotFound)
            {
                throw new DirectoryNotFoundException(
                    "The durable restore journal directory does not exist.",
                    nativeException);
            }

            throw CreateJournalIoException(
                "open the durable restore journal",
                errorCode);
        }

        try
        {
            if (!GetFileInformationByHandleEx(
                    handle,
                    FileAttributeTagInfo,
                    out FileAttributeTagInformation fileInformation,
                    FileAttributeTagInformationSize))
            {
                int errorCode =
                    Marshal.GetLastPInvokeError();

                throw CreateJournalIoException(
                    "inspect the durable restore journal",
                    errorCode);
            }

            FileAttributes attributes =
                (FileAttributes)fileInformation.FileAttributes;

            if ((attributes & FileAttributes.Directory) != 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The restore journal is not a supported regular file.");
            }

            return new FileStream(
                handle,
                FileAccess.Read,
                FileBufferSize,
                isAsync: false);
        }
        catch
        {
            handle.Dispose();

            throw;
        }
    }

    /// <summary>
    /// Reads exactly the requested bytes from the journal stream.
    /// </summary>
    private static void ReadExactly(
        Stream source,
        byte[] destination,
        CancellationToken cancellationToken)
    {
        int offset = 0;

        while (offset < destination.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int bytesRead =
                source.Read(
                    destination,
                    offset,
                    destination.Length - offset);

            if (bytesRead == 0)
            {
                throw new EndOfStreamException(
                    "The restore journal is truncated.");
            }

            offset += bytesRead;
        }
    }

    /// <summary>
    /// Deletes the exact temporary file created by this store when it remains
    /// a regular file. Cleanup failures do not mask the primary operation.
    /// </summary>
    private static void TryDeleteOwnedTemporaryFile(
        string temporaryFilePath)
    {
        try
        {
            FileAttributes attributes =
                File.GetAttributes(
                    temporaryFilePath);

            if ((attributes & FileAttributes.Directory) != 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                return;
            }

            File.Delete(
                temporaryFilePath);
        }
        catch (FileNotFoundException)
        {
            // A successful rename already removed the temporary path.
        }
        catch (DirectoryNotFoundException)
        {
            // The containing directory was removed independently.
        }
        catch
        {
            // Preserve the primary journal write or transition failure.
        }
    }

    /// <summary>
    /// Creates a non-sensitive filesystem exception for a native Windows
    /// journal operation failure.
    /// </summary>
    private static IOException CreateJournalIoException(
        string operation,
        int errorCode)
    {
        var nativeException =
            new Win32Exception(
                errorCode);

        return new IOException(
            $"Unable to {operation} because the filesystem operation failed.",
            nativeException);
    }

    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "CreateFileW",
        StringMarshalling = StringMarshalling.Utf16,
        SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        nint securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        nint templateFile);

    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "GetFileInformationByHandleEx",
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(
        SafeFileHandle fileHandle,
        int fileInformationClass,
        out FileAttributeTagInformation fileInformation,
        uint bufferSize);

    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "MoveFileExW",
        StringMarshalling = StringMarshalling.Utf16,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileExW(
        string existingFileName,
        string newFileName,
        uint flags);

    /// <summary>
    /// Represents the Windows FILE_ATTRIBUTE_TAG_INFO structure.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInformation
    {
        /// <summary>
        /// Gets or sets the filesystem attributes.
        /// </summary>
        public uint FileAttributes;

        /// <summary>
        /// Gets or sets the reparse tag.
        /// </summary>
        public uint ReparseTag;
    }
}
