using System.Diagnostics;

namespace DeskVault.Tests.ProcessHosting;

/// <summary>
/// Executes one-shot child processes with bounded execution, termination,
/// and redirected-output completion windows.
/// </summary>
internal static class BoundedProcessRunner
{
    /// <summary>
    /// Runs a one-shot command synchronously while using asynchronous process
    /// waiting and concurrent redirected-output draining internally.
    /// The workspace retains the process owner until cleanup is verified.
    /// </summary>
    /// <param name="workspace">The workspace that must remain until process cleanup completes.</param>
    /// <param name="startInfo">The command and redirected process configuration.</param>
    /// <param name="executionTimeout">The maximum time allowed for normal command execution.</param>
    /// <param name="terminationTimeout">The maximum time allowed for process termination and redirected-output completion.</param>
    /// <returns>The process exit code and captured standard output and error.</returns>
    /// <exception cref="ArgumentNullException">The workspace or process start information is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">A supplied timeout is not positive.</exception>
    /// <exception cref="ArgumentException">The process does not redirect both standard output and standard error, or requests shell execution.</exception>
    /// <exception cref="BoundedProcessException">The command fails to start, exceeds a bound, or cannot complete cleanup.</exception>
    public static BoundedProcessResult Run(
        TemporaryTestWorkspace workspace,
        ProcessStartInfo startInfo,
        TimeSpan executionTimeout,
        TimeSpan terminationTimeout)
    {
        return RunAsync(
                workspace,
                startInfo,
                executionTimeout,
                terminationTimeout,
                terminateProcessTreeAsync: null)
            .GetAwaiter()
            .GetResult();
    }

    /// <summary>
    /// Runs a one-shot command with an injectable termination strategy.
    /// The strategy overload is an internal deterministic test seam.
    /// </summary>
    /// <param name="workspace">The workspace that must remain until process cleanup completes.</param>
    /// <param name="startInfo">The command and redirected process configuration.</param>
    /// <param name="executionTimeout">The maximum time allowed for normal command execution.</param>
    /// <param name="terminationTimeout">The maximum time allowed for process termination and redirected-output completion.</param>
    /// <param name="terminateProcessTreeAsync">The process-tree termination strategy used by deterministic lifecycle tests.</param>
    /// <returns>The process exit code and captured standard output and error.</returns>
    internal static BoundedProcessResult Run(
        TemporaryTestWorkspace workspace,
        ProcessStartInfo startInfo,
        TimeSpan executionTimeout,
        TimeSpan terminationTimeout,
        Func<Process, Task> terminateProcessTreeAsync)
    {
        ArgumentNullException.ThrowIfNull(terminateProcessTreeAsync);

        return RunAsync(
                workspace,
                startInfo,
                executionTimeout,
                terminationTimeout,
                terminateProcessTreeAsync)
            .GetAwaiter()
            .GetResult();
    }

    /// <summary>
    /// Runs a one-shot command, drains both redirected streams concurrently,
    /// and retains a retryable cleanup owner until process exit and stream
    /// completion have been verified.
    /// </summary>
    private static async Task<BoundedProcessResult> RunAsync(
        TemporaryTestWorkspace workspace,
        ProcessStartInfo startInfo,
        TimeSpan executionTimeout,
        TimeSpan terminationTimeout,
        Func<Process, Task>? terminateProcessTreeAsync)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentNullException.ThrowIfNull(startInfo);

        ValidateTimeout(
            executionTimeout,
            nameof(executionTimeout));

        ValidateTimeout(
            terminationTimeout,
            nameof(terminationTimeout));

        if (startInfo.UseShellExecute)
        {
            throw new ArgumentException(
                "A bounded child process must not use shell execution.",
                nameof(startInfo));
        }

        if (!startInfo.RedirectStandardOutput ||
            !startInfo.RedirectStandardError)
        {
            throw new ArgumentException(
                "A bounded child process must redirect both standard output and standard error.",
                nameof(startInfo));
        }

        var process =
            new Process
            {
                StartInfo = startInfo
            };

        bool processStarted = false;
        bool processDisposed = false;

        int? processId = null;
        int? exitCode = null;

        Task<string>? standardOutputDrainTask = null;
        Task<string>? standardErrorDrainTask = null;

        BoundedProcessResult? result = null;
        Exception? operationFailure = null;

        /// <summary>
        /// Starts any redirected-stream drain that has not already been started.
        /// This also permits a later workspace cleanup attempt to retry a
        /// drain-start operation that previously failed.
        /// </summary>
        void EnsureOutputDrainsStarted()
        {
            if (!processStarted)
            {
                return;
            }

            standardOutputDrainTask ??=
                process.StandardOutput.ReadToEndAsync();

            standardErrorDrainTask ??=
                process.StandardError.ReadToEndAsync();
        }

