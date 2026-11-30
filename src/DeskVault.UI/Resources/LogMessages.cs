namespace DeskVault.UI.Resources;

/// <summary>
/// Defines structured log messages used by the main application window and its presentations.
/// </summary>
public static class LogMessages
{
    public const string ApplicationStarting =
        "DeskVault application starting.";

    public const string StartupAuthenticationFailed =
        "Startup authentication could not be completed.";

    public const string MainWorkspaceInitializationStarted =
        "Main workspace initialization started.";

    public const string MainWorkspaceInitializedWithoutDocuments =
        "Main workspace initialized without documents.";

    public const string MainWorkspaceInitializedWithDocuments =
        "Main workspace initialized with {DocumentCount} document(s).";

    public const string MainWorkspaceInitializationFailed =
        "Main workspace initialization failed.";

    public const string DocumentImportCancelled =
        "Document import cancelled because no file was selected.";

    public const string DocumentImportStarted =
        "Document import started.";

    public const string DocumentImportCompleted =
        "Document import completed successfully.";

    public const string DocumentImportRejected =
        "Document import was rejected.";

    public const string DocumentImportFailed =
        "Document import failed.";

    public const string TemporaryWorkspaceCreationFailed =
        "Temporary workspace creation failed.";

    public const string DocumentProcessingSkippedWithoutTextExtractor =
        "Document processing skipped because no text extractor is available for file extension {FileExtension}.";

    public const string DocumentOpenSkippedWithoutSelection =
        "Document open skipped because no document is selected.";

    public const string DocumentOpenStarted =
        "Document open started.";

    public const string DocumentOpenCompleted =
        "Document open completed successfully.";

    public const string DocumentOpenFailed =
        "Document open failed.";

    public const string DocumentRemovalSkippedWithoutSelection =
        "Document removal skipped because no document is selected.";

    public const string DocumentRemovalSkippedWithoutFileName =
        "Document removal skipped because the selected document has no file name.";

    public const string DocumentRemovalCancelled =
        "Document removal cancelled by the user.";

    public const string DocumentRemovalStarted =
        "Document removal started.";

    public const string DocumentRemovalCompleted =
        "Document removal completed successfully.";

    public const string DocumentRemovalRejected =
        "Document removal was rejected.";

    public const string DocumentRemovalFailed =
        "Document removal failed.";

    public const string DocumentReprocessSkippedWithoutSelection =
        "Document reprocessing skipped because no document is selected.";

    public const string DocumentReprocessSkippedWithoutTextExtractor =
        "Document reprocessing skipped because no text extractor is available for file extension {FileExtension}.";

    public const string DocumentReprocessStarted =
        "Document reprocessing started.";

    public const string DocumentReprocessCompleted =
        "Document reprocessing completed successfully.";

    public const string DocumentReprocessFailed =
        "Document reprocessing failed.";

    public const string DocumentSearchCleared =
        "Document search cleared.";

    public const string DocumentSearchStarted =
        "Document search started.";

    public const string DocumentSearchCompletedWithoutResults =
        "Document search completed without results.";

    public const string DocumentSearchCompletedWithResults =
        "Document search completed with {DocumentCount} document(s).";

    public const string DocumentSearchSuperseded =
        "Document search operation was superseded.";

    public const string DocumentSearchFailed =
        "Document search failed.";

    public const string DocumentSearchCancellationCallbackFailed =
        "Document search cancellation callback failed.";

    public const string DocumentListRefreshStarted =
        "Document list refresh started.";

    public const string DocumentListRefreshCompletedWithoutDocuments =
        "Document list refresh completed without documents.";

    public const string DocumentListRefreshCompleted =
        "Document list refresh completed with {DocumentCount} document(s).";

    public const string DocumentWorkspaceRemovalNotificationReceived =
        "Document workspace removal notification received.";

    public const string DocumentWorkspaceOpenStarted =
        "Document workspace open started.";

    public const string DocumentWorkspaceOpenCompleted =
        "Document workspace open completed successfully.";

    public const string DocumentWorkspacePreviewUnsupported =
        "Document workspace preview is not supported for the document.";

    public const string DocumentWorkspaceOpenCancelled =
        "Document workspace open was cancelled.";

    public const string DocumentWorkspaceOpenFailed =
        "Document workspace open failed.";

