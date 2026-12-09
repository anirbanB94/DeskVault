using System.Diagnostics;
using System.Text;

namespace DeskVault.Tests.ProcessHosting;

/// <summary>
/// Starts the DeskVault test process host and handles its standard-stream
/// readiness, diagnostics, and graceful-release protocol.
/// </summary>
internal sealed class ProcessHostClient : IDisposable, IAsyncDisposable
{
    private const string ReadySignal = "READY";
    private const string ReleaseCommand = "RELEASE";
    private const int MaximumDiagnosticCharacters = 4096;

    private static readonly TimeSpan DefaultGracefulShutdownTimeout =
        TimeSpan.FromSeconds(5);

    private static readonly TimeSpan DefaultTerminationTimeout =
        TimeSpan.FromSeconds(5);

    private bool _disposed;

    private readonly Process _process;
    private readonly TaskCompletionSource<string?> _firstStandardOutputLine =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource<string?> _secondStandardOutputLine =
        new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly Task _standardOutputDrainTask;
    private readonly Task _standardErrorDrainTask;
    private readonly BoundedDiagnosticBuffer _additionalStandardOutput =
        new(MaximumDiagnosticCharacters);
    private readonly BoundedDiagnosticBuffer _standardError =
        new(MaximumDiagnosticCharacters);

    /// <summary>
    /// Gets the underlying process for scenario-specific assertions and
    /// deliberate abrupt-termination tests. Lifecycle policy remains with the caller.
    /// </summary>
    public Process Process => _process;

    /// <summary>
    /// Gets a value indicating whether process exit and both redirected
    /// output drains have been verified and the process handle released.
    /// </summary>
    internal bool HasCompletedShutdownAndOutputDrain => _disposed;

    private ProcessHostClient(Process process)
    {
        _process = process;
        _standardOutputDrainTask = DrainStandardOutputAsync();
        _standardErrorDrainTask = DrainStandardErrorAsync();
    }

    /// <summary>
    /// Starts the managed process host with redirected standard input,
    /// output, and error streams using the host assembly directory as its working directory.
    /// </summary>
    /// <param name="hostAssemblyPath">Absolute path to the built process-host assembly.</param>
    /// <param name="command">The process-host operation to execute.</param>
    /// <param name="arguments">Command-specific arguments.</param>
    /// <returns>A client that owns the started <see cref="Process"/> handle.</returns>
    public static ProcessHostClient Start(
        string hostAssemblyPath,
        string command,
        params string[] arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostAssemblyPath);

        string workingDirectory =
            Path.GetDirectoryName(hostAssemblyPath)
            ?? Environment.CurrentDirectory;

