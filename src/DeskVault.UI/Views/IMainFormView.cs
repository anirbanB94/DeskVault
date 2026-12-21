namespace DeskVault.UI.Views;

/// <summary>
/// Defines the view contract used by the main form presenter to interact
/// with the main application window.
/// </summary>
public interface IMainFormView
{
    /// <summary>
    /// Occurs when the user requests document import.
    /// </summary>
    event EventHandler ImportRequested;

    /// <summary>
    /// Occurs when the user requests to open the selected document.
    /// </summary>
    event EventHandler OpenRequested;

    /// <summary>
    /// Occurs when the user requests removal of the selected document.
    /// </summary>
    event EventHandler RemoveDocumentRequested;

    /// <summary>
    /// Occurs when the user requests reprocessing of the selected document.
    /// </summary>
    event EventHandler ReprocessRequested;

    /// <summary>
    /// Occurs when the selected document changes.
    /// </summary>
    event EventHandler DocumentSelectionChanged;

    /// <summary>
    /// Occurs when the user submits a search request.
    /// </summary>
    event EventHandler SearchRequested;

    /// <summary>
    /// Occurs when the user requests the next page of search results.
    /// </summary>
    event EventHandler? LoadMoreSearchResultsRequested;

    /// <summary>
    /// Occurs when the selected workspace changes.
    /// </summary>
    event EventHandler WorkspaceSelectionChanged;

    /// <summary>
    /// Occurs when the user requests creation of a workspace.
    /// </summary>
    event EventHandler WorkspaceCreateRequested;

    /// <summary>
    /// Occurs when the user requests to open the selected workspace.
    /// </summary>
    event EventHandler WorkspaceOpenRequested;

    /// <summary>
    /// Occurs when the user requests deletion of the selected workspace.
    /// </summary>
    event EventHandler DeleteWorkspaceRequested;

    /// <summary>
    /// Occurs when the user requests creation of a vault backup.
    /// </summary>
    event EventHandler VaultBackupRequested;

    /// <summary>
    /// Occurs when the user requests restoration from a published vault backup.
    /// </summary>
    event EventHandler VaultRestoreRequested;

    /// <summary>
    /// Occurs when the user requests an on-demand vault-health assessment.
    /// </summary>
    event EventHandler VaultHealthCheckRequested;

    /// <summary>
    /// Occurs when the user requests cancellation at a supported safe boundary.
    /// </summary>
    event EventHandler CancelVaultOperationRequested;

    /// <summary>
    /// Gets the identifier of the currently selected document.
    /// </summary>
    Guid? SelectedDocumentId { get; }

    /// <summary>
    /// Gets the file name of the currently selected document.
    /// </summary>
    string? SelectedDocumentFileName { get; }

    /// <summary>
    /// Displays a file-selection dialog for document import.
    /// </summary>
    /// <returns>
    /// The selected file path, or <see langword="null"/> when no file is selected.
    /// </returns>
    string? SelectFileToImport();

    /// <summary>
    /// Displays a native Save File dialog for a complete encrypted
    /// single-file DeskVault backup package.
    /// </summary>
    /// <returns>
    /// The selected destination package file path, or <see langword="null"/>
    /// when the dialog is cancelled.
    /// </returns>
    string? SelectVaultBackupDestinationFilePath();

    /// <summary>
    /// Displays a native file picker for a DeskVault backup package or a legacy backup manifest.
    /// </summary>
    /// <returns>
    /// The selected package or manifest path, or <see langword="null"/> when cancelled.
    /// </returns>
    string? SelectVaultRestoreBackupPath();

    /// <summary>
    /// Gets the current search text.
    /// </summary>
    string? SearchText { get; }

    /// <summary>
    /// Gets the currently selected search file-type filter.
    /// </summary>
    string? SearchFileType { get; }

    /// <summary>
    /// Gets the identifier of the currently selected workspace.
    /// </summary>
    Guid? SelectedWorkspaceId { get; }

    /// <summary>
    /// Gets the name of the currently selected workspace.
    /// </summary>
    string? SelectedWorkspaceName { get; }

