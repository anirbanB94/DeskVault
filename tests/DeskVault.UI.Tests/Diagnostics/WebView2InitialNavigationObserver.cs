using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Diagnostics;
using System.Runtime.ExceptionServices;

namespace DeskVault.UI.Tests.Diagnostics;

/// <summary>
/// Observes navigation completion and physical profile-directory release
/// for one initialized HTML-preview WebView2 session.
/// </summary>
/// <remarks>
/// Navigation timing begins when the WebView2 runtime raises
/// <see cref="CoreWebView2.NavigationStarting"/> and ends when the matching
/// <see cref="CoreWebView2.NavigationCompleted"/> event is received.
///
/// The observer deliberately excludes navigation URLs and browser error
/// descriptions from diagnostic output. A completed navigation event records
/// the duration of the browser navigation attempt; the owning test retains
/// responsibility for asserting whether that navigation was permitted or
/// successful for its scenario.
///
/// Profile-directory release timing begins when the WebView2 control is
/// disposed and ends only after its unique profile directory is physically
/// absent. It does not claim to measure the earlier browsing-data-clear call.
/// </remarks>
internal sealed class WebView2InitialNavigationObserver : IAsyncDisposable
{
    /// <summary>
    /// Bounds the wait for a matching WebView2 navigation-completion event.
    /// </summary>
    private static readonly TimeSpan NavigationTimeout =
        TimeSpan.FromSeconds(30);

    /// <summary>
    /// Bounds the wait for physical profile-directory deletion.
    /// </summary>
    private static readonly TimeSpan ProfileDirectoryReleaseTimeout =
        TimeSpan.FromSeconds(30);

    /// <summary>
    /// Protects pending navigation records and observer lifecycle.
    /// </summary>
    private readonly Lock _syncRoot = new();

    /// <summary>
    /// The WebView2 control whose lifecycle is observed.
    /// </summary>
    private readonly WebView2 _webView;

    /// <summary>
    /// The initialized WebView2 runtime associated with the control.
    /// </summary>
    private readonly CoreWebView2 _coreWebView2;

    /// <summary>
    /// The unique profile directory whose release is verified.
    /// </summary>
    private readonly string _userDataFolderPath;

    /// <summary>
    /// The test-owned measurement recorder.
    /// </summary>
    private readonly UiPerformancePhaseDiagnostics _diagnostics;

    /// <summary>
    /// Stores completion signals keyed by their WebView2 navigation identifiers.
    /// </summary>
    private readonly Dictionary<ulong, TaskCompletionSource<bool>> _pendingNavigations = [];

    /// <summary>
    /// Retains navigation measurement tasks until they have been observed.
    /// </summary>
    private readonly List<Task> _measurementTasks = [];

    /// <summary>
    /// Measures profile-directory release after the control is disposed.
    /// </summary>
    private Task? _profileDirectoryReleaseMeasurement;

    /// <summary>
    /// Indicates whether event handlers have been detached.
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// Initializes and attaches the observer to an initialized WebView2 control.
    /// </summary>
    /// <param name="webView">The control owned by the profile session.</param>
    /// <param name="userDataFolderPath">The session's unique profile directory.</param>
    /// <param name="diagnostics">The owning test's phase recorder.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a required argument is null.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when WebView2 has not been initialized.
    /// </exception>
    internal WebView2InitialNavigationObserver(
        WebView2 webView,
        string userDataFolderPath,
        UiPerformancePhaseDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(webView);
        ArgumentException.ThrowIfNullOrWhiteSpace(userDataFolderPath);
        ArgumentNullException.ThrowIfNull(diagnostics);

        _webView = webView;

        _coreWebView2 =
            webView.CoreWebView2 ??
            throw new InvalidOperationException(
                "Navigation observation requires an initialized WebView2 control.");

        _userDataFolderPath =
            Path.GetFullPath(userDataFolderPath);

        _diagnostics = diagnostics;

        _coreWebView2.NavigationStarting += OnNavigationStarting;
        _coreWebView2.NavigationCompleted += OnNavigationCompleted;
        _webView.Disposed += OnWebViewDisposed;
    }

    /// <summary>
    /// Starts a navigation measurement when a new top-level navigation begins.
    /// </summary>
    /// <param name="sender">The WebView2 runtime raising the event.</param>
    /// <param name="args">The navigation-start event arguments.</param>
    private void OnNavigationStarting(
        object? sender,
        CoreWebView2NavigationStartingEventArgs args)
    {
        // Redirects belong to the original navigation and must not create
        // additional measurements for the same navigation lifecycle.
        if (args.IsRedirected)
        {
            return;
        }

        lock (_syncRoot)
        {
            if (_disposed
                || _pendingNavigations.ContainsKey(args.NavigationId))
            {
                return;
            }

            var completion =
                new TaskCompletionSource<bool>(
                    TaskCreationOptions.RunContinuationsAsynchronously);

            // Starting MeasureAsync inside this event handler captures a
            // monotonic timestamp at the actual navigation-start boundary.
            Task measurement =
                _diagnostics.MeasureAsync(
                    "webview2.navigation",
                    async () =>
                    {
                        await completion.Task.WaitAsync(
                            NavigationTimeout);
                    });

            _pendingNavigations.Add(
                args.NavigationId,
                completion);

            _measurementTasks.Add(measurement);
        }
    }

