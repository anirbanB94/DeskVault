using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Persists and verifies the durable ownership metadata for one backup
/// staging directory.
/// </summary>
public sealed partial class VaultBackupService
{
    private const long MaximumOwnershipRecordBytes =
        64L * 1024 * 1024;

    private const uint MoveFileReplaceExisting =
        0x00000001;

    private const uint MoveFileWriteThrough =
        0x00000008;

    private static readonly JsonSerializerOptions
        StagingOwnershipSerializerOptions =
            new()
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                PropertyNameCaseInsensitive = false,
                UnmappedMemberHandling =
                    JsonUnmappedMemberHandling.Disallow,
                AllowTrailingCommas = false,
                ReadCommentHandling = JsonCommentHandling.Disallow,
                WriteIndented = true,
                MaxDepth = 16
            };

    /// <summary>
    /// Creates the initial durable ownership record after exclusive creation
    /// of the staging directory and before creating component directories.
    /// </summary>
    private static Task CreateStagingOwnershipRecordAsync(
        string stagingDirectory,
        VaultBackupStagingOwnershipRecord ownershipRecord,
        List<string> ownedFiles,
        CancellationToken cancellationToken)
    {
        string ownershipPath =
            Path.Combine(
                stagingDirectory,
                VaultBackupStagingOwnershipRecord.OwnershipFileName);

        return WriteStagingOwnershipRecordFileAsync(
            ownershipPath,
            ownershipRecord,
            ownedFiles,
            cancellationToken);
    }

    /// <summary>
    /// Atomically advances the durable ownership record after the database
    /// snapshot inventory has been captured.
    /// </summary>
    private static async Task ReplaceStagingOwnershipRecordAsync(
        string stagingDirectory,
        VaultBackupStagingOwnershipRecord expectedCurrentRecord,
        VaultBackupStagingOwnershipRecord nextRecord,
        List<string> ownedFiles,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expectedCurrentRecord);
        ArgumentNullException.ThrowIfNull(nextRecord);
        ArgumentNullException.ThrowIfNull(ownedFiles);

        expectedCurrentRecord.Validate();
        nextRecord.Validate();

        if (expectedCurrentRecord.BackupId != nextRecord.BackupId ||
            expectedCurrentRecord.CreatedAtUtc != nextRecord.CreatedAtUtc ||
            expectedCurrentRecord.DocumentInventoryCaptured ||
            !nextRecord.DocumentInventoryCaptured)
        {
            throw new InvalidDataException(
                "The backup staging-ownership update is not a permitted inventory transition.");
        }

        string ownershipPath =
            Path.Combine(
                stagingDirectory,
                VaultBackupStagingOwnershipRecord.OwnershipFileName);

        string temporaryPath =
            Path.Combine(
                stagingDirectory,
                VaultBackupStagingOwnershipRecord.TemporaryOwnershipFileName);

        // FileMode.CreateNew prevents adoption of an existing temporary entry.
        // The path is tracked immediately after exclusive file creation.
        await WriteStagingOwnershipRecordFileAsync(
            temporaryPath,
            nextRecord,
            ownedFiles,
            cancellationToken).ConfigureAwait(false);

        // Verify that the record being replaced still matches the state
        // expected by this operation.
        VaultBackupStagingOwnershipRecord persistedCurrentRecord =
            await ReadStagingOwnershipRecordAsync(
                ownershipPath,
                cancellationToken).ConfigureAwait(false);

        if (!HasSameOwnershipState(
                persistedCurrentRecord,
                expectedCurrentRecord))
        {
            throw new InvalidOperationException(
                "The persisted backup staging-ownership record changed before its inventory update.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        // MoveFileExW applies the legacy MAX_PATH boundary unless both
        // absolute paths use the extended-length Windows path namespace.
        // The .NET file APIs above have already created and verified these
        // files; use equivalent long-path addressing for native replacement.
        string extendedTemporaryPath =
            ToExtendedLengthPath(temporaryPath);

        string extendedOwnershipPath =
            ToExtendedLengthPath(ownershipPath);

        // Keep replacement and write-through semantics unchanged.
        if (!MoveFileExW(
                extendedTemporaryPath,
                extendedOwnershipPath,
                MoveFileReplaceExisting | MoveFileWriteThrough))
        {
            int errorCode =
                Marshal.GetLastWin32Error();

            throw new IOException(
                "The backup staging-ownership record could not be atomically replaced.",
                new Win32Exception(errorCode));
        }

        // The temporary path was consumed by the successful atomic move.
        ownedFiles.Remove(temporaryPath);
    }

    /// <summary>
    /// Removes the ownership record after the final manifest is durably
    /// written and immediately before strict staged-set validation.
    /// </summary>
    private static async Task RetireStagingOwnershipRecordAsync(
        string stagingDirectory,
        VaultBackupStagingOwnershipRecord expectedRecord,
        List<string> ownedFiles,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(expectedRecord);
        ArgumentNullException.ThrowIfNull(ownedFiles);

        expectedRecord.Validate();

        string ownershipPath =
            Path.Combine(
                stagingDirectory,
                VaultBackupStagingOwnershipRecord.OwnershipFileName);

        string temporaryPath =
            Path.Combine(
                stagingDirectory,
                VaultBackupStagingOwnershipRecord.TemporaryOwnershipFileName);

        if (PathEntryExists(temporaryPath))
        {
            throw new InvalidDataException(
                "A temporary backup staging-ownership entry remains before record retirement.");
        }

        VaultBackupStagingOwnershipRecord persistedRecord =
            await ReadStagingOwnershipRecordAsync(
                ownershipPath,
                cancellationToken).ConfigureAwait(false);

        if (!HasSameOwnershipState(
                persistedRecord,
                expectedRecord))
        {
            throw new InvalidOperationException(
                "The persisted backup staging-ownership record does not match the completed inventory.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        // ReadStagingOwnershipRecordAsync has verified that this is a
        // supported regular file rather than a directory or reparse point.
        File.Delete(ownershipPath);

        ownedFiles.Remove(ownershipPath);
    }

    /// <summary>
    /// Creates a new ownership-record file without replacing an existing
    /// filesystem entry and flushes its contents to disk.
    /// </summary>
    private static async Task WriteStagingOwnershipRecordFileAsync(
        string filePath,
        VaultBackupStagingOwnershipRecord ownershipRecord,
        List<string> ownedFiles,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(ownershipRecord);
        ArgumentNullException.ThrowIfNull(ownedFiles);

        ownershipRecord.Validate();
        cancellationToken.ThrowIfCancellationRequested();

        byte[] serializedRecord =
            JsonSerializer.SerializeToUtf8Bytes(
                ownershipRecord,
                StagingOwnershipSerializerOptions);

        try
        {
            if (serializedRecord.Length == 0 ||
                serializedRecord.LongLength > MaximumOwnershipRecordBytes)
            {
                throw new InvalidDataException(
                    "The backup staging-ownership record exceeds its supported size boundary.");
            }

            await using var stream =
                new FileStream(
                    filePath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 81920,
                    FileOptions.Asynchronous |
                    FileOptions.WriteThrough);

            // FileMode.CreateNew establishes ownership.
            ownedFiles.Add(filePath);

            await stream.WriteAsync(
                serializedRecord.AsMemory(),
                cancellationToken).ConfigureAwait(false);

            await stream.FlushAsync(
                cancellationToken).ConfigureAwait(false);

            stream.Flush(
                flushToDisk: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                serializedRecord);
        }
    }

    /// <summary>
    /// Reads and validates one regular ownership-record file.
    /// </summary>
    private static async Task<VaultBackupStagingOwnershipRecord>
        ReadStagingOwnershipRecordAsync(
            string ownershipPath,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        FileAttributes attributes =
            File.GetAttributes(ownershipPath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The backup staging-ownership entry is not a supported regular file.");
        }

        await using var stream =
            new FileStream(
                ownershipPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        if (stream.Length <= 0 ||
            stream.Length > MaximumOwnershipRecordBytes)
        {
            throw new InvalidDataException(
                "The backup staging-ownership record is empty or exceeds its supported size boundary.");
        }

        byte[] serializedRecord =
            new byte[checked((int)stream.Length)];

        try
        {
            await stream.ReadExactlyAsync(
                serializedRecord.AsMemory(),
                cancellationToken).ConfigureAwait(false);

            if (stream.Position != stream.Length)
            {
                throw new InvalidDataException(
                    "The backup staging-ownership record changed while it was being read.");
            }

            try
            {
                using JsonDocument document =
                    JsonDocument.Parse(
                        serializedRecord,
                        new JsonDocumentOptions
                        {
                            AllowTrailingCommas = false,
                            CommentHandling = JsonCommentHandling.Disallow,
                            MaxDepth = 16
                        });

                if (document.RootElement.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException(
                        "The backup staging-ownership record root must be a JSON object.");
                }

                VaultBackupStagingOwnershipRecord record =
                    JsonSerializer.Deserialize<VaultBackupStagingOwnershipRecord>(
                        serializedRecord,
                        StagingOwnershipSerializerOptions)
                    ?? throw new InvalidDataException(
                        "The backup staging-ownership record is empty.");

                record.Validate();

                return record;
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The backup staging-ownership record is malformed.",
                    exception);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                serializedRecord);
        }
    }

    /// <summary>
    /// Compares all persisted ownership fields, including the ordered
    /// document inventory.
    /// </summary>
    private static bool HasSameOwnershipState(
        VaultBackupStagingOwnershipRecord actual,
        VaultBackupStagingOwnershipRecord expected)
    {
        return
            actual.FormatVersion == expected.FormatVersion &&
            actual.BackupId == expected.BackupId &&
            actual.CreatedAtUtc == expected.CreatedAtUtc &&
            actual.DocumentInventoryCaptured ==
                expected.DocumentInventoryCaptured &&
            actual.DocumentIds.SequenceEqual(
                expected.DocumentIds);
    }

    /// <summary>
    /// Converts an absolute drive-letter or UNC path into the extended-length
    /// Windows path namespace used by native filesystem APIs.
    /// </summary>
    /// <param name="path">
    /// The absolute filesystem path to convert.
    /// </param>
    /// <returns>
    /// The equivalent extended-length path, preserving drive or UNC identity.
    /// </returns>
    private static string ToExtendedLengthPath(
        string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        string absolutePath =
            Path.GetFullPath(path);

        const string ExtendedPathPrefix = @"\\?\";
        const string ExtendedUncPathPrefix = @"\\?\UNC\";

        if (absolutePath.StartsWith(
                ExtendedPathPrefix,
                StringComparison.OrdinalIgnoreCase))
        {
            return absolutePath;
        }

        if (absolutePath.StartsWith(
                @"\\",
                StringComparison.Ordinal))
        {
            return ExtendedUncPathPrefix +
                   absolutePath[2..];
        }

        return ExtendedPathPrefix +
               absolutePath;
    }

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
}