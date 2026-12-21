using DeskVault.Application.Documents;

namespace DeskVault.UI.Resources;

/// <summary>
/// Defines user-facing text displayed by the main window, document presentations and workspace dialogs.
/// </summary>
public static class UiMessages
{
    // Application

    public const string DeskVaultTitle =
        "DeskVault";

    public const string DeskVaultWorkspaceTitle =
        "DeskVault Workspace";

    public const string DatabaseInitializationFailedTitle =
        "Database Initialization Failed";

    public const string UnableToInitializeDatabase =
        "DeskVault could not initialize its local database. " +
        "The application will now close.";

    /// <summary>Gets the title displayed when vault startup cannot be verified.</summary>
    public const string VaultStartupFailedTitle = "Vault Startup Blocked";

    /// <summary>Gets the controlled message for a typed blocked-startup observation.</summary>
    public const string VaultStartupRecoveryBlockedMessage =
        "DeskVault could not verify a safe vault state during startup recovery. " +
        "Normal vault access remains blocked.";

    /// <summary>Gets the generic safe fallback when startup safety cannot be established.</summary>
    public const string VaultStartupVerificationUnavailableMessage =
        "DeskVault could not verify that vault startup completed safely. " +
        "Normal vault access remains blocked.";

    public const string StartupConfigurationFailedTitle =
        "Startup Configuration Failed";

    public const string UnableToInitializeStartupConfiguration =
        "DeskVault could not start because its startup configuration could not be loaded or validated. " +
        "Check appsettings.json and any environment-specific configuration. " +
        "Verify Security:AutomaticLock:Enabled and, when enabled, " +
        "Security:AutomaticLock:InactivityTimeoutMinutes. " +
        "The vault has not been opened.";

    public const string WindowsHelloAuthenticationTitle =
        "Unlock DeskVault";

    public const string WindowsHelloAuthenticationDescription =
        "Verify your identity with Windows Hello to unlock your protected vault. " +
        "Windows Hello is required to continue.";

    public const string WindowsHelloAuthenticationButton =
        "Verify with Windows Hello";

    public const string WindowsHelloAuthenticationReady =
        "DeskVault is waiting for Windows Hello verification.";

    public const string WindowsHelloAuthenticationInProgress =
        "Complete the Windows Hello prompt to continue.";

    public const string WindowsHelloAuthenticationFailed =
        "Windows Hello did not authorize access. Try again or close DeskVault.";

    public const string WindowsHelloAuthenticationCancelling =
        "Cancelling Windows Hello authentication...";


    // Common UI

    public const string OpenButton =
        "Open";

    public const string CloseButton =
        "Close";

    public const string CancelButton =
        "Cancel";

    public const string SaveButton =
        "Save";

    public const string CreateButton =
        "Create";

    public const string RemoveButton =
        "Remove";

    public const string View =
        "View";

    public const string OkButtonText =
        "OK";

    public const string YesButtonText =
        "Yes";

    public const string NoButtonText =
        "No";


    // Vault health assessment

    /// <summary>Gets the title used for vault-health progress and failure dialogs.</summary>
    public const string VaultHealthCheckTitle =
        "Vault Health Check";

    /// <summary>Gets the heading displayed while assessing vault health.</summary>
    public const string VaultHealthProgressHeading =
        "Checking your vault health";

    /// <summary>Gets the description displayed while assessing vault health.</summary>
    public const string VaultHealthProgressDescription =
        "DeskVault is checking the integrity and consistency of your vault. This read-only assessment does not modify your vault. Keep the application open until the assessment finishes.";

    /// <summary>Gets the initial indeterminate health-assessment stage.</summary>
    public const string AssessingVaultHealthStatus =
        "Assessing vault health...";

    /// <summary>Gets the safe fallback message shown when health assessment cannot complete.</summary>
    public const string UnableToAssessVaultHealth =
        "DeskVault could not complete the vault-health assessment. No changes were made to your vault.";


    /// <summary>Gets the stage message displayed during database integrity assessment.</summary>
    public const string VaultHealthDatabaseIntegrityStatus =
        "Checking database integrity...";

    /// <summary>Gets the stage message displayed during document and artifact reconciliation.</summary>
    public const string VaultHealthDocumentArtifactReconciliationStatus =
        "Reconciling documents and artifacts...";