    public const string DocumentWorkspaceCancellationCallbackFailed =
        "Document workspace cancellation callback failed.";

    public const string DocumentWorkspacePendingStreamCleanupFailed =
        "Pending document workspace stream cleanup failed.";

    public const string DocumentWorkspaceOpenExternallySkipped =
        "Open externally skipped because no document is currently open.";

    public const string DocumentWorkspaceOpenExternallyStarted =
        "Document open externally started.";

    public const string DocumentWorkspaceOpenExternallyCompleted =
        "Document open externally completed successfully.";

    public const string DocumentWorkspaceOpenExternallyFailed =
        "Document open externally failed.";

    public const string DocumentInformationSkippedWithoutDocument =
        "Document information display skipped because no document is currently open.";

    public const string DocumentWorkspaceRemovalSkippedWithoutDocument =
        "Document removal skipped because no document is currently open.";

    public const string DocumentWorkspaceRemovalCancelled =
        "Document workspace removal cancelled by the user.";

    public const string DocumentWorkspaceRemovalStarted =
        "Document workspace removal started.";

    public const string DocumentWorkspaceRemovalCompleted =
        "Document workspace removal completed successfully.";

    public const string DocumentWorkspaceRemovalRejected =
        "Document workspace removal was rejected.";

    public const string DocumentWorkspaceRemovalFailed =
        "Document workspace removal failed.";

    public const string DocumentWorkspaceRemovalConfirmationFailed =
        "Document removal confirmation failed.";

    public const string DocumentWorkspaceCloseRequested =
        "Document workspace close requested.";

    public const string WorkspaceSelected =
        "Workspace selected: {WorkspaceId}.";

    public const string WorkspaceCreationRequested =
        "Workspace creation requested.";

    public const string WorkspaceCreationFailed =
        "Workspace creation failed: {Description}.";

    public const string WorkspaceCreatedAndOpened =
        "Workspace {WorkspaceId} was created and opened.";

    public const string WorkspaceCreationUnexpectedFailure =
        "Failed to create workspace.";

    public const string WorkspaceOpenSkippedWithoutSelection =
        "Workspace open skipped without selection.";

    public const string WorkspaceOpenStarted =
        "Opening workspace {WorkspaceId}.";

    public const string WorkspaceOpenRejected =
        "Workspace {WorkspaceId} could not be opened: {Description}.";

    public const string WorkspaceOpenedWithMissingDocuments =
        "Workspace {WorkspaceId} opened with {MissingDocumentCount} missing document(s).";

    public const string WorkspaceOpened =
        "Workspace {WorkspaceId} was opened.";

    public const string WorkspaceOpenUnexpectedFailure =
        "Workspace open failed.";

    public const string WorkspaceOpenFailed =
        "Failed to open workspace {WorkspaceId}.";

    public const string WorkspaceCloseUnexpectedSender =
        "Workspace close request was received from an unexpected sender.";

    public const string WorkspaceCloseRequested =
        "Workspace close requested for {WorkspaceId}.";

    public const string WorkspaceCloseRejected =
        "Workspace {WorkspaceId} could not be closed: {Description}.";

    public const string WorkspaceClosed =
        "Workspace {WorkspaceId} was closed.";

    public const string WorkspaceCloseUnexpectedFailure =
        "Workspace close failed.";

    public const string WorkspaceCloseFailed =
        "Failed to close workspace {WorkspaceId}.";

    public const string WorkspaceRemovalSkippedWithoutSelection =
        "Workspace removal skipped without selection.";

    public const string WorkspaceDeletionUnexpectedSender =
        "Workspace deletion request was received from an unexpected sender.";

    public const string WorkspaceRemovalCancelled =
        "Workspace removal cancelled for {WorkspaceId}.";

    public const string WorkspaceRemovalRequested =
        "Workspace removal requested for {WorkspaceId}.";

    public const string WorkspaceRemovalActivationFailed =
        "Workspace {WorkspaceId} could not be activated for removal: {Description}.";

    public const string WorkspaceRemovalRejected =
        "Workspace {WorkspaceId} could not be removed: {Description}.";

    public const string WorkspaceRemoved =
        "Workspace {WorkspaceId} was removed.";

    public const string WorkspaceRemovalUnexpectedFailure =
        "Workspace removal failed.";

