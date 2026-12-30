using DeskVault.Tests.ProcessHosting;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Copies an immutable production-generated Infrastructure test seed into
/// a fresh, independently owned destination directory.
/// </summary>
/// <remarks>
/// The complete source directory tree is validated before destination
/// content is created. Reparse points and unsupported filesystem attributes
/// are rejected. The destination must belong to the supplied temporary
/// workspace, and an existing destination is never overwritten.
///
/// The copier does not modify the source seed. An incomplete staging
/// directory remains beneath the destination workspace so its lifecycle
/// owner can remove it through the normal workspace cleanup boundary.
/// </remarks>
internal static class InfrastructureVaultSeedDirectoryCopier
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
    /// Copies a validated immutable seed directory into a new destination
    /// owned by the supplied temporary test workspace.
    /// </summary>
    /// <param name="sourceDirectoryPath">
    /// The immutable source directory containing the seed.
    /// </param>
    /// <param name="destinationDirectoryPath">
    /// The destination directory that must not already exist.
    /// </param>
    /// <param name="destinationWorkspace">
    /// The lifecycle owner of the destination and any incomplete staging content.
    /// </param>
    /// <param name="attributeReader">
    /// Optional filesystem-attribute reader used to inject deterministic
    /// filesystem conditions during validation tests. Production test callers
    /// must omit this argument.
    /// </param>
    /// <exception cref="ArgumentException">
    /// A required path is null, empty, or whitespace.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The destination workspace is null.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">
    /// The source directory or destination parent does not exist.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The source contains a reparse point, unsupported filesystem attribute,
    /// or an entry that is not a regular file or directory.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The source and destination overlap, or the destination is outside its
    /// owning temporary workspace.
    /// </exception>
    /// <exception cref="IOException">
    /// The destination already exists or a filesystem copy/publication operation fails.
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
            NormalizeDirectoryPath(sourceDirectoryPath);

        string destinationDirectory =
            NormalizeDirectoryPath(destinationDirectoryPath);

        string destinationWorkspaceRoot =
            NormalizeDirectoryPath(destinationWorkspace.RootDirectory);

        ValidateDirectoryEntry(
            destinationWorkspaceRoot,
            readAttributes,
            "The destination workspace root");

        // The destination must be a strict descendant of its lifecycle owner.
        // This prevents callers from publishing copies outside owned cleanup.
        if (string.Equals(
                destinationDirectory,
                destinationWorkspaceRoot,
                PathComparison) ||
            !IsSameOrDescendantPath(
                destinationDirectory,
                destinationWorkspaceRoot))
        {
            throw new InvalidOperationException(
                "The immutable seed destination must be a child of its owning temporary workspace.");
        }

        if (PathsOverlap(
                sourceDirectory,
                destinationDirectory))
        {
            throw new InvalidOperationException(
                "The immutable seed source and destination directories must not overlap.");
        }

        ValidateDirectoryEntry(
            sourceDirectory,
            readAttributes,
            "The immutable seed source");

        if (EntryExists(destinationDirectory))
        {
            throw new IOException(
                "The immutable seed destination already exists.");
        }

        string destinationParentDirectory =
            Path.GetDirectoryName(destinationDirectory)
            ?? throw new ArgumentException(
                "The destination must have a parent directory.",
                nameof(destinationDirectoryPath));

        if (!Directory.Exists(destinationParentDirectory))
        {
            throw new DirectoryNotFoundException(
                "The immutable seed destination parent directory does not exist.");
        }

        if (!IsSameOrDescendantPath(
                destinationParentDirectory,
                destinationWorkspaceRoot))
        {
            throw new InvalidOperationException(
                "The immutable seed destination parent must be inside its owning temporary workspace.");
        }

        ValidateOwnedDestinationPathChain(
            destinationParentDirectory,
            destinationWorkspaceRoot,
            readAttributes);

        // Validate every source descendant before creating destination content.
        // Reparse points are rejected before their targets can be traversed.
        ValidateDirectoryTree(
            sourceDirectory,
            readAttributes);

        string stagingDirectory =
            Path.Combine(
                destinationParentDirectory,
                $".{Path.GetFileName(destinationDirectory)}-{Guid.NewGuid():N}.staging");

        if (EntryExists(stagingDirectory))
        {
            throw new IOException(
                "The generated immutable seed staging directory already exists.");
        }

        // Staging remains under the destination workspace. If copying or
        // publication fails, the workspace owner remains responsible for cleanup.
        Directory.CreateDirectory(stagingDirectory);

        CopyDirectoryContents(
            sourceDirectory,
            stagingDirectory,
            readAttributes);

        // Publish the completed copy with a same-parent move. Directory.Move
        // does not merge into or overwrite an existing destination.
        Directory.Move(
            stagingDirectory,
            destinationDirectory);
    }

    /// <summary>
    /// Normalizes a directory path to an absolute path without a trailing
    /// directory separator.
    /// </summary>
    /// <param name="directoryPath">
    /// The directory path to normalize.
    /// </param>
    /// <returns>
    /// The normalized absolute directory path.
    /// </returns>
    private static string NormalizeDirectoryPath(
        string directoryPath)
    {
        return Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(directoryPath));
    }

    /// <summary>
    /// Validates that a path identifies an existing regular directory with
    /// only supported filesystem attributes.
    /// </summary>
    /// <param name="directoryPath">
    /// The directory path being validated.
    /// </param>
    /// <param name="attributeReader">
    /// The filesystem-attribute reader.
    /// </param>
    /// <param name="description">
    /// A non-sensitive description used in the validation exception.
    /// </param>
    private static void ValidateDirectoryEntry(
        string directoryPath,
        Func<string, FileAttributes> attributeReader,
        string description)
    {
        FileAttributes attributes =
            attributeReader(directoryPath);

        ValidateSupportedAttributes(attributes);

        if ((attributes & FileAttributes.Directory) == 0 ||
            !Directory.Exists(directoryPath))
        {
            throw new InvalidDataException(
                $"{description} must be a regular directory.");
        }
    }

    /// <summary>
    /// Validates every existing directory between the destination parent
    /// and its owning workspace root.
    /// </summary>
    /// <param name="destinationParentDirectory">
    /// The directory that will contain the published copy.
    /// </param>
    /// <param name="destinationWorkspaceRoot">
    /// The normalized root of the owning workspace.
    /// </param>
    /// <param name="attributeReader">
    /// The filesystem-attribute reader.
    /// </param>
    private static void ValidateOwnedDestinationPathChain(
        string destinationParentDirectory,
        string destinationWorkspaceRoot,
        Func<string, FileAttributes> attributeReader)
    {
        string currentDirectory =
            destinationParentDirectory;

        while (true)
        {
            ValidateDirectoryEntry(
                currentDirectory,
                attributeReader,
                "The destination path component");

            if (string.Equals(
                    currentDirectory,
                    destinationWorkspaceRoot,
                    PathComparison))
            {
                return;
            }

            currentDirectory =
                Path.GetDirectoryName(currentDirectory)
                ?? throw new InvalidOperationException(
                    "The destination path does not resolve to its owning workspace root.");
        }
    }

    /// <summary>
    /// Determines whether a filesystem entry exists, including an entry
    /// that cannot be resolved by the standard File.Exists or Directory.Exists
    /// checks.
    /// </summary>
    /// <param name="path">
    /// The filesystem path to inspect.
    /// </param>
    /// <returns>
    /// True when the path identifies an existing filesystem entry.
    /// </returns>
    private static bool EntryExists(
        string path)
    {
        if (File.Exists(path) ||
            Directory.Exists(path))
        {
            return true;
        }

        try
        {
            // File.Exists and Directory.Exists return false for certain
            // inaccessible or dangling entries. GetAttributes provides
            // an additional check before a destination is treated as absent.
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

    /// <summary>
    /// Validates a directory and all of its descendants without following
    /// filesystem reparse points.
    /// </summary>
    /// <param name="directoryPath">
    /// The source directory being validated.
    /// </param>
    /// <param name="attributeReader">
    /// The filesystem-attribute reader.
    /// </param>
    private static void ValidateDirectoryTree(
        string directoryPath,
        Func<string, FileAttributes> attributeReader)
    {
        ValidateDirectoryEntry(
            directoryPath,
            attributeReader,
            "An immutable seed directory entry");

        foreach (string entryPath in Directory.EnumerateFileSystemEntries(
                     directoryPath,
                     "*",
                     SearchOption.TopDirectoryOnly))
        {
            FileAttributes entryAttributes =
                attributeReader(entryPath);

            ValidateSupportedAttributes(entryAttributes);

            bool isDirectory =
                (entryAttributes & FileAttributes.Directory) != 0;

            if (isDirectory)
            {
                ValidateDirectoryTree(
                    entryPath,
                    attributeReader);

                continue;
            }

            if (!File.Exists(entryPath) ||
                Directory.Exists(entryPath))
            {
                throw new InvalidDataException(
                    "The immutable seed contains an unsupported non-file filesystem entry.");
            }
        }
    }

    /// <summary>
    /// Copies the direct files and nested directories of a previously
    /// validated source directory.
    /// </summary>
    /// <param name="sourceDirectory">
    /// The source directory.
    /// </param>
    /// <param name="destinationDirectory">
    /// The corresponding staging directory.
    /// </param>
    /// <param name="attributeReader">
    /// The filesystem-attribute reader.
    /// </param>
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

            ValidateSupportedAttributes(entryAttributes);

            string destinationEntryPath =
                Path.Combine(
                    destinationDirectory,
                    Path.GetFileName(entryPath));

            if (EntryExists(destinationEntryPath))
            {
                throw new IOException(
                    "The immutable seed copy encountered an existing destination entry.");
            }

            bool isDirectory =
                (entryAttributes & FileAttributes.Directory) != 0;

            if (isDirectory)
            {
                if (!Directory.Exists(entryPath))
                {
                    throw new InvalidDataException(
                        "An immutable seed directory changed during copying.");
                }

                Directory.CreateDirectory(destinationEntryPath);

                CopyDirectoryContents(
                    entryPath,
                    destinationEntryPath,
                    attributeReader);

                continue;
            }

            if (!File.Exists(entryPath) ||
                Directory.Exists(entryPath))
            {
                throw new InvalidDataException(
                    "An immutable seed file changed during copying.");
            }

            // overwrite:false ensures the copier never replaces an entry
            // that appeared after the earlier destination validation.
            File.Copy(
                entryPath,
                destinationEntryPath,
                overwrite: false);
        }
    }

    /// <summary>
    /// Rejects filesystem attributes that are not supported for an immutable
    /// local seed.
    /// </summary>
    /// <param name="attributes">
    /// The observed filesystem attributes.
    /// </param>
    private static void ValidateSupportedAttributes(
        FileAttributes attributes)
    {
        FileAttributes unsupportedAttributes =
            attributes & ~SupportedAttributes;

        if (unsupportedAttributes != 0)
        {
            throw new InvalidDataException(
                $"The immutable seed contains an unsupported filesystem entry or attribute: {unsupportedAttributes}.");
        }
    }

    /// <summary>
    /// Determines whether two normalized paths are equal or one contains
    /// the other.
    /// </summary>
    /// <param name="firstPath">
    /// The first normalized path.
    /// </param>
    /// <param name="secondPath">
    /// The second normalized path.
    /// </param>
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
    /// <param name="candidatePath">
    /// The normalized candidate path.
    /// </param>
    /// <param name="parentPath">
    /// The normalized potential parent path.
    /// </param>
    /// <returns>
    /// True when the candidate is equal to or nested beneath the parent.
    /// </returns>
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
            string.Equals(
                relativePath,
                "..",
                PathComparison))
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
