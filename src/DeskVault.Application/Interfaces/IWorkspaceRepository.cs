using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Domain.Workspaces;

namespace DeskVault.Application.Interfaces;

/// <summary>
/// Defines persistence operations for workspace aggregates.
/// </summary>
/// <remarks>
/// Persistent workspace mutations use optimistic concurrency revisions.
/// Aggregate updates must return the authoritative post-update revision
/// before the updated aggregate is published to the active workspace registry.
/// </remarks>
public interface IWorkspaceRepository
{
    /// <summary>
    /// Adds a persistent workspace and its document memberships.
    /// </summary>
    /// <param name="workspace">The workspace aggregate to persist.</param>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>A task representing the persistence operation.</returns>
    /// <exception cref="InvalidOperationException">
    /// The supplied workspace is temporary.
    /// </exception>
    Task AddAsync(
        Workspace workspace,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves a workspace aggregate by its identifier.
    /// </summary>
    /// <param name="workspaceId">The workspace identifier.</param>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>
    /// The workspace aggregate, or <see langword="null"/> when it does not exist.
    /// </returns>
    Task<Workspace?> GetByIdAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Retrieves all persistent workspace aggregates.
    /// </summary>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>The restored workspace aggregates.</returns>
    Task<IReadOnlyList<Workspace>> GetAllAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates a workspace using optimistic concurrency protection.
    /// </summary>
    /// <param name="workspace">The workspace snapshot to persist.</param>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>A task representing the persistence operation.</returns>
    /// <remarks>
    /// This compatibility operation delegates to
    /// <see cref="UpdateWithRevisionAsync"/> and discards its returned
    /// aggregate. Application mutation handlers must use
    /// <see cref="UpdateWithRevisionAsync"/> so the authoritative revision
    /// can be published to the active workspace registry.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The supplied workspace is temporary.
    /// </exception>
    /// <exception cref="WorkspaceNotFoundException">
    /// The persistent workspace no longer exists.
    /// </exception>
    /// <exception cref="WorkspaceConcurrencyConflictException">
    /// The supplied revision is stale.
    /// </exception>
    /// <exception cref="OverflowException">
    /// The persisted revision cannot be incremented without overflowing.
    /// </exception>
    Task UpdateAsync(
        Workspace workspace,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Updates a persistent workspace and returns the aggregate containing
    /// its authoritative post-update revision.
    /// </summary>
    /// <param name="workspace">
    /// The aggregate snapshot containing the expected revision and
    /// intended workspace state.
    /// </param>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>
    /// A new workspace aggregate with the same business state and the
    /// revision assigned by the successful persistence operation.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The supplied workspace is temporary.
    /// </exception>
    /// <exception cref="WorkspaceNotFoundException">
    /// The persistent workspace no longer exists.
    /// </exception>
    /// <exception cref="WorkspaceConcurrencyConflictException">
    /// The supplied revision is stale.
    /// </exception>
    /// <exception cref="OverflowException">
    /// The persisted revision cannot be incremented without overflowing.
    /// </exception>
    Task<Workspace> UpdateWithRevisionAsync(
        Workspace workspace,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Deletes a persistent workspace using its expected revision.
    /// </summary>
    /// <param name="workspaceId">The workspace identifier.</param>
    /// <param name="expectedRevision">
    /// The revision carried by the workspace snapshot from which deletion
    /// was requested.
    /// </param>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>A task representing the deletion operation.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The expected revision is negative.
    /// </exception>
    /// <exception cref="WorkspaceNotFoundException">
    /// The workspace no longer exists.
    /// </exception>
    /// <exception cref="WorkspaceConcurrencyConflictException">
    /// The workspace exists with a different revision.
    /// </exception>
    Task DeleteAsync(
        Guid workspaceId,
        long expectedRevision,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Removes a document's memberships from all persistent workspaces.
    /// </summary>
    /// <param name="documentId">The document identifier.</param>
    /// <param name="cancellationToken">The token used to cancel the operation.</param>
    /// <returns>A task representing the cleanup operation.</returns>
    /// <remarks>
    /// Matching last-active-document references are cleared in the same
    /// persistence transaction as membership cleanup. Each affected
    /// workspace revision is advanced exactly once.
    /// </remarks>
    Task RemoveDocumentFromAllWorkspacesAsync(
        Guid documentId,
        CancellationToken cancellationToken = default);
}
