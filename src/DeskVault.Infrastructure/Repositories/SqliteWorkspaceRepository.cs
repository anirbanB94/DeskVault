using DeskVault.Application.Interfaces;
using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Domain.Workspaces;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DeskVault.Infrastructure.Repositories;

/// <summary>
/// Provides SQLite persistence operations for workspace aggregates.
/// </summary>
/// <remarks>
/// Workspace metadata and document memberships are persisted in separate
/// tables. Aggregate reads use a single SQL statement to ensure that
/// workspace metadata and memberships are observed consistently.
/// </remarks>
public sealed class SqliteWorkspaceRepository
    : IWorkspaceRepository
{
    /// <summary>
    /// Creates database contexts for workspace persistence operations.
    /// </summary>
    private readonly IDbContextFactory<DeskVaultDbContext> _dbContextFactory;

    /// <summary>
    /// Initializes the repository with its database context factory.
    /// </summary>
    /// <param name="dbContextFactory">
    /// The factory used to create database contexts.
    /// </param>
    public SqliteWorkspaceRepository(
        IDbContextFactory<DeskVaultDbContext> dbContextFactory)
    {
        _dbContextFactory = dbContextFactory;
    }

    /// <summary>
    /// Adds a persistent workspace and its document memberships.
    /// </summary>
    /// <param name="workspace">
    /// The workspace aggregate to persist.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the operation.
    /// </param>
    /// <returns>
    /// A task representing the asynchronous persistence operation.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The supplied workspace is temporary.
    /// </exception>
    public async Task AddAsync(
        Workspace workspace,
        CancellationToken cancellationToken = default)
    {
        EnsurePersistentWorkspace(workspace);

        await using var dbContext =
            await _dbContextFactory.CreateDbContextAsync(
                cancellationToken);

        var workspaceEntity = ToEntity(workspace);

        await dbContext.Workspaces.AddAsync(
            workspaceEntity,
            cancellationToken);

        await dbContext.WorkspaceDocumentMemberships.AddRangeAsync(
            workspace.Memberships.Select(
                membership => new WorkspaceDocumentMembershipEntity
                {
                    WorkspaceId = workspace.Id,
                    DocumentId = membership.DocumentId,
                    Order = membership.Order
                }),
            cancellationToken);

        await dbContext.SaveChangesAsync(
            cancellationToken);
    }

    /// <summary>
    /// Retrieves a workspace aggregate by its identifier.
    /// </summary>
    /// <param name="workspaceId">
    /// The identifier of the workspace to retrieve.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the operation.
    /// </param>
    /// <returns>
    /// The restored workspace aggregate, or <see langword="null"/> when
    /// the workspace does not exist.
    /// </returns>
    /// <remarks>
    /// Workspace metadata and document memberships are retrieved through
    /// one SQL statement. This prevents the aggregate from being assembled
    /// using values observed at different points in time.
    /// </remarks>
    public async Task<Workspace?> GetByIdAsync(
        Guid workspaceId,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext =
            await _dbContextFactory.CreateDbContextAsync(
                cancellationToken);

        // Use a LEFT JOIN so that workspaces without memberships are
        // still returned. Both parts of the aggregate are read by one
        // database statement.
        var readRows = await (
            from workspace in dbContext.Workspaces.AsNoTracking()
            join membership in dbContext
                    .WorkspaceDocumentMemberships
                    .AsNoTracking()
                on workspace.Id equals membership.WorkspaceId
                into workspaceMemberships
            from membership in workspaceMemberships.DefaultIfEmpty()
            where workspace.Id == workspaceId
            orderby membership.Order
            select new
            {
                Workspace = workspace,
                Membership = membership
            })
            .ToListAsync(cancellationToken);

        if (readRows.Count == 0)
        {
            return null;
        }

        var workspaceEntity =
            readRows[0].Workspace;

        var membershipEntities = readRows
            .Where(
                row => row.Membership is not null)
            .Select(
                row => row.Membership!)
            .ToList();

        return ToDomain(
            workspaceEntity,
            membershipEntities);
    }

    /// <summary>
    /// Retrieves all workspace aggregates.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token used to cancel the operation.
    /// </param>
    /// <returns>
    /// A collection containing all restored workspace aggregates.
    /// </returns>
    /// <remarks>
    /// All workspaces and their memberships are retrieved through one
    /// SQL statement. The returned rows are grouped by workspace identifier
    /// after materialization to reconstruct the individual aggregates.
    /// </remarks>
    public async Task<IReadOnlyList<Workspace>> GetAllAsync(
        CancellationToken cancellationToken = default)
    {
        await using var dbContext =
            await _dbContextFactory.CreateDbContextAsync(
                cancellationToken);

        // Retrieve all workspace and membership data in one statement.
        // The LEFT JOIN also preserves workspaces with no memberships.
        var readRows = await (
            from workspace in dbContext.Workspaces.AsNoTracking()
            join membership in dbContext
                    .WorkspaceDocumentMemberships
                    .AsNoTracking()
                on workspace.Id equals membership.WorkspaceId
                into workspaceMemberships
            from membership in workspaceMemberships.DefaultIfEmpty()
            orderby workspace.Id, membership.Order
            select new
            {
                Workspace = workspace,
                Membership = membership
            })
            .ToListAsync(cancellationToken);

        return [.. readRows
            .GroupBy(
                row => row.Workspace.Id)
            .Select(
                workspaceRows =>
                    ToDomain(
                        workspaceRows.First().Workspace,
                        [.. workspaceRows
                            .Where(
                                row => row.Membership is not null)
                            .Select(
                                row => row.Membership!)]))];
    }

    /// <summary>
    /// Updates a workspace using optimistic concurrency protection.
    /// </summary>
    /// <param name="workspace">
    /// The workspace snapshot containing the expected persisted revision.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the operation.
    /// </param>
    /// <returns>
    /// A task representing the asynchronous update operation.
    /// </returns>
    /// <remarks>
    /// This compatibility method delegates to
    /// <see cref="UpdateWithRevisionAsync"/> and discards the returned
    /// aggregate. Application mutation handlers must use
    /// <see cref="UpdateWithRevisionAsync"/> so the authoritative revision
    /// can be published to the active workspace registry.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The supplied workspace is temporary.
    /// </exception>
    public async Task UpdateAsync(
        Workspace workspace,
        CancellationToken cancellationToken = default)
    {
        _ = await UpdateWithRevisionAsync(
            workspace,
            cancellationToken);
    }

    /// <summary>
    /// Updates a persistent workspace using its expected revision and
    /// returns the aggregate containing the authoritative new revision.
    /// </summary>
    /// <param name="workspace">
    /// The workspace snapshot containing the expected persisted revision
    /// and intended aggregate state.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the operation.
    /// </param>
    /// <returns>
    /// A new workspace aggregate with its persisted revision advanced
    /// by exactly one.
    /// </returns>
    /// <remarks>
    /// The workspace row update and membership replacement are performed
    /// inside one SQLite transaction. The conditional update compares both
    /// workspace ID and expected revision. A failed comparison is classified
    /// while the transaction is still active.
    /// </remarks>
    /// <exception cref="InvalidOperationException">
    /// The supplied workspace is temporary.
    /// </exception>
    /// <exception cref="WorkspaceNotFoundException">
    /// The workspace no longer exists.
    /// </exception>
    /// <exception cref="WorkspaceConcurrencyConflictException">
    /// The persisted workspace revision differs from the supplied revision.
    /// </exception>
    /// <exception cref="OverflowException">
    /// The persisted revision cannot be incremented without overflowing.
    /// </exception>
    public async Task<Workspace> UpdateWithRevisionAsync(
        Workspace workspace,
        CancellationToken cancellationToken = default)
    {
        EnsurePersistentWorkspace(workspace);

        // Calculate the next revision before beginning any persistence changes.
        long nextRevision =
            checked(workspace.Revision + 1);

        await using var dbContext =
            await _dbContextFactory.CreateDbContextAsync(
                cancellationToken);

        await using var transaction =
            await dbContext.Database.BeginTransactionAsync(
                cancellationToken);

        // The revision predicate is the compare-and-swap boundary.
        // No workspace field is changed when the expected revision is stale.
        int updatedRows = await dbContext.Workspaces
            .Where(
                existing =>
                    existing.Id == workspace.Id &&
                    existing.Revision == workspace.Revision)
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(
                        existing => existing.Name,
                        workspace.Name)
                    .SetProperty(
                        existing => existing.Description,
                        workspace.Description)
                    .SetProperty(
                        existing => existing.Type,
                        (int)workspace.TypeOfWorkspace)
                    .SetProperty(
                        existing => existing.LastActiveDocumentId,
                        workspace.LastActiveDocumentId)
                    .SetProperty(
                        existing => existing.LastUpdated,
                        workspace.LastUpdated)
                    .SetProperty(
                        existing => existing.Revision,
                        nextRevision),
                cancellationToken);

        if (updatedRows == 0)
        {
            // Classify the failed compare-and-swap using current database state
            // while this transaction is still active.
            InvalidOperationException failure =
                await CreateWorkspaceRevisionFailureExceptionAsync(
                    dbContext,
                    workspace.Id,
                    workspace.Revision,
                    cancellationToken);

            throw failure;
        }

        // Replace the membership collection only after the workspace row has
        // passed the revision check. Both operations remain in this transaction.
        await dbContext.WorkspaceDocumentMemberships
            .Where(
                membership =>
                    membership.WorkspaceId == workspace.Id)
            .ExecuteDeleteAsync(cancellationToken);

        await dbContext.WorkspaceDocumentMemberships.AddRangeAsync(
            workspace.Memberships.Select(
                membership => new WorkspaceDocumentMembershipEntity
                {
                    WorkspaceId = workspace.Id,
                    DocumentId = membership.DocumentId,
                    Order = membership.Order
                }),
            cancellationToken);

        // SaveChanges and the row update must both succeed before the transaction
        // can publish the new aggregate state.
        await dbContext.SaveChangesAsync(
            cancellationToken);

        await transaction.CommitAsync(
            cancellationToken);

        return workspace.WithPersistedRevision(
            nextRevision);
    }

    /// <summary>
    /// Deletes a persistent workspace only when its persisted revision
    /// matches the supplied expected revision.
    /// </summary>
    /// <param name="workspaceId">
    /// The identifier of the workspace to delete.
    /// </param>
    /// <param name="expectedRevision">
    /// The revision carried by the workspace snapshot from which deletion
    /// was requested.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the operation.
    /// </param>
    /// <returns>
    /// A task representing the asynchronous deletion operation.
    /// </returns>
    /// <remarks>
    /// The conditional delete and conflict classification are performed
    /// within one SQLite transaction. The configured cascade relationship
    /// removes the workspace's memberships when deletion succeeds.
    /// </remarks>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The expected revision is negative.
    /// </exception>
    /// <exception cref="WorkspaceNotFoundException">
    /// The workspace no longer exists.
    /// </exception>
    /// <exception cref="WorkspaceConcurrencyConflictException">
    /// The workspace exists with a different persisted revision.
    /// </exception>
    public async Task DeleteAsync(
        Guid workspaceId,
        long expectedRevision,
        CancellationToken cancellationToken = default)
    {
        if (expectedRevision < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(expectedRevision),
                "Workspace revision cannot be negative.");
        }

        await using var dbContext =
            await _dbContextFactory.CreateDbContextAsync(
                cancellationToken);

        await using var transaction =
            await dbContext.Database.BeginTransactionAsync(
                cancellationToken);

        // The workspace can only be deleted when its current revision matches
        // the revision of the caller's aggregate snapshot.
        int deletedRows = await dbContext.Workspaces
            .Where(
                workspace =>
                    workspace.Id == workspaceId &&
                    workspace.Revision == expectedRevision)
            .ExecuteDeleteAsync(cancellationToken);

        if (deletedRows == 0)
        {
            // A missing workspace and a stale revision are different outcomes.
            InvalidOperationException failure =
                await CreateWorkspaceRevisionFailureExceptionAsync(
                    dbContext,
                    workspaceId,
                    expectedRevision,
                    cancellationToken);

            throw failure;
        }

        await transaction.CommitAsync(
            cancellationToken);
    }

    /// <summary>
    /// Removes a document from all persistent workspace memberships,
    /// clears matching last-active document references, and advances
    /// each affected workspace revision atomically.
    /// </summary>
    /// <param name="documentId">
    /// The identifier of the document being removed.
    /// </param>
    /// <param name="cancellationToken">
    /// A token used to cancel the cleanup operation.
    /// </param>
    /// <returns>
    /// A task representing the asynchronous cleanup operation.
    /// </returns>
    /// <remarks>
    /// Membership removal, last-active reference cleanup and revision
    /// advancement are committed in one transaction. Each affected workspace
    /// revision is incremented exactly once, including when both cleanup
    /// conditions apply to the same workspace.
    /// </remarks>
    public async Task RemoveDocumentFromAllWorkspacesAsync(
        Guid documentId,
        CancellationToken cancellationToken = default)
    {
        await using var dbContext =
            await _dbContextFactory.CreateDbContextAsync(
                cancellationToken);

        // Keep revision advancement, active-document cleanup, and
        // membership deletion within the same SQLite transaction.
        await using var transaction =
            await dbContext.Database.BeginTransactionAsync(
                cancellationToken);

        // A single OR predicate ensures that a workspace is updated
        // only once, even when both its membership and active-document
        // reference point to the document being removed.
        await dbContext.Workspaces
            .Where(
                workspace =>
                    workspace.LastActiveDocumentId == documentId ||
                    dbContext.WorkspaceDocumentMemberships.Any(
                        membership =>
                            membership.WorkspaceId == workspace.Id &&
                            membership.DocumentId == documentId))
            .ExecuteUpdateAsync(
                setters => setters
                    .SetProperty(
                        workspace => workspace.LastActiveDocumentId,
                        workspace =>
                            workspace.LastActiveDocumentId == documentId
                                ? (Guid?)null
                                : workspace.LastActiveDocumentId)
                    .SetProperty(
                        workspace => workspace.Revision,
                        workspace => workspace.Revision + 1),
                cancellationToken);

        await dbContext.WorkspaceDocumentMemberships
            .Where(
                membership =>
                    membership.DocumentId == documentId)
            .ExecuteDeleteAsync(
                cancellationToken);

        await transaction.CommitAsync(
            cancellationToken);
    }

    /// <summary>
    /// Creates the failure outcome for a rejected workspace mutation.
    /// </summary>
    /// <param name="dbContext">The context associated with the active mutation transaction.</param>
    /// <param name="workspaceId">The identifier of the workspace involved in the mutation.</param>
    /// <param name="expectedRevision">The revision supplied by the caller's workspace snapshot.</param>
    /// <param name="cancellationToken">The token used to cancel the database read.</param>
    /// <returns>
    /// A <see cref="WorkspaceNotFoundException"/> when the workspace no longer exists,
    /// or a <see cref="WorkspaceConcurrencyConflictException"/> when its persisted
    /// revision differs from the expected revision.
    /// </returns>
    /// <remarks>
    /// The current revision is read while the caller's mutation transaction remains active.
    /// </remarks>
    private static async Task<InvalidOperationException>
        CreateWorkspaceRevisionFailureExceptionAsync(
            DeskVaultDbContext dbContext,
            Guid workspaceId,
            long expectedRevision,
            CancellationToken cancellationToken)
    {
        // Distinguish a missing workspace from a stale revision while
        // the caller's mutation transaction is still active.
        long? currentRevision = await dbContext.Workspaces
            .AsNoTracking()
            .Where(
                workspace =>
                    workspace.Id == workspaceId)
            .Select(
                workspace =>
                    (long?)workspace.Revision)
            .SingleOrDefaultAsync(cancellationToken);

        if (!currentRevision.HasValue)
        {
            return new WorkspaceNotFoundException(
                workspaceId);
        }

        return new WorkspaceConcurrencyConflictException(
            workspaceId,
            expectedRevision,
            currentRevision.Value);
    }

    /// <summary>
    /// Ensures that the supplied workspace is persistent.
    /// </summary>
    /// <param name="workspace">The workspace to validate.</param>
    /// <exception cref="InvalidOperationException">The workspace is temporary.</exception>
    private static void EnsurePersistentWorkspace(
        Workspace workspace)
    {
        if (workspace.TypeOfWorkspace != WorkspaceType.Persistent)
        {
            throw new InvalidOperationException(
                "Only persistent workspaces can be persisted.");
        }
    }

    /// <summary>
    /// Maps a domain workspace aggregate to its persistence entity.
    /// </summary>
    /// <param name="workspace">The domain workspace to map.</param>
    /// <returns>
    /// A persistence entity containing the workspace metadata and current revision.
    /// </returns>
    private static WorkspaceEntity ToEntity(
        Workspace workspace)
    {
        return new WorkspaceEntity
        {
            Id = workspace.Id,
            Name = workspace.Name,
            Description = workspace.Description,
            Type = (int)workspace.TypeOfWorkspace,
            LastActiveDocumentId =
                workspace.LastActiveDocumentId,
            LastUpdated = workspace.LastUpdated,
            Revision = workspace.Revision
        };
    }

    /// <summary>
    /// Reconstructs a workspace aggregate from its persistence entity and memberships.
    /// </summary>
    /// <param name="workspace">The persisted workspace metadata and revision.</param>
    /// <param name="memberships">The persisted document memberships to restore.</param>
    /// <returns>
    /// A domain workspace aggregate containing the persisted state and revision.
    /// </returns>
    /// <remarks>
    /// Preserves the loaded revision so subsequent mutations compare against the
    /// exact workspace snapshot read from persistence.
    /// </remarks>
    private static Workspace ToDomain(
        WorkspaceEntity workspace,
        IReadOnlyCollection<WorkspaceDocumentMembershipEntity>
            memberships)
    {
        var domainMemberships = memberships
            .Select(
                membership =>
                    WorkspaceDocumentMembership.Create(
                        membership.DocumentId,
                        membership.Order))
            .ToList();

        // Preserve the persisted revision so later mutations compare against
        // the exact workspace snapshot that was loaded.
        return Workspace.Restore(
            workspace.Id,
            workspace.Name,
            workspace.Description,
            (WorkspaceType)workspace.Type,
            domainMemberships,
            workspace.LastActiveDocumentId,
            workspace.LastUpdated,
            workspace.Revision);
    }
}
