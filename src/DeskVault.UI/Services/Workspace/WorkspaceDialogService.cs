using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.UI.Forms;
using DeskVault.UI.Services.Interfaces;

namespace DeskVault.UI.Services.Workspace;

/// <summary>
/// Coordinates workspace dialog construction and session-bound display.
/// </summary>
public sealed class WorkspaceDialogService :
    IWorkspaceDialogService
{
    /// <summary>
    /// Coordinates dialog display against the owning security session.
    /// </summary>
    private readonly ISessionBoundDialogCoordinator _dialogCoordinator;

    /// <summary>
    /// Initializes the workspace dialog service.
    /// </summary>
    public WorkspaceDialogService(
        ISessionBoundDialogCoordinator dialogCoordinator)
    {
        ArgumentNullException.ThrowIfNull(dialogCoordinator);

        _dialogCoordinator = dialogCoordinator;
    }

    /// <summary>
    /// Displays the workspace details interaction.
    /// </summary>
    public WorkspaceDetailsDialogResult? ShowWorkspaceDetails(
        string workspaceName,
        string? workspaceDescription,
        string title,
        long expectedSessionRevision = 0)
    {
        using WorkspaceDetailsDialog dialog =
            new(
                workspaceName,
                workspaceDescription)
            {
                Text = title
            };

        if (_dialogCoordinator.ShowDialog(
                dialog,
                expectedSessionRevision) != DialogResult.OK)
        {
            return null;
        }

        return new WorkspaceDetailsDialogResult(
            dialog.WorkspaceName,
            dialog.WorkspaceDescription);
    }

    /// <summary>
    /// Displays the available documents that may be added to a workspace.
    /// </summary>
    public WorkspaceDocumentSelectionResult? ShowDocumentPicker(
        IReadOnlyList<ListDocumentResult> documents,
        IEnumerable<Guid> workspaceDocumentIds,
        long expectedSessionRevision = 0)
    {
        ArgumentNullException.ThrowIfNull(documents);
        ArgumentNullException.ThrowIfNull(workspaceDocumentIds);

        using WorkspaceDocumentPickerDialog dialog =
            new(
                documents,
                workspaceDocumentIds);

        if (_dialogCoordinator.ShowDialog(
                dialog,
                expectedSessionRevision) != DialogResult.OK)
        {
            return null;
        }

        return new WorkspaceDocumentSelectionResult(
            dialog.SelectedDocumentIds);
    }

    /// <summary>
    /// Displays the workspace documents available for removal.
    /// </summary>
    public WorkspaceDocumentSelectionResult? ShowDocumentRemoval(
        IReadOnlyList<ListDocumentResult> documents,
        long expectedSessionRevision = 0)
    {
        ArgumentNullException.ThrowIfNull(documents);

        using WorkspaceDocumentRemovalDialog dialog =
            new(documents);

        if (_dialogCoordinator.ShowDialog(
                dialog,
                expectedSessionRevision) != DialogResult.OK)
        {
            return null;
        }

        return new WorkspaceDocumentSelectionResult(
            dialog.SelectedDocumentIds);
    }
}
