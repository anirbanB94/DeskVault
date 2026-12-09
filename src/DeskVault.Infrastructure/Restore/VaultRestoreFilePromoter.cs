using DeskVault.Infrastructure.Services;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Publishes a validated candidate file to a canonical vault component
/// through a durable same-volume atomic replacement.
/// </summary>
/// <remarks>
/// The candidate source is never moved or modified.
///
/// The caller must hold exclusive whole-vault maintenance ownership and
/// must supply the deterministic temporary path belonging to the active
/// restore operation.
///
/// The temporary file is completely written, flushed and hash-verified
/// before it replaces the canonical destination.
///
/// This class does not modify the restore journal. The caller must persist
/// the corresponding promotion-started and promotion-completed phases.
/// </remarks>
public sealed partial class VaultRestoreFilePromoter
{
    private const int FileBufferSize = 81920;

    private const uint GenericRead = 0x80000000;

    private const uint FileShareRead = 0x00000001;

    private const uint OpenExisting = 3;

    private const uint FileFlagOpenReparsePoint = 0x00200000;

    private const uint MoveFileReplaceExisting = 0x00000001;

    private const uint MoveFileWriteThrough = 0x00000008;

    private const int FileAttributeTagInfo = 9;

    private const uint FileAttributeTagInformationSize =
        sizeof(uint) * 2;

    private const FileAttributes UnsupportedFileAttributes =
        FileAttributes.Directory |
        FileAttributes.ReparsePoint;

