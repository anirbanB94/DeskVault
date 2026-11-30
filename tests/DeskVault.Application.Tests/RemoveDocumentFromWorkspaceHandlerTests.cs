using DeskVault.Application.Interfaces;
using DeskVault.Application.Workspaces.Commands.RemoveDocumentFromWorkspace;
using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Domain.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies removal of document memberships from active workspaces,
/// including persistent revision handling and conflict behavior.
/// </summary>
public sealed class RemoveDocumentFromWorkspaceHandlerTests
{
    /// <summary>
    /// Verifies that removal returns WorkspaceNotFound when the workspace
    /// is not present in the active registry.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenWorkspaceIsNotActive_ReturnsWorkspaceNotFound()
    {
        // Arrange
        RemoveDocumentTestContext context = CreateContext();

        var command = new RemoveDocumentFromWorkspaceCommand(
            Guid.NewGuid(),
            Guid.NewGuid());

        // Act
        RemoveDocumentFromWorkspaceResult result =
            await context.Handler.HandleAsync(
                command,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            RemoveDocumentFromWorkspaceResultStatus.WorkspaceNotFound,
            result.Status);

        Assert.Null(result.Workspace);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that removal returns DocumentNotMember when the requested
    /// document is not part of the active workspace.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenDocumentIsNotMember_ReturnsDocumentNotMember()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        RemoveDocumentTestContext context =
            CreateContext(workspace);

        var command = new RemoveDocumentFromWorkspaceCommand(
            workspace.Id,
            Guid.NewGuid());

        // Act
        RemoveDocumentFromWorkspaceResult result =
            await context.Handler.HandleAsync(
                command,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            RemoveDocumentFromWorkspaceResultStatus.DocumentNotMember,
            result.Status);

        Assert.Same(workspace, result.Workspace);
        Assert.Empty(workspace.Memberships);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a temporary workspace removes the membership
    /// without invoking persistent workspace operations.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenRemovingFromTemporaryWorkspace_RemovesMembershipWithoutPersistence()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        Guid documentId = Guid.NewGuid();
        workspace.AddDocument(documentId);

        RemoveDocumentTestContext context =
            CreateContext(workspace);

        var command = new RemoveDocumentFromWorkspaceCommand(
            workspace.Id,
            documentId);

        // Act
        RemoveDocumentFromWorkspaceResult result =
            await context.Handler.HandleAsync(
                command,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            RemoveDocumentFromWorkspaceResultStatus.Success,
            result.Status);

        Assert.Same(workspace, result.Workspace);
        Assert.Empty(workspace.Memberships);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that removing the last active document from a temporary
    /// workspace also clears its last-active document reference.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenRemovingLastActiveDocument_ClearsLastActiveDocument()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        Guid documentId = Guid.NewGuid();

        workspace.AddDocument(documentId);
        workspace.SetLastActiveDocument(documentId);

        RemoveDocumentTestContext context =
            CreateContext(workspace);

        var command = new RemoveDocumentFromWorkspaceCommand(
            workspace.Id,
            documentId);

        // Act
        RemoveDocumentFromWorkspaceResult result =
            await context.Handler.HandleAsync(
                command,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            RemoveDocumentFromWorkspaceResultStatus.Success,
            result.Status);

        Assert.Same(workspace, result.Workspace);
        Assert.Empty(workspace.Memberships);
        Assert.Null(workspace.LastActiveDocumentId);
    }

    /// <summary>
    /// Verifies that a persistent workspace removal is conditionally
    /// persisted and publishes the repository-returned revision.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenRemovingFromPersistentWorkspace_PersistsAndReplacesActiveWorkspace()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Test Workspace");

        Guid documentToKeep = Guid.NewGuid();
        Guid documentToRemove = Guid.NewGuid();

        workspace.AddDocument(documentToKeep);
        workspace.AddDocument(documentToRemove);
        workspace.SetLastActiveDocument(documentToRemove);

        workspace =
            workspace.WithPersistedRevision(4L);

        RemoveDocumentTestContext context =
            CreateContext(workspace);

        Workspace? submittedWorkspace = null;

        context.WorkspaceRepository
            .Setup(
                repository => repository.UpdateWithRevisionAsync(
                    It.IsAny<Workspace>(),
                    It.IsAny<CancellationToken>()))
            .Callback<Workspace, CancellationToken>(
                (updatedWorkspace, _) =>
                    submittedWorkspace = updatedWorkspace)
            .ReturnsAsync(
                (Workspace updatedWorkspace, CancellationToken _) =>
                    updatedWorkspace.WithPersistedRevision(
                        checked(updatedWorkspace.Revision + 1)));

        var command = new RemoveDocumentFromWorkspaceCommand(
            workspace.Id,
            documentToRemove);

        // Act
        RemoveDocumentFromWorkspaceResult result =
            await context.Handler.HandleAsync(
                command,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            RemoveDocumentFromWorkspaceResultStatus.Success,
            result.Status);

        Assert.NotNull(result.Workspace);
        Assert.NotSame(workspace, result.Workspace);
        Assert.NotNull(submittedWorkspace);

        // The submitted aggregate retains the caller's expected revision.
        Assert.Equal(4L, submittedWorkspace.Revision);
        Assert.DoesNotContain(
            submittedWorkspace.Memberships,
            membership =>
                membership.DocumentId == documentToRemove);

