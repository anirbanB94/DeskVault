using DeskVault.Application.Documents;

namespace DeskVault.UI.Resources;

/// <summary>
/// Defines user-facing text displayed by the main window, document presentations and workspace dialogs.
/// </summary>
public static class UiMessages
{
    // Application

    /// <summary>Gets the application title displayed by DeskVault.</summary>
    public const string DeskVaultTitle =
        "DeskVault";

    /// <summary>Gets the title displayed for the DeskVault workspace.</summary>
    public const string DeskVaultWorkspaceTitle =
        "DeskVault Workspace";

    /// <summary>Gets the title displayed when database initialization fails.</summary>
    public const string DatabaseInitializationFailedTitle =
        "Database Initialization Failed";

    /// <summary>Gets the message displayed when the local database cannot be initialized.</summary>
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

    /// <summary>Gets the title displayed when startup configuration cannot be initialized.</summary>
    public const string StartupConfigurationFailedTitle =
        "Startup Configuration Failed";

    /// <summary>Gets the explanation displayed when startup configuration cannot be loaded or validated.</summary>
    public const string UnableToInitializeStartupConfiguration =
        "DeskVault could not start because its startup configuration could not be loaded or validated. " +
        "Check appsettings.json and any environment-specific configuration. " +
        "Verify Security:AutomaticLock:Enabled and, when enabled, " +
        "Security:AutomaticLock:InactivityTimeoutMinutes. " +
        "The vault has not been opened.";

    /// <summary>Gets the title displayed by the Windows Hello authentication dialog.</summary>
    public const string WindowsHelloAuthenticationTitle =
        "Unlock DeskVault";

    /// <summary>Gets the instructions displayed before Windows Hello authentication.</summary>
    public const string WindowsHelloAuthenticationDescription =
        "Verify your identity with Windows Hello to unlock your protected vault. " +
        "Windows Hello is required to continue.";

    /// <summary>Gets the label displayed on the Windows Hello authentication button.</summary>
    public const string WindowsHelloAuthenticationButton =
        "Verify with Windows Hello";

    /// <summary>Gets the status displayed while Windows Hello authentication is ready to begin.</summary>
    public const string WindowsHelloAuthenticationReady =
        "DeskVault is waiting for Windows Hello verification.";

    /// <summary>Gets the instruction displayed while Windows Hello verification is in progress.</summary>
    public const string WindowsHelloAuthenticationInProgress =
        "Complete the Windows Hello prompt to continue.";

    /// <summary>Gets the message displayed when Windows Hello authentication does not authorize access.</summary>
    public const string WindowsHelloAuthenticationFailed =
        "Windows Hello did not authorize access. Try again or close DeskVault.";

    /// <summary>Gets the status displayed while Windows Hello authentication is being cancelled.</summary>
    public const string WindowsHelloAuthenticationCancelling =
        "Cancelling Windows Hello authentication...";


    // Common UI

    /// <summary>Gets the label displayed on a button that opens the selected item.</summary>
    public const string OpenButton =
        "Open";

    /// <summary>Gets the label displayed on a button that closes the current view.</summary>
    public const string CloseButton =
        "Close";

    /// <summary>Gets the label displayed on a button that cancels the current operation.</summary>
    public const string CancelButton =
        "Cancel";

    /// <summary>Gets the label displayed on a button that saves the current changes.</summary>
    public const string SaveButton =
        "Save";

    /// <summary>Gets the label displayed on a button that creates the selected item.</summary>
    public const string CreateButton =
        "Create";

    /// <summary>Gets the label displayed on a button that removes the selected item.</summary>
    public const string RemoveButton =
        "Remove";

    /// <summary>Gets the label used for a view action.</summary>
    public const string View =
        "View";

    /// <summary>Gets the label displayed on an acknowledgement button.</summary>
    public const string OkButtonText =
        "OK";

    /// <summary>Gets the affirmative response displayed in confirmation dialogs.</summary>
    public const string YesButtonText =
        "Yes";

    /// <summary>Gets the negative response displayed in confirmation dialogs.</summary>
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

    /// <summary>Gets the title displayed by the document-opening dialog.</summary>
    public const string OpenDocumentTitle =
        "Open Document";

