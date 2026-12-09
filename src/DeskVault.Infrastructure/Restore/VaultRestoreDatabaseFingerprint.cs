using DeskVault.Infrastructure.Services;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Computes stable SHA-256 fingerprints for encrypted DeskVault database files.
/// </summary>
/// <remarks>
/// A fingerprint identifies the exact database file bytes at a point in time.
/// It is used to detect changes to a canonical or staged database between
/// restore preparation and a later restore operation boundary.
///
/// SQLite sidecars are rejected because this fingerprint represents the
/// database file alone. Callers must not treat a database file as a complete
/// authoritative state while WAL, shared-memory or rollback-journal files
/// are present.
/// </remarks>
internal static class VaultRestoreDatabaseFingerprint
{
    private static readonly string[] SqliteSidecarSuffixes =
    [
        "-wal",
        "-shm",
        "-journal"
    ];

    /// <summary>
    /// Computes the SHA-256 fingerprint of a physical encrypted database file.
    /// </summary>
    /// <param name="databasePath">
    /// The database file to fingerprint.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the hashing operation.
    /// </param>
    /// <returns>
    /// The uppercase hexadecimal SHA-256 fingerprint.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The database path is empty or whitespace.
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// The database file does not exist.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The database or its parent directory is not a supported physical
    /// filesystem entry, the file is empty, or a SQLite sidecar exists.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// The operation is cancelled.
    /// </exception>
    internal static async Task<string> ComputeSha256Async(
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            databasePath);

        cancellationToken.ThrowIfCancellationRequested();

        string fullDatabasePath =
            Path.GetFullPath(databasePath);

        EnsurePhysicalParentDirectory(
            fullDatabasePath);

        EnsureNoSqliteSidecars(
            fullDatabasePath);

        FileAttributes attributes =
            File.GetAttributes(fullDatabasePath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The database fingerprint source must be a regular physical file.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        // FileShare.Read prevents concurrent writers and deletion/replacement
        // while the fingerprint is being calculated.
        await using var stream =
            new FileStream(
                fullDatabasePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        long initialLength =
            stream.Length;

        if (initialLength <= 0)
        {
            throw new InvalidDataException(
                "The database fingerprint source is empty.");
        }

        byte[] digest =
            await SHA256.HashDataAsync(
                stream,
                cancellationToken).ConfigureAwait(false);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (stream.Length != initialLength)
            {
                throw new InvalidDataException(
                    "The database file changed while its fingerprint was being calculated.");
            }

            FileAttributes currentAttributes =
                File.GetAttributes(fullDatabasePath);

            if ((currentAttributes & FileAttributes.Directory) != 0 ||
                (currentAttributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The database fingerprint source changed to an unsupported filesystem entry.");
            }

            EnsureNoSqliteSidecars(
                fullDatabasePath);

            return Convert.ToHexString(digest);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                digest);
        }
    }

    /// <summary>
    /// Determines whether a fingerprint is a 64-character hexadecimal
    /// SHA-256 representation.
    /// </summary>
    internal static bool IsValidSha256(
        string? fingerprint)
    {
        return fingerprint is not null &&
               fingerprint.Length == 64 &&
               fingerprint.All(Uri.IsHexDigit);
    }

    /// <summary>
    /// Verifies that the database parent is a physical directory and does
    /// not resolve through a path alias.
    /// </summary>
    private static void EnsurePhysicalParentDirectory(
        string databasePath)
    {
        string? parentDirectory =
            Path.GetDirectoryName(databasePath);

        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            throw new InvalidDataException(
                "The database fingerprint source has no parent directory.");
        }

        FileAttributes attributes =
            File.GetAttributes(parentDirectory);

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The database fingerprint parent must be a physical directory.");
        }

        string expectedPath =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(parentDirectory));

        string physicalPath =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                expectedPath);

        if (!string.Equals(
                expectedPath,
                physicalPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The database fingerprint parent resolves through an unsupported path alias.");
        }
    }

    /// <summary>
    /// Rejects SQLite WAL, shared-memory and rollback-journal sidecars.
    /// </summary>
    private static void EnsureNoSqliteSidecars(
        string databasePath)
    {
        foreach (string suffix in SqliteSidecarSuffixes)
        {
            string sidecarPath =
                databasePath + suffix;

            try
            {
                _ = File.GetAttributes(sidecarPath);
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (DirectoryNotFoundException)
            {
                continue;
            }

            throw new InvalidDataException(
                "The database cannot be fingerprinted while a SQLite sidecar exists.");
        }
    }
}