    /// <summary>
    /// Displays the workspace-creation dialog.
    /// </summary>
    /// <returns>
    /// The workspace creation request when submitted, or
    /// <see langword="null"/> when the dialog is cancelled.
    /// </returns>
    WorkspaceCreateRequest? ShowCreateWorkspaceDialog();

    /// <summary>
    /// Sets the selected document.
    /// </summary>
    /// <param name="documentId">
    /// The document identifier to select, or <see langword="null"/> to clear the selection.
    /// </param>
    void SetSelectedDocumentId(Guid? documentId);

    /// <summary>
    /// Sets the selected workspace.
    /// </summary>
    /// <param name="workspaceId">
    /// The workspace identifier to select, or <see langword="null"/> to clear the selection.
    /// </param>
    void SetSelectedWorkspaceId(Guid? workspaceId);

    /// <summary>
    /// Enables or disables the document import action.
    /// </summary>
    /// <param name="enabled">
    /// <see langword="true"/> to enable the action; otherwise,
    /// <see langword="false"/>.
    /// </param>
    void SetImportEnabled(bool enabled);

    /// <summary>
    /// Enables or disables the document open action.
    /// </summary>
    /// <param name="enabled">
    /// <see langword="true"/> to enable the action; otherwise,
    /// <see langword="false"/>.
    /// </param>
    void SetOpenEnabled(bool enabled);

    /// <summary>
    /// Enables or disables the document removal action.
    /// </summary>
    /// <param name="enabled">
    /// <see langword="true"/> to enable the action; otherwise,
    /// <see langword="false"/>.
    /// </param>
    void SetRemoveEnabled(bool enabled);

    /// <summary>
    /// Enables or disables the document reprocessing action.
    /// </summary>
    /// <param name="enabled">
    /// <see langword="true"/> to enable the action; otherwise,
    /// <see langword="false"/>.
    /// </param>
    void SetReprocessEnabled(bool enabled);

    /// <summary>
    /// Enables or disables the action for loading more search results.
    /// </summary>
    /// <param name="enabled">
    /// <see langword="true"/> to enable the action; otherwise,
    /// <see langword="false"/>.
    /// </param>
    void SetLoadMoreEnabled(bool enabled);

    /// <summary>
    /// Enables or disables the workspace open action.
    /// </summary>
    /// <param name="enabled">
    /// <see langword="true"/> to enable the action; otherwise,
    /// <see langword="false"/>.
    /// </param>
    void SetWorkspaceOpenEnabled(bool enabled);

    /// <summary>
    /// Enables or disables the workspace removal action.
    /// </summary>
    /// <param name="enabled">
    /// <see langword="true"/> to enable the action; otherwise,
    /// <see langword="false"/>.
    /// </param>
    void SetWorkspaceRemoveEnabled(bool enabled);

    /// <summary>
    /// Updates the status message displayed by the main form.
    /// </summary>
    /// <param name="message">The status message to display.</param>
    void SetStatus(string message);

    /// <summary>
    /// Enables or disables the authenticated-user backup, restore and health-assessment entry points.
    /// </summary>
    /// <param name="enabled">
    /// <see langword="true"/> when a new operation may be submitted; otherwise,
    /// <see langword="false"/>.
    /// </param>
    void SetVaultOperationControlsEnabled(bool enabled);

    /// <summary>
    /// Updates the visibility and enabled state of the safe-boundary cancellation action.
    /// </summary>
    /// <param name="operationInProgress">
    /// <see langword="true"/> while a backup, restore or health assessment is running.
    /// </param>
    /// <param name="canCancel">
    /// <see langword="true"/> only when the Application progress contract permits cancellation.
    /// </param>
    void SetVaultOperationCancellationState(
        bool operationInProgress,
        bool canCancel);

