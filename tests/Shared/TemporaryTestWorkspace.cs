using System.ComponentModel;
using System.Diagnostics;

namespace DeskVault.Tests.ProcessHosting;

/// <summary>
/// Owns a temporary test workspace and removes it using bounded,
/// evidence-based retry behavior for native Windows sharing violations.
/// The retry window bounds delays and subsequent attempts; an in-progress
/// synchronous filesystem deletion cannot itself be interrupted.
/// </summary>
internal sealed class TemporaryTestWorkspace : IAsyncDisposable
{
    private static readonly TimeSpan DefaultCleanupTimeout =
        TimeSpan.FromSeconds(5);

    private static readonly TimeSpan DefaultRetryDelay =
        TimeSpan.FromMilliseconds(100);

    private const int DefaultMaximumAttempts = 20;

    private const int ErrorSharingViolation = 32;
    private const int ErrorLockViolation = 33;

    private readonly TimeSpan _cleanupTimeout;
    private readonly TimeSpan _retryDelay;
    private readonly int _maximumAttempts;
    private readonly Action<string> _deleteDirectory;
    private readonly Func<TimeSpan, Task> _delayAsync;
    private readonly Lock _disposeSync = new();
    private readonly List<Func<Task>> _cleanupPrerequisites = [];

    private Task? _disposeTask;

    /// <summary>
    /// Gets the absolute path owned by this workspace.
    /// </summary>
    public string RootDirectory { get; }