    /// <summary>Gets the heading displayed for the document list column.</summary>
    public const string DocumentColumnHeader =
        "Documents";

    /// <summary>Gets the title displayed by the document-import file picker.</summary>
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

    /// <summary>Gets the file-picker filter that includes all files.</summary>
    public const string AllFilesFilter =
        "All Files|*.*";

    /// <summary>Gets the label displayed on the document-import button.</summary>
    public const string ImportButton =
        "Import";

    /// <summary>Gets the label displayed on the document-reprocessing button.</summary>
    public const string ReprocessButton =
        "Reprocess";

    /// <summary>Gets the label displayed on the search button.</summary>
    public const string SearchButton =
        "Search";

    /// <summary>Gets the label displayed on the button that clears the current search.</summary>
    public const string ClearSearchButton =
        "Clear";

    /// <summary>Gets the label displayed on the button that loads additional results.</summary>
    public const string LoadMoreButton =
        "Load More";

    /// <summary>Gets the empty-state message displayed when no documents have been imported.</summary>
    public const string NoDocumentsImportedMessage =
        "No documents imported yet.";

    /// <summary>Gets the instruction displayed when the document list is empty.</summary>
    public const string ImportFirstDocumentMessage =
        "Use Import to add your first document.";

    /// <summary>Gets the search file-type option that includes all supported types.</summary>
    public const string SearchFileTypeAll =
        "All file types";


    // Document removal and lifecycle

    /// <summary>Gets the title displayed by the document-removal confirmation dialog.</summary>
    public const string RemoveDocumentTitle =
        "Remove Document";

    /// <summary>Gets the label used for the action that closes a document.</summary>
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

    /// <summary>Gets the title displayed after a document has been removed.</summary>
    public const string DocumentRemovedTitle =
        "Document Removed";

    /// <summary>Gets the title displayed when document removal fails.</summary>
    public const string RemoveFailedTitle =
        "Remove Failed";

    /// <summary>Gets the fallback message displayed when document removal fails unexpectedly.</summary>
    public const string UnableToRemoveDocument =
        "An unexpected error occurred while removing the document.";


    // Document opening and processing

    /// <summary>Gets the status displayed when the application is ready.</summary>
    public const string ReadyStatus =
        "Ready";

    /// <summary>Gets the label displayed on the button used to unlock DeskVault.</summary>
    public const string UnlockDeskVaultButton =
        "Unlock DeskVault";

    /// <summary>Gets the message displayed when the authentication dialog cannot be opened.</summary>
    public const string AuthenticationDialogOpenFailed =
        "The authentication prompt could not be opened. Try again.";

    /// <summary>Gets the status displayed while the DeskVault session is locked.</summary>
    public const string LockedSessionStatus =
        "DeskVault is locked. Authenticate to access protected content.";

    /// <summary>Gets the status displayed when documents cannot be loaded.</summary>
    public const string UnableToLoadDocumentsStatus =
        "Unable to load documents.";

    /// <summary>Gets the message displayed when imported documents cannot be loaded.</summary>
    public const string UnableToLoadDocuments =
        "The imported documents could not be loaded.";

    /// <summary>Gets the status displayed while a document is being imported.</summary>
    public const string ImportingDocumentStatus =
        "Importing document...";

    /// <summary>Gets the title displayed when document import completes.</summary>
    public const string ImportCompleteTitle =
        "Import Complete";

    /// <summary>Gets the title displayed when document import fails.</summary>
    public const string ImportFailedTitle =
        "Import Failed";

    /// <summary>Gets the status displayed while a document is being opened.</summary>
    public const string OpeningDocumentStatus =
        "Opening document...";

    /// <summary>Gets the status displayed after a document has been opened.</summary>
    public const string DocumentOpenedStatus =
        "Document opened.";

    /// <summary>Gets the status displayed when a document cannot be opened.</summary>
    public const string UnableToOpenDocumentStatus =
        "Unable to open document.";

    /// <summary>Gets the message displayed when document opening fails.</summary>
    public const string UnableToOpenDocument =
        "The document could not be opened.";

    /// <summary>Gets the status displayed while a document is being removed.</summary>
    public const string RemovingDocumentStatus =
        "Removing document...";

    /// <summary>Gets the status displayed when document removal fails.</summary>
    public const string UnableToRemoveDocumentStatus =
        "Unable to remove document.";

