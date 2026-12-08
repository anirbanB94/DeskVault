using DeskVault.Tests.ProcessHosting;
using System.Diagnostics;

using System.Runtime.ExceptionServices;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies bounded execution, concurrent output draining, retryable process
/// ownership, and timeout termination behavior for one-shot Windows processes.
/// </summary>
[Collection(ProcessSensitiveTestCollectionDefinition.CollectionName)]
public sealed class BoundedProcessRunnerTests
{
    private static readonly TimeSpan ExecutionTimeout =
        TimeSpan.FromSeconds(10);

    private static readonly TimeSpan TerminationTimeout =
        TimeSpan.FromSeconds(5);

    /// <summary>
    /// Verifies that a successful command captures standard output and
    /// standard error while completing within the execution bound.
    /// </summary>
    [Fact]
    public async Task Run_WhenCommandSucceeds_CapturesBothOutputStreams()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(BoundedProcessRunnerTests));

        ProcessStartInfo startInfo =
            CreateCommandStartInfo(
                "/c echo bounded-runner-output & echo bounded-runner-error 1>&2");

        // Act
        BoundedProcessResult result =
            BoundedProcessRunner.Run(
                workspace,
                startInfo,
                ExecutionTimeout,
                TerminationTimeout);

        // Assert
        Assert.Equal(0, result.ExitCode);

        Assert.Contains(
            "bounded-runner-output",
            result.StandardOutput,
            StringComparison.OrdinalIgnoreCase);

        Assert.Contains(
            "bounded-runner-error",
            result.StandardError,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that a command exceeding its execution window is terminated
    /// and reported with its process identifier and captured stream diagnostics.
    /// </summary>
    [Fact]
    public async Task Run_WhenCommandExceedsExecutionTimeout_TerminatesWithinCleanupBound()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(BoundedProcessRunnerTests));

        ProcessStartInfo startInfo =
            CreateCommandStartInfo(
                "/c ping 127.0.0.1 -n 31 > nul");

        // Act
        BoundedProcessException exception =
            Assert.Throws<BoundedProcessException>(
                () => BoundedProcessRunner.Run(
                    workspace,
                    startInfo,
                    TimeSpan.FromMilliseconds(250),
                    TerminationTimeout));

        // Assert
        Assert.True(exception.ProcessId is > 0);

        Assert.IsType<TimeoutException>(
            exception.InnerException);

        Assert.Contains(
            "did not complete within",
            exception.InnerException!.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.NotNull(exception.StandardOutput);
        Assert.NotNull(exception.StandardError);
    }

    /// <summary>
    /// Verifies that a timed-out root process and its known child process
    /// are both terminated by process-tree cleanup.
    /// </summary>
    [Fact]
    public async Task Run_WhenExecutionTimesOut_TerminatesDescendantProcessTree()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(BoundedProcessRunnerTests));

        string powerShellPath =
            Path.Combine(
                Environment.SystemDirectory,
                "WindowsPowerShell",
                "v1.0",
                "powershell.exe");

        Assert.True(
            File.Exists(powerShellPath),
            $"Windows PowerShell was not found at the expected path: {powerShellPath}");

        // Start-Process creates a real child process. Its long-running ping
        // command ensures that the child remains alive when the root times out.
        string command =
            "$child = Start-Process " +
            "-FilePath \"$env:SystemRoot\\System32\\ping.exe\" " +
            "-ArgumentList '127.0.0.1 -n 300' " +
            "-PassThru -WindowStyle Hidden; " +
            "Write-Output ('DESCENDANT_PID=' + $child.Id); " +
            "Start-Sleep -Seconds 120";

        var startInfo =
            new ProcessStartInfo
            {
                FileName = powerShellPath,
                WorkingDirectory = workspace.RootDirectory,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

        startInfo.ArgumentList.Add("-NoProfile");
        startInfo.ArgumentList.Add("-NonInteractive");
        startInfo.ArgumentList.Add("-Command");
        startInfo.ArgumentList.Add(command);

        Process? descendantProcess = null;
        Exception? testFailure = null;
        Exception? cleanupFailure = null;

        try
        {
            // Act: the root process must time out and undergo tree termination.
            BoundedProcessException exception =
                Assert.Throws<BoundedProcessException>(
                    () => BoundedProcessRunner.Run(
                        workspace,
                        startInfo,
                        TimeSpan.FromSeconds(10),
                        TerminationTimeout));

            // Assert: the runner reports the root process and its timeout.
            int rootProcessId =
                exception.ProcessId ??
                throw new Xunit.Sdk.XunitException(
                    "The timed-out root process did not expose its process identifier.");

            Assert.True(rootProcessId > 0);

            Assert.IsType<TimeoutException>(
                exception.InnerException);

            // Extract the child PID without runtime regular-expression generation.
            const string descendantPrefix = "DESCENDANT_PID=";

            string standardOutput = exception.StandardOutput;

            int markerIndex =
                standardOutput.IndexOf(
                    descendantPrefix,
                    StringComparison.Ordinal);

            Assert.True(
                markerIndex >= 0,
                $"The root process did not report its child PID. Captured output: {standardOutput}");

            int processIdStart =
                markerIndex + descendantPrefix.Length;

            int processIdEnd = processIdStart;

            while (processIdEnd < standardOutput.Length &&
                   standardOutput[processIdEnd] >= '0' &&
                   standardOutput[processIdEnd] <= '9')
            {
                processIdEnd++;
            }

            Assert.True(
                processIdEnd > processIdStart,
                $"The child PID marker did not contain a numeric process identifier. Captured output: {standardOutput}");

            bool processIdParsed =
                int.TryParse(
                    standardOutput.AsSpan(
                        processIdStart,
                        processIdEnd - processIdStart),
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out int descendantProcessId);

            Assert.True(
                processIdParsed,
                "The reported descendant PID was not a valid process identifier.");

            Assert.True(
                descendantProcessId > 0,
                "The reported descendant PID must be positive.");

            Assert.NotEqual(
                rootProcessId,
                descendantProcessId);

            // Open a handle to the child when it is still present.
            try
            {
                descendantProcess =
                    Process.GetProcessById(descendantProcessId);
            }
            catch (ArgumentException)
            {
                // The child no longer exists, which is already an exit result.
            }

            bool descendantExited = descendantProcess is null;

            if (descendantProcess is not null)
            {
                try
                {
                    await descendantProcess.WaitForExitAsync(
                            TestContext.Current.CancellationToken)
                        .WaitAsync(
                            TimeSpan.FromSeconds(5),
                            TestContext.Current.CancellationToken);
                }
                catch (TimeoutException)
                {
                    // The independent observation window expired.
                }

                descendantExited = descendantProcess.HasExited;
            }

            Assert.True(
                descendantExited,
                $"The child process {descendantProcessId} remained alive after root process-tree termination.");
        }
        catch (Exception exception)
        {
            // Retain the original test failure while bounded cleanup proceeds.
            testFailure = exception;
        }
        finally
        {
            if (descendantProcess is not null)
            {
                try
                {
                    if (!descendantProcess.HasExited)
                    {
                        try
                        {
                            descendantProcess.Kill(
                                entireProcessTree: true);
                        }
                        catch (InvalidOperationException) when (
                            descendantProcess.HasExited)
                        {
                            // The child exited between the state check and kill.
                        }

                        bool exitedWithinCleanupBound =
                            descendantProcess.WaitForExit(
                                (int)TerminationTimeout.TotalMilliseconds);

                        if (!exitedWithinCleanupBound)
                        {
                            cleanupFailure =
                                new TimeoutException(
                                    $"The descendant process {descendantProcess.Id} did not exit within {TerminationTimeout} during final cleanup.");
                        }
                    }
                }
                catch (Exception exception)
                {
                    // Never throw from finally and hide an earlier test failure.
                    cleanupFailure = exception;
                }

                try
                {
                    descendantProcess.Dispose();
                }
                catch (Exception exception)
                {
                    cleanupFailure =
                        cleanupFailure is null
                            ? exception
                            : new AggregateException(
                                "Descendant termination and process-handle disposal both failed.",
                                cleanupFailure,
                                exception);
                }
            }
        }

        if (testFailure is not null &&
            cleanupFailure is not null)
        {
            throw new AggregateException(
                "The descendant-termination test and its final cleanup both failed. The original test failure is listed first.",
                testFailure,
                cleanupFailure);
        }

        if (testFailure is not null)
        {
            ExceptionDispatchInfo.Capture(testFailure).Throw();
        }

        if (cleanupFailure is not null)
        {
            ExceptionDispatchInfo.Capture(cleanupFailure).Throw();
        }
    }

    /// <summary>
    /// Verifies that a failed process-tree termination keeps the process owner
    /// registered with the workspace, blocks deletion, and permits a later retry.
    /// </summary>
    [Fact]
    public async Task Run_WhenTerminationFails_WorkspaceCleanupRetainsOwnerAndRetriesBeforeDeletion()
    {
        // Arrange
        TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(BoundedProcessRunnerTests));

        int terminationAttempts = 0;
        Process? ownedProcess = null;

        try
        {
            ProcessStartInfo startInfo =
                CreateCommandStartInfo(
                    "/c ping 127.0.0.1 -n 31 > nul");

            // Act 1: the runner's initial cleanup attempt is deliberately failed.
            BoundedProcessException exception =
                Assert.Throws<BoundedProcessException>(
                    () => BoundedProcessRunner.Run(
                        workspace,
                        startInfo,
                        TimeSpan.FromMilliseconds(250),
                        TerminationTimeout,
                        process =>
                        {
                            ownedProcess = process;
                            terminationAttempts++;

                            if (terminationAttempts < 3)
                            {
                                throw new InvalidOperationException(
                                    "Simulated process-tree termination failure.");
                            }

                            process.Kill(entireProcessTree: true);

                            return Task.CompletedTask;
                        }));

            // Assert 1: the operation failure and cleanup failure are both retained.
            AggregateException operationAndCleanupFailure =
                Assert.IsType<AggregateException>(
                    exception.InnerException);

            Assert.IsType<TimeoutException>(
                operationAndCleanupFailure.InnerExceptions[0]);

            Assert.Contains(
                "Simulated process-tree termination failure",
                operationAndCleanupFailure.InnerExceptions[1].Message,
                StringComparison.Ordinal);

            Assert.NotNull(ownedProcess);
            Assert.True(exception.ProcessId is > 0);
            Assert.Equal(1, terminationAttempts);
            Assert.False(ownedProcess!.HasExited);

            // Act 2: the first workspace-disposal attempt must remain blocked.
            AggregateException workspaceCleanupFailure =
                await Assert.ThrowsAsync<AggregateException>(
                    () => workspace.DisposeAsync().AsTask());

            // Assert 2: the unresolved owner remains registered and the directory remains.
            Assert.Single(workspaceCleanupFailure.InnerExceptions);
            Assert.Equal(2, terminationAttempts);
            Assert.False(ownedProcess.HasExited);
            Assert.True(Directory.Exists(workspace.RootDirectory));

            // Act 3: a later disposal retries the same process owner.
            await workspace.DisposeAsync();

            // Assert 3: the process has been terminated and its workspace removed.
            Assert.Equal(3, terminationAttempts);
            Assert.False(Directory.Exists(workspace.RootDirectory));
        }
        finally
        {
            // Keep the test process and temporary directory bounded even if an
            // assertion fails before the explicit retry sequence completes.
            for (int attempt = 0;
                 attempt < 3 && Directory.Exists(workspace.RootDirectory);
                 attempt++)
            {
                try
                {
                    await workspace.DisposeAsync();
                }
                catch (Exception) when (attempt < 2)
                {
                    // The injected strategy deliberately fails its first two attempts.
                }
            }
        }
    }

    /// <summary>
    /// Creates a redirected command-processor invocation for one-shot tests.
    /// </summary>
    /// <param name="arguments">The command-processor arguments.</param>
    /// <returns>A process configuration with both output streams redirected.</returns>
    private static ProcessStartInfo CreateCommandStartInfo(string arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(arguments);

        return new ProcessStartInfo
        {
            FileName =
                Path.Combine(
                    Environment.SystemDirectory,
                    "cmd.exe"),

            Arguments = arguments,

            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
    }
}
