using DeskVault.Application.Interfaces;
using DeskVault.Application.Workspaces.Commands.CreateWorkspace;
using DeskVault.Domain.Documents;
using DeskVault.Domain.Workspaces;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Covers temporary and persistent workspace creation, document membership initialization and persistence failures.
/// </summary>
public sealed class CreateWorkspaceHandlerTests
{
    /// <summary>
    /// Verifies that a temporary workspace is registered in memory without being added to persistent storage.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenCreatingTemporaryWorkspace_ReturnsAndRegistersWorkspaceWithoutPersistence()
    {
        // Arrange
        CreateWorkspaceTestContext context = CreateContext();

        var command = new CreateWorkspaceCommand(
            null,
            null,
            false,
            null);

        // Act
        CreateWorkspaceResult result =
            await context.Handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            CreateWorkspaceResultStatus.Success,
            result.Status);

        Workspace workspace =
            Assert.IsType<Workspace>(result.Workspace);

        Assert.Equal(
            WorkspaceType.Temporary,
            workspace.TypeOfWorkspace);

        context.WorkspaceRepository.Verify(
            repository =>
                repository.AddAsync(
                    It.IsAny<Workspace>(),
                    It.IsAny<CancellationToken>()),
            Times.Never);

        context.Registry.Verify(
            registry =>
                registry.Add(workspace),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a persistent workspace starts at revision zero and is persisted before being registered as active.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenCreatingPersistentWorkspace_PersistsAndRegistersWorkspace()
    {
        // Arrange
        CreateWorkspaceTestContext context = CreateContext();

        var command = new CreateWorkspaceCommand(
            "My Workspace",
            "My workspace description.",
            true,
            null);

        // Act
        CreateWorkspaceResult result =
            await context.Handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            CreateWorkspaceResultStatus.Success,
            result.Status);

        Workspace workspace =
            Assert.IsType<Workspace>(result.Workspace);

        Assert.Equal(
            WorkspaceType.Persistent,
            workspace.TypeOfWorkspace);

        Assert.Equal(
            0L,
            workspace.Revision);

        Assert.Equal(
            "My Workspace",
            workspace.Name);

        Assert.Equal(
            "My workspace description.",
            workspace.Description);

        context.WorkspaceRepository.Verify(
            repository =>
                repository.AddAsync(
                    workspace,
                    It.IsAny<CancellationToken>()),
            Times.Once);

        context.Registry.Verify(
            registry =>
                registry.Add(workspace),
            Times.Once);
    }

    /// <summary>
    /// Verifies that existing documents become workspace memberships in the order supplied by the command.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenDocumentsExist_AddsMembershipsInInputOrder()
    {
        // Arrange
        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        CreateWorkspaceTestContext context =
            CreateContext(
                firstDocumentId,
                secondDocumentId);

        var command = new CreateWorkspaceCommand(
            null,
            null,
            false,
            [
                firstDocumentId,
                secondDocumentId
            ]);

        // Act
        CreateWorkspaceResult result =
            await context.Handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            CreateWorkspaceResultStatus.Success,
            result.Status);

        Workspace workspace =
            Assert.IsType<Workspace>(result.Workspace);

