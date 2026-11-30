using DeskVault.Application.Interfaces;
using DeskVault.Application.Workspaces;
using DeskVault.Application.Workspaces.Commands.DeleteWorkspace;
using DeskVault.Domain.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Contains unit tests for the persistent and temporary workspace
/// deletion workflow.
/// </summary>
/// <remarks>
/// These tests verify repository deletion, active workspace registry
/// cleanup, optimistic concurrency revision propagation and failure
/// handling.
/// </remarks>
public sealed class DeleteWorkspaceHandlerTests
{
    /// <summary>
    /// Verifies that deleting a workspace that is not present in the
    /// active workspace registry returns a workspace-not-found result.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ReturnsWorkspaceNotFound_WhenWorkspaceIsNotActive()
    {
        // Arrange
        TestContext context = CreateContext();
        DeleteWorkspaceHandler handler = CreateHandler(context);

        Guid workspaceId = Guid.NewGuid();

        // Act
        DeleteWorkspaceResult result =
            await handler.HandleAsync(
                new DeleteWorkspaceCommand(workspaceId),
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            DeleteWorkspaceResultStatus.WorkspaceNotFound,
            result.Status);

        Assert.Null(result.Workspace);

        context.WorkspaceRepository.Verify(
            repository => repository.DeleteAsync(
                It.IsAny<Guid>(),
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that deleting a temporary workspace removes it from
    /// the active registry without invoking persistent deletion.
    /// </summary>
    [Fact]
    public async Task HandleAsync_DeletesTemporaryWorkspace_FromActiveRegistryOnly()
    {
        // Arrange
        TestContext context = CreateContext();

        Workspace workspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        context.ActiveWorkspaceRegistry.Add(workspace);

        DeleteWorkspaceHandler handler = CreateHandler(context);

        // Act
        DeleteWorkspaceResult result =
            await handler.HandleAsync(
                new DeleteWorkspaceCommand(workspace.Id),
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            DeleteWorkspaceResultStatus.Success,
            result.Status);

        Assert.Same(
            workspace,
            result.Workspace);

        Assert.Null(
            context.ActiveWorkspaceRegistry.Get(workspace.Id));

        // Temporary workspaces have no persisted row to delete.
        context.WorkspaceRepository.Verify(
            repository => repository.DeleteAsync(
                It.IsAny<Guid>(),
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that deleting a persistent workspace removes it from
    /// both the repository and the active workspace registry using
    /// the revision carried by the active workspace snapshot.
    /// </summary>
    [Fact]
    public async Task HandleAsync_DeletesPersistentWorkspace_FromRepositoryAndActiveRegistry()
    {
        // Arrange
        TestContext context = CreateContext();

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Persistent Workspace");

        context.ActiveWorkspaceRegistry.Add(workspace);

        DeleteWorkspaceHandler handler = CreateHandler(context);

        // Act
        DeleteWorkspaceResult result =
            await handler.HandleAsync(
                new DeleteWorkspaceCommand(workspace.Id),
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            DeleteWorkspaceResultStatus.Success,
            result.Status);

        Assert.Same(
            workspace,
            result.Workspace);

        // The expected revision must come from the workspace snapshot
        // used to initiate the deletion.
        context.WorkspaceRepository.Verify(
            repository => repository.DeleteAsync(
                workspace.Id,
                workspace.Revision,
                It.IsAny<CancellationToken>()),
            Times.Once);

        Assert.Null(
            context.ActiveWorkspaceRegistry.Get(workspace.Id));
    }

    /// <summary>
    /// Verifies that deleting one persistent workspace does not remove
    /// or otherwise modify another active workspace.
    /// </summary>
    [Fact]
    public async Task HandleAsync_DoesNotDeleteOtherActiveWorkspace()
    {
        // Arrange
        TestContext context = CreateContext();

        Workspace workspaceToDelete =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Workspace To Delete");

        Workspace remainingWorkspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Remaining Workspace");

        context.ActiveWorkspaceRegistry.Add(workspaceToDelete);
        context.ActiveWorkspaceRegistry.Add(remainingWorkspace);

        DeleteWorkspaceHandler handler = CreateHandler(context);

        // Act
        DeleteWorkspaceResult result =
            await handler.HandleAsync(
                new DeleteWorkspaceCommand(workspaceToDelete.Id),
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            DeleteWorkspaceResultStatus.Success,
            result.Status);

        Assert.Null(
            context.ActiveWorkspaceRegistry.Get(
                workspaceToDelete.Id));

        Assert.Same(
            remainingWorkspace,
            context.ActiveWorkspaceRegistry.Get(
                remainingWorkspace.Id));

        context.WorkspaceRepository.Verify(
            repository => repository.DeleteAsync(
                workspaceToDelete.Id,
                workspaceToDelete.Revision,
                It.IsAny<CancellationToken>()),
            Times.Once);

        // The deletion operation must not target any other active workspace.
        context.WorkspaceRepository.Verify(
            repository => repository.DeleteAsync(
                remainingWorkspace.Id,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a persistent workspace remains in the active registry
    /// when its repository deletion operation fails.
    /// </summary>
    [Fact]
    public async Task HandleAsync_DoesNotRemoveActiveWorkspace_WhenPersistentDeletionFails()
    {
        // Arrange
        TestContext context = CreateContext();

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Persistent Workspace");

        context.ActiveWorkspaceRegistry.Add(workspace);

        context.WorkspaceRepository
            .Setup(
                repository => repository.DeleteAsync(
                    workspace.Id,
                    workspace.Revision,
                    It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Persistence failed."));

        DeleteWorkspaceHandler handler = CreateHandler(context);

        // Act
        Task action() => handler.HandleAsync(
                new DeleteWorkspaceCommand(workspace.Id),
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        await Assert.ThrowsAsync<InvalidOperationException>(action);

        // Registry removal must happen only after persistent deletion succeeds.
        Assert.Same(
            workspace,
            context.ActiveWorkspaceRegistry.Get(workspace.Id));

        context.WorkspaceRepository.Verify(
            repository => repository.DeleteAsync(
                workspace.Id,
                workspace.Revision,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that deleting a persistent workspace with document
    /// memberships removes only workspace state and does not alter
    /// the membership collection returned in the deletion result.
    /// </summary>
    [Fact]
    public async Task HandleAsync_RemovesOnlyWorkspaceState_WhenPersistentWorkspaceHasMemberships()
    {
        // Arrange
        TestContext context = CreateContext();

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Workspace");

        workspace.AddDocument(Guid.NewGuid());
        workspace.AddDocument(Guid.NewGuid());

        context.ActiveWorkspaceRegistry.Add(workspace);

        DeleteWorkspaceHandler handler = CreateHandler(context);

        // Act
        DeleteWorkspaceResult result =
            await handler.HandleAsync(
                new DeleteWorkspaceCommand(workspace.Id),
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            DeleteWorkspaceResultStatus.Success,
            result.Status);

        Assert.Equal(
            2,
            result.Workspace!.Memberships.Count);

        Assert.Null(
            context.ActiveWorkspaceRegistry.Get(workspace.Id));

        context.WorkspaceRepository.Verify(
            repository => repository.DeleteAsync(
                workspace.Id,
                workspace.Revision,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Creates a delete handler using the dependencies from the supplied
    /// test context.
    /// </summary>
    /// <param name="context">
    /// The test context containing the repository mock and active registry.
    /// </param>
    /// <returns>
    /// A workspace deletion handler configured with the test dependencies.
    /// </returns>
    private static DeleteWorkspaceHandler CreateHandler(
        TestContext context)
    {
        return new DeleteWorkspaceHandler(
            context.WorkspaceRepository.Object,
            context.ActiveWorkspaceRegistry,
            NullLogger<DeleteWorkspaceHandler>.Instance);
    }

    /// <summary>
    /// Creates the dependencies required by the workspace deletion tests.
    /// </summary>
    /// <returns>
    /// A test context with a repository mock and an empty active workspace
    /// registry.
    /// </returns>
    private static TestContext CreateContext()
    {
        return new TestContext(
            new Mock<IWorkspaceRepository>(),
            new ActiveWorkspaceRegistry());
    }

    /// <summary>
    /// Holds the dependencies shared by workspace deletion tests.
    /// </summary>
    /// <param name="WorkspaceRepository">
    /// The mock workspace repository.
    /// </param>
    /// <param name="ActiveWorkspaceRegistry">
    /// The in-memory registry containing active workspaces.
    /// </param>
    private sealed record TestContext(
        Mock<IWorkspaceRepository> WorkspaceRepository,
        ActiveWorkspaceRegistry ActiveWorkspaceRegistry);
}