        Assert.Null(submittedWorkspace.LastActiveDocumentId);

        // The returned aggregate contains the new authoritative revision.
        Assert.Equal(5L, result.Workspace.Revision);

        var item = Assert.Single(result.Workspace.Memberships);
        Assert.Equal(
            documentToKeep,
            item.DocumentId);
        Assert.Equal(
            0,
            result.Workspace.Memberships.Single().Order);
        Assert.Null(result.Workspace.LastActiveDocumentId);

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(result.Workspace),
            Times.Once);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.Is<Workspace>(
                    candidate =>
                        candidate.Id == workspace.Id &&
                        candidate.Revision == 4L &&
                        !candidate.Memberships.Any(
                            membership =>
                                membership.DocumentId == documentToRemove) &&
                        candidate.LastActiveDocumentId == null),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a stale persistent workspace removal propagates the
    /// concurrency conflict and does not publish the rejected aggregate.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenRevisionConflictOccurs_PropagatesConflictAndPreservesActiveWorkspace()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Test Workspace");

        Guid documentToKeep = Guid.NewGuid();
        Guid documentToRemove = Guid.NewGuid();

        workspace.AddDocument(documentToKeep);
        workspace.AddDocument(documentToRemove);
        workspace.SetLastActiveDocument(documentToRemove);

        workspace =
            workspace.WithPersistedRevision(4L);

        RemoveDocumentTestContext context =
            CreateContext(workspace);

        var conflict =
            new WorkspaceConcurrencyConflictException(
                workspace.Id,
                4L,
                5L);

        context.WorkspaceRepository
            .Setup(
                repository => repository.UpdateWithRevisionAsync(
                    It.IsAny<Workspace>(),
                    It.IsAny<CancellationToken>()))
            .ThrowsAsync(conflict);

        var command = new RemoveDocumentFromWorkspaceCommand(
            workspace.Id,
            documentToRemove);

        // Act
        WorkspaceConcurrencyConflictException exception =
            await Assert.ThrowsAsync<WorkspaceConcurrencyConflictException>(
                () => context.Handler.HandleAsync(
                    command,
                    TestContext.Current.CancellationToken));

        // Assert
        Assert.Same(conflict, exception);
        Assert.Equal(4L, exception.ExpectedRevision);
        Assert.Equal(5L, exception.CurrentRevision);

        // The original active snapshot remains unchanged.
        Assert.Equal(4L, workspace.Revision);
        Assert.Equal(2, workspace.Memberships.Count);
        Assert.Contains(
            workspace.Memberships,
            membership =>
                membership.DocumentId == documentToRemove);
        Assert.Equal(
            documentToRemove,
            workspace.LastActiveDocumentId);

        Assert.Same(
            workspace,
            context.ActiveWorkspaceRegistry.Object.Get(workspace.Id));

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.Is<Workspace>(
                    candidate =>
                        candidate.Id == workspace.Id &&
                        candidate.Revision == 4L &&
                        !candidate.Memberships.Any(
                            membership =>
                                membership.DocumentId == documentToRemove)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that an unexpected persistence failure does not mutate
    /// the original active workspace or replace its registry entry.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenPersistenceFails_DoesNotReplaceActiveWorkspace()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Test Workspace");

        Guid documentId = Guid.NewGuid();
        workspace.AddDocument(documentId);

        RemoveDocumentTestContext context =
            CreateContext(workspace);

        context.WorkspaceRepository
            .Setup(
                repository => repository.UpdateWithRevisionAsync(
                    It.IsAny<Workspace>(),
                    It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Persistence failed."));

        var command = new RemoveDocumentFromWorkspaceCommand(
            workspace.Id,
            documentId);

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => context.Handler.HandleAsync(
                command,
                TestContext.Current.CancellationToken));

        // Assert
        var item = Assert.Single(workspace.Memberships);
        Assert.Equal(
            documentId,
            item.DocumentId);

        Assert.Same(
            workspace,
            context.ActiveWorkspaceRegistry.Object.Get(workspace.Id));

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);
    }

    /// <summary>
    /// Creates a handler and its mocked dependencies for a workspace
    /// document-removal test.
    /// </summary>
    /// <param name="workspace">
    /// An optional workspace to expose through the active registry.
    /// </param>
    /// <returns>
    /// The handler and its mocked dependencies.
    /// </returns>
    private static RemoveDocumentTestContext CreateContext(
        Workspace? workspace = null)
    {
        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        if (workspace is not null)
        {
            activeWorkspaceRegistry
                .Setup(registry => registry.Get(workspace.Id))
                .Returns(workspace);
        }

        var handler = new RemoveDocumentFromWorkspaceHandler(
            workspaceRepository.Object,
            activeWorkspaceRegistry.Object,
            NullLogger<RemoveDocumentFromWorkspaceHandler>.Instance);

        return new RemoveDocumentTestContext(
            handler,
            workspaceRepository,
            activeWorkspaceRegistry);
    }

    /// <summary>
    /// Holds the handler and mocked dependencies shared by test cases.
    /// </summary>
    private sealed record RemoveDocumentTestContext(
        RemoveDocumentFromWorkspaceHandler Handler,
        Mock<IWorkspaceRepository> WorkspaceRepository,
        Mock<IActiveWorkspaceRegistry> ActiveWorkspaceRegistry);
}
