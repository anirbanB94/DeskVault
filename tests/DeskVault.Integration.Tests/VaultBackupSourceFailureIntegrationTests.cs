using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Domain.Documents;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Security.AccessControl;
using System.Security.Principal;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies that vault-backup creation rejects replaced or inaccessible
/// canonical encrypted document artifacts without publishing a partial set.
/// </summary>
/// <remarks>
/// Each test uses the real backup service and real document-artifact
/// coordinator. A test-only coordinator decorator pauses after acquiring
/// the production document lease and before the source artifact is opened.
///
/// Each scenario initializes the shared vault through the import provider.
/// The independently composed backup provider reuses the initialized vault
/// while retaining its own authenticated production service graph. These
/// scenarios focus on source-artifact integrity and backup failure handling,
/// not repeated database startup.
/// </remarks>
public sealed class VaultBackupSourceFailureIntegrationTests
{
    private static readonly TimeSpan OperationTimeout =
        TimeSpan.FromSeconds(20);

    /// <summary>
    /// Proves that replacing a canonical artifact after the database
    /// snapshot has been captured is detected by production authentication.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenCanonicalArtifactIsReplacedAfterLeaseAcquisition_RejectsBackupAndPreservesEarlierBackup()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        string sourceDirectory =
            CreateTemporaryDirectory();

        string backupDirectory =
            CreateTemporaryDirectory();

        string firstSourcePath =
            Path.Combine(
                sourceDirectory,
                "first-document.txt");

        string secondSourcePath =
            Path.Combine(
                sourceDirectory,
                "second-document.txt");

        var leaseAcquired =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseLease =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        Task<CreateVaultBackupResult>? backupTask = null;
        string? targetArtifactPath = null;
        byte[]? originalTargetArtifact = null;

        try
        {
            await File.WriteAllTextAsync(
                firstSourcePath,
                "The first document has its own authenticated encrypted artifact.",
                cancellationToken);

            await File.WriteAllTextAsync(
                secondSourcePath,
                "The second document has a different authenticated encrypted artifact.",
                cancellationToken);

            ServiceProvider importProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                importProvider,
                cancellationToken);

            Document targetDocument =
                await ImportDocumentAsync(
                    importProvider,
                    firstSourcePath,
                    "Backup Source Replacement Target",
                    cancellationToken);

            Document otherDocument =
                await ImportDocumentAsync(
                    importProvider,
                    secondSourcePath,
                    "Backup Source Replacement Other",
                    cancellationToken);

            // Establish a previously completed backup before introducing
            // the source failure. This backup must remain independently valid.
            (string earlierBackupDirectory,
                IReadOnlyDictionary<string, byte[]> earlierBackupFiles) =
                await CreateAndCaptureEarlierBackupAsync(
                    importProvider,
                    backupDirectory,
                    cancellationToken);

            DocumentArtifactPathResolver pathResolver =
                importProvider.GetRequiredService<
                    DocumentArtifactPathResolver>();

            targetArtifactPath =
                pathResolver.GetPath(
                    targetDocument.Id);

            string otherArtifactPath =
                pathResolver.GetPath(
                    otherDocument.Id);

            originalTargetArtifact =
                await File.ReadAllBytesAsync(
                    targetArtifactPath,
                    cancellationToken);

            byte[] otherDocumentArtifact =
                await File.ReadAllBytesAsync(
                    otherArtifactPath,
                    cancellationToken);

            Assert.NotEqual(
                originalTargetArtifact,
                otherDocumentArtifact);

            // The backup provider pauses only after its real coordinator
            // has acquired the target document's production lease.
            ServiceProvider backupProvider =
                environment.CreateServiceProvider(
                    services =>
                    {
                        services.RemoveAll<
                            IDocumentArtifactCoordinator>();

                        services.AddSingleton<
                            IDocumentArtifactCoordinator>(
                            serviceProvider =>
                                new PausingAfterAcquireDocumentArtifactCoordinator(
                                    ActivatorUtilities.CreateInstance<
                                        DocumentArtifactCoordinator>(
                                            serviceProvider),
                                    targetDocument.Id,
                                    leaseAcquired,
                                    releaseLease));
                    });

