using DeskVault.Application.Interfaces;
using DeskVault.Application.Workspaces;
using DeskVault.Application.Workspaces.Commands.RenameWorkspace;
using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Domain.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Covers persistent workspace renaming, preservation of workspace state and optimistic concurrency failures.
/// </summary>
public sealed class RenameWorkspaceHandlerTests
{
    /// <summary>
    /// Verifies that a workspace absent from the active registry cannot be renamed or persisted.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ReturnsWorkspaceNotFound_WhenWorkspaceIsNotActive()
    {
        var context = CreateContext();
        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new RenameWorkspaceCommand(
                Guid.NewGuid(),
                "Renamed Workspace"), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            RenameWorkspaceResultStatus.WorkspaceNotFound,
            result.Status);
        Assert.Null(result.Workspace);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that temporary workspaces are rejected without invoking persistent workspace updates.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ReturnsWorkspaceNotPersistent_WhenWorkspaceIsTemporary()
    {
        var context = CreateContext();
        var workspace = Workspace.CreateTemporary(Guid.NewGuid());

        context.ActiveWorkspaceRegistry.Add(workspace);

        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new RenameWorkspaceCommand(
                workspace.Id,
                "Renamed Workspace"), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            RenameWorkspaceResultStatus.WorkspaceNotPersistent,
            result.Status);
        Assert.Same(workspace, result.Workspace);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a blank replacement name is rejected without modifying the active workspace.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ReturnsNameRequired_WhenNameIsMissing()
    {
        var context = CreateContext();
        var workspace = Workspace.CreatePersistent(
            Guid.NewGuid(),
            "Original Workspace");

        context.ActiveWorkspaceRegistry.Add(workspace);

        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new RenameWorkspaceCommand(
                workspace.Id,
                "   "), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            RenameWorkspaceResultStatus.NameRequired,
            result.Status);
        Assert.Same(workspace, result.Workspace);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a persistent workspace is renamed using its expected revision and receives the committed revision.
    /// </summary>
    [Fact]
    public async Task HandleAsync_RenamesPersistentWorkspace()
    {
        var context = CreateContext();

        var workspace = Workspace.CreatePersistent(
            Guid.NewGuid(),
            "Original Workspace")
            .WithPersistedRevision(4L);

        context.ActiveWorkspaceRegistry.Add(workspace);

        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new RenameWorkspaceCommand(
                workspace.Id,
                "Renamed Workspace"), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            RenameWorkspaceResultStatus.Success,
            result.Status);

