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
    /// Provides the authoritative security-session snapshot for guarded UI actions.
    /// </summary>
    private readonly IApplicationSecuritySession _applicationSecuritySession;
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
    /// Tracks the modal progress dialog for the currently running vault operation.
    /// </summary>
    private VaultOperationProgressDialog? _vaultOperationProgressDialog;

    /// <summary>
    /// Queues terminal messages until the active vault-operation progress dialog has closed.
    /// </summary>
    private readonly Queue<DeferredSessionBoundMessage> _deferredVaultOperationMessages = new();

    /// <summary>
    /// Captures the safe message data and authenticated-session revision for a deferred dialog.
    /// </summary>
    /// <param name="Message">The safe message to display.</param>
    /// <param name="Title">The dialog title.</param>
    /// <param name="Buttons">The buttons appropriate for the message.</param>
    /// <param name="Icon">The semantic message icon.</param>
    /// <param name="ExpectedSessionRevision">The session revision authorized to receive the message.</param>
    private sealed record DeferredSessionBoundMessage(
        string Message,
        string Title,
        MessageBoxButtons Buttons,
        MessageBoxIcon Icon,
        long ExpectedSessionRevision);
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
    /// Records whether the current main-form presentation belongs to an authenticated session.
    /// </summary>
    private bool _isAuthenticatedState;
    /// <summary>
    /// Prevents normal UI interaction while whole-vault restore maintenance is active.
    /// </summary>
    private bool _isVaultMaintenanceInProgress;
    /// <summary>
    /// Retains presenter-owned continuation availability while the view is in maintenance mode.
    /// </summary>
    private bool _isLoadMoreAvailable;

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
        _applicationSecuritySession = session;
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
        backupVaultMenuItem.Click += OnVaultBackupButtonClick;
        restoreVaultMenuItem.Click += OnVaultRestoreButtonClick;
        checkVaultHealthMenuItem.Click += OnVaultHealthCheckButtonClick;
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
    public event EventHandler? VaultBackupRequested;

    /// <inheritdoc />
    public event EventHandler? VaultRestoreRequested;

    /// <inheritdoc />
    public event EventHandler? VaultHealthCheckRequested;

    /// <inheritdoc />
    public event EventHandler? CancelVaultOperationRequested;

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
    public string? SelectVaultBackupDestinationFilePath()
    {
        using SaveFileDialog dialog =
            CreateVaultBackupSaveFileDialog();

        return dialog.ShowDialog(this) == DialogResult.OK
            ? dialog.FileName
            : null;
    }

    /// <summary>
    /// Creates the native Save File dialog for publishing a single-file
    /// encrypted DeskVault backup package.
    /// </summary>
    /// <returns>The configured, undisplayed save-file dialog.</returns>
    internal static SaveFileDialog CreateVaultBackupSaveFileDialog()
    {
        return new SaveFileDialog
        {
            Title = UiMessages.VaultBackupTitle,
            AddExtension = true,
            CheckPathExists = true,
            DefaultExt = "dvaultbackup",
            FileName = UiMessages.DefaultVaultBackupFileName,
            Filter = UiMessages.SelectVaultBackupSaveFilter,
            FilterIndex = 1,

            // Package publication deliberately refuses replacement.
            // The dialog must not promise an overwrite action the writer cannot honour.
            OverwritePrompt = false,

            ValidateNames = true
        };
    }

    /// <inheritdoc />
    public string? SelectVaultRestoreBackupPath()
    {
        using OpenFileDialog dialog =
            CreateVaultRestoreBackupOpenFileDialog();

        return dialog.ShowDialog(this) == DialogResult.OK
            ? dialog.FileName
            : null;
    }

    /// <summary>
    /// Creates the native file-selection dialog for package and legacy-manifest restoration.
    /// </summary>
    /// <returns>The configured, undisplayed restore file dialog.</returns>
    internal static OpenFileDialog CreateVaultRestoreBackupOpenFileDialog()
    {
        return new OpenFileDialog
        {
            Title = UiMessages.VaultRestoreTitle,
            CheckFileExists = true,
            CheckPathExists = true,
            Multiselect = false,
            Filter = UiMessages.SelectVaultRestoreBackupFilter,
            FilterIndex = 1
        };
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
    /// Raises the request to create a validated encrypted vault backup.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data.</param>
    private void OnVaultBackupButtonClick(
        object? sender,
        EventArgs e)
    {
        VaultBackupRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises the request to restore a complete published vault backup.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data.</param>
    private void OnVaultRestoreButtonClick(
        object? sender,
        EventArgs e)
    {
        VaultRestoreRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Raises the request to assess the current vault health.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data.</param>
    private void OnVaultHealthCheckButtonClick(
        object? sender,
        EventArgs e)
    {
        VaultHealthCheckRequested?.Invoke(this, EventArgs.Empty);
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
        importButton.Enabled = enabled && !_isVaultMaintenanceInProgress;
    }

    /// <inheritdoc />
    public void SetOpenEnabled(bool enabled)
    {
        openButton.Enabled = enabled && !_isVaultMaintenanceInProgress;
    }

    /// <inheritdoc />
    public void SetRemoveEnabled(bool enabled)
    {
        removeButton.Enabled = enabled && !_isVaultMaintenanceInProgress;
    }

    /// <inheritdoc />
    public void SetReprocessEnabled(bool enabled)
    {
        reprocessButton.Enabled = enabled && !_isVaultMaintenanceInProgress;
    }

    /// <inheritdoc />
    public void SetWorkspaceOpenEnabled(bool enabled)
    {
        openWorkspaceButton.Enabled = enabled && !_isVaultMaintenanceInProgress;
    }

    /// <inheritdoc />
    public void SetWorkspaceRemoveEnabled(bool enabled)
    {
        removeWorkspaceButton.Enabled = enabled && !_isVaultMaintenanceInProgress;
    }

    /// <inheritdoc />
    public void SetLoadMoreEnabled(bool enabled)
    {
        _isLoadMoreAvailable = enabled;

        bool available =
            enabled &&
            !_isVaultMaintenanceInProgress;

        loadMoreButton.Enabled = available;
        loadMoreButton.Visible = available;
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

        _isAuthenticatedState = false;
        // Preserve the maintenance gate across a session transition.
        // It is cleared only after the presenter proves that admission is safe to reopen.
        SetVaultOperationControlsEnabled(false);
        SetVaultOperationCancellationState(false, false);

        SetStatus(UiMessages.LockedSessionStatus);

        // An unresolved recovery boundary must not offer reauthentication as a bypass.
        bool unlockAvailable = !_isVaultMaintenanceInProgress;
        unlockButton.Available = unlockAvailable;
        unlockButton.Visible = unlockAvailable;
        unlockButton.Enabled = unlockAvailable;
    }

    /// <inheritdoc />
    public void ShowAuthenticatedState()
    {
        _isAuthenticatedState = true;
        bool interactionEnabled = !_isVaultMaintenanceInProgress;

        searchTextBox.Enabled = interactionEnabled;
        searchFileTypeComboBox.Enabled = interactionEnabled;
        searchButton.Enabled = interactionEnabled;
        clearSearchButton.Enabled = interactionEnabled;
        createWorkspaceButton.Enabled = interactionEnabled;

        unlockButton.Visible = false;

        // A later authenticated-state notification must not re-enable unlocking
        // while whole-vault recovery remains unresolved.
        unlockButton.Enabled = !_isVaultMaintenanceInProgress;

        SetImportEnabled(true);
        SetOpenEnabled(false);
        SetRemoveEnabled(false);
        SetReprocessEnabled(false);
        SetLoadMoreEnabled(false);
        SetWorkspaceOpenEnabled(false);
        SetWorkspaceRemoveEnabled(false);

        SetVaultOperationControlsEnabled(true);
        SetVaultOperationCancellationState(false, false);
    }

    /// <inheritdoc />
    public void SetStatus(string message)
    {
        statusLabel.Text = message;
    }

    /// <inheritdoc />
    public void SetVaultOperationControlsEnabled(bool enabled)
    {
        // Keep the Operations menu discoverable in every session state. Only
        // its protected commands are enabled when the presenter authorizes use.
        bool commandsEnabled =
            _isAuthenticatedState &&
            !_isVaultMaintenanceInProgress &&
            enabled;

        backupVaultMenuItem.Enabled = commandsEnabled;
        restoreVaultMenuItem.Enabled = commandsEnabled;
        checkVaultHealthMenuItem.Enabled = commandsEnabled;
    }

    /// <inheritdoc />
    public void SetVaultOperationCancellationState(
        bool operationInProgress,
        bool canCancel)
    {
        VaultOperationProgressDialog? progressDialog =
            _vaultOperationProgressDialog;

        if (progressDialog is null ||
            progressDialog.IsDisposed ||
            progressDialog.Disposing)
        {
            return;
        }

        bool cancellationEnabled =
            _isAuthenticatedState &&
            operationInProgress &&
            canCancel;

        progressDialog.SetCancellationEnabled(cancellationEnabled);
    }

    /// <inheritdoc />
    public void UpdateVaultOperationProgress(
        string message,
        int? completedDocuments = null,
        int? totalDocuments = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        VaultOperationProgressDialog? progressDialog =
            _vaultOperationProgressDialog;

        if (progressDialog is null ||
            progressDialog.IsDisposed ||
            progressDialog.Disposing)
        {
            return;
        }

        progressDialog.UpdateProgress(
            message,
            completedDocuments,
            totalDocuments);
    }

    /// <inheritdoc />
    public void UpdateVaultHealthAssessmentProgress(
        string currentStageMessage,
        string? checkName,
        bool isFinalizing)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currentStageMessage);

        VaultOperationProgressDialog? progressDialog =
            _vaultOperationProgressDialog;

        if (progressDialog is null ||
            progressDialog.IsDisposed ||
            progressDialog.Disposing)
        {
            return;
        }

        progressDialog.UpdateHealthAssessmentProgress(
            currentStageMessage,
            checkName,
            isFinalizing);
    }

    /// <inheritdoc />
    public async Task ShowVaultOperationProgressDialogAsync(
        string windowTitle,
        string heading,
        string description,
        string initialStage,
        long expectedSessionRevision,
        Func<Task> operation,
        DeskVault.UI.Views.VaultOperationProgressPresentationMode presentationMode =
            DeskVault.UI.Views.VaultOperationProgressPresentationMode.StandardVaultOperation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowTitle);
        ArgumentException.ThrowIfNullOrWhiteSpace(heading);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentException.ThrowIfNullOrWhiteSpace(initialStage);
        ArgumentNullException.ThrowIfNull(operation);

        ObjectDisposedException.ThrowIf(IsDisposed || Disposing, this);

        if (InvokeRequired)
        {
            throw new InvalidOperationException(
                "The vault-operation progress dialog must be opened on the main form's owning UI thread.");
        }

        if (_vaultOperationProgressDialog is not null)
        {
            throw new InvalidOperationException(
                "A vault-operation progress dialog is already active.");
        }

        using VaultOperationProgressDialog progressDialog =
            new(
                windowTitle,
                heading,
                description,
                initialStage,
                presentationMode);

        _vaultOperationProgressDialog = progressDialog;

        Task? operationTask = null;

        void shownHandler(object? _1, EventArgs _2)
        {
            // Starting from Shown ensures the modal surface is visible before
            // the operation begins and can receive marshalled progress updates.
            operationTask = ExecuteVaultOperationAsync(
                progressDialog,
                operation);
        }

        void cancelHandler(object? _1, EventArgs _2) =>
            CancelVaultOperationRequested?.Invoke(this, EventArgs.Empty);

        progressDialog.Shown += shownHandler;
        progressDialog.CancelRequested += cancelHandler;

        try
        {
            try
            {
                _dialogCoordinator.ShowDialog(
                    progressDialog,
                    expectedSessionRevision,
                    this);
            }
            finally
            {
                // Session revocation can close the modal surface while the
                // underlying operation is still unwinding. Always drain it.
                if (operationTask is not null)
                {
                    await operationTask;
                }
            }
        }
        finally
        {
            progressDialog.Shown -= shownHandler;
            progressDialog.CancelRequested -= cancelHandler;

            if (ReferenceEquals(
                    _vaultOperationProgressDialog,
                    progressDialog))
            {
                _vaultOperationProgressDialog = null;
            }
        }

        // The modal progress coordinator has now returned and the operation task
        // has been drained. Dispose the progress surface before displaying a sibling dialog.
        if (!progressDialog.IsDisposed)
        {
            progressDialog.Dispose();
        }

        DrainDeferredVaultOperationMessages();
    }

    /// <summary>
    /// Runs the presenter-owned operation and closes the progress dialog when
    /// the operation reaches a terminal state.
    /// </summary>
    /// <param name="progressDialog">The active progress dialog.</param>
    /// <param name="operation">The presenter-owned asynchronous operation.</param>
    /// <returns>A task representing operation execution.</returns>
    private static async Task ExecuteVaultOperationAsync(
        VaultOperationProgressDialog progressDialog,
        Func<Task> operation)
    {
        try
        {
            await operation();
        }
        finally
        {
            if (!progressDialog.IsDisposed && !progressDialog.Disposing)
            {
                progressDialog.Complete();
            }
        }
    }

    /// <inheritdoc />
    public void SetVaultMaintenanceInProgress(bool inProgress)
    {
        _isVaultMaintenanceInProgress = inProgress;

        if (inProgress)
        {
            // The transition into maintenance is not a user-cancellable boundary.
            SetVaultOperationCancellationState(false, false);
            // A maintenance transition independently closes both menu commands.
            // They remain disabled after maintenance ends until the presenter
            // explicitly reopens admission through SetVaultOperationControlsEnabled.
            SetVaultOperationControlsEnabled(false);
        }

        bool interactive =
            _isAuthenticatedState &&
            !inProgress;

        searchTextBox.Enabled = interactive;
        searchFileTypeComboBox.Enabled = interactive;
        searchButton.Enabled = interactive;
        clearSearchButton.Enabled = interactive;
        documentGridView.Enabled = interactive;
        workspaceGridView.Enabled = interactive;

        createWorkspaceButton.Enabled = interactive;
        SetImportEnabled(interactive);

        if (inProgress)
        {
            SetOpenEnabled(false);
            SetRemoveEnabled(false);
            SetReprocessEnabled(false);
            loadMoreButton.Enabled = false;
            loadMoreButton.Visible = false;
            SetWorkspaceOpenEnabled(false);
            SetWorkspaceRemoveEnabled(false);
        }
        else if (interactive)
        {
            SetOpenEnabled(SelectedDocumentId.HasValue);
            SetRemoveEnabled(SelectedDocumentId.HasValue);
            SetReprocessEnabled(SelectedDocumentId.HasValue);
            SetWorkspaceOpenEnabled(SelectedWorkspaceId.HasValue);
            SetWorkspaceRemoveEnabled(SelectedWorkspaceId.HasValue);
        }

        SetLoadMoreEnabled(_isLoadMoreAvailable);
    }

    /// <inheritdoc />
    public void ShowVaultAccessUnavailableState(string message)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);

        CompleteVaultOperationProgressDialog();

        // Keep a durable view-level gate until the presenter explicitly resumes
        // after the Application/Infrastructure recovery boundary is safe.
        _isVaultMaintenanceInProgress = true;

        // Reuse the established locked-state cleanup so no protected document
        // or workspace presentation remains available during unresolved recovery.
        ShowLockedState();

        // An authenticated user must not be offered normal reauthentication
        // as a way to bypass the unresolved whole-vault recovery boundary.
        // Available is cleared explicitly because ShowLockedState made this
        // ToolStripItem available before the recovery-blocked state was applied.
        unlockButton.Available = false;
        unlockButton.Visible = false;
        unlockButton.Enabled = false;
        SetStatus(message);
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
    public bool ShowVaultHealthResults(
        DeskVault.UI.Views.VaultHealthResultsViewData viewModel,
        long expectedSessionRevision)
    {
        ArgumentNullException.ThrowIfNull(viewModel);

        ObjectDisposedException.ThrowIf(IsDisposed || Disposing, this);

        if (InvokeRequired)
        {
            throw new InvalidOperationException(
                "Vault-health results must be displayed on the MainForm owning UI thread.");
        }

        bool checkAgain;

        // The using scope ends before the Presenter can request another assessment.
        using (var dialog = new VaultHealthResultsDialog(
            viewModel,
            summary => CopyVaultHealthDiagnosticSummary(
                summary,
                expectedSessionRevision)))
        {
            DialogResult result = _dialogCoordinator.ShowDialog(
                dialog,
                expectedSessionRevision,
                this);

            // The coordinator returns Retry only while the initiating revision remains authorized.
            checkAgain = result == DialogResult.Retry;
        }

        return checkAgain;
    }

    /// <summary>
    /// Copies only the controlled diagnostic summary generated by the health presentation mapper.
    /// </summary>
    /// <param name="summary">The immutable safe diagnostic summary.</param>
    /// <param name="expectedSessionRevision">
    /// The authenticated-session revision that requested the results dialog.
    /// </param>
    /// <exception cref="ExternalException">
    /// Thrown when the operating-system clipboard cannot accept the summary.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when clipboard access is unavailable.
    /// </exception>
    private void CopyVaultHealthDiagnosticSummary(
        string summary,
        long expectedSessionRevision)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(summary);

        try
        {
            // A results dialog may remain visible while a session transition is
            // being processed. Revalidate authorization at the clipboard boundary.
            var currentSnapshot = _applicationSecuritySession.CurrentSnapshot;

            if (!currentSnapshot.IsProtectedAccessAvailable ||
                currentSnapshot.Revision != expectedSessionRevision)
            {
                throw new InvalidOperationException(
                    "The vault-health results no longer belong to the current authorized session.");
            }

            Clipboard.SetText(summary);
        }
        catch (Exception exception) when (
            exception is System.Runtime.InteropServices.ExternalException or
            InvalidOperationException or
            System.Threading.ThreadStateException)
        {
            // Log only the failure type. Never log the copied diagnostic content.
            _logger.LogWarning(
                "Vault-health diagnostic summary copy failed. FailureType={FailureType}.",
                exception.GetType().Name);

            throw;
        }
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

    /// <inheritdoc />
    public bool ConfirmVaultRestore(
        long expectedSessionRevision = 0)
    {
        DialogResult result =
            ShowSessionBoundMessage(
                UiMessages.ConfirmVaultRestoreMessage,
                UiMessages.VaultRestoreTitle,
                MessageBoxButtons.YesNo,
                MessageBoxIcon.Warning,
                expectedSessionRevision);

        return result == DialogResult.Yes;
    }

    /// <inheritdoc />
    public bool ConfirmVaultBackup(
        long expectedSessionRevision = 0)
    {
        DialogResult result =
            ShowSessionBoundMessage(
                UiMessages.ConfirmVaultBackupMessage,
                UiMessages.VaultBackupTitle,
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
        if (_vaultOperationProgressDialog is not null)
        {
            // Outcome dialogs are non-interactive acknowledgements. Queue them
            // while the progress coordinator owns the modal stack; opening one
            // here would create a nested modal dialog over the active progress form.
            if (buttons != MessageBoxButtons.OK)
            {
                throw new InvalidOperationException(
                    "A confirmation dialog cannot be opened during a vault-operation progress dialog.");
            }

            _deferredVaultOperationMessages.Enqueue(
                new DeferredSessionBoundMessage(
                    message,
                    title,
                    buttons,
                    icon,
                    expectedSessionRevision));

            CompleteVaultOperationProgressDialog();
            return DialogResult.None;
        }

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
    /// Displays queued terminal messages only after the progress modal has
    /// returned and its operation task has been drained.
    /// </summary>
    private void DrainDeferredVaultOperationMessages()
    {
        if (_vaultOperationProgressDialog is not null)
        {
            return;
        }

        if (IsDisposed || Disposing)
        {
            _deferredVaultOperationMessages.Clear();
            return;
        }

        if (InvokeRequired)
        {
            throw new InvalidOperationException(
                "Deferred vault-operation messages must be displayed on the main form's owning UI thread.");
        }

        while (_deferredVaultOperationMessages.Count > 0)
        {
            DeferredSessionBoundMessage deferredMessage =
                _deferredVaultOperationMessages.Dequeue();

            using SessionBoundMessageDialog dialog =
                new(
                    deferredMessage.Message,
                    deferredMessage.Title,
                    deferredMessage.Buttons,
                    deferredMessage.Icon);

            _dialogCoordinator.ShowDialog(
                dialog,
                deferredMessage.ExpectedSessionRevision,
                this);
        }
    }

    /// <summary>
    /// Closes the active progress surface before another session-bound modal
    /// message is displayed for the same operation.
    /// </summary>
    private void CompleteVaultOperationProgressDialog()
    {
        VaultOperationProgressDialog? progressDialog =
            _vaultOperationProgressDialog;

        if (progressDialog is null ||
            progressDialog.IsDisposed ||
            progressDialog.Disposing)
        {
            return;
        }

        if (InvokeRequired)
        {
            throw new InvalidOperationException(
                "Vault-operation dialog completion must run on the main form's owning UI thread.");
        }

        progressDialog.Complete();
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
                    FillWeight = 34
                });

            documentGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "documentTypeColumn",
                    HeaderText = UiMessages.TypeColumnHeader,
                    DataPropertyName = nameof(DocumentListItem.Type),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = 13
                });

            documentGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "documentImportedColumn",
                    HeaderText = UiMessages.ImportedColumnHeader,
                    DataPropertyName = nameof(DocumentListItem.Imported),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = 21,
                    DefaultCellStyle = new DataGridViewCellStyle
                    {
                        Format = "g"
                    }
                });

            documentGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "documentProcessingStateColumn",
                    HeaderText = UiMessages.ProcessingColumnHeader,
                    DataPropertyName = nameof(DocumentListItem.ProcessingState),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = 16
                });

            documentGridView.Columns.Add(
                new DataGridViewTextBoxColumn
                {
                    Name = "documentKeywordSearchAvailabilityColumn",
                    HeaderText = UiMessages.KeywordSearchColumnHeader,
                    DataPropertyName = nameof(DocumentListItem.KeywordSearchAvailability),
                    AutoSizeMode = DataGridViewAutoSizeColumnMode.Fill,
                    FillWeight = 16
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