    public const string WorkspaceRemovalFailed =
        "Failed to remove workspace {WorkspaceId}.";

    public const string WorkspaceListRefreshStarted =
        "Refreshing workspace list.";

    public const string WorkspaceListRefreshFailed =
        "Workspace list refresh failed: {Description}.";

    public const string WorkspaceListRefreshCompleted =
        "Workspace list refreshed with {WorkspaceCount} workspace(s).";

    public const string WorkspacePresentationDocumentOpenFailed =
        "Workspace {WorkspaceId} document {DocumentId} presentation open failed: {Description}.";

    public const string WorkspacePresentationDocumentOpened =
        "Workspace {WorkspaceId} document {DocumentId} presentation opened.";

    public const string WorkspacePresentationDocumentClosed =
        "Workspace {WorkspaceId} document {DocumentId} presentation closed.";

    public const string WorkspacePresentationDocumentAddRejected =
        "Workspace {WorkspaceId} document {DocumentId} could not be added to the workspace.";

    public const string WorkspacePresentationDocumentAdded =
        "Workspace {WorkspaceId} document {DocumentId} was added to the workspace.";

    public const string WorkspacePresentationDocumentRemoveRejected =
        "Workspace {WorkspaceId} document {DocumentId} could not be removed from the workspace.";

    public const string WorkspacePresentationDocumentRemoved =
        "Workspace {WorkspaceId} document {DocumentId} was removed from the workspace.";

    public const string WorkspacePresentationSaveAsRejected =
        "Temporary workspace {WorkspaceId} could not be saved as a persistent workspace.";

    public const string WorkspacePresentationSavedAsWorkspace =
        "Temporary workspace {WorkspaceId} was saved as persistent workspace.";

    public const string WorkspacePresentationDetailsUpdateRejected =
        "Workspace {WorkspaceId} details update was rejected.";

    public const string WorkspacePresentationDetailsUpdated =
        "Workspace {WorkspaceId} details were updated.";

    public const string WorkspacePresentationDocumentOpenSafeFailure =
        "Document presentation could not be opened.";

    public const string WorkspacePresentationAddDocumentsSafeFailure =
        "Workspace presentation failed while adding documents.";

    public const string WorkspacePresentationRemoveDocumentsSafeFailure =
        "Workspace presentation failed while removing documents.";

    public const string WorkspacePresentationSaveAsWorkspaceSafeFailure =
        "Temporary workspace could not be saved as a persistent workspace.";

    public const string WorkspacePresentationUpdateDetailsSafeFailure =
        "Workspace details could not be updated.";

    public const string WorkspacePresentationActivateDocumentSafeFailure =
        "Document could not be activated in the workspace presentation.";

    public const string WorkspacePresentationOperationFailed =
        "Workspace {WorkspaceId} presentation operation failed during {Operation}: {Description}.";

    public const string WorkspacePresentationDisposed =
        "Workspace presentation {WorkspaceId} disposed.";

    public const string WorkspacePresentationCleanupFailed =
        "Workspace presentation cleanup failed during protected-state clearing.";

    public const string WorkspacePresentationAddDocumentsOperation =
        "add documents";

    public const string WorkspacePresentationRemoveDocumentsOperation =
        "remove documents";

    public const string WorkspacePresentationSaveAsWorkspaceOperation =
        "save as workspace";

    public const string WorkspacePresentationUpdateDetailsOperation =
        "update workspace details";

    public const string WorkspacePresentationActivateDocumentOperation =
        "activate document";

    /// <summary>
    /// Describes a workspace mutation rejected because its persisted revision
    /// no longer matches the expected revision.
    /// </summary>
    public const string WorkspaceConcurrencyConflictDetected =
        "Workspace mutation was rejected because its persisted revision changed. " +
        "ExpectedRevision={ExpectedRevision}, CurrentRevision={CurrentRevision}.";

    public const string MainFormLoadStarted =
        "Main form load started.";

    public const string MainFormLoadCompleted =
        "Main form load completed successfully.";

    public const string MainFormLoadFailed =
        "Main form load failed.";

    public const string DocumentReprocessSkippedWithoutFileName =
        "Document reprocessing skipped because no file name is available.";

    public const string DatabaseInitializationFailed =
        "Database initialization failed during application startup.";
}