        Assert.NotNull(result.Workspace);
        Assert.Equal(
            workspace.Id,
            result.Workspace!.Id);
        Assert.Equal(
            "Renamed Workspace",
            result.Workspace.Name);
        Assert.Equal(
            WorkspaceType.Persistent,
            result.Workspace.TypeOfWorkspace);
        Assert.Equal(5L, result.Workspace.Revision);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.Is<Workspace>(
                    candidate =>
                        candidate.Id == workspace.Id &&
                        candidate.Revision == 4L &&
                        candidate.Name == "Renamed Workspace"),
                It.IsAny<CancellationToken>()),
            Times.Once);

        Assert.Same(
            result.Workspace,
            context.ActiveWorkspaceRegistry.Get(workspace.Id));
    }

    /// <summary>
    /// Verifies that renaming preserves membership identifiers, their order values and the last-active document.
    /// </summary>
    [Fact]
    public async Task HandleAsync_PreservesMembershipsAndLastActiveDocument()
    {
        var context = CreateContext();
        var workspace = Workspace.CreatePersistent(
            Guid.NewGuid(),
            "Original Workspace");

        var firstDocumentId = Guid.NewGuid();
        var secondDocumentId = Guid.NewGuid();
        var thirdDocumentId = Guid.NewGuid();

        workspace.AddDocument(firstDocumentId);
        workspace.AddDocument(secondDocumentId);
        workspace.AddDocument(thirdDocumentId);

        workspace.RemoveDocument(secondDocumentId);
        workspace.SetLastActiveDocument(thirdDocumentId);

        context.ActiveWorkspaceRegistry.Add(workspace);

        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new RenameWorkspaceCommand(
                workspace.Id,
                "Renamed Workspace"), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            RenameWorkspaceResultStatus.Success,
            result.Status);

        Assert.Equal(
            "Renamed Workspace",
            result.Workspace!.Name);

        Assert.Equal(
            [firstDocumentId, thirdDocumentId],
            result.Workspace.Memberships
                .OrderBy(membership => membership.Order)
                .Select(membership => membership.DocumentId));

        Assert.Equal(
            [0, 2],
            result.Workspace.Memberships
                .OrderBy(membership => membership.Order)
                .Select(membership => membership.Order));

        Assert.Equal(
            thirdDocumentId,
            result.Workspace.LastActiveDocumentId);
    }

    /// <summary>
    /// Verifies that a persistence failure leaves the original workspace name and registry entry unchanged.
    /// </summary>
    [Fact]
    public async Task HandleAsync_DoesNotReplaceActiveWorkspace_WhenPersistenceFails()
    {
        var context = CreateContext();
        var workspace = Workspace.CreatePersistent(
            Guid.NewGuid(),
            "Original Workspace");

        context.ActiveWorkspaceRegistry.Add(workspace);

        context.WorkspaceRepository
            .Setup(
                repository => repository.UpdateWithRevisionAsync(
                    It.IsAny<Workspace>(),
                    It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Persistence failed."));

        var handler = CreateHandler(context);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => handler.HandleAsync(new RenameWorkspaceCommand(
                    workspace.Id,
                    "Renamed Workspace"), Xunit.TestContext.Current.CancellationToken));

        Workspace? activeWorkspace =
            context.ActiveWorkspaceRegistry.Get(workspace.Id);

        Assert.Same(
            workspace,
            activeWorkspace);

        Assert.Equal(
            "Original Workspace",
            activeWorkspace!.Name);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        Assert.Equal(
            workspace.Id,
            activeWorkspace.Id);
    }

    /// <summary>
    /// Verifies that a stale rename propagates the concurrency conflict
    /// without replacing the active workspace with the rejected snapshot.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenRevisionConflictOccurs_PropagatesConflictAndPreservesActiveWorkspace()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Original Workspace")
            .WithPersistedRevision(4L);

        var context = CreateContext();
        context.ActiveWorkspaceRegistry.Add(workspace);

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

        var handler = CreateHandler(context);

        // Act
        WorkspaceConcurrencyConflictException exception =
            await Assert.ThrowsAsync<WorkspaceConcurrencyConflictException>(
                () => handler.HandleAsync(
                    new RenameWorkspaceCommand(
                        workspace.Id,
                        "Renamed Workspace"),
                    Xunit.TestContext.Current.CancellationToken));

        // Assert
        Assert.Same(conflict, exception);
        Assert.Equal(4L, exception.ExpectedRevision);
        Assert.Equal(5L, exception.CurrentRevision);

        Workspace? activeWorkspace =
            context.ActiveWorkspaceRegistry.Get(workspace.Id);

        Assert.Same(workspace, activeWorkspace);
        Assert.Equal("Original Workspace", activeWorkspace!.Name);
        Assert.Equal(4L, activeWorkspace.Revision);
    }

    /// <summary>
    /// Creates the rename handler using the repository and active registry from the test context.
    /// </summary>
    /// <param name="context">The mocked repository and active workspace registry used by the test.</param>
    /// <returns>A rename handler configured with the supplied test dependencies.</returns>
    private static RenameWorkspaceHandler CreateHandler(
        TestContext context)
    {
        return new RenameWorkspaceHandler(
            context.WorkspaceRepository.Object,
            context.ActiveWorkspaceRegistry,
            NullLogger<RenameWorkspaceHandler>.Instance);
    }

    /// <summary>
    /// Creates a repository mock with successful revision updates and an empty active workspace registry.
    /// </summary>
    /// <returns>The repository mock and active workspace registry used by the test.</returns>
    private static TestContext CreateContext()
    {
        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
        .Setup(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
        .ReturnsAsync(
            (Workspace updatedWorkspace, CancellationToken _) =>
                updatedWorkspace.WithPersistedRevision(
                    checked(updatedWorkspace.Revision + 1)));

        var activeWorkspaceRegistry =
            new ActiveWorkspaceRegistry();

        return new TestContext(
            workspaceRepository,
            activeWorkspaceRegistry);
    }

    /// <summary>
    /// Holds the mocked workspace repository and active registry shared by rename tests.
    /// </summary>
    /// <param name="WorkspaceRepository">The mocked persistent workspace repository.</param>
    /// <param name="ActiveWorkspaceRegistry">The in-memory registry of active workspaces.</param>
    private sealed record TestContext(
        Mock<IWorkspaceRepository> WorkspaceRepository,
        ActiveWorkspaceRegistry ActiveWorkspaceRegistry);
}
