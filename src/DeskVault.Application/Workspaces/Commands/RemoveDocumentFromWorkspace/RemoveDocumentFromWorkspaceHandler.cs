using DeskVault.Application.Interfaces;
using DeskVault.Domain.Workspaces;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;

namespace DeskVault.Application.Workspaces.Commands.RemoveDocumentFromWorkspace;

/// <summary>
/// Handles removing documents from active temporary and persistent workspaces.
/// </summary>
public sealed class RemoveDocumentFromWorkspaceHandler
{
    /// <summary>
    /// Persists workspace membership changes using revision-checked updates.
    /// </summary>
    private readonly IWorkspaceRepository _workspaceRepository;

    /// <summary>
    /// Provides access to active workspace snapshots and their persisted replacements.
    /// </summary>
    private readonly IActiveWorkspaceRegistry _activeWorkspaceRegistry;

    /// <summary>
    /// Records workspace document-removal diagnostics.
    /// </summary>
    private readonly ILogger<RemoveDocumentFromWorkspaceHandler> _logger;

    /// <summary>
    /// Initializes the handler with its repository, registry, and logger.
    /// </summary>
    /// <param name="workspaceRepository">
    /// The repository used to persist workspace changes.
    /// </param>
    /// <param name="activeWorkspaceRegistry">
    /// The registry containing active workspace snapshots.
    /// </param>
    /// <param name="logger">
    /// The logger used for operation diagnostics.
    /// </param>
    public RemoveDocumentFromWorkspaceHandler(
        IWorkspaceRepository workspaceRepository,
        IActiveWorkspaceRegistry activeWorkspaceRegistry,
        ILogger<RemoveDocumentFromWorkspaceHandler> logger)
    {
        _workspaceRepository = workspaceRepository;
        _activeWorkspaceRegistry = activeWorkspaceRegistry;
        _logger = logger;
    }

    /// <summary>
    /// Removes a document from an active workspace.
    /// </summary>
    /// <param name="command">
    /// The workspace and document identifiers for the requested removal.
    /// </param>
    /// <param name="cancellationToken">
    /// A token used to cancel the operation.
    /// </param>
    /// <returns>
    /// The result describing whether the document was removed or why it
    /// could not be removed.
    /// </returns>
    /// <remarks>
    /// Temporary workspaces are updated in memory. Persistent workspaces
    /// are conditionally updated using their loaded revision. The active
    /// registry is replaced only after persistence succeeds.
    /// </remarks>
    /// <exception cref="DeskVault.Application.Workspaces.Exceptions.WorkspaceNotFoundException">
    /// The persistent workspace no longer exists.
    /// </exception>
    /// <exception cref="DeskVault.Application.Workspaces.Exceptions.WorkspaceConcurrencyConflictException">
    /// The active workspace snapshot contains a stale persisted revision.
    /// </exception>
    /// <exception cref="OverflowException">
    /// The persisted revision cannot be incremented without overflowing.
    /// </exception>
    public async Task<RemoveDocumentFromWorkspaceResult> HandleAsync(
        RemoveDocumentFromWorkspaceCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        Workspace? workspace =
            _activeWorkspaceRegistry.Get(command.WorkspaceId);

        if (workspace is null)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceDocumentRemovalWorkspaceNotFound);

            return new RemoveDocumentFromWorkspaceResult(
                RemoveDocumentFromWorkspaceResultStatus.WorkspaceNotFound,
                null,
                "The workspace is not active.");
        }

        if (!workspace.Memberships.Any(
                membership =>
                    membership.DocumentId == command.DocumentId))
        {
            _logger.LogDebug(
                LogMessages.WorkspaceDocumentRemovalNotMember);

            return new RemoveDocumentFromWorkspaceResult(
                RemoveDocumentFromWorkspaceResultStatus.DocumentNotMember,
                workspace,
                "The document is not a member of the workspace.");
        }

        if (workspace.TypeOfWorkspace == WorkspaceType.Temporary)
        {
            // Temporary workspaces have no persisted revision to advance.
            workspace.RemoveDocument(command.DocumentId);

            _logger.LogInformation(
                LogMessages.WorkspaceDocumentRemovalCompleted);

            return new RemoveDocumentFromWorkspaceResult(
                RemoveDocumentFromWorkspaceResultStatus.Success,
                workspace,
                "Document removed from the workspace.");
        }

        // Work on a detached candidate so a rejected update cannot change
        // the active workspace snapshot.
        Workspace updatedWorkspace = CreateUpdatedWorkspace(workspace);
        updatedWorkspace.RemoveDocument(command.DocumentId);

        // Submit the revision from the loaded snapshot. A stale snapshot
        // must be rejected before its membership replacement is persisted.
        Workspace persistedWorkspace =
            await _workspaceRepository.UpdateWithRevisionAsync(
                updatedWorkspace,
                cancellationToken);

        // Publish only the authoritative aggregate returned after persistence.
        _activeWorkspaceRegistry.Replace(persistedWorkspace);

        _logger.LogInformation(
            LogMessages.WorkspaceDocumentRemovalCompleted);

        return new RemoveDocumentFromWorkspaceResult(
            RemoveDocumentFromWorkspaceResultStatus.Success,
            persistedWorkspace,
            "Document removed from the workspace.");
    }

    /// <summary>
    /// Creates a separate workspace aggregate from the supplied active snapshot.
    /// </summary>
    /// <param name="workspace">The active workspace snapshot to copy.</param>
    /// <returns>A separate aggregate containing the same workspace state and persisted revision.</returns>
    /// <remarks>
    /// Preserves the loaded revision so the repository can reject a stale update
    /// without changing the active registry snapshot.
    /// </remarks>
    private static Workspace CreateUpdatedWorkspace(
        Workspace workspace)
    {
        return Workspace.Restore(
            workspace.Id,
            workspace.Name,
            workspace.Description,
            workspace.TypeOfWorkspace,
            workspace.Memberships,
            workspace.LastActiveDocumentId,
            workspace.LastUpdated,
            workspace.Revision);
    }
}
