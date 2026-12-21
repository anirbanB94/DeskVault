using DeskVault.UI.Resources;
using DeskVault.UI.Views;
using System.Globalization;

namespace DeskVault.UI.Forms;

/// <summary>
/// Displays the current stage of an admitted vault operation in a modal progress dialog.
/// </summary>
/// <remarks>
/// The dialog does not own the underlying operation or its cancellation
/// source. Cancellation requests are forwarded to the presenter, which
/// determines whether the current Application stage permits cancellation.
/// </remarks>
public partial class VaultOperationProgressDialog : Form
{
    private bool _canCancel;
    private bool _cancellationRequested;
    private bool _operationCompleted;

    /// <summary>
    /// Identifies the progress presentation mode selected by the owning view.
    /// </summary>
    private readonly VaultOperationProgressPresentationMode _presentationMode;

    /// <summary>
    /// Retains the currently executing health-check row so it can be marked
    /// finished when the next actual stage begins.
    /// </summary>
    private ListViewItem? _currentHealthCheckItem;

    /// <summary>
    /// Initializes the modal vault-operation progress dialog.
    /// </summary>
    /// <param name="windowTitle">The dialog window title.</param>
    /// <param name="heading">The prominent operation heading.</param>
    /// <param name="description">The operation description.</param>
    /// <param name="initialStage">The initial stage description.</param>
    /// <param name="presentationMode">The presentation layout used by this operation.</param>
    public VaultOperationProgressDialog(
        string windowTitle,
        string heading,
        string description,
        string initialStage,
        VaultOperationProgressPresentationMode presentationMode =
            VaultOperationProgressPresentationMode.StandardVaultOperation)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowTitle);
        ArgumentException.ThrowIfNullOrWhiteSpace(heading);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentException.ThrowIfNullOrWhiteSpace(initialStage);

        if (presentationMode != VaultOperationProgressPresentationMode.StandardVaultOperation &&
            presentationMode != VaultOperationProgressPresentationMode.HealthAssessment)
        {
            throw new ArgumentOutOfRangeException(
                nameof(presentationMode),
                presentationMode,
                "The progress presentation mode is not supported.");
        }

        _presentationMode = presentationMode;

        InitializeComponent();

        Text = windowTitle;
        headingLabel.Text = heading;
        descriptionLabel.Text = description;
        stageLabel.Text = initialStage;

        AccessibleName = windowTitle;
        AccessibleDescription = description;

        if (_presentationMode == VaultOperationProgressPresentationMode.HealthAssessment)
        {
            ConfigureHealthAssessmentLayout();
        }

        cancelButton.Click += OnCancelButtonClick;
    }

    /// <summary>
    /// Occurs when the user requests cancellation at an enabled safe boundary.
    /// </summary>
    public event EventHandler? CancelRequested;

    /// <summary>
    /// Updates the operation stage displayed by the dialog.
    /// </summary>
    /// <param name="message">The safe stage description.</param>
    public void UpdateStage(string message)
    {
        UpdateProgress(message, completedDocuments: null, totalDocuments: null);
    }

    /// <summary>
    /// Updates the stage and, when the operation supplies verified document counts,
    /// displays a determinate percentage based on completed artifacts.
    /// </summary>
    /// <param name="message">The safe stage description.</param>
    /// <param name="completedDocuments">The number of fully completed document artifacts, or null for an indeterminate stage.</param>
    /// <param name="totalDocuments">The total document artifacts, or null for an indeterminate stage.</param>
    public void UpdateProgress(
        string message,
        int? completedDocuments,
        int? totalDocuments)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(message);
        ThrowIfNotOnUiThread();

        if (_operationCompleted || IsDisposed || Disposing)
        {
            return;
        }

        if (completedDocuments.HasValue != totalDocuments.HasValue)
        {
            throw new ArgumentException(
                "Completed and total document counts must be supplied together.",
                nameof(totalDocuments));
        }

        stageLabel.Text = message;

        if (!completedDocuments.HasValue)
        {
            documentProgressLabel.Text = string.Empty;
            documentProgressLabel.Visible = false;
            operationProgressBar.Style = ProgressBarStyle.Marquee;
            operationProgressBar.MarqueeAnimationSpeed = 30;
            return;
        }

        int completed = completedDocuments.Value;
        int total = totalDocuments!.Value;

        if (completed < 0 || total < 0 || completed > total)
        {
            throw new ArgumentOutOfRangeException(
                nameof(completedDocuments),
                "Document progress must satisfy 0 <= completed <= total.");
        }

        operationProgressBar.Style = ProgressBarStyle.Continuous;
        operationProgressBar.MarqueeAnimationSpeed = 0;
        operationProgressBar.Minimum = 0;
        operationProgressBar.Value = 0;
        operationProgressBar.Maximum = Math.Max(total, 1);
        // An empty document inventory has no remaining artifact work, so its determinate phase is complete.
        operationProgressBar.Value = total == 0 ? 1 : completed;

        int percentage = total == 0
            ? 100
            : (int)Math.Round(
                completed * 100d / total,
                MidpointRounding.AwayFromZero);

        documentProgressLabel.Text = total == 0
            ? UiMessages.VaultOperationProgressNoDocuments
            : string.Format(
                CultureInfo.CurrentCulture,
                UiMessages.VaultOperationProgressDocumentCount,
                completed,
                total,
                percentage);

        documentProgressLabel.Visible = true;
    }

    /// <summary>
    /// Updates the health-assessment checklist and current stage without
    /// changing the standard backup/restore progress presentation.
    /// </summary>
    /// <param name="currentStageMessage">The safe description of the active stage.</param>
    /// <param name="checkName">
    /// The safe name of the check that has started, or null for finalization.
    /// </param>
    /// <param name="isFinalizing">
    /// True when all reported checks have finished and aggregation is running.
    /// </param>
    /// <remarks>
    /// A row marked Executed means its source invocation returned.
    /// It does not mean the check passed; the results dialog shows the actual outcome.
    /// </remarks>
    public void UpdateHealthAssessmentProgress(
        string currentStageMessage,
        string? checkName,
        bool isFinalizing)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(currentStageMessage);
        ThrowIfNotOnUiThread();

        if (_presentationMode != VaultOperationProgressPresentationMode.HealthAssessment)
        {
            throw new InvalidOperationException(
                "Health-assessment progress requires the health-assessment presentation mode.");
        }

        if (_operationCompleted || IsDisposed || Disposing)
        {
            return;
        }

        if (isFinalizing)
        {
            if (checkName is not null)
            {
                throw new ArgumentException(
                    "Finalization must not be represented as a health-check row.",
                    nameof(checkName));
            }
        }
        else
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(checkName);
        }

        stageLabel.Text = currentStageMessage;

        // Health assessment reports no document totals; its progress remains indeterminate.
        documentProgressLabel.Text = string.Empty;
        documentProgressLabel.Visible = false;
        operationProgressBar.Style = ProgressBarStyle.Marquee;
        operationProgressBar.MarqueeAnimationSpeed = 30;

        if (isFinalizing)
        {
            MarkCurrentHealthCheckFinished();
            SetCancellationEnabled(false);
            return;
        }

        ListViewItem? nextItem = null;

        foreach (ListViewItem candidate in healthCheckListView.Items)
        {
            if (string.Equals(
                candidate.Text,
                checkName,
                StringComparison.Ordinal))
            {
                nextItem = candidate;
                break;
            }
        }

        if (nextItem is null)
        {
            nextItem = CreateHealthCheckListItem(checkName!);
            healthCheckListView.Items.Add(nextItem);
        }

        if (ReferenceEquals(nextItem, _currentHealthCheckItem))
        {
            return;
        }

        if (!string.Equals(
            nextItem.SubItems[1].Text,
            UiMessages.VaultHealthProgressCheckNotStarted,
            StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                "A health check cannot be started more than once.");
        }

        MarkCurrentHealthCheckFinished();

        nextItem.SubItems[1].Text =
            UiMessages.VaultHealthProgressCheckInProgress;

        nextItem.EnsureVisible();
        _currentHealthCheckItem = nextItem;
    }

    /// <summary>
    /// Configures the expanded layout used only by a health assessment.
    /// The original standard-operation coordinates and size remain unchanged.
    /// </summary>
    private void ConfigureHealthAssessmentLayout()
    {
        _currentHealthCheckItem = null;

        ClientSize = new Size(900, 700);

        healthCheckHeadingLabel.Visible = true;
        healthCheckListView.Visible = true;
        healthCheckListView.Items.Clear();

        // Measure the complete description at the actual available width.
        // This avoids clipping when Windows font or display scaling changes.
        const int contentLeft = 42;
        const int contentWidth = 816;

        descriptionLabel.AutoSize = false;
        descriptionLabel.Location = new Point(contentLeft, 92);

        Size descriptionTextSize = TextRenderer.MeasureText(
            descriptionLabel.Text,
            descriptionLabel.Font,
            new Size(contentWidth, 1000),
            TextFormatFlags.WordBreak | TextFormatFlags.TextBoxControl);

        descriptionLabel.Size = new Size(
            contentWidth,
            Math.Max(
                descriptionLabel.Font.Height,
                descriptionTextSize.Height + 6));

        healthCheckHeadingLabel.Location =
            new Point(contentLeft, descriptionLabel.Bottom + 12);

        healthCheckHeadingLabel.Size =
            new Size(contentWidth, 32);

        healthCheckListView.Location =
            new Point(contentLeft, healthCheckHeadingLabel.Bottom + 8);

        healthCheckListView.Size =
            new Size(contentWidth, 232);

        stageLabel.Location =
            new Point(contentLeft, healthCheckListView.Bottom + 12);

        stageLabel.Size =
            new Size(contentWidth, 38);

        documentProgressLabel.Visible = false;

        operationProgressBar.Location =
            new Point(contentLeft, stageLabel.Bottom + 12);

        operationProgressBar.Size =
            new Size(contentWidth, 28);
    }

    /// <summary>
    /// Creates one health-check row when its source begins execution.
    /// </summary>
    /// <param name="checkName">The approved name of the health check whose execution has begun.</param>
    /// <returns>A checklist row initially marked Not started.</returns>
    private static ListViewItem CreateHealthCheckListItem(string checkName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkName);

        if (checkName != UiMessages.VaultHealthSourceDatabaseIntegrity &&
            checkName != UiMessages.VaultHealthSourceDocumentArtifactReconciliation &&
            checkName != UiMessages.VaultHealthSourceMigrationLifecycle &&
            checkName != UiMessages.VaultHealthSourceRestoreLifecycle)
        {
            throw new ArgumentException(
                "The health-check name is not supported.",
                nameof(checkName));
        }

        var item = new ListViewItem(checkName);
        item.SubItems.Add(UiMessages.VaultHealthProgressCheckNotStarted);

        return item;
    }

    /// <summary>
    /// Marks the previously executing health check as finished and clears
    /// the active-row reference.
    /// </summary>
    private void MarkCurrentHealthCheckFinished()
    {
        if (_currentHealthCheckItem is null)
        {
            return;
        }

        _currentHealthCheckItem.SubItems[1].Text =
            UiMessages.VaultHealthProgressCheckFinished;

        _currentHealthCheckItem = null;
    }

    /// <summary>
    /// Enables or disables cancellation according to the Application
    /// progress contract.
    /// </summary>
    /// <param name="canCancel">
    /// Whether the current operation stage permits cancellation.
    /// </param>
    public void SetCancellationEnabled(bool canCancel)
    {
        ThrowIfNotOnUiThread();

        if (_operationCompleted || IsDisposed || Disposing)
        {
            return;
        }

        _canCancel = canCancel;

        cancelButton.Enabled =
            _canCancel &&
            !_cancellationRequested &&
            !_operationCompleted &&
            !IsDisposed &&
            !Disposing;
    }

    /// <summary>
    /// Marks the operation as terminal and closes the modal dialog.
    /// </summary>
    public void Complete()
    {
        ThrowIfNotOnUiThread();

        if (_operationCompleted || IsDisposed || Disposing)
        {
            return;
        }

        _operationCompleted = true;
        _canCancel = false;
        cancelButton.Enabled = false;

        if (Visible)
        {
            DialogResult = DialogResult.OK;
        }
    }

    /// <summary>
    /// Handles the explicit cancellation action.
    /// </summary>
    /// <param name="sender">The button that raised the event.</param>
    /// <param name="e">The event data.</param>
    private void OnCancelButtonClick(
        object? sender,
        EventArgs e)
    {
        RequestCancellation();
    }

    /// <summary>
    /// Raises one cancellation request when the Application contract
    /// currently permits cancellation.
    /// </summary>
    private void RequestCancellation()
    {
        if (_operationCompleted ||
            _cancellationRequested ||
            !_canCancel ||
            !cancelButton.Enabled)
        {
            return;
        }

        // Disable the action before raising the event so repeated clicks cannot issue duplicate requests.
        _cancellationRequested = true;
        cancelButton.Enabled = false;

        CancelRequested?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>
    /// Prevents the user from dismissing an active operation through
    /// the window close action.
    /// </summary>
    /// <param name="e">The form-closing event data.</param>
    protected override void OnFormClosing(
        FormClosingEventArgs e)
    {
        // A user close request follows the same guarded cancellation path; the dialog stays open until completion.
        if (!_operationCompleted &&
            e.CloseReason == CloseReason.UserClosing &&
            DialogResult == DialogResult.None)
        {
            e.Cancel = true;
            RequestCancellation();
            return;
        }

        base.OnFormClosing(e);
    }

    /// <summary>
    /// Ensures all state changes are made on the dialog's owning UI thread.
    /// </summary>
    private void ThrowIfNotOnUiThread()
    {
        if (IsHandleCreated && InvokeRequired)
        {
            throw new InvalidOperationException(
                "Vault-operation progress dialog updates must be dispatched to its owning UI thread.");
        }
    }
}
