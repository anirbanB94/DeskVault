using DeskVault.Application.Interfaces;
using DeskVault.Domain.Workspaces;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;

namespace DeskVault.Application.Workspaces.Commands.UpdateWorkspaceLastActiveDocument;

/// <summary>
/// Handles requests to update and persist the last active document
/// of an active persistent workspace.
/// </summary>
public sealed class UpdateWorkspaceLastActiveDocumentHandler
{
    /// <summary>
    /// Persists last-active-document changes using optimistic concurrency.
    /// </summary>
    private readonly IWorkspaceRepository _workspaceRepository;

    /// <summary>
    /// Provides access to active workspace snapshots and their persisted replacements.
    /// </summary>
    private readonly IActiveWorkspaceRegistry _activeWorkspaceRegistry;

    /// <summary>
    /// Records last-active-document update diagnostics.
    /// </summary>
    private readonly ILogger<UpdateWorkspaceLastActiveDocumentHandler> _logger;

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
    public UpdateWorkspaceLastActiveDocumentHandler(
        IWorkspaceRepository workspaceRepository,
        IActiveWorkspaceRegistry activeWorkspaceRegistry,
        ILogger<UpdateWorkspaceLastActiveDocumentHandler> logger)
    {
        ArgumentNullException.ThrowIfNull(workspaceRepository);
        ArgumentNullException.ThrowIfNull(activeWorkspaceRegistry);
        ArgumentNullException.ThrowIfNull(logger);

        _workspaceRepository = workspaceRepository;
        _activeWorkspaceRegistry = activeWorkspaceRegistry;
        _logger = logger;
    }

    /// <summary>
    /// Updates the last active document of an active persistent workspace.
    /// </summary>
    /// <param name="command">
    /// The workspace and document identifiers for the requested update.
    /// </param>
    /// <param name="cancellationToken">
    /// A token used to cancel the persistence operation.
    /// </param>
    /// <returns>
    /// The result describing whether the active document was updated,
    /// already unchanged, or could not be updated.
    /// </returns>
    /// <remarks>
    /// The repository conditionally updates the aggregate using its loaded
    /// revision and returns the authoritative new revision. The active
    /// registry is updated only after persistence succeeds and the
    /// cancellation fence has been passed.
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
    public async Task<UpdateWorkspaceLastActiveDocumentResult> HandleAsync(
        UpdateWorkspaceLastActiveDocumentCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        cancellationToken.ThrowIfCancellationRequested();

        Workspace? workspace =
            _activeWorkspaceRegistry.Get(command.WorkspaceId);

        if (workspace is null)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceLastActiveDocumentUpdateWorkspaceNotFound);

            return new UpdateWorkspaceLastActiveDocumentResult(
                UpdateWorkspaceLastActiveDocumentResultStatus.WorkspaceNotFound,
                null,
                "The workspace is not active.");
        }

        if (workspace.TypeOfWorkspace != WorkspaceType.Persistent)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceLastActiveDocumentUpdateNotPersistent);

            return new UpdateWorkspaceLastActiveDocumentResult(
                UpdateWorkspaceLastActiveDocumentResultStatus.WorkspaceNotPersistent,
                workspace,
                "Only persistent workspaces can retain an active document.");
        }

        if (!workspace.Memberships.Any(
                membership =>
                    membership.DocumentId == command.DocumentId))
        {
            _logger.LogDebug(
                LogMessages.WorkspaceLastActiveDocumentUpdateNotMember);

            return new UpdateWorkspaceLastActiveDocumentResult(
                UpdateWorkspaceLastActiveDocumentResultStatus.DocumentNotMember,
                workspace,
                "The document is not a member of the workspace.");
        }

        if (workspace.LastActiveDocumentId == command.DocumentId)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceLastActiveDocumentUpdateUnchanged);

            return new UpdateWorkspaceLastActiveDocumentResult(
                UpdateWorkspaceLastActiveDocumentResultStatus.Unchanged,
                workspace,
                "The active document has not changed.");
        }

        // Build a detached candidate retaining the loaded revision so a
        // stale update cannot mutate the active workspace snapshot.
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

        updatedWorkspace.SetLastActiveDocument(
            command.DocumentId);

        // Submit the revision from the loaded snapshot. A stale snapshot
        // must be rejected before its workspace state can be overwritten.
        Workspace persistedWorkspace =
            await _workspaceRepository.UpdateWithRevisionAsync(
                updatedWorkspace,
                cancellationToken);

        // Retain the existing cancellation fence before publishing state.
        cancellationToken.ThrowIfCancellationRequested();

        // Publish only the repository-returned aggregate with its
        // authoritative new persisted revision.
        _activeWorkspaceRegistry.Replace(
            persistedWorkspace);

        _logger.LogInformation(
            LogMessages.WorkspaceLastActiveDocumentUpdateCompleted);

        return new UpdateWorkspaceLastActiveDocumentResult(
            UpdateWorkspaceLastActiveDocumentResultStatus.Success,
            persistedWorkspace,
            "The active workspace document was updated.");
    }
}
