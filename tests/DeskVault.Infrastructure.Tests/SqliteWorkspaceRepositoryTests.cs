using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Domain.Documents;
using DeskVault.Domain.Workspaces;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Persistence.Entities;
using DeskVault.Infrastructure.Repositories;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Contains integration tests for SQLite workspace repository operations.
/// </summary>
/// <remarks>
/// These tests verify workspace persistence, aggregate restoration,
/// document membership management and query execution behaviour.
/// They use an in-memory SQLite database to exercise the actual
/// Entity Framework Core persistence implementation.
/// </remarks>
public sealed class SqliteWorkspaceRepositoryTests
{
    /// <summary>
    /// Verifies that adding an empty persistent workspace persists
    /// and restores its expected initial state.
    /// </summary>
    [Fact]
    public async Task AddAsync_WhenWorkspaceIsEmpty_PersistsAndRestoresWorkspace()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        // Act
        await repository.AddAsync(
            workspace,
            TestContext.Current.CancellationToken);

        Workspace? result =
            await repository.GetByIdAsync(
                workspace.Id,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(workspace.Id, result.Id);
        Assert.Equal(workspace.Name, result.Name);

        Assert.Equal(
            workspace.TypeOfWorkspace,
            result.TypeOfWorkspace);

        Assert.Empty(result.Memberships);

        // Newly persisted workspaces must retain their initial revision.
        Assert.Equal(0L, result.Revision);

        Assert.Null(result.LastActiveDocumentId);
    }

    /// <summary>
    /// Verifies that adding a workspace with documents persists
    /// its memberships and their ordering.
    /// </summary>
    [Fact]
    public async Task AddAsync_WhenWorkspaceHasDocuments_PersistsMembershipsAndOrder()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document firstDocument =
            CreateDocument();