        return StartCore(
            hostAssemblyPath,
            workingDirectory,
            command,
            arguments);
    }

    /// <summary>
    /// Starts the managed process host using an explicit working directory.
    /// </summary>
    /// <param name="hostAssemblyPath">Absolute path to the built process-host assembly.</param>
    /// <param name="workingDirectory">Working directory for the child process.</param>
    /// <param name="command">The process-host operation to execute.</param>
    /// <param name="arguments">Command-specific arguments.</param>
    /// <returns>A client that owns the started <see cref="Process"/> handle.</returns>
    public static ProcessHostClient StartInDirectory(
        string hostAssemblyPath,
        string workingDirectory,
        string command,
        params string[] arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);

        return StartCore(
            hostAssemblyPath,
            workingDirectory,
            command,
            arguments);
    }

    /// <summary>
    /// Creates the redirected process and starts the asynchronous stdout
    /// and stderr drains before the caller begins waiting for readiness.
    /// </summary>
    private static ProcessHostClient StartCore(
        string hostAssemblyPath,
        string workingDirectory,
        string command,
        string[] arguments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(hostAssemblyPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(workingDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(command);
        ArgumentNullException.ThrowIfNull(arguments);

        if (!File.Exists(hostAssemblyPath))
        {
            throw new FileNotFoundException(
                "The managed process-host assembly was not found.",
                hostAssemblyPath);
        }

        if (!Directory.Exists(workingDirectory))
        {
            throw new DirectoryNotFoundException(
                "The managed process-host working directory was not found.");
        }

        string dotnetHost =
            Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") is { Length: > 0 } configuredHost
                ? configuredHost
                : "dotnet";

        var startInfo = new ProcessStartInfo
        {
            FileName = dotnetHost,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workingDirectory,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };

        startInfo.ArgumentList.Add(hostAssemblyPath);
        startInfo.ArgumentList.Add(command);

        foreach (string argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }

        Process process =
            Process.Start(startInfo)
            ?? throw new InvalidOperationException(
                "The managed process host could not be started.");

        return new ProcessHostClient(process);
    }
    /// <summary>
    /// Waits for the child to emit the exact readiness protocol message.
    /// An early exit, unexpected stdout message, or timeout is reported explicitly.
    /// </summary>
    /// <param name="timeout">Maximum time allowed for readiness.</param>
    /// <param name="cancellationToken">Cancels the readiness wait.</param>
    public async Task WaitForReadyAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (timeout > TimeSpan.Zero)
        {
            Task exitTask = _process.WaitForExitAsync(cancellationToken);
            Task timeoutTask = Task.Delay(timeout, cancellationToken);

            Task completedTask =
                await Task.WhenAny(
                    _firstStandardOutputLine.Task,
                    exitTask,
                    timeoutTask).WaitAsync(
                        cancellationToken).ConfigureAwait(false);

            if (completedTask == _firstStandardOutputLine.Task)
            {
                string? line =
                    await _firstStandardOutputLine.Task.ConfigureAwait(false);

                if (string.Equals(
                        line,
                        ReadySignal,
                        StringComparison.Ordinal))
                {
                    return;
                }

                if (line is null && _process.HasExited)
                {
                    await Task.WhenAll(
                        _standardOutputDrainTask,
                        _standardErrorDrainTask).ConfigureAwait(false);
                }

                string processState =
                    _process.HasExited
                        ? $"Exit code: {_process.ExitCode}."
                        : "The process remained alive after closing stdout.";

                throw new InvalidOperationException(
                    $"The process host did not emit a valid readiness response " +
                    $"(received: '{line ?? "<end-of-stream>"}'). {processState} {GetDiagnostics()}");
            }

            if (completedTask == exitTask)
            {
                await Task.WhenAll(
                    _standardOutputDrainTask,
                    _standardErrorDrainTask).ConfigureAwait(false);

                throw new InvalidOperationException(
                    $"The process host exited before signaling readiness. " +
                    $"Exit code: {_process.ExitCode}. {GetDiagnostics()}");
            }

            cancellationToken.ThrowIfCancellationRequested();

            throw new TimeoutException(
                $"The process host (PID {_process.Id}) did not emit {ReadySignal} " +
                $"within {timeout.TotalSeconds:0.###} seconds. {GetDiagnostics()}");
        }

        throw new ArgumentOutOfRangeException(nameof(timeout));
    }

    /// <summary>
    /// Waits for the second stdout line and requires it to be the exact
    /// readiness signal. This supports process-host operations that first
    /// pause at a checkpoint and subsequently report completed admission.
    /// </summary>
    /// <param name="timeout">Maximum time allowed for the additional readiness signal.</param>
    /// <param name="cancellationToken">Cancels the readiness wait.</param>
    public async Task WaitForAdditionalReadyAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(timeout, TimeSpan.Zero);

        Task exitTask = _process.WaitForExitAsync(cancellationToken);
        Task timeoutTask = Task.Delay(timeout, cancellationToken);

        Task completedTask =
            await Task.WhenAny(
                _secondStandardOutputLine.Task,
                exitTask,
                timeoutTask).WaitAsync(
                    cancellationToken).ConfigureAwait(false);

        if (completedTask == _secondStandardOutputLine.Task)
        {
            string? line =
                await _secondStandardOutputLine.Task.ConfigureAwait(false);

            if (string.Equals(
                    line,
                    ReadySignal,
                    StringComparison.Ordinal))
            {
                return;
            }

            if (line is null && _process.HasExited)
            {
                await Task.WhenAll(
                    _standardOutputDrainTask,
                    _standardErrorDrainTask).ConfigureAwait(false);
            }

            string processState =
                _process.HasExited
                    ? $"Exit code: {_process.ExitCode}."
                    : "The process remained alive after closing stdout.";

            throw new InvalidOperationException(
                $"The process host did not emit the additional readiness response " +
                $"(received: '{line ?? "<end-of-stream>"}'). {processState} {GetDiagnostics()}");
        }

        if (completedTask == exitTask)
        {
            await Task.WhenAll(
                _standardOutputDrainTask,
                _standardErrorDrainTask).ConfigureAwait(false);

            throw new InvalidOperationException(
                "The process host exited before emitting its additional readiness response. " +
                $"Exit code: {_process.ExitCode}. {GetDiagnostics()}");
        }

        cancellationToken.ThrowIfCancellationRequested();

        throw new TimeoutException(
            $"The process host (PID {_process.Id}) did not emit the additional " +
            $"readiness signal within {timeout.TotalSeconds:0.###} seconds. {GetDiagnostics()}");
    }

    /// <summary>
    /// Sends the exact graceful-release command over redirected stdin.
    /// This method does not wait for process termination or impose cleanup policy.
    /// </summary>
    public async Task RequestReleaseAsync()
    {
        if (_process.HasExited)
        {
            return;
        }

        await _process.StandardInput.WriteLineAsync(
            ReleaseCommand).ConfigureAwait(false);
        await _process.StandardInput.FlushAsync().ConfigureAwait(false);
    }

    /// <summary>
    /// Continuously drains stdout so redirected-pipe backpressure cannot block
    /// the child. The first line is the readiness response; later lines are retained
    /// as unexpected protocol output for diagnostics.
    /// </summary>
    private async Task DrainStandardOutputAsync()
    {
        bool isFirstLine = true;
        bool isSecondLine = true;

        try
        {
            while (await _process.StandardOutput.ReadLineAsync().ConfigureAwait(false)
                   is { } line)
            {
                if (isFirstLine)
                {
                    isFirstLine = false;
                    _firstStandardOutputLine.TrySetResult(line);
                }
                else
                {
                    if (isSecondLine)
                    {
                        isSecondLine = false;
                        _secondStandardOutputLine.TrySetResult(line);
                    }

                    _additionalStandardOutput.Append(line);
                    _additionalStandardOutput.Append(Environment.NewLine);
                }
            }

            if (isFirstLine)
            {
                _firstStandardOutputLine.TrySetResult(null);
            }

            if (isSecondLine)
            {
                _secondStandardOutputLine.TrySetResult(null);
            }
        }
        catch (Exception exception)
        {
            _firstStandardOutputLine.TrySetException(exception);
            _secondStandardOutputLine.TrySetException(exception);
        }
    }

    /// <summary>
    /// Continuously drains stderr while retaining a bounded diagnostic snapshot.
    /// The child protocol writes only stable failure stages and categories here.
    /// </summary>
    private async Task DrainStandardErrorAsync()
    {
        try
        {
            while (await _process.StandardError.ReadLineAsync().ConfigureAwait(false)
                   is { } line)
            {
                _standardError.Append(line);
                _standardError.Append(Environment.NewLine);
            }
        }
        catch (Exception exception)
        {
            _standardError.Append(
                $"Standard-error drain failed: {exception.GetType().Name}");
            _standardError.Append(Environment.NewLine);
        }
    }

    /// <summary>
    /// Waits for the child process to exit and both redirected output streams
    /// to finish within the supplied cleanup window. This supports expected
    /// early-exit protocols that do not complete the normal READY/RELEASE flow.
    /// </summary>
    /// <param name="timeout">The maximum elapsed time allowed for process exit and stream completion.</param>
    /// <param name="cancellationToken">Cancels the wait when the test operation is canceled.</param>
    /// <returns>The observed operating-system process exit code.</returns>
    public async Task<int> WaitForExitAndDrainAsync(
        TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ValidateTimeout(timeout, nameof(timeout));

        int processId = _process.Id;
        var stopwatch = System.Diagnostics.Stopwatch.StartNew();

        try
        {
            if (!_process.HasExited)
            {
                await _process.WaitForExitAsync(cancellationToken)
                    .WaitAsync(timeout, cancellationToken)
                    .ConfigureAwait(false);
            }

            TimeSpan remaining = timeout - stopwatch.Elapsed;

            bool outputDrainsAreIncomplete =
                !_standardOutputDrainTask.IsCompleted ||
                !_standardErrorDrainTask.IsCompleted;

            if (remaining <= TimeSpan.Zero &&
                outputDrainsAreIncomplete)
            {
                throw new TimeoutException(
                    "The process exited, but no cleanup time remained for its output drains.");
            }

            await WaitForOutputDrainsAsync(
                processId,
                remaining > TimeSpan.Zero
                    ? remaining
                    : TimeSpan.Zero).ConfigureAwait(false);

            return _process.ExitCode;
        }
        catch (TimeoutException exception)
        {
            throw new ProcessHostCleanupException(
                "The process host did not exit and complete its redirected output drains within the supplied cleanup window.",
                processId,
                GetDiagnostics(),
                exception);
        }
    }
    /// <summary>
    /// Waits for both redirected output streams to finish and returns
    /// the captured stderr and any unexpected extra stdout protocol lines.
    /// The caller must ensure the child process has exited first.
    /// </summary>
    internal async Task<string> GetCapturedDiagnosticsAsync()
    {
        await Task.WhenAll(
            _standardOutputDrainTask,
            _standardErrorDrainTask).ConfigureAwait(false);

        return GetDiagnostics();
    }

    private string GetDiagnostics()
    {
        (string standardError, bool standardErrorWasTruncated) =
            _standardError.GetSnapshot();

        (string additionalOutput, bool additionalOutputWasTruncated) =
            _additionalStandardOutput.GetSnapshot();

        standardError = standardError.Trim();

        string standardErrorTruncation =
            standardErrorWasTruncated
                ? " (truncated)"
                : string.Empty;

        string normalizedAdditionalOutput =
            additionalOutput.ReplaceLineEndings(" | ").Trim();

        string outputDiagnostics =
            normalizedAdditionalOutput.Length == 0
                ? string.Empty
                : $" Unexpected stdout: {normalizedAdditionalOutput}" +
                  $"{(additionalOutputWasTruncated ? " (truncated)" : string.Empty)}.";

        return
            $"Standard error: {(standardError.Length == 0 ? "<empty>" : standardError)}" +
            $"{standardErrorTruncation}.{outputDiagnostics}";
    }

    /// <summary>
    /// Requests graceful process-host release and observes process termination.
    /// Forced process-tree termination is used only when graceful release exceeds
    /// the supplied time limit.
    /// </summary>
    /// <param name="gracefulTimeout">Maximum time allowed for graceful release.</param>
    /// <param name="terminationTimeout">Maximum combined time allowed for forced termination and output draining.</param>
    /// <returns>Verified process-exit and diagnostic information.</returns>
    public async Task<ProcessHostShutdownResult> StopAsync(
        TimeSpan gracefulTimeout,
        TimeSpan terminationTimeout)
    {
        ThrowIfDisposed();
        ValidateTimeout(gracefulTimeout, nameof(gracefulTimeout));
        ValidateTimeout(terminationTimeout, nameof(terminationTimeout));

        return await StopCoreAsync(
            gracefulTimeout,
            terminationTimeout,
            forceImmediately: false).ConfigureAwait(false);
    }

    /// <summary>
    /// Terminates the process tree immediately and waits for the process and
    /// redirected output streams to finish.
    /// This is reserved for tests that deliberately simulate abrupt termination.
    /// </summary>
    /// <param name="terminationTimeout">Maximum time allowed for termination and stream completion.</param>
    /// <returns>Verified process-exit and diagnostic information.</returns>
    public async Task<ProcessHostShutdownResult> TerminateAsync(
        TimeSpan terminationTimeout)
    {
        ThrowIfDisposed();
        ValidateTimeout(terminationTimeout, nameof(terminationTimeout));

        return await StopCoreAsync(
            TimeSpan.Zero,
            terminationTimeout,
            forceImmediately: true).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies the selected shutdown policy and waits for both redirected streams
    /// to close before returning process diagnostics.
    /// </summary>
    private async Task<ProcessHostShutdownResult> StopCoreAsync(
        TimeSpan gracefulTimeout,
        TimeSpan terminationTimeout,
        bool forceImmediately)
    {
        int processId = _process.Id;
        bool wasAlreadyExited = _process.HasExited;
        bool gracefulReleaseRequested = false;
        bool forcedTerminationUsed = false;
        string? gracefulReleaseFailure = null;
        System.Diagnostics.Stopwatch? forcedTerminationStopwatch = null;

        if (!wasAlreadyExited)
        {
            if (forceImmediately)
            {
                forcedTerminationStopwatch =
                    System.Diagnostics.Stopwatch.StartNew();

                forcedTerminationUsed =
                    await ForceTerminateAsync(
                        terminationTimeout,
                        forcedTerminationStopwatch).ConfigureAwait(false);
            }
            else
            {
                try
                {
                    await RequestReleaseAsync().ConfigureAwait(false);
                    gracefulReleaseRequested = true;
                }
                catch (Exception exception)
                {
                    // A process-exit race is not a release failure. Otherwise,
                    // retain the failure and continue with bounded termination.
                    if (!_process.HasExited)
                    {
                        gracefulReleaseFailure =
                            $"{exception.GetType().Name}: {exception.Message}";
                    }
                }

                bool exitedGracefully =
                    await WaitForExitWithinAsync(
                        gracefulTimeout).ConfigureAwait(false);

                if (!exitedGracefully)
                {
                    forcedTerminationStopwatch =
                        System.Diagnostics.Stopwatch.StartNew();

                    forcedTerminationUsed =
                        await ForceTerminateAsync(
                            terminationTimeout,
                            forcedTerminationStopwatch).ConfigureAwait(false);
                }
            }
        }

        if (!_process.HasExited)
        {
            throw new ProcessHostCleanupException(
                "The process host remained alive after its shutdown window.",
                processId,
                GetDiagnostics());
        }

        TimeSpan outputDrainTimeout = terminationTimeout;

        if (forcedTerminationStopwatch is not null)
        {
            outputDrainTimeout =
                terminationTimeout - forcedTerminationStopwatch.Elapsed;

            bool outputDrainsAreIncomplete =
                !_standardOutputDrainTask.IsCompleted ||
                !_standardErrorDrainTask.IsCompleted;

            if (outputDrainTimeout <= TimeSpan.Zero &&
                outputDrainsAreIncomplete)
            {
                throw new ProcessHostCleanupException(
                    "The process host exited, but its redirected output streams did not close within the remaining termination window.",
                    processId,
                    GetDiagnostics(),
                    new TimeoutException(
                        "The combined process-termination and output-drain window expired."));
            }

            if (outputDrainTimeout < TimeSpan.Zero)
            {
                outputDrainTimeout = TimeSpan.Zero;
            }
        }

        await WaitForOutputDrainsAsync(
            processId,
            outputDrainTimeout).ConfigureAwait(false);

        return new ProcessHostShutdownResult(
            processId,
            wasAlreadyExited,
            gracefulReleaseRequested,
            forcedTerminationUsed,
            _process.ExitCode,
            GetDiagnostics(),
            gracefulReleaseFailure);
    }

    /// <summary>
    /// Requests termination of the complete process tree and verifies that
    /// the primary process exits within the bounded termination window.
    /// </summary>
    private async Task<bool> ForceTerminateAsync(
        TimeSpan timeout,
        Stopwatch terminationStopwatch)
    {
        int processId = _process.Id;
        bool terminationRequested = false;

        if (!_process.HasExited)
        {
            try
            {
                // The host currently starts no descendants. Tree termination
                // remains explicit so future host-owned descendants are covered.
                _process.Kill(entireProcessTree: true);
                terminationRequested = true;
            }
            catch (InvalidOperationException) when (_process.HasExited)
            {
                // The process exited between the state check and the kill request.
            }
        }

        TimeSpan remainingTerminationTimeout =
            timeout - terminationStopwatch.Elapsed;

        bool exited =
            await WaitForExitWithinAsync(
                remainingTerminationTimeout > TimeSpan.Zero
                    ? remainingTerminationTimeout
                    : TimeSpan.Zero).ConfigureAwait(false);

        if (!exited)
        {
            throw new ProcessHostCleanupException(
                "The process host did not exit after forced process-tree termination.",
                processId,
                GetDiagnostics());
        }

        return terminationRequested;
    }

    /// <summary>
    /// Waits for process exit without allowing the cleanup operation to wait indefinitely.
    /// </summary>
    private async Task<bool> WaitForExitWithinAsync(TimeSpan timeout)
    {
        if (_process.HasExited)
        {
            return true;
        }

        try
        {
            await _process.WaitForExitAsync()
                .WaitAsync(timeout)
                .ConfigureAwait(false);

            return true;
        }
        catch (TimeoutException)
        {
            // Process exit may race the timeout boundary.
            return _process.HasExited;
        }
    }

    /// <summary>
    /// Waits for both stdout and stderr drains to finish before their owning
    /// process resources are disposed.
    /// </summary>
    private async Task WaitForOutputDrainsAsync(
        int processId,
        TimeSpan timeout)
    {
        try
        {
            await Task.WhenAll(
                    _standardOutputDrainTask,
                    _standardErrorDrainTask)
                .WaitAsync(timeout)
                .ConfigureAwait(false);
        }
        catch (TimeoutException exception)
        {
            throw new ProcessHostCleanupException(
                "The process host exited, but its redirected output streams did not close within the cleanup window.",
                processId,
                GetDiagnostics(),
                exception);
        }
    }

    /// <summary>
    /// Validates a finite, positive lifecycle timeout.
    /// </summary>
    private static void ValidateTimeout(
        TimeSpan timeout,
        string parameterName)
    {
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                "A positive, finite timeout is required.");
        }
    }

    /// <summary>
    /// Prevents lifecycle operations from using a disposed process handle.
    /// </summary>
    private void ThrowIfDisposed()
    {
        if (!_disposed)
        {
            return;
        }
        throw new ObjectDisposedException(nameof(ProcessHostClient));
    }

    /// <summary>
    /// Registers this process owner as a prerequisite of workspace deletion.
    /// The workspace cannot be deleted until process exit and both redirected
    /// output drains have been verified.
    /// </summary>
    internal void RegisterWorkspaceCleanupPrerequisite(
        TemporaryTestWorkspace workspace)
    {
        ArgumentNullException.ThrowIfNull(workspace);

        workspace.RegisterCleanupPrerequisite(
            StopAndDisposeForWorkspaceCleanupAsync);
    }

    /// <summary>
    /// Stops the process and drains redirected output before releasing its handle.
    /// Forced tree termination is acceptable for this safety prerequisite once
    /// process exit and both output-drain completions have been verified.
    /// </summary>
    private async Task StopAndDisposeForWorkspaceCleanupAsync()
    {
        if (_disposed)
        {
            return;
        }

        _ = await StopCoreAsync(
            DefaultGracefulShutdownTimeout,
            DefaultTerminationTimeout,
            forceImmediately: false).ConfigureAwait(false);

        // StopCoreAsync returns only after process exit and output drains
        // have been verified. On failure, the process handle remains owned
        // and the workspace retains this prerequisite for a later retry.
        _process.Dispose();
        _disposed = true;
    }

    /// <summary>
    /// Disposes the process handle synchronously after the caller has already
    /// observed process exit. Use <see cref="DisposeAsync"/> when the client
    /// still owns a running process.
    /// </summary>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        if (!_process.HasExited)
        {
            throw new InvalidOperationException(
                "A running process host must be stopped with StopAsync or disposed with DisposeAsync.");
        }

        int processId = _process.Id;

        try
        {
            Task.WhenAll(
                    _standardOutputDrainTask,
                    _standardErrorDrainTask)
                .WaitAsync(DefaultTerminationTimeout)
                .GetAwaiter()
                .GetResult();
        }
        catch (Exception exception)
        {
            throw new ProcessHostCleanupException(
                "Synchronous disposal could not complete the redirected output drains.",
                processId,
                GetDiagnostics(),
                exception);
        }

        // Keep ownership of the process handle when drain verification fails.
        // A later Dispose or DisposeAsync call can retry after the streams close.
        _process.Dispose();
        _disposed = true;
    }

    /// <summary>
    /// Stops a running process host, waits for output drains, and releases
    /// the process handle. A forced-termination fallback is reported as a
    /// cleanup failure even when the operating-system process was stopped.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        ProcessHostShutdownResult result =
            await StopCoreAsync(
                DefaultGracefulShutdownTimeout,
                DefaultTerminationTimeout,
                forceImmediately: false).ConfigureAwait(false);

        // StopCoreAsync returns only after process exit and both output drains
        // have been verified. If it fails, retain the handle for a later retry.
        _process.Dispose();
        _disposed = true;

        if (result.ForcedTerminationUsed)
        {
            throw new ProcessHostCleanupException(
                "Graceful process-host release timed out and required forced termination.",
                result.ProcessId,
                result.Diagnostics);
        }

        if (result.GracefulReleaseFailure is not null)
        {
            throw new ProcessHostCleanupException(
                "The process-host graceful-release request failed.",
                result.ProcessId,
                result.Diagnostics);
        }
    }
}

