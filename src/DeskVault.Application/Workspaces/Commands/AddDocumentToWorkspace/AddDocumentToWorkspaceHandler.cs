using DeskVault.Application.Interfaces;
using DeskVault.Domain.Workspaces;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;

namespace DeskVault.Application.Workspaces.Commands.AddDocumentToWorkspace;

/// <summary>
/// Handles adding documents to active temporary and persistent workspaces.
/// </summary>
public sealed class AddDocumentToWorkspaceHandler
{
    /// <summary>
    /// Retrieves document metadata before changing workspace membership.
    /// </summary>
    private readonly IDocumentRepository _documentRepository;

    /// <summary>
    /// Persists workspace membership changes using revision-checked updates.
    /// </summary>
    private readonly IWorkspaceRepository _workspaceRepository;

    /// <summary>
    /// Provides access to active workspace snapshots and their persisted replacements.
    /// </summary>
    private readonly IActiveWorkspaceRegistry _activeWorkspaceRegistry;

    /// <summary>
    /// Records diagnostics for workspace document-addition operations.
    /// </summary>
    private readonly ILogger<AddDocumentToWorkspaceHandler> _logger;

    /// <summary>
    /// Initializes the handler with its document, workspace, registry,
    /// and diagnostic dependencies.
    /// </summary>
    /// <param name="documentRepository">
    /// The repository used to verify document existence.
    /// </param>
    /// <param name="workspaceRepository">
    /// The repository used to persist workspace changes.
    /// </param>
    /// <param name="activeWorkspaceRegistry">
    /// The registry containing active workspace snapshots.
    /// </param>
    /// <param name="logger">
    /// The logger used for operation diagnostics.
    /// </param>
    public AddDocumentToWorkspaceHandler(
        IDocumentRepository documentRepository,
        IWorkspaceRepository workspaceRepository,
        IActiveWorkspaceRegistry activeWorkspaceRegistry,
        ILogger<AddDocumentToWorkspaceHandler> logger)
    {
        _documentRepository = documentRepository;
        _workspaceRepository = workspaceRepository;
        _activeWorkspaceRegistry = activeWorkspaceRegistry;
        _logger = logger;
    }

    /// <summary>
    /// Adds an existing document to an active workspace.
    /// </summary>
    /// <param name="command">
    /// The workspace and document identifiers for the requested addition.
    /// </param>
    /// <param name="cancellationToken">
    /// A token used to cancel the operation.
    /// </param>
    /// <returns>
    /// The result describing whether the document was added or why it
    /// could not be added.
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
    public async Task<AddDocumentToWorkspaceResult> HandleAsync(
        AddDocumentToWorkspaceCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        Workspace? workspace =
            _activeWorkspaceRegistry.Get(command.WorkspaceId);

        if (workspace is null)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceDocumentAdditionWorkspaceNotFound);

            return new AddDocumentToWorkspaceResult(
                AddDocumentToWorkspaceResultStatus.WorkspaceNotFound,
                null,
                "The workspace is not active.");
        }

        if (workspace.Memberships.Any(
                membership => membership.DocumentId == command.DocumentId))
        {
            _logger.LogDebug(
                LogMessages.WorkspaceDocumentAdditionAlreadyMember);

            return new AddDocumentToWorkspaceResult(
                AddDocumentToWorkspaceResultStatus.AlreadyMember,
                workspace,
                "The document is already a member of the workspace.");
        }

        var document =
            await _documentRepository.GetByIdAsync(
                command.DocumentId,
                cancellationToken);

        if (document is null)
        {
            _logger.LogWarning(
                LogMessages.WorkspaceDocumentAdditionDocumentNotFound);

            return new AddDocumentToWorkspaceResult(
                AddDocumentToWorkspaceResultStatus.DocumentNotFound,
                workspace,
                "The document could not be found.");
        }

        if (workspace.TypeOfWorkspace == WorkspaceType.Temporary)
        {
            // Temporary workspaces have no persisted revision to advance.
            workspace.AddDocument(command.DocumentId);

            _logger.LogInformation(
                LogMessages.WorkspaceDocumentAdditionCompleted);

            return new AddDocumentToWorkspaceResult(
                AddDocumentToWorkspaceResultStatus.Success,
                workspace,
                "Document added to the workspace.");
        }

        // Keep the active registry snapshot unchanged until the revision-checked
        // persistence operation succeeds.
        Workspace updatedWorkspace = CreateUpdatedWorkspace(workspace);
        updatedWorkspace.AddDocument(command.DocumentId);

        // Submit the revision from the loaded snapshot. A stale snapshot
        // must be rejected before its membership collection is persisted.
        Workspace persistedWorkspace =
            await _workspaceRepository.UpdateWithRevisionAsync(
                updatedWorkspace,
                cancellationToken);

        // The repository result carries the authoritative new revision.
        // Never publish the pre-persistence aggregate into the registry.
        _activeWorkspaceRegistry.Replace(persistedWorkspace);

        _logger.LogInformation(
            LogMessages.WorkspaceDocumentAdditionCompleted);

        return new AddDocumentToWorkspaceResult(
            AddDocumentToWorkspaceResultStatus.Success,
            persistedWorkspace,
            "Document added to the workspace.");
    }

    /// <summary>
    /// Creates a separate workspace aggregate from the supplied snapshot.
    /// </summary>
    /// <param name="workspace">The active workspace snapshot to copy.</param>
    /// <returns>A separate aggregate containing the same workspace state and persisted revision.</returns>
    /// <remarks>
    /// The loaded revision is retained so the repository can reject the update
    /// when another context has modified the persistent workspace.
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