        Document secondDocument =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            firstDocument);

        await AddDocumentAsync(
            connection,
            secondDocument);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        workspace.AddDocument(firstDocument.Id);
        workspace.AddDocument(secondDocument.Id);

        // Act
        await repository.AddAsync(
            workspace,
            TestContext.Current.CancellationToken);

        Workspace? result =
            await repository.GetByIdAsync(
                workspace.Id,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);

        Assert.Collection(
            result.Memberships,
            firstMembership =>
            {
                Assert.Equal(
                    firstDocument.Id,
                    firstMembership.DocumentId);

                Assert.Equal(
                    0,
                    firstMembership.Order);
            },
            secondMembership =>
            {
                Assert.Equal(
                    secondDocument.Id,
                    secondMembership.DocumentId);

                Assert.Equal(
                    1,
                    secondMembership.Order);
            });
    }

    /// <summary>
    /// Verifies that the same document can belong to multiple workspaces
    /// and that both workspace memberships are persisted independently.
    /// </summary>
    [Fact]
    public async Task AddAsync_WhenSameDocumentBelongsToMultipleWorkspaces_PersistsBothMemberships()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document document =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            document);

        Workspace firstWorkspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        Workspace secondWorkspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Writing");

        firstWorkspace.AddDocument(document.Id);
        secondWorkspace.AddDocument(document.Id);

        // Act
        await repository.AddAsync(
            firstWorkspace,
            TestContext.Current.CancellationToken);

        await repository.AddAsync(
            secondWorkspace,
            TestContext.Current.CancellationToken);

        Workspace? firstResult =
            await repository.GetByIdAsync(
                firstWorkspace.Id,
                TestContext.Current.CancellationToken);

        Workspace? secondResult =
            await repository.GetByIdAsync(
                secondWorkspace.Id,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(firstResult);
        Assert.NotNull(secondResult);

        Assert.Contains(
            firstResult.Memberships,
            membership =>
                membership.DocumentId == document.Id);

        Assert.Contains(
            secondResult.Memberships,
            membership =>
                membership.DocumentId == document.Id);
    }

    /// <summary>
    /// Verifies that a workspace's last active document is persisted
    /// and restored correctly.
    /// </summary>
    [Fact]
    public async Task AddAsync_WhenWorkspaceHasLastActiveDocument_PersistsLastActiveDocument()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document document =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            document);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        workspace.AddDocument(document.Id);
        workspace.SetLastActiveDocument(document.Id);

        // Act
        await repository.AddAsync(
            workspace,
            TestContext.Current.CancellationToken);

        Workspace? result =
            await repository.GetByIdAsync(
                workspace.Id,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);

        Assert.Equal(
            document.Id,
            result.LastActiveDocumentId);
    }

    /// <summary>
    /// Verifies that attempting to persist a temporary workspace is rejected
    /// without creating workspace or membership records.
    /// </summary>
    [Fact]
    public async Task AddAsync_WhenWorkspaceIsTemporary_RejectsPersistence()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Workspace workspace =
            Workspace.CreateTemporary(
                Guid.NewGuid());

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            () =>
                repository.AddAsync(
                    workspace,
                    TestContext.Current.CancellationToken));

        await using var context =
            CreateContext(connection);

        // Assert
        Assert.False(
            await context.Workspaces.AnyAsync(
                existing =>
                    existing.Id == workspace.Id,
                cancellationToken: TestContext.Current.CancellationToken));

        Assert.False(
            await context.WorkspaceDocumentMemberships.AnyAsync(
                membership =>
                    membership.WorkspaceId == workspace.Id,
                cancellationToken: TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that updating a workspace persists its changed name,
    /// document memberships and last active document.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_WhenWorkspaceChanges_PersistsNameMembershipsAndLastActiveDocument()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document firstDocument =
            CreateDocument();

        Document secondDocument =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            firstDocument);

        await AddDocumentAsync(
            connection,
            secondDocument);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Original");

        workspace.AddDocument(firstDocument.Id);

        await repository.AddAsync(
            workspace,
            TestContext.Current.CancellationToken);

        // Act
        workspace.Rename("Renamed");
        workspace.AddDocument(secondDocument.Id);
        workspace.SetLastActiveDocument(secondDocument.Id);

        Workspace persistedWorkspace =
            await repository.UpdateWithRevisionAsync(
                workspace,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            1L,
            persistedWorkspace.Revision);

        Workspace? result =
            await repository.GetByIdAsync(
                workspace.Id,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(1L, result.Revision);
        Assert.Equal("Renamed", result.Name);

        Assert.Collection(
            result.Memberships,
            firstMembership =>
            {
                Assert.Equal(
                    firstDocument.Id,
                    firstMembership.DocumentId);

                Assert.Equal(
                    0,
                    firstMembership.Order);
            },
            secondMembership =>
            {
                Assert.Equal(
                    secondDocument.Id,
                    secondMembership.DocumentId);

                Assert.Equal(
                    1,
                    secondMembership.Order);
            });

        Assert.Equal(
            secondDocument.Id,
            result.LastActiveDocumentId);
    }

    /// <summary>
    /// Verifies that attempting to update a persistent workspace using
    /// a temporary workspace instance is rejected without modifying
    /// the existing persistent workspace.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_WhenWorkspaceIsTemporary_RejectsPersistenceAndPreservesExistingWorkspace()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document document =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            document);

        Guid workspaceId =
            Guid.NewGuid();

        Workspace persistentWorkspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Original");

        persistentWorkspace.AddDocument(document.Id);

        await repository.AddAsync(
            persistentWorkspace,
            TestContext.Current.CancellationToken);

        Workspace temporaryWorkspace =
            Workspace.CreateTemporary(
                workspaceId);

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            () =>
                repository.UpdateAsync(
                    temporaryWorkspace,
                    TestContext.Current.CancellationToken));

        Workspace? result =
            await repository.GetByIdAsync(
                workspaceId,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);

        Assert.Equal(
            "Original",
            result.Name);

        Assert.Equal(
            WorkspaceType.Persistent,
            result.TypeOfWorkspace);

        Assert.Contains(
            result.Memberships,
            membership =>
                membership.DocumentId == document.Id);
    }

    /// <summary>
    /// Verifies that removing a document from a workspace removes
    /// only its membership and preserves the document record.
    /// </summary>
    [Fact]
    public async Task UpdateAsync_WhenDocumentIsRemovedFromWorkspace_RemovesOnlyMembership()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document document =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            document);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        workspace.AddDocument(document.Id);

        await repository.AddAsync(
            workspace,
            TestContext.Current.CancellationToken);

        // Act
        workspace.RemoveDocument(document.Id);

        await repository.UpdateAsync(
            workspace,
            TestContext.Current.CancellationToken);

        Workspace? workspaceResult =
            await repository.GetByIdAsync(
                workspace.Id,
                TestContext.Current.CancellationToken);

        Document? documentResult =
            await GetDocumentAsync(
                connection,
                document.Id);

        // Assert
        Assert.NotNull(workspaceResult);
        Assert.Empty(workspaceResult.Memberships);
        Assert.NotNull(documentResult);
    }

    /// <summary>
    /// Verifies that deleting a workspace removes its memberships
    /// while preserving the associated document records.
    /// </summary>
    [Fact]
    public async Task DeleteAsync_WhenWorkspaceExists_RemovesWorkspaceAndMembershipsButPreservesDocuments()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document document =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            document);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        workspace.AddDocument(document.Id);

        await repository.AddAsync(
            workspace,
            TestContext.Current.CancellationToken);

        // Act
        await repository.DeleteAsync(
            workspace.Id,
            workspace.Revision,
            TestContext.Current.CancellationToken);

        Workspace? workspaceResult =
            await repository.GetByIdAsync(
                workspace.Id,
                TestContext.Current.CancellationToken);

        Document? documentResult =
            await GetDocumentAsync(
                connection,
                document.Id);

        // Assert
        Assert.Null(workspaceResult);
        Assert.NotNull(documentResult);
    }

    /// <summary>
    /// Verifies that deleting a document through the database removes
    /// its workspace memberships while preserving the workspace.
    /// </summary>
    [Fact]
    public async Task DeleteDocument_WhenDocumentHasWorkspaceMembership_RemovesMembershipsButPreservesWorkspace()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document document =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            document);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        workspace.AddDocument(document.Id);

        await repository.AddAsync(
            workspace,
            TestContext.Current.CancellationToken);

        // Act
        await DeleteDocumentAsync(
            connection,
            document.Id);

        Workspace? result =
            await repository.GetByIdAsync(
                workspace.Id,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);
        Assert.Empty(result.Memberships);
    }

    /// <summary>
    /// Verifies that document removal deletes the matching memberships
    /// and advances each affected workspace revision exactly once.
    /// </summary>
    [Fact]
    public async Task RemoveDocumentFromAllWorkspacesAsync_WhenDocumentBelongsToMultipleWorkspaces_RemovesMembershipsAndAdvancesEachAffectedRevisionOnce()
    {
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document firstDocument =
            CreateDocument();

        Document secondDocument =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            firstDocument);

        await AddDocumentAsync(
            connection,
            secondDocument);

        Workspace firstWorkspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        Workspace secondWorkspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Writing");

        Workspace unaffectedWorkspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Archive");

        firstWorkspace.AddDocument(firstDocument.Id);
        firstWorkspace.AddDocument(secondDocument.Id);
        firstWorkspace.SetLastActiveDocument(firstDocument.Id);

        secondWorkspace.AddDocument(firstDocument.Id);
        secondWorkspace.SetLastActiveDocument(firstDocument.Id);

        unaffectedWorkspace.AddDocument(secondDocument.Id);

        await repository.AddAsync(
            firstWorkspace,
            TestContext.Current.CancellationToken);

        await repository.AddAsync(
            secondWorkspace,
            TestContext.Current.CancellationToken);

        await repository.AddAsync(
            unaffectedWorkspace,
            TestContext.Current.CancellationToken);

        await repository.RemoveDocumentFromAllWorkspacesAsync(
            firstDocument.Id,
            TestContext.Current.CancellationToken);

        Workspace? firstResult =
            await repository.GetByIdAsync(
                firstWorkspace.Id,
                TestContext.Current.CancellationToken);

        Workspace? secondResult =
            await repository.GetByIdAsync(
                secondWorkspace.Id,
                TestContext.Current.CancellationToken);

        Workspace? unaffectedResult =
            await repository.GetByIdAsync(
                unaffectedWorkspace.Id,
                TestContext.Current.CancellationToken);

        Assert.NotNull(firstResult);
        Assert.NotNull(secondResult);
        Assert.NotNull(unaffectedResult);

        // The first workspace retains its unrelated membership.
        Assert.Contains(
            firstResult.Memberships,
            membership =>
                membership.DocumentId == secondDocument.Id);

        Assert.DoesNotContain(
            firstResult.Memberships,
            membership =>
                membership.DocumentId == firstDocument.Id);

        // The second workspace loses the removed document membership.
        Assert.DoesNotContain(
            secondResult.Memberships,
            membership =>
                membership.DocumentId == firstDocument.Id);

        // Both affected workspaces have their last-active reference cleared.
        Assert.Null(firstResult.LastActiveDocumentId);
        Assert.Null(secondResult.LastActiveDocumentId);

        // Each affected aggregate advances exactly once, including when
        // membership and last-active reference both matched the document.
        Assert.Equal(1L, firstResult.Revision);
        Assert.Equal(1L, secondResult.Revision);

        // A workspace unrelated to the removed document remains unchanged.
        Assert.Equal(0L, unaffectedResult.Revision);
        Assert.Contains(
            unaffectedResult.Memberships,
            membership =>
                membership.DocumentId == secondDocument.Id);

        Document? firstDocumentResult =
            await GetDocumentAsync(
                connection,
                firstDocument.Id);

        Document? secondDocumentResult =
            await GetDocumentAsync(
                connection,
                secondDocument.Id);

        // Workspace cleanup does not itself delete document metadata.
        Assert.NotNull(firstDocumentResult);
        Assert.NotNull(secondDocumentResult);
    }

    /// <summary>
    /// Verifies that a workspace is still revised when only its
    /// last-active document reference points to the removed document.
    /// </summary>
    [Fact]
    public async Task RemoveDocumentFromAllWorkspacesAsync_WhenOnlyLastActiveReferenceMatches_ClearsReferenceAndAdvancesRevision()
    {
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document removedDocument =
            CreateDocument();

        Document retainedDocument =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            removedDocument);

        await AddDocumentAsync(
            connection,
            retainedDocument);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        workspace.AddDocument(removedDocument.Id);
        workspace.AddDocument(retainedDocument.Id);
        workspace.SetLastActiveDocument(removedDocument.Id);

        await repository.AddAsync(
            workspace,
            TestContext.Current.CancellationToken);

        // Simulate a persisted state where membership cleanup has already
        // happened but the last-active reference still requires cleanup.
        await using (var dbContext = CreateContext(connection))
        {
            int deletedMemberships =
                await dbContext.WorkspaceDocumentMemberships
                    .Where(
                        membership =>
                            membership.WorkspaceId == workspace.Id &&
                            membership.DocumentId == removedDocument.Id)
                    .ExecuteDeleteAsync(
                        TestContext.Current.CancellationToken);

            Assert.Equal(1, deletedMemberships);
        }

        await repository.RemoveDocumentFromAllWorkspacesAsync(
            removedDocument.Id,
            TestContext.Current.CancellationToken);

        Workspace? result =
            await repository.GetByIdAsync(
                workspace.Id,
                TestContext.Current.CancellationToken);

        Assert.NotNull(result);

        Assert.Null(result.LastActiveDocumentId);
        Assert.Equal(1L, result.Revision);

        Assert.Single(result.Memberships);
        Assert.Contains(
            result.Memberships,
            membership =>
                membership.DocumentId == retainedDocument.Id);
    }

    /// <summary>
    /// Verifies that a workspace snapshot loaded before document removal
    /// cannot restore the removed membership through a stale update.
    /// </summary>
    [Fact]
    public async Task RemoveDocumentFromAllWorkspacesAsync_WhenWorkspaceSnapshotIsStale_RejectsSubsequentUpdate()
    {
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document document =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            document);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        workspace.AddDocument(document.Id);
        workspace.SetLastActiveDocument(document.Id);

        await repository.AddAsync(
            workspace,
            TestContext.Current.CancellationToken);

        Workspace? staleSnapshot =
            await repository.GetByIdAsync(
                workspace.Id,
                TestContext.Current.CancellationToken);

        Assert.NotNull(staleSnapshot);
        Assert.Equal(0L, staleSnapshot.Revision);

        await repository.RemoveDocumentFromAllWorkspacesAsync(
            document.Id,
            TestContext.Current.CancellationToken);

        // Change the old in-memory snapshot to demonstrate that its
        // subsequent aggregate replacement must be rejected.
        staleSnapshot.Rename("Stale Snapshot");

        WorkspaceConcurrencyConflictException exception =
            await Assert.ThrowsAsync<WorkspaceConcurrencyConflictException>(
                () => repository.UpdateWithRevisionAsync(
                    staleSnapshot,
                    TestContext.Current.CancellationToken));

        Assert.Equal(0L, exception.ExpectedRevision);
        Assert.Equal(1L, exception.CurrentRevision);

        Workspace? currentWorkspace =
            await repository.GetByIdAsync(
                workspace.Id,
                TestContext.Current.CancellationToken);

        Assert.NotNull(currentWorkspace);

        // The authoritative state remains intact after stale-update rejection.
        Assert.Equal("Research", currentWorkspace.Name);
        Assert.Empty(currentWorkspace.Memberships);
        Assert.Null(currentWorkspace.LastActiveDocumentId);
        Assert.Equal(1L, currentWorkspace.Revision);
    }

    /// <summary>
    /// Verifies that retrieving all workspaces restores their memberships
    /// and persisted revisions using a single database reader command.
    /// </summary>
    [Fact]
    public async Task GetAllAsync_WhenMultipleWorkspacesExist_ReturnsAllWorkspacesWithMemberships()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var commandInterceptor =
            new ReaderCommandCountingInterceptor();

        var repository =
            CreateRepository(
                connection,
                commandInterceptor);

        Document firstDocument =
            CreateDocument();

        Document secondDocument =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            firstDocument);

        await AddDocumentAsync(
            connection,
            secondDocument);

        Workspace firstWorkspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        Workspace secondWorkspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Writing");

        firstWorkspace.AddDocument(firstDocument.Id);
        secondWorkspace.AddDocument(secondDocument.Id);

        await repository.AddAsync(
            firstWorkspace,
            TestContext.Current.CancellationToken);

        await repository.AddAsync(
            secondWorkspace,
            TestContext.Current.CancellationToken);

        // Exclude setup queries from the count so that only GetAllAsync
        // contributes to the single-query assertion.
        commandInterceptor.Reset();

        // Act
        IReadOnlyList<Workspace> results =
            await repository.GetAllAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            1,
            commandInterceptor.ReaderCommandCount);

        Assert.Equal(
            2,
            results.Count);

        // Each newly persisted workspace must be restored with revision zero.
        Assert.All(
            results,
            workspace =>
                Assert.Equal(
                    0L,
                    workspace.Revision));

        Workspace restoredFirst =
            Assert.Single(
                results,
                workspace =>
                    workspace.Id == firstWorkspace.Id);

        Workspace restoredSecond =
            Assert.Single(
                results,
                workspace =>
                    workspace.Id == secondWorkspace.Id);

        Assert.Contains(
            restoredFirst.Memberships,
            membership =>
                membership.DocumentId == firstDocument.Id);

        Assert.Contains(
            restoredSecond.Memberships,
            membership =>
                membership.DocumentId == secondDocument.Id);
    }

    /// <summary>
    /// Verifies that retrieving a workspace and its memberships uses one
    /// database reader command.
    /// </summary>
    [Fact]
    public async Task GetByIdAsync_WhenWorkspaceExists_UsesSingleQueryForAggregate()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var commandInterceptor =
            new ReaderCommandCountingInterceptor();

        var repository =
            CreateRepository(
                connection,
                commandInterceptor);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        await repository.AddAsync(
            workspace,
            TestContext.Current.CancellationToken);

        // Exclude the setup insert from the reader command count.
        commandInterceptor.Reset();

        // Act
        Workspace? result =
            await repository.GetByIdAsync(
                workspace.Id,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);

        Assert.Equal(
            workspace.Id,
            result.Id);

        Assert.Equal(
            0L,
            result.Revision);

        Assert.Equal(
            1,
            commandInterceptor.ReaderCommandCount);
    }

    /// <summary>
    /// Verifies that the database rejects a duplicate workspace membership
    /// even when the duplicate is inserted outside the repository.
    /// </summary>
    [Fact]
    public async Task AddAsync_WhenDuplicateMembershipExistsInDatabase_RejectsDuplicate()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document document =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            document);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        workspace.AddDocument(document.Id);

        await repository.AddAsync(
            workspace,
            TestContext.Current.CancellationToken);

        await using var context =
            CreateContext(connection);

        // Act and Assert
        // Attempt to insert the same membership directly so that the
        // database's unique membership constraint is exercised.
        await Assert.ThrowsAnyAsync<DbUpdateException>(
            async () =>
            {
                await context.WorkspaceDocumentMemberships.AddAsync(
                    new WorkspaceDocumentMembershipEntity
                    {
                        WorkspaceId = workspace.Id,
                        DocumentId = document.Id,
                        Order = 0
                    },
                    TestContext.Current.CancellationToken);

                await context.SaveChangesAsync(
                    TestContext.Current.CancellationToken);
            });
    }

    /// <summary>
    /// Verifies that an update derived from a stale workspace snapshot is
    /// rejected without overwriting newer workspace fields or memberships.
    /// </summary>
    [Fact]
    public async Task UpdateWithRevisionAsync_WhenSnapshotIsStale_RejectsUpdateWithoutChangingPersistedAggregate()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document firstDocument =
            CreateDocument();

        Document secondDocument =
            CreateDocument();

        Document staleDocument =
            CreateDocument();

        await AddDocumentAsync(connection, firstDocument);
        await AddDocumentAsync(connection, secondDocument);
        await AddDocumentAsync(connection, staleDocument);

        Workspace initialWorkspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Original");

        initialWorkspace.AddDocument(firstDocument.Id);

        await repository.AddAsync(
            initialWorkspace,
            TestContext.Current.CancellationToken);

        Workspace staleSnapshot =
            (await repository.GetByIdAsync(
                initialWorkspace.Id,
                TestContext.Current.CancellationToken))!;

        Workspace currentSnapshot =
            (await repository.GetByIdAsync(
                initialWorkspace.Id,
                TestContext.Current.CancellationToken))!;

        // Act
        currentSnapshot.Rename("Current");
        currentSnapshot.AddDocument(secondDocument.Id);

        Workspace updatedWorkspace =
            await repository.UpdateWithRevisionAsync(
                currentSnapshot,
                TestContext.Current.CancellationToken);

        staleSnapshot.Rename("Stale");
        staleSnapshot.AddDocument(staleDocument.Id);

        WorkspaceConcurrencyConflictException exception =
            await Assert.ThrowsAsync<WorkspaceConcurrencyConflictException>(
                () =>
                    repository.UpdateWithRevisionAsync(
                        staleSnapshot,
                        TestContext.Current.CancellationToken));

        Workspace? finalWorkspace =
            await repository.GetByIdAsync(
                initialWorkspace.Id,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            1L,
            updatedWorkspace.Revision);

        Assert.Equal(
            0L,
            exception.ExpectedRevision);

        Assert.Equal(
            1L,
            exception.CurrentRevision);

        Assert.NotNull(finalWorkspace);

        Assert.Equal(
            "Current",
            finalWorkspace.Name);

        Assert.Equal(
            1L,
            finalWorkspace.Revision);

        Assert.Contains(
            finalWorkspace.Memberships,
            membership =>
                membership.DocumentId == firstDocument.Id);

        Assert.Contains(
            finalWorkspace.Memberships,
            membership =>
                membership.DocumentId == secondDocument.Id);

        // The rejected snapshot must not restore or add its stale membership.
        Assert.DoesNotContain(
            finalWorkspace.Memberships,
            membership =>
                membership.DocumentId == staleDocument.Id);
    }

    /// <summary>
    /// Verifies that a membership persistence failure rolls back the workspace
    /// field update and revision advancement in the same transaction.
    /// </summary>
    [Fact]
    public async Task UpdateWithRevisionAsync_WhenMembershipPersistenceFails_RollsBackWorkspaceAndRevision()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document existingDocument =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            existingDocument);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Original");

        workspace.AddDocument(existingDocument.Id);

        await repository.AddAsync(
            workspace,
            TestContext.Current.CancellationToken);

        Guid missingDocumentId =
            Guid.NewGuid();

        workspace.Rename("Uncommitted");
        workspace.AddDocument(missingDocumentId);

        // Act
        // The missing document violates the membership foreign-key constraint.
        await Assert.ThrowsAnyAsync<DbUpdateException>(
            () =>
                repository.UpdateWithRevisionAsync(
                    workspace,
                    TestContext.Current.CancellationToken));

        Workspace? result =
            await repository.GetByIdAsync(
                workspace.Id,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(result);

        Assert.Equal(
            "Original",
            result.Name);

        Assert.Equal(
            0L,
            result.Revision);

        var membership = Assert.Single(result.Memberships);

        Assert.Equal(
            existingDocument.Id,
            membership.DocumentId);

        Assert.Equal(
            0,
            membership.Order);
    }

    /// <summary>
    /// Verifies that updating a workspace that no longer exists produces
    /// a missing-workspace outcome rather than a revision conflict.
    /// </summary>
    [Fact]
    public async Task UpdateWithRevisionAsync_WhenWorkspaceDoesNotExist_ThrowsWorkspaceNotFoundException()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Missing workspace");

        // Act
        WorkspaceNotFoundException exception =
            await Assert.ThrowsAsync<WorkspaceNotFoundException>(
                () =>
                    repository.UpdateWithRevisionAsync(
                        workspace,
                        TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            workspace.Id,
            exception.WorkspaceId);
    }

    /// <summary>
    /// Verifies that deleting a workspace using a stale revision is rejected
    /// and leaves the newer persisted workspace intact.
    /// </summary>
    [Fact]
    public async Task DeleteAsync_WhenRevisionIsStale_RejectsDeletionAndPreservesWorkspace()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Document document =
            CreateDocument();

        await AddDocumentAsync(
            connection,
            document);

        Workspace initialWorkspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Original");

        initialWorkspace.AddDocument(document.Id);

        await repository.AddAsync(
            initialWorkspace,
            TestContext.Current.CancellationToken);

        Workspace staleSnapshot =
            (await repository.GetByIdAsync(
                initialWorkspace.Id,
                TestContext.Current.CancellationToken))!;

        Workspace currentSnapshot =
            (await repository.GetByIdAsync(
                initialWorkspace.Id,
                TestContext.Current.CancellationToken))!;

        currentSnapshot.Rename("Updated");

        Workspace updatedWorkspace =
            await repository.UpdateWithRevisionAsync(
                currentSnapshot,
                TestContext.Current.CancellationToken);

        // Act
        WorkspaceConcurrencyConflictException exception =
            await Assert.ThrowsAsync<WorkspaceConcurrencyConflictException>(
                () =>
                    repository.DeleteAsync(
                        staleSnapshot.Id,
                        staleSnapshot.Revision,
                        TestContext.Current.CancellationToken));

        Workspace? result =
            await repository.GetByIdAsync(
                initialWorkspace.Id,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            1L,
            updatedWorkspace.Revision);

        Assert.Equal(
            0L,
            exception.ExpectedRevision);

        Assert.Equal(
            1L,
            exception.CurrentRevision);

        Assert.NotNull(result);

        Assert.Equal(
            "Updated",
            result.Name);

        Assert.Equal(
            1L,
            result.Revision);

        Assert.Contains(
            result.Memberships,
            membership =>
                membership.DocumentId == document.Id);
    }

    /// <summary>
    /// Verifies that deleting a missing workspace produces a
    /// missing-workspace outcome rather than a concurrency conflict.
    /// </summary>
    [Fact]
    public async Task DeleteAsync_WhenWorkspaceDoesNotExist_ThrowsWorkspaceNotFoundException()
    {
        // Arrange
        await using SqliteConnection connection =
            CreateConnection();

        var repository =
            CreateRepository(connection);

        Guid workspaceId =
            Guid.NewGuid();

        // Act
        WorkspaceNotFoundException exception =
            await Assert.ThrowsAsync<WorkspaceNotFoundException>(
                () =>
                    repository.DeleteAsync(
                        workspaceId,
                        0,
                        TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            workspaceId,
            exception.WorkspaceId);
    }

    /// <summary>
    /// Creates a workspace repository using the supplied SQLite connection.
    /// </summary>
    /// <param name="connection">
    /// The SQLite connection shared by the test contexts.
    /// </param>
    /// <param name="interceptors">
    /// Optional EF Core interceptors used by the repository's contexts.
    /// </param>
    /// <returns>
    /// A repository configured to use the supplied connection and
    /// interceptors.
    /// </returns>
    private static SqliteWorkspaceRepository CreateRepository(
        SqliteConnection connection,
        params IInterceptor[] interceptors)
    {
        return new SqliteWorkspaceRepository(
            new TestDbContextFactory(
                connection,
                interceptors));
    }

    /// <summary>
    /// Creates a document with unique identifiers and test metadata.
    /// </summary>
    /// <returns>
    /// A new document domain object suitable for workspace persistence tests.
    /// </returns>
    private static Document CreateDocument()
    {
        return Document.Create(
            Guid.NewGuid(),
            "document.txt",
            "Test Document",
            $"sha256-test-hash-{Guid.NewGuid():N}",
            "document.dvault");
    }

    /// <summary>
    /// Inserts a document persistence record into the test database.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used by the test database.
    /// </param>
    /// <param name="document">
    /// The document whose persistence record must be inserted.
    /// </param>
    /// <returns>
    /// A task representing the asynchronous insert operation.
    /// </returns>
    private static async Task AddDocumentAsync(
        SqliteConnection connection,
        Document document)
    {
        await using var context =
            CreateContext(connection);

        await context.Documents.AddAsync(
            new DocumentEntity
            {
                Id = document.Id,
                FileName = document.FileName,
                DisplayName = document.DisplayName,
                Sha256Hash = document.Sha256Hash,
                ImportedAt = document.ImportedAt,
                Status = (int)document.Status,
                StoredFilePath = document.StoredFilePath,
                ProcessingGeneration =
                    document.ProcessingGeneration,
                LastSuccessfulProcessingGeneration =
                    document.LastSuccessfulProcessingGeneration
            });

        await context.SaveChangesAsync();
    }

    /// <summary>
    /// Retrieves a document persistence record and restores it as a
    /// domain document.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used by the test database.
    /// </param>
    /// <param name="documentId">
    /// The identifier of the document to retrieve.
    /// </param>
    /// <returns>
    /// The restored document, or <see langword="null"/> when the
    /// document does not exist.
    /// </returns>
    private static async Task<Document?> GetDocumentAsync(
        SqliteConnection connection,
        Guid documentId)
    {
        await using var context =
            CreateContext(connection);

        DocumentEntity? entity =
            await context.Documents
                .AsNoTracking()
                .FirstOrDefaultAsync(
                    document =>
                        document.Id == documentId);

        return entity is null
            ? null
            : Document.Restore(
                entity.Id,
                entity.FileName,
                entity.DisplayName,
                entity.Sha256Hash,
                entity.StoredFilePath,
                entity.ImportedAt,
                (DocumentStatus)entity.Status,
                entity.ProcessingGeneration,
                entity.LastSuccessfulProcessingGeneration);
    }

    /// <summary>
    /// Deletes a document persistence record directly from the test database.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection used by the test database.
    /// </param>
    /// <param name="documentId">
    /// The identifier of the document to delete.
    /// </param>
    /// <returns>
    /// A task representing the asynchronous deletion operation.
    /// </returns>
    private static async Task DeleteDocumentAsync(
        SqliteConnection connection,
        Guid documentId)
    {
        await using var context =
            CreateContext(connection);

        DocumentEntity entity =
            await context.Documents
                .FirstAsync(
                    document =>
                        document.Id == documentId);

        context.Documents.Remove(entity);

        await context.SaveChangesAsync();
    }

    /// <summary>
    /// Creates and initializes an open in-memory SQLite database connection.
    /// </summary>
    /// <returns>
    /// An open SQLite connection whose in-memory database can be shared
    /// by multiple contexts for the lifetime of the connection.
    /// </returns>
    private static SqliteConnection CreateConnection()
    {
        var connection =
            new SqliteConnection(
                "Data Source=:memory:");

        connection.Open();

        // The database exists only while this connection remains open.
        // Keep the connection alive for all contexts created by the test.
        using var context =
            CreateContext(connection);

        context.Database.EnsureCreated();

        return connection;
    }

    /// <summary>
    /// Creates a database context using the supplied SQLite connection.
    /// </summary>
    /// <param name="connection">
    /// The open SQLite connection.
    /// </param>
    /// <param name="interceptors">
    /// Optional EF Core interceptors to attach to the context.
    /// </param>
    /// <returns>
    /// A configured DeskVault database context.
    /// </returns>
    private static DeskVaultDbContext CreateContext(
        SqliteConnection connection,
        params IInterceptor[] interceptors)
    {
        var optionsBuilder =
            new DbContextOptionsBuilder<DeskVaultDbContext>()
                .UseSqlite(connection);

        if (interceptors.Length > 0)
        {
            optionsBuilder.AddInterceptors(interceptors);
        }

        return new DeskVaultDbContext(
            optionsBuilder.Options);
    }

    /// <summary>
    /// Creates test database contexts using a shared SQLite connection.
    /// </summary>
    /// <remarks>
    /// Sharing the connection allows separate repository and verification
    /// contexts to access the same in-memory database during a test.
    /// </remarks>
    private sealed class TestDbContextFactory
        : IDbContextFactory<DeskVaultDbContext>
    {
        /// <summary>
        /// Gets the SQLite connection shared by created contexts.
        /// </summary>
        private readonly SqliteConnection _connection;

        /// <summary>
        /// Gets the optional interceptors applied to created contexts.
        /// </summary>
        private readonly IInterceptor[] _interceptors;

        /// <summary>
        /// Initializes the factory with its connection and interceptors.
        /// </summary>
        /// <param name="connection">
        /// The open SQLite connection shared by test contexts.
        /// </param>
        /// <param name="interceptors">
        /// The interceptors applied to contexts created by this factory.
        /// </param>
        public TestDbContextFactory(
            SqliteConnection connection,
            IInterceptor[] interceptors)
        {
            _connection = connection;
            _interceptors = interceptors;
        }

        /// <summary>
        /// Creates a database context.
        /// </summary>
        /// <returns>
        /// A new context using the shared SQLite connection.
        /// </returns>
        public DeskVaultDbContext CreateDbContext()
        {
            return CreateContext();
        }

        /// <summary>
        /// Asynchronously creates a database context.
        /// </summary>
        /// <param name="cancellationToken">
        /// The token used to cancel context creation.
        /// </param>
        /// <returns>
        /// A task containing the created database context.
        /// </returns>
        public Task<DeskVaultDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(
                CreateContext());
        }

        /// <summary>
        /// Creates a context with the factory's configured connection
        /// and interceptors.
        /// </summary>
        /// <returns>
        /// A configured database context.
        /// </returns>
        private DeskVaultDbContext CreateContext()
        {
            return SqliteWorkspaceRepositoryTests.CreateContext(
                _connection,
                _interceptors);
        }
    }

    /// <summary>
    /// Counts database reader commands executed by EF Core.
    /// </summary>
    /// <remarks>
    /// This interceptor allows repository tests to verify that aggregate
    /// reads are performed using a single SQL statement.
    /// </remarks>
    private sealed class ReaderCommandCountingInterceptor
        : DbCommandInterceptor
    {
        /// <summary>
        /// Stores the number of reader commands observed by the interceptor.
        /// </summary>
        private int _readerCommandCount;

        /// <summary>
        /// Gets the number of reader commands observed so far.
        /// </summary>
        public int ReaderCommandCount =>
            Volatile.Read(ref _readerCommandCount);

        /// <summary>
        /// Resets the reader command count.
        /// </summary>
        public void Reset()
        {
            Interlocked.Exchange(
                ref _readerCommandCount,
                0);
        }

        /// <summary>
        /// Records a synchronous reader command.
        /// </summary>
        /// <param name="command">
        /// The database command being executed.
        /// </param>
        /// <param name="eventData">
        /// Contextual information about the command execution.
        /// </param>
        /// <param name="result">
        /// The interception result returned by any preceding interceptor.
        /// </param>
        /// <returns>
        /// The unchanged interception result.
        /// </returns>
        public override InterceptionResult<DbDataReader> ReaderExecuting(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result)
        {
            Interlocked.Increment(
                ref _readerCommandCount);

            return result;
        }

        /// <summary>
        /// Records an asynchronous reader command.
        /// </summary>
        /// <param name="command">
        /// The database command being executed.
        /// </param>
        /// <param name="eventData">
        /// Contextual information about the command execution.
        /// </param>
        /// <param name="result">
        /// The interception result returned by any preceding interceptor.
        /// </param>
        /// <param name="cancellationToken">
        /// The token used to cancel command execution.
        /// </param>
        /// <returns>
        /// A value task containing the unchanged interception result.
        /// </returns>
        public override ValueTask<InterceptionResult<DbDataReader>>
            ReaderExecutingAsync(
                DbCommand command,
                CommandEventData eventData,
                InterceptionResult<DbDataReader> result,
                CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(
                ref _readerCommandCount);

            return ValueTask.FromResult(result);
        }
    }
}