        /// <summary>
        /// Returns the remaining portion of the current bounded cleanup window.
        /// </summary>
        TimeSpan GetRemainingTerminationTime(Stopwatch stopwatch)
        {
            TimeSpan remaining =
                terminationTimeout - stopwatch.Elapsed;

            if (remaining <= TimeSpan.Zero)
            {
                throw new TimeoutException(
                    "The combined process-termination and output-drain window expired.");
            }

            return remaining;
        }

        /// <summary>
        /// Terminates the process tree when necessary, verifies root-process
        /// exit and both output-drain completions, and only then disposes the
        /// process handle. A failed attempt leaves this callback retryable.
        /// </summary>
        async Task CleanupAsync()
        {
            if (processDisposed)
            {
                return;
            }

            if (!processStarted)
            {
                process.Dispose();
                processDisposed = true;
                return;
            }

            Stopwatch cleanupStopwatch = Stopwatch.StartNew();

            if (!process.HasExited)
            {
                try
                {
                    if (terminateProcessTreeAsync is null)
                    {
                        process.Kill(
                            entireProcessTree: true);
                    }
                    else
                    {
                        await terminateProcessTreeAsync(process)
                            .WaitAsync(
                                GetRemainingTerminationTime(cleanupStopwatch))
                            .ConfigureAwait(false);
                    }
                }
                catch (InvalidOperationException) when (process.HasExited)
                {
                    // The process exited between the state check and termination.
                }
            }

            if (!process.HasExited)
            {
                await process.WaitForExitAsync()
                    .WaitAsync(
                        GetRemainingTerminationTime(cleanupStopwatch))
                    .ConfigureAwait(false);
            }

            if (!process.HasExited)
            {
                throw new InvalidOperationException(
                    $"The one-shot process {processId} did not exit after process-tree termination.");
            }

            // A missing drain is retried while this owner still retains the
            // underlying process and its redirected streams.
            EnsureOutputDrainsStarted();

            Task<string> standardOutputTask =
                standardOutputDrainTask ??
                throw new InvalidOperationException(
                    "The standard-output drain could not be started.");

            Task<string> standardErrorTask =
                standardErrorDrainTask ??
                throw new InvalidOperationException(
                    "The standard-error drain could not be started.");

            Task outputDrains =
                Task.WhenAll(
                    standardOutputTask,
                    standardErrorTask);

            Exception? outputDrainFailure = null;

            try
            {
                await outputDrains
                    .WaitAsync(
                        GetRemainingTerminationTime(cleanupStopwatch))
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                standardOutputTask.IsCompleted &&
                standardErrorTask.IsCompleted)
            {
                // Faulted drain tasks are still completed. Retain their
                // failure, but release the process handle only after both
                // tasks have reached a terminal state.
                outputDrainFailure = exception;
            }

            if (!process.HasExited ||
                !standardOutputTask.IsCompleted ||
                !standardErrorTask.IsCompleted)
            {
                throw new InvalidOperationException(
                    "The one-shot process handle cannot be disposed before process exit and both output-drain completions are verified.");
            }

            exitCode = process.ExitCode;

            process.Dispose();
            processDisposed = true;

            if (outputDrainFailure is not null)
            {
                throw new AggregateException(
                    "The process exited and its streams completed, but one or more output drains failed.",
                    outputDrainFailure);
            }
        }

        // Register ownership before Process.Start so even a startup or
        // subsequent cleanup failure cannot lose the process cleanup callback.
        workspace.RegisterCleanupPrerequisite(CleanupAsync);

        try
        {
            processStarted = process.Start();

            if (!processStarted)
            {
                throw new InvalidOperationException(
                    "The operating system did not start the requested child process.");
            }

            processId = process.Id;

            // Start both reads before waiting for exit so neither redirected
            // pipe can fill and block the child process.
            EnsureOutputDrainsStarted();

            await process.WaitForExitAsync()
                .WaitAsync(executionTimeout)
                .ConfigureAwait(false);

            await Task.WhenAll(
                    standardOutputDrainTask ??
                        throw new InvalidOperationException("Standard output draining was not started."),
                    standardErrorDrainTask ??
                        throw new InvalidOperationException("Standard error draining was not started."))
                .WaitAsync(terminationTimeout)
                .ConfigureAwait(false);

            exitCode = process.ExitCode;

            result =
                new BoundedProcessResult(
                    exitCode.Value,
                    standardOutputDrainTask.Result,
                    standardErrorDrainTask.Result);
        }
        catch (TimeoutException exception)
        {
            operationFailure =
                new TimeoutException(
                    $"The command did not complete within its {executionTimeout} execution or {terminationTimeout} output-drain bound.",
                    exception);
        }
        catch (Exception exception)
        {
            operationFailure = exception;
        }

