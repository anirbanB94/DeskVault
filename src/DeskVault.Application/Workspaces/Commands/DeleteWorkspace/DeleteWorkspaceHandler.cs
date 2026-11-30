using DeskVault.Application.Interfaces;
using DeskVault.Domain.Workspaces;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;

namespace DeskVault.Application.Workspaces.Commands.DeleteWorkspace;

/// <summary>
/// Handles deletion requests for active temporary and persistent workspaces.
/// </summary>
public sealed class DeleteWorkspaceHandler
{
    /// <summary>
    /// Provides revision-checked persistence operations for workspaces.
    /// </summary>
    private readonly IWorkspaceRepository _workspaceRepository;
    /// <summary>
    /// Provides access to the process-local active workspace snapshots.
    /// </summary>
    private readonly IActiveWorkspaceRegistry _activeWorkspaceRegistry;
    /// <summary>
    /// Records workspace deletion diagnostics.
    /// </summary>
    private readonly ILogger<DeleteWorkspaceHandler> _logger;

    /// <summary>
    /// Initializes the handler with its workspace repository, active registry, and logger.
    /// </summary>
    /// <param name="workspaceRepository">The repository used to delete persistent workspaces.</param>
    /// <param name="activeWorkspaceRegistry">The registry containing active workspace snapshots.</param>
    /// <param name="logger">The logger used for deletion diagnostics.</param>
    public DeleteWorkspaceHandler(
        IWorkspaceRepository workspaceRepository,
        IActiveWorkspaceRegistry activeWorkspaceRegistry,
        ILogger<DeleteWorkspaceHandler> logger)
    {
        _workspaceRepository = workspaceRepository;
        _activeWorkspaceRegistry = activeWorkspaceRegistry;
        _logger = logger;
    }

    /// <summary>
    /// Deletes an active workspace using the revision carried by its snapshot.
    /// </summary>
    /// <param name="command">The workspace deletion request.</param>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>The result describing whether the workspace was deleted.</returns>
    /// <remarks>
    /// Persistent deletion is conditional on the revision of the active
    /// snapshot. The active registry entry is removed only after deletion
    /// succeeds.
    /// </remarks>
    /// <exception cref="DeskVault.Application.Workspaces.Exceptions.WorkspaceNotFoundException">
    /// The persistent workspace no longer exists.
    /// </exception>
    /// <exception cref="DeskVault.Application.Workspaces.Exceptions.WorkspaceConcurrencyConflictException">
    /// The active snapshot has a stale persisted revision.
    /// </exception>
    public async Task<DeleteWorkspaceResult> HandleAsync(
        DeleteWorkspaceCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        Workspace? workspace =
            _activeWorkspaceRegistry.Get(command.WorkspaceId);

        if (workspace is null)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceDeletionNotFound);

            return new DeleteWorkspaceResult(
                DeleteWorkspaceResultStatus.WorkspaceNotFound,
                null,
                "The workspace is not active.");
        }

        if (workspace.TypeOfWorkspace ==
            WorkspaceType.Persistent)
        {
            // Keep the active registry entry until the revision-checked
            // persistent deletion succeeds.
            await _workspaceRepository.DeleteAsync(
                workspace.Id,
                workspace.Revision,
                cancellationToken);
        }

        _activeWorkspaceRegistry.Remove(workspace.Id);

        _logger.LogInformation(
            LogMessages.WorkspaceDeletionCompleted);

        return new DeleteWorkspaceResult(
            DeleteWorkspaceResultStatus.Success,
            workspace,
            "The workspace was deleted.");
    }
}
