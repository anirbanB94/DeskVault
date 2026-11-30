using DeskVault.Application.Interfaces;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceLastActiveDocument;
using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Domain.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies last-active-document updates, including revision propagation,
/// concurrency conflicts, and cancellation behavior.
/// </summary>
public sealed class UpdateWorkspaceLastActiveDocumentHandlerTests
{
    /// <summary>
    /// Verifies that an inactive workspace returns WorkspaceNotFound
    /// without attempting persistence or registry replacement.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenWorkspaceIsNotActive_ReturnsWorkspaceNotFound()
    {
        // Arrange
        TestContext context = CreateContext();

        var command = new UpdateWorkspaceLastActiveDocumentCommand(
            Guid.NewGuid(),
            Guid.NewGuid());

        // Act
        UpdateWorkspaceLastActiveDocumentResult result =
            await context.Handler.HandleAsync(
                command,
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            UpdateWorkspaceLastActiveDocumentResultStatus.WorkspaceNotFound,
            result.Status);

        Assert.Null(result.Workspace);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a temporary workspace cannot persist a last-active
    /// document and is not sent to the repository.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenWorkspaceIsTemporary_ReturnsWorkspaceNotPersistent()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        TestContext context =
            CreateContext(workspace);

        var command = new UpdateWorkspaceLastActiveDocumentCommand(
            workspace.Id,
            Guid.NewGuid());

        // Act
        UpdateWorkspaceLastActiveDocumentResult result =
            await context.Handler.HandleAsync(
                command,
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            UpdateWorkspaceLastActiveDocumentResultStatus.WorkspaceNotPersistent,
            result.Status);

        Assert.Same(
            workspace,
            result.Workspace);

        Assert.Null(
            workspace.LastActiveDocumentId);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a document outside the workspace cannot become
    /// its last active document.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenDocumentIsNotMember_ReturnsDocumentNotMember()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        Guid existingDocumentId = Guid.NewGuid();
        Guid nonMemberDocumentId = Guid.NewGuid();

        workspace.AddDocument(existingDocumentId);
        workspace.SetLastActiveDocument(existingDocumentId);

        TestContext context =
            CreateContext(workspace);

        var command = new UpdateWorkspaceLastActiveDocumentCommand(
            workspace.Id,
            nonMemberDocumentId);

        // Act
        UpdateWorkspaceLastActiveDocumentResult result =
            await context.Handler.HandleAsync(
                command,
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            UpdateWorkspaceLastActiveDocumentResultStatus.DocumentNotMember,
            result.Status);

        Assert.Same(
            workspace,
            result.Workspace);

        Assert.Equal(
            existingDocumentId,
            workspace.LastActiveDocumentId);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that selecting the already active document returns
    /// Unchanged without persisting or replacing the workspace.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenDocumentIsAlreadyActive_ReturnsUnchangedWithoutPersistence()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        Guid documentId = Guid.NewGuid();

        workspace.AddDocument(documentId);
        workspace.SetLastActiveDocument(documentId);

        TestContext context =
            CreateContext(workspace);

        var command = new UpdateWorkspaceLastActiveDocumentCommand(
            workspace.Id,
            documentId);

        // Act
        UpdateWorkspaceLastActiveDocumentResult result =
            await context.Handler.HandleAsync(
                command,
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            UpdateWorkspaceLastActiveDocumentResultStatus.Unchanged,
            result.Status);

        Assert.Same(
            workspace,
            result.Workspace);

        Assert.Equal(
            documentId,
            result.Workspace!.LastActiveDocumentId);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a persistent workspace update submits its expected
    /// revision, receives the next revision, and publishes that result
    /// only after persistence has completed.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenPersistentWorkspaceChangesActiveDocument_PersistsThenReplacesWorkspace()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research",
                "Research description");

        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();
        Guid thirdDocumentId = Guid.NewGuid();

        workspace.AddDocument(firstDocumentId);
        workspace.AddDocument(secondDocumentId);
        workspace.AddDocument(thirdDocumentId);
        workspace.SetLastActiveDocument(firstDocumentId);

        workspace =
            workspace.WithPersistedRevision(6L);

        TestContext context =
            CreateContext(workspace);

