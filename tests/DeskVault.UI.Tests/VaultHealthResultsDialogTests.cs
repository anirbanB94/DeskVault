using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.UI.Forms;
using DeskVault.UI.Presenters;
using DeskVault.UI.Resources;
using DeskVault.UI.Views;
using Moq;
using WindowsForms = System.Windows.Forms;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies the WinForms results dialog renders safe content and delegates
/// clipboard interaction through the supplied UI boundary.
/// </summary>
public sealed class VaultHealthResultsDialogTests
{
    /// <summary>
    /// Verifies the results dialog displays the mapped state and details
    /// and exposes Check again as a distinct non-mutating modal result.
    /// </summary>
    [Fact]
    public void Constructor_WhenSafeResultsAreSupplied_RendersContentAndActionLabels()
    {
        // Arrange
        VaultHealthResultsViewData viewModel =
            CreateViewModel();

        using var dialog =
            new VaultHealthResultsDialog(
                viewModel,
                _ => { });

        // Act
        RichTextBox detailsTextBox =
            Assert.IsType<RichTextBox>(
                Assert.Single(
                    dialog.Controls.Find(
                        "detailsTextBox",
                        searchAllChildren: true)));

        GroupBox detailsGroupBox =
            Assert.IsType<GroupBox>(
                Assert.Single(
                    dialog.Controls.Find(
                        "detailsGroupBox",
                        searchAllChildren: true)));

        Button checkAgainButton =
            Assert.IsType<Button>(
                Assert.Single(
                    dialog.Controls.Find(
                        "checkAgainButton",
                        searchAllChildren: true)));

        Button closeButton =
            Assert.IsType<Button>(
                Assert.Single(
                    dialog.Controls.Find(
                        "closeButton",
                        searchAllChildren: true)));

        // Assert
        Assert.Equal(viewModel.DetailsText, detailsTextBox.Text);

        Assert.Equal(
            UiMessages.VaultHealthResultsDetailsHeading,
            detailsGroupBox.Text);

        Assert.Equal(
            UiMessages.VaultHealthResultsCheckAgainButton,
            checkAgainButton.Text);

        Assert.Equal(
            DialogResult.Retry,
            checkAgainButton.DialogResult);

        Assert.Equal(
            UiMessages.VaultHealthResultsCloseButton,
            closeButton.Text);

        Assert.Equal(
            DialogResult.OK,
            closeButton.DialogResult);
    }

    /// <summary>
    /// Verifies the Copy action sends the already-mapped diagnostic summary
    /// through the injected clipboard boundary and leaves the results open.
    /// </summary>
    [Fact]
    public void CopyDiagnosticSummaryButton_WhenClicked_UsesInjectedClipboardBoundary()
    {
        // Arrange
        VaultHealthResultsViewData viewModel =
            CreateViewModel();

        string? copiedSummary = null;

        using var dialog =
            new VaultHealthResultsDialog(
                viewModel,
                summary => copiedSummary = summary);

        Button copyButton =
            Assert.IsType<Button>(
                Assert.Single(
                    dialog.Controls.Find(
                        "copyDiagnosticSummaryButton",
                        searchAllChildren: true)));

        Label copyStatusLabel =
            Assert.IsType<Label>(
                Assert.Single(
                    dialog.Controls.Find(
                        "copyStatusLabel",
                        searchAllChildren: true)));

        // Act
        dialog.Show();

        try
        {
            WindowsForms.Application.DoEvents();
            copyButton.PerformClick();
            WindowsForms.Application.DoEvents();

            // Assert
            Assert.Equal(
                viewModel.DiagnosticSummary,
                copiedSummary);

            Assert.Equal(
                UiMessages.VaultHealthResultsCopySucceededStatus,
                copyStatusLabel.Text);

            Assert.False(dialog.IsDisposed);
        }
        finally
        {
            if (!dialog.IsDisposed)
            {
                dialog.Close();
            }
        }
    }

    /// <summary>
    /// Verifies protected values in an expected source failure are excluded
    /// from the mapped details and the diagnostic summary copied by the user.
    /// </summary>
    [Fact]
    public async Task CopyDiagnosticSummaryButton_WhenSourceFailureContainsSensitiveSentinels_ExcludesThem()
    {
        // Arrange
        string[] sensitiveSentinels =
        [
            @"C:\DeskVault\PrivateVault\vault.db",
            "document-id-sentinel-7f42",
            "document-content-sentinel-91ac",
            "encryption-key-sentinel-5d31",
            "credential-sentinel-a821",
            "provider-output-sentinel-34be",
            "raw-exception-message-sentinel-72cd"
        ];

        string rawFailureMessage =
            string.Join(
                Environment.NewLine,
                sensitiveSentinels);

        var securitySession =
            new Mock<IApplicationSecuritySession>(MockBehavior.Strict);

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        var failingSource =
            new Mock<IVaultHealthCheckSource>(MockBehavior.Strict);

        failingSource
            .SetupGet(source => source.SourceId)
            .Returns(VaultHealthSourceId.MigrationLifecycle);

        failingSource
            .Setup(source => source.AssessAsync(
                It.IsAny<CancellationToken>()))
            .Returns((CancellationToken _) =>
                Task.FromException<VaultHealthSourceResult>(
                    new IOException(rawFailureMessage)));

        AssessVaultHealthHandler handler =
            MainFormDialogTests.CreateAssessVaultHealthHandler(
                securitySession.Object,
                [failingSource.Object]);

        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                TestContext.Current.CancellationToken);

        Assert.Equal(
            VaultHealthAssessmentCompleteness.Incomplete,
            assessment.Completeness);

        VaultHealthResultsViewData viewModel =
            VaultHealthPresentationMapper.Map(assessment);

        string? copiedSummary = null;

        using var dialog =
            new VaultHealthResultsDialog(
                viewModel,
                summary => copiedSummary = summary);

        Button copyButton =
            Assert.IsType<Button>(
                Assert.Single(
                    dialog.Controls.Find(
                        "copyDiagnosticSummaryButton",
                        searchAllChildren: true)));

        // Act
        dialog.Show();

        try
        {
            WindowsForms.Application.DoEvents();
            copyButton.PerformClick();
            WindowsForms.Application.DoEvents();

            // Assert
            Assert.Equal(
                viewModel.DiagnosticSummary,
                copiedSummary);

            Assert.NotNull(copiedSummary);

            Assert.Contains(
                UiMessages.VaultHealthCompletenessIncompleteDescription,
                copiedSummary!);

            foreach (string sentinel in sensitiveSentinels)
            {
                Assert.DoesNotContain(
                    sentinel,
                    viewModel.DetailsText);

                Assert.DoesNotContain(
                    sentinel,
                    viewModel.DiagnosticSummary);

                Assert.DoesNotContain(
                    sentinel,
                    copiedSummary!);
            }

            Assert.False(dialog.IsDisposed);
        }
        finally
        {
            if (!dialog.IsDisposed)
            {
                dialog.Close();
            }
        }
    }
    /// <summary>
    /// Creates a safe view model from an empty controlled assessment.
    /// </summary>
    /// <returns>The mapped indeterminate assessment used by dialog tests.</returns>
    private static VaultHealthResultsViewData CreateViewModel()
    {
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(
                [],
                []);

        return VaultHealthPresentationMapper.Map(assessment);
    }
}
