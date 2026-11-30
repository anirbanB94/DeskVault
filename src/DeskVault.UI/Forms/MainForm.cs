using DeskVault.Application.Documents;
using DeskVault.Application.Interfaces;
using DeskVault.Shared.Extensions;
using DeskVault.UI.Presenters;
using DeskVault.UI.Resources;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Services.Security;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging;
using System.Runtime.ExceptionServices;
using DiagnosticOperationCodes = DeskVault.Shared.Resources.DiagnosticOperationCodes;
using Timer = System.Windows.Forms.Timer;

namespace DeskVault.UI.Forms;

/// <summary>
/// Implements the main application window and its presenter-facing view contract.
/// </summary>
public partial class MainForm : Form, IMainFormView
{
    /// <summary>
    /// Provides the application name and version displayed by the form.
    /// </summary>
    private readonly IApplicationInfoService _applicationInfo;
    /// <summary>
    /// Coordinates application operations and updates the main form through its view contract.
    /// </summary>
    private readonly MainFormPresenter _presenter;
    /// <summary>
    /// Records main-form lifecycle and authentication-dialog failures.
    /// </summary>
    private readonly ILogger<MainForm> _logger;
    /// <summary>
    /// Delays search submission until the text input has remained unchanged for the debounce interval.
    /// </summary>
    private readonly Timer _searchDebounceTimer;
    /// <summary>
    /// Prevents programmatic search-input clearing from scheduling a debounced search.
    /// </summary>
    private bool _isClearingSearch;
    /// <summary>
    /// Holds the search results currently bound to the document grid.
    /// </summary>
    private readonly List<SearchResultListItem> _searchResults = [];
    /// <summary>
    /// Suppresses selection notifications while the document grid is being updated programmatically.
    /// </summary>
    private bool _isUpdatingDocumentGrid;
    /// <summary>
    /// Suppresses selection notifications while the workspace grid is being updated programmatically.
    /// </summary>
    private bool _isUpdatingWorkspaceGrid;
    /// <summary>
    /// Displays modal messages only while their owning security-session revision remains current.
    /// </summary>
    private readonly ISessionBoundDialogCoordinator _dialogCoordinator;
    /// <summary>
    /// Opens the application's startup authentication flow for reauthentication.
    /// </summary>
    private readonly IStartupAuthenticationDialogService _startupAuthenticationDialogService;
    /// <summary>
    /// Observes WinForms input activity for the application user-activity service.
    /// </summary>
    private readonly WinFormsUserActivityMessageFilter _userActivityMessageFilter;
    /// <summary>
    /// Atomically prevents the form-owned resources from being disposed more than once.
    /// </summary>
    private int _ownedResourcesDisposed;

