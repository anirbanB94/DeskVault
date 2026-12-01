using DeskVault.Application.Interfaces;
using DeskVault.Infrastructure;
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
                    $"The production coordinator process failed with {failureType}.");
            }

            if (File.Exists(readyFilePath))
            {
                return;
            }

            if (ownerProcess.HasExited)
            {
                throw new InvalidOperationException(
                    $"The production coordinator process exited before acquiring its lease. Exit code: {ownerProcess.ExitCode}.");
            }

            await Task.Delay(
                TimeSpan.FromMilliseconds(50),
                cancellationToken);
        }

        throw new TimeoutException(
            "The production coordinator process did not acquire its lease within the readiness timeout.");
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
}