    /// <summary>Gets the stage message displayed during migration-lifecycle assessment.</summary>
    public const string VaultHealthMigrationLifecycleStatus =
        "Checking migration lifecycle...";

    /// <summary>Gets the stage message displayed during restore-lifecycle assessment.</summary>
    public const string VaultHealthRestoreLifecycleStatus =
        "Checking restore and recovery lifecycle...";

    /// <summary>Gets the stage message displayed during synchronous health-assessment finalization.</summary>
    public const string VaultHealthFinalizingAssessmentStatus =
        "Finalizing vault health assessment...";
    /// <summary>Gets the heading displayed above the health-check execution history.</summary>
    public const string VaultHealthProgressChecksHeading = "Assessment checks";

    /// <summary>Gets the health-check column heading.</summary>
    public const string VaultHealthProgressCheckColumnHeading = "Health check";

    /// <summary>Gets the health-check status column heading.</summary>
    public const string VaultHealthProgressStatusColumnHeading = "Status";

    /// <summary>Gets the status shown while a health check is executing.</summary>
    public const string VaultHealthProgressCheckInProgress = "In progress";

    /// <summary>
    /// Gets the status shown when a health-check execution has returned.
    /// This status does not imply that the check found no issue.
    /// </summary>
    public const string VaultHealthProgressCheckFinished = "Executed";

    /// <summary>Gets the status shown before a health check begins.</summary>
    public const string VaultHealthProgressCheckNotStarted = "Not started";

    /// <summary>Gets the heading for the individual health-check outcomes.</summary>
    public const string VaultHealthResultsCheckOutcomesHeading = "Health check outcomes";

    /// <summary>Gets the result when a source completes without actionable findings.</summary>
    public const string VaultHealthResultsCheckPassed = "Passed";

    /// <summary>Gets the result when a source establishes a verified warning.</summary>
    public const string VaultHealthResultsCheckWarning = "Warning";

    /// <summary>Gets the result when a source establishes a verified unsafe condition.</summary>
    public const string VaultHealthResultsCheckUnsafe = "Unsafe";

    /// <summary>Gets the result when a source cannot complete its required assessment.</summary>
    public const string VaultHealthResultsCheckIncomplete = "Incomplete";

    /// <summary>Gets the result when source evidence is not sufficiently verified.</summary>
    public const string VaultHealthResultsCheckInconclusive = "Inconclusive";

    /// <summary>Gets the result when a required source did not report an outcome.</summary>
    public const string VaultHealthResultsCheckUnavailable = "Unavailable";

    /// <summary>Gets the title of the completed health-assessment results dialog.</summary>
    public const string VaultHealthResultsTitle = "Vault health assessment";

    /// <summary>Gets the heading for supplementary assessment details.</summary>
    public const string VaultHealthResultsDetailsHeading = "Assessment details";

    /// <summary>Gets the healthy state heading.</summary>
    public const string VaultHealthStateHealthyHeading = "Healthy";

    /// <summary>Gets the warning state heading.</summary>
    public const string VaultHealthStateWarningHeading = "Attention required";

    /// <summary>Gets the unsafe state heading.</summary>
    public const string VaultHealthStateUnsafeHeading = "Stop and investigate";

    /// <summary>Gets the indeterminate state heading.</summary>
    public const string VaultHealthStateIndeterminateHeading = "Health could not be determined";

    /// <summary>Gets the healthy-state description.</summary>
    public const string VaultHealthStateHealthyDescription =
        "The completed checks found no conditions requiring attention.";

    /// <summary>Gets the warning-state description.</summary>
    public const string VaultHealthStateWarningDescription =
        "One or more verified conditions require attention. Review the findings below.";

    /// <summary>Gets the unsafe-state description.</summary>
    public const string VaultHealthStateUnsafeDescription =
        "A verified condition requires you to stop and investigate before continuing.";

    /// <summary>Gets the indeterminate-state description.</summary>
    public const string VaultHealthStateIndeterminateDescription =
        "The available evidence could not establish a reliable health state.";

    /// <summary>Gets the complete-assessment description.</summary>
    public const string VaultHealthCompletenessCompleteDescription =
        "All required health checks completed reliably.";

    /// <summary>Gets the incomplete-assessment description.</summary>
    public const string VaultHealthCompletenessIncompleteDescription =
        "Some required health checks did not complete reliably. Findings from completed checks are still preserved.";

