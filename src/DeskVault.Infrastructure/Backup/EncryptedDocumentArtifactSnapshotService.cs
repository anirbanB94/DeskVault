using DeskVault.Application.Documents.Exceptions;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Captures the canonical encrypted document artifacts represented by
/// a completed encrypted database snapshot.
/// </summary>
/// <remarks>
/// The supplied database-snapshot descriptors are authoritative. The service does
/// not enumerate the document directory, inspect persisted StoredFilePath
/// values, or include unrelated files.
///
/// Each artifact is protected by the existing document-scoped lease
/// from source validation through copying, encrypted-byte verification,
/// decrypted-content verification, and destination verification.
///
/// Artifacts are processed in deterministic document-ID order.
///
/// Only encrypted bytes are copied to the backup destination. Decrypted
/// content is streamed into a hash-only stream and is not persisted as
/// plaintext by this service.
/// </remarks>
public sealed partial class EncryptedDocumentArtifactSnapshotService
{
    private const int DocumentHeaderSize = sizeof(uint) * 2;

    private const uint DocumentFileMagic = 0x44564C54;
    private const uint LegacyDocumentFormatVersion = 2;
    private const uint DocumentFormatVersion = 3;

    private const int FileCopyBufferSize = 81920;

    private const uint GenericRead = 0x80000000;
    private const uint FileShareRead = 0x00000001;
    private const uint OpenExisting = 3;

    private const uint FileFlagOverlapped = 0x40000000;
    private const uint FileFlagSequentialScan = 0x08000000;
    private const uint FileFlagOpenReparsePoint = 0x00200000;

    private const int FileAttributeTagInfo = 9;
    private const uint FileAttributeTagInformationSize =
        sizeof(uint) * 2;

    private const uint FileAttributeDirectory = 0x00000010;
    private const uint FileAttributeReparsePoint = 0x00000400;

    private const int ErrorFileNotFound = 2;
    private const int ErrorPathNotFound = 3;
    private const int ErrorAccessDenied = 5;

    private readonly DocumentArtifactPathResolver _artifactPathResolver;
    private readonly CanonicalVaultDirectoryResolver _vaultDirectoryResolver;
    private readonly IDocumentArtifactCoordinator _artifactCoordinator;
    private readonly DocumentEncryptionService _documentEncryptionService;
    private readonly ILogger<EncryptedDocumentArtifactSnapshotService> _logger;

    /// <summary>
    /// Initializes the encrypted document-artifact snapshot service.
    /// </summary>
    /// <param name="artifactPathResolver">
    /// Resolves canonical document-owned artifact paths.
    /// </param>
    /// <param name="vaultDirectoryResolver">
    /// Resolves the physical identity of the configured vault directory.
    /// </param>
    /// <param name="artifactCoordinator">
    /// Acquires the existing per-document artifact lifecycle lease.
    /// </param>
    /// <param name="documentEncryptionService">
    /// Authenticates and decrypts canonical encrypted document content.
    /// </param>
    /// <param name="logger">
    /// Records safe diagnostics when progress observers fail.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a required dependency is null.
    /// </exception>
    public EncryptedDocumentArtifactSnapshotService(
        DocumentArtifactPathResolver artifactPathResolver,
        CanonicalVaultDirectoryResolver vaultDirectoryResolver,
        IDocumentArtifactCoordinator artifactCoordinator,
        DocumentEncryptionService documentEncryptionService,
        ILogger<EncryptedDocumentArtifactSnapshotService> logger)
    {
        ArgumentNullException.ThrowIfNull(artifactPathResolver);
        ArgumentNullException.ThrowIfNull(vaultDirectoryResolver);
        ArgumentNullException.ThrowIfNull(artifactCoordinator);
        ArgumentNullException.ThrowIfNull(documentEncryptionService);
        ArgumentNullException.ThrowIfNull(logger);

        _artifactPathResolver = artifactPathResolver;
        _vaultDirectoryResolver = vaultDirectoryResolver;
        _artifactCoordinator = artifactCoordinator;
        _documentEncryptionService = documentEncryptionService;
        _logger = logger;
    }

