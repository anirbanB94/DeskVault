namespace DeskVault.Shared.Resources;

/// <summary>
/// Provides stable, source-controlled identifiers for failure diagnostics.
/// </summary>
public static class DiagnosticOperationCodes
{
    /// <summary>
    /// Identifies a failure while an application operation accesses or uses the database-encryption key.
    /// </summary>
    public const string DatabaseEncryptionKeyOperationFailure =
        "database-encryption-key.operation-failure";

    /// <summary>
    /// Identifies a failure while an encryption-key operation is performed.
    /// </summary>
    public const string EncryptionKeyOperationFailure =
        "encryption-key.operation-failure";

    /// <summary>
    /// Identifies a failure while recovering the vault encryption key.
    /// </summary>
    public const string VaultKeyRecoveryFailure =
        "vault-key-recovery.operation-failure";

    /// <summary>
    /// Identifies a failure while restoring a vault from a recovery point.
    /// </summary>
    public const string VaultRestoreOperationFailure =
        "vault-restore.operation-failure";

    /// <summary>
    /// Identifies a vault state that does not satisfy the requirements for a consistent backup.
    /// </summary>
    public const string VaultBackupInvalidSourceState =
        "vault-backup.invalid-source-state";

    /// <summary>
    /// Identifies a failure while creating a vault backup.
    /// </summary>
    public const string VaultBackupOperationFailure =
        "vault-backup.operation-failure";

    /// <summary>
    /// Identifies a failure while encrypting document content for protected storage.
    /// </summary>
    public const string DocumentEncryptionFailure =
        "document-encryption.operation-failure";

    /// <summary>
    /// Identifies a failure while decrypting a stored document artifact.
    /// </summary>
    public const string DocumentDecryptionFailure =
        "document-decryption.operation-failure";

    /// <summary>
    /// Identifies a failure while reading or validating an encrypted document.
    /// </summary>
    public const string DocumentReaderFailure =
        "document-reader.operation-failure";

    /// <summary>
    /// Identifies a failure while storing a document artifact.
    /// </summary>
    public const string DocumentStorageFailure =
        "document-storage.operation-failure";

    /// <summary>
    /// Identifies a failure while deleting a stored document artifact.
    /// </summary>
    public const string DocumentStorageDeletionFailure =
        "document-storage.deletion-failure";

    /// <summary>
    /// Identifies a failure while cleaning up document-storage artifacts.
    /// </summary>
    public const string DocumentStorageCleanupFailure =
        "document-storage.cleanup-failure";
    /// <summary>
    /// Identifies a failure while initializing the application database.
    /// </summary>
    public const string DatabaseInitializationFailure =
        "database-initialization.operation-failure";

    /// <summary>
    /// Identifies a failure reported by the application authentication provider.
    /// </summary>
    public const string ApplicationAuthenticationProviderFailure =
        "application-authentication.provider-failure";

    /// <summary>
    /// Identifies a failure while evaluating whether the application should lock automatically.
    /// </summary>
    public const string AutomaticLockEvaluationFailure =
        "automatic-lock.evaluation-failure";

    /// <summary>
    /// Identifies a failure while monitoring workstation security state.
    /// </summary>
    public const string WorkstationSecurityMonitoringFailure =
        "workstation-security-monitoring.failure";

    /// <summary>
    /// Identifies a failure while replacing a document's indexed text chunks.
    /// </summary>
    public const string DocumentChunkReplacementFailure =
        "document-chunk-replacement.operation-failure";

    /// <summary>
    /// Identifies a failure while accessing the document search store.
    /// </summary>
    public const string DocumentSearchStoreFailure =
        "document-search-store.operation-failure";

    /// <summary>
    /// Identifies a failure while calculating or validating a document content hash.
    /// </summary>
    public const string DocumentHashFailure =
        "document-hash.operation-failure";

    /// <summary>
    /// Identifies an unexpected failure while importing a document.
    /// </summary>
    public const string DocumentImportUnexpectedFailure =
        "document-import.unexpected-failure";

    /// <summary>
    /// Identifies an attempted document import that was detected as a duplicate.
    /// </summary>
    public const string DocumentImportDuplicate =
        "document-import.duplicate";

    /// <summary>
    /// Identifies a failure while persisting an imported document artifact.
    /// </summary>
    public const string DocumentImportStorageFailure =
        "document-import.storage";

    /// <summary>
    /// Identifies a failure while cleaning up an artifact created during document import.
    /// </summary>
    public const string DocumentImportArtifactCleanupFailure =
        "document-import.cleanup";

    /// <summary>
    /// Identifies a failure while coordinating access to a document artifact.
    /// </summary>
    public const string DocumentArtifactCoordinationFailure =
        "document-artifact.coordination-failure";

    /// <summary>
    /// Identifies an unexpected failure while removing a document.
    /// </summary>
    public const string DocumentRemovalUnexpectedFailure =
        "document-removal.unexpected-failure";

    /// <summary>
    /// Identifies a failure while deleting a document's stored artifact during removal.
    /// </summary>
    public const string DocumentRemovalStorageDeletionFailure =
        "document-removal.storage-deletion";

    /// <summary>
    /// Identifies a failure while cleaning up workspace membership during document removal.
    /// </summary>
    public const string DocumentRemovalWorkspaceMembershipCleanupFailure =
        "document-removal.workspace-membership-cleanup";

    /// <summary>
    /// Identifies a failure while deleting document metadata during removal.
    /// </summary>
    public const string DocumentRemovalMetadataDeletionFailure =
        "document-removal.metadata-deletion";