    /// <summary>Gets the safe-to-continue recommendation.</summary>
    public const string VaultHealthRecommendedActionSafeToContinue =
        "Normal vault use may continue.";

    /// <summary>Gets the continue-with-caution recommendation.</summary>
    public const string VaultHealthRecommendedActionContinueWithCaution =
        "Review the findings and proceed cautiously.";

    /// <summary>Gets the stop-and-investigate recommendation.</summary>
    public const string VaultHealthRecommendedActionStopAndInvestigate =
        "Stop using the vault and investigate before continuing.";

    /// <summary>Gets the findings section heading.</summary>
    public const string VaultHealthResultsFindingsHeading = "Findings";

    /// <summary>Gets the incomplete-source section heading.</summary>
    public const string VaultHealthResultsIncompleteSourcesHeading = "Checks not completed";

    /// <summary>Gets the startup-observations section heading.</summary>
    public const string VaultHealthResultsStartupObservationsHeading = "Startup lifecycle information";

    /// <summary>Gets the empty-findings description.</summary>
    public const string VaultHealthResultsNoFindings =
        "No findings were reported by the completed checks.";

    /// <summary>Gets the empty-incomplete-source description.</summary>
    public const string VaultHealthResultsNoIncompleteSources =
        "All required checks completed reliably.";

    /// <summary>Gets the empty-startup-observation description.</summary>
    public const string VaultHealthResultsNoStartupObservations =
        "No startup lifecycle observations were recorded.";

    /// <summary>Gets the diagnostic-summary copy button label.</summary>
    public const string VaultHealthResultsCopyDiagnosticSummaryButton = "Copy summary";

    /// <summary>Gets the fresh-assessment button label.</summary>
    public const string VaultHealthResultsCheckAgainButton = "Check again";

    /// <summary>Gets the results-dialog close button label.</summary>
    public const string VaultHealthResultsCloseButton = "Close";

    /// <summary>Gets the diagnostic-summary copy success message.</summary>
    public const string VaultHealthResultsCopySucceededStatus =
        "Summary copied.";

    /// <summary>Gets the diagnostic-summary copy failure message.</summary>
    public const string VaultHealthResultsCopyFailedStatus =
        "Unable to copy the summary.";

    /// <summary>Gets the label introducing the aggregate completeness description.</summary>
    public const string VaultHealthResultsCompletenessLabel = "Assessment completeness:";

    /// <summary>Gets the label introducing the aggregate recommended action.</summary>
    public const string VaultHealthResultsRecommendedActionLabel = "Recommended action:";

    /// <summary>Gets the label introducing finding guidance.</summary>
    public const string VaultHealthResultsGuidanceLabel = "Guidance:";

    /// <summary>Gets the database integrity finding description.</summary>
    public const string VaultHealthFindingDatabaseIntegrityFailure =
        "The encrypted database integrity check reported a failure.";

    /// <summary>Gets the unavailable database evidence description.</summary>
    public const string VaultHealthFindingDatabaseEvidenceUnavailable =
        "The encrypted database evidence could not be established reliably.";

    /// <summary>Gets the unavailable database-key description.</summary>
    public const string VaultHealthFindingDatabaseKeyUnavailable =
        "The established database encryption key could not be retrieved.";

    /// <summary>Gets the missing document-artifact description.</summary>
    public const string VaultHealthFindingDocumentArtifactMissing =
        "A persisted document record has no corresponding encrypted artifact.";

    /// <summary>Gets the orphaned document-artifact description.</summary>
    public const string VaultHealthFindingDocumentArtifactOrphaned =
        "An encrypted artifact has no corresponding persisted document record.";

    /// <summary>Gets the unreadable document-artifact description.</summary>
    public const string VaultHealthFindingDocumentArtifactUnreadable =
        "An encrypted document artifact could not be read or validated.";

    /// <summary>Gets the document-artifact path mismatch description.</summary>
    public const string VaultHealthFindingDocumentArtifactPathMismatch =
        "Stored document metadata and encrypted artifact ownership do not agree.";

    /// <summary>Gets the document-artifact content mismatch description.</summary>
    public const string VaultHealthFindingDocumentArtifactContentMismatch =
        "Encrypted artifact content does not match the persisted content identity.";

    /// <summary>Gets the unassociated artifact description.</summary>
    public const string VaultHealthFindingDocumentArtifactUnassociated =
        "An artifact could not be associated reliably with a document record.";

