using DeskVault.Tests.ProcessHosting;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies the shared process-host lifecycle owner against the real
/// Windows process-host executable.
/// </summary>
[Collection(ProcessSensitiveTestCollectionDefinition.CollectionName)]
public sealed class ProcessHostLifecycleTests
{
    private static readonly TimeSpan ReadinessTimeout =
        TimeSpan.FromSeconds(15);

    private static readonly TimeSpan GracefulShutdownTimeout =
        TimeSpan.FromSeconds(5);

    private static readonly TimeSpan ForcedTerminationTimeout =
        TimeSpan.FromSeconds(5);

    /// <summary>
    /// Verifies that a ready process host accepts graceful release, exits,
    /// and completes both redirected output drains without forced termination.
    /// </summary>
    [Fact]
    public async Task StopAsync_WhenHostIsReady_UsesGracefulReleaseAndCompletesOutputDrains()
    {
        // Arrange
        TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(ProcessHostLifecycleTests));

        string testDirectory = workspace.RootDirectory;

        string vaultRoot =
            Path.Combine(
                testDirectory,
                "vault");

        ProcessHostClient? processHost = null;

        await TestCleanupExecutor.ExecuteAsync(
            async () =>
            {
                Directory.CreateDirectory(vaultRoot);

                processHost =
                    StartHost(
                        workspace,
                        testDirectory,
                        vaultRoot);

                await processHost.WaitForReadyAsync(
                    ReadinessTimeout,
                    TestContext.Current.CancellationToken);

                // Act
                ProcessHostShutdownResult result =
                    await processHost.StopAsync(
                        GracefulShutdownTimeout,
                        ForcedTerminationTimeout);

                // Assert
                Assert.False(result.WasAlreadyExited);
                Assert.True(result.GracefulReleaseRequested);
                Assert.False(result.ForcedTerminationUsed);
                Assert.Equal(0, result.ExitCode);
                Assert.True(processHost.Process.HasExited);

                Assert.Contains(
                    "Standard error:",
                    result.Diagnostics,
                    StringComparison.Ordinal);

                Assert.Null(result.GracefulReleaseFailure);
            },
            () => CleanupAsync(
                processHost,
                workspace));
    }

    /// <summary>
    /// Verifies that an intentional crash-simulation termination kills the
    /// process tree, observes process exit, and waits for redirected streams.
    /// </summary>
    [Fact]
    public async Task TerminateAsync_WhenHostIsReady_UsesForcedTerminationAndCompletesOutputDrains()
    {
        // Arrange
        TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(ProcessHostLifecycleTests));

        string testDirectory = workspace.RootDirectory;

        string vaultRoot =
            Path.Combine(
                testDirectory,
                "vault");

        ProcessHostClient? processHost = null;

        await TestCleanupExecutor.ExecuteAsync(
            async () =>
            {
                Directory.CreateDirectory(vaultRoot);

                processHost =
                    StartHost(
                        workspace,
                        testDirectory,
                        vaultRoot);

                await processHost.WaitForReadyAsync(
                    ReadinessTimeout,
                    TestContext.Current.CancellationToken);

                // Act
                ProcessHostShutdownResult result =
                    await processHost.TerminateAsync(
                        ForcedTerminationTimeout);

                // Assert
                Assert.False(result.WasAlreadyExited);
                Assert.False(result.GracefulReleaseRequested);
                Assert.True(result.ForcedTerminationUsed);
                Assert.True(processHost.Process.HasExited);

                Assert.Contains(
                    "Standard error:",
                    result.Diagnostics,
                    StringComparison.Ordinal);
            },
            () => CleanupAsync(
                processHost,
                workspace));
    }

    /// <summary>
    /// Verifies that asynchronous disposal gracefully stops a live host
    /// and remains safe when disposal is requested repeatedly.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhenHostIsReady_StopsGracefullyAndIsIdempotent()
    {
        // Arrange
        TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(ProcessHostLifecycleTests));

        string testDirectory = workspace.RootDirectory;

        string vaultRoot =
            Path.Combine(
                testDirectory,
                "vault");

        ProcessHostClient? processHost = null;

        await TestCleanupExecutor.ExecuteAsync(
            async () =>
            {
                Directory.CreateDirectory(vaultRoot);

                processHost =
                    StartHost(
                        workspace,
                        testDirectory,
                        vaultRoot);

                await processHost.WaitForReadyAsync(
                    ReadinessTimeout,
                    TestContext.Current.CancellationToken);

                // Act
                Exception? firstDisposalException =
                    await Record.ExceptionAsync(
                        () => processHost.DisposeAsync().AsTask());

                Exception? repeatedDisposalException =
                    await Record.ExceptionAsync(
                        () => processHost.DisposeAsync().AsTask());

                // Assert
                Assert.Null(firstDisposalException);
                Assert.Null(repeatedDisposalException);
            },
            () => CleanupAsync(
                processHost,
                workspace));
    }

    /// <summary>
    /// Verifies that workspace deletion invokes the registered process owner,
    /// which verifies process exit and both output drains before releasing its handle.
    /// </summary>
    [Fact]
    public async Task WorkspaceDisposal_WhenProcessHostIsRegistered_StopsAndDrainsBeforeDeletingWorkspace()
    {
        // Arrange
        TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(ProcessHostLifecycleTests));

        string testDirectory = workspace.RootDirectory;

        string vaultRoot =
            Path.Combine(
                testDirectory,
                "vault");

        ProcessHostClient? processHost = null;
        bool shutdownVerifiedBeforeWorkspaceDeletion = false;

        await TestCleanupExecutor.ExecuteAsync(
            async () =>
            {
                Directory.CreateDirectory(vaultRoot);

                processHost =
                    StartHost(
                        workspace,
                        testDirectory,
                        vaultRoot);

                await processHost.WaitForReadyAsync(
                    ReadinessTimeout,
                    TestContext.Current.CancellationToken);

                // This prerequisite is deliberately registered after the
                // process owner. It proves that process shutdown and output
                // draining completed before workspace deletion can begin.
                workspace.RegisterCleanupPrerequisite(
                    () =>
                    {
                        Assert.True(
                            processHost.HasCompletedShutdownAndOutputDrain,
                            "Workspace cleanup advanced before process exit and output drains were verified.");

                        shutdownVerifiedBeforeWorkspaceDeletion = true;

                        return Task.CompletedTask;
                    });

                // Act: the workspace itself must stop and dispose the process.
                await workspace.DisposeAsync();

                // Assert
                Assert.True(shutdownVerifiedBeforeWorkspaceDeletion);
                Assert.True(processHost.HasCompletedShutdownAndOutputDrain);
                Assert.False(Directory.Exists(testDirectory));
            },
            () => CleanupAsync(
                processHost,
                workspace));
    }

    /// <summary>
    /// Disposes the process owner before removing its workspace. Both cleanup
    /// actions are attempted even when process disposal reports a failure.
    /// </summary>
    /// <param name="processHost">The optional process owner created by the test.</param>
    /// <param name="workspace">The temporary workspace owned by the test.</param>
    /// <returns>A task that completes after every cleanup action has been attempted.</returns>
    private static Task CleanupAsync(
        ProcessHostClient? processHost,
        TemporaryTestWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        return TestCleanupExecutor.ExecuteCleanupActionsAsync(
            async () =>
            {
                if (processHost is not null)
                {
                    await processHost.DisposeAsync();
                }
            },
            () => workspace.DisposeAsync().AsTask());
    }

    /// <summary>
    /// Starts the production process-host executable with the standard
    /// document-artifact hold operation.
    /// </summary>
    /// <param name="testDirectory">The process working directory.</param>
    /// <param name="vaultRoot">The isolated vault root.</param>
    /// <returns>The owner of the started process and its redirected streams.</returns>
    private static ProcessHostClient StartHost(
        TemporaryTestWorkspace workspace,
        string testDirectory,
        string vaultRoot)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        ProcessHostClient processHost =
            ProcessHostClient.StartInDirectory(
                ResolveProcessHostAssemblyPath(),
                testDirectory,
                "hold",
                vaultRoot,
                Guid.NewGuid().ToString("D"));

        processHost.RegisterWorkspaceCleanupPrerequisite(
            workspace);

        return processHost;
    }

    /// <summary>
    /// Locates the process-host assembly using the Integration.Tests
    /// project's active configuration and target framework.
    /// </summary>
    /// <returns>The absolute path to the process-host assembly.</returns>
    private static string ResolveProcessHostAssemblyPath()
    {
        var outputDirectory =
            new DirectoryInfo(AppContext.BaseDirectory);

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
}