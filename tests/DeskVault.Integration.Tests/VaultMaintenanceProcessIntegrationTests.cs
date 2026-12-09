using DeskVault.Application.Interfaces;
using DeskVault.Infrastructure;
using DeskVault.Infrastructure.Services;
using DeskVault.Tests.ProcessHosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies shared active-use and exclusive vault-maintenance ownership
/// across independent operating-system processes.
/// </summary>
public sealed class VaultMaintenanceProcessIntegrationTests
{
    private static readonly TimeSpan ProcessReadinessTimeout =
        TimeSpan.FromSeconds(15);

    private static readonly TimeSpan AcquisitionTimeout =
        TimeSpan.FromSeconds(15);

    private static readonly TimeSpan ProcessCleanupTimeout =
        TimeSpan.FromSeconds(5);

    private static readonly TimeSpan ContentionObservationDelay =
        TimeSpan.FromMilliseconds(300);

    /// <summary>
    /// Verifies that a shared lease held by another process prevents
    /// exclusive maintenance until the owning process terminates.
    /// </summary>
    [Fact]
    public async Task TryAcquireExclusiveAsync_WhenAnotherProcessHoldsSharedLease_WaitsForProcessTermination()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        string testDirectory =
            Path.Combine(
                Path.GetTempPath(),
                nameof(VaultMaintenanceProcessIntegrationTests),
                Guid.NewGuid().ToString("N"));

        string vaultRoot =
            Path.Combine(
                testDirectory,
                "vault");


        Directory.CreateDirectory(vaultRoot);

        ProcessHostClient? ownerProcess = null;
        IAsyncDisposable? exclusiveLease = null;

