using System.Buffers;
using System.IO.Compression;
using System.Security;
using System.Security.Cryptography;
using System.Text.Json;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Writes a validated logical backup set into a versioned encrypted single-file package.
/// </summary>
/// <remarks>
/// The encrypted package contains the existing version-one ZIP archive,
/// including its format descriptor, logical manifest and only the component
/// files declared by that manifest.
///
/// The writer does not discover components by scanning the backup directory.
/// It streams each declared component, rechecks its size and SHA-256 digest,
/// encrypts the complete ZIP archive directly into a same-directory temporary
/// envelope, authenticates and reopens that envelope for read-back validation,
/// and publishes it with a same-directory move that does not replace an existing file.
///
/// Components are already encrypted by their respective storage services.
/// The inner ZIP container therefore uses storage without recompressing those components.
/// The outer envelope additionally encrypts and authenticates all ZIP metadata.
/// </remarks>
internal static class VaultBackupPackageWriter
{
    /// <summary>
    /// Gets the maximum serialized manifest size accepted by the package writer.
    /// </summary>
    private const long MaximumManifestBytes =
        16L * 1024 * 1024;

    /// <summary>
    /// Gets the buffer size used when copying and hashing package components.
    /// </summary>
    private const int CopyBufferSize =
        81920;

    /// <summary>
    /// Gets the canonical ZIP timestamp used to avoid copying local filesystem timestamps.
    /// </summary>
    private static readonly DateTimeOffset CanonicalZipTimestamp =
        new(
            1980,
            1,
            1,
            0,
            0,
            0,
            TimeSpan.Zero);

    /// <param name="publicationBoundaryStarting">
    /// An optional callback invoked immediately before the non-cancellable
    /// final publication operation begins.
    /// </param>
    /// <param name="packageWritingStarted">
    /// An optional callback invoked after the encrypted temporary envelope
    /// contains the format descriptor and manifest, before component payloads.
    /// </param>
    /// <param name="packageReadBackValidationComponentStarted">
    /// An optional observer invoked by the production package reader when component
    /// integrity validation begins during temporary-package read-back.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel package creation before the final publication boundary.
    /// </param>
    /// <returns>The number of bytes in the published package file.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="backupSet"/> is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the destination path is invalid or uses an unsupported extension.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">
    /// Thrown when the destination parent directory does not exist.
    /// </exception>
    /// <exception cref="IOException">
    /// Thrown when the destination already exists or publication fails.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when a source component or generated package fails integrity validation.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation occurs before publication.
    /// </exception>
    internal static async Task<long> WriteAsync(
        VaultBackupSet backupSet,
        string destinationFilePath,
        Action? publicationBoundaryStarting = null,
        Action? packageWritingStarted = null,
        Action? packageReadBackValidationComponentStarted = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(
            backupSet);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            destinationFilePath);

        cancellationToken.ThrowIfCancellationRequested();

        if (!string.Equals(
                Path.GetExtension(destinationFilePath),
                VaultBackupPackageFormat.PackageFileExtension,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The destination must use the supported DeskVault backup-package extension.",
                nameof(destinationFilePath));
        }

        string normalizedDestinationPath =
            Path.GetFullPath(
                destinationFilePath);

        string? destinationDirectory =
            Path.GetDirectoryName(
                normalizedDestinationPath);

        if (string.IsNullOrWhiteSpace(destinationDirectory))
        {
            throw new ArgumentException(
                "The package destination must have a parent directory.",
                nameof(destinationFilePath));
        }

        if (!Directory.Exists(destinationDirectory))
        {
            throw new DirectoryNotFoundException(
                "The package destination directory does not exist.");
        }

        EnsureRegularDirectory(
            destinationDirectory,
            "The package destination parent is not a supported regular directory.");

