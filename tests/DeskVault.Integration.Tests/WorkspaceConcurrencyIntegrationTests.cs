using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Workspaces.Commands.AddDocumentToWorkspace;
using DeskVault.Application.Workspaces.Commands.CloseWorkspace;
using DeskVault.Application.Workspaces.Commands.CreateWorkspace;
using DeskVault.Application.Workspaces.Commands.DeleteWorkspace;
using DeskVault.Application.Workspaces.Commands.OpenWorkspace;
using DeskVault.Application.Workspaces.Commands.RenameWorkspace;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceDescription;
using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Domain.Documents;
using DeskVault.Domain.Workspaces;
using Microsoft.Extensions.DependencyInjection;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies persistent workspace concurrency across independently composed
/// application providers using the production encrypted SQLite database.
/// </summary>
/// <remarks>
/// Each scenario initializes the encrypted vault through the first provider.
/// The second provider remains independently composed and authenticated but
/// reuses the initialized database, keeping the scenarios focused on workspace
/// revision and stale-state concurrency rather than duplicate startup migrations.
/// </remarks>
public sealed class WorkspaceConcurrencyIntegrationTests
{
    /// <summary>
    /// Verifies stale workspace updates are rejected, successful revisions
    /// can be refreshed and retried, and stale membership cannot restore a
    /// document removed by another provider.
    /// </summary>
    [Fact]
    public async Task WorkspaceMutations_WhenIndependentProvidersUseStaleRevisions_RejectStaleStateAndAllowRefreshAndRetry()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        ServiceProvider firstProvider =
            environment.CreateServiceProvider();

        await EncryptedActiveVaultTestEnvironment.InitializeAsync(
            firstProvider,
            cancellationToken);

        ServiceProvider secondProvider =
            environment.CreateServiceProvider();

        Document firstDocument =
            await ImportDocumentAsync(
                firstProvider,
                environment.RootDirectory,
                "workspace-concurrency-first.txt",
                "First document for encrypted workspace concurrency.",
                cancellationToken);

        Document secondDocument =
            await ImportDocumentAsync(
                firstProvider,
                environment.RootDirectory,
                "workspace-concurrency-second.txt",
                "Second document for encrypted workspace concurrency.",
                cancellationToken);

        Workspace createdWorkspace =
            await CreatePersistentWorkspaceAsync(
                firstProvider,
                "Concurrent Workspace",
                "Initial description",
                [firstDocument.Id],
                cancellationToken);

        Workspace initiallyLoadedBySecondProvider =
            await OpenWorkspaceAsync(
                secondProvider,
                createdWorkspace.Id,
                cancellationToken);

        Assert.Equal(
            createdWorkspace.Revision,
            initiallyLoadedBySecondProvider.Revision);

        IActiveWorkspaceRegistry firstRegistry =
            firstProvider.GetRequiredService<
                IActiveWorkspaceRegistry>();

        IActiveWorkspaceRegistry secondRegistry =
            secondProvider.GetRequiredService<
                IActiveWorkspaceRegistry>();

        IWorkspaceRepository firstWorkspaceRepository =
            firstProvider.GetRequiredService<
                IWorkspaceRepository>();

        IWorkspaceRepository secondWorkspaceRepository =
            secondProvider.GetRequiredService<
                IWorkspaceRepository>();

        // Act 1: Provider A commits a workspace description update.
        UpdateWorkspaceDescriptionResult firstUpdate =
            await firstProvider.GetRequiredService<
                UpdateWorkspaceDescriptionHandler>()
                .HandleAsync(
                    new UpdateWorkspaceDescriptionCommand(
                        createdWorkspace.Id,
                        "Committed by provider A"),
                    cancellationToken);

        // Assert 1: the successful mutation publishes the new revision.
        Assert.Equal(
            UpdateWorkspaceDescriptionResultStatus.Success,
            firstUpdate.Status);

        Assert.NotNull(
            firstUpdate.Workspace);

        long firstCommittedRevision =
            firstUpdate.Workspace.Revision;

        Assert.Equal(
            createdWorkspace.Revision + 1,
            firstCommittedRevision);

        Assert.Equal(
            "Committed by provider A",
            firstUpdate.Workspace.Description);

