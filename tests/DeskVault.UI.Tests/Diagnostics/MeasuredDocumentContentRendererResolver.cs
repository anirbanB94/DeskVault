using DeskVault.UI.Rendering;
using DeskVault.UI.Rendering.HtmlDocumentRendering;

namespace DeskVault.UI.Tests.Diagnostics;

/// <summary>
/// Resolves the same production document renderers while adding phase timing
/// around the actual HTML renderer invocation.
/// </summary>
/// <remarks>
/// The production renderer registrations and priority-based selection remain
/// unchanged. Non-HTML renderers are returned directly without decoration.
/// </remarks>
internal sealed class MeasuredDocumentContentRendererResolver
    : IDocumentContentRendererResolver
{
    /// <summary>
    /// Performs the production renderer selection using the registered renderers.
    /// </summary>
    private readonly IDocumentContentRendererResolver _innerResolver;

    /// <summary>
    /// Records the test-owned rendering phase.
    /// </summary>
    private readonly UiPerformancePhaseDiagnostics _diagnostics;

    /// <summary>
    /// Initializes the measured resolver with the production renderer set.
    /// </summary>
    /// <param name="renderers">The registered production document renderers.</param>
    /// <param name="diagnostics">The recorder owned by the current test execution.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the renderer collection or diagnostics recorder is null.
    /// </exception>
    internal MeasuredDocumentContentRendererResolver(
        IEnumerable<IDocumentContentRenderer> renderers,
        UiPerformancePhaseDiagnostics diagnostics)
    {
        ArgumentNullException.ThrowIfNull(renderers);
        ArgumentNullException.ThrowIfNull(diagnostics);

        _innerResolver = new DocumentContentRendererResolver(renderers);
        _diagnostics = diagnostics;
    }

    /// <summary>
    /// Selects the production renderer and decorates it only when it is the HTML renderer.
    /// </summary>
    /// <param name="fileName">The original document filename used for renderer selection.</param>
    /// <returns>
    /// The measured HTML renderer, or the unchanged production renderer for other formats.
    /// </returns>
    public IDocumentContentRenderer Resolve(string fileName)
    {
        IDocumentContentRenderer renderer =
            _innerResolver.Resolve(fileName);

        if (renderer is not HtmlDocumentContentRenderer)
        {
            return renderer;
        }

        return new MeasuredHtmlDocumentContentRenderer(
            renderer,
            _diagnostics);
    }

    /// <summary>
    /// Adds timing around the production HTML renderer without changing its arguments,
    /// cancellation behavior, stream ownership, or exception semantics.
    /// </summary>
    private sealed class MeasuredHtmlDocumentContentRenderer
        : IDocumentContentRenderer
    {
        /// <summary>
        /// Performs the actual production HTML rendering operation.
        /// </summary>
        private readonly IDocumentContentRenderer _innerRenderer;

        /// <summary>
        /// Records the enclosing production rendering phase.
        /// </summary>
        private readonly UiPerformancePhaseDiagnostics _diagnostics;

        /// <summary>
        /// Initializes the decorator around the selected production HTML renderer.
        /// </summary>
        /// <param name="innerRenderer">The actual production HTML renderer.</param>
        /// <param name="diagnostics">The current test execution's diagnostics recorder.</param>
        /// <exception cref="ArgumentNullException">
        /// Thrown when the renderer or diagnostics recorder is null.
        /// </exception>
        internal MeasuredHtmlDocumentContentRenderer(
            IDocumentContentRenderer innerRenderer,
            UiPerformancePhaseDiagnostics diagnostics)
        {
            ArgumentNullException.ThrowIfNull(innerRenderer);
            ArgumentNullException.ThrowIfNull(diagnostics);

            _innerRenderer = innerRenderer;
            _diagnostics = diagnostics;
        }

        /// <summary>
        /// Gets the priority of the underlying production renderer.
        /// </summary>
        public int Priority =>
            _innerRenderer.Priority;

        /// <summary>
        /// Determines whether the underlying production renderer supports a filename.
        /// </summary>
        /// <param name="fileName">The filename to inspect.</param>
        /// <returns>
        /// The result returned by the underlying production renderer.
        /// </returns>
        public bool CanRender(string fileName)
        {
            return _innerRenderer.CanRender(fileName);
        }

        /// <summary>
        /// Measures the complete production HTML rendering operation.
        /// </summary>
        /// <param name="contentHost">The presentation control receiving the rendered content.</param>
        /// <param name="documentStream">The caller-owned document source stream.</param>
        /// <param name="fileName">The original document filename.</param>
        /// <param name="cancellationToken">The token used to cancel rendering.</param>
        /// <returns>A task representing the measured production rendering operation.</returns>
        public Task RenderAsync(
            Control contentHost,
            Stream documentStream,
            string fileName,
            CancellationToken cancellationToken = default)
        {
            // The phase includes the real renderer's payload preparation,
            // preview-surface setup, WebView2 initialization, and navigation.
            // The diagnostics wrapper preserves the original task outcome.
            return _diagnostics.MeasureAsync(
                "production.document.render",
                () => _innerRenderer.RenderAsync(
                    contentHost,
                    documentStream,
                    fileName,
                    cancellationToken));
        }
    }
}
