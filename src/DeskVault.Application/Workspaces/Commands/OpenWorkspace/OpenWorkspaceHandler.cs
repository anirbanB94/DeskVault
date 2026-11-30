using DeskVault.Application.Interfaces;
using DeskVault.Domain.Workspaces;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;

namespace DeskVault.Application.Workspaces.Commands.OpenWorkspace;

/// <summary>
/// Handles requests to open saved workspace aggregates.
/// </summary>
public sealed class OpenWorkspaceHandler
{
    /// <summary>
    /// Resolves document metadata referenced by persisted workspace memberships.
    /// </summary>
    private readonly IDocumentRepository _documentRepository;
    /// <summary>
    /// Retrieves persisted workspace aggregates.
    /// </summary>
    private readonly IWorkspaceRepository _workspaceRepository;
    /// <summary>
    /// Registers restored workspace aggregates as active in the current process.
    /// </summary>
    private readonly IActiveWorkspaceRegistry _activeWorkspaceRegistry;
    /// <summary>
    /// Records workspace-opening diagnostics.
    /// </summary>
    private readonly ILogger<OpenWorkspaceHandler> _logger;

    /// <summary>
    /// Initializes the handler with its document repository, workspace repository,
    /// active registry, and logger.
    /// </summary>
    /// <param name="documentRepository">The repository used to resolve workspace documents.</param>
    /// <param name="workspaceRepository">The repository used to retrieve persisted workspaces.</param>
    /// <param name="activeWorkspaceRegistry">The registry used to register restored workspace aggregates.</param>
    /// <param name="logger">The logger used for operation diagnostics.</param>
    public OpenWorkspaceHandler(
        IDocumentRepository documentRepository,
        IWorkspaceRepository workspaceRepository,
        IActiveWorkspaceRegistry activeWorkspaceRegistry,
        ILogger<OpenWorkspaceHandler> logger)
    {
        _documentRepository = documentRepository;
        _workspaceRepository = workspaceRepository;
        _activeWorkspaceRegistry = activeWorkspaceRegistry;
        _logger = logger;
    }

    /// <summary>
    /// Opens a saved workspace and registers its restored aggregate as active.
    /// </summary>
    /// <param name="command">The workspace-opening request.</param>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>The result describing the workspace-opening outcome.</returns>
    /// <remarks>
    /// The persisted revision is retained in the restored aggregate so
    /// subsequent mutations can be checked against the state that was loaded.
    /// </remarks>
    public async Task<OpenWorkspaceResult> HandleAsync(
        OpenWorkspaceCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        Workspace? activeWorkspace =
            _activeWorkspaceRegistry.Get(command.WorkspaceId);

        if (activeWorkspace is not null)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceOpenAlreadyActive);

            return new OpenWorkspaceResult(
                OpenWorkspaceResultStatus.AlreadyActive,
                activeWorkspace,
                [],
                "The workspace is already active.");
        }

        Workspace? workspace =
            await _workspaceRepository.GetByIdAsync(
                command.WorkspaceId,
                cancellationToken);

        if (workspace is null)
        {
            _logger.LogWarning(
                LogMessages.WorkspaceOpenNotFound);

            return new OpenWorkspaceResult(
                OpenWorkspaceResultStatus.WorkspaceNotFound,
                null,
                [],
                "The workspace could not be found.");
        }

        // Resolve persisted membership before publishing the aggregate.
        // Missing documents are omitted and reported to the caller.
        var validMemberships = new List<WorkspaceDocumentMembership>();
        var missingDocumentIds = new List<Guid>();

        foreach (WorkspaceDocumentMembership membership in
                 workspace.Memberships.OrderBy(
                     membership => membership.Order))
        {
            var document =
                await _documentRepository.GetByIdAsync(
                    membership.DocumentId,
                    cancellationToken);

            if (document is null)
            {
                missingDocumentIds.Add(membership.DocumentId);
                continue;
            }

            validMemberships.Add(membership);
        }

        // Retain the last-active reference only when its document remains
        // part of the membership restored for the active workspace.
        Guid? lastActiveDocumentId =
            workspace.LastActiveDocumentId;

        if (lastActiveDocumentId.HasValue &&
            !validMemberships.Any(
                membership =>
                    membership.DocumentId ==
                    lastActiveDocumentId.Value))
        {
            lastActiveDocumentId = null;
        }

        // Preserve the persisted revision in the active snapshot for
        // subsequent revision-checked workspace mutations.
        Workspace restoredWorkspace =
            Workspace.Restore(
                workspace.Id,
                workspace.Name,
                workspace.Description,
                workspace.TypeOfWorkspace,
                validMemberships,
                lastActiveDocumentId,
                workspace.LastUpdated,
                workspace.Revision);

        _activeWorkspaceRegistry.Add(restoredWorkspace);

        if (missingDocumentIds.Count > 0)
        {
            _logger.LogWarning(
                LogMessages.WorkspaceOpenCompletedWithMissingDocuments,
                missingDocumentIds.Count);
        }
        else
        {
            _logger.LogInformation(
                LogMessages.WorkspaceOpenCompleted);
        }

        return new OpenWorkspaceResult(
            OpenWorkspaceResultStatus.Activated,
            restoredWorkspace,
            missingDocumentIds,
            missingDocumentIds.Count == 0
                ? "The workspace was opened."
                : "The workspace was opened with missing documents.");
    }
}
