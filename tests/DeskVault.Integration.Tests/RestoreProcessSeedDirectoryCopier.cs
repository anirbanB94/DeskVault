using DeskVault.Tests.ProcessHosting;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Copies an immutable restore-process seed directory into a fresh,
/// independently owned destination directory.
/// </summary>
/// <remarks>
/// The complete source tree is validated before destination creation.
/// Reparse points, device entries, offline/cloud placeholders, and
/// unrecognized filesystem attributes are rejected. The copier never
/// overwrites an existing destination file or directory.
/// </remarks>
internal static class RestoreProcessSeedDirectoryCopier
{
    /// <summary>
    /// Defines the filesystem attributes permitted on immutable seed files
    /// and directories.
    /// </summary>
    private const FileAttributes SupportedAttributes =
        FileAttributes.ReadOnly |
        FileAttributes.Hidden |
        FileAttributes.System |
        FileAttributes.Directory |
        FileAttributes.Archive |
        FileAttributes.Normal |
        FileAttributes.Temporary |
        FileAttributes.SparseFile |
        FileAttributes.Compressed |
        FileAttributes.NotContentIndexed |
        FileAttributes.Encrypted;

    /// <summary>
    /// Defines the platform-appropriate comparison used for normalized
    /// filesystem paths.
    /// </summary>
    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    /// <summary>
    /// Copies a validated directory tree without sharing mutable files
    /// with the source seed or overwriting an existing destination.
    /// </summary>
    /// <param name="sourceDirectoryPath">The immutable source directory.</param>
    /// <param name="destinationDirectoryPath">The new destination directory.</param>
    /// <param name="destinationWorkspace">The lifecycle owner of the destination and any incomplete staging content.</param>
    /// <param name="attributeReader">
    /// Optional filesystem-attribute reader used for deterministic validation tests.
    /// Production callers must omit this argument.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A required path is null, empty, or whitespace.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">
    /// The source directory does not exist.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The source contains a reparse point, device, unsupported filesystem
    /// attribute, or entry that is not a regular file or directory.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The source and destination paths overlap.
    /// </exception>
    /// <exception cref="IOException">
    /// The destination already exists or a filesystem copy operation fails.
    /// </exception>
    internal static void CopyDirectory(
        string sourceDirectoryPath,
        string destinationDirectoryPath,
        TemporaryTestWorkspace destinationWorkspace,
        Func<string, FileAttributes>? attributeReader = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(sourceDirectoryPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(destinationDirectoryPath);
        ArgumentNullException.ThrowIfNull(destinationWorkspace);

        Func<string, FileAttributes> readAttributes =
            attributeReader ?? File.GetAttributes;

        string sourceDirectory =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(sourceDirectoryPath));

        string destinationDirectory =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(destinationDirectoryPath));

