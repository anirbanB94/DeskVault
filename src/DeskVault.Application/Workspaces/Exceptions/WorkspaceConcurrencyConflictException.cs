namespace DeskVault.Application.Workspaces.Exceptions;

/// <summary>
/// Represents a persistent workspace mutation that was rejected because
/// the supplied aggregate revision is no longer current.
/// </summary>
/// <remarks>
/// A concurrency conflict indicates that another operation has committed
/// a newer version of the workspace. The stale aggregate must not be
/// persisted over that newer state.
/// </remarks>
public sealed class WorkspaceConcurrencyConflictException
    : InvalidOperationException
{
    /// <summary>
    /// Initializes the exception with the expected and current revisions.
    /// </summary>
    /// <param name="workspaceId">
    /// The identifier of the workspace involved in the conflict.
    /// </param>
    /// <param name="expectedRevision">
    /// The revision supplied by the aggregate snapshot.
    /// </param>
    /// <param name="currentRevision">
    /// The authoritative persisted revision observed after the
    /// conditional mutation was rejected.
    /// </param>
    public WorkspaceConcurrencyConflictException(
        Guid workspaceId,
        long expectedRevision,
        long currentRevision)
        : base(
            $"Workspace '{workspaceId}' changed after it was read. " +
            $"Expected revision '{expectedRevision}', " +
            $"but the current revision is '{currentRevision}'.")
    {
        WorkspaceId = workspaceId;
        ExpectedRevision = expectedRevision;
        CurrentRevision = currentRevision;
    }

    /// <summary>
    /// Gets the identifier of the workspace involved in the conflict.
    /// </summary>
    public Guid WorkspaceId { get; }

    /// <summary>
    /// Gets the revision supplied by the stale aggregate snapshot.
    /// </summary>
    public long ExpectedRevision { get; }

    /// <summary>
    /// Gets the authoritative persisted revision observed after the conflict.
    /// </summary>
    public long CurrentRevision { get; }
}