    /// <summary>
    /// Displays a session-bound modal progress dialog and runs the supplied
    /// vault operation after the dialog has been shown.
    /// </summary>
    /// <param name="windowTitle">The progress-window title.</param>
    /// <param name="heading">The prominent operation heading.</param>
    /// <param name="description">The operation description.</param>
    /// <param name="initialStage">The initial safe stage description.</param>
    /// <param name="expectedSessionRevision">The authenticated session revision that owns the operation.</param>
    /// <param name="operation">The asynchronous operation run while the dialog is active.</param>
    /// <param name="presentationMode">The progress layout required by the operation.</param>
    /// <returns>A task representing the progress dialog and operation lifetime.</returns>
    Task ShowVaultOperationProgressDialogAsync(
        string windowTitle,
        string heading,
        string description,
        string initialStage,
        long expectedSessionRevision,
        Func<Task> operation,
        VaultOperationProgressPresentationMode presentationMode =
            VaultOperationProgressPresentationMode.StandardVaultOperation);

    /// <summary>
    /// Updates the safe stage description shown in the active vault-operation dialog.
    /// </summary>
    /// <param name="message">The stage description reported by the Application progress contract.</param>
    /// <param name="completedDocuments">The number of completely captured or verified documents, or null for an indeterminate stage.</param>
    /// <param name="totalDocuments">The total number of documents, or null for an indeterminate stage.</param>
    void UpdateVaultOperationProgress(
        string message,
        int? completedDocuments = null,
        int? totalDocuments = null);
    /// <summary>
    /// Updates the current health-assessment stage and retains the execution
    /// status of each health check in the active progress dialog.
    /// </summary>
    /// <param name="currentStageMessage">The safe description of the current stage.</param>
    /// <param name="checkName">
    /// The safe name of the health check that has started, or null during finalization.
    /// </param>
    /// <param name="isFinalizing">
    /// True when the assessment is aggregating the collected results.
    /// </param>
    void UpdateVaultHealthAssessmentProgress(
        string currentStageMessage,
        string? checkName,
        bool isFinalizing);

    /// <summary>
    /// Enables or disables ordinary vault-facing main-form interaction while
    /// the whole-vault maintenance boundary is held.
    /// </summary>
    /// <param name="inProgress">
    /// <see langword="true"/> while restore maintenance is active.
    /// </param>
    void SetVaultMaintenanceInProgress(bool inProgress);

    /// <summary>
    /// Clears protected presentation and keeps normal vault access unavailable
    /// while restore recovery has not reached a safe, verified state.
    /// </summary>
    /// <param name="message">The safe status message displayed by the main form.</param>
    void ShowVaultAccessUnavailableState(string message);

    /// <summary>
    /// Updates the displayed document count.
    /// </summary>
    /// <param name="count">The number of documents to display.</param>
    void SetDocumentsCount(int count);

    /// <summary>
    /// Updates the displayed workspace count.
    /// </summary>
    /// <param name="count">The number of workspaces to display.</param>
    void SetWorkspacesCount(int count);

    /// <summary>
    /// Displays the completed health assessment in a separate session-bound results dialog.
    /// </summary>
    /// <param name="viewModel">The safe presentation model created from the Application assessment.</param>
    /// <param name="expectedSessionRevision">The authenticated session revision that owns the assessment.</param>
    /// <returns>
    /// <see langword="true"/> only when the user selects Check again while the owning
    /// session remains authorized; otherwise, <see langword="false"/>.
    /// </returns>
    bool ShowVaultHealthResults(
        VaultHealthResultsViewData viewModel,
        long expectedSessionRevision);

    /// <summary>
    /// Displays an informational message.
    /// </summary>
    /// <param name="message">The message to display.</param>
    /// <param name="title">The dialog title.</param>
    /// <param name="expectedSessionRevision">
    /// The authenticated security-session revision associated with the dialog.
    /// </param>
    void ShowInformation(
        string message,
        string title,
        long expectedSessionRevision = 0);

    /// <summary>
    /// Displays a warning message.
    /// </summary>
    /// <param name="message">The message to display.</param>
    /// <param name="title">The dialog title.</param>
    /// <param name="expectedSessionRevision">
    /// The authenticated security-session revision associated with the dialog.
    /// </param>
    void ShowWarning(
        string message,
        string title,
        long expectedSessionRevision = 0);