            IVaultBackupService backupService =
                backupProvider.GetRequiredService<
                    IVaultBackupService>();

            // Act
            backupTask =
                backupService.CreateAsync(
                    backupDirectory,
                    cancellationToken);

            Guid acquiredDocumentId =
                await leaseAcquired.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                targetDocument.Id,
                acquiredDocumentId);

            // The production lease is held, but the source artifact handle
            // has not yet been opened. Replace the target with another
            // document's valid encrypted artifact to exercise identity
            // authentication rather than a malformed-file check.
            await File.WriteAllBytesAsync(
                targetArtifactPath,
                otherDocumentArtifact,
                cancellationToken);

            releaseLease.TrySetResult(true);

            CreateVaultBackupResult backupResult =
                await backupTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            // Assert
            Assert.Equal(
                CreateVaultBackupResultStatus.InvalidSourceState,
                backupResult.Status);

            Assert.Null(backupResult.BackupId);
            Assert.Null(backupResult.BackupDirectoryPath);

            await AssertEarlierBackupUnchangedAsync(
                backupDirectory,
                earlierBackupDirectory,
                earlierBackupFiles,
                cancellationToken);
        }
        finally
        {
            // Always release the deterministic barrier before observing
            // the operation or restoring the original source artifact.
            releaseLease.TrySetResult(true);

            await ObserveCleanupAsync(
                backupTask);

            if (targetArtifactPath is not null &&
                originalTargetArtifact is not null &&
                File.Exists(targetArtifactPath))
            {
                await File.WriteAllBytesAsync(
                    targetArtifactPath,
                    originalTargetArtifact,
                    CancellationToken.None);
            }

            DeleteTemporaryDirectory(sourceDirectory);
            DeleteTemporaryDirectory(backupDirectory);
        }
    }

    /// <summary>
    /// Proves that denying read access to a canonical encrypted artifact
    /// at the source-open boundary is reported as an I/O or security failure.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenCanonicalArtifactReadIsDeniedAfterLeaseAcquisition_RejectsBackupAndPreservesEarlierBackup()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        string sourceDirectory =
            CreateTemporaryDirectory();

        string backupDirectory =
            CreateTemporaryDirectory();

        string firstSourcePath =
            Path.Combine(
                sourceDirectory,
                "first-document.txt");

        string secondSourcePath =
            Path.Combine(
                sourceDirectory,
                "second-document.txt");

        var leaseAcquired =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseLease =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        Task<CreateVaultBackupResult>? backupTask = null;
        string? targetArtifactPath = null;
        FileSecurity? originalFileSecurity = null;
        bool readDenialApplied = false;

        try
        {
            await File.WriteAllTextAsync(
                firstSourcePath,
                "The first document is used to verify denied source reads.",
                cancellationToken);

            await File.WriteAllTextAsync(
                secondSourcePath,
                "A second document ensures the backup contains multiple source artifacts.",
                cancellationToken);

            ServiceProvider importProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                importProvider,
                cancellationToken);

            Document targetDocument =
                await ImportDocumentAsync(
                    importProvider,
                    firstSourcePath,
                    "Backup Source Read Denial Target",
                    cancellationToken);

            _ = await ImportDocumentAsync(
                importProvider,
                secondSourcePath,
                "Backup Source Read Denial Other",
                cancellationToken);

            // Capture a known-good completed backup before changing
            // the source artifact's access-control list.
            (string earlierBackupDirectory,
                IReadOnlyDictionary<string, byte[]> earlierBackupFiles) =
                await CreateAndCaptureEarlierBackupAsync(
                    importProvider,
                    backupDirectory,
                    cancellationToken);

            DocumentArtifactPathResolver pathResolver =
                importProvider.GetRequiredService<
                    DocumentArtifactPathResolver>();

            targetArtifactPath =
                pathResolver.GetPath(
                    targetDocument.Id);

            var targetFileInfo =
                new FileInfo(targetArtifactPath);

            originalFileSecurity =
                targetFileInfo.GetAccessControl();

            ServiceProvider backupProvider =
                environment.CreateServiceProvider(
                    services =>
                    {
                        services.RemoveAll<
                            IDocumentArtifactCoordinator>();

                        services.AddSingleton<
                            IDocumentArtifactCoordinator>(
                            serviceProvider =>
                                new PausingAfterAcquireDocumentArtifactCoordinator(
                                    ActivatorUtilities.CreateInstance<
                                        DocumentArtifactCoordinator>(
                                            serviceProvider),
                                    targetDocument.Id,
                                    leaseAcquired,
                                    releaseLease));
                    });

            IVaultBackupService backupService =
                backupProvider.GetRequiredService<
                    IVaultBackupService>();

            // Act
            backupTask =
                backupService.CreateAsync(
                    backupDirectory,
                    cancellationToken);

            Guid acquiredDocumentId =
                await leaseAcquired.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                targetDocument.Id,
                acquiredDocumentId);

            // Deny only file data reads for the current Windows user.
            // Read-attributes access remains unchanged, allowing the
            // production path validation to reach its actual source open.
            FileSecurity deniedFileSecurity =
                targetFileInfo.GetAccessControl();

            deniedFileSecurity.AddAccessRule(
                new FileSystemAccessRule(
                    GetCurrentWindowsUserSid(),
                    FileSystemRights.ReadData,
                    AccessControlType.Deny));

            FileSystemAclExtensions.SetAccessControl(
                targetFileInfo,
                deniedFileSecurity);

            readDenialApplied = true;

            // Verify that the ACL change is effective before allowing
            // the production source-open operation to continue.
            Assert.Throws<UnauthorizedAccessException>(
                () => File.ReadAllBytes(targetArtifactPath));

            releaseLease.TrySetResult(true);

            CreateVaultBackupResult backupResult =
                await backupTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            // Assert
            Assert.Equal(
                CreateVaultBackupResultStatus.IoOrSecurityFailure,
                backupResult.Status);

            Assert.Null(backupResult.BackupId);
            Assert.Null(backupResult.BackupDirectoryPath);

            await AssertEarlierBackupUnchangedAsync(
                backupDirectory,
                earlierBackupDirectory,
                earlierBackupFiles,
                cancellationToken);
        }
        finally
        {
            // Let the production operation leave its source boundary
            // before restoring the original DACL.
            releaseLease.TrySetResult(true);

            await ObserveCleanupAsync(
                backupTask);

            if (readDenialApplied &&
                targetArtifactPath is not null &&
                originalFileSecurity is not null)
            {
                FileSystemAclExtensions.SetAccessControl(
                    new FileInfo(targetArtifactPath),
                    originalFileSecurity);
            }

            DeleteTemporaryDirectory(sourceDirectory);
            DeleteTemporaryDirectory(backupDirectory);
        }
    }

    /// <summary>
    /// Imports a real document through the production Application handler
    /// and returns its persisted domain entity.
    /// </summary>
    private static async Task<Document> ImportDocumentAsync(
        IServiceProvider serviceProvider,
        string sourceFilePath,
        string displayName,
        CancellationToken cancellationToken)
    {
        ImportDocumentResult importResult =
            await serviceProvider
                .GetRequiredService<ImportDocumentHandler>()
                .HandleAsync(
                    new ImportDocumentCommand(
                        sourceFilePath,
                        displayName),
                    cancellationToken);

        Assert.Equal(
            ImportDocumentResultStatus.Success,
            importResult.Status);

        Assert.NotNull(
            importResult.DocumentId);

        Document? document =
            await serviceProvider
                .GetRequiredService<IDocumentRepository>()
                .GetByIdAsync(
                    importResult.DocumentId.Value,
                    cancellationToken);

        return Assert.IsType<Document>(
            document);
    }

    /// <summary>
    /// Creates and validates an earlier completed backup, then captures
    /// its complete file inventory for byte-for-byte preservation checks.
    /// </summary>
    private static async Task<(
        string BackupDirectory,
        IReadOnlyDictionary<string, byte[]> Files)>
        CreateAndCaptureEarlierBackupAsync(
            IServiceProvider serviceProvider,
            string destinationDirectory,
            CancellationToken cancellationToken)
    {
        CreateVaultBackupResult backupResult =
            await serviceProvider
                .GetRequiredService<IVaultBackupService>()
                .CreateAsync(
                    destinationDirectory,
                    cancellationToken);

        var (backupDirectory, _) =
            await ReadAndValidateBackupAsync(
                backupResult,
                cancellationToken);

        IReadOnlyDictionary<string, byte[]> files =
            await CaptureDirectoryFilesAsync(
                backupDirectory,
                cancellationToken);

        Assert.NotEmpty(files);

        return (
            backupDirectory,
            files);
    }

    /// <summary>
    /// Validates a completed backup using the production staged-set validator.
    /// </summary>
    private static async Task<(
        string BackupDirectory,
        VaultBackupManifest Manifest)>
        ReadAndValidateBackupAsync(
            CreateVaultBackupResult backupResult,
            CancellationToken cancellationToken)
    {
        Assert.Equal(
            CreateVaultBackupResultStatus.Completed,
            backupResult.Status);

        Assert.NotNull(
            backupResult.BackupId);

        string backupDirectory =
            Assert.IsType<string>(
                backupResult.BackupDirectoryPath);

        string manifestPath =
            Path.Combine(
                backupDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        byte[] serializedManifest =
            await File.ReadAllBytesAsync(
                manifestPath,
                cancellationToken);

        VaultBackupManifest manifest =
            await VaultBackupStagedSetValidator.ValidateAsync(
                backupDirectory,
                serializedManifest,
                cancellationToken);

        Assert.Equal(
            backupResult.BackupId,
            manifest.BackupId);

        return (
            backupDirectory,
            manifest);
    }

    /// <summary>
    /// Captures every file beneath a backup directory using relative paths
    /// as keys and the complete file bytes as values.
    /// </summary>
    private static async Task<IReadOnlyDictionary<string, byte[]>>
        CaptureDirectoryFilesAsync(
            string directory,
            CancellationToken cancellationToken)
    {
        var files =
            new Dictionary<string, byte[]>(
                StringComparer.OrdinalIgnoreCase);

        foreach (string filePath in Directory.EnumerateFiles(
                     directory,
                     "*",
                     SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();

            string relativePath =
                Path.GetRelativePath(
                    directory,
                    filePath);

            files.Add(
                relativePath,
                await File.ReadAllBytesAsync(
                    filePath,
                    cancellationToken));
        }

        return files;
    }

    /// <summary>
    /// Proves that a failed backup leaves only the earlier completed
    /// backup in the destination and does not alter any of its files.
    /// The earlier backup is also independently validated again.
    /// </summary>
    private static async Task AssertEarlierBackupUnchangedAsync(
        string destinationDirectory,
        string earlierBackupDirectory,
        IReadOnlyDictionary<string, byte[]> expectedFiles,
        CancellationToken cancellationToken)
    {
        string onlyDestinationDirectory =
            Assert.Single(
                Directory.EnumerateDirectories(
                    destinationDirectory,
                    "*",
                    SearchOption.TopDirectoryOnly));

        Assert.Equal(
            Path.GetFullPath(earlierBackupDirectory),
            Path.GetFullPath(onlyDestinationDirectory));

        // A staging directory or loose destination file would indicate
        // that the failed operation left an unpublished backup artifact.
        Assert.Empty(
            Directory.EnumerateFiles(
                destinationDirectory,
                "*",
                SearchOption.TopDirectoryOnly));

        IReadOnlyDictionary<string, byte[]> actualFiles =
            await CaptureDirectoryFilesAsync(
                earlierBackupDirectory,
                cancellationToken);

        Assert.Equal(
            expectedFiles.Keys.OrderBy(
                path => path,
                StringComparer.OrdinalIgnoreCase),
            actualFiles.Keys.OrderBy(
                path => path,
                StringComparer.OrdinalIgnoreCase));

        foreach (string relativePath in expectedFiles.Keys)
        {
            Assert.Equal(
                expectedFiles[relativePath],
                actualFiles[relativePath]);
        }

        string manifestPath =
            Path.Combine(
                earlierBackupDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        byte[] serializedManifest =
            await File.ReadAllBytesAsync(
                manifestPath,
                cancellationToken);

        _ = await VaultBackupStagedSetValidator.ValidateAsync(
            earlierBackupDirectory,
            serializedManifest,
            cancellationToken);
    }

    /// <summary>
    /// Gets the current Windows user's SID for a narrowly scoped test ACL.
    /// </summary>
    private static SecurityIdentifier GetCurrentWindowsUserSid()
    {
        using WindowsIdentity identity =
            WindowsIdentity.GetCurrent();

        return identity.User ??
            throw new InvalidOperationException(
                "The current Windows user SID is unavailable.");
    }

    /// <summary>
    /// Observes an operation during cleanup without replacing the primary
    /// assertion or failure with a secondary task exception.
    /// </summary>
    private static async Task ObserveCleanupAsync(
        Task? operation)
    {
        if (operation is null)
        {
            return;
        }

        try
        {
            await operation.WaitAsync(
                OperationTimeout,
                CancellationToken.None);
        }
        catch (Exception)
        {
            // Preserve the primary test failure.
        }
    }

    /// <summary>
    /// Creates an isolated temporary directory for one test resource.
    /// </summary>
    private static string CreateTemporaryDirectory()
    {
        string directory =
            Path.Combine(
                Path.GetTempPath(),
                "DeskVaultVaultBackupSourceFailureIntegrationTests",
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(
            directory);

        return directory;
    }

    /// <summary>
    /// Removes an isolated temporary directory and its test-owned contents.
    /// </summary>
    private static void DeleteTemporaryDirectory(
        string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(
                directory,
                recursive: true);
        }
    }

    /// <summary>
    /// Acquires the real production document lease, signals the test,
    /// and keeps the lease alive until the test releases the barrier.
    /// </summary>
    private sealed class PausingAfterAcquireDocumentArtifactCoordinator
        : IDocumentArtifactCoordinator
    {
        private readonly IDocumentArtifactCoordinator _inner;
        private readonly Guid _targetDocumentId;
        private readonly TaskCompletionSource<Guid> _leaseAcquired;
        private readonly TaskCompletionSource<bool> _releaseLease;

        private int _pauseState;

        /// <summary>
        /// Initializes a coordinator decorator for one target document.
        /// </summary>
        public PausingAfterAcquireDocumentArtifactCoordinator(
            IDocumentArtifactCoordinator inner,
            Guid targetDocumentId,
            TaskCompletionSource<Guid> leaseAcquired,
            TaskCompletionSource<bool> releaseLease)
        {
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentNullException.ThrowIfNull(leaseAcquired);
            ArgumentNullException.ThrowIfNull(releaseLease);

            if (targetDocumentId == Guid.Empty)
            {
                throw new ArgumentException(
                    "The target document identity must not be empty.",
                    nameof(targetDocumentId));
            }

            _inner = inner;
            _targetDocumentId = targetDocumentId;
            _leaseAcquired = leaseAcquired;
            _releaseLease = releaseLease;
        }

        /// <summary>
        /// Delegates acquisition to the production coordinator and pauses
        /// only after the target document's actual OS-backed lease is owned.
        /// </summary>
        public async Task<IAsyncDisposable> AcquireAsync(
            Guid documentId,
            CancellationToken cancellationToken = default)
        {
            IAsyncDisposable lease =
                await _inner.AcquireAsync(
                    documentId,
                    cancellationToken).ConfigureAwait(false);

            bool shouldPause =
                documentId == _targetDocumentId &&
                Interlocked.Exchange(
                    ref _pauseState,
                    1) == 0;

            if (!shouldPause)
            {
                return lease;
            }

            _leaseAcquired.TrySetResult(
                documentId);

            try
            {
                await _releaseLease.Task.WaitAsync(
                    cancellationToken).ConfigureAwait(false);

                return lease;
            }
            catch
            {
                // Do not leak the production lease if the barrier wait fails.
                await lease.DisposeAsync().ConfigureAwait(false);

                throw;
            }
        }
    }
}
