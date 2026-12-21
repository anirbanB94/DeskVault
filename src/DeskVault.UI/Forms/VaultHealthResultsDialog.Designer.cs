#nullable enable

using DeskVault.UI.Resources;
using System.ComponentModel;
using System.Drawing;
using System.Windows.Forms;

namespace DeskVault.UI.Forms;

public partial class VaultHealthResultsDialog
{
    /// <summary>
    /// Holds designer-owned disposable components.
    /// </summary>
    private IContainer? components;

    /// <summary>
    /// Arranges the dialog content using the standard responsive WinForms layout controls.
    /// </summary>
    private TableLayoutPanel contentLayout = null!;

    /// <summary>
    /// Arranges the assessment heading and its short explanation.
    /// </summary>
    private FlowLayoutPanel headerPanel = null!;

    /// <summary>
    /// Displays the overall assessment heading.
    /// </summary>
    private Label headingLabel = null!;

    /// <summary>
    /// Displays the safe state description.
    /// </summary>
    private Label stateDescriptionLabel = null!;

    /// <summary>
    /// Arranges the separate completeness and recommendation rows.
    /// </summary>
    private TableLayoutPanel summaryLayout = null!;

    /// <summary>
    /// Labels the assessment-completeness value.
    /// </summary>
    private Label completenessCaptionLabel = null!;

    /// <summary>
    /// Displays assessment completeness independently from health state.
    /// </summary>
    private Label completenessLabel = null!;

    /// <summary>
    /// Labels the recommended-action value.
    /// </summary>
    private Label recommendedActionCaptionLabel = null!;

    /// <summary>
    /// Displays the aggregate recommended action.
    /// </summary>
    private Label recommendedActionLabel = null!;

    /// <summary>
    /// Groups supplementary assessment details.
    /// </summary>
    private GroupBox detailsGroupBox = null!;

    /// <summary>
    /// Displays findings and applicable supplementary lifecycle information.
    /// </summary>
    private RichTextBox detailsTextBox = null!;

    /// <summary>
    /// Arranges the copy status and the dialog action buttons.
    /// </summary>
    private TableLayoutPanel footerLayout = null!;

    /// <summary>
    /// Displays the safe result of the diagnostic-summary copy action.
    /// </summary>
    private Label copyStatusLabel = null!;

    /// <summary>
    /// Arranges the dialog action buttons from right to left.
    /// </summary>
    private FlowLayoutPanel actionButtonPanel = null!;

    /// <summary>
    /// Copies the controlled assessment summary.
    /// </summary>
    private Button copyDiagnosticSummaryButton = null!;

    /// <summary>
    /// Closes the current results dialog and requests a new assessment.
    /// </summary>
    private Button checkAgainButton = null!;

    /// <summary>
    /// Closes the current results dialog without starting another assessment.
    /// </summary>
    private Button closeButton = null!;

    /// <summary>
    /// Releases designer-owned disposable resources.
    /// </summary>
    /// <param name="disposing">
    /// <see langword="true"/> when managed resources should be disposed.
    /// </param>
    protected override void Dispose(bool disposing)
    {
        if (disposing)
        {
            components?.Dispose();
        }

        base.Dispose(disposing);
    }