        // Attempt cleanup immediately. If it fails, the same CleanupAsync
        // callback remains registered with the workspace for a later retry.
        Exception? cleanupFailure = null;

        try
        {
            await CleanupAsync().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            cleanupFailure = exception;
        }

        Exception? combinedFailure =
            operationFailure is not null && cleanupFailure is not null
                ? ReferenceEquals(operationFailure, cleanupFailure)
                    ? operationFailure
                    : new AggregateException(
                        "The one-shot operation and its cleanup both failed. The original operation failure is listed first.",
                        operationFailure,
                        cleanupFailure)
                : operationFailure ?? cleanupFailure;

        string standardOutput =
            GetCompletedOutput(standardOutputDrainTask);

        string standardError =
            GetCompletedOutput(standardErrorDrainTask);

        if (combinedFailure is not null)
        {
            throw new BoundedProcessException(
                $"The one-shot command '{startInfo.FileName}' did not complete successfully. " +
                $"Process ID: {processId?.ToString() ?? "<not started>"}. " +
                $"Exit code: {exitCode?.ToString() ?? "<unavailable>"}. " +
                $"Standard output: {standardOutput}. " +
                $"Standard error: {standardError}.",
                processId,
                exitCode,
                standardOutput,
                standardError,
                combinedFailure);
        }

        return result ??
            throw new InvalidOperationException(
                "The bounded process runner completed without a result or a recorded failure.");
    }

    /// <summary>
    /// Validates a finite positive process timeout.
    /// </summary>
    /// <param name="timeout">The timeout to validate.</param>
    /// <param name="parameterName">The associated parameter name.</param>
    private static void ValidateTimeout(
        TimeSpan timeout,
        string parameterName)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "A positive finite timeout is required.");
        }
    }

    /// <summary>
    /// Returns a completed output-drain result or a diagnostic placeholder
    /// when the stream could not be fully captured.
    /// </summary>
    /// <param name="drainTask">The redirected stream drain task.</param>
    /// <returns>The captured stream text or a diagnostic placeholder.</returns>
    private static string GetCompletedOutput(Task<string>? drainTask)
    {
        if (drainTask is null)
        {
            return "<not started>";
        }

        return drainTask.Status == TaskStatus.RanToCompletion
            ? drainTask.Result
            : "<not fully captured>";
    }
}

/// <summary>
/// Contains the exit code and captured output of a completed one-shot process.
/// </summary>
/// <param name="ExitCode">The operating-system exit code.</param>
/// <param name="StandardOutput">The captured standard output.</param>
/// <param name="StandardError">The captured standard error.</param>
internal sealed record BoundedProcessResult(
    int ExitCode,
    string StandardOutput,
    string StandardError);

/// <summary>
/// Reports a one-shot process execution or cleanup failure with process and
/// redirected-output diagnostics.
/// </summary>
internal sealed class BoundedProcessException : InvalidOperationException
{
    /// <summary>
    /// Gets the child process identifier when process startup succeeded.
    /// </summary>
    public int? ProcessId { get; }

    /// <summary>
    /// Gets the process exit code when process exit was observed.
    /// </summary>
    public int? ExitCode { get; }

    /// <summary>
    /// Gets the captured standard output or its diagnostic placeholder.
    /// </summary>
    public string StandardOutput { get; }

    /// <summary>
    /// Gets the captured standard error or its diagnostic placeholder.
    /// </summary>
    public string StandardError { get; }

    /// <summary>
    /// Initializes a diagnostic exception for a bounded process failure.
    /// </summary>
    /// <param name="message">The command and cleanup diagnostic message.</param>
    /// <param name="processId">The child process identifier, when available.</param>
    /// <param name="exitCode">The child process exit code, when available.</param>
    /// <param name="standardOutput">The captured standard output.</param>
    /// <param name="standardError">The captured standard error.</param>
    /// <param name="innerException">The original operation and/or cleanup failure.</param>
    internal BoundedProcessException(
        string message,
        int? processId,
        int? exitCode,
        string standardOutput,
        string standardError,
        Exception innerException)
        : base(message, innerException)
    {
        ProcessId = processId;
        ExitCode = exitCode;
        StandardOutput = standardOutput;
        StandardError = standardError;
    }
}