    /// <summary>
    /// Initializes a workspace owner with an explicit cleanup policy.
    /// The injected delegates provide deterministic test seams for deletion
    /// and retry delay behavior.
    /// </summary>
    /// <param name="rootDirectory">The directory whose lifetime is owned by this instance.</param>
    /// <param name="cleanupTimeout">The maximum elapsed retry window, excluding time inside one synchronous filesystem deletion call.</param>
    /// <param name="retryDelay">The delay between recognized transient failures.</param>
    /// <param name="maximumAttempts">The maximum number of deletion attempts.</param>
    /// <param name="deleteDirectory">The directory deletion operation.</param>
    /// <param name="delayAsync">The asynchronous retry delay operation.</param>
    internal TemporaryTestWorkspace(
        string rootDirectory,
        TimeSpan cleanupTimeout,
        TimeSpan retryDelay,
        int maximumAttempts,
        Action<string> deleteDirectory,
        Func<TimeSpan, Task> delayAsync)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);
        ArgumentNullException.ThrowIfNull(deleteDirectory);
        ArgumentNullException.ThrowIfNull(delayAsync);

        if (cleanupTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(cleanupTimeout),
                "The cleanup window must be positive and finite.");
        }

        if (retryDelay <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(
                nameof(retryDelay),
                "The retry delay must be positive.");
        }

        if (maximumAttempts <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(maximumAttempts),
                "At least one deletion attempt is required.");
        }

        RootDirectory = Path.GetFullPath(rootDirectory);
        _cleanupTimeout = cleanupTimeout;
        _retryDelay = retryDelay;
        _maximumAttempts = maximumAttempts;
        _deleteDirectory = deleteDirectory;
        _delayAsync = delayAsync;
    }

    /// <summary>
    /// Creates a unique temporary directory and returns its lifecycle owner.
    /// The generated directory name is a single path segment.
    /// </summary>
    /// <param name="testName">A short, filesystem-safe test or fixture name.</param>
    /// <returns>An owner for the newly created temporary workspace.</returns>
    public static TemporaryTestWorkspace Create(string testName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(testName);

        if (!string.Equals(
                Path.GetFileName(testName),
                testName,
                StringComparison.Ordinal) ||
            testName is "." or ".." ||
            testName.IndexOfAny(
                Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException(
                "The test name must be a single valid directory-name segment.",
                nameof(testName));
        }

        string rootDirectory =
            Path.Combine(
                Path.GetTempPath(),
                $"{testName}-{Guid.NewGuid():N}");

        Directory.CreateDirectory(rootDirectory);

        return new TemporaryTestWorkspace(
            rootDirectory,
            DefaultCleanupTimeout,
            DefaultRetryDelay,
            DefaultMaximumAttempts,
            DeleteDirectory,
            DelayAsync);
    }

    /// <summary>
    /// Registers a resource-cleanup prerequisite that must complete before
    /// this workspace can be deleted. Failed prerequisites remain registered
    /// so a later disposal attempt can retry them.
    /// </summary>
    /// <param name="cleanupPrerequisite">
    /// The bounded cleanup operation that must complete before deletion.
    /// </param>
    internal void RegisterCleanupPrerequisite(
        Func<Task> cleanupPrerequisite)
    {
        ArgumentNullException.ThrowIfNull(cleanupPrerequisite);

        lock (_disposeSync)
        {
            if (_disposeTask is not null)
            {
                throw new InvalidOperationException(
                    "A cleanup prerequisite cannot be registered after workspace disposal has begun.");
            }

            _cleanupPrerequisites.Add(cleanupPrerequisite);
        }
    }

    /// <summary>
    /// Starts workspace deletion once and shares the same completion task
    /// across repeated or concurrent disposal calls.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        lock (_disposeSync)
        {
            // Concurrent callers share an in-flight attempt. A successful
            // attempt remains idempotent; a failed attempt can be retried by
            // a later caller after the external filesystem condition changes.
            if (_disposeTask is null ||
                _disposeTask.IsFaulted ||
                _disposeTask.IsCanceled)
            {
                _disposeTask = DeleteWithRetryAsync();
            }

            return new ValueTask(_disposeTask);
        }
    }

    /// <summary>
    /// Executes every registered cleanup prerequisite before directory deletion.
    /// A failure prevents deletion, while successful prerequisites are removed
    /// so a later disposal attempt retries only the unresolved operations.
    /// </summary>
    private async Task RunCleanupPrerequisitesAsync()
    {
        Func<Task>[] cleanupPrerequisites;

        lock (_disposeSync)
        {
            cleanupPrerequisites = [.. _cleanupPrerequisites];
        }

        List<Exception> cleanupFailures = [];

        foreach (Func<Task> cleanupPrerequisite in cleanupPrerequisites)
        {
            try
            {
                await cleanupPrerequisite().ConfigureAwait(false);

                lock (_disposeSync)
                {
                    _cleanupPrerequisites.Remove(cleanupPrerequisite);
                }
            }
            catch (Exception exception)
            {
                // A failed prerequisite must remain registered and must block deletion.
                cleanupFailures.Add(exception);
            }
        }

        if (cleanupFailures.Count > 0)
        {
            throw new AggregateException(
                "Temporary workspace deletion was blocked because one or more registered cleanup prerequisites failed.",
                cleanupFailures);
        }
    }

    /// <summary>
    /// Deletes the workspace and retries only recognized native Windows
    /// sharing or lock violations within both configured cleanup bounds.
    /// </summary>
    private async Task DeleteWithRetryAsync()
    {
        await RunCleanupPrerequisitesAsync().ConfigureAwait(false);

        var stopwatch = Stopwatch.StartNew();

        for (int attempt = 1; attempt <= _maximumAttempts; attempt++)
        {
            try
            {
                _deleteDirectory(RootDirectory);
                return;
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                int? nativeErrorCode =
                    GetNativeErrorCode(exception);

                bool isTransientSharingFailure =
                    nativeErrorCode is ErrorSharingViolation or ErrorLockViolation;

                if (!isTransientSharingFailure)
                {
                    throw CreateCleanupException(
                        exception,
                        nativeErrorCode,
                        attempt,
                        stopwatch.Elapsed);
                }

                TimeSpan remaining =
                    _cleanupTimeout - stopwatch.Elapsed;

                if (attempt >= _maximumAttempts ||
                    remaining <= TimeSpan.Zero)
                {
                    throw CreateCleanupException(
                        exception,
                        nativeErrorCode,
                        attempt,
                        stopwatch.Elapsed);
                }

                TimeSpan delay =
                    remaining < _retryDelay
                        ? remaining
                        : _retryDelay;

                await _delayAsync(delay).ConfigureAwait(false);

                // Do not start another attempt after the finite cleanup window.
                if (stopwatch.Elapsed >= _cleanupTimeout)
                {
                    throw CreateCleanupException(
                        exception,
                        nativeErrorCode,
                        attempt,
                        stopwatch.Elapsed);
                }
            }
        }

        throw new InvalidOperationException(
            "The temporary workspace cleanup loop ended without a terminal outcome.");
    }

    /// <summary>
    /// Creates a diagnostic exception that retains the failed filesystem
    /// operation and its exact cleanup context.
    /// </summary>
    private TemporaryTestWorkspaceCleanupException CreateCleanupException(
        Exception innerException,
        int? nativeErrorCode,
        int attemptCount,
        TimeSpan elapsed)
    {
        return new TemporaryTestWorkspaceCleanupException(
            RootDirectory,
            nativeErrorCode,
            attemptCount,
            elapsed,
            innerException);
    }

    /// <summary>
    /// Extracts a native Windows error code from a Win32 exception or
    /// an HRESULT_FROM_WIN32 value when one is available.
    /// </summary>
    private static int? GetNativeErrorCode(Exception exception)
    {
        for (Exception? current = exception;
             current is not null;
             current = current.InnerException)
        {
            if (current is Win32Exception win32Exception)
            {
                return win32Exception.NativeErrorCode;
            }

            uint hresult =
                unchecked((uint)current.HResult);

            if ((hresult & 0xFFFF0000u) == 0x80070000u)
            {
                return (int)(hresult & 0x0000FFFFu);
            }
        }

        return null;
    }

    /// <summary>
    /// Deletes the directory recursively. A directory already removed by
    /// another cleanup action is treated as an idempotent success.
    /// </summary>
    private static void DeleteDirectory(string path)
    {
        try
        {
            Directory.Delete(
                path,
                recursive: true);
        }
        catch (DirectoryNotFoundException)
        {
            // A concurrent cleanup may already have removed this workspace.
        }
    }

    /// <summary>
    /// Applies the production retry delay without introducing a timer
    /// or background cleanup process.
    /// </summary>
    private static Task DelayAsync(TimeSpan delay)
    {
        return Task.Delay(delay);
    }
}

