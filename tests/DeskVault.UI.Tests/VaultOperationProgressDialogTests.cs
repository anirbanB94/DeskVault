using DeskVault.UI.Forms;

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
    private static TestableVaultOperationProgressDialog CreateDialog()
    {
        return new TestableVaultOperationProgressDialog();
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
        public TestableVaultOperationProgressDialog()
            : base(
                "Vault Backup",
                "Creating your vault backup",
                "DeskVault is creating a secure backup.",
                "Creating vault backup...")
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