    /// <summary>
    /// Copies a candidate file into an operation-owned temporary file,
    /// verifies the copied contents and atomically publishes it to the
    /// canonical destination.
    /// </summary>
    /// <param name="candidateFilePath">
    /// The validated candidate component to publish. The source remains
    /// unchanged.
    /// </param>
    /// <param name="canonicalFilePath">
    /// The canonical destination to replace.
    /// </param>
    /// <param name="temporaryFilePath">
    /// The deterministic temporary file path owned by the restore operation.
    /// Its parent directory must already exist.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel copying and verification before publication.
    /// </param>
    /// <returns>
    /// A task representing the completed atomic publication.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A supplied path is empty, invalid, or overlaps another supplied path.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// A supplied path is null.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">
    /// A required parent directory does not exist.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// A source, temporary or destination path is not a supported regular
    /// filesystem component, or the copied content does not match its source.
    /// </exception>
    /// <exception cref="IOException">
    /// A filesystem operation or atomic publication fails.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation is requested before atomic publication.
    /// </exception>
    public static async Task PromoteFileAsync(
        string candidateFilePath,
        string canonicalFilePath,
        string temporaryFilePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            candidateFilePath);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            canonicalFilePath);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            temporaryFilePath);

        cancellationToken.ThrowIfCancellationRequested();

        string sourcePath =
            NormalizeFilePath(candidateFilePath);

        string destinationPath =
            NormalizeFilePath(canonicalFilePath);

        string temporaryPath =
            NormalizeFilePath(temporaryFilePath);

        ValidateDistinctPaths(
            sourcePath,
            destinationPath,
            temporaryPath);

        ValidateSameVolume(
            temporaryPath,
            destinationPath);

        string sourceDirectory =
            GetParentDirectory(sourcePath);

        string destinationDirectory =
            GetParentDirectory(destinationPath);

        string temporaryDirectory =
            GetParentDirectory(temporaryPath);

        // Validate all parent directories before opening any component.
        EnsurePhysicalDirectory(sourceDirectory);
        EnsurePhysicalDirectory(destinationDirectory);
        EnsurePhysicalDirectory(temporaryDirectory);

        using FileStream sourceStream =
            OpenRegularFileRead(sourcePath);

        if (sourceStream.Length <= 0)
        {
            throw new InvalidDataException(
                "The candidate component is empty and cannot be promoted.");
        }

        // Reject an unexpected destination type before starting the copy.
        EnsureDestinationCanBeReplaced(destinationPath);

        // A previous process may have terminated while writing this
        // operation-owned temporary file. Remove only a regular file.
        DeleteStaleTemporaryFile(temporaryPath);

        bool ownsTemporaryFile = false;

        byte[]? sourceHash = null;
        byte[]? temporaryHash = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Hash the source while its handle prevents concurrent writes
            // or deletion by another process.
            sourceHash =
                await SHA256.HashDataAsync(
                    sourceStream,
                    cancellationToken).ConfigureAwait(false);

            sourceStream.Position = 0;

            long sourceLength =
                sourceStream.Length;

            // CreateNew ensures this operation cannot adopt or overwrite
            // an existing filesystem entry.
            using (var temporaryStream = new FileStream(
                       temporaryPath,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       FileBufferSize,
                       FileOptions.Asynchronous |
                       FileOptions.WriteThrough))
            {
                ownsTemporaryFile = true;

                await sourceStream.CopyToAsync(
                    temporaryStream,
                    FileBufferSize,
                    cancellationToken).ConfigureAwait(false);

                await temporaryStream.FlushAsync(
                    cancellationToken).ConfigureAwait(false);

                // Flush the file contents to the storage device before
                // the atomic rename publishes the new canonical component.
                temporaryStream.Flush(
                    flushToDisk: true);

                if (temporaryStream.Length != sourceLength)
                {
                    throw new InvalidDataException(
                        "The temporary component length differs from the candidate source.");
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Read the completed temporary file through a regular-file
            // handle and independently verify the copied bytes.
            using (FileStream verificationStream =
                   OpenRegularFileRead(temporaryPath))
            {
                if (verificationStream.Length != sourceLength)
                {
                    throw new InvalidDataException(
                        "The temporary component length changed before publication.");
                }

                temporaryHash =
                    await SHA256.HashDataAsync(
                        verificationStream,
                        cancellationToken).ConfigureAwait(false);
            }

            if (!CryptographicOperations.FixedTimeEquals(
                    sourceHash,
                    temporaryHash))
            {
                throw new InvalidDataException(
                    "The temporary component does not match the candidate source.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Revalidate all publication boundaries immediately before
            // replacing the canonical component.
            EnsurePhysicalDirectory(destinationDirectory);
            EnsurePhysicalDirectory(temporaryDirectory);
            EnsureDestinationCanBeReplaced(destinationPath);

            uint moveFlags =
                MoveFileReplaceExisting |
                MoveFileWriteThrough;

            if (!MoveFileExW(
                    temporaryPath,
                    destinationPath,
                    moveFlags))
            {
                int errorCode =
                    Marshal.GetLastPInvokeError();

                throw CreatePublicationException(
                    errorCode);
            }

            // The temporary path no longer exists after successful rename.
            ownsTemporaryFile = false;
        }
        finally
        {
            if (sourceHash is not null)
            {
                CryptographicOperations.ZeroMemory(
                    sourceHash);
            }

            if (temporaryHash is not null)
            {
                CryptographicOperations.ZeroMemory(
                    temporaryHash);
            }

            // Cleanup is restricted to the exact temporary file created
            // by this operation.
            if (ownsTemporaryFile)
            {
                TryDeleteOwnedTemporaryFile(
                    temporaryPath);
            }
        }
    }

    /// <summary>
    /// Converts a file path to an absolute normalized path.
    /// </summary>
    private static string NormalizeFilePath(
        string filePath)
    {
        return Path.GetFullPath(
            filePath);
    }

    /// <summary>
    /// Ensures that source, destination and temporary paths identify
    /// three independent filesystem entries.
    /// </summary>
    private static void ValidateDistinctPaths(
        string sourcePath,
        string destinationPath,
        string temporaryPath)
    {
        var paths = new HashSet<string>(
            StringComparer.OrdinalIgnoreCase);

        if (!paths.Add(sourcePath) ||
            !paths.Add(destinationPath) ||
            !paths.Add(temporaryPath))
        {
            throw new ArgumentException(
                "Candidate, canonical and temporary file paths must be distinct.");
        }
    }

    /// <summary>
    /// Ensures the temporary file and canonical destination are on the
    /// same volume so publication can use an atomic rename.
    /// </summary>
    private static void ValidateSameVolume(
        string temporaryPath,
        string destinationPath)
    {
        string? temporaryVolume =
            Path.GetPathRoot(temporaryPath);

        string? destinationVolume =
            Path.GetPathRoot(destinationPath);

        if (string.IsNullOrWhiteSpace(temporaryVolume) ||
            string.IsNullOrWhiteSpace(destinationVolume) ||
            !string.Equals(
                temporaryVolume,
                destinationVolume,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The temporary file and canonical destination must be on the same volume.");
        }
    }

    /// <summary>
    /// Returns the containing directory of a fully qualified file path.
    /// </summary>
    private static string GetParentDirectory(
        string filePath)
    {
        return Path.GetDirectoryName(filePath) ??
               throw new InvalidDataException(
                   "A restore component path does not have a containing directory.");
    }

    /// <summary>
    /// Validates that a directory exists as a regular physical directory
    /// and is not redirected through a reparse point.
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
                "A required restore component directory does not exist.",
                exception);
        }

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore component parent is not a supported physical directory.");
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
                "A restore component parent resolves through an unsupported path alias.");
        }
    }

    /// <summary>
    /// Opens a regular file without following a final-component reparse point.
    /// The returned stream holds a read handle that prevents concurrent
    /// writes or deletion while the contents are being copied and verified.
    /// </summary>
    private static FileStream OpenRegularFileRead(
        string filePath)
    {
        string parentDirectory =
            GetParentDirectory(filePath);

        EnsurePhysicalDirectory(parentDirectory);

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

            throw CreateOpenFileException(
                errorCode);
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
                    "Unable to inspect a restore component file.",
                    new Win32Exception(errorCode));
            }

            FileAttributes attributes =
                (FileAttributes)fileInformation.FileAttributes;

            if ((attributes & UnsupportedFileAttributes) != 0)
            {
                throw new InvalidDataException(
                    "A restore component is not a supported regular file.");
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
    /// Ensures an existing destination is a regular file or that the
    /// destination does not yet exist.
    /// </summary>
    private static void EnsureDestinationCanBeReplaced(
        string destinationPath)
    {
        FileAttributes attributes;

        try
        {
            attributes =
                File.GetAttributes(destinationPath);
        }
        catch (FileNotFoundException)
        {
            return;
        }
        catch (DirectoryNotFoundException)
        {
            throw;
        }

        if ((attributes & UnsupportedFileAttributes) != 0)
        {
            throw new InvalidDataException(
                "The canonical destination is not a supported regular file.");
        }
    }

    /// <summary>
    /// Removes a stale operation-owned temporary file left by an interrupted
    /// copy. Directories and reparse points are never deleted.
    /// </summary>
    private static void DeleteStaleTemporaryFile(
        string temporaryPath)
    {
        FileAttributes attributes;

        try
        {
            attributes =
                File.GetAttributes(temporaryPath);
        }
        catch (FileNotFoundException)
        {
            return;
        }
        catch (DirectoryNotFoundException)
        {
            throw;
        }

        if ((attributes & UnsupportedFileAttributes) != 0)
        {
            throw new InvalidDataException(
                "The restore temporary path is not a supported regular file.");
        }

        File.Delete(temporaryPath);
    }

    /// <summary>
    /// Deletes the exact temporary file created by this operation when
    /// it remains a regular file. Cleanup failures do not mask the
    /// primary promotion failure.
    /// </summary>
    private static void TryDeleteOwnedTemporaryFile(
        string temporaryPath)
    {
        try
        {
            FileAttributes attributes =
                File.GetAttributes(temporaryPath);

            if ((attributes & UnsupportedFileAttributes) != 0)
            {
                return;
            }

            File.Delete(temporaryPath);
        }
        catch (FileNotFoundException)
        {
            // The temporary path was already removed or published.
        }
        catch (DirectoryNotFoundException)
        {
            // The operation directory was independently removed.
        }
        catch
        {
            // Preserve the primary promotion or cancellation failure.
        }
    }

    /// <summary>
    /// Creates a filesystem exception for a native file-open failure.
    /// </summary>
    private static IOException CreateOpenFileException(
        int errorCode)
    {
        var nativeException =
            new Win32Exception(errorCode);

        return new IOException(
            "Unable to open a regular restore component file.",
            nativeException);
    }

    /// <summary>
    /// Creates a filesystem exception for an atomic publication failure.
    /// </summary>
    private static IOException CreatePublicationException(
        int errorCode)
    {
        var nativeException =
            new Win32Exception(errorCode);

        return new IOException(
            "Unable to atomically publish the restore component.",
            nativeException);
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
