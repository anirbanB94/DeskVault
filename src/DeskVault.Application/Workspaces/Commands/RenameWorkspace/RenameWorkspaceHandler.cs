using DeskVault.Application.Interfaces;
using DeskVault.Domain.Workspaces;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;

namespace DeskVault.Application.Workspaces.Commands.RenameWorkspace;

/// <summary>
/// Handles rename requests for active persistent workspaces.
/// </summary>
public sealed class RenameWorkspaceHandler
{
    /// <summary>
    /// Persists workspace renames using optimistic concurrency revisions.
    /// </summary>
    private readonly IWorkspaceRepository _workspaceRepository;
    /// <summary>
    /// Provides access to active workspace snapshots and their persisted replacements.
    /// </summary>
    private readonly IActiveWorkspaceRegistry _activeWorkspaceRegistry;
    /// <summary>
    /// Records workspace rename diagnostics.
    /// </summary>
    private readonly ILogger<RenameWorkspaceHandler> _logger;

    /// <summary>
    /// Initializes the handler with its workspace repository, active registry, and logger.
    /// </summary>
    /// <param name="workspaceRepository">The repository used to persist workspace renames.</param>
    /// <param name="activeWorkspaceRegistry">The registry containing active workspace snapshots.</param>
    /// <param name="logger">The logger used for rename diagnostics.</param>
    public RenameWorkspaceHandler(
        IWorkspaceRepository workspaceRepository,
        IActiveWorkspaceRegistry activeWorkspaceRegistry,
        ILogger<RenameWorkspaceHandler> logger)
    {
        _workspaceRepository = workspaceRepository;
        _activeWorkspaceRegistry = activeWorkspaceRegistry;
        _logger = logger;
    }

    /// <summary>
    /// Renames an active persistent workspace.
    /// </summary>
    /// <param name="command">The workspace identifier and requested name.</param>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>The result describing whether the workspace was renamed.</returns>
    /// <remarks>
    /// The update uses the revision carried by the active workspace snapshot.
    /// The registry is replaced only with the aggregate returned after
    /// successful persistence.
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
    public async Task<RenameWorkspaceResult> HandleAsync(
        RenameWorkspaceCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        Workspace? workspace =
            _activeWorkspaceRegistry.Get(command.WorkspaceId);

        if (workspace is null)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceRenameWorkspaceNotFound);

            return new RenameWorkspaceResult(
                RenameWorkspaceResultStatus.WorkspaceNotFound,
                null,
                "The workspace is not active.");
        }

        if (workspace.TypeOfWorkspace != WorkspaceType.Persistent)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceRenameNotPersistent);

            return new RenameWorkspaceResult(
                RenameWorkspaceResultStatus.WorkspaceNotPersistent,
                workspace,
                "Only persistent workspaces can be renamed.");
        }

        if (string.IsNullOrWhiteSpace(command.Name))
        {
            _logger.LogDebug(
                LogMessages.WorkspaceRenameNameRequired);

            return new RenameWorkspaceResult(
                RenameWorkspaceResultStatus.NameRequired,
                workspace,
                "A workspace name is required.");
        }

        // Build a detached candidate retaining the loaded revision for
        // the repository's conditional update.
        Workspace updatedWorkspace =
            Workspace.Restore(
                workspace.Id,
                workspace.Name,
                workspace.Description,
                workspace.TypeOfWorkspace,
                workspace.Memberships,
                workspace.LastActiveDocumentId,
                workspace.LastUpdated,
                workspace.Revision);

        updatedWorkspace.Rename(command.Name);

        // The repository performs the conditional update and returns
        // the authoritative aggregate with its newly persisted revision.
        Workspace persistedWorkspace =
            await _workspaceRepository.UpdateWithRevisionAsync(
                updatedWorkspace,
                cancellationToken);

        // Publish only the aggregate returned after successful persistence.
        // A concurrency conflict therefore leaves the active snapshot unchanged.
        _activeWorkspaceRegistry.Replace(
            persistedWorkspace);

        _logger.LogInformation(
            LogMessages.WorkspaceRenameCompleted);

        return new RenameWorkspaceResult(
            RenameWorkspaceResultStatus.Success,
            persistedWorkspace,
            "The workspace was renamed.");
    }
}
