using DeskVault.UI.Forms;
using DeskVault.UI.Resources;
using DeskVault.UI.Views;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies the modal vault-operation progress dialog's safe cancellation and completion behaviour.
/// </summary>
public sealed class VaultOperationProgressDialogTests
{
    /// <summary>
    /// Verifies that the Cancel button starts disabled and is enabled only
    /// while the Application-defined safe boundary permits cancellation.
    /// </summary>
    [Fact]
    public void CancelButton_IsEnabledOnlyAtSafeCancellationBoundaries()
    {
        using TestableVaultOperationProgressDialog dialog =
            CreateDialog();

        Button cancelButton = GetCancelButton(dialog);

        Assert.False(cancelButton.Enabled);

        dialog.SetCancellationEnabled(true);
        Assert.True(cancelButton.Enabled);

        dialog.SetCancellationEnabled(false);
        Assert.False(cancelButton.Enabled);

        dialog.SetCancellationEnabled(true);
        Assert.True(cancelButton.Enabled);
    }

    /// <summary>
    /// Verifies that safe Application progress text is displayed in the stage label.
    /// </summary>
    [Fact]
    public void UpdateStage_UpdatesTheDisplayedStageDescription()
    {
        using TestableVaultOperationProgressDialog dialog =
            CreateDialog();

        const string expectedStage = "Validating the selected backup...";

        dialog.UpdateStage(expectedStage);

        Label stageLabel =
            Assert.IsType<Label>(
                Assert.Single(
                    dialog.Controls.Find(
                        "stageLabel",
                        searchAllChildren: true)));

        Assert.Equal(expectedStage, stageLabel.Text);
    }

    /// <summary>
    /// Verifies that health-check history retains the completed stage while
    /// the next actual health check is executing.
    /// </summary>
    [Fact]
    public void HealthAssessmentProgress_WhenNextCheckStarts_RetainsPreviousCheckAsFinished()
    {
        // Arrange
        using TestableVaultOperationProgressDialog dialog =
            CreateDialog(VaultOperationProgressPresentationMode.HealthAssessment);

        dialog.Show();

        // Act
        dialog.UpdateHealthAssessmentProgress(
            UiMessages.VaultHealthDatabaseIntegrityStatus,
            UiMessages.VaultHealthSourceDatabaseIntegrity,
            isFinalizing: false);

        dialog.UpdateHealthAssessmentProgress(
            UiMessages.VaultHealthDocumentArtifactReconciliationStatus,
            UiMessages.VaultHealthSourceDocumentArtifactReconciliation,
            isFinalizing: false);

        // Assert
        ListView history = Assert.IsType<ListView>(
            Assert.Single(dialog.Controls.Find("healthCheckListView", true)));

        Assert.Equal(2, history.Items.Count);

        Assert.True(
            history.GetItemRect(1).Bottom <= history.ClientRectangle.Bottom,
            "All reported health checks must fit in the visible checklist.");

        Label descriptionLabel = Assert.IsType<Label>(
            Assert.Single(dialog.Controls.Find("descriptionLabel", true)));

        Label healthCheckHeadingLabel = Assert.IsType<Label>(
            Assert.Single(dialog.Controls.Find("healthCheckHeadingLabel", true)));

        int measuredDescriptionHeight = TextRenderer.MeasureText(
            descriptionLabel.Text,
            descriptionLabel.Font,
            new Size(descriptionLabel.Width, 1000),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl).Height;

        Assert.True(descriptionLabel.Height >= measuredDescriptionHeight);
        Assert.True(healthCheckHeadingLabel.Top >= descriptionLabel.Bottom);
        Assert.True(history.Top >= healthCheckHeadingLabel.Bottom);

        Assert.Equal(
            UiMessages.VaultHealthSourceDatabaseIntegrity,
            history.Items[0].Text);

        Assert.Equal(
            UiMessages.VaultHealthProgressCheckFinished,
            history.Items[0].SubItems[1].Text);

        Assert.Equal(
            UiMessages.VaultHealthSourceDocumentArtifactReconciliation,
            history.Items[1].Text);

        Assert.Equal(
            UiMessages.VaultHealthProgressCheckInProgress,
            history.Items[1].SubItems[1].Text);


        ProgressBar progressBar = Assert.IsType<ProgressBar>(
            Assert.Single(dialog.Controls.Find("operationProgressBar", true)));

        Assert.Equal(ProgressBarStyle.Marquee, progressBar.Style);
    }

