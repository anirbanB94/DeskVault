using DeskVault.UI.Rendering;
using DeskVault.UI.Resources;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Views;

namespace DeskVault.UI.Forms;

/// <summary>
/// Displays document content and document-level actions in the document workspace.
/// </summary>
/// <remarks>
/// Document rendering is delegated to the resolved content renderer. Document
/// operations and business decisions remain the responsibility of the presenter.
/// Session-bound dialogs are coordinated through
/// <see cref="ISessionBoundDialogCoordinator"/>.
/// </remarks>
public partial class DocumentViewForm :
    Form,
    IDocumentView
{
    /// <summary>
    /// Resolves the renderer used to present a document.
    /// </summary>
    private readonly IDocumentContentRendererResolver _rendererResolver;

    /// <summary>
    /// Tracks the current document presentation operation.
    /// </summary>
    /// <remarks>
    /// A new presentation or an explicit clear advances the version. An
    /// asynchronous operation checks its captured version before committing
    /// rendered content.
    /// </remarks>
    private long _presentationOperationVersion;

    /// <summary>
    /// Identifies the thread that created the form.
    /// </summary>
    private readonly int _uiThreadId;

    /// <summary>
    /// Provides the fallback UI-thread dispatch mechanism when the form handle is unavailable.
    /// </summary>
    private readonly SynchronizationContext _uiSynchronizationContext;

    /// <summary>
    /// Coordinates dialogs that require a valid security-session revision.
    /// </summary>
    private readonly ISessionBoundDialogCoordinator _dialogCoordinator;

    /// <summary>
    /// Initializes a new instance of the <see cref="DocumentViewForm"/> class.
    /// </summary>
    /// <param name="rendererResolver">Resolves document-content renderers.</param>
    /// <param name="dialogCoordinator">Coordinates session-bound dialogs.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when either dependency is <see langword="null"/>.
    /// </exception>
    public DocumentViewForm(
        IDocumentContentRendererResolver rendererResolver,
        ISessionBoundDialogCoordinator dialogCoordinator)
    {
        ArgumentNullException.ThrowIfNull(rendererResolver);
        ArgumentNullException.ThrowIfNull(dialogCoordinator);

        _uiThreadId = Environment.CurrentManagedThreadId;
        _uiSynchronizationContext =
            SynchronizationContext.Current ??
            new WindowsFormsSynchronizationContext();

        InitializeComponent();

        _rendererResolver = rendererResolver;
        _dialogCoordinator = dialogCoordinator;

        Text = UiMessages.DocumentViewTitle;
        StartPosition = FormStartPosition.CenterParent;
        MinimumSize = new Size(900, 600);
    }

    /// <summary>
    /// Occurs when the user requests that the current document be opened externally.
    /// </summary>
    public event EventHandler OpenExternallyRequested = null!;

    /// <summary>
    /// Occurs when the user requests information about the current document.
    /// </summary>
    public event EventHandler DocumentInformationRequested = null!;

    /// <summary>
    /// Occurs when the user requests removal of the current document.
    /// </summary>
    public event EventHandler RemoveDocumentRequested = null!;

    /// <summary>
    /// Clears the current document presentation and renders the supplied document.
    /// </summary>
    /// <param name="documentStream">The stream containing the document content.</param>
    /// <param name="fileName">The original document filename.</param>
    /// <param name="cancellationToken">The token used to cancel the presentation operation.</param>
    /// <returns>A task representing the asynchronous presentation operation.</returns>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation is requested or the operation is invalidated
    /// by a newer presentation request or an explicit presentation clear.
    /// </exception>
    /// <remarks>
    /// Each invocation receives a new presentation version. The operation
    /// checks that version after asynchronous rendering before committing
    /// the rendered content.
    /// </remarks>
    public async Task ShowDocumentAsync(
        Stream documentStream,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        long presentationVersion = BeginPresentationOperation();

        Panel? renderHost = null;
        bool presentationCommitted = false;

        try
        {
            await DocumentContentHost.ClearAsync(
                documentContentPanel);

            ThrowIfPresentationOperationInvalidated(
                presentationVersion,
                cancellationToken);

            PrepareDocumentPresentation(fileName);

            IDocumentContentRenderer renderer =
                _rendererResolver.Resolve(fileName);

            renderHost = CreateRenderHost();

            await renderer.RenderAsync(
                renderHost,
                documentStream,
                fileName,
                cancellationToken);

            ThrowIfPresentationOperationInvalidated(
                presentationVersion,
                cancellationToken);

            presentationCommitted = true;
        }
        catch (OperationCanceledException)
        {
            ClearPresentationIfCurrent(presentationVersion);

            throw;
        }
        finally
        {
            // A committed host remains owned by the document content panel.
            // An uncommitted host must release its controls and renderer resources.
            if (!presentationCommitted)
            {
                renderHost?.Dispose();
            }
        }
    }

    /// <summary>
    /// Displays document metadata with processing execution and KeywordSearch
    /// availability represented as independent values.
    /// </summary>
    /// <param name="displayName">The document display name.</param>
    /// <param name="fileName">The original document filename.</param>
    /// <param name="fileType">The document file type.</param>
    /// <param name="importedAt">The original document import timestamp.</param>
    /// <param name="processingState">The human-readable processing execution state.</param>
    /// <param name="keywordSearchAvailability">The human-readable KeywordSearch availability.</param>
    /// <param name="sha256Hash">The document content hash.</param>
    /// <param name="expectedSessionRevision">The session revision authorized to receive the information.</param>
    /// <remarks>
    /// Processing execution and KeywordSearch availability are displayed
    /// independently. The information is presented through the session-bound
    /// dialog coordinator using the supplied session revision.
    /// </remarks>
    public void ShowDocumentInformation(
        string displayName,
        string fileName,
        string fileType,
        DateTime importedAt,
        string processingState,
        string keywordSearchAvailability,
        string sha256Hash,
        long expectedSessionRevision = 0)
    {
        string message =
            $"{UiMessages.DisplayNameLabel} {displayName}{Environment.NewLine}" +
            $"{UiMessages.DocumentFileNameLabel} {fileName}{Environment.NewLine}" +
            $"{UiMessages.DocumentFileTypeLabel} {fileType}{Environment.NewLine}" +
            $"{UiMessages.ImportedAtLabel} {importedAt.ToLocalTime():g}{Environment.NewLine}" +
            $"{UiMessages.ProcessingLabel} {processingState}{Environment.NewLine}" +
            $"{UiMessages.KeywordSearchLabel} {keywordSearchAvailability}{Environment.NewLine}" +
            $"{UiMessages.Sha256Label} {sha256Hash}";

        ShowSessionBoundMessage(
            message,
            UiMessages.DocumentInformation,
            MessageBoxButtons.OK,
            MessageBoxIcon.Information,
            expectedSessionRevision);
    }

    /// <summary>
    /// Requests confirmation before the current document is removed.
    /// </summary>
    /// <param name="fileName">The filename of the document being removed.</param>
    /// <param name="expectedSessionRevision">The session revision authorized to receive the confirmation.</param>
    /// <returns>
    /// <see langword="true"/> when the user confirms removal; otherwise,
    /// <see langword="false"/>.
    /// </returns>
    public bool ConfirmRemoval(
        string fileName,
        long expectedSessionRevision = 0)
    {
        DialogResult result =
            ShowSessionBoundMessage(
                UiMessages.ConfirmRemoveDocument(fileName),
                UiMessages.RemoveDocumentTitle,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                expectedSessionRevision);

        return result == DialogResult.Yes;
    }

    /// <summary>
    /// Displays a message dialog through the session-bound dialog coordinator.
    /// </summary>
    /// <param name="message">The message displayed in the dialog.</param>
    /// <param name="title">The dialog title.</param>
    /// <param name="buttons">The buttons available to the user.</param>
    /// <param name="icon">The icon representing the message type.</param>
    /// <param name="expectedSessionRevision">The session revision authorized to receive the dialog.</param>
    /// <returns>The result returned by the dialog coordinator.</returns>
    private DialogResult ShowSessionBoundMessage(
        string message,
        string title,
        MessageBoxButtons buttons,
        MessageBoxIcon icon,
        long expectedSessionRevision)
    {
        using SessionBoundMessageDialog dialog =
            new(
                message,
                title,
                buttons,
                icon);

        return _dialogCoordinator.ShowDialog(
            dialog,
            expectedSessionRevision,
            this);
    }

    /// <summary>
    /// Displays the unsupported-document preview message.
    /// </summary>
    /// <param name="message">The explanation displayed when the document cannot be previewed.</param>
    public void ShowUnsupportedPreview(
        string message)
    {
        unsupportedDocumentPreviewMessageLabel.Text =
            message;

        documentContentPanel.Visible = false;
        unsupportedPreviewPanel.Visible = true;
        unsupportedPreviewPanel.BringToFront();
    }

    /// <summary>
    /// Controls the visibility of the document workspace header.
    /// </summary>
    /// <param name="visible">
    /// <see langword="true"/> to display the document chrome; otherwise,
    /// <see langword="false"/>.
    /// </param>
    public void SetDocumentChromeVisible(bool visible)
    {
        if (!visible)
        {
            documentContextMenu.Close(
                ToolStripDropDownCloseReason.CloseCalled);
        }

        workspaceHeaderPanel.Visible = visible;
    }

    /// <summary>
    /// Executes the supplied action on the form's UI thread.
    /// </summary>
    /// <param name="action">The action to execute or dispatch.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="action"/> is <see langword="null"/>.
    /// </exception>
    /// <remarks>
    /// Actions are executed directly when already on the owning UI thread.
    /// Otherwise, the form handle is used when available, with the captured
    /// synchronization context as the fallback.
    /// </remarks>
    public void PostToUi(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        if (IsDisposed || Disposing)
        {
            return;
        }

        if (Environment.CurrentManagedThreadId == _uiThreadId)
        {
            action();
            return;
        }

        if (IsHandleCreated)
        {
            try
            {
                BeginInvoke(action);
                return;
            }
            catch (InvalidOperationException) when (IsDisposed || Disposing)
            {
                return;
            }
            catch (InvalidOperationException) when (!IsHandleCreated)
            {
                // The handle became unavailable during dispatch.
                // Use the synchronization context captured by this form.
            }
        }

        _uiSynchronizationContext.Post(
            _ =>
            {
                if (!IsDisposed && !Disposing)
                {
                    action();
                }
            },
            null);
    }

    /// <summary>
    /// Invalidates active presentation operations and clears the current presentation.
    /// </summary>
    public void ClearPresentation()
    {
        InvalidatePresentationOperations();
        ClearPresentationCore();
    }

    /// <summary>
    /// Displays an error message through the session-bound dialog coordinator.
    /// </summary>
    /// <param name="message">The error message displayed to the user.</param>
    /// <param name="title">The error dialog title.</param>
    /// <param name="expectedSessionRevision">The session revision authorized to receive the dialog.</param>
    public void ShowError(
        string message,
        string title,
        long expectedSessionRevision = 0)
    {
        ShowSessionBoundMessage(
            message,
            title,
            MessageBoxButtons.OK,
            MessageBoxIcon.Error,
            expectedSessionRevision);
    }

    /// <summary>
    /// Starts a new document presentation operation.
    /// </summary>
    /// <returns>The version assigned to the new presentation operation.</returns>
    private long BeginPresentationOperation()
    {
        return Interlocked.Increment(
            ref _presentationOperationVersion);
    }

    /// <summary>
    /// Determines whether the supplied presentation operation is still current.
    /// </summary>
    /// <param name="presentationVersion">The version captured when the operation started.</param>
    /// <returns>
    /// <see langword="true"/> when the supplied version matches the current
    /// presentation version; otherwise, <see langword="false"/>.
    /// </returns>
    private bool IsPresentationOperationCurrent(
        long presentationVersion)
    {
        return presentationVersion ==
            Volatile.Read(ref _presentationOperationVersion);
    }

    /// <summary>
    /// Throws when a presentation operation has been cancelled or invalidated.
    /// </summary>
    /// <param name="presentationVersion">The version captured when the operation started.</param>
    /// <param name="cancellationToken">The cancellation token associated with the operation.</param>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation is requested or another operation has
    /// superseded the supplied presentation version.
    /// </exception>
    private void ThrowIfPresentationOperationInvalidated(
        long presentationVersion,
        CancellationToken cancellationToken)
    {
        if (cancellationToken.IsCancellationRequested ||
            !IsPresentationOperationCurrent(presentationVersion))
        {
            throw new OperationCanceledException(
                "The document presentation operation was invalidated.",
                cancellationToken);
        }
    }

    /// <summary>
    /// Prepares the document presentation surface before rendering begins.
    /// </summary>
    /// <param name="fileName">The filename displayed in the document title.</param>
    private void PrepareDocumentPresentation(
        string fileName)
    {
        documentTitleLabel.Text = fileName;

        unsupportedPreviewPanel.Visible = false;
        documentContentPanel.Visible = true;
        documentContentPanel.BringToFront();
    }

    /// <summary>
    /// Creates and attaches the host panel used by a document-content renderer.
    /// </summary>
    /// <returns>The rendering host attached to the document content panel.</returns>
    private Panel CreateRenderHost()
    {
        Panel renderHost = new()
        {
            Dock = DockStyle.Fill
        };

        documentContentPanel.Controls.Add(renderHost);

        return renderHost;
    }

    /// <summary>
    /// Clears the presentation when the supplied operation version is current.
    /// </summary>
    /// <param name="presentationVersion">The version captured when the operation started.</param>
    private void ClearPresentationIfCurrent(
        long presentationVersion)
    {
        if (IsPresentationOperationCurrent(presentationVersion))
        {
            ClearPresentationCore();
        }
    }

    /// <summary>
    /// Invalidates all outstanding document presentation operations.
    /// </summary>
    private void InvalidatePresentationOperations()
    {
        Interlocked.Increment(
            ref _presentationOperationVersion);
    }

    /// <summary>
    /// Clears the document presentation and hides the form.
    /// </summary>
    /// <remarks>
    /// This method performs visual cleanup without changing the presentation
    /// operation version. Callers that explicitly invalidate an operation
    /// must invalidate it before invoking this method.
    /// </remarks>
    private void ClearPresentationCore()
    {
        documentContextMenu.Close(
            ToolStripDropDownCloseReason.CloseCalled);

        DocumentContentHost.Clear(
            documentContentPanel);

        documentTitleLabel.Text =
            string.Empty;

        unsupportedDocumentPreviewMessageLabel.Text =
            string.Empty;

        documentContentPanel.Visible = true;
        unsupportedPreviewPanel.Visible = false;

        Hide();
    }

    /// <summary>
    /// Raises the external document-viewing request when the corresponding button is clicked.
    /// </summary>
    /// <param name="sender">The control that originated the event.</param>
    /// <param name="e">The event arguments associated with the button click.</param>
    private void openExternallyButton_Click(
        object? sender,
        EventArgs e)
    {
        OpenExternallyRequested?.Invoke(
            this,
            EventArgs.Empty);
    }

    /// <summary>
    /// Displays the document actions context menu.
    /// </summary>
    /// <param name="sender">The control that originated the event.</param>
    /// <param name="e">The event arguments associated with the button click.</param>
    private void documentActionsButton_Click(
        object? sender,
        EventArgs e)
    {
        documentContextMenu.Show(
            documentActionsButton,
            new Point(
                0,
                documentActionsButton.Height));
    }

    /// <summary>
    /// Raises the document-information request when its context-menu item is selected.
    /// </summary>
    /// <param name="sender">The control that originated the event.</param>
    /// <param name="e">The event arguments associated with the menu-item click.</param>
    private void documentInformationMenuItem_Click(
        object? sender,
        EventArgs e)
    {
        DocumentInformationRequested?.Invoke(
            this,
            EventArgs.Empty);
    }

    /// <summary>
    /// Raises the document-removal request when its context-menu item is selected.
    /// </summary>
    /// <param name="sender">The control that originated the event.</param>
    /// <param name="e">The event arguments associated with the menu-item click.</param>
    private void removeDocumentMenuItem_Click(
        object? sender,
        EventArgs e)
    {
        RemoveDocumentRequested?.Invoke(
            this,
            EventArgs.Empty);
    }
}