    /// <summary>
    /// Captures and authenticates the canonical encrypted artifacts
    /// for the supplied database-snapshot document descriptors.
    /// </summary>
    /// <param name="documentSnapshots">
    /// The document identities and persisted content digests read from
    /// the completed database snapshot.
    /// </param>
    /// <param name="destinationDocumentsDirectory">
    /// An existing, empty or otherwise non-conflicting destination
    /// directory for the captured encrypted document artifacts.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving verified document-capture counts.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel lease acquisition and artifact copying.
    /// </param>
    /// <returns>
    /// The captured document component metadata in deterministic order.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the supplied inventory contains an invalid or duplicate
    /// document identity, an invalid content digest, or an invalid destination.
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// Thrown when an artifact represented by the database snapshot
    /// is missing.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when an artifact is not a supported encrypted document,
    /// changes while being copied, fails cryptographic authentication,
    /// or does not match its database-snapshot content digest.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// Thrown when encrypted document authentication fails.
    /// </exception>
    /// <exception cref="IOException">
    /// Thrown when a source or destination filesystem operation fails.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents complete artifact capture.
    /// </exception>
    public async Task<IReadOnlyList<EncryptedDocumentArtifactSnapshot>> CaptureAsync(
        IReadOnlyCollection<EncryptedSqliteDocumentSnapshot> documentSnapshots,
        string destinationDocumentsDirectory,
        IProgress<VaultBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(documentSnapshots);

        ArgumentException.ThrowIfNullOrWhiteSpace(
            destinationDocumentsDirectory);

        cancellationToken.ThrowIfCancellationRequested();

        EncryptedSqliteDocumentSnapshot[] orderedDocumentSnapshots =
            ValidateAndOrderDocumentSnapshots(
                documentSnapshots);

        string canonicalDestinationDirectory =
            ResolveDestinationDirectory(
                destinationDocumentsDirectory);

        if (orderedDocumentSnapshots.Length == 0)
        {
            VaultOperationProgressReporter.ReportSafely(
                progress,
                new VaultBackupProgress(
                    VaultBackupProgressStage.CapturingDocuments,
                    canCancel: true,
                    completedDocuments: 0,
                    totalDocuments: 0),
                _logger,
                operationName: "Vault backup",
                stageName: "document-artifact.capture");

            return [];
        }

        string canonicalSourceDocumentsDirectory =
            ResolveSourceDocumentsDirectory(
                orderedDocumentSnapshots[0].DocumentId);

        var capturedArtifacts =
            new List<EncryptedDocumentArtifactSnapshot>(
                orderedDocumentSnapshots.Length);

        VaultOperationProgressReporter.ReportSafely(
            progress,
            new VaultBackupProgress(
                VaultBackupProgressStage.CapturingDocuments,
                canCancel: true,
                completedDocuments: 0,
                totalDocuments: orderedDocumentSnapshots.Length),
            _logger,
            operationName: "Vault backup",
            stageName: "document-artifact.capture");

        var createdDestinationFiles =
            new List<string>(
                orderedDocumentSnapshots.Length);

        try
        {
            foreach (EncryptedSqliteDocumentSnapshot documentSnapshot
                     in orderedDocumentSnapshots)
            {
                cancellationToken.ThrowIfCancellationRequested();

                Guid documentId =
                    documentSnapshot.DocumentId;

                // The lease remains held until copying, source-stability
                // checks, encrypted-byte verification and plaintext-content
                // verification have all completed.
                await using IAsyncDisposable lease =
                    await _artifactCoordinator.AcquireAsync(
                        documentId,
                        cancellationToken).ConfigureAwait(false);

                string sourcePath =
                    ResolveCanonicalSourcePath(
                        documentId,
                        canonicalSourceDocumentsDirectory);

                string destinationPath =
                    Path.Combine(
                        canonicalDestinationDirectory,
                        $"{documentId:N}.dvault");

                EncryptedDocumentArtifactSnapshot artifact =
                    await CopyAndVerifyArtifactAsync(
                        documentId,
                        sourcePath,
                        destinationPath,
                        documentSnapshot.Sha256Hash,
                        createdDestinationFiles,
                        cancellationToken).ConfigureAwait(false);

                capturedArtifacts.Add(artifact);

                // The artifact is counted only after encrypted-byte and decrypted-content
                // verification have both completed successfully.
                VaultOperationProgressReporter.ReportSafely(
                    progress,
                    new VaultBackupProgress(
                        VaultBackupProgressStage.CapturingDocuments,
                        canCancel: true,
                        completedDocuments: capturedArtifacts.Count,
                        totalDocuments: orderedDocumentSnapshots.Length),
                    _logger,
                    operationName: "Vault backup",
                    stageName: "document-artifact.capture");
            }

            return capturedArtifacts.AsReadOnly();
        }
        catch
        {
            // Remove only files successfully created by this invocation.
            // Existing destination files and unrelated staging content
            // are never included in this cleanup list.
            DeleteCreatedDestinationFiles(
                createdDestinationFiles);

            throw;
        }
    }

