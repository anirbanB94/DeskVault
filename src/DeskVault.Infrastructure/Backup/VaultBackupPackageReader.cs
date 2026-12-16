using System.Buffers;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text.Json;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Opens and fully validates an untrusted versioned DeskVault backup package.
/// </summary>
/// <remarks>
/// The reader validates the package-format descriptor, logical manifest,
/// complete archive entry inventory, supported entry types, resource limits,
/// component sizes and component SHA-256 digests before returning a read session.
///
/// The logical manifest remains the sole authority for component identity,
/// location, size and integrity metadata. Archive entries are never used to
/// discover or supplement the component inventory.
///
/// The returned session retains the package stream and its underlying read-only file handle so that
/// another process cannot replace or modify the package between validation
/// and the subsequent restore-staging operation.
///
/// Resource bounds are intentionally explicit:
/// - 64 KiB for the package-format descriptor.
/// - 16 MiB for the logical manifest, aligned with the current restore boundary.
/// - 1 MiB for an individual protected key-recovery artifact, aligned with
///   the existing manifest factory.
/// - 100,002 ZIP entries, including the two control entries.
/// - 1 TiB for one component.
/// - 2 TiB for all uncompressed entries combined.
/// - 100:1 maximum uncompressed-to-compressed entry ratio.
/// </remarks>
internal static class VaultBackupPackageReader
{
    /// <summary>
    /// Gets the maximum serialized package-format descriptor size.
    /// </summary>
    internal const long MaximumFormatDescriptorBytes =
        64L * 1024;

    /// <summary>
    /// Gets the maximum serialized logical manifest size.
    /// </summary>
    internal const long MaximumManifestBytes =
        16L * 1024 * 1024;

    /// <summary>
    /// Gets the maximum protected key-recovery artifact size.
    /// </summary>
    internal const long MaximumProtectedKeyArtifactBytes =
        1024L * 1024;

    /// <summary>
    /// Gets the maximum uncompressed size of one declared component.
    /// </summary>
    internal const long MaximumComponentBytes =
        1024L * 1024 * 1024 * 1024;

    /// <summary>
    /// Gets the maximum combined uncompressed size of all archive entries.
    /// </summary>
    internal const long MaximumTotalUncompressedBytes =
        2L * 1024 * 1024 * 1024 * 1024;

    /// <summary>
    /// Gets the maximum number of ZIP entries, including the two control entries.
    /// </summary>
    internal const int MaximumEntryCount =
        100_002;

    /// <summary>
    /// Gets the maximum permitted uncompressed-to-compressed entry ratio.
    /// </summary>
    private const double MaximumCompressionRatio =
        100.0;

    /// <summary>
    /// Gets the maximum authenticated inner ZIP archive length, allowing bounded metadata overhead.
    /// </summary>
    private const long MaximumArchiveBytes =
        MaximumTotalUncompressedBytes + (64L * 1024 * 1024);

    /// <summary>
    /// Gets the buffer size used for bounded package-entry hashing.
    /// </summary>
    private const int CopyBufferSize =
        81920;

    /// <summary>
    /// Opens a package, validates every entry and returns a session for
    /// reading only the manifest-declared component streams.
    /// </summary>
    /// <param name="packageFilePath">The path of the completed .dvaultbackup package.</param>
    /// <param name="cancellationToken">The token used to cancel package validation.</param>
    /// <returns>A read session retaining the validated package file and archive handles.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the package path is invalid or uses an unsupported extension.
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// Thrown when the selected package file does not exist.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the archive, format descriptor, manifest, inventory, entry
    /// types, resource bounds or component integrity are invalid.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents complete package validation.
    /// </exception>
    internal static Task<VaultBackupPackageReadSession> OpenAsync(
        string packageFilePath,
        CancellationToken cancellationToken = default)
    {
        return OpenAsync(
            packageFilePath,
            manifestPrevalidator: null,
            cancellationToken: cancellationToken);
    }

