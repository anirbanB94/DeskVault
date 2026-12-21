using DeskVault.UI.Resources;

namespace DeskVault.UI.Forms;

partial class VaultOperationProgressDialog
{
    /// <summary>
    /// Required designer variable.
    /// </summary>
    private System.ComponentModel.IContainer components = null;

    private Label headingLabel;
    private Label descriptionLabel;
    private Label stageLabel;
    private Label documentProgressLabel;
    private Label healthCheckHeadingLabel;
    private ListView healthCheckListView;
    private ColumnHeader healthCheckNameColumnHeader;
    private ColumnHeader healthCheckStatusColumnHeader;
    private ProgressBar operationProgressBar;
    private Panel footerPanel;
    private Button cancelButton;

    /// <summary>
    /// Releases resources used by the dialog.
    /// </summary>
    /// <param name="disposing">
    /// <see langword="true"/> when managed resources should be disposed.
    /// </param>
    protected override void Dispose(bool disposing)
    {
        if (disposing && components != null)
        {
            components.Dispose();
        }

        base.Dispose(disposing);
    }

    #region Windows Form Designer generated code

    /// <summary>
    /// Required method for designer support.
    /// </summary>
    private void InitializeComponent()
    {
        headingLabel = new Label();
        descriptionLabel = new Label();
        stageLabel = new Label();
        documentProgressLabel = new Label();
        healthCheckHeadingLabel = new Label();
        healthCheckListView = new ListView();
        healthCheckNameColumnHeader = new ColumnHeader();
        healthCheckStatusColumnHeader = new ColumnHeader();
        operationProgressBar = new ProgressBar();
        footerPanel = new Panel();
        cancelButton = new Button();

        footerPanel.SuspendLayout();
        SuspendLayout();

        //
        // headingLabel
        //
        headingLabel.AutoEllipsis = false;
        headingLabel.AutoSize = false;
        headingLabel.Font = new Font("Segoe UI", 15F, FontStyle.Bold);
        headingLabel.Location = new Point(42, 28);
        headingLabel.Margin = new Padding(6, 0, 6, 0);
        headingLabel.Name = "headingLabel";
        headingLabel.Size = new Size(816, 52);
        headingLabel.TabIndex = 0;
        headingLabel.TextAlign = ContentAlignment.MiddleLeft;
        headingLabel.UseMnemonic = false;

        //
        // descriptionLabel
        //
        descriptionLabel.AutoEllipsis = false;
        descriptionLabel.AutoSize = false;
        descriptionLabel.Location = new Point(42, 92);
        descriptionLabel.Margin = new Padding(6, 0, 6, 0);
        descriptionLabel.Name = "descriptionLabel";
        descriptionLabel.Size = new Size(816, 78);
        descriptionLabel.TabIndex = 1;
        descriptionLabel.TextAlign = ContentAlignment.TopLeft;
        descriptionLabel.UseMnemonic = false;

        //
        // healthCheckHeadingLabel
        //
        healthCheckHeadingLabel.AutoSize = false;
        healthCheckHeadingLabel.Font = new Font("Segoe UI", 10F, FontStyle.Bold);
        healthCheckHeadingLabel.Location = new Point(42, 184);
        healthCheckHeadingLabel.Name = "healthCheckHeadingLabel";
        healthCheckHeadingLabel.Size = new Size(816, 24);
        healthCheckHeadingLabel.TabIndex = 6;
        healthCheckHeadingLabel.Text = UiMessages.VaultHealthProgressChecksHeading;
        healthCheckHeadingLabel.TextAlign = ContentAlignment.MiddleLeft;
        healthCheckHeadingLabel.Visible = false;

        //
        // healthCheckListView
        //
        healthCheckNameColumnHeader.Text = UiMessages.VaultHealthProgressCheckColumnHeading;
        healthCheckNameColumnHeader.Width = 580;
        healthCheckStatusColumnHeader.Text = UiMessages.VaultHealthProgressStatusColumnHeading;
        healthCheckStatusColumnHeader.Width = 200;

        healthCheckListView.BorderStyle = BorderStyle.FixedSingle;
        healthCheckListView.Columns.AddRange(
            new ColumnHeader[]
            {
                healthCheckNameColumnHeader,
                healthCheckStatusColumnHeader
            });
        healthCheckListView.FullRowSelect = false;
        healthCheckListView.HideSelection = false;
        healthCheckListView.Location = new Point(42, 212);
        healthCheckListView.MultiSelect = false;
        healthCheckListView.Name = "healthCheckListView";
        healthCheckListView.Size = new Size(816, 164);
        healthCheckListView.TabIndex = 7;
        healthCheckListView.UseCompatibleStateImageBehavior = false;
        healthCheckListView.View = View.Details;
        healthCheckListView.Visible = false;
        healthCheckListView.AccessibleName = UiMessages.VaultHealthProgressChecksHeading;
        //
        // stageLabel
        //
        stageLabel.AutoEllipsis = false;
        stageLabel.AutoSize = false;
        stageLabel.Location = new Point(42, 190);
        stageLabel.Margin = new Padding(6, 0, 6, 0);
        stageLabel.Name = "stageLabel";
        stageLabel.Size = new Size(816, 38);
        stageLabel.TabIndex = 2;
        stageLabel.TextAlign = ContentAlignment.MiddleLeft;
        stageLabel.UseMnemonic = false;

        //
        // documentProgressLabel
        //
        documentProgressLabel.AutoEllipsis = false;
        documentProgressLabel.AutoSize = false;
        documentProgressLabel.Location = new Point(42, 232);
        documentProgressLabel.Margin = new Padding(6, 0, 6, 0);
        documentProgressLabel.Name = "documentProgressLabel";
        documentProgressLabel.Size = new Size(816, 28);
        documentProgressLabel.TabIndex = 3;
        documentProgressLabel.TextAlign = ContentAlignment.MiddleRight;
        documentProgressLabel.UseMnemonic = false;
        documentProgressLabel.Visible = false;

        //
        // operationProgressBar
        //
        operationProgressBar.Location = new Point(42, 270);
        operationProgressBar.MarqueeAnimationSpeed = 30;
        operationProgressBar.Name = "operationProgressBar";
        operationProgressBar.Size = new Size(816, 28);
        operationProgressBar.Style = ProgressBarStyle.Marquee;
        operationProgressBar.TabIndex = 4;

        //
        // footerPanel
        //
        footerPanel.BackColor = SystemColors.Control;
        footerPanel.Controls.Add(cancelButton);
        footerPanel.Dock = DockStyle.Bottom;
        footerPanel.Location = new Point(0, 358);
        footerPanel.Name = "footerPanel";
        footerPanel.Size = new Size(900, 92);
        footerPanel.TabIndex = 5;

        //
        // cancelButton
        //
        cancelButton.Anchor = AnchorStyles.Top | AnchorStyles.Right;
        cancelButton.Enabled = false;
        cancelButton.Location = new Point(752, 24);
        cancelButton.Margin = new Padding(6);
        cancelButton.Name = "cancelButton";
        cancelButton.Size = new Size(100, 44);
        cancelButton.TabIndex = 0;
        cancelButton.Text = UiMessages.CancelButton;
        cancelButton.UseVisualStyleBackColor = true;

        //
        // VaultOperationProgressDialog
        //
        AutoScaleDimensions = new SizeF(13F, 32F);
        AutoScaleMode = AutoScaleMode.Font;
        BackColor = SystemColors.Window;
        ClientSize = new Size(900, 450);
        ControlBox = true;
        Controls.Add(operationProgressBar);
        Controls.Add(healthCheckListView);
        Controls.Add(healthCheckHeadingLabel);
        Controls.Add(documentProgressLabel);
        Controls.Add(stageLabel);
        Controls.Add(descriptionLabel);
        Controls.Add(headingLabel);
        Controls.Add(footerPanel);
        FormBorderStyle = FormBorderStyle.FixedDialog;
        MaximizeBox = false;
        MinimizeBox = false;
        Name = "VaultOperationProgressDialog";
        ShowInTaskbar = false;
        StartPosition = FormStartPosition.CenterParent;
        Text = "Vault Operation";
        footerPanel.ResumeLayout(false);
        ResumeLayout(false);
    }

    #endregion
}
