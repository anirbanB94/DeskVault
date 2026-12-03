using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.VaultBackup.Commands.CreateVaultBackup;
using DeskVault.Infrastructure;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Diagnostics;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies that production document-artifact coordination operates
/// correctly across independent operating-system processes.
/// </summary>
public sealed class ActiveVaultProcessIntegrationTests
{
    private static readonly TimeSpan ProcessReadinessTimeout =
        TimeSpan.FromSeconds(15);

    private static readonly TimeSpan LeaseAcquisitionTimeout =
        TimeSpan.FromSeconds(15);

    private static readonly TimeSpan ProcessCleanupTimeout =
        TimeSpan.FromSeconds(5);

    /// <summary>
    /// Verifies same-document exclusion, independent-resource access,
    /// cancellation, and lease reacquisition after process termination.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenProductionCoordinatorRunsInSeparateProcess_EnforcesLeaseAndReleasesAfterTermination()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        string testDirectory =
            Path.Combine(
                Path.GetTempPath(),
                nameof(ActiveVaultProcessIntegrationTests),
                Guid.NewGuid().ToString("N"));

        string vaultRoot =
            Path.Combine(
                testDirectory,
                "vault");

        string otherVaultRoot =
            Path.Combine(
                testDirectory,
                "other-vault");

        Directory.CreateDirectory(vaultRoot);
        Directory.CreateDirectory(otherVaultRoot);

        Guid documentId = Guid.NewGuid();
        Guid independentDocumentId = Guid.NewGuid();

        string readyFilePath =
            Path.Combine(testDirectory, "process-ready.txt");

        string errorFilePath =
            Path.Combine(testDirectory, "process-error.txt");

        string releaseFilePath =
            Path.Combine(testDirectory, "process-release.txt");

        Process? ownerProcess = null;

        Task<IAsyncDisposable>? waitingAcquisition = null;

        IAsyncDisposable? reacquiredLease = null;

        try
        {
            using ServiceProvider vaultServiceProvider =
                CreateInfrastructureServiceProvider(vaultRoot);

            using ServiceProvider otherVaultServiceProvider =
                CreateInfrastructureServiceProvider(otherVaultRoot);

            IDocumentArtifactCoordinator coordinator =
                vaultServiceProvider.GetRequiredService<
                    IDocumentArtifactCoordinator>();

            IDocumentArtifactCoordinator otherVaultCoordinator =
                otherVaultServiceProvider.GetRequiredService<
                    IDocumentArtifactCoordinator>();

            // Start a real .NET child process that resolves the production
            // Infrastructure coordinator through dependency injection.
            ownerProcess =
                StartProductionCoordinatorProcess(
                    vaultRoot,
                    documentId,
                    readyFilePath,
                    errorFilePath,
                    releaseFilePath);

            await WaitForProcessReadinessAsync(
                ownerProcess,
                readyFilePath,
                errorFilePath,
                cancellationToken);

            Assert.False(ownerProcess.HasExited);

            // The readiness marker proves that the child already owns
            // the production document-artifact lease.
            waitingAcquisition =
                coordinator.AcquireAsync(
                    documentId,
                    cancellationToken);

            await Task.Delay(
                TimeSpan.FromMilliseconds(300),
                cancellationToken);

            bool sameDocumentAcquisitionWasBlocked =
                !waitingAcquisition.IsCompleted;

            // Different document identities in the same vault must
            // remain independently operable.
            await using IAsyncDisposable independentDocumentLease =
                await coordinator.AcquireAsync(
                    independentDocumentId,
                    cancellationToken).WaitAsync(
                        LeaseAcquisitionTimeout,
                        cancellationToken);

            // The same document identity in another vault must also
            // remain independent.
            await using IAsyncDisposable independentVaultLease =
                await otherVaultCoordinator.AcquireAsync(
                    documentId,
                    cancellationToken).WaitAsync(
                        LeaseAcquisitionTimeout,
                        cancellationToken);

            // A second same-document waiter must observe cancellation
            // without acquiring or bypassing the existing lease.
            using var cancellationTokenSource =
                new CancellationTokenSource(
                    TimeSpan.FromMilliseconds(300));

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => coordinator.AcquireAsync(
                    documentId,
                    cancellationTokenSource.Token));

            Assert.False(
                waitingAcquisition.IsCompleted);

            // Terminating the owning process must release the actual
            // operating-system handle.
            ownerProcess.Kill(
                entireProcessTree: true);

            await ownerProcess.WaitForExitAsync(
                cancellationToken);