        Assert.Collection(
            workspace.Memberships,
            first =>
            {
                Assert.Equal(
                    firstDocumentId,
                    first.DocumentId);

                Assert.Equal(0, first.Order);
            },
            second =>
            {
                Assert.Equal(
                    secondDocumentId,
                    second.DocumentId);

                Assert.Equal(1, second.Order);
            });
    }

    /// <summary>
    /// Verifies that a missing requested document prevents workspace creation, persistence and registry insertion.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenDocumentIsMissing_ReturnsDocumentNotFoundAndDoesNotCreateWorkspace()
    {
        // Arrange
        Guid existingDocumentId = Guid.NewGuid();
        Guid missingDocumentId = Guid.NewGuid();

        CreateWorkspaceTestContext context =
            CreateContext(existingDocumentId);

        var command = new CreateWorkspaceCommand(
            null,
            null,
            false,
            [
                existingDocumentId,
                missingDocumentId
            ]);

        // Act
        CreateWorkspaceResult result =
            await context.Handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            CreateWorkspaceResultStatus.DocumentNotFound,
            result.Status);

        Assert.Null(result.Workspace);

        Assert.Contains(
            missingDocumentId,
            result.MissingDocumentIds);

        context.WorkspaceRepository.Verify(
            repository =>
                repository.AddAsync(
                    It.IsAny<Workspace>(),
                    It.IsAny<CancellationToken>()),
            Times.Never);

        context.Registry.Verify(
            registry =>
                registry.Add(It.IsAny<Workspace>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that duplicate document identifiers produce one membership and one repository lookup.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenDocumentIdsContainDuplicates_CreatesSingleMembershipAndChecksDocumentOnce()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        CreateWorkspaceTestContext context =
            CreateContext(documentId);

        var command = new CreateWorkspaceCommand(
            null,
            null,
            false,
            [
                documentId,
                documentId
            ]);

        // Act
        CreateWorkspaceResult result =
            await context.Handler.HandleAsync(command, TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            CreateWorkspaceResultStatus.Success,
            result.Status);

        Workspace workspace =
            Assert.IsType<Workspace>(result.Workspace);

        Assert.Single(workspace.Memberships);

        context.DocumentRepository.Verify(
            repository =>
                repository.GetByIdAsync(
                    documentId,
                    It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a persistent workspace is not registered when its initial persistence operation fails.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenPersistentWorkspacePersistenceFails_DoesNotRegisterWorkspace()
    {
        // Arrange
        CreateWorkspaceTestContext context = CreateContext();

        context.WorkspaceRepository
            .Setup(repository =>
                repository.AddAsync(
                    It.IsAny<Workspace>(),
                    It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Persistence failed."));

        var command = new CreateWorkspaceCommand(
            "My Workspace",
            "My workspace description.",
            true,
            null);

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => context.Handler.HandleAsync(command, TestContext.Current.CancellationToken));

        // Assert
        context.Registry.Verify(
            registry =>
                registry.Add(It.IsAny<Workspace>()),
            Times.Never);
    }

    /// <summary>
    /// Creates the handler and its mocked dependencies, configuring the supplied document identifiers as existing.
    /// </summary>
    /// <param name="existingDocumentIds">The document identifiers that should resolve to documents.</param>
    /// <returns>The handler and its repository and registry mocks.</returns>
    private static CreateWorkspaceTestContext CreateContext(
        params Guid[] existingDocumentIds)
    {
        var documentRepository =
            new Mock<IDocumentRepository>();

        foreach (Guid documentId in existingDocumentIds)
        {
            documentRepository
                .Setup(repository =>
                    repository.GetByIdAsync(
                        documentId,
                        It.IsAny<CancellationToken>()))
                .ReturnsAsync(
                    CreateDocument(documentId));
        }

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var registry =
            new Mock<IActiveWorkspaceRegistry>();

        var handler =
            new CreateWorkspaceHandler(
                documentRepository.Object,
                workspaceRepository.Object,
                registry.Object,
                NullLogger<CreateWorkspaceHandler>.Instance);

        return new CreateWorkspaceTestContext(
            handler,
            documentRepository,
            workspaceRepository,
            registry);
    }

    /// <summary>
    /// Creates an imported document for mocked document-repository responses.
    /// </summary>
    /// <param name="documentId">The identifier assigned to the document.</param>
    /// <returns>A restored imported document.</returns>
    private static Document CreateDocument(
        Guid documentId)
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
    /// Holds the workspace-creation handler and its mocked dependencies.
    /// </summary>
    /// <param name="Handler">The handler under test.</param>
    /// <param name="DocumentRepository">The mocked document repository.</param>
    /// <param name="WorkspaceRepository">The mocked workspace repository.</param>
    /// <param name="Registry">The mocked active workspace registry.</param>
    private sealed record CreateWorkspaceTestContext(
        CreateWorkspaceHandler Handler,
        Mock<IDocumentRepository> DocumentRepository,
        Mock<IWorkspaceRepository> WorkspaceRepository,
        Mock<IActiveWorkspaceRegistry> Registry);
}
