using DeskVault.Domain.Workspaces;
using DeskVault.Infrastructure.Persistence.Context;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Contains integration tests for the workspace revision migration.
/// </summary>
/// <remarks>
/// These tests verify that the migration preserves existing workspace
/// data and establishes the expected database default for new workspaces.
/// </remarks>
public sealed class WorkspaceRevisionMigrationTests
{
    /// <summary>
    /// Identifies the latest migration before workspace revisions
    /// are introduced.
    /// </summary>
    private const string PreviousMigrationId =
        "20261007051818_PersistIndependentKnowledgeAvailability";

    /// <summary>
    /// Supplies a stable timestamp for workspace rows inserted directly
    /// into the SQLite database during migration testing.
    /// </summary>
    private const string WorkspaceLastUpdated =
        "2026-01-01T00:00:00.0000000+00:00";

    /// <summary>
    /// Verifies that existing workspace rows and newly inserted workspace
    /// rows receive revision zero after the revision migration is applied.
    /// </summary>
    [Fact]
    public async Task AddWorkspaceRevisionMigration_WhenWorkspaceRowsExist_DefaultsRevisionsToZero()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using SqliteConnection connection =
            new("Data Source=:memory:");

        await connection.OpenAsync(cancellationToken);

        DbContextOptions<DeskVaultDbContext> options =
            new DbContextOptionsBuilder<DeskVaultDbContext>()
                .UseSqlite(connection)
                .Options;

        await using var context =
            new DeskVaultDbContext(options);

        IMigrator migrator =
            context.GetService<IMigrator>();

        Guid existingWorkspaceId =
            Guid.NewGuid();

        Guid newWorkspaceId =
            Guid.NewGuid();

        // Act
        // Create the database at the migration immediately preceding
        // the addition of the workspace revision column.
        await migrator.MigrateAsync(
            PreviousMigrationId,
            cancellationToken);

        // Insert a workspace using the previous schema so that the
        // new migration must preserve and initialize this existing row.
        await InsertWorkspaceWithoutRevisionAsync(
            context,
            existingWorkspaceId,
            "Existing workspace",
            cancellationToken);

        // Apply the remaining migrations, including the new revision migration.
        await migrator.MigrateAsync(
            cancellationToken: cancellationToken);

        // Assert
        long existingWorkspaceRevision =
            await context.Workspaces
                .AsNoTracking()
                .Where(workspace =>
                    workspace.Id == existingWorkspaceId)
                .Select(workspace => workspace.Revision)
                .SingleAsync(cancellationToken);

        Assert.Equal(
            0L,
            existingWorkspaceRevision);

        // Verify the database default independently by inserting a new
        // workspace without specifying the Revision column.
        await InsertWorkspaceWithoutRevisionAsync(
            context,
            newWorkspaceId,
            "New workspace",
            cancellationToken);

        long newWorkspaceRevision =
            await context.Workspaces
                .AsNoTracking()
                .Where(workspace =>
                    workspace.Id == newWorkspaceId)
                .Select(workspace => workspace.Revision)
                .SingleAsync(cancellationToken);

        Assert.Equal(
            0L,
            newWorkspaceRevision);
    }

    /// <summary>
    /// Inserts a persistent workspace directly into the database without
    /// specifying the revision column.
    /// </summary>
    /// <param name="context">
    /// The database context used to execute the insert.
    /// </param>
    /// <param name="workspaceId">
    /// The identifier of the workspace to insert.
    /// </param>
    /// <param name="name">
    /// The name of the workspace to insert.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the database operation.
    /// </param>
    /// <returns>
    /// A task representing the database insert operation.
    /// </returns>
    private static Task<int> InsertWorkspaceWithoutRevisionAsync(
        DeskVaultDbContext context,
        Guid workspaceId,
        string name,
        CancellationToken cancellationToken)
    {
        return context.Database.ExecuteSqlInterpolatedAsync(
            $"""
            INSERT INTO "Workspaces"
                ("Id", "Name", "Type", "LastUpdated")
            VALUES
                (
                    {workspaceId},
                    {name},
                    {(int)WorkspaceType.Persistent},
                    {WorkspaceLastUpdated}
                );
            """,
            cancellationToken);
    }
}
