using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.UI.Resources;
using DeskVault.UI.Views;
using System.Runtime.InteropServices;

namespace DeskVault.UI.Forms;

/// <summary>
/// Displays the completed vault-health assessment and its non-mutating actions.
/// </summary>
/// <remarks>
/// The Form receives only an immutable safe presentation model. It does not
/// access Application handlers, repositories, Infrastructure services or
/// protected document content. The hosting MainForm supplies the clipboard
/// action so operating-system interaction remains inside the UI boundary.
/// </remarks>
public partial class VaultHealthResultsDialog : Form
{
    /// <summary>
    /// The safe assessment content displayed by the dialog.
    /// </summary>
    private readonly VaultHealthResultsViewData _viewModel;

    /// <summary>
    /// The UI-owned clipboard action supplied by MainForm.
    /// </summary>
    private readonly Action<string> _copyDiagnosticSummary;

    /// <summary>
    /// Initializes the results dialog with safe content and a UI-owned
    /// diagnostic-summary copy operation.
    /// </summary>
    /// <param name="viewModel">The immutable presentation model.</param>
    /// <param name="copyDiagnosticSummary">The UI clipboard action.</param>
    /// <exception cref="ArgumentNullException">Thrown when a dependency is null.</exception>
    public VaultHealthResultsDialog(
        VaultHealthResultsViewData viewModel,
        Action<string> copyDiagnosticSummary)
    {
        ArgumentNullException.ThrowIfNull(viewModel);
        ArgumentNullException.ThrowIfNull(copyDiagnosticSummary);

        InitializeComponent();

        _viewModel = viewModel;
        _copyDiagnosticSummary = copyDiagnosticSummary;

        Text = UiMessages.VaultHealthResultsTitle;
        AccessibleName = UiMessages.VaultHealthResultsTitle;
        AccessibleDescription =
            $"{viewModel.StateDescription} {viewModel.CompletenessDescription}";

        headingLabel.Text = viewModel.StateHeading;
        headingLabel.ForeColor = GetStateColor(viewModel.State);

        stateDescriptionLabel.Text = viewModel.StateDescription;

        completenessCaptionLabel.Text =
            UiMessages.VaultHealthResultsCompletenessLabel;

        completenessLabel.Text = viewModel.CompletenessDescription;
        completenessLabel.ForeColor =
            GetCompletenessColor(viewModel.Completeness);

        recommendedActionCaptionLabel.Text =
            UiMessages.VaultHealthResultsRecommendedActionLabel;

        recommendedActionLabel.Text =
            viewModel.RecommendedActionDescription;

        detailsGroupBox.Text =
            UiMessages.VaultHealthResultsDetailsHeading;

        detailsTextBox.AccessibleName =
            UiMessages.VaultHealthResultsDetailsHeading;

        detailsTextBox.Text = viewModel.DetailsText;

        copyDiagnosticSummaryButton.Click +=
            OnCopyDiagnosticSummaryButtonClick;
    }

    /// <summary>
    /// Gets the semantic color used for the aggregate health state.
    /// </summary>
    /// <param name="state">The controlled aggregate health state.</param>
    /// <returns>A restrained status color.</returns>
    private static Color GetStateColor(VaultHealthState state)
    {
        return state switch
        {
            VaultHealthState.Healthy => Color.ForestGreen,
            VaultHealthState.Warning => Color.DarkGoldenrod,
            VaultHealthState.Unsafe => Color.Firebrick,
            VaultHealthState.Indeterminate => SystemColors.ControlText,
            _ => SystemColors.ControlText
        };
    }

    /// <summary>
    /// Gets the semantic color used for the independent completeness result.
    /// </summary>
    /// <param name="completeness">The controlled assessment-completeness value.</param>
    /// <returns>A restrained completeness color.</returns>
    private static Color GetCompletenessColor(
        VaultHealthAssessmentCompleteness completeness)
    {
        return completeness switch
        {
            VaultHealthAssessmentCompleteness.Complete => Color.ForestGreen,
            VaultHealthAssessmentCompleteness.Incomplete => Color.DarkGoldenrod,
            _ => SystemColors.ControlText
        };
    }

    /// <summary>
    /// Handles the explicit request to copy the controlled diagnostic summary.
    /// Clipboard failures produce a safe status message and do not close the results.
    /// </summary>
    /// <param name="sender">The copy button that raised the event.</param>
    /// <param name="e">The button event data.</param>
    private void OnCopyDiagnosticSummaryButtonClick(
        object? sender,
        EventArgs e)
    {
        try
        {
            _copyDiagnosticSummary(_viewModel.DiagnosticSummary);
            copyStatusLabel.Text =
                UiMessages.VaultHealthResultsCopySucceededStatus;
        }
        catch (Exception exception) when (
            exception is ExternalException or
            InvalidOperationException or
            ThreadStateException)
        {
            // The callback logs only safe failure metadata; the Form displays no exception text.
            copyStatusLabel.Text =
                UiMessages.VaultHealthResultsCopyFailedStatus;
        }
    }
}