    /// <summary>
    /// Verifies that finalization finishes the last health check, remains a
    /// separate current stage, and disables user cancellation.
    /// </summary>
    [Fact]
    public void HealthAssessmentProgress_WhenFinalizationStarts_FinishesChecksAndDisablesCancellation()
    {
        // Arrange
        using TestableVaultOperationProgressDialog dialog =
            CreateDialog(VaultOperationProgressPresentationMode.HealthAssessment);

        dialog.Show();
        dialog.SetCancellationEnabled(true);

        dialog.UpdateHealthAssessmentProgress(
            UiMessages.VaultHealthDatabaseIntegrityStatus,
            UiMessages.VaultHealthSourceDatabaseIntegrity,
            isFinalizing: false);

        dialog.UpdateHealthAssessmentProgress(
            UiMessages.VaultHealthRestoreLifecycleStatus,
            UiMessages.VaultHealthSourceRestoreLifecycle,
            isFinalizing: false);

        // Act
        dialog.UpdateHealthAssessmentProgress(
            UiMessages.VaultHealthFinalizingAssessmentStatus,
            checkName: null,
            isFinalizing: true);

        // Assert
        ListView history = Assert.IsType<ListView>(
            Assert.Single(dialog.Controls.Find("healthCheckListView", true)));

        Assert.Equal(2, history.Items.Count);

        Assert.Equal(
            UiMessages.VaultHealthSourceDatabaseIntegrity,
            history.Items[0].Text);

        Assert.Equal(
            UiMessages.VaultHealthSourceRestoreLifecycle,
            history.Items[1].Text);

        Assert.Equal(
            UiMessages.VaultHealthProgressCheckFinished,
            history.Items[0].SubItems[1].Text);

        Assert.Equal(
            UiMessages.VaultHealthProgressCheckFinished,
            history.Items[1].SubItems[1].Text);

        Label stageLabel = Assert.IsType<Label>(
            Assert.Single(dialog.Controls.Find("stageLabel", true)));

        Assert.Equal(
            UiMessages.VaultHealthFinalizingAssessmentStatus,
            stageLabel.Text);

        Button cancelButton = Assert.IsType<Button>(
            Assert.Single(dialog.Controls.Find("cancelButton", true)));

        Assert.False(cancelButton.Enabled);
    }

    /// <summary>
    /// Verifies that standard backup/restore progress does not display the
    /// health-assessment checklist.
    /// </summary>
    [Fact]
    public void StandardVaultOperationProgress_DoesNotDisplayHealthAssessmentHistory()
    {
        // Arrange
        using TestableVaultOperationProgressDialog dialog = CreateDialog();
        dialog.Show();

        // Act
        dialog.UpdateStage("Validating the selected backup...");

        // Assert
        ListView history = Assert.IsType<ListView>(
            Assert.Single(dialog.Controls.Find("healthCheckListView", true)));

        Assert.False(history.Visible);
        Assert.Empty(history.Items);
    }
    /// <summary>
    /// Verifies that document counts switch the progress bar to a true determinate percentage.
    /// </summary>
    [Fact]
    public void UpdateProgress_WhenVerifiedDocumentCountsAreAvailable_ShowsDeterminatePercentage()
    {
        using TestableVaultOperationProgressDialog dialog = CreateDialog();

        dialog.Show();

        dialog.UpdateProgress(
            "Capturing encrypted document artifacts...",
            completedDocuments: 3,
            totalDocuments: 8);

        ProgressBar progressBar = Assert.IsType<ProgressBar>(
            Assert.Single(dialog.Controls.Find("operationProgressBar", true)));
        Label countLabel = Assert.IsType<Label>(
            Assert.Single(dialog.Controls.Find("documentProgressLabel", true)));

        Assert.Equal(ProgressBarStyle.Continuous, progressBar.Style);
        Assert.Equal(8, progressBar.Maximum);
        Assert.Equal(3, progressBar.Value);
        Assert.True(countLabel.Visible);
        Assert.Equal("3 of 8 documents (38%).", countLabel.Text);
    }

    /// <summary>
    /// Verifies that stages without a verified total remain honestly indeterminate.
    /// </summary>
    [Fact]
    public void UpdateProgress_WhenDocumentCountsAreUnknown_UsesMarqueeAndClearsCount()
    {
        using TestableVaultOperationProgressDialog dialog = CreateDialog();

        dialog.Show();

        dialog.UpdateProgress(
            "Validating backup contents...",
            completedDocuments: null,
            totalDocuments: null);

        ProgressBar progressBar = Assert.IsType<ProgressBar>(
            Assert.Single(dialog.Controls.Find("operationProgressBar", true)));
        Label countLabel = Assert.IsType<Label>(
            Assert.Single(dialog.Controls.Find("documentProgressLabel", true)));

        Assert.Equal(ProgressBarStyle.Marquee, progressBar.Style);
        Assert.False(countLabel.Visible);
        Assert.Empty(countLabel.Text);
    }