        List<string> operationOrder = [];

        Workspace? submittedWorkspace = null;

        context.WorkspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .Callback<Workspace, CancellationToken>(
                (updatedWorkspace, _) =>
                {
                    submittedWorkspace = updatedWorkspace;
                    operationOrder.Add("persist");
                })
            .ReturnsAsync(
                (Workspace updatedWorkspace, CancellationToken _) =>
                    updatedWorkspace.WithPersistedRevision(
                        checked(updatedWorkspace.Revision + 1)));

        context.ActiveWorkspaceRegistry
            .Setup(registry => registry.Replace(
                It.IsAny<Workspace>()))
            .Callback<Workspace>(
                _ => operationOrder.Add("replace"));

        var command = new UpdateWorkspaceLastActiveDocumentCommand(
            workspace.Id,
            secondDocumentId);

        // Act
        UpdateWorkspaceLastActiveDocumentResult result =
            await context.Handler.HandleAsync(
                command,
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            UpdateWorkspaceLastActiveDocumentResultStatus.Success,
            result.Status);

        Assert.NotNull(result.Workspace);
        Assert.NotSame(workspace, result.Workspace);
        Assert.NotNull(submittedWorkspace);

        Assert.Equal(
            workspace.Id,
            result.Workspace.Id);

        Assert.Equal(
            "Research",
            result.Workspace.Name);

        Assert.Equal(
            "Research description",
            result.Workspace.Description);

        Assert.Equal(
            WorkspaceType.Persistent,
            result.Workspace.TypeOfWorkspace);

        Assert.Equal(
            secondDocumentId,
            result.Workspace.LastActiveDocumentId);

        // The original active workspace remains unchanged.
        Assert.Equal(
            firstDocumentId,
            workspace.LastActiveDocumentId);

        // The expected revision is sent to persistence.
        Assert.Equal(
            6L,
            submittedWorkspace.Revision);

        Assert.Equal(
            secondDocumentId,
            submittedWorkspace.LastActiveDocumentId);

        // The returned aggregate carries the new authoritative revision.
        Assert.Equal(
            7L,
            result.Workspace.Revision);

        Assert.Equal(
            [firstDocumentId, secondDocumentId, thirdDocumentId],
            result.Workspace.Memberships
                .OrderBy(membership => membership.Order)
                .Select(membership => membership.DocumentId));

