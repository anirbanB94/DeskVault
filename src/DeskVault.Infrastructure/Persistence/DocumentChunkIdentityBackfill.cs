using DeskVault.Application.Documents.Chunking;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Persistence.Entities;
using Microsoft.EntityFrameworkCore;

namespace DeskVault.Infrastructure.Persistence;

/// <summary>
/// Replaces eligible historical document chunks with their stable
/// logical identities while preserving the existing transaction boundary.
/// </summary>
public sealed class DocumentChunkIdentityBackfill
{
    /// <summary>
    /// Defines the maximum number of identifiers included in a single
    /// SQLite query to remain below common parameter limits.
    /// </summary>
    private const int MaximumIdsPerQuery = 500;

    /// <summary>
    /// Creates database contexts for the canonical or restore-candidate vault.
    /// </summary>
    private readonly IDbContextFactory<DeskVaultDbContext> _dbContextFactory;

    /// <summary>
    /// Initializes the backfill component with the vault-scoped
    /// database context factory.
    /// </summary>
    /// <param name="dbContextFactory">
    /// The factory for canonical or restore-candidate database contexts.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="dbContextFactory"/> is <see langword="null"/>.
    /// </exception>
    public DocumentChunkIdentityBackfill(
        IDbContextFactory<DeskVaultDbContext> dbContextFactory)
    {
        ArgumentNullException.ThrowIfNull(dbContextFactory);

        _dbContextFactory = dbContextFactory;
    }

    /// <summary>
    /// Replaces only historical generation-zero chunks whose persisted
    /// logical identity or content hash is not canonical.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token used to cancel database access and transformation work.
    /// </param>
    /// <returns>
    /// A task representing the transactional backfill operation.
    /// </returns>
    public async Task BackfillAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using var dbContext =
            await _dbContextFactory.CreateDbContextAsync(
                cancellationToken);

        // Determine whether any row requires transformation before
        // materializing document-chunk entities.
        bool hasLegacyChunks =
            await dbContext.DocumentChunks
                .AsNoTracking()
                .AnyAsync(
                    chunk =>
                        SqliteDocumentChunkBackfillFunctions.IsLegacyChunk(
                            chunk.ProcessingGeneration,
                            chunk.Id,
                            chunk.DocumentId,
                            chunk.Order,
                            chunk.ContentHash,
                            chunk.Text),
                    cancellationToken);

        if (!hasLegacyChunks)
        {
            return;
        }

        // Retrieve only eligible legacy rows and the fields needed
        // to calculate their replacement identities and content hashes.
        List<LegacyChunkData> legacyChunks =
            await dbContext.DocumentChunks
                .AsNoTracking()
                .Where(
                    chunk =>
                        SqliteDocumentChunkBackfillFunctions.IsLegacyChunk(
                            chunk.ProcessingGeneration,
                            chunk.Id,
                            chunk.DocumentId,
                            chunk.Order,
                            chunk.ContentHash,
                            chunk.Text))
                .OrderBy(chunk => chunk.DocumentId)
                .ThenBy(chunk => chunk.Order)
                .Select(
                    chunk =>
                        new LegacyChunkData(
                            chunk.Id,
                            chunk.DocumentId,
                            chunk.Order,
                            chunk.Text))
                .ToListAsync(cancellationToken);

        if (legacyChunks.Count == 0)
        {
            return;
        }

        HashSet<Guid> legacyIds =
            [.. legacyChunks.Select(chunk => chunk.Id)];

        HashSet<Guid> uniqueTargetIds =
            [];

        List<Guid> targetIds =
            new(legacyChunks.Count);

        Dictionary<Guid, Guid> legacyChunkIdsByTargetId =
            new(legacyChunks.Count);

        foreach (LegacyChunkData chunk in legacyChunks)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Guid logicalId =
                DocumentChunkIdentity.CreateLogicalId(
                    chunk.DocumentId,
                    chunk.Order);

            if (!uniqueTargetIds.Add(logicalId))
            {
                throw new InvalidOperationException(
                    $"Multiple legacy chunks resolve to logical chunk identity '{logicalId}'.");
            }

            targetIds.Add(logicalId);

            legacyChunkIdsByTargetId.Add(
                logicalId,
                chunk.Id);
        }

        // Check persisted rows whose IDs could collide with calculated target
        // identities. Existing legacy rows scheduled for replacement are allowed
        // to reuse those identities because they will be deleted in this transaction.
        foreach (Guid[] targetIdBatch in
                 targetIds.Chunk(MaximumIdsPerQuery))
        {
            cancellationToken.ThrowIfCancellationRequested();

            List<Guid> matchingPersistedIds =
                await dbContext.DocumentChunks
                    .AsNoTracking()
                    .Where(
                        chunk =>
                            targetIdBatch.Contains(chunk.Id))
                    .Select(chunk => chunk.Id)
                    .ToListAsync(cancellationToken);

            foreach (Guid matchingPersistedId in matchingPersistedIds)
            {
                if (legacyIds.Contains(matchingPersistedId))
                {
                    continue;
                }

                Guid conflictingLegacyChunkId =
                    legacyChunkIdsByTargetId[matchingPersistedId];

                throw new InvalidOperationException(
                    $"Legacy chunk '{conflictingLegacyChunkId}' conflicts with existing canonical chunk identity '{matchingPersistedId}'.");
            }
        }

        await using var transaction =
            await dbContext.Database.BeginTransactionAsync(
                cancellationToken);

        // Delete only eligible legacy rows, using bounded ID batches.
        // All batches participate in the same transaction.
        foreach (Guid[] legacyIdBatch in
                 legacyIds.Chunk(MaximumIdsPerQuery))
        {
            cancellationToken.ThrowIfCancellationRequested();

            await dbContext.DocumentChunks
                .Where(
                    chunk =>
                        legacyIdBatch.Contains(chunk.Id))
                .ExecuteDeleteAsync(
                    cancellationToken);
        }

        foreach (LegacyChunkData chunk in legacyChunks)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await dbContext.DocumentChunks.AddAsync(
                new DocumentChunkEntity
                {
                    Id =
                        DocumentChunkIdentity.CreateLogicalId(
                            chunk.DocumentId,
                            chunk.Order),
                    DocumentId =
                        chunk.DocumentId,
                    Order =
                        chunk.Order,
                    Text =
                        chunk.Text,
                    ContentHash =
                        DocumentChunkIdentity.ComputeContentHash(
                            chunk.Text),
                    ProcessingGeneration = 0L,
                    SourceLocationStartLine = null,
                    SourceLocationEndLine = null
                },
                cancellationToken);
        }

        await dbContext.SaveChangesAsync(
            cancellationToken);

        cancellationToken.ThrowIfCancellationRequested();

        // Complete the transaction after the final cancellation check.
        // A late cancellation must not interrupt the commit operation.
        await transaction.CommitAsync(
            CancellationToken.None);
    }

    /// <summary>
    /// Holds only the persisted fields required to transform one eligible
    /// historical chunk after its legacy status has been determined by SQLite.
    /// </summary>
    /// <param name="Id">The persisted legacy row identity.</param>
    /// <param name="DocumentId">The source document identity.</param>
    /// <param name="Order">The original position within the document.</param>
    /// <param name="Text">The original persisted chunk text.</param>
    private sealed record LegacyChunkData(
        Guid Id,
        Guid DocumentId,
        int Order,
        string Text);
}
