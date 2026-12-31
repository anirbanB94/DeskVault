using DeskVault.UI.Rendering.HtmlDocumentRendering;
using Microsoft.Web.WebView2.WinForms;

namespace DeskVault.UI.Tests.Diagnostics;

/// <summary>
/// Decorates the real HTML-preview profile-session factory with test-only
/// lifecycle measurements and WebView2 navigation observation.
/// </summary>
/// <remarks>
/// The production factory remains responsible for creating and configuring
/// the actual WebView2 profile session. This decorator measures that call
/// and attaches observers only after the real session has initialized.
///
/// The decorator does not change profile settings, navigation policy,
/// ownership, or cleanup behavior. It must be disposed after its sessions
/// have completed their lifecycle.
/// </remarks>
internal sealed class MeasuredHtmlDocumentWebView2ProfileSessionFactory
    : IHtmlDocumentWebView2ProfileSessionFactory, IAsyncDisposable
{
    /// <summary>
    /// Protects the observer collection and decorator lifecycle.
    /// </summary>
    private readonly Lock _syncRoot = new();

    /// <summary>
    /// Creates the actual production profile sessions.
    /// </summary>
    private readonly IHtmlDocumentWebView2ProfileSessionFactory _innerFactory;

    /// <summary>
    /// Records test-owned phase measurements.
    /// </summary>
    private readonly UiPerformancePhaseDiagnostics _diagnostics;

    /// <summary>
    /// Owns observers attached to sessions created by this decorator.
    /// </summary>
    private readonly List<WebView2InitialNavigationObserver> _observers = [];

    /// <summary>
    /// Indicates whether the decorator has stopped accepting sessions.
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// Initializes the measurement decorator.
    /// </summary>
    /// <param name="diagnostics">The recorder belonging to the owning test.</param>
    /// <param name="innerFactory">
    /// The real profile-session factory used by production composition.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when either dependency is null.
    /// </exception>
    internal MeasuredHtmlDocumentWebView2ProfileSessionFactory(
        UiPerformancePhaseDiagnostics diagnostics,
        IHtmlDocumentWebView2ProfileSessionFactory? innerFactory = null)
    {
        ArgumentNullException.ThrowIfNull(diagnostics);

        _diagnostics = diagnostics;
        _innerFactory =
            innerFactory ?? new HtmlDocumentWebView2ProfileSessionFactory();
    }

    /// <summary>
    /// Creates a production profile session and attaches test-only lifecycle observers.
    /// </summary>
    /// <param name="webView">The uninitialized WebView2 control.</param>
    /// <param name="cancellationToken">The profile initialization token.</param>
    /// <returns>The initialized production profile session.</returns>
    /// <exception cref="ObjectDisposedException">
    /// Thrown when the decorator has already been disposed.
    /// </exception>
    /// <remarks>
    /// The initialization measurement wraps the production factory call.
    /// Navigation observation starts only after that call has returned,
    /// so WebView2 initialization events are not misclassified as document
    /// navigation measurements.
    /// </remarks>
    public Task<HtmlDocumentWebView2ProfileSession> CreateAsync(
        WebView2 webView,
        CancellationToken cancellationToken)
    {
        return CreateAsyncCore(
            webView,
            userDataRoot: null,
            cancellationToken);
    }

    /// <summary>
    /// Creates a measured production profile session under an optional
    /// isolated user-data root used by runtime security tests.
    /// </summary>
    /// <param name="webView">The uninitialized WebView2 control.</param>
    /// <param name="userDataRoot">
    /// Optional parent directory for the unique profile directory.
    /// </param>
    /// <param name="cancellationToken">The profile initialization token.</param>
    /// <returns>The initialized production profile session.</returns>
    /// <remarks>
    /// When a custom root is supplied, this overload calls the same production
    /// profile-session creation implementation directly because the public
    /// factory interface intentionally does not expose test-specific paths.
    /// </remarks>
    internal Task<HtmlDocumentWebView2ProfileSession> CreateAsync(
        WebView2 webView,
        string? userDataRoot,
        CancellationToken cancellationToken = default)
    {
        return CreateAsyncCore(
            webView,
            userDataRoot,
            cancellationToken);
    }

    /// <summary>
    /// Measures profile initialization while preserving the production
    /// factory path for normal composition and the custom-root path for tests.
    /// </summary>
    /// <param name="webView">The uninitialized WebView2 control.</param>
    /// <param name="userDataRoot">The optional profile parent directory.</param>
    /// <param name="cancellationToken">The initialization cancellation token.</param>
    /// <returns>The initialized profile session.</returns>
    private async Task<HtmlDocumentWebView2ProfileSession> CreateAsyncCore(
        WebView2 webView,
        string? userDataRoot,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(webView);

        lock (_syncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
        }

        HtmlDocumentWebView2ProfileSession session =
            await _diagnostics.MeasureAsync(
                "webview2.profile.initialize",
                () => userDataRoot is null
                    ? _innerFactory.CreateAsync(
                        webView,
                        cancellationToken)
                    : HtmlDocumentWebView2ProfileSession.CreateAsync(
                        webView,
                        userDataRoot,
                        cancellationToken));

        WebView2InitialNavigationObserver observer;

        try
        {
            observer = new WebView2InitialNavigationObserver(
                webView,
                session.UserDataFolderPath,
                _diagnostics);
        }
        catch (Exception observerException)
        {
            try
            {
                await session.DisposeAsync();
            }
            catch (Exception cleanupException)
            {
                throw new AggregateException(
                    "WebView2 observer initialization and profile cleanup both failed.",
                    observerException,
                    cleanupException);
            }

            throw;
        }

        bool decoratorWasDisposed;

        lock (_syncRoot)
        {
            decoratorWasDisposed = _disposed;

            if (!decoratorWasDisposed)
            {
                _observers.Add(observer);
            }
        }

        if (decoratorWasDisposed)
        {
            await observer.DisposeAsync();
            await session.DisposeAsync();

            throw new ObjectDisposedException(
                nameof(MeasuredHtmlDocumentWebView2ProfileSessionFactory));
        }

        return session;
    }
    /// <summary>
    /// Detaches all observers and awaits their outstanding measurements.
    /// </summary>
    /// <returns>A task representing observer shutdown.</returns>
    /// <remarks>
    /// Sessions must complete their own disposal before this decorator is
    /// disposed. This ordering allows the observers to capture the physical
    /// profile-directory release boundary.
    /// </remarks>
    public async ValueTask DisposeAsync()
    {
        WebView2InitialNavigationObserver[] observers;

        lock (_syncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            observers = [.. _observers];
            _observers.Clear();
        }

        await Task.WhenAll(
            observers.Select(
                observer => observer.DisposeAsync().AsTask()));
    }
}