    /// <summary>
    /// Completes the measurement associated with a navigation identifier.
    /// </summary>
    /// <param name="sender">The WebView2 runtime raising the event.</param>
    /// <param name="args">The navigation-completion event arguments.</param>
    private void OnNavigationCompleted(
        object? sender,
        CoreWebView2NavigationCompletedEventArgs args)
    {
        TaskCompletionSource<bool>? completion;

        lock (_syncRoot)
        {
            if (!_pendingNavigations.Remove(
                    args.NavigationId,
                    out completion))
            {
                return;
            }
        }

        // A completed browser event closes the timing interval. The
        // scenario's functional assertions determine whether the outcome
        // was expected, including intentionally blocked navigations.
        completion.TrySetResult(true);
    }

    /// <summary>
    /// Starts measuring the final profile-directory release when the
    /// WebView2 control is disposed.
    /// </summary>
    /// <param name="sender">The disposed WebView2 control.</param>
    /// <param name="args">The control-disposed event arguments.</param>
    private void OnWebViewDisposed(
        object? sender,
        EventArgs args)
    {
        lock (_syncRoot)
        {
            if (_disposed
                || _profileDirectoryReleaseMeasurement is not null)
            {
                return;
            }

            _profileDirectoryReleaseMeasurement =
                _diagnostics.MeasureAsync(
                    "webview2.profile.directory-release",
                    () => WaitForProfileDirectoryDeletionAsync(
                        _userDataFolderPath,
                        ProfileDirectoryReleaseTimeout));
        }
    }

    /// <summary>
    /// Waits until the unique WebView2 profile directory is physically absent.
    /// </summary>
    /// <param name="userDataFolderPath">The profile directory to verify.</param>
    /// <param name="timeout">The maximum permitted wait.</param>
    /// <returns>A task that completes after physical directory deletion.</returns>
    /// <exception cref="TimeoutException">
    /// Thrown when the directory remains present beyond the permitted wait.
    /// </exception>
    private static async Task WaitForProfileDirectoryDeletionAsync(
        string userDataFolderPath,
        TimeSpan timeout)
    {
        long startedAt = Stopwatch.GetTimestamp();

        while (Directory.Exists(userDataFolderPath))
        {
            if (Stopwatch.GetElapsedTime(startedAt) >= timeout)
            {
                throw new TimeoutException(
                    "The WebView2 profile directory was not physically released within the diagnostic timeout.");
            }

            await Task.Delay(50);
        }
    }

    /// <summary>
    /// Detaches event handlers, closes incomplete navigation measurements,
    /// and awaits all recorded lifecycle measurements.
    /// Intentional navigation cancellation during observer shutdown is retained
    /// as a Cancelled diagnostic outcome and does not fail teardown. Genuine
    /// measurement timeouts and profile-directory release failures still surface.
    /// </summary>
    /// <returns>A task representing observer shutdown.</returns>
    public async ValueTask DisposeAsync()
    {
        Task[] measurementTasks;
        Task? profileDirectoryReleaseMeasurement;

        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            _coreWebView2.NavigationStarting -= OnNavigationStarting;
            _coreWebView2.NavigationCompleted -= OnNavigationCompleted;
            _webView.Disposed -= OnWebViewDisposed;

            // A test that ends while navigation is still pending must not
            // leave an active measurement that prevents recorder flushing.
            foreach (TaskCompletionSource<bool> completion
                     in _pendingNavigations.Values)
            {
                completion.TrySetCanceled();
            }

            _pendingNavigations.Clear();

            measurementTasks = [.. _measurementTasks];

            profileDirectoryReleaseMeasurement =
                _profileDirectoryReleaseMeasurement;
        }

        var measurementFailures = new List<Exception>();

        foreach (Task measurementTask in measurementTasks)
        {
            try
            {
                await measurementTask;
            }
            catch (OperationCanceledException)
                when (measurementTask.IsCanceled)
            {
                // Observer shutdown intentionally cancels navigation attempts
                // that have not produced a matching NavigationCompleted event.
                // The recorder retains their Cancelled outcome without making
                // this expected teardown path fail.
            }
            catch (Exception exception)
            {
                // Preserve genuine navigation measurement failures while still
                // allowing profile-directory release to be observed.
                measurementFailures.Add(exception);
            }
        }

        if (profileDirectoryReleaseMeasurement is not null)
        {
            try
            {
                await profileDirectoryReleaseMeasurement;
            }
            catch (Exception exception)
            {
                measurementFailures.Add(exception);
            }
        }

        if (measurementFailures.Count == 1)
        {
            ExceptionDispatchInfo
                .Capture(measurementFailures[0])
                .Throw();
        }

        if (measurementFailures.Count > 1)
        {
            throw new AggregateException(
                "WebView2 lifecycle diagnostic measurements failed during observer shutdown.",
                measurementFailures);
        }
    }
}
