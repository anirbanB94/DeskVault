namespace DeskVault.Application.Workspaces.Exceptions;

/// <summary>
/// Represents an operation that requires a persistent workspace
/// that no longer exists.
/// </summary>
public sealed class WorkspaceNotFoundException
    : InvalidOperationException
{
    /// <summary>
    /// Initializes the exception for a missing workspace.
    /// </summary>
    /// <param name="workspaceId">
    /// The identifier of the workspace that could not be found.
    /// </param>
    public WorkspaceNotFoundException(Guid workspaceId)
        : base(
            $"Workspace '{workspaceId}' was not found.")
    {
        WorkspaceId = workspaceId;
    }

    /// <summary>
    /// Gets the identifier of the missing workspace.
    /// </summary>
    public Guid WorkspaceId { get; }
}