    /// <summary>
    /// Verifies that an empty document inventory is represented as a completed zero-item stage.
    /// </summary>
    [Fact]
    public void UpdateProgress_WhenDocumentInventoryIsEmpty_ShowsCompletedEmptyState()
    {
        using TestableVaultOperationProgressDialog dialog = CreateDialog();

        dialog.UpdateProgress(
            "Capturing encrypted document artifacts...",
            completedDocuments: 0,
            totalDocuments: 0);

        ProgressBar progressBar = Assert.IsType<ProgressBar>(
            Assert.Single(dialog.Controls.Find("operationProgressBar", true)));
        Label countLabel = Assert.IsType<Label>(
            Assert.Single(dialog.Controls.Find("documentProgressLabel", true)));

        Assert.Equal(ProgressBarStyle.Continuous, progressBar.Style);
        Assert.Equal(1, progressBar.Maximum);
        Assert.Equal(1, progressBar.Value);
        Assert.Equal("No documents to process (100%).", countLabel.Text);
    }

    /// <summary>
    /// Verifies that the window close action never dismisses an active operation
    /// and requests cancellation only when the safe-boundary contract allows it.
    /// </summary>
    [Fact]
    public void WindowClose_StaysOpenAndRequestsCancellationOnlyAtSafeBoundary()
    {
        using TestableVaultOperationProgressDialog dialog =
            CreateDialog();

        int cancellationRequests = 0;
        dialog.CancelRequested += (_, _) => cancellationRequests++;

        var nonCancellableClose =
            new FormClosingEventArgs(
                CloseReason.UserClosing,
                cancel: false);

        dialog.RaiseFormClosing(nonCancellableClose);

        Assert.True(nonCancellableClose.Cancel);
        Assert.Equal(0, cancellationRequests);

        dialog.SetCancellationEnabled(true);

        var cancellableClose =
            new FormClosingEventArgs(
                CloseReason.UserClosing,
                cancel: false);

        dialog.RaiseFormClosing(cancellableClose);

        Assert.True(cancellableClose.Cancel);
        Assert.Equal(1, cancellationRequests);
        Assert.False(GetCancelButton(dialog).Enabled);
    }

    /// <summary>
    /// Verifies that terminal completion disables cancellation and permits
    /// the modal surface to close without emitting a cancellation request.
    /// </summary>
    [Fact]
    public void Complete_DisablesCancellationAndAllowsWindowClose()
    {
        using TestableVaultOperationProgressDialog dialog =
            CreateDialog();

        int cancellationRequests = 0;
        dialog.CancelRequested += (_, _) => cancellationRequests++;
        dialog.SetCancellationEnabled(true);

        // Act
        dialog.Complete();

        var closing =
            new FormClosingEventArgs(
                CloseReason.UserClosing,
                cancel: false);

        dialog.RaiseFormClosing(closing);

        Assert.False(GetCancelButton(dialog).Enabled);
        Assert.False(closing.Cancel);
        Assert.Equal(0, cancellationRequests);
    }

    /// <summary>
    /// Creates a test dialog that exposes the protected closing callback.
    /// </summary>
    /// <returns>The testable progress dialog.</returns>
    private static TestableVaultOperationProgressDialog CreateDialog(
        VaultOperationProgressPresentationMode presentationMode =
            VaultOperationProgressPresentationMode.StandardVaultOperation)
    {
        return new TestableVaultOperationProgressDialog(presentationMode);
    }

    /// <summary>
    /// Finds the Cancel button inside the dialog footer.
    /// </summary>
    /// <param name="dialog">The dialog whose Cancel button is retrieved.</param>
    /// <returns>The Cancel button instance.</returns>
    private static Button GetCancelButton(
        VaultOperationProgressDialog dialog)
    {
        return Assert.IsType<Button>(
            Assert.Single(
                dialog.Controls.Find(
                    "cancelButton",
                    searchAllChildren: true)));
    }

    /// <summary>
    /// Exposes the protected form-closing callback for deterministic boundary tests.
    /// </summary>
    private sealed class TestableVaultOperationProgressDialog :
        VaultOperationProgressDialog
    {
        /// <summary>
        /// Initializes the test dialog with stable presentation text.
        /// </summary>
        public TestableVaultOperationProgressDialog(
            VaultOperationProgressPresentationMode presentationMode =
                VaultOperationProgressPresentationMode.StandardVaultOperation)
            : base(
                "Vault Backup",
                "Creating your vault backup",
                "DeskVault is creating a secure backup.",
                "Creating vault backup...",
                presentationMode)
        {
        }

        /// <summary>
        /// Raises the form-closing callback with the supplied close reason.
        /// </summary>
        /// <param name="e">The form-closing event arguments.</param>
        public void RaiseFormClosing(FormClosingEventArgs e)
        {
            OnFormClosing(e);
        }
    }
}