            reacquiredLease =
                await waitingAcquisition.WaitAsync(
                    LeaseAcquisitionTimeout,
                    cancellationToken);

            // Assert only after successfully completing cleanup.
            Assert.True(
                sameDocumentAcquisitionWasBlocked,
                "A second production coordinator acquired the same document lease while the child process still owned it.");

            Assert.True(
                ownerProcess.HasExited);

            Assert.NotNull(reacquiredLease);
        }
        finally
        {
            // If an earlier assertion failed, request graceful child
            // termination before using forced termination as a fallback.
            if (ownerProcess is not null)
            {
                try
                {
                    await StopProcessAsync(
                        ownerProcess,
                        releaseFilePath);
                }
                finally
                {
                    ownerProcess.Dispose();
                }
            }

            // Observe and dispose a lease acquired during test cleanup.
            if (waitingAcquisition is not null &&
                reacquiredLease is null)
            {
                try
                {
                    reacquiredLease =
                        await waitingAcquisition.WaitAsync(
                            LeaseAcquisitionTimeout,
                            CancellationToken.None);
                }
                catch (Exception)
                {
                    // Preserve the original assertion or process failure.
                }
            }

            if (reacquiredLease is not null)
            {
                await reacquiredLease.DisposeAsync();
            }

            if (Directory.Exists(testDirectory))
            {
                Directory.Delete(
                    testDirectory,
                    recursive: true);
            }
        }
    }

    /// <summary>
    /// Verifies that forcibly terminating a backup process after staging
    /// has begun cannot publish an incomplete backup or modify an earlier
    /// completed backup.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenProcessTerminatesDuringManifestCreation_LeavesOnlyIncompleteStagingAndPreservesEarlierBackup()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        string testDirectory =
            Path.Combine(
                Path.GetTempPath(),
                nameof(ActiveVaultProcessIntegrationTests),
                Guid.NewGuid().ToString("N"));

        string sourceDirectory =
            Path.Combine(testDirectory, "source");

        string destinationDirectory =
            Path.Combine(testDirectory, "destination");

        Directory.CreateDirectory(sourceDirectory);
        Directory.CreateDirectory(destinationDirectory);

        string sourceFilePath =
            Path.Combine(
                sourceDirectory,
                "process-interrupted-backup.txt");

        string readyFilePath =
            Path.Combine(testDirectory, "backup-ready.txt");

        string errorFilePath =
            Path.Combine(testDirectory, "backup-error.txt");

        string releaseFilePath =
            Path.Combine(testDirectory, "backup-release.txt");

        const string sourceContent =
            "This document verifies backup process interruption.";

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        Process? backupProcess = null;

        try
        {
            // Initialize and populate the vault through production composition.
            ServiceProvider serviceProvider =
                environment.CreateServiceProvider();

            await environment.InitializeAsync(
                serviceProvider,
                cancellationToken);

            await File.WriteAllTextAsync(
                sourceFilePath,
                sourceContent,
                cancellationToken);

            ImportDocumentResult importResult =
                await serviceProvider
                    .GetRequiredService<ImportDocumentHandler>()
                    .HandleAsync(
                        new ImportDocumentCommand(
                            sourceFilePath,
                            "Process Interrupted Backup Test"),
                        cancellationToken);

            Assert.Equal(
                ImportDocumentResultStatus.Success,
                importResult.Status);

            Assert.NotNull(importResult.DocumentId);

            Guid documentId =
                importResult.DocumentId.Value;

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<IVaultBackupService>();

            // Create an earlier known-good backup.
            CreateVaultBackupResult originalBackupResult =
                await backupService.CreateAsync(
                    destinationDirectory,
                    cancellationToken);

            Assert.Equal(
                CreateVaultBackupResultStatus.Completed,
                originalBackupResult.Status);

            string originalBackupDirectory =
                Assert.IsType<string>(
                    originalBackupResult.BackupDirectoryPath);

            // Capture every file in the earlier backup so the test can prove
            // that the interrupted process did not modify any of its bytes.
            Dictionary<string, byte[]> originalBackupFiles =
                await CaptureDirectoryFilesAsync(
                    originalBackupDirectory,
                    cancellationToken);

            Assert.Contains(
                "manifest.json",
                originalBackupFiles.Keys);

            await VaultBackupStagedSetValidator.ValidateAsync(
                originalBackupDirectory,
                originalBackupFiles["manifest.json"],
                cancellationToken);

            // Start a separate process that performs real backup creation
            // and pauses during manifest creation.
            backupProcess =
                StartVaultBackupProcess(
                    environment.RootDirectory,
                    destinationDirectory,
                    readyFilePath,
                    errorFilePath,
                    releaseFilePath);

            await WaitForProcessReadinessAsync(
                backupProcess,
                readyFilePath,
                errorFilePath,
                cancellationToken);

            Assert.False(backupProcess.HasExited);

            // Act 1: inspect the backup while the child is paused.
            string stagingDirectory =
                Assert.Single(
                    Directory.EnumerateDirectories(
                        destinationDirectory,
                        ".DeskVault-Backup-*.staging",
                        SearchOption.TopDirectoryOnly));

            string databaseSnapshotPath =
                Path.Combine(
                    stagingDirectory,
                    "Database",
                    "DeskVault.db");

            string documentsDirectory =
                Path.Combine(
                    stagingDirectory,
                    "Documents");

            string securityDirectory =
                Path.Combine(
                    stagingDirectory,
                    "Security");

            string stagedDocumentPath =
                Path.Combine(
                    documentsDirectory,
                    $"{documentId:N}.dvault");

            string stagedManifestPath =
                Path.Combine(
                    stagingDirectory,
                    "manifest.json");

            Assert.True(File.Exists(databaseSnapshotPath));
            Assert.True(new FileInfo(databaseSnapshotPath).Length > 0);

            Assert.True(File.Exists(stagedDocumentPath));

            Assert.Equal(
                $"{documentId:N}.dvault",
                Path.GetFileName(
                    Assert.Single(
                        Directory.EnumerateFiles(
                            documentsDirectory,
                            "*.dvault",
                            SearchOption.TopDirectoryOnly))));

            // The pause is inside document-key retrieval. Protected key
            // components and the manifest must not have been written yet.
            Assert.Empty(
                Directory.EnumerateFileSystemEntries(
                    securityDirectory));

            Assert.False(File.Exists(stagedManifestPath));

            // The earlier completed backup remains the only published backup.
            Assert.Equal(
                originalBackupDirectory,
                Assert.Single(
                    Directory.EnumerateDirectories(
                        destinationDirectory,
                        "DeskVault-Backup-*",
                        SearchOption.TopDirectoryOnly)),
                ignoreCase: true);

            Dictionary<string, byte[]> stagingFilesBeforeTermination =
                await CaptureDirectoryFilesAsync(
                    stagingDirectory,
                    cancellationToken);

            // Act 2: forcibly terminate the process.
            //
            // Kill does not execute the child process's managed finally blocks.
            backupProcess.Kill(
                entireProcessTree: true);

            await backupProcess.WaitForExitAsync(
                cancellationToken).WaitAsync(
                    ProcessCleanupTimeout,
                    cancellationToken);

            // Assert: the process really terminated.
            Assert.True(backupProcess.HasExited);

            // No completed directory may have been published by the interrupted
            // process. The original completed backup must remain the only one.
            Assert.Equal(
                originalBackupDirectory,
                Assert.Single(
                    Directory.EnumerateDirectories(
                        destinationDirectory,
                        "DeskVault-Backup-*",
                        SearchOption.TopDirectoryOnly)),
                ignoreCase: true);

            // Abrupt termination is expected to leave the hidden staging
            // directory because the process cannot run its finally cleanup.
            string remainingStagingDirectory =
                Assert.Single(
                    Directory.EnumerateDirectories(
                        destinationDirectory,
                        ".DeskVault-Backup-*.staging",
                        SearchOption.TopDirectoryOnly));

            Assert.Equal(
                stagingDirectory,
                remainingStagingDirectory,
                ignoreCase: true);

            Assert.False(
                File.Exists(
                    Path.Combine(
                        remainingStagingDirectory,
                        "manifest.json")));

            Assert.Empty(
                Directory.EnumerateFileSystemEntries(
                    Path.Combine(
                        remainingStagingDirectory,
                        "Security")));

            Dictionary<string, byte[]> stagingFilesAfterTermination =
                await CaptureDirectoryFilesAsync(
                    remainingStagingDirectory,
                    cancellationToken);

            Assert.Equal(
                stagingFilesBeforeTermination.Keys.OrderBy(
                    path => path,
                    StringComparer.OrdinalIgnoreCase),
                stagingFilesAfterTermination.Keys.OrderBy(
                    path => path,
                    StringComparer.OrdinalIgnoreCase));

            foreach (KeyValuePair<string, byte[]> stagedFile
                     in stagingFilesBeforeTermination)
            {
                Assert.True(
                    stagedFile.Value.SequenceEqual(
                        stagingFilesAfterTermination[stagedFile.Key]),
                    $"The interrupted staging file changed after process termination: {stagedFile.Key}");
            }

            // Verify every earlier backup file is still byte-for-byte identical.
            await AssertDirectoryFilesUnchangedAsync(
                originalBackupDirectory,
                originalBackupFiles,
                cancellationToken);

            // Revalidate the original completed backup independently.
            await VaultBackupStagedSetValidator.ValidateAsync(
                originalBackupDirectory,
                originalBackupFiles["manifest.json"],
                cancellationToken);
        }
        finally
        {
            // If an assertion fails before the deliberate termination,
            // release the child normally, using forced termination only as
            // the bounded cleanup fallback.
            if (backupProcess is not null)
            {
                try
                {
                    await StopProcessAsync(
                        backupProcess,
                        releaseFilePath);
                }
                finally
                {
                    backupProcess.Dispose();
                }
            }

            if (Directory.Exists(testDirectory))
            {
                Directory.Delete(
                    testDirectory,
                    recursive: true);
            }
        }
    }

    /// <summary>
    /// Creates an Infrastructure service provider using the production
    /// registrations and the supplied isolated vault root.
    /// </summary>
    private static ServiceProvider CreateInfrastructureServiceProvider(
        string vaultRoot)
    {
        var services = new ServiceCollection();

        services.AddSingleton(
            new DeskVaultDataPaths(vaultRoot));

        services.AddInfrastructure(
            new ConfigurationBuilder().Build());

        return services.BuildServiceProvider(
            validateScopes: true);
    }

    /// <summary>
    /// Starts the process host to execute a real vault backup and pause
    /// during manifest creation.
    /// </summary>
    private static Process StartVaultBackupProcess(
        string vaultRoot,
        string destinationDirectory,
        string readyFilePath,
        string errorFilePath,
        string releaseFilePath)
    {
        string hostAssemblyPath =
            ResolveProcessHostAssemblyPath();

        string dotnetHost =
            Environment.GetEnvironmentVariable(
                "DOTNET_HOST_PATH") is { Length: > 0 } configuredHost
                ? configuredHost
                : "dotnet";

        var startInfo =
            new ProcessStartInfo
            {
                FileName = dotnetHost,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = vaultRoot
            };

        startInfo.ArgumentList.Add(hostAssemblyPath);
        startInfo.ArgumentList.Add("backup-hold");
        startInfo.ArgumentList.Add(vaultRoot);
        startInfo.ArgumentList.Add(destinationDirectory);
        startInfo.ArgumentList.Add(readyFilePath);
        startInfo.ArgumentList.Add(errorFilePath);
        startInfo.ArgumentList.Add(releaseFilePath);

        return Process.Start(startInfo) ??
               throw new InvalidOperationException(
                   "Unable to start the vault-backup process host.");
    }

    /// <summary>
    /// Starts the test executable using the current .NET runtime host.
    /// </summary>
    private static Process StartProductionCoordinatorProcess(
        string vaultRoot,
        Guid documentId,
        string readyFilePath,
        string errorFilePath,
        string releaseFilePath)
    {
        string hostAssemblyPath =
            ResolveProcessHostAssemblyPath();

        string dotnetHost =
            Environment.GetEnvironmentVariable(
                "DOTNET_HOST_PATH") is { Length: > 0 } configuredHost
                ? configuredHost
                : "dotnet";

        var startInfo =
            new ProcessStartInfo
            {
                FileName = dotnetHost,
                UseShellExecute = false,
                CreateNoWindow = true,
                WorkingDirectory = vaultRoot
            };

        startInfo.ArgumentList.Add(hostAssemblyPath);
        startInfo.ArgumentList.Add("hold");
        startInfo.ArgumentList.Add(vaultRoot);
        startInfo.ArgumentList.Add(documentId.ToString("D"));
        startInfo.ArgumentList.Add(readyFilePath);
        startInfo.ArgumentList.Add(errorFilePath);
        startInfo.ArgumentList.Add(releaseFilePath);

        return Process.Start(startInfo) ??
               throw new InvalidOperationException(
                   "Unable to start the production coordinator process host.");
    }

    /// <summary>
    /// Locates the process-host build output using the integration
    /// project's active configuration and target framework.
    /// </summary>
    private static string ResolveProcessHostAssemblyPath()
    {
        var outputDirectory =
            new DirectoryInfo(
                AppContext.BaseDirectory);

        string targetFramework =
            outputDirectory.Name;

        string configuration =
            outputDirectory.Parent?.Name ??
            throw new DirectoryNotFoundException(
                "The integration test configuration directory could not be determined.");

        DirectoryInfo testsDirectory =
            outputDirectory.Parent?.Parent?.Parent?.Parent ??
            throw new DirectoryNotFoundException(
                "The integration test repository directory could not be determined.");

        string hostAssemblyPath =
            Path.Combine(
                testsDirectory.FullName,
                "DeskVault.ActiveVaultProcessHost",
                "bin",
                configuration,
                targetFramework,
                "DeskVault.ActiveVaultProcessHost.dll");

        if (!File.Exists(hostAssemblyPath))
        {
            throw new FileNotFoundException(
                "The process host was not built as an integration-test dependency.",
                hostAssemblyPath);
        }

        return hostAssemblyPath;
    }

    /// <summary>
    /// Waits until the child process confirms successful lease acquisition.
    /// </summary>
    private static async Task WaitForProcessReadinessAsync(
        Process ownerProcess,
        string readyFilePath,
        string errorFilePath,
        CancellationToken cancellationToken)
    {
        var stopwatch = Stopwatch.StartNew();

        while (stopwatch.Elapsed < ProcessReadinessTimeout)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (File.Exists(errorFilePath))
            {
                string failureType =
                    await File.ReadAllTextAsync(
                        errorFilePath,
                        cancellationToken);

                throw new InvalidOperationException(
                    $"The process host failed with {failureType}.");
            }

            if (File.Exists(readyFilePath))
            {
                return;
            }

            if (ownerProcess.HasExited)
            {
                throw new InvalidOperationException(
                    $"The process host exited before signaling readiness. Exit code: {ownerProcess.ExitCode}.");
            }

            await Task.Delay(
                TimeSpan.FromMilliseconds(50),
                cancellationToken);
        }

        throw new TimeoutException(
            "The process host did not signal readiness within the configured timeout.");
    }

    /// <summary>
    /// Requests graceful release and forcibly terminates the child only
    /// when graceful shutdown does not complete within the bounded timeout.
    /// </summary>
    private static async Task StopProcessAsync(
        Process process,
        string releaseFilePath)
    {
        if (process.HasExited)
        {
            return;
        }

        try
        {
            await File.WriteAllTextAsync(
                releaseFilePath,
                "release");

            await process.WaitForExitAsync().WaitAsync(
                ProcessCleanupTimeout);
        }
        catch (TimeoutException)
        {
            // The child did not release its lease within the cleanup bound.
        }
        catch (IOException)
        {
            // Continue with forced termination if the signal cannot be written.
        }
        catch (UnauthorizedAccessException)
        {
            // Continue with forced termination if the signal cannot be written.
        }

        if (!process.HasExited)
        {
            try
            {
                process.Kill(
                    entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
                // The child may have exited between the state check and Kill.
            }

            await process.WaitForExitAsync();
        }
    }

    /// <summary>
    /// Captures the relative paths and exact bytes of every file beneath
    /// a completed backup or staging directory.
    /// </summary>
    private static async Task<Dictionary<string, byte[]>>
        CaptureDirectoryFilesAsync(
            string directory,
            CancellationToken cancellationToken)
    {
        var snapshot =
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

            byte[] content =
                await File.ReadAllBytesAsync(
                    filePath,
                    cancellationToken);

            snapshot.Add(
                relativePath,
                content);
        }

        return snapshot;
    }

    /// <summary>
    /// Verifies that a directory retains the exact file inventory and
    /// bytes captured before another operation was executed.
    /// </summary>
    private static async Task AssertDirectoryFilesUnchangedAsync(
        string directory,
        IReadOnlyDictionary<string, byte[]> expectedFiles,
        CancellationToken cancellationToken)
    {
        string[] actualRelativePaths =
            [.. Directory.EnumerateFiles(
                    directory,
                    "*",
                    SearchOption.AllDirectories)
                .Select(
                    path => Path.GetRelativePath(
                        directory,
                        path))
                .OrderBy(
                    path => path,
                    StringComparer.OrdinalIgnoreCase)];

        string[] expectedRelativePaths =
            [.. expectedFiles.Keys
                .OrderBy(
                    path => path,
                    StringComparer.OrdinalIgnoreCase)];

        Assert.Equal(
            expectedRelativePaths,
            actualRelativePaths);

        foreach (KeyValuePair<string, byte[]> expectedFile
                 in expectedFiles)
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[] actualContent =
                await File.ReadAllBytesAsync(
                    Path.Combine(
                        directory,
                        expectedFile.Key),
                    cancellationToken);

            Assert.True(
                expectedFile.Value.SequenceEqual(actualContent),
                $"The completed backup file changed: {expectedFile.Key}");
        }
    }
}