    /// <summary>
    /// Initializes the main form, its presenter and its UI event wiring.
    /// </summary>
    /// <param name="applicationInfo">Provides application display information.</param>
    /// <param name="session">Supplies the security session used by user-activity monitoring.</param>
    /// <param name="userActivityService">Processes observed user activity.</param>
    /// <param name="presenterFactory">Creates the presenter for this form.</param>
    /// <param name="logger">Records form lifecycle and authentication failures.</param>
    /// <param name="dialogCoordinator">Coordinates dialogs with the owning security session.</param>
    /// <param name="startupAuthenticationDialogService">Displays the startup authentication flow.</param>
    public MainForm(
        IApplicationInfoService applicationInfo,
        IApplicationSecuritySession session,
        IApplicationUserActivityService userActivityService,
        IMainFormPresenterFactory presenterFactory,
        ILogger<MainForm> logger,
        ISessionBoundDialogCoordinator dialogCoordinator,
        IStartupAuthenticationDialogService startupAuthenticationDialogService)
    {
        ArgumentNullException.ThrowIfNull(applicationInfo);
        ArgumentNullException.ThrowIfNull(presenterFactory);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(dialogCoordinator);
        ArgumentNullException.ThrowIfNull(startupAuthenticationDialogService);
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(userActivityService);

        InitializeComponent();

        unlockButton.ForeColor = SystemInformation.HighContrast
            ? SystemColors.HighlightText
            : Color.White;

        statusStrip.Renderer = new UnlockActionToolStripRenderer(unlockButton);

        _applicationInfo = applicationInfo;
        _presenter = presenterFactory.Create(this);
        _logger = logger;
        _dialogCoordinator = dialogCoordinator;
        _startupAuthenticationDialogService = startupAuthenticationDialogService;
        _userActivityMessageFilter =
            new WinFormsUserActivityMessageFilter(
                session,
                userActivityService);

        _searchDebounceTimer = new Timer
        {
            Interval = 300
        };

        _searchDebounceTimer.Tick += OnSearchDebounceTimerTick;

        searchFileTypeComboBox.Items.Clear();
        searchFileTypeComboBox.Items.Add(UiMessages.SearchFileTypeAll);

        foreach (string extension in SupportedFileTypes.GetAll().Order())
        {
            searchFileTypeComboBox.Items.Add(extension);
        }

        searchFileTypeComboBox.SelectedIndex = 0;

        Text =
            $"{_applicationInfo.ApplicationName} v{_applicationInfo.Version}";

        documentGridView.Columns.Add(
            new DataGridViewTextBoxColumn
            {
                Name = "documentNameColumn",
                HeaderText = UiMessages.DocumentColumnHeader,
                DataPropertyName = nameof(DocumentListItem.FileName),
                AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
            });

        Load += MainForm_Load;
        importButton.Click += OnImportButtonClick;
        openButton.Click += OnOpenButtonClick;
        removeButton.Click += OnRemoveButtonClick;
        reprocessButton.Click += OnReprocessButtonClick;
        createWorkspaceButton.Click += OnCreateWorkspaceButtonClick;
        openWorkspaceButton.Click += OnOpenWorkspaceButtonClick;
        removeWorkspaceButton.Click += OnRemoveWorkspaceButtonClick;
        searchButton.Click += OnSearchButtonClick;
        clearSearchButton.Click += OnClearSearchButtonClick;
        loadMoreButton.Click += OnLoadMoreButtonClick;
        searchTextBox.TextChanged += OnSearchTextBoxTextChanged;
        searchTextBox.KeyDown += OnSearchTextBoxKeyDown;
        documentGridView.SelectionChanged += OnDocumentSelectionChanged;
        documentGridView.CellDoubleClick += OnDocumentDoubleClick;
        workspaceGridView.SelectionChanged += OnWorkspaceSelectionChanged;
        workspaceGridView.CellDoubleClick += OnWorkspaceDoubleClick;
        FormClosed += OnFormClosed;
        Disposed += OnMainFormDisposed;
        Shown += OnMainFormShown;
        unlockButton.Click += OnUnlockButtonClick;
    }

    /// <inheritdoc />
    public event EventHandler? ImportRequested;

    /// <inheritdoc />
    public event EventHandler? OpenRequested;

    /// <inheritdoc />
    public event EventHandler? RemoveDocumentRequested;

    /// <inheritdoc />
    public event EventHandler? ReprocessRequested;

    /// <inheritdoc />
    public event EventHandler? DocumentSelectionChanged;

    /// <inheritdoc />
    public event EventHandler? SearchRequested;

    /// <inheritdoc />
    public event EventHandler? LoadMoreSearchResultsRequested;

    /// <inheritdoc />
    public event EventHandler? WorkspaceSelectionChanged;

    /// <inheritdoc />
    public event EventHandler? WorkspaceCreateRequested;

    /// <inheritdoc />
    public event EventHandler? WorkspaceOpenRequested;

    /// <inheritdoc />
    public event EventHandler? DeleteWorkspaceRequested;

    /// <inheritdoc />
    public Guid? SelectedDocumentId
    {
        get
        {
            return documentGridView.CurrentRow?.DataBoundItem
                is DocumentListItem item
                    ? item.Id
                    : documentGridView.CurrentRow?.DataBoundItem
                        is SearchResultListItem searchResult
                            ? searchResult.DocumentId
                            : null;
        }
    }

    /// <inheritdoc />
    public string? SelectedDocumentFileName
    {
        get
        {
            return documentGridView.CurrentRow?.DataBoundItem
                is DocumentListItem item
                    ? item.FileName
                    : documentGridView.CurrentRow?.DataBoundItem
                        is SearchResultListItem searchResult
                            ? searchResult.FileName
                            : null;
        }
    }