/// <summary>
/// Retains a bounded diagnostic snapshot while allowing callers to continue
/// draining the underlying process stream after the retention limit is reached.
/// </summary>
internal sealed class BoundedDiagnosticBuffer
{
    private readonly int _maximumCharacters;
    private readonly StringBuilder _content = new();
    private readonly Lock _sync = new();

    private bool _wasTruncated;

    internal BoundedDiagnosticBuffer(int maximumCharacters)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(maximumCharacters);

        _maximumCharacters = maximumCharacters;
    }

    internal void Append(string value)
    {
        ArgumentNullException.ThrowIfNull(value);

        lock (_sync)
        {
            int remainingCharacters =
                _maximumCharacters - _content.Length;

            int charactersToAppend =
                Math.Min(value.Length, remainingCharacters);

            if (charactersToAppend > 0)
            {
                _content.Append(value.AsSpan(0, charactersToAppend));
            }

            if (charactersToAppend < value.Length)
            {
                _wasTruncated = true;
            }
        }
    }

    internal (string Content, bool WasTruncated) GetSnapshot()
    {
        lock (_sync)
        {
            return (_content.ToString(), _wasTruncated);
        }
    }
}

/// <summary>
/// Describes the observed outcome of stopping a managed process host.
/// </summary>
/// <param name="ProcessId">Operating-system process identifier.</param>
/// <param name="WasAlreadyExited">Whether the process had exited before shutdown began.</param>
/// <param name="GracefulReleaseRequested">Whether the release command was sent successfully.</param>
/// <param name="ForcedTerminationUsed">Whether process-tree termination was requested.</param>
/// <param name="ExitCode">The observed exit code after process termination.</param>
/// <param name="Diagnostics">Captured stderr and unexpected stdout diagnostics.</param>
/// <param name="GracefulReleaseFailure">Any release-request failure retained for diagnosis.</param>
internal sealed record ProcessHostShutdownResult(
    int ProcessId,
    bool WasAlreadyExited,
    bool GracefulReleaseRequested,
    bool ForcedTerminationUsed,
    int ExitCode,
    string Diagnostics,
    string? GracefulReleaseFailure);

/// <summary>
/// Reports a failure to complete bounded process-host shutdown or resource cleanup.
/// </summary>
internal sealed class ProcessHostCleanupException : InvalidOperationException
{
    /// <summary>
    /// Initializes a process-host cleanup exception with the process identity
    /// and the diagnostics captured before its handle is released.
    /// </summary>
    /// <param name="message">Description of the failed cleanup operation.</param>
    /// <param name="processId">Operating-system process identifier.</param>
    /// <param name="diagnostics">Captured process-host diagnostics.</param>
    /// <param name="innerException">Optional underlying cleanup failure.</param>
    public ProcessHostCleanupException(
        string message,
        int processId,
        string diagnostics,
        Exception? innerException = null)
        : base(
            $"{message} Process ID: {processId}. {diagnostics}",
            innerException)
    {
        ProcessId = processId;
        Diagnostics = diagnostics;
    }

    /// <summary>
    /// Gets the process identifier associated with the cleanup failure.
    /// </summary>
    public int ProcessId { get; }

    /// <summary>
    /// Gets the diagnostic snapshot captured during cleanup.
    /// </summary>
    public string Diagnostics { get; }
}