        try
        {
            using ServiceProvider serviceProvider =
                CreateInfrastructureServiceProvider(vaultRoot);

            IVaultMaintenanceCoordinator coordinator =
                serviceProvider.GetRequiredService<
                    IVaultMaintenanceCoordinator>();

            ownerProcess =
                StartMaintenanceProcess(
                    vaultRoot,
                    "shared");

            await ownerProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(ownerProcess.Process.HasExited);

            // Act 1: exclusive ownership must not bypass the child process.
            IAsyncDisposable? blockedExclusiveLease =
                await coordinator.TryAcquireExclusiveAsync(
                    cancellationToken);

            // Assert 1
            Assert.Null(blockedExclusiveLease);

            // Act 2: process termination must release its OS-owned handle.
            // Terminate the process tree and wait for process exit plus
            // completion of both redirected output drains.
            ownerProcess.Process.Kill(
                entireProcessTree: true);

            int ownerProcessExitCode =
                await ownerProcess.WaitForExitAndDrainAsync(
                    ProcessCleanupTimeout,
                    cancellationToken);

            // Retry for a bounded interval after process termination.
            // This distinguishes a transient sharing violation from
            // a lease that remains unavailable after the owner exits.
            var acquisitionStopwatch =
                System.Diagnostics.Stopwatch.StartNew();

            int acquisitionAttempts = 0;

            while (true)
            {
                acquisitionAttempts++;

                exclusiveLease =
                    await coordinator.TryAcquireExclusiveAsync(
                        cancellationToken);

                if (exclusiveLease is not null ||
                    acquisitionStopwatch.Elapsed >= AcquisitionTimeout)
                {
                    break;
                }

                await Task.Delay(
                    TimeSpan.FromMilliseconds(100),
                    cancellationToken);
            }

            // Assert 2
            if (exclusiveLease is null)
            {
                int ownerProcessId = ownerProcess.Process.Id;

                string ownerProcessDiagnostics =
                    await ownerProcess.GetCapturedDiagnosticsAsync();

                Assert.True(
                    exclusiveLease is not null,
                    $"Exclusive lease acquisition failed after process termination. " +
                    $"Owner PID: {ownerProcessId}; Exit code: {ownerProcessExitCode}; " +
                    $"Attempts: {acquisitionAttempts}; " +
                    $"Elapsed: {acquisitionStopwatch.Elapsed.TotalMilliseconds:0} ms. " +
                    $"Process diagnostics: {ownerProcessDiagnostics}");
            }

            Assert.NotNull(exclusiveLease);
        }
        finally
        {
            if (ownerProcess is not null)
            {
                await TerminateProcessAsync(
                    ownerProcess);

                ownerProcess.Dispose();
            }

            if (exclusiveLease is not null)
            {
                await exclusiveLease.DisposeAsync();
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
    /// Verifies that an exclusive lease held by another process prevents
    /// shared startup participation, and that process termination releases
    /// the gate for a subsequent active session.
    /// </summary>
    [Fact]
    public async Task AcquireSharedAsync_WhenAnotherProcessHoldsExclusiveLease_BlocksUntilProcessTerminates()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        string testDirectory =
            Path.Combine(
                Path.GetTempPath(),
                nameof(VaultMaintenanceProcessIntegrationTests),
                Guid.NewGuid().ToString("N"));

        string vaultRoot =
            Path.Combine(
                testDirectory,
                "vault");


        Directory.CreateDirectory(vaultRoot);

        ProcessHostClient? ownerProcess = null;

        try
        {
            using ServiceProvider serviceProvider =
                CreateInfrastructureServiceProvider(vaultRoot);

            IVaultMaintenanceCoordinator coordinator =
                serviceProvider.GetRequiredService<
                    IVaultMaintenanceCoordinator>();

            ownerProcess =
                StartMaintenanceProcess(
                    vaultRoot,
                    "exclusive");

            await ownerProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(ownerProcess.Process.HasExited);

            // Act 1: a new session must not pass the exclusive gate.
            using var cancellationTokenSource =
                new CancellationTokenSource(
                    ContentionObservationDelay);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                async () =>
                    await coordinator.AcquireSharedAsync(
                        cancellationTokenSource.Token));

            // Act 2: terminate the exclusive owner and acquire shared
            // participation through the production coordinator.
            ownerProcess.Process.Kill(
                entireProcessTree: true);

            await ownerProcess.Process.WaitForExitAsync(
                cancellationToken).WaitAsync(
                    ProcessCleanupTimeout,
                    cancellationToken);

            await using IAsyncDisposable sharedLease =
                await coordinator.AcquireSharedAsync(
                    cancellationToken).WaitAsync(
                    AcquisitionTimeout,
                    cancellationToken);

            // Assert
            IAsyncDisposable? exclusiveLease =
                await coordinator.TryAcquireExclusiveAsync(
                    cancellationToken);

            Assert.Null(exclusiveLease);
        }
        finally
        {
            if (ownerProcess is not null)
            {
                await TerminateProcessAsync(
                    ownerProcess);

                ownerProcess.Dispose();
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
    /// Verifies that two independent processes can hold shared active-use
    /// leases simultaneously and that exclusive maintenance remains blocked
    /// until the final shared owner terminates.
    /// </summary>
    [Fact]
    public async Task AcquireSharedAsync_WhenTwoIndependentProcessesHoldSharedLeases_AllowsConcurrentOwnership()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        string testDirectory =
            Path.Combine(
                Path.GetTempPath(),
                nameof(VaultMaintenanceProcessIntegrationTests),
                Guid.NewGuid().ToString("N"));

        string vaultRoot =
            Path.Combine(
                testDirectory,
                "vault");

        Directory.CreateDirectory(vaultRoot);

        ProcessHostClient? firstSharedProcess = null;
        ProcessHostClient? secondSharedProcess = null;
        IAsyncDisposable? exclusiveLease = null;

        try
        {
            using ServiceProvider serviceProvider =
                CreateInfrastructureServiceProvider(vaultRoot);

            IVaultMaintenanceCoordinator coordinator =
                serviceProvider.GetRequiredService<
                    IVaultMaintenanceCoordinator>();

            // Process A acquires the first shared OS handle.
            firstSharedProcess =
                StartMaintenanceProcess(
                    vaultRoot,
                    "shared");

            await firstSharedProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(firstSharedProcess.Process.HasExited);

            // Process B must independently acquire a second shared handle
            // against the exact same vault coordination resource.
            secondSharedProcess =
                StartMaintenanceProcess(
                    vaultRoot,
                    "shared");

            await secondSharedProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(secondSharedProcess.Process.HasExited);

            // Neither shared process may be excluded by the other.
            // Exclusive ownership must remain unavailable while both live.
            IAsyncDisposable? blockedExclusiveLease =
                await coordinator.TryAcquireExclusiveAsync(
                    cancellationToken);

            Assert.Null(blockedExclusiveLease);

            // Releasing the first process must not grant exclusive ownership
            // while the second independent process still holds its handle.
            firstSharedProcess.Process.Kill(
                entireProcessTree: true);

            await firstSharedProcess.Process.WaitForExitAsync(
                cancellationToken).WaitAsync(
                    ProcessCleanupTimeout,
                    cancellationToken);

            IAsyncDisposable? stillBlockedExclusiveLease =
                await coordinator.TryAcquireExclusiveAsync(
                    cancellationToken);

            Assert.Null(stillBlockedExclusiveLease);

            // After the final shared owner terminates, exclusive ownership
            // must become available through the production coordinator.
            secondSharedProcess.Process.Kill(
                entireProcessTree: true);

            await secondSharedProcess.Process.WaitForExitAsync(
                cancellationToken).WaitAsync(
                    ProcessCleanupTimeout,
                    cancellationToken);

            DateTimeOffset acquisitionDeadline =
                DateTimeOffset.UtcNow + AcquisitionTimeout;

            while (exclusiveLease is null &&
                   DateTimeOffset.UtcNow < acquisitionDeadline)
            {
                exclusiveLease =
                    await coordinator.TryAcquireExclusiveAsync(
                        cancellationToken);

                if (exclusiveLease is null)
                {
                    await Task.Delay(
                        TimeSpan.FromMilliseconds(50),
                        cancellationToken);
                }
            }

            Assert.NotNull(exclusiveLease);

            // Releasing exclusive ownership must permit normal shared use
            // again, while the newly acquired shared lease blocks exclusive use.
            await exclusiveLease.DisposeAsync();
            exclusiveLease = null;

            await using IAsyncDisposable reacquiredSharedLease =
                await coordinator.AcquireSharedAsync(
                    cancellationToken);

            IAsyncDisposable? blockedByReacquiredSharedLease =
                await coordinator.TryAcquireExclusiveAsync(
                    cancellationToken);

            Assert.Null(blockedByReacquiredSharedLease);
        }
        finally
        {
            if (exclusiveLease is not null)
            {
                await exclusiveLease.DisposeAsync();
            }

            if (firstSharedProcess is not null)
            {
                await TerminateProcessAsync(
                    firstSharedProcess);

                firstSharedProcess.Dispose();
            }

            if (secondSharedProcess is not null)
            {
                await TerminateProcessAsync(
                    secondSharedProcess);

                secondSharedProcess.Dispose();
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
    /// Creates an Infrastructure service provider using production
    /// registrations and the supplied isolated vault root.
    /// </summary>
    /// <param name="vaultRoot">
    /// The configured vault root.
    /// </param>
    /// <returns>
    /// A service provider containing the production maintenance coordinator.
    /// </returns>
    private static ServiceProvider CreateInfrastructureServiceProvider(
        string vaultRoot)
    {
        var services =
            new ServiceCollection();

        services.AddSingleton(
            new DeskVaultDataPaths(vaultRoot));

        services.AddInfrastructure(
            new ConfigurationBuilder().Build());

        return services.BuildServiceProvider(
            validateScopes: true);
    }

    /// <summary>
    /// Starts the process host to acquire and hold a production
    /// vault-maintenance lease using the shared standard-stream protocol.
    /// </summary>
    private static ProcessHostClient StartMaintenanceProcess(
        string vaultRoot,
        string leaseMode)
    {
        return ProcessHostClient.StartInDirectory(
            ResolveProcessHostAssemblyPath(),
            vaultRoot,
            "maintenance-hold",
            vaultRoot,
            leaseMode);
    }

    /// <summary>
    /// Locates the process-host build output using the integration
    /// project's active configuration and target framework.
    /// </summary>
    /// <returns>
    /// The absolute process-host assembly path.
    /// </returns>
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
    /// Requests graceful release through the process-host protocol and
    /// forcibly terminates the child only when graceful shutdown times out.
    /// </summary>
    private static async Task TerminateProcessAsync(
        ProcessHostClient processHostClient)
    {
        ArgumentNullException.ThrowIfNull(processHostClient);

        System.Diagnostics.Process process =
            processHostClient.Process;

        if (process.HasExited)
        {
            return;
        }

        try
        {
            await processHostClient.RequestReleaseAsync();

            await process.WaitForExitAsync().WaitAsync(
                ProcessCleanupTimeout);
        }
        catch (TimeoutException)
        {
            // Continue with forced termination after the bounded grace period.
        }
        catch (IOException)
        {
            // The release pipe may be unavailable; use forced termination.
        }
        catch (InvalidOperationException)
        {
            // The child may have exited while release was being requested.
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

            await process.WaitForExitAsync().WaitAsync(
                ProcessCleanupTimeout);
        }
    }
}