    /// <inheritdoc />
    public string? SelectFileToImport()
    {
        using var dialog = new OpenFileDialog
        {
            Title = UiMessages.SelectDocumentToImportTitle,
            CheckFileExists = true,
            Multiselect = false,
            Filter =
                UiMessages.SupportedDocumentsFilter +
                UiMessages.AllFilesFilter
        };

        return dialog.ShowDialog(this) == DialogResult.OK
            ? dialog.FileName
            : null;
    }

    /// <inheritdoc />
    public string SearchText => searchTextBox.Text;

    /// <inheritdoc />
    public string? SearchFileType =>
        searchFileTypeComboBox.SelectedItem is string selectedFileType &&
        selectedFileType != UiMessages.SearchFileTypeAll
            ? selectedFileType
            : null;

    /// <inheritdoc />
    public Guid? SelectedWorkspaceId =>
        workspaceGridView.CurrentRow?.DataBoundItem
            is WorkspaceListItem workspace
                ? workspace.Id
                : null;

    /// <inheritdoc />
    public string? SelectedWorkspaceName =>
        workspaceGridView.CurrentRow?.DataBoundItem
            is WorkspaceListItem workspace
                ? workspace.WorkspaceName
                : null;

    /// <inheritdoc />
    public WorkspaceCreateRequest? ShowCreateWorkspaceDialog()
    {
        using var dialog = new WorkspaceCreateDialog();

        return dialog.ShowDialog(this) == DialogResult.OK
            ? new WorkspaceCreateRequest(
                dialog.WorkspaceName,
                dialog.WorkspaceDescription)
            : null;
    }

    /// <summary>
    /// Starts user-activity observation after the main form is shown.
    /// </summary>
    private void OnMainFormShown(
        object? sender,
        EventArgs e)
    {
        _userActivityMessageFilter.Start();
    }

