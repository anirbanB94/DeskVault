using DeskVault.Application.Interfaces;
using DeskVault.Application.Workspaces;
using DeskVault.Application.Workspaces.Commands.SaveTemporaryWorkspace;
using DeskVault.Domain.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Covers conversion of temporary workspaces to persistent workspaces, including revision initialization and failure handling.
/// </summary>
public sealed class SaveTemporaryWorkspaceHandlerTests
{
    /// <summary>
    /// Verifies that a workspace absent from the active registry cannot be saved or persisted.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ReturnsWorkspaceNotFound_WhenWorkspaceIsNotActive()
    {
        var context = CreateContext();
        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new SaveTemporaryWorkspaceCommand(
                Guid.NewGuid(),
                "Saved Workspace",
                null), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            SaveTemporaryWorkspaceResultStatus.WorkspaceNotFound,
            result.Status);
        Assert.Null(result.Workspace);

        context.WorkspaceRepository.Verify(
            repository => repository.AddAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that an already persistent workspace is rejected without another repository insertion.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ReturnsWorkspaceNotTemporary_WhenWorkspaceIsPersistent()
    {
        var context = CreateContext();
        var workspace = Workspace.CreatePersistent(
            Guid.NewGuid(),
            "Existing Workspace");

        context.ActiveWorkspaceRegistry.Add(workspace);

        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new SaveTemporaryWorkspaceCommand(
                workspace.Id,
                "New Name",
                null), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            SaveTemporaryWorkspaceResultStatus.WorkspaceNotTemporary,
            result.Status);
        Assert.Same(workspace, result.Workspace);

        context.WorkspaceRepository.Verify(
            repository => repository.AddAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that saving a temporary workspace requires a nonblank name and does not persist it otherwise.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ReturnsNameRequired_WhenNameIsMissing()
    {
        var context = CreateContext();
        var workspace = Workspace.CreateTemporary(Guid.NewGuid());

        context.ActiveWorkspaceRegistry.Add(workspace);

        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new SaveTemporaryWorkspaceCommand(
                workspace.Id,
                "   ",
                null), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            SaveTemporaryWorkspaceResultStatus.NameRequired,
            result.Status);
        Assert.Same(workspace, result.Workspace);

        context.WorkspaceRepository.Verify(
            repository => repository.AddAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that saving converts a temporary workspace to a revision-zero persistent workspace and registers the persisted result.
    /// </summary>
    [Fact]
    public async Task HandleAsync_SavesTemporaryWorkspaceAsPersistent()
    {
        var context = CreateContext();
        var workspace = Workspace.CreateTemporary(Guid.NewGuid());
        var documentId = Guid.NewGuid();

        workspace.AddDocument(documentId);

        context.ActiveWorkspaceRegistry.Add(workspace);

        var handler = CreateHandler(context);

        var result = await handler.HandleAsync(new SaveTemporaryWorkspaceCommand(
                workspace.Id,
                "My Workspace",
                "My workspace description."), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            SaveTemporaryWorkspaceResultStatus.Success,
            result.Status);

        Assert.NotNull(result.Workspace);
        Assert.Equal(
            WorkspaceType.Persistent,
            result.Workspace!.TypeOfWorkspace);
        Assert.Equal(
            "My Workspace",
            result.Workspace.Name);
        Assert.Equal(
            "My workspace description.",
            result.Workspace.Description);
        Assert.Equal(
            workspace.Id,
            result.Workspace.Id);
        Assert.Equal(
            0L,
            result.Workspace.Revision);

        Assert.Single(result.Workspace.Memberships);
        Assert.Equal(
            documentId,
            result.Workspace.Memberships.Single().DocumentId);
        Assert.Equal(
            0,
            result.Workspace.Memberships.Single().Order);

        context.WorkspaceRepository.Verify(
            repository => repository.AddAsync(
                It.Is<Workspace>(
                    candidate =>
                        candidate.Id == workspace.Id &&
                        candidate.TypeOfWorkspace == WorkspaceType.Persistent &&
                        candidate.Revision == 0L),
                It.IsAny<CancellationToken>()),
            Times.Once);

        Assert.Same(
            result.Workspace,
            context.ActiveWorkspaceRegistry.Get(workspace.Id));
    }

    /// <summary>
    /// Verifies that saving preserves membership order values and the last-active document across workspace conversion.
    /// </summary>
    [Fact]
    public async Task HandleAsync_PreservesMembershipOrderAndLastActiveDocument()
    {
        var context = CreateContext();
        var workspace = Workspace.CreateTemporary(Guid.NewGuid());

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

        var result = await handler.HandleAsync(new SaveTemporaryWorkspaceCommand(
                workspace.Id,
                "Ordered Workspace",
                null), Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            SaveTemporaryWorkspaceResultStatus.Success,
            result.Status);

        Assert.Equal(
            [firstDocumentId, thirdDocumentId],
            result.Workspace!.Memberships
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

        Assert.Same(
            result.Workspace,
            context.ActiveWorkspaceRegistry.Get(workspace.Id));
    }

    /// <summary>
    /// Verifies that a failed conversion leaves the original temporary workspace in the active registry.
    /// </summary>
    [Fact]
    public async Task HandleAsync_DoesNotReplaceActiveWorkspace_WhenPersistenceFails()
    {
        var context = CreateContext();
        var workspace = Workspace.CreateTemporary(Guid.NewGuid());

        workspace.AddDocument(Guid.NewGuid());

        context.ActiveWorkspaceRegistry.Add(workspace);

        context.WorkspaceRepository
            .Setup(
                repository => repository.AddAsync(
                    It.IsAny<Workspace>(),
                    It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Persistence failed."));

        var handler = CreateHandler(context);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => handler.HandleAsync(new SaveTemporaryWorkspaceCommand(
                    workspace.Id,
                    "Workspace",
                    null), Xunit.TestContext.Current.CancellationToken));

        Assert.Same(
            workspace,
            context.ActiveWorkspaceRegistry.Get(workspace.Id));

        Assert.Equal(
            WorkspaceType.Temporary,
            context.ActiveWorkspaceRegistry
                .Get(workspace.Id)!
                .TypeOfWorkspace);
    }

    /// <summary>
    /// Creates the save handler using the repository and active registry from the test context.
    /// </summary>
    /// <param name="context">The mocked repository and active workspace registry used by the test.</param>
    /// <returns>A save handler configured with the supplied test dependencies.</returns>
    private static SaveTemporaryWorkspaceHandler CreateHandler(
        TestContext context)
    {
        return new SaveTemporaryWorkspaceHandler(
            context.WorkspaceRepository.Object,
            context.ActiveWorkspaceRegistry,
            NullLogger<SaveTemporaryWorkspaceHandler>.Instance);
    }

    /// <summary>
    /// Creates a workspace repository mock and an empty active workspace registry.
    /// </summary>
    /// <returns>The repository mock and active registry used by the test.</returns>
    private static TestContext CreateContext()
    {
        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var activeWorkspaceRegistry =
            new ActiveWorkspaceRegistry();

        return new TestContext(
            workspaceRepository,
            activeWorkspaceRegistry);
    }

    /// <summary>
    /// Holds the mocked workspace repository and active registry shared by save-workspace tests.
    /// </summary>
    /// <param name="WorkspaceRepository">The mocked persistent workspace repository.</param>
    /// <param name="ActiveWorkspaceRegistry">The in-memory registry of active workspaces.</param>
    private sealed record TestContext(
        Mock<IWorkspaceRepository> WorkspaceRepository,
        ActiveWorkspaceRegistry ActiveWorkspaceRegistry);
}