    /// <summary>
    /// Opens and validates a package while allowing a caller to inspect the
    /// exact serialized manifest before strict manifest deserialization.
    /// </summary>
    /// <param name="packageFilePath">The package file to open.</param>
    /// <param name="manifestPrevalidator">
    /// An optional callback invoked with the bounded manifest bytes before
    /// strict deserialization and logical manifest validation.
    /// </param>
    /// <param name="cancellationToken">The token used to cancel package validation.</param>
    /// <returns>A read session exposing only manifest-declared component streams.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the supplied path does not identify a supported package file.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the package descriptor, manifest, inventory, entry types,
    /// resource bounds or component integrity are invalid.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents complete package validation.
    /// </exception>
    internal static Task<VaultBackupPackageReadSession> OpenAsync(
        string packageFilePath,
        Action<ReadOnlyMemory<byte>>? manifestPrevalidator,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            packageFilePath);

        cancellationToken.ThrowIfCancellationRequested();

        if (!string.Equals(
                Path.GetExtension(packageFilePath),
                VaultBackupPackageFormat.PackageFileExtension,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The selected file does not use the DeskVault backup-package extension.",
                nameof(packageFilePath));
        }

        string normalizedPackagePath =
            Path.GetFullPath(packageFilePath);

        EnsureRegularPackageFile(
            normalizedPackagePath);

        // The file-based reader retains the same sharing policy as before.
        FileStream packageFileStream =
            new(
                normalizedPackagePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                CopyBufferSize,
                FileOptions.Asynchronous |
                FileOptions.RandomAccess);