    /// <summary>Gets the fallback message displayed when document import fails unexpectedly.</summary>
    public const string UnexpectedImportError =
        "An unexpected error occurred while importing the document.";

    /// <summary>Gets the status displayed while a document is being reprocessed.</summary>
    public const string ReprocessingDocumentStatus =
        "Reprocessing document...";

    /// <summary>Gets the status displayed after document reprocessing succeeds.</summary>
    public const string DocumentReprocessedStatus =
        "Document reprocessed successfully.";

    /// <summary>Gets the title displayed after document reprocessing completes.</summary>
    public const string ReprocessDocumentTitle =
        "Document Reprocessed";

    /// <summary>Gets the status displayed when document reprocessing fails.</summary>
    public const string UnableToReprocessDocumentStatus =
        "Unable to reprocess document.";

    /// <summary>Gets the message displayed when document reprocessing cannot be completed.</summary>
    public const string UnableToReprocessDocument =
        "The document could not be reprocessed.";

    /// <summary>
    /// Gets the title used when presenting a document-processing outcome.
    /// </summary>
    public const string DocumentProcessingTitle =
        "Document Processing";

    /// <summary>
    /// Gets the title displayed after successful automatic document processing.
    /// </summary>
    public const string DocumentProcessingCompletedTitle =
        "Processing Complete";

    /// <summary>
    /// Gets the success message displayed after automatic document processing.
    /// </summary>
    public const string DocumentProcessingCompletedStatus =
        "Document processing completed successfully.";

    /// <summary>
    /// Gets the status displayed when the selected format has no supported text extractor.
    /// </summary>
    public const string DocumentProcessingUnsupportedStatus =
        "Keyword-search processing is unavailable for this file type.";

    /// <summary>
    /// Gets the explanation displayed when automatic keyword-search processing is unsupported.
    /// </summary>
    public const string DocumentProcessingUnsupportedMessage =
        "This file type does not support keyword-search processing. The document was imported successfully, but it will not be searchable by extracted keywords.";


    // Document workspace presentation

    /// <summary>Gets the title displayed by the document-view form.</summary>
    public const string DocumentViewTitle =
        "Document";

    /// <summary>Gets the glyph displayed on the document actions menu button.</summary>
    public const string DocumentActionsButton =
        "⋯";

    /// <summary>Gets the fallback name used when a document workspace has no display name.</summary>
    public const string DocumentWorkspaceFallbackName =
        "Document";

    /// <summary>Gets the display name used for the temporary workspace.</summary>
    public const string TemporaryWorkspace =
        "Temporary Workspace";

    /// <summary>Gets the navigation label used to return to the document list.</summary>
    public const string BackToDocuments =
        "← Documents";

    /// <summary>Gets the navigation label used to return to the workspace list.</summary>
    public const string BackToWorkspaces =
        "← Workspaces";

    /// <summary>Gets the glyph displayed on the workspace menu button.</summary>
    public const string WorkspaceMenuButton =
        "⋯";

    /// <summary>Gets the label displayed on the AI action button.</summary>
    public const string AiButton =
        "AI";

    /// <summary>Gets the title displayed for document information.</summary>
    public const string DocumentInformation =
        "Document Information";

    /// <summary>Gets the label used for the document display name.</summary>
    public const string DisplayNameLabel =
        "Display Name:";

    /// <summary>Gets the label used for the original document filename.</summary>
    public const string DocumentFileNameLabel =
        "File Name:";

    /// <summary>Gets the label used for the document file type.</summary>
    public const string DocumentFileTypeLabel =
        "File Type:";

    /// <summary>Gets the label used for the document import timestamp.</summary>
    public const string ImportedAtLabel =
        "Imported At:";

    /// <summary>Gets the label used for a document status value.</summary>
    public const string StatusLabel =
        "Status:";

    /// <summary>
    /// Gets the label for the independently presented processing execution state.
    /// </summary>
    public const string ProcessingLabel =
        "Processing:";

    /// <summary>
    /// Gets the label for the independently presented KeywordSearch availability.
    /// </summary>
    public const string KeywordSearchLabel =
        "Keyword Search:";

    /// <summary>Gets the label used for the document SHA-256 hash.</summary>
    public const string Sha256Label =
        "SHA-256:";