    /// <summary>
    /// Creates the results layout using the same table and flow layout
    /// conventions as the other DeskVault modal dialogs.
    /// </summary>
    private void InitializeComponent()
    {
        components = new Container();

        contentLayout = new TableLayoutPanel();
        headerPanel = new FlowLayoutPanel();
        headingLabel = new Label();
        stateDescriptionLabel = new Label();

        summaryLayout = new TableLayoutPanel();
        completenessCaptionLabel = new Label();
        completenessLabel = new Label();
        recommendedActionCaptionLabel = new Label();
        recommendedActionLabel = new Label();

        detailsGroupBox = new GroupBox();
        detailsTextBox = new RichTextBox();

        footerLayout = new TableLayoutPanel();
        copyStatusLabel = new Label();
        actionButtonPanel = new FlowLayoutPanel();

        copyDiagnosticSummaryButton = new Button();
        checkAgainButton = new Button();
        closeButton = new Button();

        SuspendLayout();
        contentLayout.SuspendLayout();
        headerPanel.SuspendLayout();
        summaryLayout.SuspendLayout();
        detailsGroupBox.SuspendLayout();
        footerLayout.SuspendLayout();
        actionButtonPanel.SuspendLayout();

        // Overall content layout.
        contentLayout.AutoSize = false;
        contentLayout.ColumnCount = 1;
        contentLayout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        contentLayout.Dock = DockStyle.Fill;
        contentLayout.Margin = Padding.Empty;
        contentLayout.Name = "contentLayout";
        contentLayout.Padding = new Padding(18);
        contentLayout.RowCount = 4;
        contentLayout.RowStyles.Add(
            new RowStyle(SizeType.AutoSize));
        contentLayout.RowStyles.Add(
            new RowStyle(SizeType.AutoSize));
        contentLayout.RowStyles.Add(
            new RowStyle(SizeType.Percent, 100F));
        contentLayout.RowStyles.Add(
            new RowStyle(SizeType.AutoSize));
        contentLayout.TabIndex = 0;

        // Assessment heading and concise explanation.
        headerPanel.AutoSize = true;
        headerPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        headerPanel.Dock = DockStyle.Fill;
        headerPanel.FlowDirection = FlowDirection.TopDown;
        headerPanel.Margin = new Padding(0, 0, 0, 8);
        headerPanel.Name = "headerPanel";
        headerPanel.WrapContents = false;
        headerPanel.TabIndex = 0;

        headingLabel.AutoSize = true;
        headingLabel.Font = new Font(
            "Segoe UI",
            15F,
            FontStyle.Bold,
            GraphicsUnit.Point);
        headingLabel.Margin = new Padding(0, 0, 0, 4);
        headingLabel.Name = "headingLabel";
        headingLabel.TabIndex = 0;
        headingLabel.Text = UiMessages.VaultHealthResultsTitle;

        stateDescriptionLabel.AutoSize = true;
        stateDescriptionLabel.Margin = new Padding(0, 0, 0, 4);
        stateDescriptionLabel.MaximumSize = new Size(660, 0);
        stateDescriptionLabel.Name = "stateDescriptionLabel";
        stateDescriptionLabel.TabIndex = 1;

        headerPanel.Controls.Add(headingLabel);
        headerPanel.Controls.Add(stateDescriptionLabel);

        // Completeness and recommendation are separate summary rows.
        summaryLayout.AutoSize = true;
        summaryLayout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        summaryLayout.ColumnCount = 2;
        summaryLayout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Absolute, 170F));
        summaryLayout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        summaryLayout.Dock = DockStyle.Top;
        summaryLayout.Margin = new Padding(0, 4, 0, 12);
        summaryLayout.Name = "summaryLayout";
        summaryLayout.RowCount = 2;
        summaryLayout.RowStyles.Add(
            new RowStyle(SizeType.AutoSize));
        summaryLayout.RowStyles.Add(
            new RowStyle(SizeType.AutoSize));
        summaryLayout.TabIndex = 1;

        completenessCaptionLabel.AutoSize = true;
        completenessCaptionLabel.Margin = new Padding(0, 5, 12, 5);
        completenessCaptionLabel.Name = "completenessCaptionLabel";
        completenessCaptionLabel.TabIndex = 0;
        completenessCaptionLabel.Text =
            UiMessages.VaultHealthResultsCompletenessLabel;

        completenessLabel.AutoSize = true;
        completenessLabel.Margin = new Padding(0, 5, 0, 5);
        completenessLabel.MaximumSize = new Size(470, 0);
        completenessLabel.Name = "completenessLabel";
        completenessLabel.TabIndex = 1;

        recommendedActionCaptionLabel.AutoSize = true;
        recommendedActionCaptionLabel.Margin = new Padding(0, 5, 12, 5);
        recommendedActionCaptionLabel.Name = "recommendedActionCaptionLabel";
        recommendedActionCaptionLabel.TabIndex = 2;
        recommendedActionCaptionLabel.Text =
            UiMessages.VaultHealthResultsRecommendedActionLabel;

        recommendedActionLabel.AutoSize = true;
        recommendedActionLabel.Margin = new Padding(0, 5, 0, 5);
        recommendedActionLabel.MaximumSize = new Size(470, 0);
        recommendedActionLabel.Name = "recommendedActionLabel";
        recommendedActionLabel.TabIndex = 3;

        summaryLayout.Controls.Add(completenessCaptionLabel, 0, 0);
        summaryLayout.Controls.Add(completenessLabel, 1, 0);
        summaryLayout.Controls.Add(recommendedActionCaptionLabel, 0, 1);
        summaryLayout.Controls.Add(recommendedActionLabel, 1, 1);

        // Supplementary details are presented in a labelled, bounded area.
        detailsGroupBox.Dock = DockStyle.Fill;
        detailsGroupBox.Margin = new Padding(0, 4, 0, 12);
        detailsGroupBox.Name = "detailsGroupBox";
        detailsGroupBox.Padding = new Padding(10);
        detailsGroupBox.TabIndex = 2;
        detailsGroupBox.TabStop = false;
        detailsGroupBox.Text = UiMessages.VaultHealthResultsDetailsHeading;

        detailsTextBox.BackColor = SystemColors.Window;
        detailsTextBox.BorderStyle = BorderStyle.FixedSingle;
        detailsTextBox.DetectUrls = false;
        detailsTextBox.Dock = DockStyle.Fill;
        detailsTextBox.HideSelection = false;
        detailsTextBox.Multiline = true;
        detailsTextBox.Name = "detailsTextBox";
        detailsTextBox.ReadOnly = true;
        detailsTextBox.ScrollBars = RichTextBoxScrollBars.Vertical;
        detailsTextBox.TabIndex = 0;
        detailsTextBox.Text = string.Empty;
        detailsTextBox.WordWrap = true;

        detailsGroupBox.Controls.Add(detailsTextBox);

        // Copy status and actions use the same right-aligned button layout
        // as the other DeskVault modal dialogs.
        footerLayout.AutoSize = true;
        footerLayout.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        footerLayout.ColumnCount = 2;
        footerLayout.ColumnStyles.Add(
            new ColumnStyle(SizeType.Percent, 100F));
        footerLayout.ColumnStyles.Add(
            new ColumnStyle(SizeType.AutoSize));
        footerLayout.Dock = DockStyle.Fill;
        footerLayout.Margin = new Padding(0);
        footerLayout.Name = "footerLayout";
        footerLayout.RowCount = 1;
        footerLayout.RowStyles.Add(
            new RowStyle(SizeType.AutoSize));
        footerLayout.TabIndex = 3;

        copyStatusLabel.AutoSize = true;
        copyStatusLabel.Margin = new Padding(0, 8, 10, 0);
        copyStatusLabel.MaximumSize = new Size(230, 0);
        copyStatusLabel.Name = "copyStatusLabel";
        copyStatusLabel.TabIndex = 0;
        copyStatusLabel.Text = string.Empty;
        copyStatusLabel.TextAlign = ContentAlignment.MiddleLeft;

        actionButtonPanel.AutoSize = true;
        actionButtonPanel.AutoSizeMode = AutoSizeMode.GrowAndShrink;
        actionButtonPanel.Dock = DockStyle.Fill;
        actionButtonPanel.FlowDirection = FlowDirection.RightToLeft;
        actionButtonPanel.Margin = Padding.Empty;
        actionButtonPanel.Name = "actionButtonPanel";
        actionButtonPanel.WrapContents = false;
        actionButtonPanel.TabIndex = 1;

        closeButton.DialogResult = DialogResult.OK;
        closeButton.AutoSize = true;
        closeButton.MinimumSize = new Size(88, 32);
        closeButton.Margin = new Padding(6, 0, 0, 0);
        closeButton.Name = "closeButton";
        closeButton.TabIndex = 0;
        closeButton.Text = UiMessages.VaultHealthResultsCloseButton;
        closeButton.UseVisualStyleBackColor = true;

        checkAgainButton.DialogResult = DialogResult.Retry;
        checkAgainButton.AutoSize = true;
        checkAgainButton.MinimumSize = new Size(100, 32);
        checkAgainButton.Margin = new Padding(6, 0, 0, 0);
        checkAgainButton.Name = "checkAgainButton";
        checkAgainButton.TabIndex = 1;
        checkAgainButton.Text = UiMessages.VaultHealthResultsCheckAgainButton;
        checkAgainButton.UseVisualStyleBackColor = true;

        copyDiagnosticSummaryButton.AutoSize = true;
        copyDiagnosticSummaryButton.MinimumSize = new Size(112, 32);
        copyDiagnosticSummaryButton.Margin = new Padding(6, 0, 0, 0);
        copyDiagnosticSummaryButton.Name = "copyDiagnosticSummaryButton";
        copyDiagnosticSummaryButton.TabIndex = 2;
        copyDiagnosticSummaryButton.Text =
            UiMessages.VaultHealthResultsCopyDiagnosticSummaryButton;
        copyDiagnosticSummaryButton.UseVisualStyleBackColor = true;

        // Right-to-left flow places Close at the far right.
        actionButtonPanel.Controls.Add(closeButton);
        actionButtonPanel.Controls.Add(checkAgainButton);
        actionButtonPanel.Controls.Add(copyDiagnosticSummaryButton);

        footerLayout.Controls.Add(copyStatusLabel, 0, 0);
        footerLayout.Controls.Add(actionButtonPanel, 1, 0);

        contentLayout.Controls.Add(headerPanel, 0, 0);
        contentLayout.Controls.Add(summaryLayout, 0, 1);
        contentLayout.Controls.Add(detailsGroupBox, 0, 2);
        contentLayout.Controls.Add(footerLayout, 0, 3);

        AcceptButton = closeButton;
        CancelButton = closeButton;
        AutoScaleDimensions = new SizeF(7F, 15F);
        AutoScaleMode = AutoScaleMode.Font;
        ClientSize = new Size(720, 470);
        Controls.Add(contentLayout);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        Name = "VaultHealthResultsDialog";
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = UiMessages.VaultHealthResultsTitle;

        actionButtonPanel.ResumeLayout(false);
        actionButtonPanel.PerformLayout();
        footerLayout.ResumeLayout(false);
        footerLayout.PerformLayout();
        detailsGroupBox.ResumeLayout(false);
        summaryLayout.ResumeLayout(false);
        summaryLayout.PerformLayout();
        headerPanel.ResumeLayout(false);
        headerPanel.PerformLayout();
        contentLayout.ResumeLayout(false);
        contentLayout.PerformLayout();
        ResumeLayout(false);
    }
}