        return OpenCoreAsync(
            packageFileStream,
            manifestPrevalidator,
            () => EnsureRegularPackageFile(normalizedPackagePath),
            componentValidationStarted: null,
            cancellationToken);
    }

    /// <summary>
    /// Opens an encrypted package from a readable, seekable stream.
    /// The reader assumes ownership of the supplied stream.
    /// </summary>
    /// <param name="packageFileStream">The encrypted source positioned at zero.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>A fully validated package read session.</returns>
    internal static Task<VaultBackupPackageReadSession> OpenAsync(
        Stream packageFileStream,
        CancellationToken cancellationToken = default)
    {
        return OpenCoreAsync(
            packageFileStream,
            manifestPrevalidator: null,
            packagePathValidator: null,
            componentValidationStarted: null,
            cancellationToken);
    }

    /// <summary>
    /// Opens and validates an encrypted package while exposing a component-validation
    /// checkpoint for deterministic cancellation testing.
    /// </summary>
    /// <param name="packageFileStream">The encrypted source positioned at zero.</param>
    /// <param name="componentValidationStarted">
    /// An optional observer invoked after a component entry is opened and before
    /// its bytes are read for integrity validation.
    /// </param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>A fully validated package read session.</returns>
    internal static Task<VaultBackupPackageReadSession> OpenAsync(
        Stream packageFileStream,
        Action? componentValidationStarted,
        CancellationToken cancellationToken = default)
    {
        return OpenCoreAsync(
            packageFileStream,
            manifestPrevalidator: null,
            packagePathValidator: null,
            componentValidationStarted,
            cancellationToken);
    }

    /// <summary>
    /// Performs the shared authenticated-envelope and logical package validation.
    /// </summary>
    /// <param name="packageFileStream">The encrypted package source stream.</param>
    /// <param name="manifestPrevalidator">The optional manifest inspection callback.</param>
    /// <param name="packagePathValidator">The optional path integrity callback.</param>
    /// <param name="componentValidationStarted">
    /// The optional observer invoked before component integrity-validation reads.
    /// </param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>The fully validated package read session.</returns>
    private static async Task<VaultBackupPackageReadSession> OpenCoreAsync(
        Stream packageFileStream,
        Action<ReadOnlyMemory<byte>>? manifestPrevalidator,
        Action? packagePathValidator,
        Action? componentValidationStarted,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(
            packageFileStream);

        Stream? ownedPackageStream = null;
        Stream? ownedPackageFileStream = packageFileStream;
        ZipArchive? ownedArchive = null;

        try
        {
            if (!packageFileStream.CanRead ||
                !packageFileStream.CanSeek)
            {
                throw new ArgumentException(
                    "The encrypted package source must be readable and seekable.",
                    nameof(packageFileStream));
            }

            if (packageFileStream.Position != 0)
            {
                throw new ArgumentException(
                    "The encrypted package source must be positioned at its beginning.",
                    nameof(packageFileStream));
            }

            cancellationToken.ThrowIfCancellationRequested();
            if (packageFileStream.Length <= 0)
            {
                throw new InvalidDataException(
                    "The backup package is empty.");
            }

            packagePathValidator?.Invoke();

            // The .dvaultbackup extension is reserved for authenticated,
            // encrypted envelopes. A raw ZIP archive is never accepted as a
            // published DeskVault backup package.
            byte[] envelopeProbe =
                new byte[VaultBackupPackageEncryption.FixedHeaderLength];

            Stream packageStream;

            try
            {
                int probeBytesRead = 0;

                while (probeBytesRead < envelopeProbe.Length)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    int bytesRead =
                        await packageFileStream.ReadAsync(
                            envelopeProbe.AsMemory(probeBytesRead),
                            cancellationToken).ConfigureAwait(false);

                    if (bytesRead == 0)
                    {
                        break;
                    }

                    probeBytesRead += bytesRead;
                }

                packageFileStream.Position = 0;

                if (!VaultBackupPackageEncryption.IsEncryptedEnvelope(envelopeProbe))
                {
                    throw new InvalidDataException(
                        "The selected file is not an encrypted DeskVault backup package.");
                }

                if (packageFileStream.Length >
                    VaultBackupPackageEncryption.MaximumEnvelopeBytes)
                {
                    throw new InvalidDataException(
                        "The encrypted backup package exceeds the supported envelope size.");
                }

                // Authenticate the complete envelope before ZIP parsing,
                // manifest interpretation or component extraction.
                packageStream =
                    await VaultBackupPackageEncryptionReadStream.OpenAsync(
                        packageFileStream,
                        cancellationToken).ConfigureAwait(false);

                ownedPackageStream = packageStream;

                // Ownership transfers to the authenticated wrapper only
                // after its successful construction.
                ownedPackageFileStream = null;
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    envelopeProbe);
            }

            // The authenticated envelope exposes only its bounded inner ZIP archive.
            if (packageStream.Length <= 0 ||
                packageStream.Length > MaximumArchiveBytes)
            {
                throw new InvalidDataException(
                    "The authenticated backup archive exceeds the supported archive-size boundary.");
            }

            packagePathValidator?.Invoke();

            long originalPackageLength =
                packageStream.Length;

            ZipArchive archive;

            try
            {
                archive =
                    new ZipArchive(
                        packageStream,
                        ZipArchiveMode.Read,
                        leaveOpen: true);
            }
            catch (InvalidDataException)
            {
                throw;
            }
            catch (IOException exception)
            {
                throw new InvalidDataException(
                    "The backup package archive structure is invalid.",
                    exception);
            }

            ownedArchive =
                archive;

            if (archive.Entries.Count < 2 ||
                archive.Entries.Count > MaximumEntryCount)
            {
                throw new InvalidDataException(
                    "The backup package contains an unsupported number of entries.");
            }

            Dictionary<string, ZipArchiveEntry> entriesByName =
                new(StringComparer.OrdinalIgnoreCase);

            foreach (ZipArchiveEntry entry in archive.Entries)
            {
                cancellationToken.ThrowIfCancellationRequested();

                ValidateSupportedEntryType(
                    entry);

                // Windows filesystems are case-insensitive by default.
                // Reject collisions before any component stream is opened.
                if (!entriesByName.TryAdd(
                        entry.FullName,
                        entry))
                {
                    throw new InvalidDataException(
                        "The backup package contains duplicate or case-colliding entry names.");
                }
            }

            ZipArchiveEntry formatDescriptorEntry =
                GetRequiredEntry(
                    entriesByName,
                    VaultBackupPackageFormat.FormatDescriptorEntryName);

            ZipArchiveEntry manifestEntry =
                GetRequiredEntry(
                    entriesByName,
                    VaultBackupPackageFormat.ManifestEntryName);

            ValidateEntryLengthAndCompression(
                formatDescriptorEntry,
                MaximumFormatDescriptorBytes);

            ValidateEntryLengthAndCompression(
                manifestEntry,
                MaximumManifestBytes);

            long totalUncompressedBytes = 0;

            totalUncompressedBytes =
                AddToUncompressedTotal(
                    totalUncompressedBytes,
                    formatDescriptorEntry.Length);

            totalUncompressedBytes =
                AddToUncompressedTotal(
                    totalUncompressedBytes,
                    manifestEntry.Length);

            byte[] serializedFormatDescriptor =
                await ReadControlEntryAsync(
                    formatDescriptorEntry,
                    MaximumFormatDescriptorBytes,
                    cancellationToken).ConfigureAwait(false);

            VaultBackupPackageFormatDescriptor formatDescriptor;

            try
            {
                formatDescriptor =
                    VaultBackupPackageFormatSerializer.Deserialize(
                        serializedFormatDescriptor);

                VaultBackupPackageFormatValidator.Validate(
                    formatDescriptor);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The backup package format descriptor is invalid.",
                    exception);
            }

            byte[] serializedManifest =
                await ReadControlEntryAsync(
                    manifestEntry,
                    MaximumManifestBytes,
                    cancellationToken).ConfigureAwait(false);

            // Preserve restore-specific classification of readable recovery targets.
            // The callback receives bytes from this already-open, bounded archive.
            manifestPrevalidator?.Invoke(serializedManifest);

            VaultBackupManifest manifest;

            try
            {
                manifest =
                    VaultBackupManifestSerializer.Deserialize(
                        serializedManifest);

                VaultBackupManifestValidator.Validate(
                    manifest);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The backup package manifest is invalid.",
                    exception);
            }

            if (manifest.Components.Count > MaximumEntryCount - 2)
            {
                throw new InvalidDataException(
                    "The backup manifest declares more components than the package reader supports.");
            }

            int expectedEntryCount =
                checked(manifest.Components.Count + 2);

            if (entriesByName.Count != expectedEntryCount)
            {
                throw new InvalidDataException(
                    "The backup package contains missing or unexpected entries.");
            }

            HashSet<string> validatedEntryNames =
            [
                VaultBackupPackageFormat.FormatDescriptorEntryName,
                VaultBackupPackageFormat.ManifestEntryName
            ];

            foreach (VaultBackupComponentDescriptor component
                     in manifest.Components)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (component.SizeBytes > MaximumComponentBytes)
                {
                    throw new InvalidDataException(
                        "A backup component exceeds the supported individual component size.");
                }

                if ((component.Kind ==
                        VaultBackupComponentKind.DocumentEncryptionKeyRecovery ||
                     component.Kind ==
                        VaultBackupComponentKind.DatabaseEncryptionKeyRecovery) &&
                    component.SizeBytes > MaximumProtectedKeyArtifactBytes)
                {
                    throw new InvalidDataException(
                        "A protected key-recovery component exceeds the supported key-artifact size.");
                }

                ZipArchiveEntry componentEntry =
                    GetRequiredEntry(
                        entriesByName,
                        component.RelativePath);

                // A case-insensitive lookup detects collisions, but the stored
                // entry name must still equal the canonical manifest path exactly.
                if (!string.Equals(
                        componentEntry.FullName,
                        component.RelativePath,
                        StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        "A package component entry does not use its exact canonical manifest path.");
                }

                if (!validatedEntryNames.Add(
                        componentEntry.FullName))
                {
                    throw new InvalidDataException(
                        "The package manifest resolves multiple components to the same archive entry.");
                }

                ValidateEntryLengthAndCompression(
                    componentEntry,
                    MaximumComponentBytes);

                if (componentEntry.Length != component.SizeBytes)
                {
                    throw new InvalidDataException(
                        "A package component length does not match the manifest.");
                }

                totalUncompressedBytes =
                    AddToUncompressedTotal(
                        totalUncompressedBytes,
                        componentEntry.Length);

                await VerifyComponentEntryAsync(
                    componentEntry,
                    component,
                    componentValidationStarted,
                    cancellationToken).ConfigureAwait(false);
            }

            if (validatedEntryNames.Count != entriesByName.Count)
            {
                throw new InvalidDataException(
                    "The backup package contains an archive entry that is not declared by its manifest.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (packageStream.Length != originalPackageLength)
            {
                throw new InvalidDataException(
                    "The backup package changed while it was being validated.");
            }

            packagePathValidator?.Invoke();

            // Preserve an immutable component inventory for the read session.
            VaultBackupManifest sessionManifest =
                manifest with
                {
                    Components = Array.AsReadOnly(
                        manifest.Components.ToArray())
                };

            var session =
                new VaultBackupPackageReadSession(
                    packageStream,
                    archive,
                    formatDescriptor,
                    sessionManifest,
                    entriesByName);

            // Ownership transfers to the returned session only after validation.
            ownedPackageStream = null;
            ownedArchive = null;

            return session;
        }
        catch
        {
            ownedArchive?.Dispose();
            ownedPackageStream?.Dispose();
            ownedPackageFileStream?.Dispose();

            throw;
        }
    }

    /// <summary>
    /// Finds an archive entry using Windows-compatible case-insensitive
    /// lookup and then requires its stored name to match exactly.
    /// </summary>
    /// <param name="entriesByName">The duplicate-free archive entry map.</param>
    /// <param name="expectedName">The exact canonical entry name required by the package contract.</param>
    /// <returns>The matching archive entry.</returns>
    /// <exception cref="InvalidDataException">
    /// Thrown when the required entry is missing or differs in case.
    /// </exception>
    private static ZipArchiveEntry GetRequiredEntry(
        Dictionary<string, ZipArchiveEntry> entriesByName,
        string expectedName)
    {
        if (!entriesByName.TryGetValue(
                expectedName,
                out ZipArchiveEntry? entry) ||
            entry is null ||
            !string.Equals(
                entry.FullName,
                expectedName,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The backup package is missing a required canonical entry.");
        }

        return entry;
    }

    /// <summary>
    /// Rejects archive entries whose metadata represents a directory,
    /// symbolic link, reparse point, device or another non-regular file type.
    /// </summary>
    /// <param name="entry">The archive entry whose external attributes are inspected.</param>
    /// <exception cref="InvalidDataException">
    /// Thrown when the entry uses an unsupported filesystem object type.
    /// </exception>
    private static void ValidateSupportedEntryType(
        ZipArchiveEntry entry)
    {
        if (string.IsNullOrEmpty(entry.FullName) ||
            entry.FullName.EndsWith('/') ||
            entry.FullName.Contains('\\'))
        {
            throw new InvalidDataException(
                "The backup package contains a non-canonical or directory entry name.");
        }

        FileAttributes windowsAttributes =
            (FileAttributes)(entry.ExternalAttributes & 0xFFFF);

        if ((windowsAttributes & FileAttributes.Directory) != 0 ||
            (windowsAttributes & FileAttributes.ReparsePoint) != 0 ||
            (windowsAttributes & FileAttributes.Device) != 0)
        {
            throw new InvalidDataException(
                "The backup package contains an unsupported filesystem entry type.");
        }

        // ZIP external attributes can also carry Unix file-type bits.
        // Accept unspecified type metadata or regular files only.
        uint unixMode =
            unchecked((uint)entry.ExternalAttributes) >> 16;

        uint unixFileType =
            unixMode & 0xF000;

        if (unixFileType != 0 &&
            unixFileType != 0x8000)
        {
            throw new InvalidDataException(
                "The backup package contains an unsupported Unix filesystem entry type.");
        }
    }

    /// <summary>
    /// Validates one entry's uncompressed length, configured maximum and
    /// uncompressed-to-compressed ratio before reading its payload.
    /// </summary>
    /// <param name="entry">The entry being checked.</param>
    /// <param name="maximumAllowedLength">The maximum uncompressed size for this entry.</param>
    /// <exception cref="InvalidDataException">
    /// Thrown when entry size or compression metadata exceeds reader policy.
    /// </exception>
    private static void ValidateEntryLengthAndCompression(
        ZipArchiveEntry entry,
        long maximumAllowedLength)
    {
        if (entry.Length <= 0 ||
            entry.Length > maximumAllowedLength ||
            entry.CompressedLength <= 0)
        {
            throw new InvalidDataException(
                "A backup package entry has an unsupported size or compressed length.");
        }

        double compressionRatio =
            (double)entry.Length / entry.CompressedLength;

        if (compressionRatio > MaximumCompressionRatio)
        {
            throw new InvalidDataException(
                "A backup package entry exceeds the supported decompression ratio.");
        }
    }

    /// <summary>
    /// Adds an entry's advertised uncompressed length to the running
    /// archive total without allowing arithmetic overflow or policy excess.
    /// </summary>
    /// <param name="currentTotal">The total already accepted.</param>
    /// <param name="entryLength">The entry's advertised uncompressed length.</param>
    /// <returns>The updated total uncompressed length.</returns>
    /// <exception cref="InvalidDataException">
    /// Thrown when the combined uncompressed size exceeds the configured limit.
    /// </exception>
    internal static long AddToUncompressedTotal(
        long currentTotal,
        long entryLength)
    {
        if (entryLength < 0 ||
            currentTotal > MaximumTotalUncompressedBytes - entryLength)
        {
            throw new InvalidDataException(
                "The backup package exceeds the supported total uncompressed size.");
        }

        return currentTotal + entryLength;
    }

    /// <summary>
    /// Reads a bounded control entry into memory and verifies that its
    /// decompressed stream ends at the advertised length.
    /// </summary>
    /// <param name="entry">The format descriptor or manifest entry.</param>
    /// <param name="maximumAllowedLength">The maximum permitted control-entry size.</param>
    /// <param name="cancellationToken">The token used to cancel the read.</param>
    /// <returns>The exact uncompressed entry bytes.</returns>
    /// <exception cref="InvalidDataException">
    /// Thrown when the control entry is truncated or exceeds its size bound.
    /// </exception>
    private static async Task<byte[]> ReadControlEntryAsync(
        ZipArchiveEntry entry,
        long maximumAllowedLength,
        CancellationToken cancellationToken)
    {
        if (entry.Length <= 0 ||
            entry.Length > maximumAllowedLength ||
            entry.Length > int.MaxValue)
        {
            throw new InvalidDataException(
                "A backup package control entry exceeds its supported size.");
        }

        byte[] content =
            new byte[checked((int)entry.Length)];

        await using Stream entryStream =
            entry.Open();

        int totalBytesRead = 0;

        while (totalBytesRead < content.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int bytesRead =
                await entryStream.ReadAsync(
                    content.AsMemory(totalBytesRead),
                    cancellationToken).ConfigureAwait(false);

            if (bytesRead == 0)
            {
                throw new InvalidDataException(
                    "A backup package control entry is truncated.");
            }

            totalBytesRead += bytesRead;
        }

        byte[] extraByte = new byte[1];

        int extraBytesRead =
            await entryStream.ReadAsync(
                extraByte.AsMemory(),
                cancellationToken).ConfigureAwait(false);

        if (extraBytesRead != 0)
        {
            throw new InvalidDataException(
                "A backup package control entry contains more bytes than declared.");
        }

        return content;
    }

    /// <summary>
    /// Streams one component entry and verifies that its decompressed bytes
    /// exactly match the manifest's declared length and SHA-256 digest.
    /// </summary>
    /// <param name="entry">The package entry containing the component.</param>
    /// <param name="component">The authoritative component descriptor.</param>
    /// <param name="componentValidationStarted">
    /// The optional observer invoked after opening the entry and before reading
    /// its component bytes for integrity validation.
    /// </param>
    /// <param name="cancellationToken">The token used to cancel integrity validation.</param>
    /// <exception cref="InvalidDataException">
    /// Thrown when the decompressed length or digest differs from the manifest.
    /// </exception>
    private static async Task VerifyComponentEntryAsync(
        ZipArchiveEntry entry,
        VaultBackupComponentDescriptor component,
        Action? componentValidationStarted,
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
            await using Stream entryStream =
                entry.Open();

            // This checkpoint is inside production-reader integrity validation.
            // It runs after opening the component stream and before its first read.
            componentValidationStarted?.Invoke();

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int bytesRead =
                    await entryStream.ReadAsync(
                        buffer.AsMemory(0, CopyBufferSize),
                        cancellationToken).ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    break;
                }

                totalBytesRead =
                    checked(totalBytesRead + bytesRead);

                if (totalBytesRead > component.SizeBytes ||
                    totalBytesRead > MaximumComponentBytes)
                {
                    throw new InvalidDataException(
                        "A backup package component contains more bytes than permitted.");
                }

                hash.AppendData(
                    buffer,
                    0,
                    bytesRead);
            }

            if (totalBytesRead != component.SizeBytes)
            {
                throw new InvalidDataException(
                    "A backup package component is truncated or has an unexpected length.");
            }

            byte[] actualDigest =
                hash.GetHashAndReset();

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
                        "A backup package component failed its SHA-256 integrity check.");
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    actualDigest);
            }
        }
        finally
        {
            ArrayPool<byte>.Shared.Return(
                buffer,
                clearArray: true);
        }
    }

    /// <summary>
    /// Verifies that the selected package path currently identifies a regular
    /// file rather than a directory or reparse point.
    /// </summary>
    /// <param name="packageFilePath">The normalized package path.</param>
    /// <exception cref="FileNotFoundException">
    /// Thrown when the package path does not exist.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the path identifies an unsupported filesystem entry.
    /// </exception>
    private static void EnsureRegularPackageFile(
        string packageFilePath)
    {
        FileAttributes attributes;

        try
        {
            attributes =
                File.GetAttributes(packageFilePath);
        }
        catch (DirectoryNotFoundException)
        {
            throw new FileNotFoundException(
                "The selected backup package does not exist.",
                packageFilePath);
        }

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0 ||
            (attributes & FileAttributes.Device) != 0)
        {
            throw new InvalidDataException(
                "The selected backup package is not a supported regular file.");
        }
    }
}