    /// <summary>
    /// Identifies a failure while reprocessing an existing document.
    /// </summary>
    public const string DocumentReprocessFailure =
        "document-reprocess.failure";

    /// <summary>
    /// Identifies a failure while processing an imported document.
    /// </summary>
    public const string DocumentProcessingFailure =
        "document-processing.failure";

    /// <summary>
    /// Identifies a failure while executing a document search.
    /// </summary>
    public const string DocumentSearchFailure =
        "document-search.failure";

    /// <summary>
    /// Identifies a failure in a document-search cancellation callback.
    /// </summary>
    public const string DocumentSearchCancellationCallbackFailure =
        "document-search.cancellation-callback-failure";

    /// <summary>
    /// Identifies a failure while loading an additional page of document-search results.
    /// </summary>
    public const string DocumentSearchLoadMoreFailure =
        "document-search.load-more-failure";

    /// <summary>
    /// Identifies a failure while loading the main application form.
    /// </summary>
    public const string MainFormLoadFailure =
        "main-form.load-failure";

    /// <summary>
    /// Identifies a failure while initializing the main workspace.
    /// </summary>
    public const string MainWorkspaceInitializationFailure =
        "main-workspace.initialization-failure";

    /// <summary>
    /// Identifies an unexpected failure while creating a workspace.
    /// </summary>
    public const string WorkspaceCreationFailure =
        "workspace-creation.unexpected-failure";

    /// <summary>
    /// Identifies an unexpected failure while closing a workspace.
    /// </summary>
    public const string WorkspaceCloseFailure =
        "workspace-close.unexpected-failure";

    /// <summary>
    /// Identifies an unexpected failure while removing a workspace.
    /// </summary>
    public const string WorkspaceRemovalFailure =
        "workspace-removal.unexpected-failure";

    /// <summary>
    /// Identifies an unexpected failure while opening a workspace.
    /// </summary>
    public const string WorkspaceOpenFailure =
        "workspace-open.unexpected-failure";

    /// <summary>
    /// Identifies a failure while opening a document.
    /// </summary>
    public const string DocumentOpenFailure =
        "document-open.failure";

    /// <summary>
    /// Identifies a failure while opening a document workspace.
    /// </summary>
    public const string DocumentWorkspaceOpenFailure =
        "document-workspace.open.failure";

    /// <summary>
    /// Identifies a failure in a cancellation callback used by a document workspace.
    /// </summary>
    public const string DocumentWorkspaceCancellationCallbackFailure =
        "document-workspace.cancellation-callback.failure";

    /// <summary>
    /// Identifies a failure while cleaning up a pending document-workspace stream.
    /// </summary>
    public const string DocumentWorkspacePendingStreamCleanupFailure =
        "document-workspace.pending-stream-cleanup.failure";

    /// <summary>
    /// Identifies a failure while opening a document externally from its workspace.
    /// </summary>
    public const string DocumentWorkspaceOpenExternallyFailure =
        "document-workspace.open-externally.failure";

    /// <summary>
    /// Identifies a failure while removing a document from its workspace.
    /// </summary>
    public const string DocumentWorkspaceRemovalFailure =
        "document-workspace.removal.failure";

    /// <summary>
    /// Identifies a failure while obtaining confirmation for document-workspace removal.
    /// </summary>
    public const string DocumentWorkspaceRemovalConfirmationFailure =
        "document-workspace.removal-confirmation.failure";

    /// <summary>
    /// Identifies a failure in workspace presentation while opening a document.
    /// </summary>
    public const string WorkspacePresentationDocumentOpenFailure =
        "workspace-presentation.document-open";

    /// <summary>
    /// Identifies a failure in workspace presentation while adding documents.
    /// </summary>
    public const string WorkspacePresentationAddDocumentsFailure =
        "workspace-presentation.add-documents";

    /// <summary>
    /// Identifies a failure in workspace presentation while removing documents.
    /// </summary>
    public const string WorkspacePresentationRemoveDocumentsFailure =
        "workspace-presentation.remove-documents";

    /// <summary>
    /// Identifies a failure in workspace presentation while saving a workspace as a new workspace.
    /// </summary>
    public const string WorkspacePresentationSaveAsWorkspaceFailure =
        "workspace-presentation.save-as-workspace";

    /// <summary>
    /// Identifies a failure in workspace presentation while updating workspace details.
    /// </summary>
    public const string WorkspacePresentationUpdateDetailsFailure =
        "workspace-presentation.update-details";

    /// <summary>
    /// Identifies a failure in workspace presentation while activating a document.
    /// </summary>
    public const string WorkspacePresentationActivateDocumentFailure =
        "workspace-presentation.activate-document";

    /// <summary>
    /// Identifies a failure while cleaning up workspace presentation resources.
    /// </summary>
    public const string WorkspacePresentationCleanupFailure =
        "workspace-presentation.cleanup-failure";

    /// <summary>
    /// Identifies an expected operational failure while assessing vault-health evidence.
    /// </summary>
    public const string VaultHealthAssessmentSourceFailure =
        "vault-health-assessment.source-failure";

    /// <summary>
    /// Identifies a failure while normalizing a document-artifact path.
    /// </summary>
    public const string DocumentArtifactPathNormalizationFailure =
        "document-artifact.path-normalization-failure";

    /// <summary>
    /// Identifies a failure while reading or validating a document artifact.
    /// </summary>
    public const string DocumentArtifactReadValidationFailure =
        "document-artifact.read-validation-failure";
}
