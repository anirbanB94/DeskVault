using DeskVault.Application.Documents.Queries.ListDocuments;

namespace DeskVault.UI.Services.Interfaces;

/// <summary>
/// Defines session-bound workspace dialog interactions using Application-facing document read results.
/// </summary>
public interface IWorkspaceDialogService
{
    /// <summary>
    /// Displays the workspace details interaction.
    /// </summary>
    WorkspaceDetailsDialogResult? ShowWorkspaceDetails(
        string workspaceName,
        string? workspaceDescription,
        string title,
        long expectedSessionRevision = 0);

    /// <summary>
    /// Displays the available documents that may be added to a workspace.
    /// </summary>
    WorkspaceDocumentSelectionResult? ShowDocumentPicker(
        IReadOnlyList<ListDocumentResult> documents,
        IEnumerable<Guid> workspaceDocumentIds,
        long expectedSessionRevision = 0);

    /// <summary>
    /// Displays the workspace documents available for removal.
    /// </summary>
    WorkspaceDocumentSelectionResult? ShowDocumentRemoval(
        IReadOnlyList<ListDocumentResult> documents,
        long expectedSessionRevision = 0);
}

/// <summary>
/// Represents the accepted workspace details from a dialog.
/// </summary>
public sealed record WorkspaceDetailsDialogResult(
    string WorkspaceName,
    string? WorkspaceDescription);

/// <summary>
/// Represents document identifiers selected in a workspace dialog.
/// </summary>
public sealed record WorkspaceDocumentSelectionResult(
    IReadOnlyList<Guid> SelectedDocumentIds);