/// <summary>
/// Holds the file and ZIP archive handles for a fully validated backup package.
/// </summary>
/// <remarks>
/// The session prevents the package file from being replaced or opened for
/// writing while restore staging consumes its component streams.
///
/// Only components present in the validated manifest can be opened.
/// The control descriptor and manifest are deliberately not exposed as
/// arbitrary component streams.
/// </remarks>
internal sealed class VaultBackupPackageReadSession : IDisposable, IAsyncDisposable
{
    private readonly Stream _packageStream;
    private readonly ZipArchive _archive;
    private readonly Dictionary<string, ZipArchiveEntry> _entriesByName;

    private bool _disposed;

    /// <summary>
    /// Initializes a read session after the package reader has completed
    /// all archive, format, manifest and component validation.
    /// </summary>
    /// <param name="packageStream">The authenticated plaintext view over the encrypted package envelope.</param>
    /// <param name="archive">The opened ZIP archive that owns component entry locations.</param>
    /// <param name="formatDescriptor">The validated package-format descriptor.</param>
    /// <param name="manifest">The validated logical manifest.</param>
    /// <param name="entriesByName">The duplicate-free archive entry map.</param>
    internal VaultBackupPackageReadSession(
        Stream packageStream,
        ZipArchive archive,
        VaultBackupPackageFormatDescriptor formatDescriptor,
        VaultBackupManifest manifest,
        Dictionary<string, ZipArchiveEntry> entriesByName)
    {
        ArgumentNullException.ThrowIfNull(packageStream);
        ArgumentNullException.ThrowIfNull(archive);
        ArgumentNullException.ThrowIfNull(formatDescriptor);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentNullException.ThrowIfNull(entriesByName);

        _packageStream = packageStream;
        _archive = archive;
        _entriesByName = entriesByName;

        FormatDescriptor = formatDescriptor;
        Manifest = manifest;
    }

