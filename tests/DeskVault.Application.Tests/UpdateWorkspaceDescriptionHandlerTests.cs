using DeskVault.Application.Interfaces;
using DeskVault.Application.Workspaces;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceDescription;
using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Domain.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Covers description updates for persistent workspaces, including revision handling, state preservation and concurrency conflicts.
/// </summary>
public sealed class UpdateWorkspaceDescriptionHandlerTests
{
    /// <summary>
    /// Verifies that a workspace absent from the active registry cannot have its description updated.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ReturnsWorkspaceNotFound_WhenWorkspaceIsNotActive()
    {
        var context = CreateContext();
        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new UpdateWorkspaceDescriptionCommand(
                Guid.NewGuid(),
                "Updated description"), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            UpdateWorkspaceDescriptionResultStatus.WorkspaceNotFound,
            result.Status);
        Assert.Null(result.Workspace);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that description updates reject temporary workspaces without invoking persistence.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ReturnsWorkspaceNotPersistent_WhenWorkspaceIsTemporary()
    {
        var context = CreateContext();
        var workspace = Workspace.CreateTemporary(Guid.NewGuid());

        context.ActiveWorkspaceRegistry.Add(workspace);

        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new UpdateWorkspaceDescriptionCommand(
                workspace.Id,
                "Updated description"), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            UpdateWorkspaceDescriptionResultStatus.WorkspaceNotPersistent,
            result.Status);
        Assert.Same(workspace, result.Workspace);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a persistent description update uses the expected revision and publishes the committed revision.
    /// </summary>
    [Fact]
    public async Task HandleAsync_UpdatesPersistentWorkspaceDescription()
    {
        var context = CreateContext();

        var workspace = Workspace.CreatePersistent(
            Guid.NewGuid(),
            "My Workspace",
            "Original description")
            .WithPersistedRevision(4L);

        context.ActiveWorkspaceRegistry.Add(workspace);

        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new UpdateWorkspaceDescriptionCommand(
                workspace.Id,
                "Updated description"), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            UpdateWorkspaceDescriptionResultStatus.Success,
            result.Status);

        Assert.NotNull(result.Workspace);
        Assert.Equal(
            workspace.Id,
            result.Workspace!.Id);
        Assert.Equal(
            "My Workspace",
            result.Workspace.Name);
        Assert.Equal(
            "Updated description",
            result.Workspace.Description);
        Assert.Equal(
            WorkspaceType.Persistent,
            result.Workspace.TypeOfWorkspace);
        Assert.Equal(
            5L,
            result.Workspace.Revision);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.Is<Workspace>(
                    candidate =>
                        candidate.Id == workspace.Id &&
                        candidate.Revision == 4L &&
                        candidate.Description == "Updated description"),
                It.IsAny<CancellationToken>()),
            Times.Once);

        Assert.Same(
            result.Workspace,
            context.ActiveWorkspaceRegistry.Get(workspace.Id));
    }

    /// <summary>
    /// Verifies that a whitespace-only description is normalized to null and persisted.
    /// </summary>
    [Fact]
    public async Task HandleAsync_AllowsClearingDescription()
    {
        var context = CreateContext();
        var workspace = Workspace.CreatePersistent(
            Guid.NewGuid(),
            "My Workspace",
            "Original description");

        context.ActiveWorkspaceRegistry.Add(workspace);

        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new UpdateWorkspaceDescriptionCommand(
                workspace.Id,
                "   "), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            UpdateWorkspaceDescriptionResultStatus.Success,
            result.Status);

        Assert.Null(result.Workspace!.Description);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.Is<Workspace>(
                    candidate =>
                        candidate.Id == workspace.Id &&
                        candidate.Revision == workspace.Revision &&
                        candidate.Description == null),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that updating the description preserves the workspace name, membership order and last-active document.
    /// </summary>
    [Fact]
    public async Task HandleAsync_PreservesNameMembershipsAndLastActiveDocument()
    {
        var context = CreateContext();
        var workspace = Workspace.CreatePersistent(
            Guid.NewGuid(),
            "My Workspace",
            "Original description");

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

        var result = await handler.HandleAsync(new UpdateWorkspaceDescriptionCommand(
                workspace.Id,
                "Updated description"), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            "My Workspace",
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
    /// Verifies that a persistence failure leaves the original description and active workspace snapshot unchanged.
    /// </summary>
    [Fact]
    public async Task HandleAsync_DoesNotReplaceActiveWorkspace_WhenPersistenceFails()
    {
        var context = CreateContext();
        var workspace = Workspace.CreatePersistent(
            Guid.NewGuid(),
            "My Workspace",
            "Original description");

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
            () => handler.HandleAsync(new UpdateWorkspaceDescriptionCommand(
                    workspace.Id,
                    "Updated description"), Xunit.TestContext.Current.CancellationToken));

        Workspace? activeWorkspace =
            context.ActiveWorkspaceRegistry.Get(workspace.Id);

        Assert.Same(
            workspace,
            activeWorkspace);

        Assert.Equal(
            "Original description",
            activeWorkspace!.Description);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a stale description update propagates its concurrency
    /// conflict and leaves the active workspace unchanged.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenRevisionConflictOccurs_PropagatesConflictAndPreservesActiveWorkspace()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "My Workspace",
                "Original description")
            .WithPersistedRevision(4L);

        TestContext context = CreateContext();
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

        UpdateWorkspaceDescriptionHandler handler =
            CreateHandler(context);

        // Act
        WorkspaceConcurrencyConflictException exception =
            await Assert.ThrowsAsync<WorkspaceConcurrencyConflictException>(
                () => handler.HandleAsync(
                    new UpdateWorkspaceDescriptionCommand(
                        workspace.Id,
                        "Updated description"),
                    Xunit.TestContext.Current.CancellationToken));

        // Assert
        Assert.Same(conflict, exception);
        Assert.Equal(4L, exception.ExpectedRevision);
        Assert.Equal(5L, exception.CurrentRevision);

        Workspace? activeWorkspace =
            context.ActiveWorkspaceRegistry.Get(workspace.Id);

        Assert.Same(workspace, activeWorkspace);
        Assert.Equal(
            "Original description",
            activeWorkspace!.Description);
        Assert.Equal(4L, activeWorkspace.Revision);

        context.ActiveWorkspaceRegistry.Get(workspace.Id);
    }

    /// <summary>
    /// Creates the description-update handler using the dependencies from the supplied test context.
    /// </summary>
    /// <param name="context">The mocked repository and active workspace registry used by the test.</param>
    /// <returns>A description-update handler configured with the supplied test dependencies.</returns>
    private static UpdateWorkspaceDescriptionHandler CreateHandler(
        TestContext context)
    {
        return new UpdateWorkspaceDescriptionHandler(
            context.WorkspaceRepository.Object,
            context.ActiveWorkspaceRegistry,
            NullLogger<UpdateWorkspaceDescriptionHandler>.Instance);
    }

    /// <summary>
    /// Creates a workspace repository mock that returns the next revision after a successful update.
    /// </summary>
    /// <returns>The configured repository mock and active workspace registry.</returns>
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
    /// Holds the mocked workspace repository and active registry shared by description-update tests.
    /// </summary>
    /// <param name="WorkspaceRepository">The mocked persistent workspace repository.</param>
    /// <param name="ActiveWorkspaceRegistry">The in-memory registry of active workspaces.</param>
    private sealed record TestContext(
        Mock<IWorkspaceRepository> WorkspaceRepository,
        ActiveWorkspaceRegistry ActiveWorkspaceRegistry);
}
