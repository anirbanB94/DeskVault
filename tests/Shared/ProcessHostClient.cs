
using System.Diagnostics;
using System.Text;

namespace DeskVault.Tests.ProcessHosting;

/// <summary>
/// Starts the DeskVault test process host and handles its standard-stream
/// readiness, diagnostics, and graceful-release protocol.
/// </summary>
internal sealed class ProcessHostClient : IDisposable
{
    private const string ReadySignal = "READY";
    private const string ReleaseCommand = "RELEASE";
    private const int MaximumDiagnosticCharacters = 4096;

    private readonly Process _process;
    private readonly TaskCompletionSource<string?> _firstStandardOutputLine =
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
                    _additionalStandardOutput.Append(line);
                    _additionalStandardOutput.Append(Environment.NewLine);
                }
            }

            if (isFirstLine)
            {
                _firstStandardOutputLine.TrySetResult(null);
            }
        }
        catch (Exception exception)
        {
            _firstStandardOutputLine.TrySetException(exception);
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
    /// Releases the process handle. The caller must stop or terminate the process first.
    /// </summary>
    public void Dispose()
    {
        _process.Dispose();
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
        if (maximumCharacters <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(maximumCharacters));
        }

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