        // Provider B still holds the revision it originally loaded.
        Workspace staleUpdateSnapshot =
            Assert.IsType<Workspace>(
                secondRegistry.Get(
                    createdWorkspace.Id));

        Assert.Equal(
            createdWorkspace.Revision,
            staleUpdateSnapshot.Revision);

        // Act 2: Provider B attempts to overwrite the newer state.
        WorkspaceConcurrencyConflictException updateConflict =
            await Assert.ThrowsAsync<
                WorkspaceConcurrencyConflictException>(
                () =>
                    secondProvider.GetRequiredService<
                        UpdateWorkspaceDescriptionHandler>()
                        .HandleAsync(
                            new UpdateWorkspaceDescriptionCommand(
                                createdWorkspace.Id,
                                "Stale update from provider B"),
                            cancellationToken));

        // Assert 2: the stale revision is rejected and B's active snapshot
        // remains unchanged.
        Assert.Equal(
            createdWorkspace.Id,
            updateConflict.WorkspaceId);

        Assert.Equal(
            staleUpdateSnapshot.Revision,
            updateConflict.ExpectedRevision);

        Assert.Equal(
            firstCommittedRevision,
            updateConflict.CurrentRevision);

        Assert.Same(
            staleUpdateSnapshot,
            secondRegistry.Get(
                createdWorkspace.Id));

        Assert.Equal(
            "Initial description",
            staleUpdateSnapshot.Description);

        Workspace persistedAfterConflict =
            Assert.IsType<Workspace>(
                await secondWorkspaceRepository.GetByIdAsync(
                    createdWorkspace.Id,
                    cancellationToken));

        Assert.Equal(
            "Committed by provider A",
            persistedAfterConflict.Description);

        Assert.Equal(
            firstCommittedRevision,
            persistedAfterConflict.Revision);

        // Act 3: Provider B closes its stale snapshot and reloads the
        // authoritative workspace revision from encrypted persistence.
        Workspace refreshedWorkspace =
            await RefreshWorkspaceAsync(
                secondProvider,
                createdWorkspace.Id,
                cancellationToken);

        // Assert 3: refresh observes the committed state.
        Assert.Equal(
            firstCommittedRevision,
            refreshedWorkspace.Revision);

        Assert.Equal(
            "Committed by provider A",
            refreshedWorkspace.Description);

        // Provider B can now retry using the refreshed revision.
        UpdateWorkspaceDescriptionResult retriedUpdate =
            await secondProvider.GetRequiredService<
                UpdateWorkspaceDescriptionHandler>()
                .HandleAsync(
                    new UpdateWorkspaceDescriptionCommand(
                        createdWorkspace.Id,
                        "Committed after refresh and retry"),
                    cancellationToken);

        Assert.Equal(
            UpdateWorkspaceDescriptionResultStatus.Success,
            retriedUpdate.Status);

        Assert.NotNull(
            retriedUpdate.Workspace);

        long secondCommittedRevision =
            retriedUpdate.Workspace.Revision;

        Assert.Equal(
            firstCommittedRevision + 1,
            secondCommittedRevision);

        Assert.Equal(
            "Committed after refresh and retry",
            retriedUpdate.Workspace.Description);

        // Act 4: Provider A removes the first document. The production
        // removal handler deletes the artifact and metadata and removes
        // workspace membership in its persistence transaction.
        RemoveDocumentResult removalResult =
            await firstProvider.GetRequiredService<
                RemoveDocumentHandler>()
                .HandleAsync(
                    new RemoveDocumentCommand(
                        firstDocument.Id),
                    cancellationToken);

        // Assert 4: document removal and workspace membership cleanup succeed.
        Assert.Equal(
            RemoveDocumentResultStatus.Success,
            removalResult.Status);

        Assert.False(
            File.Exists(
                firstDocument.StoredFilePath));

        Assert.Null(
            await firstProvider.GetRequiredService<
                IDocumentRepository>()
                .GetByIdAsync(
                    firstDocument.Id,
                    cancellationToken));

        Workspace workspaceAfterRemoval =
            Assert.IsType<Workspace>(
                await firstWorkspaceRepository.GetByIdAsync(
                    createdWorkspace.Id,
                    cancellationToken));

        long removalCommittedRevision =
            workspaceAfterRemoval.Revision;

        Assert.Equal(
            secondCommittedRevision + 1,
            removalCommittedRevision);