        string destinationWorkspaceRoot =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(destinationWorkspace.RootDirectory));

        if (string.Equals(
                destinationDirectory,
                destinationWorkspaceRoot,
                PathComparison) ||
            !IsSameOrDescendantPath(
                destinationDirectory,
                destinationWorkspaceRoot))
        {
            throw new InvalidOperationException(
                "The restore seed destination must be a child of its owning temporary workspace.");
        }

        if (PathsOverlap(
                sourceDirectory,
                destinationDirectory))
        {
            throw new InvalidOperationException(
                "The restore seed source and destination directories must not overlap.");
        }

        if (!Directory.Exists(sourceDirectory))
        {
            throw new DirectoryNotFoundException(
                "The restore seed source directory does not exist.");
        }

        FileAttributes sourceAttributes =
            readAttributes(sourceDirectory);

        ValidateSupportedAttributes(
            sourceDirectory,
            sourceAttributes);

        if ((sourceAttributes & FileAttributes.Directory) == 0)
        {
            throw new InvalidDataException(
                "The restore seed source must be a regular directory.");
        }

        if (Directory.Exists(destinationDirectory) ||
            File.Exists(destinationDirectory))
        {
            throw new IOException(
                "The restore seed destination already exists.");
        }

        string destinationParentDirectory =
            Path.GetDirectoryName(destinationDirectory)
            ?? throw new ArgumentException(
                "The destination must have a parent directory.",
                nameof(destinationDirectoryPath));

        if (!Directory.Exists(destinationParentDirectory))
        {
            throw new DirectoryNotFoundException(
                "The restore seed destination parent directory does not exist.");
        }

        // Validate every descendant before creating any destination content.
        // The copy itself is written to a staging directory owned by the
        // caller's TemporaryTestWorkspace and published only when complete.
        ValidateDirectoryTree(
            sourceDirectory,
            readAttributes);

        string stagingDirectory =
            Path.Combine(
                destinationParentDirectory,
                $".{Path.GetFileName(destinationDirectory)}-{Guid.NewGuid():N}.staging");

        Directory.CreateDirectory(stagingDirectory);

        CopyDirectoryContents(
            sourceDirectory,
            stagingDirectory,
            readAttributes);

        // Directory.Move publishes the completed tree without merging into
        // or overwriting a destination that appeared after initial validation.
        // Any failed staging content remains under destinationWorkspace and
        // is removed by its bounded lifecycle cleanup.
        Directory.Move(
            stagingDirectory,
            destinationDirectory);
    }

    /// <summary>
    /// Validates a directory and every descendant without following
    /// filesystem reparse points.
    /// </summary>
    /// <param name="directoryPath">The directory being validated.</param>
    /// <param name="attributeReader">The filesystem-attribute reader.</param>
    private static void ValidateDirectoryTree(
        string directoryPath,
        Func<string, FileAttributes> attributeReader)
    {
        FileAttributes directoryAttributes =
            attributeReader(directoryPath);

        ValidateSupportedAttributes(
            directoryPath,
            directoryAttributes);

        if ((directoryAttributes & FileAttributes.Directory) == 0 ||
            !Directory.Exists(directoryPath))
        {
            throw new InvalidDataException(
                "A restore seed directory entry is not a regular directory.");
        }

        foreach (string entryPath in Directory.EnumerateFileSystemEntries(
                     directoryPath,
                     "*",
                     SearchOption.TopDirectoryOnly))
        {
            FileAttributes entryAttributes =
                attributeReader(entryPath);

            ValidateSupportedAttributes(
                entryPath,
                entryAttributes);

            bool isDirectory =
                (entryAttributes & FileAttributes.Directory) != 0;

            if (isDirectory)
            {
                ValidateDirectoryTree(
                    entryPath,
                    attributeReader);

                continue;
            }

            if (!File.Exists(entryPath))
            {
                throw new InvalidDataException(
                    "The restore seed contains an unsupported non-file filesystem entry.");
            }
        }
    }

    /// <summary>
    /// Copies a previously validated directory's direct files and subdirectories.
    /// Attributes are checked again immediately before each copy operation.
    /// </summary>
    /// <param name="sourceDirectory">The source directory.</param>
    /// <param name="destinationDirectory">The corresponding destination directory.</param>
    /// <param name="attributeReader">The filesystem-attribute reader.</param>
    private static void CopyDirectoryContents(
        string sourceDirectory,
        string destinationDirectory,
        Func<string, FileAttributes> attributeReader)
    {
        foreach (string entryPath in Directory.EnumerateFileSystemEntries(
                     sourceDirectory,
                     "*",
                     SearchOption.TopDirectoryOnly))
        {
            FileAttributes entryAttributes =
                attributeReader(entryPath);

            ValidateSupportedAttributes(
                entryPath,
                entryAttributes);

            string destinationEntryPath =
                Path.Combine(
                    destinationDirectory,
                    Path.GetFileName(entryPath));

            bool isDirectory =
                (entryAttributes & FileAttributes.Directory) != 0;

            if (isDirectory)
            {
                if (!Directory.Exists(entryPath))
                {
                    throw new InvalidDataException(
                        "A restore seed directory changed during copying.");
                }

                Directory.CreateDirectory(destinationEntryPath);

                CopyDirectoryContents(
                    entryPath,
                    destinationEntryPath,
                    attributeReader);

                continue;
            }

            if (!File.Exists(entryPath))
            {
                throw new InvalidDataException(
                    "A restore seed file changed during copying.");
            }

            File.Copy(
                entryPath,
                destinationEntryPath,
                overwrite: false);
        }
    }

    /// <summary>
    /// Rejects filesystem attributes that are not supported for an immutable
    /// local restore seed.
    /// </summary>
    /// <param name="entryPath">The filesystem entry being checked.</param>
    /// <param name="attributes">The observed filesystem attributes.</param>
    private static void ValidateSupportedAttributes(
        string entryPath,
        FileAttributes attributes)
    {
        FileAttributes unsupportedAttributes =
            attributes & ~SupportedAttributes;

        if (unsupportedAttributes != 0)
        {
            throw new InvalidDataException(
                $"The restore seed contains an unsupported filesystem entry or attribute at '{entryPath}': {unsupportedAttributes}.");
        }
    }

    /// <summary>
    /// Determines whether two normalized paths are equal or one is
    /// contained by the other.
    /// </summary>
    /// <param name="firstPath">The first normalized path.</param>
    /// <param name="secondPath">The second normalized path.</param>
    /// <returns>
    /// True when the paths are equal or one is an ancestor of the other.
    /// </returns>
    private static bool PathsOverlap(
        string firstPath,
        string secondPath)
    {
        return IsSameOrDescendantPath(firstPath, secondPath) ||
               IsSameOrDescendantPath(secondPath, firstPath);
    }

    /// <summary>
    /// Determines whether a candidate path is equal to or below a parent path.
    /// </summary>
    /// <param name="candidatePath">The candidate normalized path.</param>
    /// <param name="parentPath">The potential parent normalized path.</param>
    /// <returns>True when the candidate is equal to or nested under the parent.</returns>
    private static bool IsSameOrDescendantPath(
        string candidatePath,
        string parentPath)
    {
        string relativePath =
            Path.GetRelativePath(
                parentPath,
                candidatePath);

        if (string.Equals(
                relativePath,
                ".",
                PathComparison))
        {
            return true;
        }

        if (Path.IsPathRooted(relativePath) ||
            string.Equals(relativePath, "..", PathComparison))
        {
            return false;
        }

        string parentSegment =
            ".." + Path.DirectorySeparatorChar;

        string alternateParentSegment =
            ".." + Path.AltDirectorySeparatorChar;

        return !relativePath.StartsWith(
                   parentSegment,
                   PathComparison) &&
               !relativePath.StartsWith(
                   alternateParentSegment,
                   PathComparison);
    }
}