        if (File.Exists(normalizedDestinationPath) ||
            Directory.Exists(normalizedDestinationPath))
        {
            throw new IOException(
                "The package destination already exists.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        VaultBackupManifestValidator.Validate(
            backupSet.Manifest);

        byte[] serializedFormatDescriptor =
            VaultBackupPackageFormatSerializer.Serialize(
                VaultBackupPackageFormat.CreateCurrentDescriptor());

        byte[] serializedManifest =
            await ReadAndValidateManifestAsync(
                backupSet,
                cancellationToken).ConfigureAwait(false);

        string temporaryFilePath =
            Path.Combine(
                destinationDirectory,
                $".{Path.GetFileName(normalizedDestinationPath)}.{Guid.NewGuid():N}.tmp");

        bool ownsTemporaryFile = false;

        try
        {
            await using (var temporaryStream =
                new FileStream(
                    temporaryFilePath,
                    FileMode.CreateNew,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    CopyBufferSize,
                    FileOptions.Asynchronous |
                    FileOptions.SequentialScan |
                    FileOptions.WriteThrough))
            {
                // Ownership is recorded only after CreateNew succeeds.
                // A pre-existing generated path is never adopted.
                ownsTemporaryFile = true;

                // The complete ZIP archive is written directly into the
                // encrypted envelope. No plaintext ZIP temporary file exists.
                await using (VaultBackupPackageEncryptionWriteStream encryptedPackageStream =
                    await VaultBackupPackageEncryption.CreateWriteStreamAsync(
                        temporaryStream,
                        cancellationToken).ConfigureAwait(false))
                {
                    using (var archive =
                        new ZipArchive(
                            encryptedPackageStream,
                            ZipArchiveMode.Create,
                            leaveOpen: true))
                    {
                        await WriteByteArrayEntryAsync(
                            archive,
                            VaultBackupPackageFormat.FormatDescriptorEntryName,
                            serializedFormatDescriptor,
                            cancellationToken).ConfigureAwait(false);

                        await WriteByteArrayEntryAsync(
                            archive,
                            VaultBackupPackageFormat.ManifestEntryName,
                            serializedManifest,
                            cancellationToken).ConfigureAwait(false);

                        // Package metadata is present; component payload writing remains cancellable.
                        packageWritingStarted?.Invoke();
                        cancellationToken.ThrowIfCancellationRequested();

                        // The manifest is the sole logical component inventory.
                        // The writer never scans the directory to discover entries.
                        foreach (VaultBackupComponentDescriptor component
                                 in backupSet.Manifest.Components)
                        {
                            cancellationToken.ThrowIfCancellationRequested();

                            await WriteComponentEntryAsync(
                                archive,
                                backupSet,
                                component,
                                cancellationToken).ConfigureAwait(false);
                        }
                    }

                    // Disposing the archive writes its central directory into
                    // the encrypted stream before the authenticated final record.
                    await encryptedPackageStream.CompleteAsync(
                        cancellationToken).ConfigureAwait(false);
                }

                // Persist the completed encrypted envelope before read-back
                // validation and atomic publication.
                await temporaryStream.FlushAsync(
                    cancellationToken).ConfigureAwait(false);

                temporaryStream.Flush(
                    flushToDisk: true);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Revalidate the source inventory after packaging to detect
            // additions, removals or mutations during archive creation.
            await ValidateSourceSetAfterPackagingAsync(
                backupSet,
                serializedManifest,
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            await ValidateWrittenPackageAsync(
                temporaryFilePath,
                backupSet,
                serializedFormatDescriptor,
                serializedManifest,
                packageReadBackValidationComponentStarted,
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            long packageLength =
                new FileInfo(temporaryFilePath).Length;
            // The package has passed validation and its length is known.
            // Report the non-cancellable boundary immediately before publication.
            publicationBoundaryStarting?.Invoke();

            // The temporary file is a sibling of the final target. The move
            // is on the same volume and explicitly refuses replacement.
            File.Move(
                temporaryFilePath,
                normalizedDestinationPath,
                overwrite: false);

            ownsTemporaryFile = false;

            return packageLength;
        }
        catch (Exception operationException)
        {
            if (ownsTemporaryFile &&
                !TryDeleteOwnedTemporaryFile(temporaryFilePath))
            {
                // Preserve the original failure while making cleanup failure
                // visible instead of silently leaving an orphaned temporary file.
                throw new AggregateException(
                    "Package creation failed and its temporary file could not be removed.",
                    operationException,
                    new IOException(
                        "The operation-owned temporary package could not be deleted."));
            }

            throw;
        }
    }

    /// <summary>
    /// Reads the manifest from the validated set and verifies that it still
    /// matches the immutable manifest snapshot carried by the set.
    /// </summary>
    /// <param name="backupSet">The validated backup set whose manifest is being read.</param>
    /// <param name="cancellationToken">The token used to cancel the manifest read.</param>
    /// <returns>The exact serialized manifest bytes to place in the package.</returns>
    /// <exception cref="InvalidDataException">
    /// Thrown when the manifest is missing, oversized, redirected or changed.
    /// </exception>
    private static async Task<byte[]> ReadAndValidateManifestAsync(
        VaultBackupSet backupSet,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        EnsureRegularDirectory(
            backupSet.RootDirectoryPath,
            "The validated backup-set root is not a supported regular directory.");

        string manifestPath =
            backupSet.ManifestFilePath;

        EnsureRegularFile(
            manifestPath,
            "The backup manifest is not a supported regular file.");

        byte[] expectedManifestBytes =
            VaultBackupManifestSerializer.Serialize(
                backupSet.Manifest);

        if (expectedManifestBytes.LongLength > MaximumManifestBytes)
        {
            throw new InvalidDataException(
                "The backup manifest exceeds the supported package manifest size.");
        }

        await using var manifestStream =
            new FileStream(
                manifestPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                CopyBufferSize,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        if (manifestStream.Length != expectedManifestBytes.LongLength)
        {
            throw new InvalidDataException(
                "The backup manifest changed after staged-set validation.");
        }

        byte[] actualManifestBytes =
            new byte[expectedManifestBytes.Length];

        await ReadExactlyAsync(
            manifestStream,
            actualManifestBytes,
            cancellationToken).ConfigureAwait(false);

        if (manifestStream.Position != manifestStream.Length ||
            !actualManifestBytes.AsSpan().SequenceEqual(expectedManifestBytes))
        {
            throw new InvalidDataException(
                "The backup manifest no longer matches the validated backup-set manifest.");
        }

        VaultBackupManifest parsedManifest;

        try
        {
            parsedManifest =
                VaultBackupManifestSerializer.Deserialize(
                    actualManifestBytes);

            VaultBackupManifestValidator.Validate(
                parsedManifest);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The backup manifest is invalid.",
                exception);
        }

        if (parsedManifest.BackupId != backupSet.BackupId ||
            !parsedManifest.Components.SequenceEqual(
                backupSet.Manifest.Components))
        {
            throw new InvalidDataException(
                "The backup manifest inventory changed after staged-set validation.");
        }

        EnsureRegularFile(
            manifestPath,
            "The backup manifest changed into an unsupported filesystem entry.");

        return actualManifestBytes;
    }

    /// <summary>
    /// Revalidates the source directory after package creation.
    /// </summary>
    /// <param name="originalBackupSet">The validated source set used by the writer.</param>
    /// <param name="expectedSerializedManifest">The exact manifest bytes written into the archive.</param>
    /// <param name="cancellationToken">The token used to cancel source-set revalidation.</param>
    /// <exception cref="InvalidDataException">
    /// Thrown when the source inventory or backup identity changes during packaging.
    /// </exception>
    private static async Task ValidateSourceSetAfterPackagingAsync(
        VaultBackupSet originalBackupSet,
        byte[] expectedSerializedManifest,
        CancellationToken cancellationToken)
    {
        VaultBackupSet revalidatedBackupSet =
            await VaultBackupStagedSetValidator.ValidateSetAsync(
                originalBackupSet.RootDirectoryPath,
                expectedSerializedManifest,
                cancellationToken).ConfigureAwait(false);

        if (revalidatedBackupSet.BackupId != originalBackupSet.BackupId ||
            !revalidatedBackupSet.Manifest.Components.SequenceEqual(
                originalBackupSet.Manifest.Components))
        {
            throw new InvalidDataException(
                "The source backup set changed while the package was being created.");
        }
    }

    /// <summary>
    /// Creates a canonical ZIP entry and writes the supplied metadata bytes.
    /// </summary>
    /// <param name="archive">The package archive being created.</param>
    /// <param name="entryName">The canonical relative entry name.</param>
    /// <param name="content">The exact UTF-8 metadata bytes to write.</param>
    /// <param name="cancellationToken">The token used to cancel the write.</param>
    private static async Task WriteByteArrayEntryAsync(
        ZipArchive archive,
        string entryName,
        byte[] content,
        CancellationToken cancellationToken)
    {
        ZipArchiveEntry entry =
            CreateCanonicalEntry(
                archive,
                entryName);

        await using Stream entryStream =
            entry.Open();

        await entryStream.WriteAsync(
            content.AsMemory(),
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Creates a canonical ZIP entry and streams one manifest-declared component
    /// while verifying the source file's size and SHA-256 digest.
    /// </summary>
    /// <param name="archive">The package archive being created.</param>
    /// <param name="backupSet">The validated backup set that owns the inventory.</param>
    /// <param name="component">The exact component descriptor from the manifest.</param>
    /// <param name="cancellationToken">The token used to cancel component copying.</param>
    /// <exception cref="InvalidDataException">
    /// Thrown when the source component is not regular or its size or digest differs.
    /// </exception>
    private static async Task WriteComponentEntryAsync(
        ZipArchive archive,
        VaultBackupSet backupSet,
        VaultBackupComponentDescriptor component,
        CancellationToken cancellationToken)
    {
        string componentPath =
            backupSet.GetComponentPath(
                component);

        EnsureRegularFile(
            componentPath,
            "A declared backup component is not a supported regular file.");

        await using var sourceStream =
            new FileStream(
                componentPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                CopyBufferSize,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        if (sourceStream.Length != component.SizeBytes)
        {
            throw new InvalidDataException(
                "A declared backup component changed size after staged-set validation.");
        }

        ZipArchiveEntry entry =
            CreateCanonicalEntry(
                archive,
                component.RelativePath);

        await using Stream entryStream =
            entry.Open();

        byte[] actualDigest =
            await CopyAndComputeSha256Async(
                sourceStream,
                entryStream,
                component.SizeBytes,
                cancellationToken).ConfigureAwait(false);

        try
        {
            string actualSha256 =
                Convert.ToHexString(actualDigest);

            if (!string.Equals(
                    actualSha256,
                    component.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "A declared backup component changed content after staged-set validation.");
            }

            if (sourceStream.Length != component.SizeBytes)
            {
                throw new InvalidDataException(
                    "A declared backup component changed size while it was being packaged.");
            }

            EnsureRegularFile(
                componentPath,
                "A declared backup component changed into an unsupported filesystem entry.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                actualDigest);
        }
    }

    /// <summary>
    /// Creates a ZIP entry with canonical metadata and without recompressing
    /// already-encrypted backup components.
    /// </summary>
    /// <param name="archive">The archive receiving the entry.</param>
    /// <param name="entryName">The canonical archive-relative entry name.</param>
    /// <returns>The newly created archive entry.</returns>
    private static ZipArchiveEntry CreateCanonicalEntry(
        ZipArchive archive,
        string entryName)
    {
        ZipArchiveEntry entry =
            archive.CreateEntry(
                entryName,
                CompressionLevel.NoCompression);

        // Avoid copying local filesystem timestamps into the portable package.
        // The logical backup timestamp remains in manifest.json.
        entry.LastWriteTime =
            CanonicalZipTimestamp;

        // Mark each entry as a regular file. No directory, symbolic-link
        // or reparse-point entries are part of the package layout.
        entry.ExternalAttributes =
            (int)FileAttributes.Normal;

        return entry;
    }

    /// <summary>
    /// Copies a stream into an optional destination while enforcing its expected
    /// uncompressed length and calculating SHA-256 over the exact bytes.
    /// </summary>
    /// <param name="source">The stream whose bytes are being read.</param>
    /// <param name="destination">The optional stream receiving each read buffer.</param>
    /// <param name="expectedLength">The exact number of bytes expected.</param>
    /// <param name="cancellationToken">The token used to cancel the copy.</param>
    /// <returns>The SHA-256 digest of the exact copied bytes.</returns>
    /// <exception cref="InvalidDataException">
    /// Thrown when the stream contains fewer or more bytes than expected.
    /// </exception>
    private static async Task<byte[]> CopyAndComputeSha256Async(
        Stream source,
        Stream? destination,
        long expectedLength,
        CancellationToken cancellationToken)
    {
        using IncrementalHash hash =
            IncrementalHash.CreateHash(
                HashAlgorithmName.SHA256);

        byte[] buffer =
            ArrayPool<byte>.Shared.Rent(
                CopyBufferSize);

        long totalBytesRead = 0;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int bytesRead =
                    await source.ReadAsync(
                        buffer.AsMemory(0, CopyBufferSize),
                        cancellationToken).ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    break;
                }

                totalBytesRead =
                    checked(totalBytesRead + bytesRead);

                if (totalBytesRead > expectedLength)
                {
                    throw new InvalidDataException(
                        "A backup component contains more bytes than its manifest declares.");
                }

                hash.AppendData(
                    buffer,
                    0,
                    bytesRead);

                if (destination is not null)
                {
                    await destination.WriteAsync(
                        buffer.AsMemory(0, bytesRead),
                        cancellationToken).ConfigureAwait(false);
                }
            }

            if (totalBytesRead != expectedLength)
            {
                throw new InvalidDataException(
                    "A backup component contains fewer bytes than its manifest declares.");
            }

            return hash.GetHashAndReset();
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(
                buffer,
                clearArray: true);
        }
    }

    /// <summary>
    /// Reopens a completed temporary package and verifies its exact entry inventory,
    /// descriptor, manifest and component sizes and digests before publication.
    /// </summary>
    /// <param name="packagePath">The completed temporary package path.</param>
    /// <param name="backupSet">The validated source set defining the expected inventory.</param>
    /// <param name="expectedFormatDescriptor">The exact serialized package descriptor bytes.</param>
    /// <param name="expectedManifest">The exact serialized logical manifest bytes.</param>
    /// <param name="cancellationToken">The token used to cancel read-back validation.</param>
    /// <exception cref="InvalidDataException">
    /// Thrown when the archive contains unexpected, missing, duplicated or altered entries.
    /// </exception>
    /// <summary>
    /// Reopens a completed temporary package through the production package
    /// reader and verifies that its validated descriptor and manifest match
    /// the exact backup set selected by the writer.
    /// </summary>
    /// <param name="packagePath">The completed temporary encrypted package path.</param>
    /// <param name="backupSet">The validated source set defining the expected inventory.</param>
    /// <param name="expectedFormatDescriptor">The exact serialized format descriptor.</param>
    /// <param name="expectedManifest">The exact serialized logical manifest.</param>
    /// <param name="componentValidationStarted">
    /// The optional observer invoked by the production reader when component
    /// integrity validation begins.
    /// </param>
    /// <param name="cancellationToken">The token used to cancel read-back validation.</param>
    /// <exception cref="InvalidDataException">
    /// Thrown when the package differs from the validated source set or exceeds
    /// the supported encrypted-envelope boundary.
    /// </exception>
    private static async Task ValidateWrittenPackageAsync(
        string packagePath,
        VaultBackupSet backupSet,
        byte[] expectedFormatDescriptor,
        byte[] expectedManifest,
        Action? componentValidationStarted,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        EnsureRegularFile(
            packagePath,
            "The temporary backup package is not a supported regular file.");

        // FileShare.Read prevents other processes from modifying or replacing
        // the temporary package while the production reader validates it.
        FileStream encryptedPackageFileStream =
            new(
                packagePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                CopyBufferSize,
                FileOptions.Asynchronous |
                FileOptions.RandomAccess);

        if (encryptedPackageFileStream.Length <= 0 ||
            encryptedPackageFileStream.Length >
            VaultBackupPackageEncryption.MaximumEnvelopeBytes)
        {
            encryptedPackageFileStream.Dispose();

            throw new InvalidDataException(
                "The generated encrypted backup package exceeds its supported envelope size.");
        }

        long originalEncryptedPackageLength =
            encryptedPackageFileStream.Length;

        // Ownership transfers to the reader. The returned session retains
        // the authenticated stream and underlying read-only file handle.
        await using VaultBackupPackageReadSession packageReadSession =
            await VaultBackupPackageReader.OpenAsync(
                encryptedPackageFileStream,
                componentValidationStarted,
                cancellationToken).ConfigureAwait(false);

        byte[] actualFormatDescriptor =
            VaultBackupPackageFormatSerializer.Serialize(
                packageReadSession.FormatDescriptor);

        byte[] actualManifest =
            VaultBackupManifestSerializer.Serialize(
                packageReadSession.Manifest);

        try
        {
            if (!actualFormatDescriptor.AsSpan().SequenceEqual(
                    expectedFormatDescriptor))
            {
                throw new InvalidDataException(
                    "The generated package descriptor differs from the expected package format.");
            }

            if (!actualManifest.AsSpan().SequenceEqual(
                    expectedManifest))
            {
                throw new InvalidDataException(
                    "The generated package manifest differs from the validated backup-set manifest.");
            }

            if (packageReadSession.BackupId != backupSet.BackupId ||
                !packageReadSession.Manifest.Components.SequenceEqual(
                    backupSet.Manifest.Components))
            {
                throw new InvalidDataException(
                    "The generated package identity or component inventory differs from the validated backup set.");
            }

            if (encryptedPackageFileStream.Length !=
                originalEncryptedPackageLength)
            {
                throw new InvalidDataException(
                    "The generated encrypted backup package changed during read-back validation.");
            }

            EnsureRegularFile(
                packagePath,
                "The temporary backup package changed into an unsupported filesystem entry.");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(actualFormatDescriptor);
            CryptographicOperations.ZeroMemory(actualManifest);
        }
    }
    private static async Task ReadExactlyAsync(
        Stream source,
        Memory<byte> destination,
        CancellationToken cancellationToken)
    {
        int totalBytesRead = 0;

        while (totalBytesRead < destination.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int bytesRead =
                await source.ReadAsync(
                    destination[totalBytesRead..],
                    cancellationToken).ConfigureAwait(false);

            if (bytesRead == 0)
            {
                throw new EndOfStreamException(
                    "A backup package metadata entry is truncated.");
            }

            totalBytesRead += bytesRead;
        }
    }

    /// <summary>
    /// Verifies that a path identifies a regular directory and not a file or reparse point.
    /// </summary>
    /// <param name="directoryPath">The directory path to inspect.</param>
    /// <param name="failureMessage">The safe validation message when the check fails.</param>
    /// <exception cref="InvalidDataException">
    /// Thrown when the path is not a supported regular directory.
    /// </exception>
    private static void EnsureRegularDirectory(
        string directoryPath,
        string failureMessage)
    {
        FileAttributes attributes =
            File.GetAttributes(directoryPath);

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                failureMessage);
        }
    }

    /// <summary>
    /// Verifies that a path identifies a regular file and not a directory or reparse point.
    /// </summary>
    /// <param name="filePath">The file path to inspect.</param>
    /// <param name="failureMessage">The safe validation message when the check fails.</param>
    /// <exception cref="InvalidDataException">
    /// Thrown when the path is not a supported regular file.
    /// </exception>
    private static void EnsureRegularFile(
        string filePath,
        string failureMessage)
    {
        FileAttributes attributes =
            File.GetAttributes(filePath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                failureMessage);
        }
    }

    /// <summary>
    /// Removes the exact temporary package file created by this writer
    /// without following or deleting a replacement reparse point.
    /// </summary>
    /// <param name="temporaryFilePath">The operation-owned temporary path.</param>
    /// <returns>
    /// True when the temporary file is absent or was safely removed;
    /// otherwise false.
    /// </returns>
    private static bool TryDeleteOwnedTemporaryFile(
        string temporaryFilePath)
    {
        try
        {
            FileAttributes attributes =
                File.GetAttributes(temporaryFilePath);

            if ((attributes & FileAttributes.Directory) != 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            File.Delete(
                temporaryFilePath);

            return true;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch (IOException)
        {
            return false;
        }
        catch (UnauthorizedAccessException)
        {
            return false;
        }
        catch (SecurityException)
        {
            return false;
        }
    }
}