    /// <summary>Gets the label used for the action that saves the current view as a workspace.</summary>
    public const string SaveAsWorkspace =
        "Save as Workspace";

    /// <summary>Gets the label used for the document-removal action.</summary>
    public const string RemoveDocument =
        "Remove Document";

    /// <summary>Gets the label used for the action that closes the current workspace.</summary>
    public const string CloseWorkspace =
        "Close Workspace";

    /// <summary>Gets the generic workspace label.</summary>
    public const string Workspace =
        "Workspace";

    /// <summary>Gets the label or placeholder used for the workspace description.</summary>
    public const string WorkspaceDescription =
        "Workspace description";

    /// <summary>Gets the accessible name for tab navigation.</summary>
    public const string TabsNavigation =
        "Tabs";

    /// <summary>Gets the accessible name for sidebar navigation.</summary>
    public const string SidebarNavigation =
        "Sidebar";

    /// <summary>Gets the empty-state message displayed when no documents are open.</summary>
    public const string NoDocumentsOpen =
        "No documents open";


    // Document preview

    /// <summary>Gets the title displayed when a document preview is unavailable.</summary>
    public const string PreviewUnavailableTitle =
        "Preview Unavailable";

    /// <summary>Gets the message displayed when a document format is not supported for in-app preview.</summary>
    public const string UnsupportedDocumentPreviewMessage =
        "This document format is not supported for in-app preview.";

    /// <summary>Gets the label displayed on the button that opens a document externally.</summary>
    public const string OpenExternallyButton =
        "Open Externally";


    // Workspace management

    /// <summary>Gets the label used for the workspace collection.</summary>
    public const string Workspaces =
        "Workspaces";

    /// <summary>Gets the placeholder displayed in the document search input.</summary>
    public const string SearchDocumentsPlaceholder =
        "Search documents...";

    /// <summary>Gets the status displayed when document search fails.</summary>
    public const string SearchFailedStatus =
        "Search failed.";

    /// <summary>Gets the message displayed when document search cannot be completed.</summary>
    public const string SearchFailedMessage =
        "The search could not be completed. Please try again.";

    /// <summary>Gets the empty-state message displayed when no workspaces are available.</summary>
    public const string NoWorkspacesAvailable =
        "No workspaces available.";

    /// <summary>Gets the label identifying the required workspace-name field.</summary>
    public const string RequiredWorkspaceNameLabel =
        "*Workspace Name:";

    /// <summary>Gets the validation message displayed when a workspace name is missing.</summary>
    public const string WorkspaceNameRequired =
        "Workspace name is required.";

    /// <summary>Gets the label used for a description field.</summary>
    public const string DescriptionLabel =
        "Description:";

    /// <summary>Gets the title displayed by the workspace-creation dialog.</summary>
    public const string CreateWorkspaceTitle =
        "Create Workspace";

    /// <summary>Gets the title displayed by the workspace-details update dialog.</summary>
    public const string UpdateWorkspaceDetailsTitle =
        "Update Workspace Details";

    /// <summary>Gets the label used for the workspace-deletion action.</summary>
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

    /// <summary>Gets the title displayed by the dialog for adding documents to a workspace.</summary>
    public const string AddDocumentsToWorkspace =
        "Add Documents to Workspace";

    /// <summary>Gets the title displayed by the dialog for removing documents from a workspace.</summary>
    public const string RemoveDocumentsFromWorkspace =
        "Remove Documents from Workspace";

    /// <summary>Gets the empty-state message displayed when no documents are available for selection.</summary>
    public const string NoDocumentsAvailable =
        "No documents available.";

    /// <summary>Gets the empty-state message displayed when the workspace contains no documents.</summary>
    public const string NoDocumentsInWorkspace =
        "No documents in this workspace.";

    /// <summary>Gets the label displayed on the button that adds the selected documents.</summary>
    public const string AddSelectedButton =
        "Add Selected";

    /// <summary>Gets the label displayed on the button that removes the selected documents.</summary>
    public const string RemoveSelectedButton =
        "Remove Selected";

    /// <summary>Gets the message displayed when a workspace cannot be created.</summary>
    public const string UnableToCreateWorkspace =
        "Unable to create workspace.";

