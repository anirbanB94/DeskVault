using DeskVault.Infrastructure.Backup;
using System.IO.Compression;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Rewrites entries inside an authenticated encrypted backup package for
/// malformed-package and restore-boundary tests.
/// </summary>
/// <remarks>
/// The helper opens the existing envelope through the authenticated read
/// stream, copies the inner ZIP entries into a new ZIP archive, and writes
/// that archive directly into a new encrypted envelope.
///
/// Plaintext ZIP bytes are never written to a filesystem path. The original
/// package is replaced only after the new encrypted envelope is complete.
/// </remarks>
internal static class VaultBackupPackageTestMutator
{
    /// <summary>
    /// Gets the buffer size used when copying authenticated archive entries.
    /// </summary>
    private const int CopyBufferSize = 81920;

    /// <summary>
    /// Gets the canonical ZIP timestamp used for newly added test entries.
    /// </summary>
    private static readonly DateTimeOffset CanonicalEntryTimestamp =
        new(
            1980,
            1,
            1,
            0,
            0,
            0,
            TimeSpan.Zero);

    /// <summary>
    /// Identifies the archive-entry mutation performed by the helper.
    /// </summary>
    private enum MutationKind
    {
        /// <summary>
        /// Replaces an existing entry while preserving its archive metadata.
        /// </summary>
        Replace,

        /// <summary>
        /// Removes an existing entry from the rebuilt archive.
        /// </summary>
        Delete,

        /// <summary>
        /// Adds a new entry without modifying the logical manifest.
        /// </summary>
        Add,

        /// <summary>
        /// Adds a second entry using an existing exact archive name.
        /// </summary>
        Duplicate,

        /// <summary>
        /// Rewrites one entry with caller-supplied filesystem attributes.
        /// </summary>
        SetAttributes,

        /// <summary>
        /// Adds a batch of unlisted empty entries for entry-count tests.
        /// </summary>
        AddMany
    }

    /// <summary>
    /// Replaces an existing encrypted-package archive entry and reseals the package.
    /// </summary>
    /// <param name="packagePath">The encrypted package file to rewrite.</param>
    /// <param name="entryName">The exact archive entry name to replace.</param>
    /// <param name="replacementBytes">The replacement uncompressed entry bytes.</param>
    /// <param name="cancellationToken">The token used to cancel the rewrite.</param>
    internal static Task ReplaceEntryAsync(
        string packagePath,
        string entryName,
        byte[] replacementBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replacementBytes);

