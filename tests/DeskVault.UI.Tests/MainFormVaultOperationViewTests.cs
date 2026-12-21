using DeskVault.UI.Forms;
using DeskVault.UI.Resources;
using DeskVault.UI.Services.Interfaces;
using Moq;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies the main-form vault backup, restore, and health-check menu commands,
/// confirmations, cancellation presentation, and recovery-blocked view state.
/// </summary>
public sealed class MainFormVaultOperationViewTests
{
    /// <summary>
    /// Verifies that backup, restore, and health-check commands are grouped under
    /// Operations and enabled only for an authenticated idle session.
    /// </summary>
    [Fact]
    public void VaultOperationMenuItems_FollowAuthenticatedAndBusyViewState()
    {
        // Arrange
        using MainForm form =
            MainFormDialogTests.CreateMainForm(
                Mock.Of<ISessionBoundDialogCoordinator>());

        MenuStrip mainMenuStrip =
            Assert.Single(form.Controls.OfType<MenuStrip>());

        ToolStripMenuItem operationsMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(mainMenuStrip.Items.Find("operationsMenuItem", false)));

        ToolStripMenuItem backupMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(operationsMenuItem.DropDownItems.Find("backupVaultMenuItem", false)));

        ToolStripMenuItem restoreMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(operationsMenuItem.DropDownItems.Find("restoreVaultMenuItem", false)));

        ToolStripMenuItem checkVaultHealthMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(operationsMenuItem.DropDownItems.Find("checkVaultHealthMenuItem", false)));

        StatusStrip statusStrip =
            Assert.Single(form.Controls.OfType<StatusStrip>());

        // These vault commands are siblings under Operations, not status-strip actions.
        Assert.Equal(UiMessages.OperationsMenu, operationsMenuItem.Text);
        Assert.True(operationsMenuItem.DropDownItems.Count >= 3);
        Assert.Equal("backupVaultMenuItem", operationsMenuItem.DropDownItems[0].Name);
        Assert.Equal("restoreVaultMenuItem", operationsMenuItem.DropDownItems[1].Name);
        Assert.Equal("checkVaultHealthMenuItem", operationsMenuItem.DropDownItems[2].Name);
        Assert.Equal(UiMessages.CheckVaultHealthButton, checkVaultHealthMenuItem.Text);
        Assert.Equal(UiMessages.VaultHealthButtonToolTip, checkVaultHealthMenuItem.ToolTipText);

        Assert.Empty(statusStrip.Items.Find("backupVaultButton", false));
        Assert.Empty(statusStrip.Items.Find("restoreVaultButton", false));
        Assert.Empty(statusStrip.Items.Find("checkVaultHealthButton", false));

        // Protected operations are unavailable before authentication.
        Assert.True(operationsMenuItem.Enabled);
        Assert.False(backupMenuItem.Enabled);
        Assert.False(restoreMenuItem.Enabled);
        Assert.False(checkVaultHealthMenuItem.Enabled);

        // Act
        form.ShowAuthenticatedState();

        // Assert
        Assert.True(backupMenuItem.Enabled);
        Assert.True(restoreMenuItem.Enabled);
        Assert.True(checkVaultHealthMenuItem.Enabled);

        // An active vault operation prevents duplicate submissions.
        form.SetVaultOperationControlsEnabled(false);

        Assert.False(backupMenuItem.Enabled);
        Assert.False(restoreMenuItem.Enabled);
        Assert.False(checkVaultHealthMenuItem.Enabled);

        // Locking the security session keeps the commands unavailable.
        form.ShowLockedState();

        Assert.False(backupMenuItem.Enabled);
        Assert.False(restoreMenuItem.Enabled);
        Assert.False(checkVaultHealthMenuItem.Enabled);
    }

    /// <summary>
    /// Verifies that selecting Check Vault Health raises the corresponding
    /// request event through the MainForm view boundary.
    /// </summary>
    [Fact]
    public void CheckVaultHealthMenuItem_RaisesVaultHealthCheckRequested()
    {
        // Arrange
        using MainForm form =
            MainFormDialogTests.CreateMainForm(
                Mock.Of<ISessionBoundDialogCoordinator>());

        MenuStrip mainMenuStrip =
            Assert.Single(form.Controls.OfType<MenuStrip>());

        ToolStripMenuItem operationsMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(mainMenuStrip.Items.Find("operationsMenuItem", false)));

        ToolStripMenuItem checkVaultHealthMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(operationsMenuItem.DropDownItems.Find("checkVaultHealthMenuItem", false)));

        int requestCount = 0;

        form.VaultHealthCheckRequested +=
            (_, _) => requestCount++;

        form.ShowAuthenticatedState();

        // Act
        checkVaultHealthMenuItem.PerformClick();

        // Assert
        Assert.Equal(1, requestCount);
    }

    /// <summary>
    /// Verifies that cancellation is hosted by the modal progress dialog and
    /// that removing it does not change the status-strip Unlock placement.
    /// </summary>
    [Fact]
    public void CancellationControl_IsHostedByModalProgressDialog()
    {
        using MainForm form =
            MainFormDialogTests.CreateMainForm(
                Mock.Of<ISessionBoundDialogCoordinator>());

        StatusStrip statusStrip =
            Assert.Single(form.Controls.OfType<StatusStrip>());

        Assert.Empty(
            statusStrip.Items.Find(
                "cancelVaultOperationButton",
                searchAllChildren: false));

        Assert.Equal(
            "unlockButton",
            statusStrip.Items[statusStrip.Items.Count - 1].Name);
    }

    /// <summary>
    /// Defines the expected modal-dialog order when an operation requests
    /// a terminal message while its progress dialog is active.
    /// </summary>
    private static readonly string[] expected = ["progress", "terminal-message"];

    /// <summary>
    /// Verifies that a terminal message requested by the operation is shown only
    /// after the progress modal coordinator has returned.
    /// </summary>
    [Fact]
    public async Task TerminalMessageDuringProgress_IsDeferredUntilProgressDialogReturns()
    {
        const long sessionRevision = 52;
        var dialogOrder = new List<string>();
        Form? progressForm = null;
        var coordinator = new Mock<ISessionBoundDialogCoordinator>();

        coordinator
            .Setup(x => x.ShowDialog(
                It.IsAny<Form>(),
                sessionRevision,
                It.IsAny<IWin32Window?>()))
            .Callback<Form, long, IWin32Window?>((dialog, _, _) =>
            {
                if (dialog is VaultOperationProgressDialog)
                {
                    progressForm = dialog;
                    dialogOrder.Add("progress");

                    DialogResult progressResult = dialog.ShowDialog();
                    Assert.Equal(DialogResult.OK, progressResult);
                }
                else
                {
                    Assert.NotNull(progressForm);
                    Assert.True(progressForm.IsDisposed);
                    dialogOrder.Add("terminal-message");
                }
            })
            .Returns(DialogResult.OK);

        using MainForm form = MainFormDialogTests.CreateMainForm(coordinator.Object);

        await form.ShowVaultOperationProgressDialogAsync(
            "Vault Backup",
            "Creating your vault backup",
            "DeskVault is creating a secure backup.",
            "Preparing vault backup...",
            sessionRevision,
            () =>
            {
                form.ShowInformation(
                    "The backup completed.",
                    "Vault Backup",
                    sessionRevision);
                return Task.CompletedTask;
            });

        Assert.Equal(
            expected,
            dialogOrder);
        coordinator.Verify(
            x => x.ShowDialog(
                It.IsAny<Form>(),
                sessionRevision,
                form),
            Times.Exactly(2));
    }

    /// <summary>
    /// Verifies that restore confirmation is session-bound and explains both
    /// replacement of the current vault and the supported DPAPI recovery target.
    /// </summary>
    [Fact]
    public void RestoreConfirmation_UsesSessionBoundWarningAndSupportedTargetText()
    {
        // Arrange
        const long expectedSessionRevision = 37;
        string? capturedMessage = null;

        var coordinator =
            new Mock<ISessionBoundDialogCoordinator>();

        coordinator
            .Setup(x => x.ShowDialog(
                It.IsAny<Form>(),
                expectedSessionRevision,
                It.IsAny<IWin32Window?>()))
            .Callback<Form, long, IWin32Window?>(
                (dialog, _, _) =>
                {
                    Label messageLabel =
                        Assert.IsType<Label>(
                            Assert.Single(
                                dialog.Controls.Find(
                                    "messageLabel",
                                    searchAllChildren: true)));

                    capturedMessage = messageLabel.Text;
                })
            .Returns(DialogResult.No);

        using MainForm form =
            MainFormDialogTests.CreateMainForm(coordinator.Object);

        // Act
        bool confirmed =
            form.ConfirmVaultRestore(expectedSessionRevision);

        // Assert
        Assert.False(confirmed);
        Assert.NotNull(capturedMessage);
        Assert.Contains("replace everything currently stored in DeskVault", capturedMessage);
        Assert.Contains("same Windows account on this computer", capturedMessage);
        Assert.Contains("different Windows account or on another computer is not supported", capturedMessage);

        coordinator.Verify(
            x => x.ShowDialog(
                It.IsAny<Form>(),
                expectedSessionRevision,
                form),
            Times.Once);
    }

    /// <summary>
    /// Verifies that unresolved vault recovery disables Operations commands,
    /// clears protected presentation, and does not offer reauthentication as a bypass.
    /// </summary>
    [Fact]
    public void VaultAccessUnavailableState_ClearsProtectedActionsAndHidesUnlock()
    {
        // Arrange
        const string unavailableMessage =
            "Vault access is unavailable until recovery reaches a safe, verified state.";

        using MainForm form =
            MainFormDialogTests.CreateMainForm(
                Mock.Of<ISessionBoundDialogCoordinator>());

        MenuStrip mainMenuStrip =
            Assert.Single(form.Controls.OfType<MenuStrip>());

        ToolStripMenuItem operationsMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(mainMenuStrip.Items.Find("operationsMenuItem", false)));

        ToolStripMenuItem backupMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(operationsMenuItem.DropDownItems.Find("backupVaultMenuItem", false)));

        ToolStripMenuItem restoreMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(operationsMenuItem.DropDownItems.Find("restoreVaultMenuItem", false)));

        ToolStripMenuItem checkVaultHealthMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(operationsMenuItem.DropDownItems.Find("checkVaultHealthMenuItem", false)));

        StatusStrip statusStrip =
            Assert.Single(form.Controls.OfType<StatusStrip>());

        ToolStripButton unlockButton =
            Assert.IsType<ToolStripButton>(
                Assert.Single(statusStrip.Items.Find("unlockButton", false)));

        Button importButton =
            Assert.IsType<Button>(
                Assert.Single(form.Controls.Find("importButton", searchAllChildren: true)));

        form.ShowAuthenticatedState();

        // Act
        form.ShowVaultAccessUnavailableState(unavailableMessage);

        // A later authenticated-state notification must not reopen the view
        // while the unresolved recovery-maintenance gate remains held.
        form.ShowAuthenticatedState();

        // Assert
        Assert.True(operationsMenuItem.Enabled);
        Assert.False(backupMenuItem.Enabled);
        Assert.False(restoreMenuItem.Enabled);
        Assert.False(checkVaultHealthMenuItem.Enabled);
        Assert.False(unlockButton.Available);
        Assert.False(unlockButton.Enabled);
        Assert.False(importButton.Enabled);

        ToolStripStatusLabel statusLabel =
            Assert.IsType<ToolStripStatusLabel>(
                Assert.Single(statusStrip.Items.Find("statusLabel", false)));

        Assert.Equal(unavailableMessage, statusLabel.Text);
    }

    /// <summary>
    /// Verifies that normal main-form interaction is disabled during whole-vault
    /// maintenance and restored after the maintenance barrier is released.
    /// </summary>
    [Fact]
    public void VaultMaintenanceState_DisablesAndRestoresNormalInteraction()
    {
        // Arrange
        using MainForm form =
            MainFormDialogTests.CreateMainForm(
                Mock.Of<ISessionBoundDialogCoordinator>());

        form.ShowAuthenticatedState();

        Button importButton =
            Assert.IsType<Button>(
                Assert.Single(form.Controls.Find("importButton", searchAllChildren: true)));

        TextBox searchTextBox =
            Assert.IsType<TextBox>(
                Assert.Single(form.Controls.Find("searchTextBox", searchAllChildren: true)));

        // Act
        form.SetVaultMaintenanceInProgress(true);

        // Assert
        Assert.False(importButton.Enabled);
        Assert.False(searchTextBox.Enabled);

        // Act
        form.SetVaultMaintenanceInProgress(false);

        // Assert
        Assert.True(importButton.Enabled);
        Assert.True(searchTextBox.Enabled);
    }
    /// <summary>
    /// Verifies that restore-maintenance closure disables all Operations commands
    /// and that ending the view barrier alone does not authorize re-admission.
    /// </summary>
    [Fact]
    public void VaultOperationMenuItems_RemainDisabledUntilMaintenanceAdmissionIsReopened()
    {
        // Arrange
        using MainForm form =
            MainFormDialogTests.CreateMainForm(
                Mock.Of<ISessionBoundDialogCoordinator>());

        MenuStrip mainMenuStrip =
            Assert.Single(form.Controls.OfType<MenuStrip>());

        ToolStripMenuItem operationsMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(mainMenuStrip.Items.Find("operationsMenuItem", false)));

        ToolStripMenuItem backupMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(operationsMenuItem.DropDownItems.Find("backupVaultMenuItem", false)));

        ToolStripMenuItem restoreMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(operationsMenuItem.DropDownItems.Find("restoreVaultMenuItem", false)));

        ToolStripMenuItem checkVaultHealthMenuItem =
            Assert.IsType<ToolStripMenuItem>(
                Assert.Single(operationsMenuItem.DropDownItems.Find("checkVaultHealthMenuItem", false)));

        form.ShowAuthenticatedState();

        Assert.True(backupMenuItem.Enabled);
        Assert.True(restoreMenuItem.Enabled);
        Assert.True(checkVaultHealthMenuItem.Enabled);

        // Whole-vault restore maintenance closes ordinary presentation admission.
        form.SetVaultMaintenanceInProgress(true);

        Assert.False(backupMenuItem.Enabled);
        Assert.False(restoreMenuItem.Enabled);
        Assert.False(checkVaultHealthMenuItem.Enabled);

        // Releasing the view barrier does not itself prove that shared
        // active-use admission is safe to reopen.
        form.SetVaultMaintenanceInProgress(false);

        Assert.False(backupMenuItem.Enabled);
        Assert.False(restoreMenuItem.Enabled);
        Assert.False(checkVaultHealthMenuItem.Enabled);

        // The presenter explicitly reports that admission may reopen.
        form.SetVaultOperationControlsEnabled(true);

        Assert.True(backupMenuItem.Enabled);
        Assert.True(restoreMenuItem.Enabled);
        Assert.True(checkVaultHealthMenuItem.Enabled);
    }
}