    /// <summary>Gets the retained migration backup description.</summary>
    public const string VaultHealthFindingResidualPlaintextMigrationBackup =
        "A residual plaintext migration backup remains.";

    /// <summary>Gets the ambiguous migration evidence description.</summary>
    public const string VaultHealthFindingAmbiguousMigrationArtifact =
        "Migration lifecycle evidence is ambiguous or incomplete.";

    /// <summary>Gets the unexpected restore state description.</summary>
    public const string VaultHealthFindingUnexpectedRestoreLifecycleState =
        "Restore lifecycle evidence reports an unexpected state.";

    /// <summary>Gets the unavailable restore evidence description.</summary>
    public const string VaultHealthFindingRestoreLifecycleEvidenceUnavailable =
        "Restore lifecycle evidence could not be established reliably.";

    /// <summary>Gets guidance for database integrity failures.</summary>
    public const string VaultHealthGuidanceInvestigateDatabaseIntegrity =
        "Stop vault use and investigate the database integrity issue.";

    /// <summary>Gets guidance for unavailable database evidence.</summary>
    public const string VaultHealthGuidanceRetryDatabaseAssessment =
        "Verify vault availability and run the health check again. Seek support if the issue persists.";

    /// <summary>Gets guidance for document-artifact findings.</summary>
    public const string VaultHealthGuidanceReviewDocumentArtifact =
        "Review the document and its encrypted artifact before relying on it.";

    /// <summary>Gets guidance for unverified artifacts.</summary>
    public const string VaultHealthGuidancePreserveUnverifiedArtifact =
        "Preserve the artifact. Do not delete or replace it based only on unverified evidence.";

    /// <summary>Gets guidance for migration lifecycle findings.</summary>
    public const string VaultHealthGuidanceInvestigateMigrationState =
        "Stop vault use and investigate the migration lifecycle before proceeding.";

    /// <summary>Gets guidance for restore lifecycle findings.</summary>
    public const string VaultHealthGuidanceInvestigateRestoreState =
        "Stop vault use and investigate the restore lifecycle before proceeding.";

    /// <summary>Gets the database source label.</summary>
    public const string VaultHealthSourceDatabaseIntegrity = "Encrypted database integrity";

    /// <summary>Gets the document-artifact source label.</summary>
    public const string VaultHealthSourceDocumentArtifactReconciliation = "Document and artifact consistency";

    /// <summary>Gets the migration source label.</summary>
    public const string VaultHealthSourceMigrationLifecycle = "Migration lifecycle";

    /// <summary>Gets the restore source label.</summary>
    public const string VaultHealthSourceRestoreLifecycle = "Restore lifecycle";

    /// <summary>Gets the database category label.</summary>
    public const string VaultHealthCategoryDatabaseIntegrity = "Database integrity";

    /// <summary>Gets the document-artifact category label.</summary>
    public const string VaultHealthCategoryDocumentArtifactConsistency = "Document and artifact consistency";

    /// <summary>Gets the migration category label.</summary>
    public const string VaultHealthCategoryMigrationLifecycle = "Migration lifecycle";

    /// <summary>Gets the restore category label.</summary>
    public const string VaultHealthCategoryRestoreLifecycle = "Restore lifecycle";

    /// <summary>Gets the successful migration startup observation description.</summary>
    public const string VaultHealthStartupObservationMigrationCompleted =
        "Vault database initialization and migration completed.";

    /// <summary>Gets the interrupted-restore rollback observation description.</summary>
    public const string VaultHealthStartupObservationInterruptedRestoreRollbackCompleted =
        "An interrupted restore was rolled back and the previous vault state was verified.";

    /// <summary>Gets the restore-preparation cleanup observation description.</summary>
    public const string VaultHealthStartupObservationRestorePreparationCleanupCompleted =
        "Cleanup of an interrupted restore preparation completed.";

    /// <summary>Gets the restore-terminal cleanup observation description.</summary>
    public const string VaultHealthStartupObservationRestoreTerminalCleanupCompleted =
        "Cleanup following a terminal restore decision completed.";

    /// <summary>Gets the blocked startup recovery observation description.</summary>
    public const string VaultHealthStartupObservationRecoveryBlocked =
        "A startup recovery boundary previously blocked normal vault admission.";

    // Vault backup and restore

    /// <summary>Gets the title used for vault-restore dialogs.</summary>
    public const string VaultRestoreTitle =
        "Vault Restore";