    /// <summary>
    /// Initializes the presenter when the main form loads and logs the initialization outcome.
    /// </summary>
    private async void MainForm_Load(
        object? sender,
        EventArgs e)
    {
        _logger.LogInformation(
            LogMessages.MainFormLoadStarted);

        try
        {
            await _presenter.InitializeAsync();

            _logger.LogInformation(
                LogMessages.MainFormLoadCompleted);
        }
        catch (Exception ex)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.MainFormLoadFailure,
                LogMessages.MainFormLoadFailed,
                ex);
        }
    }

    /// <summary>
    /// Raises the request to import a document.
    /// </summary>
    private void OnImportButtonClick(
        object? sender,
        EventArgs e)
    {
        ImportRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises the request to open the selected document.
    /// </summary>
    private void OnOpenButtonClick(
        object? sender,
        EventArgs e)
    {
        OpenRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises the request to remove the selected document.
    /// </summary>
    private void OnRemoveButtonClick(
        object? sender,
        EventArgs e)
    {
        RemoveDocumentRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises the request to reprocess the selected document.
    /// </summary>
    private void OnReprocessButtonClick(
        object? sender,
        EventArgs e)
    {
        ReprocessRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises the request to create a workspace.
    /// </summary>
    private void OnCreateWorkspaceButtonClick(
        object? sender,
        EventArgs e)
    {
        WorkspaceCreateRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises the request to open the selected workspace.
    /// </summary>
    private void OnOpenWorkspaceButtonClick(
        object? sender,
        EventArgs e)
    {
        WorkspaceOpenRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises the request to delete the selected workspace.
    /// </summary>
    private void OnRemoveWorkspaceButtonClick(
        object? sender,
        EventArgs e)
    {
        DeleteWorkspaceRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Stops the pending debounce and raises an immediate search request.
    /// </summary>
    private void OnSearchButtonClick(
        object? sender,
        EventArgs e)
    {
        _searchDebounceTimer.Stop();
        SearchRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Clears the search input without scheduling a duplicate debounced request, then submits the cleared search.
    /// </summary>
    private void OnClearSearchButtonClick(
        object? sender,
        EventArgs e)
    {
        _searchDebounceTimer.Stop();

        _isClearingSearch = true;

        try
        {
            searchTextBox.Clear();
        }
        finally
        {
            _isClearingSearch = false;
        }

        SearchRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises the request to load the next page of search results.
    /// </summary>
    private void OnLoadMoreButtonClick(
        object? sender,
        EventArgs e)
    {
        LoadMoreSearchResultsRequested?.Invoke(
            this,
            EventArgs.Empty);
    }

    /// <summary>
    /// Restarts the search debounce timer when the user changes the search text.
    /// </summary>
    private void OnSearchTextBoxTextChanged(
        object? sender,
        EventArgs e)
    {
        if (_isClearingSearch)
        {
            return;
        }

        _searchDebounceTimer.Stop();
        _searchDebounceTimer.Start();
    }

    /// <summary>
    /// Submits a search when the user presses Enter.
    /// </summary>
    private void OnSearchTextBoxKeyDown(
        object? sender,
        KeyEventArgs e)
    {
        if (e.KeyCode != Keys.Enter)
        {
            return;
        }

        e.SuppressKeyPress = true;
        _searchDebounceTimer.Stop();
        SearchRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises a search request when the debounce interval expires.
    /// </summary>
    private void OnSearchDebounceTimerTick(
        object? sender,
        EventArgs e)
    {
        _searchDebounceTimer.Stop();
        SearchRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Releases form-owned resources after the form closes.
    /// </summary>
    private void OnFormClosed(
        object? sender,
        FormClosedEventArgs e)
    {
        DisposeOwnedResources();
    }

    /// <summary>
    /// Ensures form-owned resources are released when the form is disposed.
    /// </summary>
    private void OnMainFormDisposed(
        object? sender,
        EventArgs e)
    {
        DisposeOwnedResources();
    }

    /// <summary>
    /// Disposes the resources owned by the main form.
    /// </summary>
    /// <remarks>
    /// Cleanup is idempotent. Each owned resource is given a disposal attempt
    /// even when an earlier disposal operation fails.
    /// </remarks>
    private void DisposeOwnedResources()
    {
        if (Interlocked.Exchange(
                ref _ownedResourcesDisposed,
                1) != 0)
        {
            return;
        }

        Exception? disposalException = null;

        void TryDispose(Action dispose)
        {
            try
            {
                dispose();
            }
            catch (Exception exception)
            {
                // Preserve the first failure while still attempting
                // disposal of every independently owned resource.
                disposalException ??= exception;
            }
        }

        // Stop user-activity observation before releasing the presenter.
        TryDispose(_userActivityMessageFilter.Dispose);

        // The presenter owns its own subscription cleanup and asks the
        // workspace manager to release all managed workspace presentations.
        TryDispose(_presenter.Dispose);

        // Timer disposal must still be attempted if presenter cleanup fails.
        TryDispose(_searchDebounceTimer.Dispose);

        if (disposalException is not null)
        {
            ExceptionDispatchInfo
                .Capture(disposalException)
                .Throw();
        }
    }

    /// <summary>
    /// Notifies the presenter when the user changes the document selection.
    /// </summary>
    private void OnDocumentSelectionChanged(
        object? sender,
        EventArgs e)
    {
        if (_isUpdatingDocumentGrid)
        {
            return;
        }

        DocumentSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises an open request when the user double-clicks a valid document row.
    /// </summary>
    private void OnDocumentDoubleClick(
        object? sender,
        DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0)
        {
            return;
        }

        if (SelectedDocumentId is not null)
        {
            OpenRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <summary>
    /// Notifies the presenter when the user changes the workspace selection.
    /// </summary>
    private void OnWorkspaceSelectionChanged(
        object? sender,
        EventArgs e)
    {
        if (_isUpdatingWorkspaceGrid)
        {
            return;
        }

        WorkspaceSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises an open request when the user double-clicks a valid workspace row.
    /// </summary>
    private void OnWorkspaceDoubleClick(
        object? sender,
        DataGridViewCellEventArgs e)
    {
        if (e.RowIndex < 0)
        {
            return;
        }

        if (SelectedWorkspaceId is not null)
        {
            WorkspaceOpenRequested?.Invoke(this, EventArgs.Empty);
        }
    }

    /// <inheritdoc />
    public void SetSelectedDocumentId(Guid? documentId)
    {
        bool wasUpdatingDocumentGrid =
            _isUpdatingDocumentGrid;

        _isUpdatingDocumentGrid = true;

        try
        {
            // Remove both forms of existing selection state before
            // resolving the requested document identity.
            documentGridView.ClearSelection();
            documentGridView.CurrentCell = null;

            if (documentId is not Guid selectedDocumentId)
            {
                return;
            }

            foreach (DataGridViewRow row in documentGridView.Rows)
            {
                Guid? rowDocumentId =
                    row.DataBoundItem switch
                    {
                        DocumentListItem item => item.Id,
                        SearchResultListItem searchResult =>
                            searchResult.DocumentId,
                        _ => null
                    };

                if (rowDocumentId != selectedDocumentId)
                {
                    continue;
                }

                row.Selected = true;

                if (row.Cells.Count > 0)
                {
                    documentGridView.CurrentCell =
                        row.Cells[0];
                }

                return;
            }
        }
        finally
        {
            _isUpdatingDocumentGrid =
                wasUpdatingDocumentGrid;
        }
    }

    /// <inheritdoc />
    public void SetSelectedWorkspaceId(Guid? workspaceId)
    {
        if (workspaceId is null)
        {
            workspaceGridView.ClearSelection();
            return;
        }

        foreach (DataGridViewRow row in workspaceGridView.Rows)
        {
            if (row.DataBoundItem is WorkspaceListItem workspace &&
                workspace.Id == workspaceId.Value)
            {
                row.Selected = true;
                workspaceGridView.CurrentCell = row.Cells[0];
                return;
            }
        }
    }

    /// <inheritdoc />
    public void SetImportEnabled(bool enabled)
    {
        importButton.Enabled = enabled;
    }

    /// <inheritdoc />
    public void SetOpenEnabled(bool enabled)
    {
        openButton.Enabled = enabled;
    }

    /// <inheritdoc />
    public void SetRemoveEnabled(bool enabled)
    {
        removeButton.Enabled = enabled;
    }

    /// <inheritdoc />
    public void SetReprocessEnabled(bool enabled)
    {
        reprocessButton.Enabled = enabled;
    }

    /// <inheritdoc />
    public void SetWorkspaceOpenEnabled(bool enabled)
    {
        openWorkspaceButton.Enabled = enabled;
    }

    /// <inheritdoc />
    public void SetWorkspaceRemoveEnabled(bool enabled)
    {
        removeWorkspaceButton.Enabled = enabled;
    }

    /// <inheritdoc />
    public void SetLoadMoreEnabled(bool enabled)
    {
        loadMoreButton.Enabled = enabled;
        loadMoreButton.Visible = enabled;
    }

    /// <inheritdoc />
    public void PostToUi(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        // The form-load initialization reads CurrentSnapshot, so a notification
        // received before handle creation does not need to be queued here.
        if (IsDisposed || Disposing || !IsHandleCreated)
        {
            return;
        }

        if (InvokeRequired)
        {
            try
            {
                BeginInvoke(action);
            }
            catch (InvalidOperationException)
                when (IsDisposed || Disposing || !IsHandleCreated)
            {
                // The form is closing or its handle is no longer available.
            }

            return;
        }

        action();
    }

    /// <summary>
    /// Opens the reauthentication dialog while keeping authentication state under the startup coordinator.
    /// </summary>
    private void OnUnlockButtonClick(
        object? sender,
        EventArgs e)
    {
        if (IsDisposed ||
            Disposing ||
            !unlockButton.Available ||
            !unlockButton.Enabled)
        {
            return;
        }

        unlockButton.Enabled = false;

        try
        {
            // Reauthentication uses the existing startup coordinator and
            // application authentication lifecycle. This view never unlocks
            // or changes the authoritative security session itself.
            _startupAuthenticationDialogService.ShowDialog(this);
        }
        catch (Exception exception)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.ApplicationAuthenticationProviderFailure,
                LogMessages.StartupAuthenticationFailed,
                exception);

            if (!IsDisposed && !Disposing)
            {
                SetStatus(UiMessages.AuthenticationDialogOpenFailed);
            }
        }
        finally
        {
            if (!IsDisposed &&
                !Disposing &&
                unlockButton.Available)
            {
                unlockButton.Enabled = true;
            }
        }
    }
    /// <summary>
    /// Renders the unlock action with state-aware colors and high-contrast support.
    /// </summary>
    private sealed class UnlockActionToolStripRenderer : ToolStripProfessionalRenderer
    {
        /// <summary>
        /// Identifies the unlock button whose background is rendered specially.
        /// </summary>
        private readonly ToolStripItem _unlockButton;

        /// <summary>
        /// Initializes the renderer for the specified unlock button.
        /// </summary>
        /// <param name="unlockButton">The button whose background receives custom rendering.</param>
        public UnlockActionToolStripRenderer(ToolStripItem unlockButton)
        {
            _unlockButton = unlockButton;
        }

        /// <inheritdoc />
        protected override void OnRenderButtonBackground(ToolStripItemRenderEventArgs e)
        {
            if (!ReferenceEquals(e.Item, _unlockButton))
            {
                base.OnRenderButtonBackground(e);
                return;
            }

            var highContrast = SystemInformation.HighContrast;

            var backgroundColor = highContrast
                ? SystemColors.Highlight
                : e.Item.Pressed
                    ? Color.FromArgb(0, 78, 140)
                    : e.Item.Selected
                        ? Color.FromArgb(0, 99, 177)
                        : e.Item.BackColor;

            var borderColor = highContrast
                ? SystemColors.HighlightText
                : Color.FromArgb(0, 84, 150);

            var bounds = new Rectangle(Point.Empty, e.Item.Size);

            using var backgroundBrush = new SolidBrush(backgroundColor);
            e.Graphics.FillRectangle(backgroundBrush, bounds);

            using var borderPen = new Pen(borderColor);
            e.Graphics.DrawRectangle(
                borderPen,
                bounds.X,
                bounds.Y,
                bounds.Width - 1,
                bounds.Height - 1);
        }
    }

    /// <inheritdoc />
    public void ShowLockedState()
    {
        _searchDebounceTimer.Stop();

        searchTextBox.Clear();

        // TextChanged can restart the debounce timer while clearing the input.
        _searchDebounceTimer.Stop();

        searchFileTypeComboBox.SelectedIndex = 0;

        _isUpdatingDocumentGrid = true;

        try
        {
            _searchResults.Clear();

            documentGridView.DataSource = null;
            documentGridView.Columns.Clear();
            documentGridView.ClearSelection();
            documentGridView.Visible = false;

            emptyStateLabel.Visible = true;
        }
        finally
        {
            _isUpdatingDocumentGrid = false;
        }

        _isUpdatingWorkspaceGrid = true;

        try
        {
            workspaceGridView.DataSource = null;
            workspaceGridView.Columns.Clear();
            workspaceGridView.ClearSelection();
            workspaceGridView.Visible = false;

            workspaceEmptyStateLabel.Visible = true;
        }
        finally
        {
            _isUpdatingWorkspaceGrid = false;
        }

        SetDocumentsCount(0);
        SetWorkspacesCount(0);

        SetImportEnabled(false);
        SetOpenEnabled(false);
        SetRemoveEnabled(false);
        SetReprocessEnabled(false);
        SetLoadMoreEnabled(false);
        SetWorkspaceOpenEnabled(false);
        SetWorkspaceRemoveEnabled(false);

        searchTextBox.Enabled = false;
        searchFileTypeComboBox.Enabled = false;
        searchButton.Enabled = false;
        clearSearchButton.Enabled = false;
        createWorkspaceButton.Enabled = false;

        SetStatus(UiMessages.LockedSessionStatus);
        unlockButton.Visible = true;
        unlockButton.Enabled = true;
    }

    /// <inheritdoc />
    public void ShowAuthenticatedState()
    {
        searchTextBox.Enabled = true;
        searchFileTypeComboBox.Enabled = true;
        searchButton.Enabled = true;
        clearSearchButton.Enabled = true;
        createWorkspaceButton.Enabled = true;

        unlockButton.Visible = false;
        unlockButton.Enabled = true;

        SetImportEnabled(true);
        SetOpenEnabled(false);
        SetRemoveEnabled(false);
        SetReprocessEnabled(false);
        SetLoadMoreEnabled(false);
        SetWorkspaceOpenEnabled(false);
        SetWorkspaceRemoveEnabled(false);
    }

    /// <inheritdoc />
    public void SetStatus(string message)
    {
        statusLabel.Text = message;
    }

    /// <inheritdoc />
    public void SetDocumentsCount(int count)
    {
        documentsCountLabel.Text = string.Format(UiMessages.DocumentCount, count);
    }

    /// <inheritdoc />
    public void SetWorkspacesCount(int count)
    {
        workspacesCountLabel.Text = string.Format(UiMessages.WorkspaceCount, count);
    }

    /// <inheritdoc />
    public void ShowInformation(
        string message,
        string title,
        long expectedSessionRevision = 0)
    {
        ShowSessionBoundMessage(
            message,
            title,
            MessageBoxButtons.OK,
            MessageBoxIcon.Information,
            expectedSessionRevision);
    }

    /// <inheritdoc />
    public void ShowWarning(
        string message,
        string title,
        long expectedSessionRevision = 0)
    {
        ShowSessionBoundMessage(
            message,
            title,
            MessageBoxButtons.OK,
            MessageBoxIcon.Warning,
            expectedSessionRevision);
    }

    /// <inheritdoc />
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

    /// <inheritdoc />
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

    /// <inheritdoc />
    public bool ConfirmWorkspaceRemoval(
        string workspaceName,
        long expectedSessionRevision = 0)
    {
        DialogResult result =
            ShowSessionBoundMessage(
                UiMessages.ConfirmDeleteWorkspace(workspaceName),
                UiMessages.DeleteWorkspace,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                expectedSessionRevision);

        return result == DialogResult.Yes;
    }

    /// <summary>
    /// Displays a session-bound confirmation before replacing a stale
    /// workspace presentation with its latest persisted state.
    /// </summary>
    /// <param name="workspaceName">The workspace being refreshed.</param>
    /// <param name="expectedSessionRevision">
    /// The authenticated security-session revision that owns the dialog.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the user confirms the refresh;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    public bool ConfirmWorkspaceRefresh(
        string workspaceName,
        long expectedSessionRevision = 0)
    {
        DialogResult result =
            ShowSessionBoundMessage(
                UiMessages.ConfirmRefreshWorkspace(workspaceName),
                UiMessages.WorkspaceChangedTitle,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                expectedSessionRevision);

        return result == DialogResult.Yes;
    }

    /// <summary>
    /// Displays a modal message through the security-session-bound dialog coordinator.
    /// </summary>
    /// <param name="message">The message displayed in the dialog.</param>
    /// <param name="title">The dialog title.</param>
    /// <param name="buttons">The buttons displayed by the dialog.</param>
    /// <param name="icon">The dialog icon.</param>
    /// <param name="expectedSessionRevision">The authenticated session revision that owns the dialog.</param>
    /// <returns>The dialog result returned by the coordinator.</returns>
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

    /// <inheritdoc />
    public void ShowDocuments(
        IReadOnlyList<DocumentListItem> documents)
    {
        Guid? previouslySelectedDocumentId =
            SelectedDocumentId;

        bool wasUpdatingDocumentGrid =
            _isUpdatingDocumentGrid;

        _isUpdatingDocumentGrid = true;

        try
        {
            _searchResults.Clear();

            documentGridView.DataSource = null;
            documentGridView.Columns.Clear();
            documentGridView.AutoGenerateColumns = false;

            documentGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "documentNameColumn",
                    HeaderText = UiMessages.FileNameColumnHeader,
                    DataPropertyName = nameof(DocumentListItem.FileName),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = 40
                });

            documentGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "documentTypeColumn",
                    HeaderText = UiMessages.TypeColumnHeader,
                    DataPropertyName = nameof(DocumentListItem.Type),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = 15
                });

            documentGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "documentImportedColumn",
                    HeaderText = UiMessages.ImportedColumnHeader,
                    DataPropertyName = nameof(DocumentListItem.Imported),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = 25,
                    DefaultCellStyle = new DataGridViewCellStyle
                    {
                        Format = "g"
                    }
                });

            documentGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "documentProcessingStateColumn",
                    HeaderText = UiMessages.StatusColumnHeader,
                    DataPropertyName = nameof(DocumentListItem.ProcessingState),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = 20
                });

            List<DocumentListItem> documentItems =
                [.. documents];

            documentGridView.DataSource = documentItems;

            documentGridView.Visible = documentItems.Count > 0;
            emptyStateLabel.Visible = documentItems.Count == 0;

            Guid? documentIdToSelect =
                previouslySelectedDocumentId
                ?? (documentItems.Count > 0
                    ? documentItems[0].Id
                    : null);

            // Binding can establish a new current cell automatically.
            // Clear both selection representations before restoring the
            // intended document identity.
            SetSelectedDocumentId(documentIdToSelect);

            SetLoadMoreEnabled(false);
        }
        finally
        {
            _isUpdatingDocumentGrid =
                wasUpdatingDocumentGrid;
        }
    }

    /// <inheritdoc />
    public void ShowSearchResults(
        IReadOnlyList<SearchResultListItem> results)
    {
        _isUpdatingDocumentGrid = true;

        try
        {
            _searchResults.Clear();
            _searchResults.AddRange(results);

            documentGridView.Visible = false;
            documentGridView.DataSource = null;
            documentGridView.Columns.Clear();

            documentGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "searchDisplayNameColumn",
                    HeaderText = UiMessages.NameColumnHeader,
                    DataPropertyName =
                        nameof(SearchResultListItem.DisplayName),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
                });

            documentGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "searchFileNameColumn",
                    HeaderText = UiMessages.FileColumnHeader,
                    DataPropertyName =
                        nameof(SearchResultListItem.FileName),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
                });

            documentGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "searchSnippetColumn",
                    HeaderText = UiMessages.MatchColumnHeader,
                    DataPropertyName =
                        nameof(SearchResultListItem.Snippet),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill
                });

            documentGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "searchMatchCountColumn",
                    HeaderText = UiMessages.MatchesColumnHeader,
                    DataPropertyName =
                        nameof(SearchResultListItem.MatchCount),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.None,
                    Width = 80
                });

            documentGridView.DataSource = _searchResults;

            documentGridView.Visible = results.Count > 0;
            emptyStateLabel.Visible = results.Count == 0;
        }
        finally
        {
            _isUpdatingDocumentGrid = false;
        }
    }

    /// <inheritdoc />
    public void AppendSearchResults(
        IReadOnlyList<SearchResultListItem> results)
    {
        if (results.Count == 0)
        {
            return;
        }

        _isUpdatingDocumentGrid = true;

        try
        {
            _searchResults.AddRange(results);

            documentGridView.Visible = false;
            documentGridView.DataSource = null;
            documentGridView.DataSource = _searchResults;

            documentGridView.Visible = true;
            emptyStateLabel.Visible = false;
        }
        finally
        {
            _isUpdatingDocumentGrid = false;
        }
    }

    /// <inheritdoc />
    public void ShowWorkspaces(
        IReadOnlyList<WorkspaceListItem> workspaces)
    {
        _isUpdatingWorkspaceGrid = true;

        try
        {
            workspaceGridView.DataSource = null;
            workspaceGridView.Columns.Clear();
            workspaceGridView.AutoGenerateColumns = false;

            workspaceGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "workspaceNameColumn",
                    HeaderText = UiMessages.WorkspaceNameColumnHeader,
                    DataPropertyName = nameof(WorkspaceListItem.WorkspaceName),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = 22
                });

            workspaceGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "workspaceDescriptionColumn",
                    HeaderText = UiMessages.DescriptionColumnHeader,
                    DataPropertyName = nameof(WorkspaceListItem.Description),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = 25
                });

            workspaceGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "workspaceFilesColumn",
                    HeaderText = UiMessages.FilesColumnHeader,
                    DataPropertyName = nameof(WorkspaceListItem.Files),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = 33
                });

            workspaceGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "workspaceLastUpdatedColumn",
                    HeaderText = UiMessages.LastUpdatedColumnHeader,
                    DataPropertyName = nameof(WorkspaceListItem.LastUpdated),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = 20,
                    DefaultCellStyle = new DataGridViewCellStyle
                    {
                        Format = "g"
                    }
                });

            workspaceGridView.DataSource = workspaces.ToList();

            workspaceGridView.Visible = workspaces.Count > 0;
            workspaceEmptyStateLabel.Visible = workspaces.Count == 0;

            if (workspaces.Count > 0)
            {
                workspaceGridView.ClearSelection();
                workspaceGridView.Rows[0].Selected = true;
                workspaceGridView.CurrentCell =
                    workspaceGridView.Rows[0].Cells[0];
            }
        }
        finally
        {
            _isUpdatingWorkspaceGrid = false;
        }

        WorkspaceSelectionChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <inheritdoc />
    public void ShowEmptyState()
    {
        _isUpdatingDocumentGrid = true;

        try
        {
            _searchResults.Clear();

            documentGridView.DataSource = null;
            documentGridView.Visible = false;
            emptyStateLabel.Visible = true;

            SetLoadMoreEnabled(false);
        }
        finally
        {
            _isUpdatingDocumentGrid = false;
        }
    }
}