    /// <summary>
    /// Gets the validated physical package-format descriptor.
    /// </summary>
    public VaultBackupPackageFormatDescriptor FormatDescriptor { get; }

    /// <summary>
    /// Gets the validated logical manifest and authoritative component inventory.
    /// </summary>
    public VaultBackupManifest Manifest { get; }

    /// <summary>
    /// Gets the validated backup identity from the logical manifest.
    /// </summary>
    public Guid BackupId =>
        Manifest.BackupId;

    /// <summary>
    /// Opens a read stream for a component declared by the validated manifest.
    /// </summary>
    /// <param name="component">The exact component descriptor from the manifest.</param>
    /// <returns>A stream exposing the component's uncompressed archive content.</returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when the read session has already been disposed.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the requested component is not part of the validated manifest.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when a previously validated component entry is unexpectedly absent.
    /// </exception>
    public Stream OpenComponentStream(
        VaultBackupComponentDescriptor component)
    {
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);

        ArgumentNullException.ThrowIfNull(
            component);

        if (!Manifest.Components.Contains(component))
        {
            throw new ArgumentException(
                "The requested component is not declared by the validated backup manifest.",
                nameof(component));
        }

        if (!_entriesByName.TryGetValue(
                component.RelativePath,
                out ZipArchiveEntry? entry) ||
            entry is null ||
            !string.Equals(
                entry.FullName,
                component.RelativePath,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The validated package component entry is unexpectedly unavailable.");
        }

        return entry.Open();
    }

    /// <summary>
    /// Releases the ZIP archive and package file handles.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            _archive.Dispose();
        }
        finally
        {
            _packageStream.Dispose();
        }
    }

    /// <summary>
    /// Asynchronously releases the retained package handles.
    /// </summary>
    /// <returns>A completed value task after the handles are disposed.</returns>
    public ValueTask DisposeAsync()
    {
        Dispose();

        return ValueTask.CompletedTask;
    }
}