    /// <summary>
    /// Gets the safe message presented when a backup is invalid, incomplete or inconsistent.
    /// </summary>
    public const string InvalidOrIncompleteVaultBackupMessage =
        "The selected backup is invalid, incomplete, or inconsistent. Select a complete DeskVault backup and try again.";

    /// <summary>
    /// Gets the safe message presented when a backup declares an unsupported recovery target.
    /// </summary>
    public const string UnsupportedVaultBackupRecoveryTargetMessage =
        "This backup targets a different Windows recovery context. Restore it under the original Windows user profile that protected its keys.";

    /// <summary>
    /// Gets the safe message presented when protected-key recovery prerequisites are unavailable.
    /// </summary>
    public const string VaultKeyRecoveryPrerequisiteUnavailableMessage =
        "The protected-key recovery prerequisites are unavailable in the current Windows security context. Use the original Windows user profile for this backup and try again.";

    /// <summary>Gets a safe fallback message when restore orchestration cannot complete.</summary>
    public const string UnableToRestoreVault =
        "DeskVault could not complete vault restoration. Normal vault access remains unavailable until the operation is resolved.";

    /// <summary>Gets the general restore-in-progress status.</summary>
    public const string RestoringVaultStatus =
        "Restoring vault...";

    /// <summary>Gets the backup-validation restore status.</summary>
    public const string ValidatingVaultBackupForRestoreStatus =
        "Validating selected backup...";

    /// <summary>Gets the protected-key recovery status.</summary>
    public const string RecoveringVaultKeysStatus =
        "Recovering protected vault keys...";

    /// <summary>Gets the rollback preparation status.</summary>
    public const string PreparingVaultRestoreRollbackStatus =
        "Preparing safe restore rollback...";

    /// <summary>Gets the vault-promotion status.</summary>
    public const string PromotingVaultRestoreStatus =
        "Applying restored vault...";

    /// <summary>Gets the restored-vault verification status.</summary>
    public const string VerifyingRestoredVaultStatus =
        "Verifying restored vault...";

    /// <summary>Gets the restore-commit status.</summary>
    public const string CommittingVaultRestoreStatus =
        "Finalizing vault restoration...";

    /// <summary>Gets the rollback status.</summary>
    public const string RollingBackVaultRestoreStatus =
        "Restoring the previous vault state...";

    /// <summary>Gets the title used for vault-backup outcome dialogs.</summary>
    public const string VaultBackupTitle =
        "Vault Backup";

    /// <summary>Gets the heading displayed while creating a vault backup.</summary>
    public const string VaultBackupProgressHeading =
        "Creating your vault backup";

    /// <summary>Gets the description displayed while creating a vault backup.</summary>
    public const string VaultBackupProgressDescription =
        "DeskVault is creating and validating a complete encrypted backup. Keep the application open until the operation finishes.";

    /// <summary>Gets the heading displayed while restoring a vault.</summary>
    public const string VaultRestoreProgressHeading =
        "Restoring your vault";

    /// <summary>Gets the description displayed while restoring a vault.</summary>
    public const string VaultRestoreProgressDescription =
        "DeskVault is validating the selected backup and safely restoring your vault. Keep the application open until the operation finishes.";

    /// <summary>Formats verified document progress without implying progress for unknown stages.</summary>
    public const string VaultOperationProgressDocumentCount =
        "{0:N0} of {1:N0} documents ({2}%).";

    /// <summary>Describes a valid document stage with no document artifacts to process.</summary>
    public const string VaultOperationProgressNoDocuments =
        "No documents to process (100%).";

    /// <summary>Gets the caption used for the main application Operations menu.</summary>
    public const string OperationsMenu =
        "Operations";

    /// <summary>Gets the label used for the vault-backup entry point.</summary>
    public const string CreateVaultBackupButton =
        "Back Up Vault";

    /// <summary>Gets the label used for the vault-restore entry point.</summary>
    public const string RestoreVaultButton =
        "Restore Vault";

    /// <summary>Gets the backup button tooltip.</summary>
    public const string VaultBackupButtonToolTip =
        "Create and validate a complete encrypted vault backup.";

    /// <summary>Gets the restore button tooltip.</summary>
    public const string VaultRestoreButtonToolTip =
        "Restore a complete published backup under its supported recovery target.";

    /// <summary>Gets the label used for the vault-health assessment entry point.</summary>
    public const string CheckVaultHealthButton =
        "Check Vault Health";