        Assert.DoesNotContain(
            workspaceAfterRemoval.Memberships,
            membership =>
                membership.DocumentId == firstDocument.Id);

        // Provider B has not refreshed since the document removal.
        Workspace staleMembershipSnapshot =
            Assert.IsType<Workspace>(
                secondRegistry.Get(
                    createdWorkspace.Id));

        Assert.Equal(
            secondCommittedRevision,
            staleMembershipSnapshot.Revision);

        Assert.Contains(
            staleMembershipSnapshot.Memberships,
            membership =>
                membership.DocumentId == firstDocument.Id);

        // Act 5: Provider B attempts to add the second document using its
        // stale aggregate, which still contains the removed first document.
        WorkspaceConcurrencyConflictException membershipConflict =
            await Assert.ThrowsAsync<
                WorkspaceConcurrencyConflictException>(
                () =>
                    secondProvider.GetRequiredService<
                        AddDocumentToWorkspaceHandler>()
                        .HandleAsync(
                            new AddDocumentToWorkspaceCommand(
                                createdWorkspace.Id,
                                secondDocument.Id),
                            cancellationToken));

        // Assert 5: the stale membership replacement cannot restore the
        // removed document or publish a new active snapshot.
        Assert.Equal(
            secondCommittedRevision,
            membershipConflict.ExpectedRevision);

        Assert.Equal(
            removalCommittedRevision,
            membershipConflict.CurrentRevision);

        Assert.Same(
            staleMembershipSnapshot,
            secondRegistry.Get(
                createdWorkspace.Id));

        Assert.Contains(
            staleMembershipSnapshot.Memberships,
            membership =>
                membership.DocumentId == firstDocument.Id);

        Assert.DoesNotContain(
            staleMembershipSnapshot.Memberships,
            membership =>
                membership.DocumentId == secondDocument.Id);

        Workspace persistedAfterMembershipConflict =
            Assert.IsType<Workspace>(
                await secondWorkspaceRepository.GetByIdAsync(
                    createdWorkspace.Id,
                    cancellationToken));

        Assert.Equal(
            removalCommittedRevision,
            persistedAfterMembershipConflict.Revision);

        Assert.DoesNotContain(
            persistedAfterMembershipConflict.Memberships,
            membership =>
                membership.DocumentId == firstDocument.Id);

        Assert.DoesNotContain(
            persistedAfterMembershipConflict.Memberships,
            membership =>
                membership.DocumentId == secondDocument.Id);

        // Act 6: refresh provider B after the rejected membership update.
        Workspace refreshedAfterRemoval =
            await RefreshWorkspaceAsync(
                secondProvider,
                createdWorkspace.Id,
                cancellationToken);

        // Assert 6: refresh does not restore the removed membership.
        Assert.Equal(
            removalCommittedRevision,
            refreshedAfterRemoval.Revision);

        Assert.DoesNotContain(
            refreshedAfterRemoval.Memberships,
            membership =>
                membership.DocumentId == firstDocument.Id);

        // A new membership operation can now use the current revision.
        AddDocumentToWorkspaceResult successfulAddition =
            await secondProvider.GetRequiredService<
                AddDocumentToWorkspaceHandler>()
                .HandleAsync(
                    new AddDocumentToWorkspaceCommand(
                        createdWorkspace.Id,
                        secondDocument.Id),
                    cancellationToken);

        Assert.Equal(
            AddDocumentToWorkspaceResultStatus.Success,
            successfulAddition.Status);

        Assert.NotNull(
            successfulAddition.Workspace);

        Assert.Equal(
            removalCommittedRevision + 1,
            successfulAddition.Workspace.Revision);

        Assert.DoesNotContain(
            successfulAddition.Workspace.Memberships,
            membership =>
                membership.DocumentId == firstDocument.Id);

        Assert.Contains(
            successfulAddition.Workspace.Memberships,
            membership =>
                membership.DocumentId == secondDocument.Id);

        // Final verification through the other provider's independent
        // repository confirms the authoritative encrypted database state.
        Workspace finalPersistedWorkspace =
            Assert.IsType<Workspace>(
                await firstWorkspaceRepository.GetByIdAsync(
                    createdWorkspace.Id,
                    cancellationToken));

        Assert.Equal(
            successfulAddition.Workspace.Revision,
            finalPersistedWorkspace.Revision);

