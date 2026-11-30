using DeskVault.Domain.Workspaces;

namespace DeskVault.Application.Tests;

/// <summary>
/// Contains unit tests for workspace creation, domain operations,
/// aggregate restoration and persisted revision handling.
/// </summary>
/// <remarks>
/// These tests verify workspace domain invariants independently of
/// the persistence and application layers.
/// </remarks>
public sealed class WorkspaceTests
{
    /// <summary>
    /// Verifies that creating a temporary workspace initializes an empty
    /// workspace with the expected default state.
    /// </summary>
    [Fact]
    public void CreateTemporary_CreatesEmptyTemporaryWorkspace()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();

        // Act
        Workspace workspace =
            Workspace.CreateTemporary(workspaceId);

        // Assert
        Assert.Equal(
            workspaceId,
            workspace.Id);

        Assert.Equal(
            WorkspaceType.Temporary,
            workspace.TypeOfWorkspace);

        Assert.Null(workspace.Name);
        Assert.Null(workspace.Description);
        Assert.Empty(workspace.Memberships);
        Assert.Null(workspace.LastActiveDocumentId);
        Assert.NotEqual(default, workspace.LastUpdated);
        Assert.Equal(0, workspace.Revision);
    }

    /// <summary>
    /// Verifies that creating a persistent workspace initializes the
    /// supplied name and the expected default state.
    /// </summary>
    [Fact]
    public void CreatePersistent_CreatesNamedPersistentWorkspace()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        const string workspaceName = "Research";

        // Act
        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                workspaceName);

        // Assert
        Assert.Equal(
            workspaceId,
            workspace.Id);

        Assert.Equal(
            WorkspaceType.Persistent,
            workspace.TypeOfWorkspace);

        Assert.Equal(
            workspaceName,
            workspace.Name);

        Assert.Null(workspace.Description);

        Assert.NotEqual(
            default,
            workspace.LastUpdated);

        Assert.Equal(
            0,
            workspace.Revision);
    }

    /// <summary>
    /// Verifies that adding documents assigns each membership the next
    /// available order value.
    /// </summary>
    [Fact]
    public void AddDocument_AddsMembershipWithNextOrder()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        // Act
        workspace.AddDocument(firstDocumentId);
        workspace.AddDocument(secondDocumentId);

        // Assert
        Assert.Collection(
            workspace.Memberships,
            firstMembership =>
            {
                Assert.Equal(
                    firstDocumentId,
                    firstMembership.DocumentId);

                Assert.Equal(
                    0,
                    firstMembership.Order);
            },
            secondMembership =>
            {
                Assert.Equal(
                    secondDocumentId,
                    secondMembership.DocumentId);

                Assert.Equal(
                    1,
                    secondMembership.Order);
            });
    }

    /// <summary>
    /// Verifies that adding a document that is already a workspace
    /// member is rejected.
    /// </summary>
    [Fact]
    public void AddDocument_RejectsDuplicateMembership()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        Guid documentId = Guid.NewGuid();

        workspace.AddDocument(documentId);

        // Act
        void action() => workspace.AddDocument(documentId);

        // Assert
        Assert.Throws<InvalidOperationException>(action);
    }

    /// <summary>
    /// Verifies that the same document can belong to multiple workspaces
    /// without violating workspace membership rules.
    /// </summary>
    [Fact]
    public void AddDocument_AllowsSameDocumentInMultipleWorkspaces()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        Workspace firstWorkspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        Workspace secondWorkspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        // Act
        firstWorkspace.AddDocument(documentId);
        secondWorkspace.AddDocument(documentId);

        // Assert
        Assert.Contains(
            firstWorkspace.Memberships,
            membership => membership.DocumentId == documentId);

        Assert.Contains(
            secondWorkspace.Memberships,
            membership => membership.DocumentId == documentId);
    }

    /// <summary>
    /// Verifies that removing a document deletes its membership from
    /// the workspace.
    /// </summary>
    [Fact]
    public void RemoveDocument_RemovesMembership()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        Guid documentId = Guid.NewGuid();

        workspace.AddDocument(documentId);

        // Act
        workspace.RemoveDocument(documentId);

        // Assert
        Assert.Empty(workspace.Memberships);
    }

    /// <summary>
    /// Verifies that removing the last active document clears the
    /// workspace's last-active-document selection.
    /// </summary>
    [Fact]
    public void RemoveDocument_ClearsLastActiveDocumentWhenRemoved()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        Guid documentId = Guid.NewGuid();

        workspace.AddDocument(documentId);
        workspace.SetLastActiveDocument(documentId);

        // Act
        workspace.RemoveDocument(documentId);

        // Assert
        Assert.Null(workspace.LastActiveDocumentId);
    }

    /// <summary>
    /// Verifies that a document cannot be selected as the last active
    /// document unless it belongs to the workspace.
    /// </summary>
    [Fact]
    public void SetLastActiveDocument_RequiresWorkspaceMembership()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        Guid documentId = Guid.NewGuid();

        // Act
        void action() => workspace.SetLastActiveDocument(documentId);

        // Assert
        Assert.Throws<InvalidOperationException>(action);
    }

    /// <summary>
    /// Verifies that a workspace member can be selected as the
    /// last active document.
    /// </summary>
    [Fact]
    public void SetLastActiveDocument_AllowsWorkspaceMember()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        Guid documentId = Guid.NewGuid();

        workspace.AddDocument(documentId);

        // Act
        workspace.SetLastActiveDocument(documentId);

        // Assert
        Assert.Equal(
            documentId,
            workspace.LastActiveDocumentId);
    }

    /// <summary>
    /// Verifies that renaming a persistent workspace updates its name.
    /// </summary>
    [Fact]
    public void Rename_PersistentWorkspaceChangesName()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Original");

        const string newName = "Renamed";

        // Act
        workspace.Rename(newName);

        // Assert
        Assert.Equal(
            newName,
            workspace.Name);
    }

    /// <summary>
    /// Verifies that renaming a temporary workspace is rejected.
    /// </summary>
    [Fact]
    public void Rename_TemporaryWorkspaceIsRejected()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreateTemporary(Guid.NewGuid());

        // Act
        void action() => workspace.Rename("Renamed");

        // Assert
        Assert.Throws<InvalidOperationException>(action);
    }

    /// <summary>
    /// Verifies that restoring a workspace with duplicate document
    /// memberships is rejected.
    /// </summary>
    [Fact]
    public void Restore_RejectsDuplicateDocumentMembership()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        WorkspaceDocumentMembership firstMembership =
            WorkspaceDocumentMembership.Create(
                documentId,
                0);

        WorkspaceDocumentMembership duplicateMembership =
            WorkspaceDocumentMembership.Create(
                documentId,
                1);

        // Act
        void action() => Workspace.Restore(
                Guid.NewGuid(),
                "Research",
                null,
                WorkspaceType.Persistent,
                [
                    firstMembership,
                    duplicateMembership
                ],
                null,
                DateTimeOffset.UtcNow);

        // Assert
        Assert.Throws<ArgumentException>(action);
    }

    /// <summary>
    /// Verifies that restoring a workspace with duplicate membership
    /// order values is rejected.
    /// </summary>
    [Fact]
    public void Restore_RejectsDuplicateMembershipOrder()
    {
        // Arrange
        WorkspaceDocumentMembership firstMembership =
            WorkspaceDocumentMembership.Create(
                Guid.NewGuid(),
                0);

        WorkspaceDocumentMembership secondMembership =
            WorkspaceDocumentMembership.Create(
                Guid.NewGuid(),
                0);

        // Act
        void action() => Workspace.Restore(
                Guid.NewGuid(),
                "Research",
                null,
                WorkspaceType.Persistent,
                [
                    firstMembership,
                    secondMembership
                ],
                null,
                DateTimeOffset.UtcNow);

        // Assert
        Assert.Throws<ArgumentException>(action);
    }

    /// <summary>
    /// Verifies that restoring a workspace with a last active document
    /// that is not a workspace member is rejected.
    /// </summary>
    [Fact]
    public void Restore_RejectsLastActiveDocumentThatIsNotAMember()
    {
        // Arrange
        WorkspaceDocumentMembership membership =
            WorkspaceDocumentMembership.Create(
                Guid.NewGuid(),
                0);

        Guid nonMemberDocumentId = Guid.NewGuid();

        // Act
        void action() => Workspace.Restore(
                Guid.NewGuid(),
                "Research",
                null,
                WorkspaceType.Persistent,
                [membership],
                nonMemberDocumentId,
                DateTimeOffset.UtcNow);

        // Assert
        Assert.Throws<ArgumentException>(action);
    }

    /// <summary>
    /// Verifies that restoring a workspace preserves its metadata,
    /// memberships, last active document and persisted revision.
    /// </summary>
    [Fact]
    public void Restore_PreservesMembershipsAndLastActiveDocument()
    {
        // Arrange
        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();
        DateTimeOffset lastUpdated = DateTimeOffset.UtcNow;

        WorkspaceDocumentMembership firstMembership =
            WorkspaceDocumentMembership.Create(
                firstDocumentId,
                0);

        WorkspaceDocumentMembership secondMembership =
            WorkspaceDocumentMembership.Create(
                secondDocumentId,
                1);

        // Act
        Workspace workspace =
            Workspace.Restore(
                Guid.NewGuid(),
                "Research",
                "Research workspace",
                WorkspaceType.Persistent,
                [
                    firstMembership,
                    secondMembership
                ],
                secondDocumentId,
                lastUpdated,
                7);

        // Assert
        Assert.Equal(
            WorkspaceType.Persistent,
            workspace.TypeOfWorkspace);

        Assert.Equal(
            "Research",
            workspace.Name);

        Assert.Equal(
            "Research workspace",
            workspace.Description);

        Assert.Equal(
            lastUpdated,
            workspace.LastUpdated);

        Assert.Equal(
            7,
            workspace.Revision);

        Assert.Collection(
            workspace.Memberships,
            restoredFirst =>
            {
                Assert.Equal(
                    firstDocumentId,
                    restoredFirst.DocumentId);

                Assert.Equal(
                    0,
                    restoredFirst.Order);
            },
            restoredSecond =>
            {
                Assert.Equal(
                    secondDocumentId,
                    restoredSecond.DocumentId);

                Assert.Equal(
                    1,
                    restoredSecond.Order);
            });

        Assert.Equal(
            secondDocumentId,
            workspace.LastActiveDocumentId);
    }

    /// <summary>
    /// Verifies that applying a persisted revision creates a new
    /// workspace aggregate while preserving its existing business state.
    /// </summary>
    [Fact]
    public void WithPersistedRevision_ReturnsCopyWithUpdatedRevisionAndPreservesAggregate()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Research",
                "Research workspace");

        workspace.AddDocument(documentId);
        workspace.SetLastActiveDocument(documentId);

        DateTimeOffset originalLastUpdated =
            workspace.LastUpdated;

        // Act
        Workspace updatedWorkspace =
            workspace.WithPersistedRevision(5);

        // Assert
        Assert.NotSame(
            workspace,
            updatedWorkspace);

        Assert.Equal(
            workspaceId,
            updatedWorkspace.Id);

        Assert.Equal(
            "Research",
            updatedWorkspace.Name);

        Assert.Equal(
            "Research workspace",
            updatedWorkspace.Description);

        Assert.Equal(
            WorkspaceType.Persistent,
            updatedWorkspace.TypeOfWorkspace);

        Assert.Equal(
            5,
            updatedWorkspace.Revision);

        Assert.Equal(
            originalLastUpdated,
            updatedWorkspace.LastUpdated);

        Assert.Equal(
            documentId,
            updatedWorkspace.LastActiveDocumentId);

        Assert.Equal(
            workspace.Memberships,
            updatedWorkspace.Memberships);

        // Applying a persisted revision must not mutate the original aggregate.
        Assert.Equal(
            0,
            workspace.Revision);
    }

    /// <summary>
    /// Verifies that applying a negative persisted revision is rejected
    /// without changing the original workspace.
    /// </summary>
    [Fact]
    public void WithPersistedRevision_RejectsNegativeRevision()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Research");

        // Act
        void action() => workspace.WithPersistedRevision(-1);

        // Assert
        Assert.Throws<ArgumentOutOfRangeException>(action);

        Assert.Equal(
            0,
            workspace.Revision);
    }

    /// <summary>
    /// Verifies that a temporary workspace cannot be assigned a
    /// persisted revision.
    /// </summary>
    [Fact]
    public void WithPersistedRevision_RejectsTemporaryWorkspace()
    {
        // Arrange
        Workspace workspace =
            Workspace.CreateTemporary(
                Guid.NewGuid());

        // Act
        void action() => workspace.WithPersistedRevision(1);

        // Assert
        Assert.Throws<InvalidOperationException>(action);

        Assert.Equal(
            0,
            workspace.Revision);
    }

    /// <summary>
    /// Verifies that restoring a workspace with a negative revision
    /// is rejected.
    /// </summary>
    [Fact]
    public void Restore_RejectsNegativeRevision()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();

        // Act
        void action() => Workspace.Restore(
                workspaceId,
                "Research",
                null,
                WorkspaceType.Persistent,
                [],
                null,
                DateTimeOffset.UtcNow,
                -1);

        // Assert
        Assert.Throws<ArgumentOutOfRangeException>(action);
    }

    /// <summary>
    /// Verifies that restoring a temporary workspace with a nonzero
    /// persisted revision is rejected.
    /// </summary>
    [Fact]
    public void Restore_RejectsPersistedRevisionForTemporaryWorkspace()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();

        // Act
        void action() => Workspace.Restore(
                workspaceId,
                null,
                null,
                WorkspaceType.Temporary,
                [],
                null,
                DateTimeOffset.UtcNow,
                1);

        // Assert
        Assert.Throws<ArgumentException>(action);
    }
}
