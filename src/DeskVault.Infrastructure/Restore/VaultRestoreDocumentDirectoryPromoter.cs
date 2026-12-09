using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Prepares and moves document directories for a journaled vault restore.
/// </summary>
/// <remarks>
/// Candidate documents are copied rather than moved, preserving the validated
/// candidate for restart recovery and rollback.
///
/// Directory moves are performed only between physical directories on the
/// same volume. Existing destinations are never overwritten.
///
/// This class does not persist journal transitions. The caller must persist
/// the appropriate journal phase before and after every authority-changing
/// directory move while holding exclusive whole-vault maintenance ownership.
/// </remarks>
public static partial class VaultRestoreDocumentDirectoryPromoter
{
    private const int FileBufferSize = 81920;

    private const uint GenericRead = 0x80000000;

    private const uint FileShareRead = 0x00000001;

    private const uint OpenExisting = 3;

    private const uint FileFlagOpenReparsePoint = 0x00200000;

    private const uint MoveFileWriteThrough = 0x00000008;

    private const int FileAttributeTagInfo = 9;

    private const uint FileAttributeTagInformationSize =
        sizeof(uint) * 2;

    private const FileAttributes UnsupportedFileAttributes =
        FileAttributes.Directory |
        FileAttributes.ReparsePoint;

    /// <summary>
    /// Copies a candidate document directory without changing its filenames.
    /// </summary>
    public static Task CopyCandidateDirectoryAsync(
        string candidateDocumentsDirectory,
        string incomingDocumentsDirectory,
        CancellationToken cancellationToken = default)
    {
        return CopyCandidateDirectoryCoreAsync(
            candidateDocumentsDirectory,
            incomingDocumentsDirectory,
            destinationFileNameMappings: null,
            cancellationToken);
    }

    /// <summary>
    /// Copies a validated backup candidate into the canonical document naming
    /// convention while preserving the candidate's original files.
    /// </summary>
    public static Task CopyCandidateDirectoryToCanonicalAsync(
        string candidateDocumentsDirectory,
        string incomingDocumentsDirectory,
        VaultBackupManifest manifest,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        Dictionary<string, string> mappings =
            CreateCanonicalFileNameMappings(manifest);

        return CopyCandidateDirectoryCoreAsync(
            candidateDocumentsDirectory,
            incomingDocumentsDirectory,
            mappings,
            cancellationToken);
    }