    /// <summary>Gets the vault-health assessment tooltip.</summary>
    public const string VaultHealthButtonToolTip =
        "Review the vault's current integrity and recovery status.";

    /// <summary>Gets the supported file filter for publishing a new backup package.</summary>
    public const string SelectVaultBackupSaveFilter =
        "DeskVault backup package (*.dvaultbackup)|*.dvaultbackup";

    /// <summary>Gets the initial filename displayed by the backup Save File dialog.</summary>
    public const string DefaultVaultBackupFileName =
        "DeskVault-Backup.dvaultbackup";

    /// <summary>Gets the supported file filters for vault restoration.</summary>
    public const string SelectVaultRestoreBackupFilter =
        "DeskVault backup package (*.dvaultbackup)|*.dvaultbackup|Legacy backup manifest (manifest.json)|manifest.json";

    /// <summary>Gets the confirmation shown before creating a vault backup.</summary>
    public const string ConfirmVaultBackupMessage =
        "DeskVault will create an encrypted backup of everything currently stored in your vault.\r\n\r\n" +
        "To restore this backup later, you must use the same Windows account on this computer that was used to create it. Keep the backup file somewhere safe.\r\n\r\n" +
        "Do you want to continue?";

    /// <summary>Gets the explicit restore confirmation message.</summary>
    public const string ConfirmVaultRestoreMessage =
        "Restoring this backup will replace everything currently stored in DeskVault with the contents of the selected backup.\r\n\r\n" +
        "For security, you must use the same Windows account on this computer that was used when the backup was created. Restoring with a different Windows account or on another computer is not supported.\r\n\r\n" +
        "Do you want to continue?";

    /// <summary>Gets the status shown while normal vault access is unavailable during unresolved recovery.</summary>
    public const string VaultAccessUnavailableStatus =
        "Vault access is unavailable until recovery reaches a safe, verified state.";

    /// <summary>
    /// Gets the safe guidance shown when restore recovery must be retried during application startup.
    /// </summary>
    public const string VaultRestoreRecoveryRequiredMessage =
        "DeskVault could not verify a safe vault state after restore, so vault access has been blocked. Close and restart DeskVault to run startup recovery before opening the vault. Access will remain blocked if recovery cannot verify a safe state.";

    /// <summary>Gets the default status while a vault backup is running.</summary>
    public const string CreatingVaultBackupStatus =
        "Creating vault backup...";

    /// <summary>Gets the status shown while backup preparation is running.</summary>
    public const string PreparingVaultBackupStatus =
        "Preparing vault backup...";

    /// <summary>Gets the status shown while the encrypted database snapshot is captured.</summary>
    public const string CapturingVaultBackupDatabaseStatus =
        "Capturing encrypted vault database...";

    /// <summary>Gets the status shown while canonical encrypted document artifacts are captured.</summary>
    public const string CapturingVaultBackupDocumentsStatus =
        "Capturing encrypted document artifacts...";

    /// <summary>Gets the status shown while the staged backup is validated.</summary>
    public const string ValidatingVaultBackupStatus =
        "Validating backup contents...";

    /// <summary>Gets the status shown while the validated backup is published.</summary>
    public const string PublishingVaultBackupStatus =
        "Publishing validated backup...";

    /// <summary>Gets the safe error message shown when a vault backup cannot be completed.</summary>
    public const string UnableToCreateVaultBackup =
        "The vault backup could not be completed. Check the selected destination and available storage, then try again.";

    // Document list and import

    public const string OpenDocumentTitle =
        "Open Document";

    public const string DocumentColumnHeader =
        "Documents";

    public const string SelectDocumentToImportTitle =
        "Select a document to import";

    /// <summary>
    /// Builds the file-picker filter from the extensions supported for document import.
    /// </summary>
    /// <value>A filter containing the supported document extensions.</value>
    public static string SupportedDocumentsFilter =>
        "Supported Documents|" +
        string.Join(
            ";",
            SupportedFileTypes
                .GetImportPickerExtensions()
                .Select(extension => $"*{extension}")) +
        "|";

    public const string AllFilesFilter =
        "All Files|*.*";

    public const string ImportButton =
        "Import";

    public const string ReprocessButton =
        "Reprocess";

    public const string SearchButton =
        "Search";

    public const string ClearSearchButton =
        "Clear";

