using DeskVault.Application.Interfaces;
using DeskVault.Domain.Workspaces;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;

namespace DeskVault.Application.Workspaces.Commands.SaveTemporaryWorkspace;

/// <summary>
/// Handles saving active temporary workspaces as persistent workspaces.
/// </summary>
public sealed class SaveTemporaryWorkspaceHandler
{
    /// <summary>
    /// Persists temporary workspaces as persistent workspace aggregates.
    /// </summary>
    private readonly IWorkspaceRepository _workspaceRepository;
    /// <summary>
    /// Provides access to active workspace snapshots and their replacements.
    /// </summary>
    private readonly IActiveWorkspaceRegistry _activeWorkspaceRegistry;
    /// <summary>
    /// Records temporary workspace save diagnostics.
    /// </summary>
    private readonly ILogger<SaveTemporaryWorkspaceHandler> _logger;

    /// <summary>
    /// Initializes the handler with its workspace repository, active registry, and logger.
    /// </summary>
    /// <param name="workspaceRepository">The repository used to persist the workspace.</param>
    /// <param name="activeWorkspaceRegistry">The registry containing active workspace snapshots.</param>
    /// <param name="logger">The logger used for save diagnostics.</param>
    public SaveTemporaryWorkspaceHandler(
        IWorkspaceRepository workspaceRepository,
        IActiveWorkspaceRegistry activeWorkspaceRegistry,
        ILogger<SaveTemporaryWorkspaceHandler> logger)
    {
        _workspaceRepository = workspaceRepository;
        _activeWorkspaceRegistry = activeWorkspaceRegistry;
        _logger = logger;
    }

    /// <summary>
    /// Saves an active temporary workspace as a persistent workspace.
    /// </summary>
    /// <param name="command">
    /// The workspace identifier and details for the persistent workspace.
    /// </param>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>The result describing whether the workspace was saved.</returns>
    /// <remarks>
    /// The active registry is updated only after the persistent workspace
    /// and its memberships have been stored successfully.
    /// </remarks>
    public async Task<SaveTemporaryWorkspaceResult> HandleAsync(
        SaveTemporaryWorkspaceCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);

        Workspace? workspace =
            _activeWorkspaceRegistry.Get(command.WorkspaceId);

        if (workspace is null)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceSaveTemporaryNotFound);

            return new SaveTemporaryWorkspaceResult(
                SaveTemporaryWorkspaceResultStatus.WorkspaceNotFound,
                null,
                "The workspace is not active.");
        }

        if (workspace.TypeOfWorkspace != WorkspaceType.Temporary)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceSaveTemporaryNotTemporary);

            return new SaveTemporaryWorkspaceResult(
                SaveTemporaryWorkspaceResultStatus.WorkspaceNotTemporary,
                workspace,
                "Only temporary workspaces can be saved as persistent.");
        }

        if (string.IsNullOrWhiteSpace(command.Name))
        {
            _logger.LogDebug(
                LogMessages.WorkspaceSaveTemporaryNameRequired);

            return new SaveTemporaryWorkspaceResult(
                SaveTemporaryWorkspaceResultStatus.NameRequired,
                workspace,
                "A workspace name is required.");
        }

        // Preserve the temporary workspace identity and memberships when
        // creating its persistent aggregate.
        Workspace persistentWorkspace =
            Workspace.Restore(
                workspace.Id,
                command.Name,
                command.Description,
                WorkspaceType.Persistent,
                workspace.Memberships,
                workspace.LastActiveDocumentId,
                workspace.LastUpdated,
                workspace.Revision);

        await _workspaceRepository.AddAsync(
            persistentWorkspace,
            cancellationToken);

        _activeWorkspaceRegistry.Replace(
            persistentWorkspace);

        _logger.LogInformation(
            LogMessages.WorkspaceSaveTemporaryCompleted);

        return new SaveTemporaryWorkspaceResult(
            SaveTemporaryWorkspaceResultStatus.Success,
            persistentWorkspace,
            "The temporary workspace was saved as persistent.");
    }
}
