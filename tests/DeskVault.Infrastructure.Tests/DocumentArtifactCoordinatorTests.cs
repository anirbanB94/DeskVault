using DeskVault.Infrastructure.Services;
using DeskVault.Tests.ProcessHosting;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies cross-process document-artifact lease acquisition, ownership,
/// cancellation, and release behavior.
/// </summary>
[Collection(ProcessSensitiveTestCollectionDefinition.CollectionName)]
public sealed class DocumentArtifactCoordinatorTests
{
    private static readonly TimeSpan AcquisitionTimeout =
        TimeSpan.FromSeconds(5);

    private static readonly TimeSpan ProcessReadinessTimeout =
        TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ProcessShutdownTimeout =
        TimeSpan.FromSeconds(5);

    /// <summary>
    /// Verifies that independent coordinator instances cannot simultaneously
    /// acquire a lease for the same document in the same vault.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenSameDocumentIsAlreadyLeased_WaitsUntilFirstLeaseIsDisposed()
    {
        // Arrange
        await using var vault = new TemporaryVault();

        Guid documentId = Guid.NewGuid();

        DocumentArtifactCoordinator firstCoordinator =
            CreateCoordinator(vault.RootDirectory);

        DocumentArtifactCoordinator secondCoordinator =
            CreateCoordinator(vault.RootDirectory);

        IAsyncDisposable firstLease =
            await firstCoordinator.AcquireAsync(
                documentId,
                TestContext.Current.CancellationToken);

        IAsyncDisposable? secondLease = null;

        try
        {
            Task<IAsyncDisposable> secondAcquisition =
                secondCoordinator.AcquireAsync(
                    documentId,
                    TestContext.Current.CancellationToken);

            await Task.Delay(
                TimeSpan.FromMilliseconds(250),
                TestContext.Current.CancellationToken);

            bool secondAcquisitionWasBlocked =
                !secondAcquisition.IsCompleted;

            // Releasing the first handle must permit the independent
            // coordinator instance to acquire the same document lease.
            await firstLease.DisposeAsync();

            secondLease =
                await secondAcquisition.WaitAsync(
                    AcquisitionTimeout,
                    TestContext.Current.CancellationToken);

            // Assert after cleanup so an unexpected early acquisition
            // cannot leave an undisposed lease behind.
            Assert.True(
                secondAcquisitionWasBlocked,
                "A second coordinator acquired the same document lease while the first lease was held.");
        }
        finally
        {
            await firstLease.DisposeAsync();

            if (secondLease is not null)
            {
                await secondLease.DisposeAsync();
            }
        }
    }

    /// <summary>
    /// Verifies that different document IDs within one vault can hold
    /// independent leases concurrently.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenDocumentIdsAreDifferent_AllowsConcurrentLeases()
    {
        // Arrange
        await using var vault = new TemporaryVault();

        DocumentArtifactCoordinator firstCoordinator =
            CreateCoordinator(vault.RootDirectory);

        DocumentArtifactCoordinator secondCoordinator =
            CreateCoordinator(vault.RootDirectory);

        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        // Act
        await using IAsyncDisposable firstLease =
            await firstCoordinator.AcquireAsync(
                firstDocumentId,
                TestContext.Current.CancellationToken);

        await using IAsyncDisposable secondLease =
            await secondCoordinator.AcquireAsync(
                secondDocumentId,
                TestContext.Current.CancellationToken).WaitAsync(
                    AcquisitionTimeout,
                    TestContext.Current.CancellationToken);

        // Assert
        Assert.NotEqual(
            vault.LeasePathResolver.GetPath(firstDocumentId),
            vault.LeasePathResolver.GetPath(secondDocumentId));
    }

    /// <summary>
    /// Verifies that the same document ID in two separate vaults can hold
    /// independent leases concurrently.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenVaultsAreDifferent_AllowsConcurrentLeases()
    {
        // Arrange
        await using var firstVault = new TemporaryVault();
        await using var secondVault = new TemporaryVault();

        Guid documentId = Guid.NewGuid();

        DocumentArtifactCoordinator firstCoordinator =
            CreateCoordinator(firstVault.RootDirectory);

        DocumentArtifactCoordinator secondCoordinator =
            CreateCoordinator(secondVault.RootDirectory);

        // Act
        await using IAsyncDisposable firstLease =
            await firstCoordinator.AcquireAsync(
                documentId,
                TestContext.Current.CancellationToken);

        await using IAsyncDisposable secondLease =
            await secondCoordinator.AcquireAsync(
                documentId,
                TestContext.Current.CancellationToken).WaitAsync(
                    AcquisitionTimeout,
                    TestContext.Current.CancellationToken);

        // Assert
        Assert.NotEqual(
            firstVault.LeasePathResolver.GetPath(documentId),
            secondVault.LeasePathResolver.GetPath(documentId));
    }