    /// <summary>Gets the fallback name used when the current workspace name is unavailable.</summary>
    public const string CurrentWorkspaceFallbackName =
        "this workspace";

    /// <summary>Gets the message displayed when a workspace cannot be closed.</summary>
    public const string UnableToCloseWorkspace =
        "Unable to close workspace.";

    /// <summary>Gets the message displayed when a workspace cannot be removed.</summary>
    public const string UnableToRemoveWorkspace =
        "Unable to remove workspace.";

    /// <summary>Gets the title displayed by the workspace-opening dialog.</summary>
    public const string OpenWorkspaceTitle =
        "Open Workspace";

    /// <summary>Gets the message displayed when a workspace cannot be opened.</summary>
    public const string UnableToOpenWorkspace =
        "Unable to open workspace.";


    // Workspace list

    /// <summary>Gets the heading for the workspace-name column.</summary>
    public const string WorkspaceNameColumnHeader =
        "Workspace Name";

    /// <summary>Gets the heading for the description column.</summary>
    public const string DescriptionColumnHeader =
        "Description";

    /// <summary>Gets the heading for the files column.</summary>
    public const string FilesColumnHeader =
        "Files";

    /// <summary>Gets the heading for the last-updated column.</summary>
    public const string LastUpdatedColumnHeader =
        "Last Updated";

    /// <summary>Gets the formatted plural count of workspaces.</summary>
    public const string WorkspacesCount =
        "{0} workspaces";

    /// <summary>Gets the formatted count of workspaces.</summary>
    public const string WorkspaceCount =
        "{0} workspace(s)";


    // Document list columns

    /// <summary>Gets the heading for the document filename column.</summary>
    public const string FileNameColumnHeader =
        "File Name";

    /// <summary>Gets the heading for the document type column.</summary>
    public const string TypeColumnHeader =
        "Type";

    /// <summary>Gets the heading for the document import-date column.</summary>
    public const string ImportedColumnHeader =
        "Imported";

    /// <summary>Gets the heading for the status column.</summary>
    public const string StatusColumnHeader =
        "Status";

    /// <summary>
    /// Gets the document-list column heading for processing execution state.
    /// </summary>
    public const string ProcessingColumnHeader =
        "Processing";

    /// <summary>
    /// Gets the document-list column heading for KeywordSearch availability.
    /// </summary>
    public const string KeywordSearchColumnHeader =
        "Keyword Search";

    /// <summary>Gets the formatted count of documents.</summary>
    public const string DocumentCount =
        "{0} document(s)";


    // Search results columns

    /// <summary>Gets the heading for the name column in search results.</summary>
    public const string NameColumnHeader =
        "Name";

    /// <summary>Gets the heading for the file column in search results.</summary>
    public const string FileColumnHeader =
        "File";

    /// <summary>Gets the heading for the match column in search results.</summary>
    public const string MatchColumnHeader =
        "Match";

    /// <summary>Gets the heading for the matches column in search results.</summary>
    public const string MatchesColumnHeader =
        "Matches";


    // Counts and general formatting

    /// <summary>Gets the formatted plural count of documents.</summary>
    public const string DocumentsCount =
        "{0} documents";

    /// <summary>Gets the separator displayed between adjacent count values.</summary>
    public const string CountSeparator =
        "|";


    // Workspace/document picker and removal dialogs

    /// <summary>Gets the label used for the file-type field.</summary>
    public const string FileTypeLabel =
        "File Type";

    /// <summary>Gets the file-type option that includes all document types.</summary>
    public const string AllDocumentTypes =
        "All types";

    /// <summary>Gets the validation message displayed when no document is selected.</summary>
    public const string SelectDocumentValidationMessage =
        "Select at least one document.";


    // AI

    /// <summary>Gets the title displayed for the AI assistant.</summary>
    public const string AiAssistant =
        "AI Assistant";

    /// <summary>Gets the message explaining that AI assistance is planned for a future version.</summary>
    public const string AiAssistanceFutureVersion =
        "AI assistance will be available in a future version.";

    /// <summary>Gets the placeholder displayed in the document-question input.</summary>
    public const string AskAboutDocuments =
        "Ask about your documents...";

    /// <summary>Gets the label displayed on the button that sends a message.</summary>
    public const string SendButton =
        "Send";
}