    public const string LoadMoreButton =
        "Load More";

    public const string NoDocumentsImportedMessage =
        "No documents imported yet.";

    public const string ImportFirstDocumentMessage =
        "Use Import to add your first document.";

    public const string SearchFileTypeAll =
        "All file types";


    // Document removal and lifecycle

    public const string RemoveDocumentTitle =
        "Remove Document";

    public const string CloseDocument =
        "Close Document";

    /// <summary>
    /// Creates the confirmation message for permanently removing an imported document.
    /// </summary>
    /// <param name="fileName">The name of the document to remove.</param>
    /// <returns>The message displayed in the removal confirmation.</returns>
    public static string ConfirmRemoveDocument(
        string fileName)
    {
        return
            $"Are you sure you want to remove '{fileName}'?\n\n" +
            "This will permanently delete the encrypted local copy " +
            "from DeskVault. This action cannot be undone.";
    }

    public const string DocumentRemovedTitle =
        "Document Removed";

    public const string RemoveFailedTitle =
        "Remove Failed";

    public const string UnableToRemoveDocument =
        "An unexpected error occurred while removing the document.";


    // Document opening and processing

    public const string ReadyStatus =
        "Ready";

    public const string UnlockDeskVaultButton =
        "Unlock DeskVault";

    public const string AuthenticationDialogOpenFailed =
        "The authentication prompt could not be opened. Try again.";

    public const string LockedSessionStatus =
        "DeskVault is locked. Authenticate to access protected content.";

    public const string UnableToLoadDocumentsStatus =
        "Unable to load documents.";

    public const string UnableToLoadDocuments =
        "The imported documents could not be loaded.";

    public const string ImportingDocumentStatus =
        "Importing document...";

    public const string ImportCompleteTitle =
        "Import Complete";

    public const string ImportFailedTitle =
        "Import Failed";

    public const string OpeningDocumentStatus =
        "Opening document...";

    public const string DocumentOpenedStatus =
        "Document opened.";

    public const string UnableToOpenDocumentStatus =
        "Unable to open document.";

    public const string UnableToOpenDocument =
        "The document could not be opened.";

    public const string RemovingDocumentStatus =
        "Removing document...";

    public const string UnableToRemoveDocumentStatus =
        "Unable to remove document.";

    public const string UnexpectedImportError =
        "An unexpected error occurred while importing the document.";

    public const string ReprocessingDocumentStatus =
        "Reprocessing document...";

    public const string DocumentReprocessedStatus =
        "Document reprocessed successfully.";

    public const string ReprocessDocumentTitle =
        "Document Reprocessed";

    public const string UnableToReprocessDocumentStatus =
        "Unable to reprocess document.";

    public const string UnableToReprocessDocument =
        "The document could not be reprocessed.";


    // Document workspace presentation

    public const string DocumentViewTitle =
        "Document";

    public const string DocumentActionsButton =
        "⋯";

    public const string DocumentWorkspaceFallbackName =
        "Document";

    public const string TemporaryWorkspace =
        "Temporary Workspace";

    public const string BackToDocuments =
        "← Documents";

    public const string BackToWorkspaces =
        "← Workspaces";

    public const string WorkspaceMenuButton =
        "⋯";

    public const string AiButton =
        "AI";

    public const string DocumentInformation =
        "Document Information";

    public const string DisplayNameLabel =
        "Display Name:";

    public const string DocumentFileNameLabel =
        "File Name:";

    public const string DocumentFileTypeLabel =
        "File Type:";

    public const string ImportedAtLabel =
        "Imported At:";

    public const string StatusLabel =
        "Status:";

    public const string Sha256Label =
        "SHA-256:";

    public const string SaveAsWorkspace =
        "Save as Workspace";

    public const string RemoveDocument =
        "Remove Document";

    public const string CloseWorkspace =
        "Close Workspace";

    public const string Workspace =
        "Workspace";

    public const string WorkspaceDescription =
        "Workspace description";

    public const string TabsNavigation =
        "Tabs";

    public const string SidebarNavigation =
        "Sidebar";

    public const string NoDocumentsOpen =
        "No documents open";


    // Document preview

    public const string PreviewUnavailableTitle =
        "Preview Unavailable";

    public const string UnsupportedDocumentPreviewMessage =
        "This document format is not supported for in-app preview.";

    public const string OpenExternallyButton =
        "Open Externally";


    // Workspace management

