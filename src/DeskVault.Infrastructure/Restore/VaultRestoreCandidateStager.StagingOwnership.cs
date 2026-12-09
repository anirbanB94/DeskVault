using System.Text.Json;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Persists and retires the temporary ownership marker for a restore candidate.
/// </summary>
public sealed partial class VaultRestoreCandidateStager
{
    private const long MaximumCandidateStagingOwnershipRecordBytes =
        4096;

    /// <summary>
    /// Writes the candidate ownership record durably before candidate contents
    /// are created.
    /// </summary>
    private async Task<VaultRestoreCandidateStagingOwnershipRecord>
        PersistCandidateStagingOwnershipRecordAsync(
            string candidateDirectory,
            Guid candidateDirectoryId,
            Guid backupId,
            List<string> ownedFiles,
            CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateDirectory);
        ArgumentNullException.ThrowIfNull(ownedFiles);

        VaultRestoreCandidateStagingOwnershipRecord ownershipRecord =
            VaultRestoreCandidateStagingOwnershipRecord.Create(
                candidateDirectoryId,
                backupId,
                DateTimeOffset.UtcNow);

        string temporaryOwnershipRecordPath =
            Path.Combine(
                candidateDirectory,
                VaultRestoreCandidateStagingOwnershipRecord.TemporaryOwnershipFileName);

        string ownershipRecordPath =
            Path.Combine(
                candidateDirectory,
                VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName);

        byte[] serializedRecord =
            JsonSerializer.SerializeToUtf8Bytes(ownershipRecord);

        try
        {
            if (serializedRecord.Length >
                MaximumCandidateStagingOwnershipRecordBytes)
            {
                throw new InvalidDataException(
                    "The candidate ownership record exceeds its supported size boundary.");
            }

            EnsurePhysicalDirectory(candidateDirectory);

            // CreateNew establishes operation ownership. Track the temporary
            // path immediately after the exclusive file handle is acquired.
            // A process interruption before publication can leave only this
            // reserved temporary marker in the candidate directory.
            await using (var stream =
                new FileStream(
                    temporaryOwnershipRecordPath,
                    FileMode.CreateNew,
                    FileAccess.Write,
                    FileShare.None,
                    bufferSize: 4096,
                    FileOptions.Asynchronous |
                    FileOptions.WriteThrough))
            {
                ownedFiles.Add(temporaryOwnershipRecordPath);

                await _checkpoint.ReachAsync(
                    new VaultRestoreCheckpoint(
                        VaultRestoreCheckpointKind.CandidateOwnershipTemporaryFileCreated),
                    cancellationToken).ConfigureAwait(false);

                await stream.WriteAsync(
                    serializedRecord.AsMemory(),
                    cancellationToken).ConfigureAwait(false);

                await stream.FlushAsync(
                    cancellationToken).ConfigureAwait(false);

                // Flush file content before publishing the final filename.
                stream.Flush(flushToDisk: true);
            }

            // Both paths are in the same candidate directory. This rename
            // publishes the complete file without exposing a partial final
            // ownership marker and refuses to overwrite an existing marker.
            File.Move(
                temporaryOwnershipRecordPath,
                ownershipRecordPath);

            if (!ownedFiles.Remove(temporaryOwnershipRecordPath))
            {
                throw new InvalidOperationException(
                    "The published candidate ownership record could not retire its temporary ownership path.");
            }

            ownedFiles.Add(ownershipRecordPath);

            return ownershipRecord;
        }
        finally
        {
            Array.Clear(serializedRecord);
        }
    }

    /// <summary>
    /// Re-reads and validates the persisted ownership record before retiring it.
    /// </summary>
    private static async Task RetireCandidateStagingOwnershipRecordAsync(
        string candidateDirectory,
        VaultRestoreCandidateStagingOwnershipRecord expectedRecord,
        List<string> ownedFiles,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateDirectory);
        ArgumentNullException.ThrowIfNull(expectedRecord);
        ArgumentNullException.ThrowIfNull(ownedFiles);

        cancellationToken.ThrowIfCancellationRequested();

        string ownershipRecordPath =
            Path.Combine(
                candidateDirectory,
                VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName);

        if (!ownedFiles.Contains(
                ownershipRecordPath,
                StringComparer.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The candidate ownership record is not tracked as an operation-owned file.");
        }

        EnsurePhysicalDirectory(candidateDirectory);

        FileAttributes attributes =
            File.GetAttributes(ownershipRecordPath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The candidate ownership record is not a regular file.");
        }

        byte[] serializedRecord =
            await ReadBoundedFileAsync(
                ownershipRecordPath,
                MaximumCandidateStagingOwnershipRecordBytes,
                cancellationToken).ConfigureAwait(false);

        try
        {
            VaultRestoreCandidateStagingOwnershipRecord persistedRecord;

            try
            {
                persistedRecord =
                    JsonSerializer.Deserialize<VaultRestoreCandidateStagingOwnershipRecord>(
                        serializedRecord)
                    ?? throw new InvalidDataException(
                        "The candidate ownership record did not contain a valid object.");
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The candidate ownership record contains invalid JSON.",
                    exception);
            }

            persistedRecord.Validate();

            if (persistedRecord != expectedRecord)
            {
                throw new InvalidDataException(
                    "The persisted candidate ownership record does not match the staging operation.");
            }
        }
        finally
        {
            Array.Clear(serializedRecord);
        }

        // Delete only the exact regular file created by this invocation.
        // The existing helper rejects directories and reparse points.
        if (!TryDeleteOwnedFile(ownershipRecordPath))
        {
            throw new IOException(
                "The validated candidate ownership record could not be safely retired.");
        }

        if (!ownedFiles.Remove(ownershipRecordPath))
        {
            throw new InvalidOperationException(
                "The retired candidate ownership record could not be removed from the in-memory ownership list.");
        }
    }
}