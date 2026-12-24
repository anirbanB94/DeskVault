using DeskVault.Infrastructure.Persistence.Entities;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace DeskVault.Infrastructure.Persistence.Context;

/// <summary>
/// Provides the Entity Framework Core persistence context for DeskVault
/// document, knowledge-availability, and workspace data.
/// </summary>
/// <remarks>
/// This context configures the Infrastructure persistence mappings and
/// exposes SQLite-specific scalar functions to EF Core queries.
/// SQLite functions are registered on the active database connection
/// because their registrations are connection-scoped.
/// </remarks>
public sealed class DeskVaultDbContext : DbContext
{
    /// <summary>
    /// Initializes a new instance of the <see cref="DeskVaultDbContext"/> class
    /// and registers the SQLite scalar functions required by persistence queries.
    /// </summary>
    /// <param name="options">
    /// The options used to configure the database provider and connection.
    /// </param>
    public DeskVaultDbContext(
        DbContextOptions<DeskVaultDbContext> options)
        : base(options)
    {
        if (Database.GetDbConnection() is SqliteConnection connection)
        {
            // SQLite user-defined functions must be registered on each
            // connection before queries that reference those functions execute.
            connection.CreateFunction<string, string, bool>(
                SqliteSearchFunctions.ContainsCanonicalizedFunctionName,
                SqliteSearchFunctions.ContainsCanonicalized,
                isDeterministic: true);

            connection.CreateFunction<
                long,
                Guid,
                Guid,
                int,
                string,
                string,
                bool>(
                SqliteDocumentChunkBackfillFunctions.IsLegacyChunkFunctionName,
                SqliteDocumentChunkBackfillFunctions.IsLegacyChunk,
                isDeterministic: true);
        }
    }

    /// <summary>
    /// Gets the persisted document metadata set.
    /// </summary>
    public DbSet<DocumentEntity> Documents =>
        Set<DocumentEntity>();

    /// <summary>
    /// Gets the persisted document knowledge-availability set.
    /// </summary>
    public DbSet<DocumentKnowledgeAvailabilityEntity>
        DocumentKnowledgeAvailabilities =>
        Set<DocumentKnowledgeAvailabilityEntity>();

    /// <summary>
    /// Gets the persisted document-chunk set.
    /// </summary>
    public DbSet<DocumentChunkEntity> DocumentChunks =>
        Set<DocumentChunkEntity>();

    /// <summary>
    /// Gets the persisted workspace set.
    /// </summary>
    public DbSet<WorkspaceEntity> Workspaces =>
        Set<WorkspaceEntity>();

    /// <summary>
    /// Gets the persisted workspace-to-document membership set.
    /// </summary>
    public DbSet<WorkspaceDocumentMembershipEntity> WorkspaceDocumentMemberships =>
        Set<WorkspaceDocumentMembershipEntity>();

    /// <summary>
    /// Configures the entity mappings and registers the SQLite scalar functions
    /// with EF Core so that they can be translated into database queries.
    /// </summary>
    /// <param name="modelBuilder">
    /// The model builder used to configure the persistence model.
    /// </param>
    protected override void OnModelCreating(
        ModelBuilder modelBuilder)
    {
        modelBuilder.ApplyConfigurationsFromAssembly(
            typeof(DeskVaultDbContext).Assembly);

        modelBuilder
            .HasDbFunction(
                typeof(SqliteSearchFunctions).GetMethod(
                    nameof(
                        SqliteSearchFunctions.ContainsCanonicalized),
                    [typeof(string), typeof(string)])!)
            .HasName(
                SqliteSearchFunctions.ContainsCanonicalizedFunctionName);

        modelBuilder
            .HasDbFunction(
                typeof(SqliteDocumentChunkBackfillFunctions).GetMethod(
                    nameof(
                        SqliteDocumentChunkBackfillFunctions.IsLegacyChunk),
                    [
                        typeof(long),
                        typeof(Guid),
                        typeof(Guid),
                        typeof(int),
                        typeof(string),
                        typeof(string)
                    ])!)
            .HasName(
                SqliteDocumentChunkBackfillFunctions.IsLegacyChunkFunctionName);

        base.OnModelCreating(modelBuilder);
    }
}
