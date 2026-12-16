using System.Security.Cryptography;
using System.Text.Json;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Validates the exact filesystem contents of a staged vault backup against
/// its serialized manifest.
/// </summary>
/// <remarks>
/// The manifest is a descriptor, not a logical backup component. The staged
/// directory must contain the manifest plus exactly the declared component
/// files beneath the canonical Database, Documents and Security directories.
///
/// Validation rejects reparse points, unexpected entries, missing files,
/// incorrect file sizes and SHA-256 mismatches. It does not claim that the
/// manifest digest authenticates the backup against an actor able to replace
/// both a component and its manifest.
/// </remarks>
public static class VaultBackupStagedSetValidator
{
    /// <summary>
    /// Gets the canonical filename used for the serialized manifest.
    /// </summary>
    public const string ManifestFileName =
        "manifest.json";

    private static readonly string[] ExpectedComponentDirectories =
    [
        "Database",
        "Documents",
        "Security"
    ];

    /// <summary>
    /// Validates the manifest and every file in a staged backup directory.
    /// </summary>
    /// <param name="stagingDirectory">
    /// The destination-side staging directory to validate.
    /// </param>
    /// <param name="expectedSerializedManifest">
    /// The exact serialized manifest bytes supplied by the manifest factory.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel staged-set validation.
    /// </param>
    /// <returns>
    /// The structurally validated manifest read back from the staged file.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the staging path is invalid or the expected manifest is empty.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">
    /// Thrown when the staging directory does not exist.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the staged files do not exactly match the manifest.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents successful validation.
    /// </exception>
    public static async Task<VaultBackupManifest> ValidateAsync(
        string stagingDirectory,
        ReadOnlyMemory<byte> expectedSerializedManifest,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            stagingDirectory);

        if (expectedSerializedManifest.IsEmpty)
        {
            throw new ArgumentException(
                "The expected serialized manifest must not be empty.",
                nameof(expectedSerializedManifest));
        }

        cancellationToken.ThrowIfCancellationRequested();