    /// <summary>
    /// Copies a fully validated candidate document directory to a new
    /// operation-owned incoming directory.
    /// </summary>
    /// <param name="candidateDocumentsDirectory">
    /// The validated candidate's encrypted document-artifact directory.
    /// </param>
    /// <param name="incomingDocumentsDirectory">
    /// The new operation-owned directory to create.
    /// </param>
    /// <param name="destinationFileNameMappings">
    /// Optional mappings from candidate filenames to destination filenames.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel copying and verification.
    /// </param>
    /// <returns>
    /// A task representing the completed and verified directory copy.
    /// </returns>
    private static async Task CopyCandidateDirectoryCoreAsync(
        string candidateDocumentsDirectory,
        string incomingDocumentsDirectory,
        IReadOnlyDictionary<string, string>? destinationFileNameMappings,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            candidateDocumentsDirectory);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            incomingDocumentsDirectory);

        cancellationToken.ThrowIfCancellationRequested();

        string sourceDirectory =
            NormalizeDirectoryPath(
                candidateDocumentsDirectory);

        string destinationDirectory =
            NormalizeDirectoryPath(
                incomingDocumentsDirectory);

        ValidateNonOverlappingDirectories(
            sourceDirectory,
            destinationDirectory);

        string destinationParent =
            GetParentDirectory(
                destinationDirectory);

        EnsurePhysicalDirectory(
            sourceDirectory);

        EnsurePhysicalDirectory(
            destinationParent);

        EnsureDirectoryDoesNotExist(
            destinationDirectory);

        var ownedFiles = new List<string>();

        var ownedDirectories = new List<string>();

        try
        {
            // The destination root must be created exclusively by this
            // operation. CreateDirectoryW fails if another entry already
            // occupies the destination path.
            CreateOwnedDirectory(
                destinationDirectory,
                ownedDirectories);

            await CopyDirectoryContentsAsync(
                sourceDirectory,
                destinationDirectory,
                ownedFiles,
                ownedDirectories,
                destinationFileNameMappings,
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            // Independently inspect the completed tree after the copy.
            // This catches an unexpected entry or redirection introduced
            // before the incoming directory is handed to promotion.
            ValidateCopiedDirectoryTree(
                destinationDirectory);
        }
        catch
        {
            CleanupOwnedTree(
                ownedFiles,
                ownedDirectories);

            throw;
        }
    }

    /// <summary>
    /// Moves a physical directory to a new path using a same-volume
    /// write-through rename without replacing an existing destination.
    /// </summary>
    /// <param name="sourceDirectory">
    /// The existing physical directory to move.
    /// </param>
    /// <param name="destinationDirectory">
    /// The destination path, which must not already exist.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The paths are invalid, identical or nested within one another.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">
    /// The source or destination parent directory does not exist.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// A path is not a supported physical directory or the paths reside
    /// on different volumes.
    /// </exception>
    /// <exception cref="IOException">
    /// The destination exists or the directory rename fails.
    /// </exception>
    public static void MoveDirectory(
        string sourceDirectory,
        string destinationDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            sourceDirectory);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            destinationDirectory);

        string normalizedSource =
            NormalizeDirectoryPath(
                sourceDirectory);

        string normalizedDestination =
            NormalizeDirectoryPath(
                destinationDirectory);

        ValidateNonOverlappingDirectories(
            normalizedSource,
            normalizedDestination);

        string sourceParent =
            GetParentDirectory(
                normalizedSource);

        string destinationParent =
            GetParentDirectory(
                normalizedDestination);

        EnsurePhysicalDirectory(
            sourceParent);

        EnsurePhysicalDirectory(
            destinationParent);

        EnsurePhysicalDirectory(
            normalizedSource);

        EnsureDirectoryDoesNotExist(
            normalizedDestination);

        ValidateSameVolume(
            normalizedSource,
            normalizedDestination);

        // No replace flag is supplied. If the destination appears after
        // validation, Windows refuses the rename rather than replacing it.
        if (!MoveFileExW(
                normalizedSource,
                normalizedDestination,
                MoveFileWriteThrough))
        {
            int errorCode =
                Marshal.GetLastPInvokeError();

            throw new IOException(
                "Unable to move the restore document directory.",
                new Win32Exception(errorCode));
        }

        // Verify the resulting directory path after publication.
        EnsurePhysicalDirectory(
            normalizedDestination);
    }

    /// <summary>
    /// Creates a mapping from backup candidate filenames to canonical
    /// document-artifact filenames.
    /// </summary>
    private static Dictionary<string, string> CreateCanonicalFileNameMappings(
            VaultBackupManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        if (manifest.Components is null)
        {
            throw new InvalidDataException(
                "A restore manifest has no component inventory.");
        }

        var mappings =
            new Dictionary<string, string>(
                StringComparer.OrdinalIgnoreCase);

        var destinationNames =
            new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

        foreach (VaultBackupComponentDescriptor? component
                 in manifest.Components)
        {
            if (component is null)
            {
                throw new InvalidDataException(
                    "A restore manifest contains a null component.");
            }

            if (component.Kind != VaultBackupComponentKind.DocumentArtifact)
            {
                continue;
            }

            if (component.DocumentId is not Guid documentId ||
                documentId == Guid.Empty ||
                component.SizeBytes <= 0 ||
                component.Sha256 is null ||
                component.Sha256.Length != 64 ||
                !component.Sha256.All(Uri.IsHexDigit))
            {
                throw new InvalidDataException(
                    "A document artifact descriptor is invalid.");
            }

            string expectedRelativePath =
                VaultBackupComponentPaths.GetDocumentArtifactPath(
                    documentId);

            if (!string.Equals(
                    component.RelativePath,
                    expectedRelativePath,
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "A document artifact descriptor does not use its canonical backup path.");
            }

            string candidateFileName =
                $"{documentId:N}.dvault";

            string canonicalFileName =
                $"{documentId:D}.dvault";

            if (!mappings.TryAdd(
                    candidateFileName,
                    canonicalFileName) ||
                !destinationNames.Add(canonicalFileName))
            {
                throw new InvalidDataException(
                    "A restore manifest contains duplicate document identities.");
            }
        }

        return mappings;
    }

    /// <summary>
    /// Recursively copies regular files and physical subdirectories from
    /// the source tree to the operation-owned destination tree.
    /// When a filename mapping is supplied, the source must be a flat
    /// document-artifact directory whose files all appear in that mapping.
    /// </summary>
    private static async Task CopyDirectoryContentsAsync(
        string sourceDirectory,
        string destinationDirectory,
        List<string> ownedFiles,
        List<string> ownedDirectories,
        IReadOnlyDictionary<string, string>? destinationFileNameMappings,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        EnsurePhysicalDirectory(
            sourceDirectory);

        var copiedMappedFileNames =
            destinationFileNameMappings is null
                ? null
                : new HashSet<string>(
                    StringComparer.OrdinalIgnoreCase);

        IEnumerable<string> entries =
            Directory.EnumerateFileSystemEntries(
                    sourceDirectory)
                .OrderBy(
                    Path.GetFileName,
                    StringComparer.OrdinalIgnoreCase);

        foreach (string sourceEntry in entries)
        {
            cancellationToken.ThrowIfCancellationRequested();

            FileAttributes attributes =
                File.GetAttributes(sourceEntry);

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The candidate document tree contains an unsupported reparse point.");
            }

            string entryName =
                Path.GetFileName(sourceEntry)
                ?? throw new InvalidDataException(
                    "The candidate document tree contains an invalid entry name.");

            if (string.IsNullOrWhiteSpace(entryName))
            {
                throw new InvalidDataException(
                    "The candidate document tree contains an invalid entry name.");
            }

            string destinationEntryName =
                entryName;

            if (destinationFileNameMappings is not null)
            {
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    throw new InvalidDataException(
                        "A candidate document-artifact directory contains an unexpected subdirectory.");
                }

                if (!destinationFileNameMappings.TryGetValue(
                        entryName,
                        out string? mappedDestinationEntryName) ||
                    string.IsNullOrWhiteSpace(mappedDestinationEntryName))
                {
                    throw new InvalidDataException(
                        "A candidate document-artifact directory contains an unexpected file.");
                }

                destinationEntryName =
                    mappedDestinationEntryName;

                if (!string.Equals(
                        Path.GetFileName(destinationEntryName),
                        destinationEntryName,
                        StringComparison.Ordinal) ||
                    Path.IsPathRooted(destinationEntryName) ||
                    !copiedMappedFileNames!.Add(entryName))
                {
                    throw new InvalidDataException(
                        "A canonical document-artifact filename mapping is invalid.");
                }
            }

            string destinationEntry =
                Path.Combine(
                    destinationDirectory,
                    destinationEntryName);

            if ((attributes & FileAttributes.Directory) != 0)
            {
                EnsurePhysicalDirectory(
                    sourceEntry);

                CreateOwnedDirectory(
                    destinationEntry,
                    ownedDirectories);

                await CopyDirectoryContentsAsync(
                    sourceEntry,
                    destinationEntry,
                    ownedFiles,
                    ownedDirectories,
                    destinationFileNameMappings: null,
                    cancellationToken).ConfigureAwait(false);

                continue;
            }

            await CopyRegularFileAsync(
                sourceEntry,
                destinationEntry,
                ownedFiles,
                cancellationToken).ConfigureAwait(false);
        }

        if (destinationFileNameMappings is not null &&
            !copiedMappedFileNames!.SetEquals(
                destinationFileNameMappings.Keys))
        {
            throw new InvalidDataException(
                "The candidate document-artifact inventory is incomplete.");
        }
    }

    /// <summary>
    /// Copies a regular file, flushes it, and verifies its SHA-256 digest
    /// against the source before accepting the copied file.
    /// </summary>
    private static async Task CopyRegularFileAsync(
        string sourcePath,
        string destinationPath,
        List<string> ownedFiles,
        CancellationToken cancellationToken)
    {
        using FileStream sourceStream =
            OpenRegularFileRead(
                sourcePath);

        long sourceLength =
            sourceStream.Length;

        byte[]? sourceHash = null;
        byte[]? destinationHash = null;

        bool ownsDestination = false;

        try
        {
            sourceHash =
                await SHA256.HashDataAsync(
                    sourceStream,
                    cancellationToken).ConfigureAwait(false);

            sourceStream.Position = 0;

            using (var destinationStream = new FileStream(
                       destinationPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       FileBufferSize,
                       FileOptions.Asynchronous |
                       FileOptions.WriteThrough))
            {
                // Establish ownership immediately after CreateNew succeeds.
                ownsDestination = true;
                ownedFiles.Add(destinationPath);

                await sourceStream.CopyToAsync(
                    destinationStream,
                    FileBufferSize,
                    cancellationToken).ConfigureAwait(false);

                await destinationStream.FlushAsync(
                    cancellationToken).ConfigureAwait(false);

                destinationStream.Flush(
                    flushToDisk: true);

                if (destinationStream.Length != sourceLength)
                {
                    throw new InvalidDataException(
                        "A copied document artifact has an unexpected length.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            using FileStream verificationStream =
                OpenRegularFileRead(
                    destinationPath);

            if (verificationStream.Length != sourceLength)
            {
                throw new InvalidDataException(
                    "A copied document artifact changed before verification.");
            }

            destinationHash =
                await SHA256.HashDataAsync(
                    verificationStream,
                    cancellationToken).ConfigureAwait(false);

            if (!CryptographicOperations.FixedTimeEquals(
                    sourceHash,
                    destinationHash))
            {
                throw new InvalidDataException(
                    "A copied document artifact does not match its candidate source.");
            }

            ownsDestination = false;
        }
        finally
        {
            if (sourceHash is not null)
            {
                CryptographicOperations.ZeroMemory(
                    sourceHash);
            }

            if (destinationHash is not null)
            {
                CryptographicOperations.ZeroMemory(
                    destinationHash);
            }

            if (ownsDestination)
            {
                TryDeleteOwnedFile(
                    destinationPath);

                ownedFiles.Remove(
                    destinationPath);
            }
        }
    }

    /// <summary>
    /// Revalidates the completed destination tree, rejecting reparse points
    /// and unsupported filesystem entries.
    /// </summary>
    private static void ValidateCopiedDirectoryTree(
        string directoryPath)
    {
        EnsurePhysicalDirectory(
            directoryPath);

        foreach (string entry in Directory.EnumerateFileSystemEntries(
                     directoryPath))
        {
            FileAttributes attributes =
                File.GetAttributes(entry);

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The incoming document tree contains an unsupported reparse point.");
            }

            if ((attributes & FileAttributes.Directory) != 0)
            {
                ValidateCopiedDirectoryTree(
                    entry);
            }
            else
            {
                using FileStream ignored =
                    OpenRegularFileRead(entry);
            }
        }
    }

    /// <summary>
    /// Creates a new physical directory and records ownership for safe cleanup.
    /// </summary>
    private static void CreateOwnedDirectory(
        string directoryPath,
        List<string> ownedDirectories)
    {
        if (!CreateDirectoryW(
                directoryPath,
                nint.Zero))
        {
            int errorCode =
                Marshal.GetLastPInvokeError();

            throw new IOException(
                "Unable to create the operation-owned incoming document directory.",
                new Win32Exception(errorCode));
        }

        ownedDirectories.Add(
            directoryPath);

        EnsurePhysicalDirectory(
            directoryPath);
    }

    /// <summary>
    /// Validates that a directory exists, is physical and is not redirected
    /// through a reparse point.
    /// </summary>
    private static void EnsurePhysicalDirectory(
        string directoryPath)
    {
        FileAttributes attributes;

        try
        {
            attributes =
                File.GetAttributes(directoryPath);
        }
        catch (FileNotFoundException exception)
        {
            throw new DirectoryNotFoundException(
                "A required restore document directory does not exist.",
                exception);
        }

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore document path is not a supported physical directory.");
        }

        string expectedPath =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(directoryPath));

        string physicalPath =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                expectedPath);

        if (!string.Equals(
                expectedPath,
                physicalPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A restore document directory resolves through an unsupported path alias.");
        }
    }

    /// <summary>
    /// Rejects a destination directory if any filesystem entry already
    /// occupies the path.
    /// </summary>
    private static void EnsureDirectoryDoesNotExist(
        string directoryPath)
    {
        try
        {
            _ = File.GetAttributes(directoryPath);

            throw new IOException(
                "The restore document directory destination already exists.");
        }
        catch (FileNotFoundException)
        {
            // The destination is absent.
        }
        catch (DirectoryNotFoundException)
        {
            // The destination is absent. Its parent is validated separately.
        }
    }

    /// <summary>
    /// Validates that two directory paths are distinct and neither contains
    /// the other.
    /// </summary>
    private static void ValidateNonOverlappingDirectories(
        string firstPath,
        string secondPath)
    {
        if (IsSameOrDescendant(firstPath, secondPath) ||
            IsSameOrDescendant(secondPath, firstPath))
        {
            throw new ArgumentException(
                "Restore document source and destination directories must be distinct and non-overlapping.");
        }
    }

    /// <summary>
    /// Determines whether a candidate path equals or is nested beneath
    /// the specified parent directory.
    /// </summary>
    private static bool IsSameOrDescendant(
        string candidatePath,
        string parentDirectory)
    {
        string relativePath =
            Path.GetRelativePath(
                parentDirectory,
                candidatePath);

        return string.Equals(
                   relativePath,
                   ".",
                   StringComparison.Ordinal) ||
               (!Path.IsPathRooted(relativePath) &&
                !string.Equals(
                    relativePath,
                    "..",
                    StringComparison.Ordinal) &&
                !relativePath.StartsWith(
                    $"..{Path.DirectorySeparatorChar}",
                    StringComparison.Ordinal) &&
                !relativePath.StartsWith(
                    $"..{Path.AltDirectorySeparatorChar}",
                    StringComparison.Ordinal));
    }

    /// <summary>
    /// Ensures source and destination paths are on the same volume.
    /// </summary>
    private static void ValidateSameVolume(
        string sourcePath,
        string destinationPath)
    {
        string? sourceVolume =
            Path.GetPathRoot(sourcePath);

        string? destinationVolume =
            Path.GetPathRoot(destinationPath);

        if (string.IsNullOrWhiteSpace(sourceVolume) ||
            string.IsNullOrWhiteSpace(destinationVolume) ||
            !string.Equals(
                sourceVolume,
                destinationVolume,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "Restore document directories must be moved within the same volume.");
        }
    }

    /// <summary>
    /// Normalizes a directory path to an absolute path without a trailing
    /// directory separator.
    /// </summary>
    private static string NormalizeDirectoryPath(
        string directoryPath)
    {
        return Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(directoryPath));
    }

    /// <summary>
    /// Gets the parent directory of a fully qualified directory path.
    /// </summary>
    private static string GetParentDirectory(
        string directoryPath)
    {
        return Path.GetDirectoryName(directoryPath) ??
               throw new InvalidDataException(
                   "A restore document directory has no parent directory.");
    }

    /// <summary>
    /// Opens a regular file without following a final-component reparse point.
    /// The returned handle denies concurrent writes and deletion.
    /// </summary>
    private static FileStream OpenRegularFileRead(
        string filePath)
    {
        string parentDirectory =
            GetParentDirectory(
                filePath);

        EnsurePhysicalDirectory(
            parentDirectory);

        SafeFileHandle handle =
            CreateFileW(
                filePath,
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

            throw new IOException(
                "Unable to open a regular candidate document artifact.",
                new Win32Exception(errorCode));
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

                throw new IOException(
                    "Unable to inspect a candidate document artifact.",
                    new Win32Exception(errorCode));
            }

            FileAttributes attributes =
                (FileAttributes)fileInformation.FileAttributes;

            if ((attributes & UnsupportedFileAttributes) != 0)
            {
                throw new InvalidDataException(
                    "A candidate document artifact is not a supported regular file.");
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
    /// Removes operation-owned files and directories without recursively
    /// deleting an unverified filesystem tree.
    /// </summary>
    private static void CleanupOwnedTree(
        List<string> ownedFiles,
        List<string> ownedDirectories)
    {
        foreach (string filePath in ownedFiles.AsEnumerable().Reverse())
        {
            TryDeleteOwnedFile(
                filePath);
        }

        foreach (string directoryPath in ownedDirectories.AsEnumerable().Reverse())
        {
            TryDeleteOwnedDirectory(
                directoryPath);
        }
    }

    /// <summary>
    /// Deletes an owned regular file without following a reparse point.
    /// </summary>
    private static void TryDeleteOwnedFile(
        string filePath)
    {
        try
        {
            FileAttributes attributes =
                File.GetAttributes(filePath);

            if ((attributes & UnsupportedFileAttributes) != 0)
            {
                return;
            }

            File.Delete(filePath);
        }
        catch (FileNotFoundException)
        {
            // The file has already been removed.
        }
        catch (DirectoryNotFoundException)
        {
            // The containing directory has already been removed.
        }
        catch
        {
            // Cleanup must not mask the primary operation failure.
        }
    }

    /// <summary>
    /// Deletes an owned empty physical directory without recursive deletion.
    /// </summary>
    private static void TryDeleteOwnedDirectory(
        string directoryPath)
    {
        try
        {
            EnsurePhysicalDirectory(
                directoryPath);

            Directory.Delete(
                directoryPath,
                recursive: false);
        }
        catch
        {
            // Leave unexpected or non-empty directories intact.
        }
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
        EntryPoint = "CreateDirectoryW",
        StringMarshalling = StringMarshalling.Utf16,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateDirectoryW(
        string directoryPath,
        nint securityAttributes);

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
        public uint FileAttributes;

        public uint ReparseTag;
    }
}