/// <summary>
/// Reports a temporary-workspace cleanup failure with its path, native
/// error code, retry count, elapsed time, and final cleanup outcome.
/// </summary>
internal sealed class TemporaryTestWorkspaceCleanupException : IOException
{
    /// <summary>
    /// Initializes a cleanup exception with the failed workspace operation.
    /// </summary>
    /// <param name="path">The absolute workspace path that could not be removed.</param>
    /// <param name="nativeErrorCode">The native Windows error code, when available.</param>
    /// <param name="attemptCount">The number of deletion attempts made.</param>
    /// <param name="elapsed">The elapsed time spent attempting cleanup.</param>
    /// <param name="innerException">The final filesystem failure.</param>
    public TemporaryTestWorkspaceCleanupException(
        string path,
        int? nativeErrorCode,
        int attemptCount,
        TimeSpan elapsed,
        Exception innerException)
        : base(
            $"Temporary test workspace cleanup failed. " +
            $"Path: {path}. " +
            $"Native error code: {nativeErrorCode?.ToString() ?? "<unavailable>"}. " +
            $"Attempts: {attemptCount}. " +
            $"Elapsed: {elapsed.TotalMilliseconds:0.###} ms. " +
            "Final outcome: directory removal unsuccessful.",
            innerException)
    {
        Path = path;
        NativeErrorCode = nativeErrorCode;
        AttemptCount = attemptCount;
        Elapsed = elapsed;
    }

    /// <summary>
    /// Gets the absolute path that could not be removed.
    /// </summary>
    public string Path { get; }

    /// <summary>
    /// Gets the native Windows error code, or null when it was unavailable.
    /// </summary>
    public int? NativeErrorCode { get; }

    /// <summary>
    /// Gets the total number of deletion attempts.
    /// </summary>
    public int AttemptCount { get; }

    /// <summary>
    /// Gets the elapsed cleanup duration.
    /// </summary>
    public TimeSpan Elapsed { get; }
}
