using DeskVault.Application.Interfaces;
using DeskVault.Domain.Workspaces;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;

namespace DeskVault.Application.Workspaces.Commands.UpdateWorkspaceDescription;

/// <summary>
/// Handles description updates for active persistent workspaces.
/// </summary>
public sealed class UpdateWorkspaceDescriptionHandler
{
    /// <summary>
    /// Persists workspace description changes using optimistic concurrency.
    /// </summary>
    private readonly IWorkspaceRepository _workspaceRepository;
    /// <summary>
    /// Provides access to active workspace snapshots and their persisted replacements.
    /// </summary>
    private readonly IActiveWorkspaceRegistry _activeWorkspaceRegistry;
    /// <summary>
    /// Records workspace description update diagnostics.
    /// </summary>
    private readonly ILogger<UpdateWorkspaceDescriptionHandler> _logger;

    /// <summary>
    /// Initializes the handler with its workspace repository, active registry, and logger.
    /// </summary>
    /// <param name="workspaceRepository">The repository used to persist workspace changes.</param>
    /// <param name="activeWorkspaceRegistry">The registry containing active workspace snapshots.</param>
    /// <param name="logger">The logger used for update diagnostics.</param>
    public UpdateWorkspaceDescriptionHandler(
        IWorkspaceRepository workspaceRepository,
        IActiveWorkspaceRegistry activeWorkspaceRegistry,
        ILogger<UpdateWorkspaceDescriptionHandler> logger)
    {
        _workspaceRepository = workspaceRepository;
        _activeWorkspaceRegistry = activeWorkspaceRegistry;
        _logger = logger;
    }

    /// <summary>
    /// Updates the description of an active persistent workspace.
    /// </summary>
    /// <param name="command">
    /// The workspace identifier and requested description.
    /// </param>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>The result describing whether the description was updated.</returns>
    /// <remarks>
    /// The update uses the revision carried by the active workspace snapshot.
    /// The registry is replaced only after conditional persistence succeeds.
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
    public async Task<UpdateWorkspaceDescriptionResult> HandleAsync(
        UpdateWorkspaceDescriptionCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        Workspace? workspace =
            _activeWorkspaceRegistry.Get(command.WorkspaceId);

        if (workspace is null)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceDescriptionUpdateWorkspaceNotFound);

            return new UpdateWorkspaceDescriptionResult(
                UpdateWorkspaceDescriptionResultStatus.WorkspaceNotFound,
                null,
                "The workspace is not active.");
        }

        if (workspace.TypeOfWorkspace != WorkspaceType.Persistent)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceDescriptionUpdateNotPersistent);

            return new UpdateWorkspaceDescriptionResult(
                UpdateWorkspaceDescriptionResultStatus.WorkspaceNotPersistent,
                workspace,
                "Only persistent workspaces can have a description.");
        }

        // Build a detached candidate so the active snapshot remains unchanged
        // until the revision-checked update succeeds.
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

        updatedWorkspace.ChangeDescription(
            command.Description);

        // The repository checks the expected revision and returns
        // the authoritative aggregate with its new persisted revision.
        Workspace persistedWorkspace =
            await _workspaceRepository.UpdateWithRevisionAsync(
                updatedWorkspace,
                cancellationToken);

        // Publish only after the conditional persistence operation succeeds.
        _activeWorkspaceRegistry.Replace(
            persistedWorkspace);

        _logger.LogInformation(
            LogMessages.WorkspaceDescriptionUpdateCompleted);

        return new UpdateWorkspaceDescriptionResult(
            UpdateWorkspaceDescriptionResultStatus.Success,
            persistedWorkspace,
            "The workspace description was updated.");
    }
}