        Assert.Equal(
            ["persist", "replace"],
            operationOrder);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.Is<Workspace>(
                    candidate =>
                        candidate.Id == workspace.Id &&
                        candidate.Revision == 6L &&
                        candidate.LastActiveDocumentId == secondDocumentId),
                Xunit.TestContext.Current.CancellationToken),
            Times.Once);

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(
                result.Workspace),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a stale last-active-document update propagates
    /// its conflict and leaves the original active snapshot unchanged.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenRevisionConflictOccurs_PropagatesConflictAndPreservesActiveWorkspace()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        workspace.AddDocument(firstDocumentId);
        workspace.AddDocument(secondDocumentId);
        workspace.SetLastActiveDocument(firstDocumentId);

        workspace =
            workspace.WithPersistedRevision(6L);

        TestContext context =
            CreateContext(workspace);

        var conflict =
            new WorkspaceConcurrencyConflictException(
                workspace.Id,
                6L,
                7L);

        context.WorkspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(conflict);

        var command = new UpdateWorkspaceLastActiveDocumentCommand(
            workspace.Id,
            secondDocumentId);

        // Act
        WorkspaceConcurrencyConflictException exception =
            await Assert.ThrowsAsync<WorkspaceConcurrencyConflictException>(
                () => context.Handler.HandleAsync(
                    command,
                    Xunit.TestContext.Current.CancellationToken));

        // Assert
        Assert.Same(conflict, exception);
        Assert.Equal(6L, exception.ExpectedRevision);
        Assert.Equal(7L, exception.CurrentRevision);

        Assert.Equal(
            firstDocumentId,
            workspace.LastActiveDocumentId);

        Assert.Equal(6L, workspace.Revision);

        Assert.Same(
            workspace,
            context.ActiveWorkspaceRegistry.Object.Get(workspace.Id));

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a persistence failure does not mutate or replace
    /// the original active workspace.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenPersistenceFails_DoesNotReplaceActiveWorkspace()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        workspace.AddDocument(firstDocumentId);
        workspace.AddDocument(secondDocumentId);
        workspace.SetLastActiveDocument(firstDocumentId);

        TestContext context =
            CreateContext(workspace);

        context.WorkspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Persistence failed."));

        var command = new UpdateWorkspaceLastActiveDocumentCommand(
            workspace.Id,
            secondDocumentId);

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => context.Handler.HandleAsync(
                command,
                Xunit.TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            firstDocumentId,
            workspace.LastActiveDocumentId);

        Assert.Same(
            workspace,
            context.ActiveWorkspaceRegistry.Object.Get(workspace.Id));

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that cancellation after the repository operation completes
    /// but before registry publication prevents the handler from publishing
    /// the returned workspace snapshot.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenCancelledDuringRepositoryUpdate_DoesNotPublishWorkspace()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        Guid documentId = Guid.NewGuid();
        workspace.AddDocument(documentId);

        TestContext context =
            CreateContext(workspace);

        var updateStarted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseUpdate =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        context.WorkspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .Returns(
                async (Workspace updatedWorkspace, CancellationToken _) =>
                {
                    updateStarted.TrySetResult(true);

                    // Deliberately ignores cancellation to exercise the
                    // handler's post-await cancellation fence.
                    await releaseUpdate.Task;

                    return updatedWorkspace.WithPersistedRevision(
                        checked(updatedWorkspace.Revision + 1));
                });

        using var cancellationTokenSource =
            new CancellationTokenSource();

        var command = new UpdateWorkspaceLastActiveDocumentCommand(
            workspace.Id,
            documentId);

        // Act
        Task<UpdateWorkspaceLastActiveDocumentResult> updateTask =
            context.Handler.HandleAsync(
                command,
                cancellationTokenSource.Token);

        await updateStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            Xunit.TestContext.Current.CancellationToken);

        cancellationTokenSource.Cancel();
        releaseUpdate.TrySetResult(true);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => updateTask);

        // Assert
        Assert.Null(workspace.LastActiveDocumentId);

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                cancellationTokenSource.Token),
            Times.Once);
    }

    /// <summary>
    /// Verifies that the caller's cancellation token is forwarded to
    /// the conditional repository operation.
    /// </summary>
    [Fact]
    public async Task HandleAsync_ForwardsCancellationTokenToRepository()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        workspace.AddDocument(firstDocumentId);
        workspace.AddDocument(secondDocumentId);
        workspace.SetLastActiveDocument(firstDocumentId);

        TestContext context =
            CreateContext(workspace);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        CancellationToken cancellationToken =
            cancellationTokenSource.Token;

        context.WorkspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                cancellationToken))
            .ThrowsAsync(
                new OperationCanceledException(cancellationToken));

        var command = new UpdateWorkspaceLastActiveDocumentCommand(
            workspace.Id,
            secondDocumentId);

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => context.Handler.HandleAsync(
                command,
                cancellationToken));

        // Assert
        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                cancellationToken),
            Times.Once);

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);

        Assert.Equal(
            firstDocumentId,
            workspace.LastActiveDocumentId);
    }

    /// <summary>
    /// Creates a handler and its mocked dependencies for a last-active
    /// document update test.
    /// </summary>
    /// <param name="workspace">
    /// An optional workspace to expose through the active registry.
    /// </param>
    /// <returns>
    /// The handler and mocked dependencies.
    /// </returns>
    private static TestContext CreateContext(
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

        var handler =
            new UpdateWorkspaceLastActiveDocumentHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<UpdateWorkspaceLastActiveDocumentHandler>.Instance);

        return new TestContext(
            handler,
            workspaceRepository,
            activeWorkspaceRegistry);
    }

    /// <summary>
    /// Holds the handler and mocked dependencies shared by test cases.
    /// </summary>
    private sealed record TestContext(
        UpdateWorkspaceLastActiveDocumentHandler Handler,
        Mock<IWorkspaceRepository> WorkspaceRepository,
        Mock<IActiveWorkspaceRegistry> ActiveWorkspaceRegistry);
}