    /// <summary>
    /// Validates the supplied document-snapshot descriptors and orders
    /// them deterministically using their document identities.
    /// </summary>
    private static EncryptedSqliteDocumentSnapshot[]
        ValidateAndOrderDocumentSnapshots(
            IReadOnlyCollection<EncryptedSqliteDocumentSnapshot> documentSnapshots)
    {
        EncryptedSqliteDocumentSnapshot[] materializedSnapshots =
            [.. documentSnapshots];

        HashSet<Guid> documentIds = [];

        foreach (EncryptedSqliteDocumentSnapshot? documentSnapshot
                 in materializedSnapshots)
        {
            if (documentSnapshot is null)
            {
                throw new ArgumentException(
                    "The document snapshot inventory contains a null entry.",
                    nameof(documentSnapshots));
            }

            if (documentSnapshot.DocumentId == Guid.Empty)
            {
                throw new ArgumentException(
                    "The document snapshot inventory contains an empty identity.",
                    nameof(documentSnapshots));
            }

            if (!documentIds.Add(documentSnapshot.DocumentId))
            {
                throw new ArgumentException(
                    "The document snapshot inventory contains duplicate identities.",
                    nameof(documentSnapshots));
            }

            if (documentSnapshot.Sha256Hash is null ||
                documentSnapshot.Sha256Hash.Length != 64 ||
                !documentSnapshot.Sha256Hash.All(Uri.IsHexDigit))
            {
                throw new ArgumentException(
                    "The document snapshot inventory contains an invalid content digest.",
                    nameof(documentSnapshots));
            }
        }

        return [.. materializedSnapshots
            .OrderBy(
                documentSnapshot => documentSnapshot.DocumentId.ToString("N"),
                StringComparer.Ordinal)];
    }

    /// <summary>
    /// Resolves and validates the existing destination directory,
    /// rejecting a directory redirected through a reparse point.
    /// </summary>
    private static string ResolveDestinationDirectory(
        string destinationDocumentsDirectory)
    {
        string fullDestinationDirectory =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(
                    destinationDocumentsDirectory));

