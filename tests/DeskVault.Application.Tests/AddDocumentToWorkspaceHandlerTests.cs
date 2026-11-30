using DeskVault.Application.Interfaces;
using DeskVault.Application.Workspaces.Commands.AddDocumentToWorkspace;
using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Domain.Documents;
using DeskVault.Domain.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Covers adding documents to active workspaces, including persistence, revision handling and conflict behavior.
/// </summary>
public sealed class AddDocumentToWorkspaceHandlerTests
{
    /// <summary>
    /// Verifies that an inactive workspace is rejected before the document repository is queried.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenWorkspaceIsNotActive_ReturnsWorkspaceNotFound()
    {
        var context = CreateContext();

        var command = new AddDocumentToWorkspaceCommand(
            Guid.NewGuid(),
            Guid.NewGuid());

        AddDocumentToWorkspaceResult result =
            await context.Handler.HandleAsync(command, TestContext.Current.CancellationToken);

        Assert.Equal(
            AddDocumentToWorkspaceResultStatus.WorkspaceNotFound,
            result.Status);
        Assert.Null(result.Workspace);

        context.DocumentRepository.Verify(
            repository => repository.GetByIdAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a missing document is reported without changing or persisting workspace membership.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenDocumentDoesNotExist_ReturnsDocumentNotFound()
    {
        var workspace = Workspace.CreateTemporary(Guid.NewGuid());
        var context = CreateContext(workspace);

        Guid documentId = Guid.NewGuid();

        context.DocumentRepository
            .Setup(
                repository => repository.GetByIdAsync(
                    documentId,
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync((Document?)null);

        var command = new AddDocumentToWorkspaceCommand(
            workspace.Id,
            documentId);

        AddDocumentToWorkspaceResult result =
            await context.Handler.HandleAsync(command, TestContext.Current.CancellationToken);

        Assert.Equal(
            AddDocumentToWorkspaceResultStatus.DocumentNotFound,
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
    /// Verifies that an existing membership is left unchanged without another document lookup or persistence.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenDocumentIsAlreadyMember_ReturnsAlreadyMember()
    {
        var workspace = Workspace.CreateTemporary(Guid.NewGuid());
        Guid documentId = Guid.NewGuid();

        workspace.AddDocument(documentId);

        var context = CreateContext(workspace);

        var command = new AddDocumentToWorkspaceCommand(
            workspace.Id,
            documentId);

        AddDocumentToWorkspaceResult result =
            await context.Handler.HandleAsync(command, TestContext.Current.CancellationToken);

        Assert.Equal(
            AddDocumentToWorkspaceResultStatus.AlreadyMember,
            result.Status);
        Assert.Same(workspace, result.Workspace);
        Assert.Single(workspace.Memberships);

        context.DocumentRepository.Verify(
            repository => repository.GetByIdAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that adding a document to a temporary workspace updates its in-memory membership only.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenAddingToTemporaryWorkspace_AddsMembershipWithoutPersistence()
    {
        var workspace = Workspace.CreateTemporary(Guid.NewGuid());
        var context = CreateContext(workspace);

        Guid documentId = Guid.NewGuid();

        context.DocumentRepository
            .Setup(
                repository => repository.GetByIdAsync(
                    documentId,
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateDocument(documentId));

        var command = new AddDocumentToWorkspaceCommand(
            workspace.Id,
            documentId);

        AddDocumentToWorkspaceResult result =
            await context.Handler.HandleAsync(command, TestContext.Current.CancellationToken);

        Assert.Equal(
            AddDocumentToWorkspaceResultStatus.Success,
            result.Status);
        Assert.Same(workspace, result.Workspace);

        var membership = Assert.Single(workspace.Memberships);
        Assert.Equal(documentId, membership.DocumentId);
        Assert.Equal(0, membership.Order);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a persistent membership addition uses the caller's expected revision and publishes the committed revision.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenAddingToPersistentWorkspace_PersistsAndReplacesActiveWorkspace()
    {
        var workspace = Workspace.CreatePersistent(
            Guid.NewGuid(),
            "Test Workspace");

        workspace.AddDocument(Guid.NewGuid());
        workspace = workspace.WithPersistedRevision(7L);

        var context = CreateContext(workspace);

        Guid documentId = Guid.NewGuid();

        context.DocumentRepository
            .Setup(
                repository => repository.GetByIdAsync(
                    documentId,
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateDocument(documentId));

        Workspace? persistedWorkspace = null;

        context.WorkspaceRepository
            .Setup(
                repository => repository.UpdateWithRevisionAsync(
                    It.IsAny<Workspace>(),
                    It.IsAny<CancellationToken>()))
            .Callback<Workspace, CancellationToken>(
                (updatedWorkspace, _) =>
                    persistedWorkspace = updatedWorkspace)
            .ReturnsAsync(
                (Workspace updatedWorkspace, CancellationToken _) =>
                    updatedWorkspace.WithPersistedRevision(
                        checked(updatedWorkspace.Revision + 1)));

        var command = new AddDocumentToWorkspaceCommand(
            workspace.Id,
            documentId);

        AddDocumentToWorkspaceResult result =
            await context.Handler.HandleAsync(command, TestContext.Current.CancellationToken);

        Assert.Equal(
            AddDocumentToWorkspaceResultStatus.Success,
            result.Status);
        Assert.NotNull(result.Workspace);
        Assert.NotSame(workspace, result.Workspace);
        Assert.NotNull(persistedWorkspace);

        // The repository receives the original expected revision.
        Assert.Equal(7L, persistedWorkspace.Revision);

        // The returned aggregate carries the newly committed revision.
        Assert.Equal(8L, result.Workspace.Revision);

        Assert.Equal(
            workspace.Id,
            result.Workspace.Id);

        Assert.Equal(
            2,
            result.Workspace.Memberships.Count);

        var memberships =
            result.Workspace.Memberships
                .OrderBy(membership => membership.Order)
                .ToList();

        Assert.Equal(0, memberships[0].Order);
        Assert.Equal(1, memberships[1].Order);
        Assert.Equal(documentId, memberships[1].DocumentId);

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(result.Workspace!),
            Times.Once);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.Is<Workspace>(
                    candidate =>
                        candidate.Id == workspace.Id &&
                        candidate.Revision == 7L &&
                        candidate.Memberships.Any(
                            membership =>
                                membership.DocumentId == documentId)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a persistence failure leaves the original active workspace registered and unchanged.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenPersistenceFails_DoesNotReplaceActiveWorkspace()
    {
        var workspace = Workspace.CreatePersistent(
            Guid.NewGuid(),
            "Test Workspace");

        var context = CreateContext(workspace);

        Guid documentId = Guid.NewGuid();

        context.DocumentRepository
            .Setup(
                repository => repository.GetByIdAsync(
                    documentId,
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateDocument(documentId));

        context.WorkspaceRepository
            .Setup(
                repository => repository.UpdateWithRevisionAsync(
                    It.IsAny<Workspace>(),
                    It.IsAny<CancellationToken>()))
            .ThrowsAsync(new InvalidOperationException("Persistence failed."));

        var command = new AddDocumentToWorkspaceCommand(
            workspace.Id,
            documentId);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => context.Handler.HandleAsync(command, TestContext.Current.CancellationToken));

        Assert.Same(
            workspace,
            context.ActiveWorkspaceRegistry.Object.Get(workspace.Id));

        Assert.Empty(workspace.Memberships);
    }

    /// <summary>
    /// Verifies that a stale membership addition propagates the conflict
    /// and does not replace the active workspace snapshot.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenRevisionConflictOccurs_PropagatesConflictAndPreservesActiveWorkspace()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Test Workspace");

        Guid existingDocumentId = Guid.NewGuid();
        Guid documentToAdd = Guid.NewGuid();

        workspace.AddDocument(existingDocumentId);
        workspace = workspace.WithPersistedRevision(7L);

        var context = CreateContext(workspace);

        context.DocumentRepository
            .Setup(
                repository => repository.GetByIdAsync(
                    documentToAdd,
                    It.IsAny<CancellationToken>()))
            .ReturnsAsync(CreateDocument(documentToAdd));

        var conflict =
            new WorkspaceConcurrencyConflictException(
                workspace.Id,
                7L,
                8L);

        context.WorkspaceRepository
            .Setup(
                repository => repository.UpdateWithRevisionAsync(
                    It.IsAny<Workspace>(),
                    It.IsAny<CancellationToken>()))
            .ThrowsAsync(conflict);

        var command = new AddDocumentToWorkspaceCommand(
            workspace.Id,
            documentToAdd);

        // Act
        WorkspaceConcurrencyConflictException exception =
            await Assert.ThrowsAsync<WorkspaceConcurrencyConflictException>(
                () => context.Handler.HandleAsync(
                    command,
                    TestContext.Current.CancellationToken));

        // Assert
        Assert.Same(conflict, exception);
        Assert.Equal(7L, exception.ExpectedRevision);
        Assert.Equal(8L, exception.CurrentRevision);

        // The original active snapshot remains unchanged.
        Assert.Single(workspace.Memberships);
        Assert.Contains(
            workspace.Memberships,
            membership =>
                membership.DocumentId == existingDocumentId);
        Assert.Equal(7L, workspace.Revision);

        context.ActiveWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);

        context.WorkspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.Is<Workspace>(
                    candidate =>
                        candidate.Id == workspace.Id &&
                        candidate.Revision == 7L &&
                        candidate.Memberships.Any(
                            membership =>
                                membership.DocumentId == documentToAdd)),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Creates the handler and mocked dependencies, optionally exposing a workspace through the active registry.
    /// </summary>
    /// <param name="workspace">The workspace to register as active, or <see langword="null"/> when none is required.</param>
    /// <returns>The handler and its mocked dependencies.</returns>
    private static AddDocumentTestContext CreateContext(
        Workspace? workspace = null)
    {
        var documentRepository = new Mock<IDocumentRepository>();
        var workspaceRepository = new Mock<IWorkspaceRepository>();
        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        if (workspace is not null)
        {
            activeWorkspaceRegistry
                .Setup(registry => registry.Get(workspace.Id))
                .Returns(workspace);
        }

        var handler = new AddDocumentToWorkspaceHandler(
            documentRepository.Object,
            workspaceRepository.Object,
            activeWorkspaceRegistry.Object,
            NullLogger<AddDocumentToWorkspaceHandler>.Instance);

        return new AddDocumentTestContext(
            handler,
            documentRepository,
            workspaceRepository,
            activeWorkspaceRegistry);
    }

    /// <summary>
    /// Creates an imported document for mocked document-repository responses.
    /// </summary>
    /// <param name="documentId">The identifier assigned to the document.</param>
    /// <returns>A restored imported document.</returns>
    private static Document CreateDocument(Guid documentId)
    {
        return Document.Restore(
            documentId,
            "test.txt",
            "Test Document",
            "test-hash",
            "stored-path",
            DateTime.UtcNow,
            DocumentStatus.Imported);
    }

    /// <summary>
    /// Holds the add-document handler and its mocked dependencies.
    /// </summary>
    /// <param name="Handler">The handler under test.</param>
    /// <param name="DocumentRepository">The mocked document repository.</param>
    /// <param name="WorkspaceRepository">The mocked workspace repository.</param>
    /// <param name="ActiveWorkspaceRegistry">The mocked registry of active workspaces.</param>
    private sealed record AddDocumentTestContext(
        AddDocumentToWorkspaceHandler Handler,
        Mock<IDocumentRepository> DocumentRepository,
        Mock<IWorkspaceRepository> WorkspaceRepository,
        Mock<IActiveWorkspaceRegistry> ActiveWorkspaceRegistry);
}