    /// <summary>
    /// Verifies that cancellation while waiting stops acquisition and does
    /// not grant a lease to the waiting coordinator.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenWaitingIsCancelled_DoesNotGrantLease()
    {
        // Arrange
        await using var vault = new TemporaryVault();

        Guid documentId = Guid.NewGuid();

        DocumentArtifactCoordinator firstCoordinator =
            CreateCoordinator(vault.RootDirectory);

        DocumentArtifactCoordinator secondCoordinator =
            CreateCoordinator(vault.RootDirectory);

        await using IAsyncDisposable firstLease =
            await firstCoordinator.AcquireAsync(
                documentId,
                TestContext.Current.CancellationToken);

        using var cancellationTokenSource =
            new CancellationTokenSource(
                TimeSpan.FromMilliseconds(250));

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () =>
                await secondCoordinator.AcquireAsync(
                    documentId,
                    cancellationTokenSource.Token));

        // Assert
        // A subsequent acquisition must remain possible after the current
        // owner releases its handle; the cancelled waiter owns nothing.
        await firstLease.DisposeAsync();

        await using IAsyncDisposable subsequentLease =
            await secondCoordinator.AcquireAsync(
                documentId,
                TestContext.Current.CancellationToken).WaitAsync(
                    AcquisitionTimeout,
                    TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that a cancellation token already cancelled before acquisition
    /// prevents directory creation and lease acquisition.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenCancellationIsRequestedBeforeAcquisition_DoesNotCreateCoordinationDirectory()
    {
        // Arrange
        await using var vault = new TemporaryVault();

        DocumentArtifactCoordinator coordinator =
            CreateCoordinator(vault.RootDirectory);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () =>
                await coordinator.AcquireAsync(
                    Guid.NewGuid(),
                    cancellationTokenSource.Token));

        // Assert
        Assert.False(
            Directory.Exists(
                vault.DataPaths.SecurityDirectory));
    }

    /// <summary>
    /// Verifies that an exception inside a protected operation does not
    /// leave the document lease held when it is disposed asynchronously.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenProtectedOperationThrows_ReleasesLeaseForSubsequentAcquisition()
    {
        // Arrange
        await using var vault = new TemporaryVault();

        Guid documentId = Guid.NewGuid();

        DocumentArtifactCoordinator firstCoordinator =
            CreateCoordinator(vault.RootDirectory);

        DocumentArtifactCoordinator secondCoordinator =
            CreateCoordinator(vault.RootDirectory);

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () =>
            {
                await using IAsyncDisposable lease =
                    await firstCoordinator.AcquireAsync(
                        documentId,
                        TestContext.Current.CancellationToken);

                throw new InvalidOperationException(
                    "Simulated protected operation failure.");
            });