        FileAttributes attributes =
            File.GetAttributes(
                fullDestinationDirectory);

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new IOException(
                "The backup document destination is not a supported regular directory.");
        }

        string resolvedDestinationDirectory =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                fullDestinationDirectory);

        if (!string.Equals(
                fullDestinationDirectory,
                resolvedDestinationDirectory,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new IOException(
                "The backup document destination resolves to an unexpected physical directory.");
        }

        return resolvedDestinationDirectory;
    }

    /// <summary>
    /// Resolves the canonical physical Documents directory and verifies
    /// that the configured artifact path resolver points to that directory.
    /// </summary>
    private string ResolveSourceDocumentsDirectory(
        Guid documentId)
    {
        string configuredArtifactPath =
            Path.GetFullPath(
                _artifactPathResolver.GetPath(
                    documentId));

        string? configuredDocumentsDirectory =
            Path.GetDirectoryName(
                configuredArtifactPath);

        if (string.IsNullOrWhiteSpace(
                configuredDocumentsDirectory))
        {
            throw new InvalidDataException(
                "The canonical document directory could not be resolved.");
        }

        configuredDocumentsDirectory =
            Path.TrimEndingDirectorySeparator(
                configuredDocumentsDirectory);

        FileAttributes directoryAttributes =
            File.GetAttributes(
                configuredDocumentsDirectory);

        if ((directoryAttributes & FileAttributes.Directory) == 0 ||
            (directoryAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The configured document directory is not a supported regular directory.");
        }

        string canonicalVaultRoot =
            _vaultDirectoryResolver.Resolve();

        string expectedCanonicalDocumentsDirectory =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(
                    Path.Combine(
                        canonicalVaultRoot,
                        "Documents")));

        string resolvedDocumentsDirectory =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                configuredDocumentsDirectory);

        if (!string.Equals(
                expectedCanonicalDocumentsDirectory,
                resolvedDocumentsDirectory,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The configured document directory does not resolve to the canonical vault Documents directory.");
        }

        return resolvedDocumentsDirectory;
    }

    /// <summary>
    /// Resolves the canonical artifact path for one document without
    /// consulting persisted physical path metadata.
    /// </summary>
    private string ResolveCanonicalSourcePath(
        Guid documentId,
        string canonicalSourceDocumentsDirectory)
    {
        string configuredArtifactPath =
            Path.GetFullPath(
                _artifactPathResolver.GetPath(
                    documentId));

        string expectedFileName =
            $"{documentId:D}.dvault";

        if (!string.Equals(
                Path.GetFileName(configuredArtifactPath),
                expectedFileName,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The document artifact path resolver returned an unexpected canonical file name.");
        }

        return Path.Combine(
            canonicalSourceDocumentsDirectory,
            expectedFileName);
    }

    /// <summary>
    /// Copies one encrypted artifact while its document-scoped lease
    /// is held, then verifies source stability, encrypted bytes and
    /// authenticated plaintext content.
    /// </summary>
    private async Task<EncryptedDocumentArtifactSnapshot>
        CopyAndVerifyArtifactAsync(
            Guid documentId,
            string sourcePath,
            string destinationPath,
            string expectedPlaintextSha256Hash,
            List<string> createdDestinationFiles,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        ValidateSourcePathAttributes(
            sourcePath);

        await using FileStream sourceStream =
            OpenCanonicalSourceArtifact(
                sourcePath);

        long originalSourceLength =
            sourceStream.Length;

        if (originalSourceLength < DocumentHeaderSize)
        {
            throw new InvalidDataException(
                "The encrypted document artifact is truncated.");
        }

        DateTime originalCreationTimeUtc =
            File.GetCreationTimeUtc(sourcePath);

        DateTime originalLastWriteTimeUtc =
            File.GetLastWriteTimeUtc(sourcePath);

        byte[] sourceHashBytes;

        using (IncrementalHash hash =
               IncrementalHash.CreateHash(
                   HashAlgorithmName.SHA256))
        {
            await using (var destinationStream =
                         new FileStream(
                             destinationPath,
                             FileMode.CreateNew,
                             FileAccess.Write,
                             FileShare.None,
                             FileCopyBufferSize,
                             FileOptions.Asynchronous |
                             FileOptions.SequentialScan))
            {
                // Register the path only after CreateNew has successfully
                // created the file. Cleanup therefore owns only this file.
                createdDestinationFiles.Add(
                    destinationPath);

                await CopyEncryptedArtifactAsync(
                    sourceStream,
                    destinationStream,
                    hash,
                    originalSourceLength,
                    cancellationToken).ConfigureAwait(false);

                await destinationStream.FlushAsync(
                    cancellationToken).ConfigureAwait(false);

                // Flush the encrypted component to the destination device
                // before verifying the completed file.
                destinationStream.Flush(
                    flushToDisk: true);
            }

            sourceHashBytes =
                hash.GetHashAndReset();
        }

        try
        {
            VerifySourceUnchanged(
                sourcePath,
                sourceStream,
                originalSourceLength,
                originalCreationTimeUtc,
                originalLastWriteTimeUtc);

            await VerifyDestinationAsync(
                destinationPath,
                documentId,
                originalSourceLength,
                sourceHashBytes,
                expectedPlaintextSha256Hash,
                cancellationToken).ConfigureAwait(false);

            return new EncryptedDocumentArtifactSnapshot(
                documentId,
                $"Documents/{documentId:N}.dvault",
                originalSourceLength,
                Convert.ToHexString(sourceHashBytes));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                sourceHashBytes);
        }
    }

    /// <summary>
    /// Copies the encrypted source bytes while hashing the exact bytes
    /// written to the destination.
    /// </summary>
    private static async Task CopyEncryptedArtifactAsync(
        FileStream sourceStream,
        FileStream destinationStream,
        IncrementalHash hash,
        long expectedSourceLength,
        CancellationToken cancellationToken)
    {
        byte[] header =
            new byte[DocumentHeaderSize];

        await ReadExactlyAsync(
            sourceStream,
            header,
            cancellationToken).ConfigureAwait(false);

        ValidateEncryptedDocumentHeader(
            header);

        hash.AppendData(header);

        await destinationStream.WriteAsync(
            header,
            cancellationToken).ConfigureAwait(false);

        long copiedLength =
            header.Length;

        byte[] buffer =
            new byte[FileCopyBufferSize];

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int bytesRead =
                    await sourceStream.ReadAsync(
                        buffer,
                        cancellationToken).ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    break;
                }

                copiedLength =
                    checked(copiedLength + bytesRead);

                if (copiedLength > expectedSourceLength)
                {
                    throw new InvalidDataException(
                        "The encrypted document changed while being copied.");
                }

                hash.AppendData(
                    buffer,
                    0,
                    bytesRead);

                await destinationStream.WriteAsync(
                    buffer.AsMemory(0, bytesRead),
                    cancellationToken).ConfigureAwait(false);
            }

            if (copiedLength != expectedSourceLength ||
                sourceStream.Length != expectedSourceLength)
            {
                throw new InvalidDataException(
                    "The encrypted document changed while being copied.");
            }
        }
        finally
        {
            // The copy buffer contains encrypted data, not plaintext.
            // Clearing it avoids retaining an unnecessary copy of source bytes.
            CryptographicOperations.ZeroMemory(buffer);
        }
    }

    /// <summary>
    /// Reads the fixed encrypted-document header completely.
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
                    "The encrypted document header is truncated.");
            }

            totalBytesRead += bytesRead;
        }
    }

    /// <summary>
    /// Verifies the encrypted-document magic value and supported format
    /// version before accepting the source as a DeskVault artifact.
    /// </summary>
    private static void ValidateEncryptedDocumentHeader(
        ReadOnlySpan<byte> header)
    {
        uint fileMagic =
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
                header[..sizeof(uint)]);

        uint formatVersion =
            System.Buffers.Binary.BinaryPrimitives.ReadUInt32LittleEndian(
                header[sizeof(uint)..DocumentHeaderSize]);

        if (fileMagic != DocumentFileMagic ||
            (formatVersion != LegacyDocumentFormatVersion &&
             formatVersion != DocumentFormatVersion))
        {
            throw new InvalidDataException(
                "The document artifact does not contain a supported DeskVault encrypted-document header.");
        }
    }

    /// <summary>
    /// Opens the canonical source without following a file reparse point.
    /// The sharing mode prevents another handle from opening the file for
    /// writing or deletion while this capture holds the source handle.
    /// </summary>
    /// <remarks>
    /// Internal visibility allows the Infrastructure test assembly to verify
    /// the production Windows sharing contract directly.
    /// </remarks>
    internal static FileStream OpenCanonicalSourceArtifact(
        string sourcePath)
    {
        if (!OperatingSystem.IsWindows())
        {
            throw new PlatformNotSupportedException(
                "Encrypted document artifact capture requires Windows.");
        }

        SafeFileHandle handle =
            CreateFileW(
                sourcePath,
                GenericRead,
                FileShareRead,
                IntPtr.Zero,
                OpenExisting,
                FileFlagOpenReparsePoint |
                FileFlagSequentialScan |
                FileFlagOverlapped,
                IntPtr.Zero);

        if (handle.IsInvalid)
        {
            int errorCode =
                Marshal.GetLastPInvokeError();

            handle.Dispose();

            throw CreateSourceOpenException(
                errorCode);
        }

        bool handleTransferredToStream = false;

        try
        {
            if (!GetFileInformationByHandleEx(
                    handle,
                    FileAttributeTagInfo,
                    out FileAttributeTagInformation information,
                    FileAttributeTagInformationSize))
            {
                int errorCode =
                    Marshal.GetLastPInvokeError();

                throw new IOException(
                    "The canonical encrypted document file attributes could not be verified.",
                    new Win32Exception(errorCode));
            }

            if ((information.FileAttributes & FileAttributeDirectory) != 0 ||
                (information.FileAttributes & FileAttributeReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The canonical encrypted document artifact is not a regular file.");
            }

            var sourceStream =
                new FileStream(
                    handle,
                    FileAccess.Read,
                    FileCopyBufferSize,
                    isAsync: true);

            handleTransferredToStream = true;

            return sourceStream;
        }
        finally
        {
            if (!handleTransferredToStream)
            {
                handle.Dispose();
            }
        }
    }

    /// <summary>
    /// Rejects directories and reparse points at the canonical source path.
    /// The opened handle is checked separately to close the path-check race.
    /// </summary>
    private static void ValidateSourcePathAttributes(
        string sourcePath)
    {
        FileAttributes attributes =
            File.GetAttributes(sourcePath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The canonical encrypted document artifact is not a regular file.");
        }
    }

    /// <summary>
    /// Converts a native source-open failure into a safe filesystem exception.
    /// </summary>
    private static Exception CreateSourceOpenException(
        int errorCode)
    {
        var nativeException =
            new Win32Exception(errorCode);

        return errorCode switch
        {
            ErrorFileNotFound or ErrorPathNotFound =>
                new FileNotFoundException(
                    "A document artifact represented by the database snapshot is missing.",
                    nativeException),

            ErrorAccessDenied =>
                new UnauthorizedAccessException(
                    "Access to a required encrypted document artifact was denied.",
                    nativeException),

            _ =>
                new IOException(
                    "A required encrypted document artifact could not be opened.",
                    nativeException)
        };
    }

    /// <summary>
    /// Verifies that the source path still identifies the unchanged file
    /// whose contents were read through the protected source handle.
    /// </summary>
    private static void VerifySourceUnchanged(
        string sourcePath,
        FileStream sourceStream,
        long originalLength,
        DateTime originalCreationTimeUtc,
        DateTime originalLastWriteTimeUtc)
    {
        FileAttributes attributes =
            File.GetAttributes(sourcePath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The canonical document source changed while being copied.");
        }

        long currentPathLength =
            new FileInfo(sourcePath).Length;

        DateTime currentCreationTimeUtc =
            File.GetCreationTimeUtc(sourcePath);

        DateTime currentLastWriteTimeUtc =
            File.GetLastWriteTimeUtc(sourcePath);

        if (sourceStream.Length != originalLength ||
            currentPathLength != originalLength ||
            currentCreationTimeUtc != originalCreationTimeUtc ||
            currentLastWriteTimeUtc != originalLastWriteTimeUtc)
        {
            throw new InvalidDataException(
                "The canonical document source changed while being copied.");
        }
    }

    /// <summary>
    /// Verifies the staged artifact's encrypted-byte digest and then
    /// decrypts that same open file handle into a hash-only stream.
    /// </summary>
    /// <remarks>
    /// The staged file is opened once and retained through both checks.
    /// FileShare.Read prevents a cooperating writer or deleter from
    /// replacing or modifying the file while the verification handle
    /// remains open.
    ///
    /// The plaintext-size ceiling is the encrypted artifact's measured
    /// length. A valid encrypted artifact cannot contain more plaintext
    /// bytes than its complete encrypted representation.
    /// </remarks>
    private async Task VerifyDestinationAsync(
        string destinationPath,
        Guid documentId,
        long expectedLength,
        byte[] expectedEncryptedHashBytes,
        string expectedPlaintextSha256Hash,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        FileAttributes attributes =
            File.GetAttributes(destinationPath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The captured encrypted document destination is not a regular file.");
        }

        await using var destinationStream =
            new FileStream(
                destinationPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                FileCopyBufferSize,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        if (destinationStream.Length != expectedLength)
        {
            throw new InvalidDataException(
                "The captured encrypted document length does not match its source.");
        }

        byte[] destinationEncryptedHashBytes =
            await SHA256.HashDataAsync(
                destinationStream,
                cancellationToken).ConfigureAwait(false);

        try
        {
            if (!CryptographicOperations.FixedTimeEquals(
                    expectedEncryptedHashBytes,
                    destinationEncryptedHashBytes))
            {
                throw new InvalidDataException(
                    "The captured encrypted document digest does not match its source.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                destinationEncryptedHashBytes);
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Rewind the same file handle whose encrypted bytes were just
        // verified. Do not reopen the destination by path for decryption.
        destinationStream.Position = 0;

        using var hashingStream =
            new HashingWriteStream();

        try
        {
            await _documentEncryptionService.DecryptAsync(
                destinationStream,
                hashingStream,
                documentId,
                cancellationToken,
                maximumPlaintextBytes: expectedLength).ConfigureAwait(false);
        }
        catch (DocumentResourceLimitExceededException exception)
        {
            // An encrypted artifact that declares plaintext beyond its
            // own complete encrypted length is malformed source state.
            throw new InvalidDataException(
                "The encrypted document exceeds its source-derived plaintext validation limit.",
                exception);
        }
        catch (EndOfStreamException exception)
        {
            throw new InvalidDataException(
                "The encrypted document artifact is truncated.",
                exception);
        }

        cancellationToken.ThrowIfCancellationRequested();

        byte[] actualPlaintextHashBytes =
            hashingStream.GetHashAndReset();

        try
        {
            string actualPlaintextSha256Hash =
                Convert.ToHexString(
                    actualPlaintextHashBytes);

            if (!string.Equals(
                    actualPlaintextSha256Hash,
                    expectedPlaintextSha256Hash,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "The captured encrypted document content does not match the database snapshot.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                actualPlaintextHashBytes);
        }

        if (destinationStream.Length != expectedLength)
        {
            throw new InvalidDataException(
                "The captured encrypted document changed during content verification.");
        }
    }

    /// <summary>
    /// Removes only destination files created by this capture operation.
    /// </summary>
    private static void DeleteCreatedDestinationFiles(
        IEnumerable<string> createdDestinationFiles)
    {
        foreach (string path in createdDestinationFiles.Reverse())
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch
            {
                // Preserve the original capture failure. The owning
                // backup staging operation is responsible for final
                // staging cleanup and incomplete-output handling.
            }
        }
    }

    /// <summary>
    /// Opens a Windows file handle using the requested access, sharing,
    /// creation and attribute flags.
    /// </summary>
    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "CreateFileW",
        StringMarshalling = StringMarshalling.Utf16,
        SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        IntPtr securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        IntPtr templateFile);

    /// <summary>
    /// Retrieves the file attributes associated with an opened handle.
    /// </summary>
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

    /// <summary>
    /// Represents the Windows FILE_ATTRIBUTE_TAG_INFO structure.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInformation
    {
        /// <summary>
        /// Gets or sets the file attributes returned by Windows.
        /// </summary>
        public uint FileAttributes;

        /// <summary>
        /// Gets or sets the reparse tag returned by Windows.
        /// </summary>
        public uint ReparseTag;
    }
}
