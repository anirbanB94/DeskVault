using DeskVault.UI.Presenters;
using DeskVault.UI.Views;

namespace DeskVault.UI.Services.Workspace;

/// <summary>
/// Owns the presenter and hosted view that represent one document inside a workspace.
/// </summary>
public sealed class WorkspaceDocumentPresentation : IDisposable
{
    private readonly IDocumentView _view;

    /// <summary>
    /// Gets the WinForms form that hosts this document view.
    /// </summary>
    /// <value>
    /// The hosted document form.
    /// </value>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the document view does not provide a WinForms Form hosting surface.
    /// </exception>
    public Form HostedForm =>
        _view as Form ??
        throw new InvalidOperationException(
            "Workspace document presentation view must provide a WinForms Form hosting surface.");

    private bool _disposed;

    /// <summary>
    /// Initializes a workspace document presentation with its document identity, presenter, and view.
    /// </summary>
    /// <param name="documentId">
    /// The identity of the document represented by this presentation.
    /// </param>
    /// <param name="presenter">
    /// The presenter that owns document operations and presentation state.
    /// </param>
    /// <param name="view">
    /// The view hosted by the workspace.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the presenter or view is null.
    /// </exception>
    public WorkspaceDocumentPresentation(
        Guid documentId,
        DocumentWorkspacePresenter presenter,
        IDocumentView view)
    {
        ArgumentNullException.ThrowIfNull(presenter);
        ArgumentNullException.ThrowIfNull(view);

        DocumentId = documentId;
        Presenter = presenter;
        _view = view;
    }

    /// <summary>
    /// Gets the identity of the document represented by this presentation.
    /// </summary>
    public Guid DocumentId { get; }

    /// <summary>
    /// Gets the document presenter owned by this presentation.
    /// </summary>
    public DocumentWorkspacePresenter Presenter { get; }

    /// <summary>
    /// Gets the currently authorized display name supplied by the document presenter.
    /// </summary>
    public string? DisplayName => Presenter.CurrentDocumentDisplayName;

    /// <summary>
    /// Gets the currently authorized file name supplied by the document presenter.
    /// </summary>
    public string? FileName => Presenter.CurrentDocumentFileName;

    /// <summary>
    /// Gets the document view hosted by this presentation.
    /// </summary>
    public IDocumentView View => _view;

    /// <summary>
    /// Stops new operations in the hosted document presenter and awaits
    /// active operations and source-stream borrowers.
    /// </summary>
    /// <returns>A task that completes when the child presenter is quiescent.</returns>
    public Task QuiesceAsync()
    {
        return Presenter.QuiesceAsync();
    }

    /// <summary>
    /// Reopens operation admission after a safely abandoned restore attempt.
    /// </summary>
    public void ResumeAfterQuiescence()
    {
        Presenter.ResumeAfterQuiescence();
    }
    /// <summary>
    /// Disposes the document presenter and releases the hosted view.
    /// </summary>
    /// <remarks>
    /// The view is disposed in a finally block so its WinForms resources are released even when presenter
    /// disposal fails.
    /// </remarks>
    public void Dispose()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            Presenter.Dispose();
        }
        finally
        {
            // The hosted WinForms view owns native resources and must be released even when presenter cleanup fails.
            if (_view is IDisposable disposableView)
            {
                disposableView.Dispose();
            }
        }
    }
}
