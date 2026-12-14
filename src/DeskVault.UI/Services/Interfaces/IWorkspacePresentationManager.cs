using DeskVault.Domain.Workspaces;
using DeskVault.UI.Services.Workspace;

namespace DeskVault.UI.Services.Interfaces;

/// <summary>
/// Manages the live workspace presentations owned by the current application session.
/// </summary>
public interface IWorkspacePresentationManager
{
    /// <summary>
    /// Gets a managed workspace presentation by its identifier.
    /// </summary>
    WorkspacePresentation? Get(Guid workspaceId);

    /// <summary>
    /// Finds a managed temporary presentation containing the requested document.
    /// </summary>
    WorkspacePresentation? FindTemporaryByDocument(Guid documentId);

    /// <summary>
    /// Gets an existing presentation or creates and registers a new presentation.
    /// </summary>
    WorkspacePresentation GetOrCreate(
        Guid workspaceId,
        WorkspaceType workspaceType,
        string? workspaceName,
        string? description,
        long expectedSessionRevision);

    /// <summary>
    /// Determines whether the specified workspace is managed by this manager.
    /// </summary>
    bool Contains(Guid workspaceId);

    /// <summary>
    /// Activates a managed workspace while its owning security session remains valid.
    /// </summary>
    bool Activate(Guid workspaceId);

    /// <summary>
    /// Closes and disposes a managed workspace presentation.
    /// </summary>
    bool Close(Guid workspaceId);

    /// <summary>
    /// Closes and disposes all managed workspace presentations.
    /// </summary>
    void CloseAll();

    /// <summary>
    /// Stops new workspace-presentation operations and awaits each managed
    /// workspace and its child document presenters reaching quiescence.
    /// </summary>
    /// <returns>A task that completes when every managed workspace is quiescent.</returns>
    Task QuiesceAsync();

    /// <summary>
    /// Reopens workspace and child-document operation admission after a
    /// restore attempt safely abandons quiescence.
    /// </summary>
    void ResumeAfterQuiescence();
}