        // Assert
        await using IAsyncDisposable subsequentLease =
            await secondCoordinator.AcquireAsync(
                documentId,
                TestContext.Current.CancellationToken).WaitAsync(
                    AcquisitionTimeout,
                    TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that lease disposal is idempotent and the persistent empty
    /// coordination file is not treated as proof of active ownership.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhenCalledRepeatedly_ReleasesHandleAndPreservesEmptyCoordinationFile()
    {
        // Arrange
        await using var vault = new TemporaryVault();

        Guid documentId = Guid.NewGuid();

        DocumentArtifactCoordinator firstCoordinator =
            CreateCoordinator(vault.RootDirectory);

        DocumentArtifactCoordinator secondCoordinator =
            CreateCoordinator(vault.RootDirectory);

        string leaseFilePath =
            vault.LeasePathResolver.GetPath(
                documentId);

        IAsyncDisposable lease =
            await firstCoordinator.AcquireAsync(
                documentId,
                TestContext.Current.CancellationToken);

        // Act
        await lease.DisposeAsync();
        await lease.DisposeAsync();

        // Assert
        Assert.True(
            File.Exists(leaseFilePath));

        Assert.Equal(
            0,
            new FileInfo(leaseFilePath).Length);

        // The persistent file remains, but a new owner can acquire its
        // exclusive operating-system handle after the previous release.
        await using IAsyncDisposable subsequentLease =
            await secondCoordinator.AcquireAsync(
                documentId,
                TestContext.Current.CancellationToken).WaitAsync(
                    AcquisitionTimeout,
                    TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that an unexpected filesystem error is propagated instead
    /// of being retried as ordinary lease contention.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenCoordinationPathIsADirectory_FailsClosed()
    {
        // Arrange
        await using var vault = new TemporaryVault();

        Guid documentId = Guid.NewGuid();

        DocumentArtifactCoordinator coordinator =
            CreateCoordinator(vault.RootDirectory);

        string leaseFilePath =
            vault.LeasePathResolver.GetPath(
                documentId);

        // A directory at the file path is an unexpected filesystem state,
        // not another process holding an exclusive file handle.
        Directory.CreateDirectory(
            leaseFilePath);

        // Act
        UnauthorizedAccessException exception =
            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                async () =>
                    await coordinator.AcquireAsync(
                        documentId,
                        TestContext.Current.CancellationToken));

        // Assert
        Assert.NotNull(exception);
    }

    /// <summary>
    /// Verifies that an empty document identity is rejected before the
    /// coordination path is resolved.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenDocumentIdIsEmpty_ThrowsArgumentException()
    {
        // Arrange
        await using var vault = new TemporaryVault();

        DocumentArtifactCoordinator coordinator =
            CreateCoordinator(vault.RootDirectory);

        // Act
        ArgumentException exception =
            await Assert.ThrowsAsync<ArgumentException>(
                async () =>
                    await coordinator.AcquireAsync(
                        Guid.Empty,
                        TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            "documentId",
            exception.ParamName);

        Assert.False(
            Directory.Exists(
                vault.DataPaths.SecurityDirectory));
    }

    /// <summary>
    /// Verifies that terminating a managed process releases its exclusive
    /// operating-system handle and permits a new coordinator to acquire the lease.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenOwningProcessTerminates_ReleasesOperatingSystemLease()
    {
        // Arrange
        var vault = new TemporaryVault();

        Guid documentId = Guid.NewGuid();

        string leaseFilePath =
            vault.LeasePathResolver.GetPath(
                documentId);

        DocumentArtifactCoordinator coordinator =
            CreateCoordinator(vault.RootDirectory);

        ProcessHostClient? ownerProcess = null;
        Task<IAsyncDisposable>? acquisitionTask = null;
        IAsyncDisposable? acquiredLease = null;
        bool acquisitionWasBlocked = false;

        await TestCleanupExecutor.ExecuteAsync(
            async () =>
            {
                ownerProcess =
                    StartExclusiveLockHolder(
                        vault.RootDirectory,
                        documentId);

                vault.RegisterProcessHostCleanup(ownerProcess);

                await ownerProcess.WaitForReadyAsync(
                    ProcessReadinessTimeout,
                    TestContext.Current.CancellationToken);

                Assert.False(ownerProcess.Process.HasExited);

                // READY is emitted only after the managed child owns the real
                // production document-artifact lease.
                acquisitionTask =
                    coordinator.AcquireAsync(
                        documentId,
                        TestContext.Current.CancellationToken);

                await Task.Delay(
                    TimeSpan.FromMilliseconds(250),
                    TestContext.Current.CancellationToken);

                acquisitionWasBlocked =
                    !acquisitionTask.IsCompleted;

                // Abrupt process termination must release the OS-owned handle.
                ProcessHostShutdownResult terminationResult =
                    await ownerProcess.TerminateAsync(
                        ProcessShutdownTimeout);

                Assert.True(
                    terminationResult.ForcedTerminationUsed,
                    "The lease-owning child was expected to require deliberate forced termination.");

                acquiredLease =
                    await acquisitionTask.WaitAsync(
                        AcquisitionTimeout,
                        TestContext.Current.CancellationToken);

                Assert.True(
                    acquisitionWasBlocked,
                    "The coordinator acquired the lease while the separate process still held the exclusive handle.");

                Assert.True(File.Exists(leaseFilePath));
            },
            () => TestCleanupExecutor.ExecuteCleanupActionsAsync(
                async () =>
                {
                    // Stop the lease owner before observing acquisition or deleting its workspace.
                    if (ownerProcess is not null &&
                        !ownerProcess.Process.HasExited)
                    {
                        await ownerProcess.TerminateAsync(
                            ProcessShutdownTimeout);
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
                    // Observe a still-pending acquisition after process termination.
                    // A completed faulted acquisition is already represented by the
                    // functional failure and must not be reported a second time.
                    if (acquiredLease is null &&
                        acquisitionTask is { IsCompleted: false })
                    {
                        acquiredLease =
                            await acquisitionTask.WaitAsync(
                                AcquisitionTimeout,
                                CancellationToken.None);
                    }
                },
                async () =>
                {
                    if (acquiredLease is not null)
                    {
                        await acquiredLease.DisposeAsync();
                    }
                },
                () => vault.DisposeAsync().AsTask()));
    }
    /// <summary>
    /// Creates a coordinator bound to the supplied vault root.
    /// </summary>
    /// <param name="rootDirectory">
    /// The configured vault root.
    /// </param>
    /// <returns>
    /// A new coordinator instance with independent resolver instances.
    /// </returns>
    private static DocumentArtifactCoordinator CreateCoordinator(
        string rootDirectory)
    {
        var dataPaths =
            new DeskVaultDataPaths(
                rootDirectory);

        var directoryResolver =
            new CanonicalVaultDirectoryResolver(
                dataPaths);

        var leasePathResolver =
            new DocumentArtifactLeasePathResolver(
                directoryResolver);

        return new DocumentArtifactCoordinator(
            leasePathResolver);
    }

    /// <summary>
    /// Starts the managed process host to acquire the production document-artifact lease.
    /// </summary>
    /// <param name="vaultRoot">The isolated vault root used by the child process.</param>
    /// <param name="documentId">The document identity whose lease is held by the child.</param>
    /// <returns>The started process-host communication client.</returns>
    private static ProcessHostClient StartExclusiveLockHolder(
        string vaultRoot,
        Guid documentId)
    {
        string hostAssemblyPath =
            ResolveProcessHostAssemblyPath();

        return ProcessHostClient.Start(
            hostAssemblyPath,
            "hold",
            vaultRoot,
            documentId.ToString("D"));
    }

    /// <summary>
    /// Locates the process-host assembly using the Infrastructure test project's
    /// active configuration and target framework.
    /// </summary>
    private static string ResolveProcessHostAssemblyPath()
    {
        var outputDirectory =
            new DirectoryInfo(AppContext.BaseDirectory);

        string targetFramework = outputDirectory.Name;

        string configuration =
            outputDirectory.Parent?.Name ??
            throw new DirectoryNotFoundException(
                "The Infrastructure test configuration directory could not be determined.");

        DirectoryInfo testsDirectory =
            outputDirectory.Parent?.Parent?.Parent?.Parent ??
            throw new DirectoryNotFoundException(
                "The Infrastructure test repository directory could not be determined.");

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
                "The managed process host was not built as an Infrastructure test dependency.",
                hostAssemblyPath);
        }

        return hostAssemblyPath;
    }

    /// <summary>
    /// Owns a unique temporary vault and the workspace that contains its artifacts.
    /// </summary>
    private sealed class TemporaryVault : IAsyncDisposable
    {
        private readonly TemporaryTestWorkspace _workspace;

        /// <summary>
        /// Gets the unique temporary test directory.
        /// </summary>
        public string TestDirectory { get; }

        /// <summary>
        /// Gets the temporary vault root.
        /// </summary>
        public string RootDirectory { get; }

        /// <summary>
        /// Gets the configured vault data paths.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the resolver for document-artifact coordination paths.
        /// </summary>
        public DocumentArtifactLeasePathResolver LeasePathResolver { get; }

        /// <summary>
        /// Creates a unique temporary workspace, vault, and path resolver.
        /// </summary>
        public TemporaryVault()
        {
            _workspace = TemporaryTestWorkspace.Create(
                "DeskVaultDocumentArtifactCoordinatorTests");

            TestDirectory = _workspace.RootDirectory;

            RootDirectory =
                Path.Combine(
                    TestDirectory,
                    "Vault");

            Directory.CreateDirectory(
                RootDirectory);

            DataPaths =
                new DeskVaultDataPaths(
                    RootDirectory);

            var directoryResolver =
                new CanonicalVaultDirectoryResolver(
                    DataPaths);

            LeasePathResolver =
                new DocumentArtifactLeasePathResolver(
                    directoryResolver);
        }

        /// <summary>
        /// Registers a child process as a prerequisite of deleting this vault workspace.
        /// </summary>
        public void RegisterProcessHostCleanup(
            ProcessHostClient processHost)
        {
            ArgumentNullException.ThrowIfNull(processHost);

            processHost.RegisterWorkspaceCleanupPrerequisite(
                _workspace);
        }

        /// <summary>
        /// Removes the temporary workspace using bounded cleanup retries.
        /// </summary>
        public ValueTask DisposeAsync()
        {
            return _workspace.DisposeAsync();
        }
    }
}