    public const string Workspaces =
        "Workspaces";

    public const string SearchDocumentsPlaceholder =
        "Search documents...";

    public const string SearchFailedStatus =
        "Search failed.";

    public const string SearchFailedMessage =
        "The search could not be completed. Please try again.";

    public const string NoWorkspacesAvailable =
        "No workspaces available.";

    public const string RequiredWorkspaceNameLabel =
        "*Workspace Name:";

    public const string WorkspaceNameRequired =
        "Workspace name is required.";

    public const string DescriptionLabel =
        "Description:";

    public const string CreateWorkspaceTitle =
        "Create Workspace";

    public const string UpdateWorkspaceDetailsTitle =
        "Update Workspace Details";

    public const string DeleteWorkspace =
        "Delete Workspace";

    /// <summary>
    /// Provides the title displayed when a workspace revision conflict is reported.
    /// </summary>
    public const string WorkspaceChangedTitle =
        "Workspace Changed";

    /// <summary>
    /// Creates the confirmation message for reloading a workspace after
    /// a persisted revision conflict.
    /// </summary>
    /// <param name="workspaceName">The workspace being refreshed.</param>
    /// <returns>A message explaining the conflict and refresh action.</returns>
    public static string ConfirmRefreshWorkspace(
        string workspaceName)
    {
        return
            $"Workspace \"{workspaceName}\" has changed since it was opened.\n\n" +
            "The attempted change was not saved. Reload the latest persisted " +
            "version now? The failed operation will not be retried.";
    }

    /// <summary>
    /// Creates the confirmation message for deleting a persistent workspace.
    /// </summary>
    /// <param name="workspaceName">The name of the workspace to delete.</param>
    /// <returns>The message displayed in the deletion confirmation.</returns>
    public static string ConfirmDeleteWorkspace(
        string workspaceName)
    {
        return
            $"Are you sure you want to delete the workspace \"{workspaceName}\"?";
    }

    public const string AddDocumentsToWorkspace =
        "Add Documents to Workspace";

    public const string RemoveDocumentsFromWorkspace =
        "Remove Documents from Workspace";

    public const string NoDocumentsAvailable =
        "No documents available.";

    public const string NoDocumentsInWorkspace =
        "No documents in this workspace.";

    public const string AddSelectedButton =
        "Add Selected";

    public const string RemoveSelectedButton =
        "Remove Selected";

    public const string UnableToCreateWorkspace =
        "Unable to create workspace.";

    public const string CurrentWorkspaceFallbackName =
        "this workspace";

    public const string UnableToCloseWorkspace =
        "Unable to close workspace.";

    public const string UnableToRemoveWorkspace =
        "Unable to remove workspace.";

    public const string OpenWorkspaceTitle =
        "Open Workspace";

    public const string UnableToOpenWorkspace =
        "Unable to open workspace.";


    // Workspace list

    public const string WorkspaceNameColumnHeader =
        "Workspace Name";

    public const string DescriptionColumnHeader =
        "Description";

    public const string FilesColumnHeader =
        "Files";

    public const string LastUpdatedColumnHeader =
        "Last Updated";

    public const string WorkspacesCount =
        "{0} workspaces";

    public const string WorkspaceCount =
        "{0} workspace(s)";


    // Document list columns

    public const string FileNameColumnHeader =
        "File Name";

    public const string TypeColumnHeader =
        "Type";

    public const string ImportedColumnHeader =
        "Imported";

    public const string StatusColumnHeader =
        "Status";

    public const string DocumentCount =
        "{0} document(s)";


    // Search results columns

    public const string NameColumnHeader =
        "Name";

    public const string FileColumnHeader =
        "File";

    public const string MatchColumnHeader =
        "Match";

    public const string MatchesColumnHeader =
        "Matches";


    // Counts and general formatting

    public const string DocumentsCount =
        "{0} documents";

    public const string CountSeparator =
        "|";


    // Workspace/document picker and removal dialogs

    public const string FileTypeLabel =
        "File Type";

    public const string AllDocumentTypes =
        "All types";

    public const string SelectDocumentValidationMessage =
        "Select at least one document.";


    // AI

    public const string AiAssistant =
        "AI Assistant";

    public const string AiAssistanceFutureVersion =
        "AI assistance will be available in a future version.";

    public const string AskAboutDocuments =
        "Ask about your documents...";

    public const string SendButton =
        "Send";
}