        string fullStagingDirectory =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(
                    stagingDirectory));

        if (!Directory.Exists(fullStagingDirectory))
        {
            throw new DirectoryNotFoundException(
                "The backup staging directory does not exist.");
        }

        EnsureRegularDirectory(
            fullStagingDirectory,
            "The backup staging root is not a supported regular directory.");

        string manifestPath =
            Path.Combine(
                fullStagingDirectory,
                ManifestFileName);

        byte[] stagedManifestBytes =
            await ReadManifestBytesAsync(
                manifestPath,
                expectedSerializedManifest,
                cancellationToken).ConfigureAwait(false);

        VaultBackupManifest manifest;

        try
        {
            manifest =
                VaultBackupManifestSerializer.Deserialize(
                    stagedManifestBytes);

            VaultBackupManifestValidator.Validate(
                manifest);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The staged backup manifest is invalid.",
                exception);
        }

        cancellationToken.ThrowIfCancellationRequested();

        var actualFiles =
            new HashSet<string>(
                StringComparer.Ordinal);

        var actualDirectories =
            new HashSet<string>(
                StringComparer.Ordinal);

        CollectStagedEntries(
            fullStagingDirectory,
            string.Empty,
            actualFiles,
            actualDirectories);

        HashSet<string> expectedFiles =
            [
                ManifestFileName,
                .. manifest.Components.Select(
                    component => component.RelativePath)
            ];

        HashSet<string> expectedDirectories =
            new(
                ExpectedComponentDirectories,
                StringComparer.Ordinal);

        if (!actualFiles.SetEquals(expectedFiles))
        {
            throw new InvalidDataException(
                "The staged backup contains missing, duplicate or unexpected files.");
        }

        if (!actualDirectories.SetEquals(expectedDirectories))
        {
            throw new InvalidDataException(
                "The staged backup contains missing, nested or unexpected directories.");
        }

        foreach (VaultBackupComponentDescriptor component
                 in manifest.Components)
        {
            cancellationToken.ThrowIfCancellationRequested();

            string componentPath =
                ResolveComponentPath(
                    fullStagingDirectory,
                    component.RelativePath);

            await VerifyComponentAsync(
                componentPath,
                component,
                cancellationToken).ConfigureAwait(false);
        }

        // Re-read the manifest after component verification so a replacement
        // during validation cannot silently become the published descriptor.
        byte[] finalManifestBytes =
            await ReadManifestBytesAsync(
                manifestPath,
                expectedSerializedManifest,
                cancellationToken).ConfigureAwait(false);

        if (!finalManifestBytes.SequenceEqual(stagedManifestBytes))
        {
            throw new InvalidDataException(
                "The staged backup manifest changed during validation.");
        }

        return manifest;
    }

    /// <summary>
    /// Validates a complete staged backup set and returns its typed,
    /// manifest-backed Infrastructure representation.
    /// </summary>
    /// <param name="stagingDirectory">
    /// The destination-side staging directory to validate.
    /// </param>
    /// <param name="expectedSerializedManifest">
    /// The exact serialized manifest bytes supplied by the manifest factory.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel staged-set validation.
    /// </param>
    /// <returns>
    /// A validated backup-set view containing the normalized root path
    /// and immutable manifest component inventory.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the staging path is invalid or the expected manifest is empty.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">
    /// Thrown when the staging directory does not exist.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the staged files do not exactly match the manifest.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents successful validation.
    /// </exception>
    internal static async Task<VaultBackupSet> ValidateSetAsync(
        string stagingDirectory,
        ReadOnlyMemory<byte> expectedSerializedManifest,
        CancellationToken cancellationToken = default)
    {
        VaultBackupManifest manifest =
            await ValidateAsync(
                stagingDirectory,
                expectedSerializedManifest,
                cancellationToken).ConfigureAwait(false);

        // Construct the typed set only after the existing validator has
        // completed all manifest, inventory, size and digest checks.
        return new VaultBackupSet(
            stagingDirectory,
            manifest);
    }

    /// <summary>
    /// Reads the manifest from a regular file and requires its exact bytes
    /// to match the serialized manifest supplied by the factory.
    /// </summary>
    private static async Task<byte[]> ReadManifestBytesAsync(
        string manifestPath,
        ReadOnlyMemory<byte> expectedSerializedManifest,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        FileAttributes attributes =
            File.GetAttributes(manifestPath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The staged manifest is not a supported regular file.");
        }

        await using var stream =
            new FileStream(
                manifestPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        if (stream.Length != expectedSerializedManifest.Length)
        {
            throw new InvalidDataException(
                "The staged manifest size does not match the expected manifest.");
        }

        byte[] manifestBytes =
            new byte[expectedSerializedManifest.Length];

        await ReadExactlyAsync(
            stream,
            manifestBytes,
            cancellationToken).ConfigureAwait(false);

        if (stream.Position != expectedSerializedManifest.Length ||
            stream.Length != expectedSerializedManifest.Length ||
            !ByteSequencesEqual(
                expectedSerializedManifest,
                manifestBytes))
        {
            throw new InvalidDataException(
                "The staged manifest does not match the validated manifest produced by the factory.");
        }

        FileAttributes currentAttributes =
            File.GetAttributes(manifestPath);

        if ((currentAttributes & FileAttributes.Directory) != 0 ||
            (currentAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The staged manifest changed into an unsupported filesystem entry.");
        }

        return manifestBytes;
    }

    /// <summary>
    /// Recursively inventories the staging tree without following reparse
    /// points. All returned paths use manifest-style forward slashes.
    /// </summary>
    private static void CollectStagedEntries(
        string directoryPath,
        string relativeDirectoryPath,
        HashSet<string> files,
        HashSet<string> directories)
    {
        foreach (string entryPath
                 in Directory.EnumerateFileSystemEntries(directoryPath))
        {
            FileAttributes attributes =
                File.GetAttributes(entryPath);

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The staged backup contains an unsupported reparse point.");
            }

            string entryName =
                Path.GetFileName(entryPath);

            string relativePath =
                string.IsNullOrEmpty(relativeDirectoryPath)
                    ? entryName
                    : $"{relativeDirectoryPath}/{entryName}";

            if ((attributes & FileAttributes.Directory) != 0)
            {
                directories.Add(
                    relativePath);

                CollectStagedEntries(
                    entryPath,
                    relativePath,
                    files,
                    directories);
            }
            else
            {
                files.Add(
                    relativePath);
            }
        }
    }

    /// <summary>
    /// Verifies that a declared component is a regular file with the
    /// exact size and SHA-256 digest recorded in the manifest.
    /// </summary>
    private static async Task VerifyComponentAsync(
        string componentPath,
        VaultBackupComponentDescriptor component,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        FileAttributes attributes =
            File.GetAttributes(componentPath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A declared backup component is not a supported regular file.");
        }

        await using var stream =
            new FileStream(
                componentPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        if (stream.Length != component.SizeBytes)
        {
            throw new InvalidDataException(
                "A staged backup component has an unexpected size.");
        }

        byte[] digest =
            await SHA256.HashDataAsync(
                stream,
                cancellationToken).ConfigureAwait(false);

        try
        {
            string actualSha256 =
                Convert.ToHexString(digest);

            if (!string.Equals(
                    actualSha256,
                    component.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "A staged backup component failed its SHA-256 integrity check.");
            }

            if (stream.Length != component.SizeBytes)
            {
                throw new InvalidDataException(
                    "A staged backup component changed during validation.");
            }

            FileAttributes currentAttributes =
                File.GetAttributes(componentPath);

            if ((currentAttributes & FileAttributes.Directory) != 0 ||
                (currentAttributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "A staged backup component changed into an unsupported filesystem entry.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                digest);
        }
    }

    /// <summary>
    /// Resolves a validated manifest-relative component path beneath the
    /// staging root.
    /// </summary>
    private static string ResolveComponentPath(
        string stagingDirectory,
        string relativePath)
    {
        string platformRelativePath =
            relativePath.Replace(
                '/',
                Path.DirectorySeparatorChar);

        string componentPath =
            Path.GetFullPath(
                Path.Combine(
                    stagingDirectory,
                    platformRelativePath));

        string relativeToStaging =
            Path.GetRelativePath(
                stagingDirectory,
                componentPath);

        if (Path.IsPathRooted(relativeToStaging) ||
            relativeToStaging == ".." ||
            relativeToStaging.StartsWith(
                $"..{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "A backup component path resolves outside the staging directory.");
        }

        return componentPath;
    }

    /// <summary>
    /// Verifies that a filesystem entry is an existing regular directory.
    /// </summary>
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
    /// Reads exactly the requested bytes or fails when the stream is truncated.
    /// </summary>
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
                    "The staged backup manifest is truncated.");
            }

            totalBytesRead += bytesRead;
        }
    }


    /// <summary>
    /// Compares the expected serialized manifest with the bytes read from disk.
    /// </summary>
    private static bool ByteSequencesEqual(
        ReadOnlyMemory<byte> expected,
        byte[] actual)
    {
        return expected.Length == actual.Length &&
               expected.Span.SequenceEqual(actual);
    }
}
