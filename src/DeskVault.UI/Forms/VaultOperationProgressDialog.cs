using System.Globalization;
using DeskVault.UI.Resources;

namespace DeskVault.UI.Forms;

/// <summary>
/// Displays the current stage of a vault backup or restore operation
/// in a modal, indeterminate-progress dialog.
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
    /// Initializes the modal vault-operation progress dialog.
    /// </summary>
    /// <param name="windowTitle">The dialog window title.</param>
    /// <param name="heading">The prominent operation heading.</param>
    /// <param name="description">The operation description.</param>
    /// <param name="initialStage">The initial stage description.</param>
    public VaultOperationProgressDialog(
        string windowTitle,
        string heading,
        string description,
        string initialStage)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(windowTitle);
        ArgumentException.ThrowIfNullOrWhiteSpace(heading);
        ArgumentException.ThrowIfNullOrWhiteSpace(description);
        ArgumentException.ThrowIfNullOrWhiteSpace(initialStage);

        InitializeComponent();

        Text = windowTitle;
        headingLabel.Text = heading;
        descriptionLabel.Text = description;
        stageLabel.Text = initialStage;

        AccessibleName = windowTitle;
        AccessibleDescription = description;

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