        WorkspaceDocumentMembership finalMembership =
            Assert.Single(
                finalPersistedWorkspace.Memberships);

        Assert.Equal(
            secondDocument.Id,
            finalMembership.DocumentId);

        Assert.NotNull(
            await firstProvider.GetRequiredService<
                IDocumentRepository>()
                .GetByIdAsync(
                    secondDocument.Id,
                    cancellationToken));
    }

    /// <summary>
    /// Verifies that a stale workspace deletion cannot remove a workspace
    /// after another provider has committed a newer revision.
    /// </summary>
    [Fact]
    public async Task DeleteWorkspace_WhenAnotherProviderHasCommittedNewerRevision_RejectsStaleDeleteAndAllowsDeleteAfterRefresh()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        ServiceProvider firstProvider =
            environment.CreateServiceProvider();

        await EncryptedActiveVaultTestEnvironment.InitializeAsync(
            firstProvider,
            cancellationToken);

        ServiceProvider secondProvider =
            environment.CreateServiceProvider();

        Workspace createdWorkspace =
            await CreatePersistentWorkspaceAsync(
                firstProvider,
                "Workspace Before Rename",
                "Workspace for stale-delete concurrency validation",
                [],
                cancellationToken);

        Workspace loadedBySecondProvider =
            await OpenWorkspaceAsync(
                secondProvider,
                createdWorkspace.Id,
                cancellationToken);

        IActiveWorkspaceRegistry secondRegistry =
            secondProvider.GetRequiredService<
                IActiveWorkspaceRegistry>();

        IWorkspaceRepository firstWorkspaceRepository =
            firstProvider.GetRequiredService<
                IWorkspaceRepository>();

        // Act 1: Provider A commits a rename, advancing the persisted revision.
        RenameWorkspaceResult renameResult =
            await firstProvider.GetRequiredService<
                RenameWorkspaceHandler>()
                .HandleAsync(
                    new RenameWorkspaceCommand(
                        createdWorkspace.Id,
                        "Workspace Renamed by Provider A"),
                    cancellationToken);

        Assert.Equal(
            RenameWorkspaceResultStatus.Success,
            renameResult.Status);

        Assert.NotNull(
            renameResult.Workspace);

        long committedRevision =
            renameResult.Workspace.Revision;

        Assert.Equal(
            createdWorkspace.Revision + 1,
            committedRevision);

        // Provider B still holds the earlier revision.
        Workspace staleDeleteSnapshot =
            Assert.IsType<Workspace>(
                secondRegistry.Get(
                    createdWorkspace.Id));

        Assert.Equal(
            loadedBySecondProvider.Revision,
            staleDeleteSnapshot.Revision);

        // Act 2: Provider B attempts deletion using the stale revision.
        WorkspaceConcurrencyConflictException deleteConflict =
            await Assert.ThrowsAsync<
                WorkspaceConcurrencyConflictException>(
                () =>
                    secondProvider.GetRequiredService<
                        DeleteWorkspaceHandler>()
                        .HandleAsync(
                            new DeleteWorkspaceCommand(
                                createdWorkspace.Id),
                            cancellationToken));

        // Assert 2: the stale deletion is rejected, and the workspace
        // remains both persisted and active in provider B.
        Assert.Equal(
            staleDeleteSnapshot.Revision,
            deleteConflict.ExpectedRevision);

        Assert.Equal(
            committedRevision,
            deleteConflict.CurrentRevision);

        Assert.Same(
            staleDeleteSnapshot,
            secondRegistry.Get(
                createdWorkspace.Id));

        Workspace persistedAfterRejectedDelete =
            Assert.IsType<Workspace>(
                await firstWorkspaceRepository.GetByIdAsync(
                    createdWorkspace.Id,
                    cancellationToken));

        Assert.Equal(
            committedRevision,
            persistedAfterRejectedDelete.Revision);

        Assert.Equal(
            "Workspace Renamed by Provider A",
            persistedAfterRejectedDelete.Name);

        // Act 3: Provider B refreshes and retries deletion.
        Workspace refreshedWorkspace =
            await RefreshWorkspaceAsync(
                secondProvider,
                createdWorkspace.Id,
                cancellationToken);

        Assert.Equal(
            committedRevision,
            refreshedWorkspace.Revision);

        DeleteWorkspaceResult deleteResult =
            await secondProvider.GetRequiredService<
                DeleteWorkspaceHandler>()
                .HandleAsync(
                    new DeleteWorkspaceCommand(
                        createdWorkspace.Id),
                    cancellationToken);

        // Assert 3: the current revision permits deletion.
        Assert.Equal(
            DeleteWorkspaceResultStatus.Success,
            deleteResult.Status);

        Assert.Null(
            secondRegistry.Get(
                createdWorkspace.Id));

        Assert.Null(
            await firstWorkspaceRepository.GetByIdAsync(
                createdWorkspace.Id,
                cancellationToken));
    }

    /// <summary>
    /// Imports a real encrypted document through the production Application
    /// handler and returns the persisted document metadata.
    /// </summary>
    private static async Task<Document> ImportDocumentAsync(
        ServiceProvider serviceProvider,
        string rootDirectory,
        string fileName,
        string content,
        CancellationToken cancellationToken)
    {
        string sourceFilePath =
            Path.Combine(
                rootDirectory,
                fileName);

        await File.WriteAllTextAsync(
            sourceFilePath,
            content,
            cancellationToken);

        ImportDocumentResult importResult =
            await serviceProvider.GetRequiredService<
                ImportDocumentHandler>()
                .HandleAsync(
                    new ImportDocumentCommand(
                        sourceFilePath,
                        Path.GetFileNameWithoutExtension(fileName)),
                    cancellationToken);

        Assert.Equal(
            ImportDocumentResultStatus.Success,
            importResult.Status);

        Assert.NotNull(
            importResult.DocumentId);

        Document? document =
            await serviceProvider.GetRequiredService<
                IDocumentRepository>()
                .GetByIdAsync(
                    importResult.DocumentId.Value,
                    cancellationToken);

        Assert.NotNull(
            document);

        Assert.True(
            File.Exists(
                document.StoredFilePath));

        return document;
    }

    /// <summary>
    /// Creates a persistent workspace through the production Application handler.
    /// </summary>
    private static async Task<Workspace> CreatePersistentWorkspaceAsync(
        ServiceProvider serviceProvider,
        string name,
        string description,
        IReadOnlyCollection<Guid> documentIds,
        CancellationToken cancellationToken)
    {
        CreateWorkspaceResult result =
            await serviceProvider.GetRequiredService<
                CreateWorkspaceHandler>()
                .HandleAsync(
                    new CreateWorkspaceCommand(
                        name,
                        description,
                        IsPersistent: true,
                        DocumentIds: documentIds),
                    cancellationToken);

        Assert.Equal(
            CreateWorkspaceResultStatus.Success,
            result.Status);

        Assert.NotNull(
            result.Workspace);

        return result.Workspace;
    }

    /// <summary>
    /// Opens a persistent workspace in the supplied provider's independent
    /// active workspace registry.
    /// </summary>
    private static async Task<Workspace> OpenWorkspaceAsync(
        ServiceProvider serviceProvider,
        Guid workspaceId,
        CancellationToken cancellationToken)
    {
        OpenWorkspaceResult result =
            await serviceProvider.GetRequiredService<
                OpenWorkspaceHandler>()
                .HandleAsync(
                    new OpenWorkspaceCommand(
                        workspaceId),
                    cancellationToken);

        Assert.Equal(
            OpenWorkspaceResultStatus.Activated,
            result.Status);

        Assert.NotNull(
            result.Workspace);

        return result.Workspace;
    }

    /// <summary>
    /// Closes a process-local workspace snapshot and reloads its persisted
    /// state and authoritative revision.
    /// </summary>
    private static async Task<Workspace> RefreshWorkspaceAsync(
        ServiceProvider serviceProvider,
        Guid workspaceId,
        CancellationToken cancellationToken)
    {
        CloseWorkspaceResult closeResult =
            await serviceProvider.GetRequiredService<
                CloseWorkspaceHandler>()
                .HandleAsync(
                    new CloseWorkspaceCommand(
                        workspaceId),
                    cancellationToken);

        Assert.Equal(
            CloseWorkspaceResultStatus.Success,
            closeResult.Status);

        return await OpenWorkspaceAsync(
            serviceProvider,
            workspaceId,
            cancellationToken);
    }
}
