using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Workspaces.Commands.AddDocumentToWorkspace;
using DeskVault.Application.Workspaces.Commands.RemoveDocumentFromWorkspace;
using DeskVault.Application.Workspaces.Commands.RenameWorkspace;
using DeskVault.Application.Workspaces.Commands.SaveTemporaryWorkspace;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceDescription;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceLastActiveDocument;
using DeskVault.Domain.Documents;
using DeskVault.Domain.Workspaces;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Services.Workspace;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies workspace-level operation admission, draining and resume semantics.
/// </summary>
public sealed class WorkspacePresentationQuiescenceTests
{
    /// <summary>
    /// Verifies that quiescence awaits an already-running workspace event
    /// operation and prevents another event from entering until resume.
    /// </summary>
    [Fact]
    public async Task QuiesceAsync_WhenWorkspaceEventOperationIsActive_WaitsAndBlocksNewEventsUntilResumed()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        var firstListQueryStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var firstListQueryCompletion =
            new TaskCompletionSource<IReadOnlyList<Document>>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var secondPickerShown = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        int listQueryCount = 0;
        var documentRepository = new Mock<IDocumentRepository>(MockBehavior.Strict);
        documentRepository
            .Setup(repository => repository.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                int invocation = Interlocked.Increment(ref listQueryCount);

                if (invocation == 1)
                {
                    firstListQueryStarted.TrySetResult();
                    return firstListQueryCompletion.Task;
                }

                return Task.FromResult<IReadOnlyList<Document>>([]);
            });

        var workspaceRepository = new Mock<IWorkspaceRepository>();
        var activeWorkspaceRegistry = new Mock<IActiveWorkspaceRegistry>();
        var dialogService = new Mock<IWorkspaceDialogService>();
        dialogService
            .Setup(service => service.ShowDocumentPicker(
                It.IsAny<IReadOnlyList<ListDocumentResult>>(),
                It.IsAny<IEnumerable<Guid>>(),
                It.IsAny<long>()))
            .Callback<IReadOnlyList<ListDocumentResult>, IEnumerable<Guid>, long>(
                (_, _, _) =>
                {
                    if (Volatile.Read(ref listQueryCount) >= 2)
                    {
                        secondPickerShown.TrySetResult();
                    }
                })
            .Returns((WorkspaceDocumentSelectionResult?)null);

        var applicationSecuritySession = new Mock<IApplicationSecuritySession>();
        applicationSecuritySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        var view = new Mock<IWorkspacePresentationView>();

        var presentation = CreatePresentation(
            Guid.NewGuid(),
            documentRepository.Object,
            workspaceRepository.Object,
            activeWorkspaceRegistry.Object,
            dialogService.Object,
            applicationSecuritySession.Object,
            view.Object);

        try
        {
            // Start a workspace event operation and hold its repository query open.
            view.Raise(
                workspaceView => workspaceView.AddDocumentsRequested += null,
                EventArgs.Empty);

            await firstListQueryStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

            // Act: quiescence must wait for the admitted event operation.
            Task quiescenceTask = presentation.QuiesceAsync();

            Assert.False(quiescenceTask.IsCompleted);

            // A second UI event during quiescence must not enter the operation pipeline.
            view.Raise(
                workspaceView => workspaceView.AddDocumentsRequested += null,
                EventArgs.Empty);

            Assert.Equal(1, Volatile.Read(ref listQueryCount));

            firstListQueryCompletion.TrySetResult([]);

            await quiescenceTask.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

            Assert.Equal(1, Volatile.Read(ref listQueryCount));

            // Resume reopens admission without disposing the workspace presentation.
            presentation.ResumeAfterQuiescence();

            view.Raise(
                workspaceView => workspaceView.AddDocumentsRequested += null,
                EventArgs.Empty);

            await secondPickerShown.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

            Assert.Equal(2, Volatile.Read(ref listQueryCount));
        }
        finally
        {
            firstListQueryCompletion.TrySetResult([]);
            presentation.Dispose();
        }
    }

    /// <summary>
    /// Creates a workspace presentation with isolated Application dependencies
    /// and the supplied event source and security session.
    /// </summary>
    /// <param name="workspaceId">The identity assigned to the workspace.</param>
    /// <param name="documentRepository">The repository used by workspace event handlers.</param>
    /// <param name="workspaceRepository">The persistence boundary for workspace mutations.</param>
    /// <param name="activeWorkspaceRegistry">The active workspace snapshot registry.</param>
    /// <param name="dialogService">The dialog boundary used by workspace event handlers.</param>
    /// <param name="applicationSecuritySession">The authenticated test security session.</param>
    /// <param name="view">The workspace event source and passive view.</param>
    /// <returns>A workspace presentation with no child document presentations.</returns>
    private static WorkspacePresentation CreatePresentation(
        Guid workspaceId,
        IDocumentRepository documentRepository,
        IWorkspaceRepository workspaceRepository,
        IActiveWorkspaceRegistry activeWorkspaceRegistry,
        IWorkspaceDialogService dialogService,
        IApplicationSecuritySession applicationSecuritySession,
        IWorkspacePresentationView view)
    {
        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>(MockBehavior.Strict);

        var listDocumentsHandler = new DeskVault.Application.Documents.Queries.ListDocuments.ListDocumentsHandler(
            documentRepository,
            NullLogger<DeskVault.Application.Documents.Queries.ListDocuments.ListDocumentsHandler>.Instance);

        var addDocumentToWorkspaceHandler = new AddDocumentToWorkspaceHandler(
            documentRepository,
            workspaceRepository,
            activeWorkspaceRegistry,
            NullLogger<AddDocumentToWorkspaceHandler>.Instance);

        var removeDocumentFromWorkspaceHandler = new RemoveDocumentFromWorkspaceHandler(
            workspaceRepository,
            activeWorkspaceRegistry,
            NullLogger<RemoveDocumentFromWorkspaceHandler>.Instance);

        var renameWorkspaceHandler = new RenameWorkspaceHandler(
            workspaceRepository,
            activeWorkspaceRegistry,
            NullLogger<RenameWorkspaceHandler>.Instance);

        var saveTemporaryWorkspaceHandler = new SaveTemporaryWorkspaceHandler(
            workspaceRepository,
            activeWorkspaceRegistry,
            NullLogger<SaveTemporaryWorkspaceHandler>.Instance);

        var updateWorkspaceDescriptionHandler = new UpdateWorkspaceDescriptionHandler(
            workspaceRepository,
            activeWorkspaceRegistry,
            NullLogger<UpdateWorkspaceDescriptionHandler>.Instance);

        var updateWorkspaceLastActiveDocumentHandler = new UpdateWorkspaceLastActiveDocumentHandler(
            workspaceRepository,
            activeWorkspaceRegistry,
            NullLogger<UpdateWorkspaceLastActiveDocumentHandler>.Instance);

        return new WorkspacePresentation(
            workspaceId,
            WorkspaceType.Persistent,
            "Quiescence test workspace",
            null,
            documentPresentationFactory.Object,
            listDocumentsHandler,
            addDocumentToWorkspaceHandler,
            removeDocumentFromWorkspaceHandler,
            renameWorkspaceHandler,
            saveTemporaryWorkspaceHandler,
            updateWorkspaceDescriptionHandler,
            updateWorkspaceLastActiveDocumentHandler,
            dialogService,
            view,
            NullLogger<WorkspacePresentation>.Instance,
            applicationSecuritySession,
            securitySessionRevision: 0);
    }
}