        return RewriteAsync(
            packagePath,
            entryName,
            MutationKind.Replace,
            replacementBytes,
            cancellationToken);
    }

    /// <summary>
    /// Deletes an existing encrypted-package archive entry and reseals the package.
    /// </summary>
    /// <param name="packagePath">The encrypted package file to rewrite.</param>
    /// <param name="entryName">The exact archive entry name to delete.</param>
    /// <param name="cancellationToken">The token used to cancel the rewrite.</param>
    internal static Task DeleteEntryAsync(
        string packagePath,
        string entryName,
        CancellationToken cancellationToken)
    {
        return RewriteAsync(
            packagePath,
            entryName,
            MutationKind.Delete,
            content: null,
            cancellationToken);
    }

    /// <summary>
    /// Adds an archive entry to an encrypted package without changing its manifest.
    /// </summary>
    /// <param name="packagePath">The encrypted package file to rewrite.</param>
    /// <param name="entryName">The archive-relative name of the new entry.</param>
    /// <param name="content">The uncompressed content of the new entry.</param>
    /// <param name="cancellationToken">The token used to cancel the rewrite.</param>
    internal static Task AddEntryAsync(
        string packagePath,
        string entryName,
        byte[] content,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        return RewriteAsync(
            packagePath,
            entryName,
            MutationKind.Add,
            content,
            cancellationToken);
    }

    /// <summary>
    /// Adds a second archive entry using the exact name of an existing entry.
    /// </summary>
    /// <param name="packagePath">The encrypted package to rewrite.</param>
    /// <param name="entryName">The existing exact archive entry name to duplicate.</param>
    /// <param name="content">The uncompressed bytes for the duplicate entry.</param>
    /// <param name="cancellationToken">The token used to cancel the rewrite.</param>
    internal static Task AddDuplicateEntryAsync(
        string packagePath,
        string entryName,
        byte[] content,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(content);

        return RewriteAsync(
            packagePath,
            entryName,
            MutationKind.Duplicate,
            content,
            cancellationToken);
    }

    /// <summary>
    /// Rewrites an existing entry with deliberately supplied ZIP filesystem attributes.
    /// </summary>
    /// <param name="packagePath">The encrypted package to rewrite.</param>
    /// <param name="entryName">The exact archive entry name to update.</param>
    /// <param name="externalAttributes">The raw ZIP external-attribute value.</param>
    /// <param name="cancellationToken">The token used to cancel the rewrite.</param>
    internal static Task SetEntryExternalAttributesAsync(
        string packagePath,
        string entryName,
        int externalAttributes,
        CancellationToken cancellationToken)
    {
        return RewriteAsync(
            packagePath,
            entryName,
            MutationKind.SetAttributes,
            content: null,
            cancellationToken,
            externalAttributes: externalAttributes);
    }

    /// <summary>
    /// Replaces an entry using compression so tests can exercise decompression-ratio policy.
    /// </summary>
    /// <param name="packagePath">The encrypted package to rewrite.</param>
    /// <param name="entryName">The exact archive entry name to replace.</param>
    /// <param name="replacementBytes">The replacement uncompressed bytes.</param>
    /// <param name="cancellationToken">The token used to cancel the rewrite.</param>
    internal static Task ReplaceEntryWithCompressionAsync(
        string packagePath,
        string entryName,
        byte[] replacementBytes,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(replacementBytes);

        return RewriteAsync(
            packagePath,
            entryName,
            MutationKind.Replace,
            replacementBytes,
            cancellationToken,
            compressReplacement: true);
    }

    /// <summary>
    /// Adds a batch of unique empty entries to test the archive entry-count boundary.
    /// </summary>
    /// <param name="packagePath">The encrypted package to rewrite.</param>
    /// <param name="namePrefix">The unique entry-name prefix.</param>
    /// <param name="count">The number of additional entries to create.</param>
    /// <param name="cancellationToken">The token used to cancel the rewrite.</param>
    internal static Task AddEntriesAsync(
        string packagePath,
        string namePrefix,
        int count,
        CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(count);

        return RewriteAsync(
            packagePath,
            namePrefix,
            MutationKind.AddMany,
            content: null,
            cancellationToken,
            additionalEntryCount: count);
    }

    /// <summary>
    /// Rebuilds an inner ZIP archive through an authenticated plaintext view
    /// and writes the rebuilt archive directly into an encrypted envelope.
    /// </summary>
    /// <param name="packagePath">The existing encrypted package file.</param>
    /// <param name="entryName">The exact archive-relative entry name.</param>
    /// <param name="mutationKind">The mutation to perform.</param>
    /// <param name="content">The replacement or additional entry bytes, when applicable.</param>
    /// <param name="cancellationToken">The token used to cancel archive rewriting.</param>
    /// <exception cref="InvalidDataException">
    /// The existing archive does not contain the requested entry for replacement
    /// or deletion.
    /// </exception>
    /// <exception cref="IOException">
    /// The encrypted replacement package cannot be published.
    /// </exception>
    private static async Task RewriteAsync(
        string packagePath,
        string entryName,
        MutationKind mutationKind,
        byte[]? content,
        CancellationToken cancellationToken,
        int? externalAttributes = null,
        bool compressReplacement = false,
        int additionalEntryCount = 0)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(packagePath);
        ArgumentException.ThrowIfNullOrWhiteSpace(entryName);

        cancellationToken.ThrowIfCancellationRequested();

        string normalizedPackagePath =
            Path.GetFullPath(packagePath);

        if (!string.Equals(
                Path.GetExtension(normalizedPackagePath),
                VaultBackupPackageFormat.PackageFileExtension,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The test mutator requires an encrypted DeskVault backup-package path.",
                nameof(packagePath));
        }

        string packageDirectory =
            Path.GetDirectoryName(normalizedPackagePath)
            ?? throw new ArgumentException(
                "The encrypted package path has no parent directory.",
                nameof(packagePath));

        string temporaryPath =
            Path.Combine(
                packageDirectory,
                $".{Path.GetFileName(normalizedPackagePath)}.{Guid.NewGuid():N}.rewrite.tmp");

        bool ownsTemporaryFile = false;

        try
        {
            await using (var sourceFileStream =
                new FileStream(
                    normalizedPackagePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    CopyBufferSize,
                    FileOptions.Asynchronous |
                    FileOptions.RandomAccess))
            {
                await using var authenticatedArchiveStream =
                    await VaultBackupPackageEncryptionReadStream.OpenAsync(
                        sourceFileStream,
                        cancellationToken).ConfigureAwait(false);
                using var sourceArchive =
                    new ZipArchive(
                        authenticatedArchiveStream,
                        ZipArchiveMode.Read,
                        leaveOpen: true);

                ZipArchiveEntry? matchingEntry =
                    sourceArchive.Entries.FirstOrDefault(
                        entry => string.Equals(
                            entry.FullName,
                            entryName,
                            StringComparison.Ordinal));

                bool addsEntries =
                    mutationKind is MutationKind.Add or MutationKind.AddMany;

                if (addsEntries && matchingEntry is not null)
                {
                    throw new InvalidOperationException(
                        "The test archive already contains the requested new entry prefix.");
                }

                if (!addsEntries && matchingEntry is null)
                {
                    throw new InvalidDataException(
                        "The requested test archive entry was not found.");
                }

                if (mutationKind == MutationKind.SetAttributes &&
                    externalAttributes is null)
                {
                    throw new ArgumentException(
                        "External attributes are required for the attribute mutation.",
                        nameof(externalAttributes));
                }

                if (mutationKind == MutationKind.AddMany &&
                    additionalEntryCount <= 0)
                {
                    throw new ArgumentOutOfRangeException(
                        nameof(additionalEntryCount));
                }

                await using var destinationFileStream =
                    new FileStream(
                        temporaryPath,
                        FileMode.CreateNew,
                        FileAccess.Write,
                        FileShare.None,
                        CopyBufferSize,
                        FileOptions.Asynchronous |
                        FileOptions.SequentialScan |
                        FileOptions.WriteThrough);

                // The destination file is an encrypted envelope from
                // its first byte. No plaintext ZIP temporary file exists.
                ownsTemporaryFile = true;

                await using (VaultBackupPackageEncryptionWriteStream encryptedWriter =
                    await VaultBackupPackageEncryption.CreateWriteStreamAsync(
                        destinationFileStream,
                        cancellationToken).ConfigureAwait(false))
                {
                    using (var destinationArchive =
                        new ZipArchive(
                            encryptedWriter,
                            ZipArchiveMode.Create,
                            leaveOpen: true))
                    {
                        foreach (ZipArchiveEntry sourceEntry in sourceArchive.Entries)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            bool isTargetEntry =
                                string.Equals(
                                    sourceEntry.FullName,
                                    entryName,
                                    StringComparison.Ordinal);

                            if (isTargetEntry &&
                                mutationKind == MutationKind.Delete)
                            {
                                continue;
                            }

                            if (isTargetEntry &&
                                mutationKind == MutationKind.Replace)
                            {
                                await WriteReplacementEntryAsync(
                                    sourceEntry,
                                    destinationArchive,
                                    content!,
                                    compressReplacement,
                                    cancellationToken).ConfigureAwait(false);

                                continue;
                            }

                            if (isTargetEntry &&
                                mutationKind == MutationKind.SetAttributes)
                            {
                                await CopyEntryAsync(
                                    sourceEntry,
                                    destinationArchive,
                                    cancellationToken,
                                    externalAttributes).ConfigureAwait(false);

                                continue;
                            }

                            await CopyEntryAsync(
                                sourceEntry,
                                destinationArchive,
                                cancellationToken).ConfigureAwait(false);
                        }

                        if (mutationKind is MutationKind.Add or MutationKind.Duplicate)
                        {
                            await WriteAddedEntryAsync(
                                destinationArchive,
                                entryName,
                                content!,
                                cancellationToken).ConfigureAwait(false);
                        }
                        else if (mutationKind == MutationKind.AddMany)
                        {
                            for (int index = 0; index < additionalEntryCount; index++)
                            {
                                cancellationToken.ThrowIfCancellationRequested();

                                await WriteAddedEntryAsync(
                                    destinationArchive,
                                    $"{entryName}{index:D6}.bin",
                                    [],
                                    cancellationToken).ConfigureAwait(false);
                            }
                        }
                    }

                    // The inner ZIP central directory is closed.
                    // CompleteAsync writes the authenticated terminal record.
                    await encryptedWriter.CompleteAsync(
                        cancellationToken).ConfigureAwait(false);
                }

                await destinationFileStream.FlushAsync(
                    cancellationToken).ConfigureAwait(false);

                destinationFileStream.Flush(
                    flushToDisk: true);
            }

            // All source and destination handles are closed before replacement.
            File.Move(
                temporaryPath,
                normalizedPackagePath,
                overwrite: true);

            ownsTemporaryFile = false;
        }
        catch (Exception operationException)
        {
            if (ownsTemporaryFile &&
                File.Exists(temporaryPath))
            {
                try
                {
                    File.Delete(temporaryPath);
                }
                catch (Exception cleanupException)
                {
                    throw new AggregateException(
                        "Encrypted test-package rewriting failed and its temporary envelope could not be removed.",
                        operationException,
                        cleanupException);
                }
            }

            throw;
        }
    }

    /// <summary>
    /// Copies one source ZIP entry into the rebuilt archive while preserving
    /// its entry name, timestamp and filesystem attributes.
    /// </summary>
    /// <param name="sourceEntry">The authenticated source entry.</param>
    /// <param name="destinationArchive">The rebuilt archive.</param>
    /// <param name="cancellationToken">The token used to cancel the copy.</param>
    private static async Task CopyEntryAsync(
        ZipArchiveEntry sourceEntry,
        ZipArchive destinationArchive,
        CancellationToken cancellationToken,
        int? externalAttributes = null)
    {
        ZipArchiveEntry destinationEntry =
            destinationArchive.CreateEntry(
                sourceEntry.FullName,
                CompressionLevel.NoCompression);

        destinationEntry.LastWriteTime =
            sourceEntry.LastWriteTime;

        destinationEntry.ExternalAttributes =
            externalAttributes ?? sourceEntry.ExternalAttributes;

        await using Stream sourceEntryStream =
            sourceEntry.Open();

        await using Stream destinationEntryStream =
            destinationEntry.Open();

        await sourceEntryStream.CopyToAsync(
            destinationEntryStream,
            CopyBufferSize,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Writes replacement bytes while preserving the replaced entry metadata.
    /// </summary>
    /// <param name="sourceEntry">The authenticated entry being replaced.</param>
    /// <param name="destinationArchive">The rebuilt archive.</param>
    /// <param name="content">The replacement uncompressed bytes.</param>
    /// <param name="compress">Whether to compress the replacement entry.</param>
    /// <param name="cancellationToken">The token used to cancel the write.</param>
    private static async Task WriteReplacementEntryAsync(
        ZipArchiveEntry sourceEntry,
        ZipArchive destinationArchive,
        byte[] content,
        bool compress,
        CancellationToken cancellationToken)
    {
        ZipArchiveEntry destinationEntry =
            destinationArchive.CreateEntry(
                sourceEntry.FullName,
                compress
                    ? CompressionLevel.SmallestSize
                    : CompressionLevel.NoCompression);

        destinationEntry.LastWriteTime =
            sourceEntry.LastWriteTime;

        destinationEntry.ExternalAttributes =
            sourceEntry.ExternalAttributes;

        await using Stream destinationEntryStream =
            destinationEntry.Open();

        await destinationEntryStream.WriteAsync(
            content.AsMemory(),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates a canonical regular-file ZIP entry for an additional test entry.
    /// </summary>
    /// <param name="destinationArchive">The rebuilt archive.</param>
    /// <param name="entryName">The archive-relative name of the new entry.</param>
    /// <param name="content">The uncompressed entry bytes.</param>
    /// <param name="cancellationToken">The token used to cancel the write.</param>
    private static async Task WriteAddedEntryAsync(
        ZipArchive destinationArchive,
        string entryName,
        byte[] content,
        CancellationToken cancellationToken)
    {
        ZipArchiveEntry destinationEntry =
            destinationArchive.CreateEntry(
                entryName,
                CompressionLevel.NoCompression);

        destinationEntry.LastWriteTime =
            CanonicalEntryTimestamp;

        destinationEntry.ExternalAttributes =
            (int)FileAttributes.Normal;

        await using Stream destinationEntryStream =
            destinationEntry.Open();

        await destinationEntryStream.WriteAsync(
            content.AsMemory(),
            cancellationToken).ConfigureAwait(false);
    }
}
