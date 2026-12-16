using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;
using DeskVault.Infrastructure;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using DeskVault.Tests.ProcessHosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies that production document-artifact coordination operates
/// correctly across independent operating-system processes.
/// </summary>
[Collection(ProcessSensitiveTestCollectionDefinition.CollectionName)]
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

        TemporaryTestWorkspace testWorkspace =
            TemporaryTestWorkspace.Create(
                nameof(ActiveVaultProcessIntegrationTests));

        string testDirectory = testWorkspace.RootDirectory;

        string vaultRoot =
            Path.Combine(
                testDirectory,
                "vault");

        string otherVaultRoot =
            Path.Combine(
                testDirectory,
                "other-vault");


        Guid documentId = Guid.NewGuid();
        Guid independentDocumentId = Guid.NewGuid();

        ProcessHostClient? ownerProcess = null;

        Task<IAsyncDisposable>? waitingAcquisition = null;

        IAsyncDisposable? reacquiredLease = null;

        Exception? functionalFailure = null;

        try
        {
            Directory.CreateDirectory(vaultRoot);
            Directory.CreateDirectory(otherVaultRoot);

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
                    testWorkspace,
                    vaultRoot,
                    documentId);

            await ownerProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(ownerProcess.Process.HasExited);

            // The READY protocol message proves that the child already owns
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
            ProcessHostShutdownResult terminationResult =
                await ownerProcess.TerminateAsync(
                    ProcessCleanupTimeout);

            Assert.True(
                terminationResult.ForcedTerminationUsed,
                "The lease-owning process was expected to require deliberate forced termination.");

            reacquiredLease =
                await waitingAcquisition.WaitAsync(
                    LeaseAcquisitionTimeout,
                    cancellationToken);

            // Assert only after successfully completing cleanup.
            Assert.True(
                sameDocumentAcquisitionWasBlocked,
                "A second production coordinator acquired the same document lease while the child process still owned it.");

            Assert.True(
                ownerProcess.Process.HasExited);

            Assert.NotNull(reacquiredLease);
        }
        catch (Exception exception)
        {
            // Keep the functional failure while cleanup attempts every owned resource.
            functionalFailure = exception;
        }

        await TestCleanupExecutor.ExecuteAsync(
            () => functionalFailure is null
                ? Task.CompletedTask
                : Task.FromException(functionalFailure),
            () => TestCleanupExecutor.ExecuteCleanupActionsAsync(
                async () =>
                {
                    if (ownerProcess is not null)
                    {
                        await StopProcessAsync(ownerProcess);
                    }
                },
                async () =>
                {
                    if (ownerProcess is not null)
                    {
                        await ownerProcess.DisposeAsync();
                    }
                },
                async () =>
                {
                    // Process termination must precede observing the pending lease acquisition.
                    if (waitingAcquisition is not null &&
                        reacquiredLease is null)
                    {
                        reacquiredLease =
                            await waitingAcquisition.WaitAsync(
                                LeaseAcquisitionTimeout,
                                CancellationToken.None);
                    }
                },
                async () =>
                {
                    if (reacquiredLease is not null)
                    {
                        await reacquiredLease.DisposeAsync();
                    }
                },
                () => testWorkspace.DisposeAsync().AsTask()));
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

        TemporaryTestWorkspace testWorkspace =
            TemporaryTestWorkspace.Create(
                nameof(ActiveVaultProcessIntegrationTests));

        string testDirectory = testWorkspace.RootDirectory;

        string sourceDirectory =
            Path.Combine(testDirectory, "source");

        string destinationDirectory =
            Path.Combine(testDirectory, "destination");


        string sourceFilePath =
            Path.Combine(
                sourceDirectory,
                "process-interrupted-backup.txt");

        const string sourceContent =
            "This document verifies backup process interruption.";

        var environment =
            new EncryptedActiveVaultTestEnvironment();

        ProcessHostClient? backupProcess = null;

        Exception? functionalFailure = null;

        try
        {
            Directory.CreateDirectory(sourceDirectory);
            Directory.CreateDirectory(destinationDirectory);

            // Initialize and populate the vault through production composition.
            ServiceProvider serviceProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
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
                    testWorkspace,
                    environment.RootDirectory,
                    destinationDirectory);

            environment.RegisterProcessHostCleanup(backupProcess);

            await backupProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(backupProcess.Process.HasExited);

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
            ProcessHostShutdownResult terminationResult =
                await backupProcess.TerminateAsync(
                    ProcessCleanupTimeout);

            Assert.True(
                terminationResult.ForcedTerminationUsed,
                "The backup process was expected to require deliberate forced termination.");

            // Assert: the process really terminated.
            Assert.True(backupProcess.Process.HasExited);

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
        catch (Exception exception)
        {
            // Retain the functional failure until every cleanup stage has been attempted.
            functionalFailure = exception;
        }

        await TestCleanupExecutor.ExecuteAsync(
            () => functionalFailure is null
                ? Task.CompletedTask
                : Task.FromException(functionalFailure),
            () => TestCleanupExecutor.ExecuteCleanupActionsAsync(
                async () =>
                {
                    if (backupProcess is not null)
                    {
                        // Stop the child before disposing the environment or workspace.
                        await StopProcessAsync(backupProcess);
                    }
                },
                async () =>
                {
                    if (backupProcess is not null)
                    {
                        await backupProcess.DisposeAsync();
                    }
                },
                () => environment.DisposeAsync().AsTask(),
                () => testWorkspace.DisposeAsync().AsTask()));
    }

    /// <summary>
    /// Verifies abrupt process termination during package writing and
    /// after complete read-back validation but before final publication.
    /// </summary>
    [Theory]
    [InlineData("backup-package-writing-hold", false)]
    [InlineData("backup-package-publication-hold", true)]
    public async Task CreatePackageAsync_WhenProcessTerminatesAtPackageBoundary_LeavesNoPublishedTargetAndPreservesEarlierPackage(
        string processCommand,
        bool temporaryPackageIsComplete)
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        TemporaryTestWorkspace testWorkspace =
            TemporaryTestWorkspace.Create(
                nameof(ActiveVaultProcessIntegrationTests));

        string destinationDirectory =
            Path.Combine(
                testWorkspace.RootDirectory,
                "packages");

        string existingPackagePath =
            Path.Combine(
                destinationDirectory,
                "earlier-completed.dvaultbackup");

        string interruptedPackagePath =
            Path.Combine(
                destinationDirectory,
                "interrupted.dvaultbackup");

        var environment =
            new EncryptedActiveVaultTestEnvironment();

        ProcessHostClient? packageProcess = null;
        Exception? functionalFailure = null;

        try
        {
            Directory.CreateDirectory(destinationDirectory);

            ServiceProvider serviceProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                serviceProvider,
                cancellationToken);

            IVaultBackupPackageService packageService =
                serviceProvider.GetRequiredService<IVaultBackupPackageService>();

            // Establish a completed package before starting the child process.
            CreateVaultBackupPackageResult originalResult =
                await packageService.CreatePackageAsync(
                    existingPackagePath,
                    cancellationToken);

            Assert.Equal(
                CreateVaultBackupPackageResultStatus.Completed,
                originalResult.Status);

            byte[] originalPackageBytes =
                await File.ReadAllBytesAsync(
                    existingPackagePath,
                    cancellationToken);

            // The child executes the production package service and pauses at
            // the selected callback through its synchronous progress observer.
            packageProcess =
                StartVaultBackupPackageProcess(
                    testWorkspace,
                    environment.RootDirectory,
                    interruptedPackagePath,
                    processCommand);

            environment.RegisterProcessHostCleanup(
                packageProcess);

            await packageProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(packageProcess.Process.HasExited);
            Assert.False(File.Exists(interruptedPackagePath));

            string temporaryPackagePath =
                Assert.Single(
                    Directory.EnumerateFiles(
                        destinationDirectory,
                        $".{Path.GetFileName(interruptedPackagePath)}.*.tmp",
                        SearchOption.TopDirectoryOnly));

            // The prior completed package remains the only published package.
            Assert.Equal(
                existingPackagePath,
                Assert.Single(
                    Directory.EnumerateFiles(
                        destinationDirectory,
                        "*.dvaultbackup",
                        SearchOption.TopDirectoryOnly)),
                ignoreCase: true);

            if (temporaryPackageIsComplete)
            {
                // The publication checkpoint is reached only after production
                // reader validation and durable temporary-file flushing.
                Assert.True(new FileInfo(temporaryPackagePath).Length > 0);
            }

            // Act: forcefully terminate the child while it is paused.
            ProcessHostShutdownResult terminationResult =
                await packageProcess.TerminateAsync(
                    ProcessCleanupTimeout);

            Assert.True(terminationResult.ForcedTerminationUsed);
            Assert.True(packageProcess.Process.HasExited);

            // The selected final filename must never be published.
            Assert.False(File.Exists(interruptedPackagePath));

            // A forced process termination cannot execute the writer's managed
            // cleanup path, so its operation-owned temporary file remains.
            Assert.True(File.Exists(temporaryPackagePath));

            if (temporaryPackageIsComplete)
            {
                Assert.True(new FileInfo(temporaryPackagePath).Length > 0);
            }

            // The earlier completed package must remain byte-for-byte unchanged.
            Assert.Equal(
                originalPackageBytes,
                await File.ReadAllBytesAsync(
                    existingPackagePath,
                    cancellationToken));

            // Independently authenticate the earlier completed package again.
            await using VaultBackupPackageReadSession originalReadSession =
                await VaultBackupPackageReader.OpenAsync(
                    existingPackagePath,
                    cancellationToken);

            Assert.Equal(
                originalResult.BackupId,
                originalReadSession.BackupId);
        }
        catch (Exception exception)
        {
            functionalFailure = exception;
        }

        await TestCleanupExecutor.ExecuteAsync(
            () => functionalFailure is null
                ? Task.CompletedTask
                : Task.FromException(functionalFailure),
            () => TestCleanupExecutor.ExecuteCleanupActionsAsync(
                async () =>
                {
                    if (packageProcess is not null)
                    {
                        await StopProcessAsync(packageProcess);
                    }
                },
                async () =>
                {
                    if (packageProcess is not null)
                    {
                        await packageProcess.DisposeAsync();
                    }
                },
                () => environment.DisposeAsync().AsTask(),
                () => testWorkspace.DisposeAsync().AsTask()));
    }

    /// <summary>
    /// Verifies that an incorrect number of arguments is reported
    /// through the stable stderr protocol before readiness.
    /// </summary>
    [Fact]
    public async Task WaitForReadyAsync_WhenHostReceivesInvalidArgumentCount_ReportsStableProtocolError()
    {
        InvalidOperationException exception =
            await StartHostAndCaptureReadinessFailureAsync(
                "hold");

        Assert.Contains(
            "ERROR arguments InvalidArgumentCount",
            exception.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies that an unknown command reports a stable error without
    /// echoing potentially sensitive command arguments.
    /// </summary>
    [Fact]
    public async Task WaitForReadyAsync_WhenHostReceivesUnknownCommand_ReportsStableErrorWithoutEchoingArguments()
    {
        const string sensitiveSentinel =
            "DeskVault-Protocol-Sensitive-Path-Sentinel";

        InvalidOperationException exception =
            await StartHostAndCaptureReadinessFailureAsync(
                "unknown-command",
                sensitiveSentinel,
                sensitiveSentinel);

        Assert.Contains(
            "ERROR arguments UnknownCommand",
            exception.Message,
            StringComparison.Ordinal);

        Assert.DoesNotContain(
            sensitiveSentinel,
            exception.Message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies that release input must match the protocol command exactly.
    /// </summary>
    [Fact]
    public async Task HoldCommand_WhenReleaseInputIsNotExact_ReportsStableProtocolError()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        TemporaryTestWorkspace testWorkspace =
            TemporaryTestWorkspace.Create(
                nameof(ActiveVaultProcessIntegrationTests));

        string testDirectory = testWorkspace.RootDirectory;

        string vaultRoot =
            Path.Combine(testDirectory, "vault");

        ProcessHostClient? processHost = null;
        Exception? functionalFailure = null;

        try
        {
            Directory.CreateDirectory(vaultRoot);

            processHost =
                StartProductionCoordinatorProcess(
                    testWorkspace,
                    vaultRoot,
                    Guid.NewGuid());

            await processHost.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            // The protocol is ordinal and case-sensitive.
            await processHost.Process.StandardInput.WriteLineAsync(
                "release".AsMemory(),
                cancellationToken);

            await processHost.Process.StandardInput.FlushAsync(
                cancellationToken);

            int exitCode =
                await processHost.WaitForExitAndDrainAsync(
                    ProcessCleanupTimeout,
                    cancellationToken);

            Assert.Equal(
                1,
                exitCode);

            string diagnostics =
                await processHost.GetCapturedDiagnosticsAsync();

            Assert.Contains(
                "ERROR hold.release InvalidReleaseCommand",
                diagnostics,
                StringComparison.Ordinal);

            Assert.DoesNotContain(
                vaultRoot,
                diagnostics,
                StringComparison.OrdinalIgnoreCase);
        }
        catch (Exception exception)
        {
            functionalFailure = exception;
        }

        await TestCleanupExecutor.ExecuteAsync(
            () => functionalFailure is null
                ? Task.CompletedTask
                : Task.FromException(functionalFailure),
            () => TestCleanupExecutor.ExecuteCleanupActionsAsync(
                async () =>
                {
                    if (processHost is not null)
                    {
                        await StopProcessAsync(processHost);
                    }
                },
                async () =>
                {
                    if (processHost is not null)
                    {
                        await processHost.DisposeAsync();
                    }
                },
                () => testWorkspace.DisposeAsync().AsTask()));
    }

    /// <summary>
    /// Verifies that readiness times out while another process owns the
    /// production document lease, then succeeds after that lease is released.
    /// </summary>
    [Fact]
    public async Task WaitForReadyAsync_WhenProductionLeaseIsHeld_TimesOutAndSucceedsAfterLeaseRelease()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        TemporaryTestWorkspace testWorkspace =
            TemporaryTestWorkspace.Create(
                nameof(ActiveVaultProcessIntegrationTests));

        string testDirectory = testWorkspace.RootDirectory;

        string vaultRoot =
            Path.Combine(testDirectory, "vault");

        ServiceProvider? serviceProvider = null;
        IAsyncDisposable? blockingLease = null;
        ProcessHostClient? waitingProcess = null;
        Exception? functionalFailure = null;

        try
        {
            Directory.CreateDirectory(vaultRoot);

            serviceProvider =
                CreateInfrastructureServiceProvider(vaultRoot);

            IDocumentArtifactCoordinator coordinator =
                serviceProvider.GetRequiredService<
                    IDocumentArtifactCoordinator>();

            Guid documentId = Guid.NewGuid();

            // Retain the production lease in this process so the child
            // cannot reach its actual readiness boundary yet.
            blockingLease =
                await coordinator.AcquireAsync(
                    documentId,
                    cancellationToken);

            waitingProcess =
                StartProductionCoordinatorProcess(
                    testWorkspace,
                    vaultRoot,
                    documentId);

            // Allow the child time to start and reach the blocked acquisition.
            await Task.Delay(
                TimeSpan.FromMilliseconds(500),
                cancellationToken);

            Assert.False(waitingProcess.Process.HasExited);

            await Assert.ThrowsAsync<TimeoutException>(
                () => waitingProcess.WaitForReadyAsync(
                    TimeSpan.FromMilliseconds(250),
                    cancellationToken));

            // Releasing the production lease must allow the child to acquire
            // it and emit READY. The same client must remain usable after timeout.
            await blockingLease.DisposeAsync();
            blockingLease = null;

            await waitingProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(waitingProcess.Process.HasExited);

            ProcessHostShutdownResult shutdownResult =
                await waitingProcess.StopAsync(
                    ProcessCleanupTimeout,
                    ProcessCleanupTimeout);

            Assert.False(
                shutdownResult.ForcedTerminationUsed,
                "The process host should complete its normal graceful-release protocol.");

            Assert.Equal(
                0,
                shutdownResult.ExitCode);
        }
        catch (Exception exception)
        {
            functionalFailure = exception;
        }

        await TestCleanupExecutor.ExecuteAsync(
            () => functionalFailure is null
                ? Task.CompletedTask
                : Task.FromException(functionalFailure),
            () => TestCleanupExecutor.ExecuteCleanupActionsAsync(
                async () =>
                {
                    // Release the blocker before gracefully stopping its waiting process.
                    if (blockingLease is not null)
                    {
                        await blockingLease.DisposeAsync();
                    }
                },
                async () =>
                {
                    if (waitingProcess is not null)
                    {
                        await StopProcessAsync(waitingProcess);
                    }
                },
                async () =>
                {
                    if (waitingProcess is not null)
                    {
                        await waitingProcess.DisposeAsync();
                    }
                },
                () =>
                {
                    serviceProvider?.Dispose();

                    return Task.CompletedTask;
                },
                () => testWorkspace.DisposeAsync().AsTask()));
    }

    /// <summary>
    /// Starts a host with the supplied arguments, waits for its expected
    /// early exit, and captures the readiness failure with stderr diagnostics.
    /// </summary>
    private static async Task<InvalidOperationException>
        StartHostAndCaptureReadinessFailureAsync(
            params string[] hostArguments)
    {
        ArgumentNullException.ThrowIfNull(hostArguments);

        if (hostArguments.Length == 0)
        {
            throw new ArgumentException(
                "At least a process-host command is required.",
                nameof(hostArguments));
        }

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        ProcessHostClient processHost =
            ProcessHostClient.Start(
                ResolveProcessHostAssemblyPath(),
                hostArguments[0],
                [.. hostArguments.Skip(1)]);

        InvalidOperationException? readinessFailure = null;
        Exception? functionalFailure = null;

        try
        {
            await processHost.WaitForExitAndDrainAsync(
                ProcessCleanupTimeout,
                cancellationToken);

            readinessFailure =
                await Assert.ThrowsAsync<InvalidOperationException>(
                    () => processHost.WaitForReadyAsync(
                        ProcessReadinessTimeout,
                        cancellationToken));
        }
        catch (Exception exception)
        {
            functionalFailure = exception;
        }

        await TestCleanupExecutor.ExecuteAsync(
            () => functionalFailure is null
                ? Task.CompletedTask
                : Task.FromException(functionalFailure),
            () => processHost.DisposeAsync().AsTask());

        return readinessFailure ??
            throw new InvalidOperationException(
                "The process host did not produce the expected readiness failure.");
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
    /// <param name="workspace">The test workspace that contains backup artifacts.</param>
    /// <param name="vaultRoot">The isolated vault root.</param>
    /// <param name="destinationDirectory">The backup destination directory.</param>
    /// <returns>The started process-host communication client.</returns>
    private static ProcessHostClient StartVaultBackupProcess(
        TemporaryTestWorkspace workspace,
        string vaultRoot,
        string destinationDirectory)
    {
        ProcessHostClient processHost =
            ProcessHostClient.StartInDirectory(
                ResolveProcessHostAssemblyPath(),
                vaultRoot,
                "backup-hold",
                vaultRoot,
                destinationDirectory);

        processHost.RegisterWorkspaceCleanupPrerequisite(
            workspace);

        return processHost;
    }
    /// <summary>
    /// Starts the process host to create a package and pause at a selected
    /// package-writing or pre-publication checkpoint.
    /// </summary>
    /// <param name="workspace">The workspace that owns the child process lifetime.</param>
    /// <param name="vaultRoot">The isolated source vault root.</param>
    /// <param name="destinationFilePath">The selected package filename.</param>
    /// <param name="processCommand">The process-host checkpoint command.</param>
    /// <returns>The started process-host communication client.</returns>
    private static ProcessHostClient StartVaultBackupPackageProcess(
        TemporaryTestWorkspace workspace,
        string vaultRoot,
        string destinationFilePath,
        string processCommand)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(processCommand);

        ProcessHostClient processHost =
            ProcessHostClient.StartInDirectory(
                ResolveProcessHostAssemblyPath(),
                vaultRoot,
                processCommand,
                vaultRoot,
                destinationFilePath);

        processHost.RegisterWorkspaceCleanupPrerequisite(
            workspace);

        return processHost;
    }

    /// <summary>
    /// Starts the process host to acquire the production document-artifact lease.
    /// </summary>
    /// <param name="workspace">The workspace that must remain until the child process exits.</param>
    /// <param name="vaultRoot">The isolated vault root.</param>
    /// <param name="documentId">The document identity to hold.</param>
    /// <returns>The started process-host communication client.</returns>
    private static ProcessHostClient StartProductionCoordinatorProcess(
        TemporaryTestWorkspace workspace,
        string vaultRoot,
        Guid documentId)
    {
        ProcessHostClient processHost =
            ProcessHostClient.StartInDirectory(
                ResolveProcessHostAssemblyPath(),
                vaultRoot,
                "hold",
                vaultRoot,
                documentId.ToString("D"));

        processHost.RegisterWorkspaceCleanupPrerequisite(
            workspace);

        return processHost;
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
    /// Stops the child through the shared lifecycle owner and preserves
    /// graceful-release failures as observable cleanup errors.
    /// </summary>
    /// <param name="processHostClient">The client that owns the child process and redirected streams.</param>
    private static async Task StopProcessAsync(
        ProcessHostClient processHostClient)
    {
        ArgumentNullException.ThrowIfNull(processHostClient);

        ProcessHostShutdownResult result =
            await processHostClient.StopAsync(
                ProcessCleanupTimeout,
                ProcessCleanupTimeout).ConfigureAwait(false);

        if (result.ForcedTerminationUsed)
        {
            throw new ProcessHostCleanupException(
                "Graceful process-host shutdown required forced termination.",
                result.ProcessId,
                result.Diagnostics);
        }

        if (result.GracefulReleaseFailure is not null)
        {
            throw new ProcessHostCleanupException(
                $"The process-host release request failed: {result.GracefulReleaseFailure}",
                result.ProcessId,
                result.Diagnostics);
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