    /// <summary>
    /// Asks the user to confirm removal of a document.
    /// </summary>
    /// <param name="fileName">The name of the document to remove.</param>
    /// <param name="expectedSessionRevision">
    /// The authenticated security-session revision associated with the confirmation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the user confirms removal; otherwise,
    /// <see langword="false"/>.
    /// </returns>
    bool ConfirmRemoval(
        string fileName,
        long expectedSessionRevision = 0);

    /// <summary>
    /// Asks the user to confirm removal of a workspace.
    /// </summary>
    /// <param name="workspaceName">The name of the workspace to remove.</param>
    /// <param name="expectedSessionRevision">
    /// The authenticated security-session revision associated with the confirmation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the user confirms removal; otherwise,
    /// <see langword="false"/>.
    /// </returns>
    bool ConfirmWorkspaceRemoval(
        string workspaceName,
        long expectedSessionRevision = 0);

    /// <summary>
    /// Asks whether the user wants to reload the latest persisted workspace
    /// after a workspace revision conflict.
    /// </summary>
    /// <param name="workspaceName">The name of the workspace to refresh.</param>
    /// <param name="expectedSessionRevision">
    /// The authenticated security-session revision associated with the dialog.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the user confirms the refresh;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    bool ConfirmWorkspaceRefresh(
        string workspaceName,
        long expectedSessionRevision = 0);

    /// <summary>
    /// Asks the user to confirm replacement of the current vault by the selected backup.
    /// </summary>
    /// <param name="expectedSessionRevision">
    /// The authenticated security-session revision that owns the confirmation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the user confirms restoration; otherwise,
    /// <see langword="false"/>.
    /// </returns>
    bool ConfirmVaultRestore(long expectedSessionRevision = 0);

    /// <summary>
    /// Displays a confirmation before creating an encrypted vault backup.
    /// </summary>
    /// <param name="expectedSessionRevision">
    /// The authenticated security-session revision that owns the confirmation.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the user confirms; otherwise,
    /// <see langword="false"/>.
    /// </returns>
    bool ConfirmVaultBackup(long expectedSessionRevision = 0);

    /// <summary>
    /// Displays an error message.
    /// </summary>
    /// <param name="message">The error message to display.</param>
    /// <param name="title">The dialog title.</param>
    /// <param name="expectedSessionRevision">
    /// The authenticated security-session revision associated with the dialog.
    /// </param>
    void ShowError(
        string message,
        string title,
        long expectedSessionRevision = 0);

    /// <summary>
    /// Displays the supplied document list.
    /// </summary>
    /// <param name="documents">The documents to display.</param>
    void ShowDocuments(
        IReadOnlyList<DocumentListItem> documents);

    /// <summary>
    /// Displays the supplied search results.
    /// </summary>
    /// <param name="results">The search results to display.</param>
    void ShowSearchResults(
        IReadOnlyList<SearchResultListItem> results);

    /// <summary>
    /// Appends search results to the currently displayed results.
    /// </summary>
    /// <param name="results">The additional search results to display.</param>
    void AppendSearchResults(
        IReadOnlyList<SearchResultListItem> results);

    /// <summary>
    /// Displays the supplied workspace list.
    /// </summary>
    /// <param name="workspaces">The workspaces to display.</param>
    void ShowWorkspaces(
        IReadOnlyList<WorkspaceListItem> workspaces);

    /// <summary>
    /// Posts an action for execution on the UI thread.
    /// </summary>
    /// <param name="action">The action to execute.</param>
    void PostToUi(Action action);

    /// <summary>
    /// Displays the main form in its locked state.
    /// </summary>
    void ShowLockedState();

    /// <summary>
    /// Displays the main form in its authenticated state.
    /// </summary>
    void ShowAuthenticatedState();

    /// <summary>
    /// Displays the main form's empty state.
    /// </summary>
    void ShowEmptyState();
}
