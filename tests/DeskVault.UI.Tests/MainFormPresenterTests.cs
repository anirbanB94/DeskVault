using DeskVault.Application.Configurations;
using DeskVault.Application.Documents;
using DeskVault.Application.Documents.Exceptions;
using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Documents.Commands.ProcessDocument;
using DeskVault.Application.Documents.Processing;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Extraction;
using DeskVault.Application.Documents.Queries.GetDocument;
using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Application.Documents.Queries.OpenDocument;
using DeskVault.Application.Documents.Queries.SearchDocuments;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Application.Workspaces.Commands.AddDocumentToWorkspace;
using DeskVault.Application.Workspaces.Commands.CloseWorkspace;
using DeskVault.Application.Workspaces.Commands.CreateWorkspace;
using DeskVault.Application.Workspaces.Commands.DeleteWorkspace;
using DeskVault.Application.Workspaces.Commands.OpenWorkspace;
using DeskVault.Application.Workspaces.Commands.RemoveDocumentFromWorkspace;
using DeskVault.Application.Workspaces.Commands.RenameWorkspace;
using DeskVault.Application.Workspaces.Commands.SaveTemporaryWorkspace;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceDescription;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceLastActiveDocument;
using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Application.Workspaces.Queries.GetWorkspaces;
using DeskVault.Domain.Documents;
using DeskVault.Domain.Workspaces;
using DeskVault.UI.Hosting;
using DeskVault.UI.Presenters;
using DeskVault.UI.Resources;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Services.Workspace;
using DeskVault.UI.Tests.TestDoubles;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;
using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using ApplicationLogMessages = DeskVault.Shared.Resources.LogMessages;
using DiagnosticOperationCodes = DeskVault.Shared.Resources.DiagnosticOperationCodes;

namespace DeskVault.UI.Tests;

/// <summary>
/// Covers main-form presenter behavior across security-session changes, initialization, search, document operations and workspace interactions.
/// </summary>
public sealed class MainFormPresenterTests
{
    /// <summary>
    /// Verifies that locking the security session cancels an in-flight search and clears protected main-form content.
    /// </summary>
    [Fact]
    public async Task SecuritySessionLocked_CancelsPendingSearchAndClearsMainPresentation()
    {
        var searchStore =
            new Mock<IDocumentSearchStore>();

        var searchStarted =
            new TaskCompletionSource<CancellationToken>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var searchCompletion =
            new TaskCompletionSource<IReadOnlyList<SearchDocumentsResult>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        searchStore
            .Setup(x => x.SearchAsync(
                It.IsAny<SearchDocumentsQuery>(),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                SearchDocumentsQuery _,
                SearchDocumentsRankingKey? _,
                int _,
                CancellationToken cancellationToken) =>
            {
                searchStarted.TrySetResult(cancellationToken);

                return searchCompletion.Task;
            });

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns("security");

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                searchStore,
                workspacePresentationManager: workspacePresentationManager,
                applicationSecuritySession: securitySession);

        // Arrange: start a search that has not returned yet.
        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        CancellationToken searchToken =
            await searchStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Act: the authoritative session transitions to Locked.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        // Assert: pending search work is invalidated and the main view is cleared.
        Assert.True(searchToken.IsCancellationRequested);

        searchCompletion.SetResult(
            CreateSearchResults(
                Guid.NewGuid(),
                Guid.NewGuid()));

        await WaitForBackgroundOperationAsync();

        view.Verify(
            x => x.ShowLockedState(),
            Times.Once);

        workspacePresentationManager.Verify(
            x => x.CloseAll(),
            Times.Once);

        view.Verify(
            x => x.ShowSearchResults(
                It.IsAny<IReadOnlyList<SearchResultListItem>>()),
            Times.Never);

        view.Verify(
            x => x.AppendSearchResults(
                It.IsAny<IReadOnlyList<SearchResultListItem>>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a search completing after the session is locked cannot restore results while the lock notification is still queued for UI dispatch.
    /// </summary>
    [Fact]
    public async Task SearchCompletion_BeforeQueuedLockNotificationIsApplied_DoesNotRestoreProtectedResults()
    {
        var searchStore =
            new Mock<IDocumentSearchStore>();

        var searchStarted =
            new TaskCompletionSource<CancellationToken>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var searchCompletion =
            new TaskCompletionSource<IReadOnlyList<SearchDocumentsResult>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        searchStore
            .Setup(x => x.SearchAsync(
                It.IsAny<SearchDocumentsQuery>(),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                SearchDocumentsQuery _,
                SearchDocumentsRankingKey? _,
                int _,
                CancellationToken cancellationToken) =>
            {
                searchStarted.TrySetResult(cancellationToken);

                return searchCompletion.Task;
            });

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns("security");

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        var postedActions =
            new List<Action>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                searchStore,
                workspacePresentationManager: workspacePresentationManager,
                applicationSecuritySession: securitySession,
                postToUi: postedActions.Add);

        // Arrange: start a search and keep its result pending.
        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        CancellationToken searchToken =
            await searchStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Act: lock the authoritative session, but do not dispatch the UI callback.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        Assert.Single(postedActions);

        // Revocation is observed, but UI cleanup has not run yet.
        Assert.True(searchToken.IsCancellationRequested);

        // Complete the search while the lock notification is still queued.
        searchCompletion.SetResult(
            CreateSearchResults(
                Guid.NewGuid(),
                Guid.NewGuid()));

        await WaitForBackgroundOperationAsync();

        // Assert: the late search must not restore protected search results.
        view.Verify(
            x => x.ShowSearchResults(
                It.IsAny<IReadOnlyList<SearchResultListItem>>()),
            Times.Never);

        view.Verify(
            x => x.AppendSearchResults(
                It.IsAny<IReadOnlyList<SearchResultListItem>>()),
            Times.Never);

        // Now apply the queued UI notification.
        Action postedAction =
            Assert.Single(postedActions);

        postedAction();

        view.Verify(
            x => x.ShowLockedState(),
            Times.Once);

        workspacePresentationManager.Verify(
            x => x.CloseAll(),
            Times.Once);
    }

    /// <summary>
    /// Verifies that an outdated session notification is reconciled against the latest session snapshot before protected metadata is reloaded.
    /// </summary>
    [Fact]
    public async Task StaleSessionNotification_AppliesLatestSnapshotAndReloadsFreshMetadata()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            Document.Restore(
                documentId,
                "security-policy.md",
                "Security Policy",
                "test-hash",
                "document.dvault",
                DateTime.UtcNow,
                DocumentStatus.Available);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([document]);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var view =
            new Mock<IMainFormView>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository: repository,
                workspaceRepository: workspaceRepository,
                workspacePresentationManager: workspacePresentationManager,
                applicationSecuritySession: securitySession);

        // Queue session notifications so the test controls when the UI applies them.
        var postedActions =
            new List<Action>();

        view
            .Setup(x => x.PostToUi(It.IsAny<Action>()))
            .Callback<Action>(postedActions.Add);

        // Arrange: the presenter starts while the session is locked.
        await presenter.InitializeAsync();

        view.Verify(
            x => x.ShowLockedState(),
            Times.Once);

        // The session has since authenticated at revision 3.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                3);

        // Act: a delayed notification for the older Locked revision arrives.
        securitySession.Raise(
            x => x.StateChanged += null,
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                2));

        Action postedAction =
            Assert.Single(postedActions);

        postedAction();

        await WaitForBackgroundOperationAsync();

        // Assert: the latest authoritative snapshot wins.
        view.Verify(
            x => x.ShowLockedState(),
            Times.Exactly(2));

        view.Verify(
            x => x.ShowAuthenticatedState(),
            Times.Once);

        view.Verify(
            x => x.ShowDocuments(
                It.Is<IReadOnlyList<DocumentListItem>>(
                    items =>
                        items.Count == 1 &&
                        items[0].Id == documentId &&
                        items[0].FileName == "security-policy.md")),
            Times.Once);

        workspacePresentationManager.Verify(
            x => x.CloseAll(),
            Times.Exactly(2));

        view.Verify(
            x => x.ShowWorkspaces(
                It.Is<IReadOnlyList<WorkspaceListItem>>(
                    items => items.Count == 0)),
            Times.Once);

        view.Verify(
            x => x.ShowSearchResults(
                It.IsAny<IReadOnlyList<SearchResultListItem>>()),
            Times.Never);

        view.Verify(
            x => x.AppendSearchResults(
                It.IsAny<IReadOnlyList<SearchResultListItem>>()),
            Times.Never);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        workspaceRepository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that disposing the presenter detaches its security-session and view event handlers.
    /// </summary>
    [Fact]
    public void Dispose_UnsubscribesFromSecuritySessionAndView()
    {
        var view =
            new Mock<IMainFormView>();

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    0));

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        MainFormPresenter presenter =
            CreatePresenter(
                view,
                searchStore,
                workspacePresentationManager: workspacePresentationManager,
                applicationSecuritySession: securitySession);

        // Act: dispose twice to verify idempotence.
        presenter.Dispose();
        presenter.Dispose();

        workspacePresentationManager.Verify(
            x => x.CloseAll(),
            Times.Once);

        securitySession.Raise(
            x => x.StateChanged += null,
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1));

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        // Assert: neither the session nor the view can call back into the presenter.
        view.Verify(
            x => x.PostToUi(It.IsAny<Action>()),
            Times.Never);

        searchStore.Verify(
            x => x.SearchAsync(
                It.IsAny<SearchDocumentsQuery>(),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that disposal cancels a pending search but leaves its operation-owned cancellation source alive until the search completes.
    /// </summary>
    [Fact]
    public async Task Dispose_WhenSearchIsPending_CancelsButDoesNotDisposeOperationOwnedTokenSourceUntilCompletion()
    {
        // Arrange
        var searchStarted =
            new TaskCompletionSource<CancellationToken>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var searchCompletion =
            new TaskCompletionSource<IReadOnlyList<SearchDocumentsResult>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.IsAny<SearchDocumentsQuery>(),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                SearchDocumentsQuery _,
                SearchDocumentsRankingKey? _,
                int _,
                CancellationToken cancellationToken) =>
            {
                searchStarted.TrySetResult(cancellationToken);

                return searchCompletion.Task;
            });

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns("security");

        MainFormPresenter presenter =
            CreatePresenter(
                view,
                searchStore);

        // Start a search and hold its completion.
        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        CancellationToken searchToken =
            await searchStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        FieldInfo sourceField =
            typeof(MainFormPresenter).GetField(
                "_searchCancellationTokenSource",
                BindingFlags.Instance |
                BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(
                "Search cancellation source field was not found.");

        CancellationTokenSource cancellationTokenSource =
            sourceField.GetValue(presenter) as CancellationTokenSource
            ?? throw new InvalidOperationException(
                "Active search cancellation source was not available.");

        Assert.Equal(
            searchToken,
            cancellationTokenSource.Token);

        // Act: disposing the presenter cancels the operation, but the
        // operation still owns its source until its finally block executes.
        presenter.Dispose();

        // Assert: the source is cancelled but has not yet been disposed.
        Assert.True(searchToken.IsCancellationRequested);

        Assert.Equal(
            searchToken,
            cancellationTokenSource.Token);

        // Complete the pending operation so its finally block can release
        // the operation-owned cancellation source.
        searchCompletion.SetResult([]);

        await WaitForBackgroundOperationAsync();

        // The source must now be disposed by CompleteSearchOperation().
        Assert.Throws<ObjectDisposedException>(
            () =>
            {
                _ = cancellationTokenSource.Token;
            });

        // Disposed presenters must not publish late search results.
        view.Verify(
            x => x.ShowSearchResults(
                It.IsAny<IReadOnlyList<SearchResultListItem>>()),
            Times.Never);

        view.Verify(
            x => x.AppendSearchResults(
                It.IsAny<IReadOnlyList<SearchResultListItem>>()),
            Times.Never);

        // Repeat disposal to verify presenter idempotence.
        presenter.Dispose();
    }

    /// <summary>
    /// Verifies that a document-removal notification from an obsolete workspace revision does not trigger a document refresh.
    /// </summary>
    [Fact]
    public async Task DocumentRemovedNotification_FromSupersededWorkspaceRevision_DoesNotStartDocumentRefresh()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();

        var currentSession =
            new Mock<IApplicationSecuritySession>();

        currentSession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    1));

        var workspaceSession =
            new PresentationSessionRevisionTestSupport.SecuritySessionHarness(
                ApplicationSecuritySessionState.Authenticated,
                revision: 1);

        WorkspacePresentation stalePresentation =
            PresentationSessionRevisionTestSupport.CreateWorkspacePresentation(
                workspaceId,
                workspaceSession,
                revision: 0);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                []);

        var view =
            new Mock<IMainFormView>();

        MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository: repository,
                applicationSecuritySession: currentSession);

        MethodInfo notificationHandler =
            typeof(MainFormPresenter).GetMethod(
                "OnDocumentRemoved",
                BindingFlags.Instance |
                BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(
                "OnDocumentRemoved method was not found.");

        // Act: simulate a callback already captured by the event dispatcher
        // before the old workspace's subscription was detached.
        notificationHandler.Invoke(
            presenter,
            [
                stalePresentation,
                new DocumentRemovedEventArgs(Guid.NewGuid())
            ]);

        await WaitForBackgroundOperationAsync();

        // Assert: an old workspace revision must not initiate a new
        // document-list refresh in the currently authenticated session.
        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);

        view.Verify(
            x => x.ShowDocuments(
                It.IsAny<IReadOnlyList<DocumentListItem>>()),
            Times.Never);

        // Cleanup
        presenter.Dispose();
        stalePresentation.Dispose();
    }

    /// <summary>
    /// Verifies that workspace presentation events are detached before managed presentations are closed during disposal.
    /// </summary>
    [Fact]
    public void Dispose_UnsubscribesFromWorkspacePresentationEventsBeforeClosingManagedPresentations()
    {
        Guid workspaceId = Guid.NewGuid();

        var session =
            new PresentationSessionRevisionTestSupport.SecuritySessionHarness(
                ApplicationSecuritySessionState.Authenticated,
                revision: 0);

        WorkspacePresentation presentation =
            PresentationSessionRevisionTestSupport.CreateWorkspacePresentation(
                workspaceId,
                session,
                revision: 0);

        var manager =
            new Mock<IWorkspacePresentationManager>();

        MainFormPresenter? presenter = null;

        manager
            .Setup(x => x.CloseAll())
            .Callback(() =>
            {
                AssertWorkspacePresentationUnsubscribed(
                    presentation,
                    presenter!);
            });

        presenter =
            CreatePresenter(
                new Mock<IMainFormView>(),
                new Mock<IDocumentSearchStore>(),
                workspacePresentationManager: manager,
                applicationSecuritySession: session.Session);

        SubscribeWorkspacePresentationForTest(
            presenter,
            presentation);

        AssertWorkspacePresentationSubscribed(
            presentation,
            presenter);

        // Act
        presenter.Dispose();

        // Assert
        AssertWorkspacePresentationUnsubscribed(
            presentation,
            presenter);

        manager.Verify(
            x => x.CloseAll(),
            Times.Once);

        presentation.Dispose();
    }

    /// <summary>
    /// Verifies that protected-presentation cleanup removes workspace event subscriptions before closing presentations.
    /// </summary>
    [Fact]
    public void ClearProtectedPresentation_UnsubscribesWorkspaceEventsBeforeClosingManagedPresentations()
    {
        Guid workspaceId = Guid.NewGuid();

        var session =
            new PresentationSessionRevisionTestSupport.SecuritySessionHarness(
                ApplicationSecuritySessionState.Authenticated,
                revision: 0);

        WorkspacePresentation presentation =
            PresentationSessionRevisionTestSupport.CreateWorkspacePresentation(
                workspaceId,
                session,
                revision: 0);

        var manager =
            new Mock<IWorkspacePresentationManager>();

        MainFormPresenter? presenter = null;

        manager
            .Setup(x => x.CloseAll())
            .Callback(() =>
            {
                AssertWorkspacePresentationUnsubscribed(
                    presentation,
                    presenter!);
            });

        presenter =
            CreatePresenter(
                new Mock<IMainFormView>(),
                new Mock<IDocumentSearchStore>(),
                workspacePresentationManager: manager,
                applicationSecuritySession: session.Session);

        SubscribeWorkspacePresentationForTest(
            presenter,
            presentation);

        MethodInfo clearMethod =
            typeof(MainFormPresenter).GetMethod(
                "ClearProtectedPresentation",
                BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(
                "ClearProtectedPresentation method was not found.");

        // Act
        clearMethod.Invoke(
            presenter,
            null);

        // Assert
        AssertWorkspacePresentationUnsubscribed(
            presentation,
            presenter);

        manager.Verify(
            x => x.CloseAll(),
            Times.Once);

        presenter.Dispose();
        presentation.Dispose();
    }

    /// <summary>
    /// Verifies that a superseded workspace session is detached before its presentation is replaced in the manager.
    /// </summary>
    [Fact]
    public void GetOrCreateWorkspacePresentation_DetachesSupersededSessionBeforeManagerReplacement()
    {
        Guid workspaceId = Guid.NewGuid();

        var oldSession =
            new PresentationSessionRevisionTestSupport.SecuritySessionHarness(
                ApplicationSecuritySessionState.Authenticated,
                revision: 0);

        var currentSession =
            new PresentationSessionRevisionTestSupport.SecuritySessionHarness(
                ApplicationSecuritySessionState.Authenticated,
                revision: 1);

        WorkspacePresentation oldPresentation =
            PresentationSessionRevisionTestSupport.CreateWorkspacePresentation(
                workspaceId,
                oldSession,
                revision: 0);

        WorkspacePresentation replacement =
            PresentationSessionRevisionTestSupport.CreateWorkspacePresentation(
                workspaceId,
                currentSession,
                revision: 1);

        var manager =
            new Mock<IWorkspacePresentationManager>();

        MainFormPresenter? presenter = null;

        manager
            .Setup(x => x.GetOrCreate(
                workspaceId,
                WorkspaceType.Persistent,
                "Workspace",
                null,
                1L))
            .Callback<Guid, WorkspaceType, string?, string?, long>(
                (_, _, _, _, _) =>
                {
                    AssertWorkspacePresentationUnsubscribed(
                        oldPresentation,
                        presenter!);
                })
            .Returns(replacement);

        presenter =
            CreatePresenter(
                new Mock<IMainFormView>(),
                new Mock<IDocumentSearchStore>(),
                workspacePresentationManager: manager,
                applicationSecuritySession: currentSession.Session);

        SubscribeWorkspacePresentationForTest(
            presenter,
            oldPresentation);

        AssertWorkspacePresentationSubscribed(
            oldPresentation,
            presenter);

        MethodInfo getOrCreateMethod =
            typeof(MainFormPresenter).GetMethod(
                "GetOrCreateWorkspacePresentation",
                BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(
                "GetOrCreateWorkspacePresentation method was not found.");

        // Act
        WorkspacePresentation result =
            (WorkspacePresentation?)getOrCreateMethod.Invoke(
                presenter,
                [
                    workspaceId,
                    WorkspaceType.Persistent,
                    "Workspace",
                    null,
                    1L
                ])
            ?? throw new InvalidOperationException(
                "The replacement workspace presentation was not returned.");

        SubscribeWorkspacePresentationForTest(
            presenter,
            result);

        // Assert
        Assert.Same(replacement, result);

        AssertWorkspacePresentationUnsubscribed(
            oldPresentation,
            presenter);

        AssertWorkspacePresentationSubscribed(
            replacement,
            presenter);

        presenter.Dispose();
        oldPresentation.Dispose();
        replacement.Dispose();
    }

    /// <summary>
    /// Verifies that workspace event handlers are detached before the presentation manager processes a close request.
    /// </summary>
    [Fact]
    public async Task WorkspaceCloseRequested_UnsubscribesWorkspaceEventsBeforeManagerClose()
    {
        Guid workspaceId = Guid.NewGuid();

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace");

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        activeWorkspaceRegistry
            .Setup(x => x.Remove(workspaceId))
            .Returns(true);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var workspaceView =
            new Mock<IWorkspacePresentationView>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        WorkspacePresentation presentation =
            CreateWorkspacePresentationForCloseTesting(
                workspaceId,
                workspace.Name,
                workspace.Description,
                workspaceView,
                workspaceRepository,
                activeWorkspaceRegistry,
                securitySession);

        var manager =
            new Mock<IWorkspacePresentationManager>();

        MainFormPresenter? presenter = null;

        manager
            .Setup(x => x.Close(workspaceId))
            .Callback(() =>
            {
                AssertWorkspacePresentationUnsubscribed(
                    presentation,
                    presenter!);
            })
            .Returns(true);

        presenter =
            CreatePresenter(
                new Mock<IMainFormView>(),
                new Mock<IDocumentSearchStore>(),
                workspacePresentationManager: manager,
                workspaceRepository: workspaceRepository,
                activeWorkspaceRegistry: activeWorkspaceRegistry,
                applicationSecuritySession: securitySession);

        SubscribeWorkspacePresentationForTest(
            presenter,
            presentation);

        // Act: raise the real workspace close event.
        workspaceView.Raise(
            x => x.CloseWorkspaceRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Assert
        manager.Verify(
            x => x.Close(workspaceId),
            Times.Once);

        AssertWorkspacePresentationUnsubscribed(
            presentation,
            presenter);

        presenter.Dispose();
        presentation.Dispose();
    }

    /// <summary>
    /// Verifies that workspace event handlers are detached before the presentation manager closes a deleted workspace.
    /// </summary>
    [Fact]
    public async Task WorkspaceDeleteRequested_UnsubscribesWorkspaceEventsBeforeManagerClose()
    {
        Guid workspaceId = Guid.NewGuid();

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace");

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        activeWorkspaceRegistry
            .Setup(x => x.Remove(workspaceId))
            .Returns(true);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(x => x.DeleteAsync(
                workspaceId,
                workspace.Revision,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        workspaceRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var workspaceView =
            new Mock<IWorkspacePresentationView>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        WorkspacePresentation presentation =
            CreateWorkspacePresentationForCloseTesting(
                workspaceId,
                workspace.Name,
                workspace.Description,
                workspaceView,
                workspaceRepository,
                activeWorkspaceRegistry,
                securitySession);

        var mainView =
            new Mock<IMainFormView>();

        mainView
            .Setup(x => x.ConfirmWorkspaceRemoval(
                It.IsAny<string>(),
                It.IsAny<long>()))
            .Returns(true);

        var manager =
            new Mock<IWorkspacePresentationManager>();

        MainFormPresenter? presenter = null;

        manager
            .Setup(x => x.Close(workspaceId))
            .Callback(() =>
            {
                AssertWorkspacePresentationUnsubscribed(
                    presentation,
                    presenter!);
            })
            .Returns(true);

        presenter =
            CreatePresenter(
                mainView,
                new Mock<IDocumentSearchStore>(),
                workspacePresentationManager: manager,
                workspaceRepository: workspaceRepository,
                activeWorkspaceRegistry: activeWorkspaceRegistry,
                applicationSecuritySession: securitySession);

        SubscribeWorkspacePresentationForTest(
            presenter,
            presentation);

        // Act: raise the real workspace deletion event.
        workspaceView.Raise(
            x => x.DeleteWorkspaceRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Assert
        workspaceRepository.Verify(
            x => x.DeleteAsync(
                workspaceId,
                workspace.Revision,
                It.IsAny<CancellationToken>()),
            Times.Once);

        manager.Verify(
            x => x.Close(workspaceId),
            Times.Once);

        AssertWorkspacePresentationUnsubscribed(
            presentation,
            presenter);

        presenter.Dispose();
        presentation.Dispose();
    }

    /// <summary>
    /// Verifies that a lock followed by reauthentication before UI dispatch clears the old presentation and loads metadata for the new session.
    /// </summary>
    [Fact]
    public async Task LockAndReauthenticationBeforeUiDispatch_ClearsOldPresentationAndReloadsFreshMetadata()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            Document.Restore(
                documentId,
                "security-policy.md",
                "Security Policy",
                "test-hash",
                "document.dvault",
                DateTime.UtcNow,
                DocumentStatus.Available);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([document]);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var view =
            new Mock<IMainFormView>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository: repository,
                workspaceRepository: workspaceRepository,
                workspacePresentationManager: workspacePresentationManager,
                applicationSecuritySession: securitySession);

        // Arrange: display protected metadata while authenticated.
        await presenter.InitializeAsync();

        view.Verify(
            x => x.ShowDocuments(
                It.Is<IReadOnlyList<DocumentListItem>>(
                    items =>
                        items.Count == 1 &&
                        items[0].Id == documentId &&
                        items[0].FileName == "security-policy.md")),
            Times.Once);

        // Queue UI callbacks so both session transitions occur before dispatch.
        var postedActions =
            new List<Action>();

        view
            .Setup(x => x.PostToUi(It.IsAny<Action>()))
            .Callback<Action>(postedActions.Add);

        // Act: lock and re-authenticate before the UI processes either notification.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                2);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        Assert.Equal(2, postedActions.Count);

        foreach (Action action in postedActions)
        {
            action();
        }

        await WaitForBackgroundOperationAsync();

        // Assert: old presentation was cleared and metadata was freshly retrieved.
        view.Verify(
            x => x.ShowLockedState(),
            Times.Once);

        view.Verify(
            x => x.ShowAuthenticatedState(),
            Times.Exactly(2));

        view.Verify(
            x => x.ShowDocuments(
                It.Is<IReadOnlyList<DocumentListItem>>(
                    items =>
                        items.Count == 1 &&
                        items[0].Id == documentId &&
                        items[0].FileName == "security-policy.md")),
            Times.Exactly(2));

        workspacePresentationManager.Verify(
            x => x.CloseAll(),
            Times.Once);

        view.Verify(
            x => x.ShowSearchResults(
                It.IsAny<IReadOnlyList<SearchResultListItem>>()),
            Times.Never);

        view.Verify(
            x => x.AppendSearchResults(
                It.IsAny<IReadOnlyList<SearchResultListItem>>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that document results obtained during a lock transition are not published to the main form.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenSessionLocksDuringDocumentRefresh_DoesNotShowStaleDocuments()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            Document.Restore(
                documentId,
                "security-policy.md",
                "Security Policy",
                "test-hash",
                "document.dvault",
                DateTime.UtcNow,
                DocumentStatus.Available);

        var repository =
            new Mock<IDocumentRepository>();

        var refreshStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var refreshCompletion =
            new TaskCompletionSource<IReadOnlyList<Document>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .Callback<CancellationToken>(
                _ => refreshStarted.TrySetResult())
            .Returns(refreshCompletion.Task);

        var view =
            new Mock<IMainFormView>();

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                searchStore,
                repository: repository,
                applicationSecuritySession: securitySession);

        // Arrange: initialization starts loading protected document metadata.
        Task initializationTask =
            presenter.InitializeAsync();

        await refreshStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Act: lock the session before the repository returns.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        // The repository deliberately completes with stale data.
        refreshCompletion.SetResult([document]);

        await initializationTask;

        // Assert: the authenticated-era document metadata must not be presented.
        view.Verify(
            x => x.ShowDocuments(
                It.IsAny<IReadOnlyList<DocumentListItem>>()),
            Times.Never);

        view.Verify(
            x => x.ShowLockedState(),
            Times.AtLeastOnce);
    }

    /// <summary>
    /// Verifies that workspace lookup results are discarded when the security session locks before initialization can publish them.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenSessionLocksDuringWorkspaceLookup_DoesNotShowStaleWorkspaces()
    {
        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Confidential Workspace",
                "Sensitive workspace description");

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var workspaceLookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var workspaceLookupCompletion =
            new TaskCompletionSource<IReadOnlyList<Workspace>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        workspaceRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                workspaceLookupStarted.TrySetResult();

                return workspaceLookupCompletion.Task;
            });

        var view =
            new Mock<IMainFormView>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository: repository,
                workspaceRepository: workspaceRepository,
                workspacePresentationManager: workspacePresentationManager,
                applicationSecuritySession: securitySession);

        // Arrange: initialize documents and begin workspace retrieval.
        Task initializationTask =
            presenter.InitializeAsync();

        await workspaceLookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Act: lock while workspace metadata is being retrieved.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        // Complete the repository operation with authenticated-era data.
        workspaceLookupCompletion.SetResult([workspace]);

        await initializationTask;

        // Assert: stale workspace metadata must never reach the main view.
        view.Verify(
            x => x.ShowWorkspaces(
                It.IsAny<IReadOnlyList<WorkspaceListItem>>()),
            Times.Never);

        view.Verify(
            x => x.ShowLockedState(),
            Times.AtLeastOnce);

        workspacePresentationManager.Verify(
            x => x.CloseAll(),
            Times.AtLeastOnce);
    }

    /// <summary>
    /// Verifies that initialization does not publish workspace data when the session locks while workspace documents are being resolved.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenSessionLocksDuringWorkspaceDocumentLookup_DoesNotShowStaleWorkspaces()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            Document.Restore(
                documentId,
                "security-policy.md",
                "Security Policy",
                "test-hash",
                "document.dvault",
                DateTime.UtcNow,
                DocumentStatus.Available);

        Workspace workspace =
            Workspace.CreatePersistent(
                Guid.NewGuid(),
                "Confidential Workspace",
                "Sensitive workspace description");

        workspace.AddDocument(documentId);

        var repository =
            new Mock<IDocumentRepository>();

        var documentLookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var documentLookupCompletion =
            new TaskCompletionSource<IReadOnlyList<Document>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        int documentLookupCount = 0;

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                int invocation =
                    Interlocked.Increment(
                        ref documentLookupCount);

                if (invocation == 1)
                {
                    return Task.FromResult<IReadOnlyList<Document>>([]);
                }

                documentLookupStarted.TrySetResult();

                return documentLookupCompletion.Task;
            });

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([workspace]);

        var view =
            new Mock<IMainFormView>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository: repository,
                workspaceRepository: workspaceRepository,
                workspacePresentationManager: workspacePresentationManager,
                applicationSecuritySession: securitySession);

        // Arrange: initial document refresh is empty.
        // Workspace retrieval succeeds and the second document lookup is delayed.
        Task initializationTask =
            presenter.InitializeAsync();

        await documentLookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.Equal(2, documentLookupCount);

        // Act: lock while document names for workspace memberships are pending.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        // The delayed lookup deliberately completes after the lock.
        documentLookupCompletion.SetResult([document]);

        await initializationTask;

        // Assert: neither workspace metadata nor membership filenames are presented.
        view.Verify(
            x => x.ShowWorkspaces(
                It.IsAny<IReadOnlyList<WorkspaceListItem>>()),
            Times.Never);

        view.Verify(
            x => x.ShowLockedState(),
            Times.AtLeastOnce);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Exactly(2));
    }

    /// <summary>
    /// Verifies that matching search chunks are presented as results in the main form.
    /// </summary>
    [Fact]
    public async Task SearchRequested_MatchingChunks_DisplaysSearchResults()
    {
        Guid firstDocumentId =
            Guid.NewGuid();

        Guid secondDocumentId =
            Guid.NewGuid();

        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == "security"),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                CreateSearchResults(
                    firstDocumentId,
                    secondDocumentId));

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns("security");

        _ =
            CreatePresenter(
                view,
                searchStore);

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        searchStore.Verify(
            x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == "security" &&
                        query.Continuation == null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.ShowSearchResults(
                It.Is<IReadOnlyList<SearchResultListItem>>(
                    results =>
                        results.Count == 2 &&
                        results[0].DocumentId == firstDocumentId &&
                        results[0].DisplayName == "Security Policy" &&
                        results[0].FileName == "security-policy.md" &&
                        results[0].Snippet ==
                            "Security policy introduction." &&
                        results[0].MatchCount == 2 &&
                        results[1].DocumentId == secondDocumentId &&
                        results[1].DisplayName == "Incident Response" &&
                        results[1].FileName == "incident-response.md" &&
                        results[1].Snippet ==
                            "Security incident response procedure." &&
                        results[1].MatchCount == 1)),
            Times.Once);

        view.Verify(
            x => x.ShowDocuments(
                It.IsAny<IReadOnlyList<DocumentListItem>>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that an unrestricted search passes a null file-type filter to the search store.
    /// </summary>
    [Fact]
    public async Task SearchRequested_WithoutFileTypeFilter_PassesNullFileTypes()
    {
        const string searchText =
            "security";

        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.FileTypes == null),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns(searchText);

        view
            .SetupGet(x => x.SearchFileType)
            .Returns((string?)null);

        _ =
            CreatePresenter(
                view,
                searchStore);

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        searchStore.Verify(
            x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.FileTypes == null &&
                        query.Continuation == null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that the selected file type is forwarded to the search store as the active filter.
    /// </summary>
    [Fact]
    public async Task SearchRequested_WithFileTypeFilter_PassesSelectedFileType()
    {
        const string searchText =
            "security";

        const string fileType =
            ".pdf";

        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.FileTypes != null &&
                        query.FileTypes.Count == 1 &&
                        query.FileTypes[0] == fileType),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns(searchText);

        view
            .SetupGet(x => x.SearchFileType)
            .Returns(fileType);

        _ =
            CreatePresenter(
                view,
                searchStore);

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        searchStore.Verify(
            x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.FileTypes != null &&
                        query.FileTypes.Count == 1 &&
                        query.FileTypes[0] == fileType &&
                        query.Continuation == null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that an empty search result set displays the empty state and disables actions that require a selected document.
    /// </summary>
    [Fact]
    public async Task SearchRequested_NoMatches_ShowsEmptyStateAndDisablesDocumentActions()
    {
        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query => query.SearchText == "unknown"),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns("unknown");

        _ =
            CreatePresenter(
                view,
                searchStore);

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        searchStore.Verify(
            x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == "unknown" &&
                        query.Continuation == null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.ShowEmptyState(),
            Times.Once);

        view.Verify(
            x => x.SetOpenEnabled(false),
            Times.Once);

        view.Verify(
            x => x.SetRemoveEnabled(false),
            Times.Once);

        view.Verify(
            x => x.ShowDocuments(
                It.IsAny<IReadOnlyList<DocumentListItem>>()),
            Times.Never);

        view.Verify(
            x => x.ShowSearchResults(
                It.IsAny<IReadOnlyList<SearchResultListItem>>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a search-store failure is surfaced through the main-form error and failure-status presentation.
    /// </summary>
    [Fact]
    public async Task SearchRequested_SearchStoreFails_ShowsErrorAndFailureStatus()
    {
        const string searchText =
            "SEARCH-QUERY-SENTINEL-232";

        string[] sensitiveMarkers =
        [
            "DOCUMENT-CONTENT-SENTINEL-232",
            "ENCRYPTION-KEY-SENTINEL-232",
            @"C:\Sensitive\Vault\SearchReport-232.pdf",
            searchText,
            "EXCEPTION-DETAIL-SENTINEL-232"
        ];

        string errorMessage =
            string.Join("|", sensitiveMarkers);

        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation == null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    errorMessage));

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns(searchText);

        var logger =
            new RecordingLogger<MainFormPresenter>();

        _ =
            CreatePresenter(
                view,
                searchStore,
                logger: logger);

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        searchStore.Verify(
            x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation == null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                UiMessages.SearchFailedStatus),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                UiMessages.SearchFailedMessage,
                UiMessages.DeskVaultTitle),
            Times.Once);

        AssertSafeSearchFailureLog(
            logger,
            DiagnosticOperationCodes.DocumentSearchFailure,
            sensitiveMarkers);

        view.Verify(
            x => x.ShowDocuments(
                It.IsAny<IReadOnlyList<DocumentListItem>>()),
            Times.Never);

        view.Verify(
            x => x.ShowSearchResults(
                It.IsAny<IReadOnlyList<SearchResultListItem>>()),
            Times.Never);

        view.Verify(
            x => x.ShowEmptyState(),
            Times.Never);
    }

    /// <summary>
    /// Verifies that completion of an earlier search cannot overwrite results from a newer search request.
    /// </summary>
    [Fact]
    public async Task SearchRequested_WhenOlderSearchCompletesAfterNewerSearch_DoesNotReplaceNewerResults()
    {
        const string firstSearchText =
            "first";

        const string secondSearchText =
            "second";

        Guid firstDocumentId =
            Guid.NewGuid();

        Guid secondDocumentId =
            Guid.NewGuid();

        var firstSearchCompletion =
            new TaskCompletionSource<IReadOnlyList<SearchDocumentsResult>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var secondSearchCompletion =
            new TaskCompletionSource<IReadOnlyList<SearchDocumentsResult>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == firstSearchText),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                SearchDocumentsQuery _,
                SearchDocumentsRankingKey? _,
                int _,
                CancellationToken _) =>
                    firstSearchCompletion.Task);

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == secondSearchText),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                SearchDocumentsQuery _,
                SearchDocumentsRankingKey? _,
                int _,
                CancellationToken _) =>
                    secondSearchCompletion.Task);

        var view =
            new Mock<IMainFormView>();

        var searchText =
            firstSearchText;

        view
            .SetupGet(x => x.SearchText)
            .Returns(() => searchText);

        _ =
            CreatePresenter(
                view,
                searchStore);

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        searchText =
            secondSearchText;

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        secondSearchCompletion.SetResult(
        [
            CreateResult(
                "Second Search Result")
        ]);

        await WaitForBackgroundOperationAsync();

        firstSearchCompletion.SetResult(
        [
            new SearchDocumentsResult(
                firstDocumentId,
                "first-search-result.md",
                "First Search Result",
                [
                    new SearchMatch(
                        SearchMatchSource.ProcessedContent,
                        SearchMatchKind.Exact,
                        "First search matching content.")
                ],
                1)
        ]);

        await WaitForBackgroundOperationAsync();

        view.Verify(
            x => x.ShowSearchResults(
                It.Is<IReadOnlyList<SearchResultListItem>>(
                    results =>
                        results.Count == 1 &&
                        results[0].DisplayName ==
                            "Second Search Result")),
            Times.Once);

        view.Verify(
            x => x.ShowSearchResults(
                It.Is<IReadOnlyList<SearchResultListItem>>(
                    results =>
                        results.Count == 1 &&
                        results[0].DocumentId == firstDocumentId)),
            Times.Never);

        searchStore.Verify(
            x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == firstSearchText),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        searchStore.Verify(
            x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == secondSearchText),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        _ = secondDocumentId;
    }

    /// <summary>
    /// Verifies that a load-more operation superseded by a new search cannot append results from the previous query.
    /// </summary>
    [Fact]
    public async Task LoadMoreRequested_WhenSupersededByNewSearch_DoesNotAppendStaleResults()
    {
        const string searchText =
            "security";

        const string newerSearchText =
            "policy";

        var loadMoreCompletion =
            new TaskCompletionSource<IReadOnlyList<SearchDocumentsResult>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var newerSearchCompletion =
            new TaskCompletionSource<IReadOnlyList<SearchDocumentsResult>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation == null),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                .. CreateSearchResultsForBatching(21)
            ]);

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation != null),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                SearchDocumentsQuery _,
                SearchDocumentsRankingKey? _,
                int _,
                CancellationToken _) =>
                    loadMoreCompletion.Task);

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == newerSearchText &&
                        query.Continuation == null),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                SearchDocumentsQuery _,
                SearchDocumentsRankingKey? _,
                int _,
                CancellationToken _) =>
                    newerSearchCompletion.Task);

        var view =
            new Mock<IMainFormView>();

        var currentSearchText =
            searchText;

        view
            .SetupGet(x => x.SearchText)
            .Returns(() => currentSearchText);

        _ =
            CreatePresenter(
                view,
                searchStore);

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        view.Raise(
            x => x.LoadMoreSearchResultsRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        currentSearchText =
            newerSearchText;

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        IReadOnlyList<SearchDocumentsResult> newerResults =
        [
            CreateResult(
                "Policy Search Result")
        ];

        newerSearchCompletion.SetResult(
            newerResults);

        await WaitForBackgroundOperationAsync();

        IReadOnlyList<SearchDocumentsResult> staleResults =
        [
            CreateResult(
                "Stale Load More Result")
        ];

        loadMoreCompletion.SetResult(
            staleResults);

        await WaitForBackgroundOperationAsync();

        view.Verify(
            x => x.ShowSearchResults(
                It.Is<IReadOnlyList<SearchResultListItem>>(
                    results =>
                        results.Count == 1 &&
                        results[0].DisplayName ==
                            "Policy Search Result")),
            Times.Once);

        view.Verify(
            x => x.AppendSearchResults(
                It.Is<IReadOnlyList<SearchResultListItem>>(
                    results =>
                        results.Any(
                            result =>
                                result.DisplayName ==
                                "Stale Load More Result"))),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a failed continuation request records a safe diagnostic and leaves pagination available for retry.
    /// </summary>
    [Fact]
    public async Task LoadMoreRequested_WhenSearchStoreFails_LogsSafeDiagnosticAndKeepsRetryEnabled()
    {
        const string searchText =
            "SEARCH-QUERY-SENTINEL-232";

        string[] sensitiveMarkers =
        [
            "DOCUMENT-CONTENT-SENTINEL-232",
            "ENCRYPTION-KEY-SENTINEL-232",
            @"C:\Sensitive\Vault\SearchReport-232.pdf",
            searchText,
            "EXCEPTION-DETAIL-SENTINEL-232"
        ];

        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation == null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                CreateSearchResultsForBatching(21));

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation != null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    string.Join("|", sensitiveMarkers)));

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns(searchText);

        var logger =
            new RecordingLogger<MainFormPresenter>();

        _ =
            CreatePresenter(
                view,
                searchStore,
                logger: logger);

        // Arrange: complete an initial search to establish a continuation.
        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Act: the next page fails.
        view.Raise(
            x => x.LoadMoreSearchResultsRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Assert: the continuation request happened and retry remains enabled.
        searchStore.Verify(
            x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation != null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.SetLoadMoreEnabled(true),
            Times.Exactly(2));

        view.Verify(
            x => x.SetStatus(
                UiMessages.SearchFailedStatus),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                UiMessages.SearchFailedMessage,
                UiMessages.DeskVaultTitle),
            Times.Once);

        AssertSafeSearchFailureLog(
            logger,
            DiagnosticOperationCodes.DocumentSearchLoadMoreFailure,
            sensitiveMarkers);
    }

    /// <summary>
    /// Verifies that pagination uses the continuation returned by the preceding search and appends the next result batch.
    /// </summary>
    [Fact]
    public async Task LoadMoreRequested_UsesReturnedContinuationAndAppendsResults()
    {
        const string searchText =
            "security";

        IReadOnlyList<SearchDocumentsResult> initialSearchResults =
            CreateSearchResultsForBatching(21);

        SearchDocumentsResult finalResult =
            initialSearchResults[20];

        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation == null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                initialSearchResults);

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation != null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                finalResult
            ]);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns(searchText);

        _ =
            CreatePresenter(
                view,
                searchStore);

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        view.Raise(
            x => x.LoadMoreSearchResultsRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        searchStore.Verify(
            x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation == null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        searchStore.Verify(
            x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation != null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.AppendSearchResults(
                It.Is<IReadOnlyList<SearchResultListItem>>(
                    results =>
                        results.Count == 1 &&
                        results[0].DocumentId ==
                            finalResult.DocumentId)),
            Times.Once);

        view.Verify(
            x => x.ShowSearchResults(
                It.Is<IReadOnlyList<SearchResultListItem>>(
                    results =>
                        results.Count == 20)),
            Times.Once);
    }

    /// <summary>
    /// Verifies that subsequent result batches retain the file-type filter selected for the original search.
    /// </summary>
    [Fact]
    public async Task LoadMoreRequested_WithFileTypeFilter_PreservesSelectedFileType()
    {
        const string searchText =
            "security";

        const string fileType =
            ".pdf";

        IReadOnlyList<SearchDocumentsResult> searchResults =
            CreateSearchResultsForBatching(21);

        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(searchResults);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns(searchText);

        view
            .SetupGet(x => x.SearchFileType)
            .Returns(fileType);

        _ =
            CreatePresenter(
                view,
                searchStore);

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        view.Raise(
            x => x.LoadMoreSearchResultsRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        searchStore.Verify(
            x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.FileTypes != null &&
                        query.FileTypes.Count == 1 &&
                        query.FileTypes[0] == fileType &&
                        query.Continuation == null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        searchStore.Verify(
            x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.FileTypes != null &&
                        query.FileTypes.Count == 1 &&
                        query.FileTypes[0] == fileType &&
                        query.Continuation != null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that pagination is disabled when the search store returns the final result batch.
    /// </summary>
    [Fact]
    public async Task LoadMoreRequested_WhenFinalBatchIsReturned_DisablesLoadMore()
    {
        const string searchText =
            "security";

        IReadOnlyList<SearchDocumentsResult> initialSearchResults =
            CreateSearchResultsForBatching(21);

        SearchDocumentsResult finalResult =
            initialSearchResults[20];

        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation == null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                initialSearchResults);

        searchStore
            .Setup(x => x.SearchAsync(
                It.Is<SearchDocumentsQuery>(
                    query =>
                        query.SearchText == searchText &&
                        query.Continuation != null &&
                        query.Limit == 20),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                finalResult
            ]);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns(searchText);

        _ =
            CreatePresenter(
                view,
                searchStore);

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        view.Raise(
            x => x.LoadMoreSearchResultsRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        view.Verify(
            x => x.SetLoadMoreEnabled(false),
            Times.AtLeastOnce);

        view.Verify(
            x => x.AppendSearchResults(
                It.Is<IReadOnlyList<SearchResultListItem>>(
                    results =>
                        results.Count == 1 &&
                        results[0].DocumentId ==
                            finalResult.DocumentId)),
            Times.Once);
    }

    /// <summary>
    /// Verifies that pagination is disabled and no additional search is issued when no continuation is available.
    /// </summary>
    [Fact]
    public async Task LoadMoreRequested_WithoutContinuation_DisablesLoadMoreAndDoesNotSearch()
    {
        const string searchText =
            "security";

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns(searchText);

        _ =
            CreatePresenter(
                view,
                searchStore);

        view.Raise(
            x => x.LoadMoreSearchResultsRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        searchStore.Verify(
            x => x.SearchAsync(
                It.IsAny<SearchDocumentsQuery>(),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        view.Verify(
            x => x.SetLoadMoreEnabled(false),
            Times.Once);
    }

    /// <summary>
    /// Verifies that opening the selected document creates or activates its workspace presentation.
    /// </summary>
    [Fact]
    public async Task OpenRequested_SelectedDocument_OpensDocumentInWorkspace()
    {
        Guid documentId =
            Guid.NewGuid();

        const string fileName =
            "security-policy.md";

        const string content =
            "# Security Policy";

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns(documentId);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                Document.Create(
                    documentId,
                    fileName,
                    "Security Policy",
                    "test-hash",
                    "document.dvault"));

        var documentReader =
            new Mock<IDocumentReader>();

        documentReader
            .Setup(x => x.OpenReadAsync(
                documentId,
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            CreateContentStream(
                content));

        var workspaceView =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var getDocumentHandler =
            new GetDocumentHandler(
                repository.Object,
                NullLogger<GetDocumentHandler>.Instance);

        var openDocumentHandler =
            new OpenDocumentHandler(
                repository.Object,
                documentReader.Object,
                new DocumentProcessingOptions(),
                NullLogger<OpenDocumentHandler>.Instance);

        var removeDocumentHandler =
            new RemoveDocumentHandler(
                repository.Object,
                workspaceRepository.Object,
                new Mock<IStorageService>().Object,
                NoOpDocumentArtifactCoordinator.Instance,
                NullLogger<RemoveDocumentHandler>.Instance);

        var workspaceId =
            Guid.NewGuid();

        var applicationSecuritySession =
            new Mock<IApplicationSecuritySession>();

        applicationSecuritySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    0));

        var workspacePresenter =
            new DocumentWorkspacePresenter(
                workspaceView.Object,
                documentViewer.Object,
                getDocumentHandler,
                openDocumentHandler,
                removeDocumentHandler,
                NullLogger<DocumentWorkspacePresenter>.Instance,
                applicationSecuritySession.Object,
                0L);

        var documentPresentation =
            new WorkspaceDocumentPresentation(
                documentId,
                workspacePresenter,
                workspaceView.Object);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId,
                0L))
            .Returns(documentPresentation);

        var workspacePresentationView =
            new Mock<IWorkspacePresentationView>();

        var listDocumentsHandler =
            new ListDocumentsHandler(
                repository.Object,
                NullLogger<ListDocumentsHandler>.Instance);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(registry => registry.Get(workspaceId))
            .Returns((Workspace?)null);

        var addDocumentToWorkspaceHandler =
            new AddDocumentToWorkspaceHandler(
                repository.Object,
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<AddDocumentToWorkspaceHandler>.Instance);

        var removeDocumentFromWorkspaceHandler =
            new RemoveDocumentFromWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<RemoveDocumentFromWorkspaceHandler>.Instance);

        var renameWorkspaceHandler =
            new RenameWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<RenameWorkspaceHandler>.Instance);

        var saveTemporaryWorkspaceHandler =
            new SaveTemporaryWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<SaveTemporaryWorkspaceHandler>.Instance);

        var updateWorkspaceDescriptionHandler =
            new UpdateWorkspaceDescriptionHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<UpdateWorkspaceDescriptionHandler>.Instance);

        var updateWorkspaceLastActiveDocumentHandler =
            new UpdateWorkspaceLastActiveDocumentHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<UpdateWorkspaceLastActiveDocumentHandler>.Instance);

        var workspaceDialogService =
            new Mock<IWorkspaceDialogService>();

        var workspacePresentation =
            new WorkspacePresentation(
                workspaceId,
                WorkspaceType.Temporary,
                null,
                null,
                documentPresentationFactory.Object,
                listDocumentsHandler,
                addDocumentToWorkspaceHandler,
                removeDocumentFromWorkspaceHandler,
                renameWorkspaceHandler,
                saveTemporaryWorkspaceHandler,
                updateWorkspaceDescriptionHandler,
                updateWorkspaceLastActiveDocumentHandler,
                workspaceDialogService.Object,
                workspacePresentationView.Object,
                NullLogger<WorkspacePresentation>.Instance,
                applicationSecuritySession.Object,
                0L);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        workspacePresentationManager
            .Setup(x => x.GetOrCreate(
                It.IsAny<Guid>(),
                It.IsAny<WorkspaceType>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<long>()))
            .Returns(workspacePresentation);

        _ =
            CreatePresenter(
                view,
                searchStore,
                repository,
                documentReader,
                workspacePresentationManager:
                    workspacePresentationManager,
                applicationSecuritySession:
                    applicationSecuritySession);

        view.Raise(
            x => x.OpenRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        repository.Verify(
            x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);

        workspacePresentationManager.Verify(
            x => x.GetOrCreate(
                It.IsAny<Guid>(),
                It.IsAny<WorkspaceType>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<long>()),
            Times.Once);

    }


    /// <summary>
    /// Verifies that a workspace presentation is not created when the security session locks during workspace creation.
    /// </summary>
    [Fact]
    public async Task OpenRequested_WhenSessionLocksDuringWorkspaceCreation_DoesNotCreatePresentation()
    {
        Guid documentId = Guid.NewGuid();

        var repository =
            new Mock<IDocumentRepository>();

        var workspaceCreationStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var workspaceCreationCompletion =
            new TaskCompletionSource<Document?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>(
                (_, _) => workspaceCreationStarted.TrySetResult())
            .Returns(workspaceCreationCompletion.Task);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns(documentId);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository: repository,
                workspacePresentationManager: workspacePresentationManager,
                activeWorkspaceRegistry: activeWorkspaceRegistry,
                applicationSecuritySession: securitySession);

        // Arrange: begin opening a document and pause workspace creation
        // while the document metadata lookup is pending.
        view.Raise(
            x => x.OpenRequested += null,
            EventArgs.Empty);

        await workspaceCreationStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Act: revoke access before the workspace creation handler completes.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        // Complete the handler with authenticated-era document metadata.
        workspaceCreationCompletion.SetResult(
            Document.Create(
                documentId,
                "security-policy.md",
                "Security Policy",
                "test-hash",
                "document.dvault"));

        await WaitForBackgroundOperationAsync();

        // Assert: the stale continuation must not create a presentation.
        workspacePresentationManager.Verify(
            x => x.GetOrCreate(
                It.IsAny<Guid>(),
                It.IsAny<WorkspaceType>(),
                It.IsAny<string?>(),
                It.IsAny<string?>(),
                It.IsAny<long>()),
            Times.Never);

        view.Verify(
            x => x.SetStatus(
                UiMessages.DocumentOpenedStatus),
            Times.Never);

        view.Verify(
            x => x.SetStatus(
                UiMessages.UnableToOpenDocumentStatus),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);

        // The operation's finally block must not re-enable Open.
        view.Verify(
            x => x.SetOpenEnabled(true),
            Times.Never);

        view.Verify(
            x => x.ShowLockedState(),
            Times.AtLeastOnce);

        workspacePresentationManager.Verify(
            x => x.CloseAll(),
            Times.AtLeastOnce);
    }


    /// <summary>
    /// Verifies that an existing temporary workspace presentation is activated instead of creating a duplicate.
    /// </summary>
    [Fact]
    public async Task OpenRequested_WhenTemporaryPresentationAlreadyExists_ActivatesExistingPresentationWithoutCreatingAnother()
    {
        Guid documentId =
            Guid.NewGuid();

        Guid workspaceId =
            Guid.NewGuid();

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns(documentId);

        var repository =
            new Mock<IDocumentRepository>();

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(registry => registry.Get(workspaceId))
            .Returns((Workspace?)null);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        var workspacePresentationView =
            new Mock<IWorkspacePresentationView>();

        var listDocumentsHandler =
            new ListDocumentsHandler(
                repository.Object,
                NullLogger<ListDocumentsHandler>.Instance);

        var addDocumentToWorkspaceHandler =
            new AddDocumentToWorkspaceHandler(
                repository.Object,
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<AddDocumentToWorkspaceHandler>.Instance);

        var removeDocumentFromWorkspaceHandler =
            new RemoveDocumentFromWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<RemoveDocumentFromWorkspaceHandler>.Instance);

        var renameWorkspaceHandler =
            new RenameWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<RenameWorkspaceHandler>.Instance);

        var saveTemporaryWorkspaceHandler =
            new SaveTemporaryWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<SaveTemporaryWorkspaceHandler>.Instance);

        var updateWorkspaceDescriptionHandler =
            new UpdateWorkspaceDescriptionHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<UpdateWorkspaceDescriptionHandler>.Instance);

        var updateWorkspaceLastActiveDocumentHandler =
            new UpdateWorkspaceLastActiveDocumentHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<UpdateWorkspaceLastActiveDocumentHandler>.Instance);

        var workspaceDialogService =
            new Mock<IWorkspaceDialogService>();

        var applicationSecuritySession =
            new Mock<IApplicationSecuritySession>();

        applicationSecuritySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    0));

        var workspacePresentation =
            new WorkspacePresentation(
                workspaceId,
                WorkspaceType.Temporary,
                null,
                null,
                documentPresentationFactory.Object,
                listDocumentsHandler,
                addDocumentToWorkspaceHandler,
                removeDocumentFromWorkspaceHandler,
                renameWorkspaceHandler,
                saveTemporaryWorkspaceHandler,
                updateWorkspaceDescriptionHandler,
                updateWorkspaceLastActiveDocumentHandler,
                workspaceDialogService.Object,
                workspacePresentationView.Object,
                NullLogger<WorkspacePresentation>.Instance,
                applicationSecuritySession.Object,
                0L);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        workspacePresentationManager
            .Setup(x =>
                x.FindTemporaryByDocument(documentId))
            .Returns(workspacePresentation);

        _ =
            CreatePresenter(
                view,
                searchStore,
                repository,
                workspacePresentationManager:
                    workspacePresentationManager,
                applicationSecuritySession:
                    applicationSecuritySession);

        view.Raise(
            x => x.OpenRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        workspacePresentationManager.Verify(
            x =>
                x.FindTemporaryByDocument(documentId),
            Times.Once);

        workspacePresentationManager.Verify(
            x =>
                x.GetOrCreate(
                    It.IsAny<Guid>(),
                    It.IsAny<WorkspaceType>(),
                    It.IsAny<string?>(),
                    It.IsAny<string?>(),
                    It.IsAny<long>()),
            Times.Never);

        workspacePresentationView.Verify(
            x => x.ActivateWorkspace(),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                UiMessages.DocumentOpenedStatus),
            Times.Once);
    }

    /// <summary>
    /// Verifies that an open request without a selected document does not start an open operation.
    /// </summary>
    [Fact]
    public async Task OpenRequested_WithoutSelection_DoesNothing()
    {
        var searchStore =
            new Mock<IDocumentSearchStore>();

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns((Guid?)null);

        var repository =
            new Mock<IDocumentRepository>();

        var documentReader =
            new Mock<IDocumentReader>();

        _ =
            CreatePresenter(
                view,
                searchStore,
                repository,
                documentReader);

        view.Raise(
            x => x.OpenRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        repository.Verify(
            x => x.GetByIdAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        documentReader.Verify(
        x => x.OpenReadAsync(
            It.IsAny<Guid>(),
            It.IsAny<string>(),
            It.IsAny<long>(),
            It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a document-opening failure is reported through the main-form error and status presentation.
    /// </summary>
    [Fact]
    public async Task OpenRequested_WhenOpeningFails_ShowsErrorAndFailureStatus()
    {
        Guid documentId =
            Guid.NewGuid();

        string[] sensitiveMarkers =
        [
            "DOCUMENT-CONTENT-SENTINEL-232",
            "ENCRYPTION-KEY-SENTINEL-232",
            @"C:\Sensitive\Vault\OpenReport-232.pdf",
            "EXCEPTION-DETAIL-SENTINEL-232"
        ];

        string errorMessage =
            string.Join("|", sensitiveMarkers);

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns(documentId);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                Document.Create(
                    documentId,
                    "security-policy.md",
                    "Security Policy",
                    "test-hash",
                    "document.dvault"));

        var documentReader =
            new Mock<IDocumentReader>();

        documentReader
            .Setup(x => x.OpenReadAsync(
                documentId,
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
            new InvalidOperationException(
                errorMessage));

        var logger =
            new RecordingLogger<MainFormPresenter>();

        _ =
            CreatePresenter(
                view,
                searchStore,
                repository,
                documentReader,
                logger: logger);

        view.Raise(
            x => x.OpenRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        view.Verify(
            x => x.SetStatus(
                UiMessages.UnableToOpenDocumentStatus),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToOpenDocument,
                UiMessages.OpenDocumentTitle),
            Times.Once);

        view.Verify(
            x => x.SetOpenEnabled(
                It.IsAny<bool>()),
            Times.AtLeastOnce);

        view.Verify(
            x => x.ShowError(
                It.Is<string>(
                    message => sensitiveMarkers.Any(
                        marker => message.Contains(
                            marker,
                            StringComparison.Ordinal))),
                It.IsAny<string>()),
            Times.Never);

        RecordedLogEntry entry =
            Assert.Single(
                logger.Entries,
                item => item.Level == LogLevel.Error);

        Assert.Contains(
            LogMessages.DocumentOpenFailed,
            entry.Message);

        Assert.Contains(
            $"OperationCode={DiagnosticOperationCodes.DocumentOpenFailure}",
            entry.Message);

        string failureType =
            Assert.IsType<string>(
                entry.Properties["FailureType"]);

        Assert.False(
            string.IsNullOrWhiteSpace(failureType));

        Assert.Contains(
            $"FailureType={failureType}",
            entry.Message);

        Assert.DoesNotContain(
            documentId.ToString(),
            entry.Message);

        Assert.Null(entry.Exception);

        foreach (string marker in sensitiveMarkers)
        {
            Assert.DoesNotContain(marker, entry.Message);

            foreach (object? value in entry.Properties.Values)
            {
                Assert.DoesNotContain(
                    marker,
                    value?.ToString() ?? string.Empty);
            }
        }

        foreach (object? value in entry.Properties.Values)
        {
            Assert.DoesNotContain(
                documentId.ToString(),
                value?.ToString() ?? string.Empty);
        }
    }

    /// <summary>
    /// Verifies that importing a document with an existing content hash shows a duplicate warning without refreshing the document list.
    /// </summary>
    [Fact]
    public async Task ImportRequested_WhenDocumentIsDuplicate_ShowsWarningAndDoesNotRefreshDocuments()
    {
        const string filePath =
            @"C:\Documents\security-policy.md";

        const string duplicateHash =
            "duplicate-hash";

        const string duplicateDescription =
            "The document has already been imported.";

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var view =
            new Mock<IMainFormView>();

        view
            .Setup(x => x.SelectFileToImport())
            .Returns(filePath);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.ExistsByHashAsync(
                duplicateHash,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(true);

        var hashService =
            new Mock<IHashService>();

        hashService
            .Setup(x => x.ComputeSha256Async(
                filePath,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(duplicateHash);

        var importValidator =
            CreateSuccessfulImportValidator();

        _ =
            CreatePresenter(
                view,
                searchStore,
                repository,
                hashService: hashService,
                importValidator: importValidator);

        view.Raise(
            x => x.ImportRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        hashService.Verify(
            x => x.ComputeSha256Async(
                filePath,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.ExistsByHashAsync(
                duplicateHash,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.AddAsync(
                It.IsAny<Document>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        view.Verify(
            x => x.SetStatus(
                duplicateDescription),
            Times.Once);

        view.Verify(
            x => x.ShowWarning(
                duplicateDescription,
                UiMessages.ImportFailedTitle),
            Times.Once);

        view.Verify(
            x => x.ShowDocuments(
                It.IsAny<IReadOnlyList<DocumentListItem>>()),
            Times.Never);

        view.Verify(
            x => x.SetImportEnabled(true),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a successful import is processed and the refreshed document list is displayed.
    /// </summary>
    [Fact]
    public async Task ImportRequested_WhenImportSucceeds_ProcessesDocumentAndRefreshesDocuments()
    {
        // Arrange
        const string filePath =
            @"C:\Documents\security-policy.md";

        const string hash =
            "successful-import-hash";

        Guid? importedDocumentId = null;

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var view =
            new Mock<IMainFormView>();

        view
            .Setup(x => x.SelectFileToImport())
            .Returns(filePath);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.ExistsByHashAsync(
                hash,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        repository
            .Setup(x => x.AddAsync(
                It.IsAny<Document>(),
                It.IsAny<CancellationToken>()))
            .Callback<Document, CancellationToken>(
                (document, _) =>
                {
                    importedDocumentId = document.Id;
                })
            .Returns(Task.CompletedTask);

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                if (importedDocumentId is not Guid documentId)
                {
                    return [];
                }

                return
                [
                    CreateProcessedDocument(
                        documentId,
                        "security-policy.md",
                        DocumentStatus.Available,
                        DocumentProcessingState.Succeeded,
                        DocumentKnowledgeAvailabilityState.Available,
                        1L,
                        1L)
                ];
            });

        var hashService =
            new Mock<IHashService>();

        hashService
            .Setup(x => x.ComputeSha256Async(
                filePath,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(hash);

        var storageService =
            new Mock<IStorageService>();

        storageService
            .Setup(x => x.StoreAsync(
                filePath,
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>(),
                hash))
            .ReturnsAsync("document.dvault");

        var processingService =
            new Mock<IDocumentProcessingService>();

        processingService
            .Setup(x => x.ProcessWithOutcomeAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns((Guid processingDocumentId, CancellationToken _) =>
                Task.FromResult(
                    CreateSuccessfulProcessingOutcome(
                        processingDocumentId)));

        _ =
            CreatePresenter(
                view,
                searchStore,
                repository,
                hashService: hashService,
                storageService: storageService,
                processingService: processingService);

        // Act
        view.Raise(
            x => x.ImportRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Assert
        Assert.NotNull(importedDocumentId);

        hashService.Verify(
            x => x.ComputeSha256Async(
                filePath,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.ExistsByHashAsync(
                hash,
                It.IsAny<CancellationToken>()),
            Times.Once);

        storageService.Verify(
            x => x.StoreAsync(
                filePath,
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>(),
                hash),
            Times.Once);

        repository.Verify(
            x => x.AddAsync(
                It.Is<Document>(
                    document =>
                        document.Id == importedDocumentId &&
                        document.FileName == "security-policy.md" &&
                        document.DisplayName == "security-policy"),
                It.IsAny<CancellationToken>()),
            Times.Once);

        processingService.Verify(
            x => x.ProcessWithOutcomeAsync(
                It.Is<Guid>(
                    documentId =>
                        documentId == importedDocumentId),
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.ShowDocuments(
                It.Is<IReadOnlyList<DocumentListItem>>(
                    documents =>
                        documents.Count == 1 &&
                        documents[0].Id == importedDocumentId &&
                        documents[0].FileName == "security-policy.md" &&
                        documents[0].ProcessingState == "Succeeded" &&
                        documents[0].KeywordSearchAvailability == "Available")),
            Times.Once);

        view.Verify(
            x => x.SetSelectedDocumentId(
                importedDocumentId),
            Times.Once);

        view.Verify(
            x => x.SetOpenEnabled(true),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                "Document imported successfully."),
            Times.Once);

        view.Verify(
            x => x.ShowInformation(
                "Document imported successfully.",
                UiMessages.ImportCompleteTitle),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                UiMessages.DocumentProcessingCompletedStatus),
            Times.Once);

        view.Verify(
            x => x.ShowInformation(
                UiMessages.DocumentProcessingCompletedStatus,
                UiMessages.DocumentProcessingCompletedTitle),
            Times.Once);

        view.Verify(
            x => x.SetImportEnabled(true),
            Times.Once);
    }

    /// <summary>
    /// Verifies that locking the security session during import prevents subsequent protected processing and presentation updates.
    /// </summary>
    [Fact]
    public async Task ImportRequested_WhenSessionLocksDuringImport_DoesNotContinueProtectedWork()
    {
        const string filePath =
            @"C:\Documents\security-policy.md";

        const string hash =
            "locked-import-hash";

        var view =
            new Mock<IMainFormView>();

        view
            .Setup(x => x.SelectFileToImport())
            .Returns(filePath);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.ExistsByHashAsync(
                hash,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        var importSaveStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var importSaveCompletion =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        repository
            .Setup(x => x.AddAsync(
                It.IsAny<Document>(),
                It.IsAny<CancellationToken>()))
            .Callback<Document, CancellationToken>(
                (_, _) => importSaveStarted.TrySetResult())
            .Returns(() => importSaveCompletion.Task);

        var hashService =
            new Mock<IHashService>();

        hashService
            .Setup(x => x.ComputeSha256Async(
                filePath,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(hash);

        var storageService =
            new Mock<IStorageService>();

        storageService
            .Setup(x => x.StoreAsync(
                filePath,
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>(),
                hash))
            .ReturnsAsync("document.dvault");

        var processingService =
            new Mock<IDocumentProcessingService>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository: repository,
                hashService: hashService,
                storageService: storageService,
                processingService: processingService,
                workspacePresentationManager: workspacePresentationManager,
                applicationSecuritySession: securitySession);

        // Arrange: begin importing and pause the repository save.
        view.Raise(
            x => x.ImportRequested += null,
            EventArgs.Empty);

        await importSaveStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Act: revoke protected access while the import is still pending.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        // Complete the import operation after the session has been locked.
        importSaveCompletion.SetResult();

        await WaitForBackgroundOperationAsync();

        // Assert: the import may finish its already-started persistence,
        // but protected follow-up work must not continue.
        repository.Verify(
            x => x.AddAsync(
                It.IsAny<Document>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        processingService.Verify(
            x => x.ProcessWithOutcomeAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);

        view.Verify(
            x => x.ShowDocuments(
                It.IsAny<IReadOnlyList<DocumentListItem>>()),
            Times.Never);

        view.Verify(
            x => x.SetSelectedDocumentId(
                It.IsAny<Guid?>()),
            Times.Never);

        view.Verify(
            x => x.SetStatus(
                "Document imported successfully."),
            Times.Never);

        view.Verify(
            x => x.ShowInformation(
                "Document imported successfully.",
                UiMessages.ImportCompleteTitle),
            Times.Never);

        view.Verify(
            x => x.SetImportEnabled(true),
            Times.Never);

        view.Verify(
            x => x.ShowLockedState(),
            Times.AtLeastOnce);

        workspacePresentationManager.Verify(
            x => x.CloseAll(),
            Times.AtLeastOnce);
    }

    /// <summary>
    /// Verifies successful, failed, and cancelled automatic processing results are suppressed when the security session is invalidated during processing.
    /// </summary>
    /// <param name="processingFails">
    /// Whether the pending processing operation completes with an unexpected failure.
    /// </param>
    /// <param name="processingIsCancelled">
    /// Whether the pending processing operation completes through cancellation.
    /// </param>
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task ImportRequested_WhenSessionLocksDuringAutomaticProcessing_DoesNotPublishStaleOutcome(
        bool processingFails,
        bool processingIsCancelled)
    {
        // Arrange
        const string filePath =
            @"C:\Documents\security-policy.md";

        const string hash =
            "locked-automatic-processing-hash";

        Guid? importedDocumentId = null;

        var view =
            new Mock<IMainFormView>();

        view
            .Setup(x => x.SelectFileToImport())
            .Returns(filePath);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.ExistsByHashAsync(
                hash,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        repository
            .Setup(x => x.AddAsync(
                It.IsAny<Document>(),
                It.IsAny<CancellationToken>()))
            .Callback<Document, CancellationToken>(
                (document, _) =>
                {
                    importedDocumentId = document.Id;
                })
            .Returns(Task.CompletedTask);

        var hashService =
            new Mock<IHashService>();

        hashService
            .Setup(x => x.ComputeSha256Async(
                filePath,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(hash);

        var storageService =
            new Mock<IStorageService>();

        storageService
            .Setup(x => x.StoreAsync(
                filePath,
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>(),
                hash))
            .ReturnsAsync("document.dvault");

        var processingStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var processingCompletion =
            new TaskCompletionSource<DocumentProcessingOutcome>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var processingService =
            new Mock<IDocumentProcessingService>();

        processingService
            .Setup(x => x.ProcessWithOutcomeAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>(
                (_, _) => processingStarted.TrySetResult())
            .Returns(processingCompletion.Task);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository,
                hashService: hashService,
                storageService: storageService,
                processingService: processingService,
                workspacePresentationManager: workspacePresentationManager,
                applicationSecuritySession: securitySession);

        // Act: begin the import and wait until automatic processing is running.
        view.Raise(
            x => x.ImportRequested += null,
            EventArgs.Empty);

        await processingStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.NotNull(importedDocumentId);

        // Revoke protected access while the processing operation is still pending.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        // Complete processing only after the session has been invalidated.
        if (processingFails)
        {
            processingCompletion.SetException(
                new InvalidOperationException(
                    "PROCESSING-EXCEPTION-SENTINEL-243"));
        }
        else if (processingIsCancelled)
        {
            processingCompletion.SetCanceled(TestContext.Current.CancellationToken);
        }
        else
        {
            processingCompletion.SetResult(
                CreateSuccessfulProcessingOutcome(
                    importedDocumentId.Value));
        }

        await WaitForBackgroundOperationAsync();

        // Assert: import persistence may complete, but stale follow-up work must not publish.
        repository.Verify(
            x => x.AddAsync(
                It.Is<Document>(
                    document =>
                        document.Id == importedDocumentId &&
                        document.FileName == "security-policy.md"),
                It.IsAny<CancellationToken>()),
            Times.Once);

        processingService.Verify(
            x => x.ProcessWithOutcomeAsync(
                importedDocumentId.Value,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);

        view.Verify(
            x => x.ShowDocuments(
                It.IsAny<IReadOnlyList<DocumentListItem>>()),
            Times.Never);

        view.Verify(
            x => x.SetSelectedDocumentId(
                It.IsAny<Guid?>()),
            Times.Never);

        view.Verify(
            x => x.SetStatus(
                "Document imported successfully."),
            Times.Never);

        view.Verify(
            x => x.ShowInformation(
                "Document imported successfully.",
                UiMessages.ImportCompleteTitle),
            Times.Never);

        view.Verify(
            x => x.SetStatus(
                UiMessages.DocumentProcessingCompletedStatus),
            Times.Never);

        view.Verify(
            x => x.ShowInformation(
                It.IsAny<string>(),
                UiMessages.DocumentProcessingCompletedTitle),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                UiMessages.DocumentProcessingTitle),
            Times.Never);

        view.Verify(
            x => x.ShowWarning(
                It.IsAny<string>(),
                UiMessages.DocumentProcessingTitle),
            Times.Never);

        view.Verify(
            x => x.SetImportEnabled(true),
            Times.Never);

        view.Verify(
            x => x.SetOpenEnabled(true),
            Times.Never);

        view.Verify(
            x => x.ShowLockedState(),
            Times.AtLeastOnce);

        workspacePresentationManager.Verify(
            x => x.CloseAll(),
            Times.AtLeastOnce);
    }

    /// <summary>
    /// Verifies that an import without a registered text extractor skips processing but still refreshes the imported document list.
    /// </summary>
    [Theory]
    [MemberData(nameof(ImportableFormatsWithoutExtractors))]
    public async Task ImportRequested_WhenNoExtractorIsAvailable_SkipsProcessingAndRefreshesDocuments(
        string extension)
    {
        string filePath =
            $@"C:\Sensitive\PRIVATE_DOCUMENT_SENTINEL_232{extension}";

        string fileName =
            $"PRIVATE_DOCUMENT_SENTINEL_232{extension}";

        const string hash =
            "unsupported-format-hash";

        Guid? importedDocumentId = null;

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var view =
            new Mock<IMainFormView>();

        view
            .Setup(x => x.SelectFileToImport())
            .Returns(filePath);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.ExistsByHashAsync(
                hash,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        repository
            .Setup(x => x.AddAsync(
                It.IsAny<Document>(),
                It.IsAny<CancellationToken>()))
            .Callback<Document, CancellationToken>(
                (document, _) =>
                {
                    importedDocumentId = document.Id;
                })
            .Returns(Task.CompletedTask);

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                if (importedDocumentId is not Guid documentId)
                {
                    return [];
                }

                return
                [
                    Document.Restore(
                    documentId,
                    fileName,
                    "document",
                    hash,
                    "document.dvault",
                    DateTime.UtcNow,
                    DocumentStatus.Imported)
                ];
            });

        var hashService =
            new Mock<IHashService>();

        hashService
            .Setup(x => x.ComputeSha256Async(
                filePath,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(hash);

        var storageService =
            new Mock<IStorageService>();

        storageService
            .Setup(x => x.StoreAsync(
                filePath,
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>(),
                hash))
            .ReturnsAsync("document.dvault");

        var processingService =
            new Mock<IDocumentProcessingService>();

        var logger =
            new RecordingLogger<MainFormPresenter>();

        _ =
            CreatePresenter(
                view,
                searchStore,
                repository,
                hashService: hashService,
                storageService: storageService,
                processingService: processingService,
                logger: logger);

        // Act
        view.Raise(
            x => x.ImportRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Assert
        Assert.NotNull(importedDocumentId);

        repository.Verify(
            x => x.AddAsync(
                It.Is<Document>(
                    document =>
                        document.Id == importedDocumentId &&
                        document.FileName == fileName &&
                        document.DisplayName == "PRIVATE_DOCUMENT_SENTINEL_232"),
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);

        processingService.Verify(
            x => x.ProcessWithOutcomeAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        var skipLog = Assert.Single(
            logger.Entries,
            entry => entry.Message.Contains(
                "Document processing skipped because no text extractor is available for file extension",
                StringComparison.Ordinal));

        Assert.Null(skipLog.Exception);

        Assert.Equal(
            Path.GetExtension(fileName),
            Assert.IsType<string>(skipLog.Properties["FileExtension"]));

        Assert.DoesNotContain(fileName, skipLog.Message);

        Assert.DoesNotContain(
            fileName,
            string.Join(
                Environment.NewLine,
                skipLog.Properties.Select(
                    property => $"{property.Key}={property.Value}")));

        view.Verify(
            x => x.ShowDocuments(
                It.Is<IReadOnlyList<DocumentListItem>>(
                    documents =>
                        documents.Count == 1 &&
                        documents[0].Id == importedDocumentId &&
                        documents[0].FileName == fileName)),
            Times.Once);

        view.Verify(
            x => x.SetSelectedDocumentId(
                importedDocumentId),
            Times.Once);

        view.Verify(
            x => x.SetOpenEnabled(true),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                "Document imported successfully."),
            Times.Once);

        view.Verify(
            x => x.ShowInformation(
                "Document imported successfully.",
                UiMessages.ImportCompleteTitle),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                UiMessages.DocumentProcessingUnsupportedStatus),
            Times.Once);

        view.Verify(
            x => x.ShowWarning(
                UiMessages.DocumentProcessingUnsupportedMessage,
                UiMessages.DocumentProcessingTitle),
            Times.Once);

        view.Verify(
            x => x.SetImportEnabled(true),
            Times.Once);
    }

    /// <summary>
    /// Verifies that successful import remains distinct from failed and cancelled automatic processing outcomes.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ImportRequested_WhenProcessingFailsOrIsCancelled_ReportsIndependentProcessingOutcome(
        bool cancelProcessing)
    {
        // Arrange
        const string filePath =
            @"C:\Documents\security-policy.md";

        const string hash =
            "processing-failure-hash";

        string[] sensitiveMarkers =
        [
            "DOCUMENT-CONTENT-SENTINEL-232",
            "ENCRYPTION-KEY-SENTINEL-232",
            filePath,
            "EXCEPTION-DETAIL-SENTINEL-232"
        ];

        string errorMessage =
            string.Join("|", sensitiveMarkers);

        Exception processingException =
            cancelProcessing
                ? new OperationCanceledException(errorMessage)
                : new InvalidOperationException(errorMessage);

        Guid? importedDocumentId = null;

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var view =
            new Mock<IMainFormView>();

        view
            .Setup(x => x.SelectFileToImport())
            .Returns(filePath);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.ExistsByHashAsync(
                hash,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(false);

        repository
            .Setup(x => x.AddAsync(
                It.IsAny<Document>(),
                It.IsAny<CancellationToken>()))
            .Callback<Document, CancellationToken>(
                (document, _) =>
                {
                    importedDocumentId = document.Id;
                })
            .Returns(Task.CompletedTask);

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(() =>
            {
                if (importedDocumentId is not Guid documentId)
                {
                    return [];
                }

                return
                [
                    CreateProcessedDocument(
                        documentId,
                        "security-policy.md",
                        cancelProcessing
                            ? DocumentStatus.Imported
                            : DocumentStatus.Failed,
                        cancelProcessing
                            ? DocumentProcessingState.Cancelled
                            : DocumentProcessingState.Failed,
                        DocumentKnowledgeAvailabilityState.Unavailable,
                        1L,
                        0L)
                ];
            });

        var hashService =
            new Mock<IHashService>();

        hashService
            .Setup(x => x.ComputeSha256Async(
                filePath,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(hash);

        var storageService =
            new Mock<IStorageService>();

        storageService
            .Setup(x => x.StoreAsync(
                filePath,
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>(),
                hash))
            .ReturnsAsync("document.dvault");

        var processingService =
            new Mock<IDocumentProcessingService>();

        processingService
            .Setup(x => x.ProcessWithOutcomeAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(processingException);

        var logger =
            new RecordingLogger<MainFormPresenter>();

        _ =
            CreatePresenter(
                view,
                searchStore,
                repository,
                hashService: hashService,
                storageService: storageService,
                processingService: processingService,
                logger: logger);

        // Act
        view.Raise(
            x => x.ImportRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Assert
        Assert.NotNull(importedDocumentId);

        repository.Verify(
            x => x.AddAsync(
                It.Is<Document>(
                    document =>
                        document.Id == importedDocumentId &&
                        document.FileName == "security-policy.md" &&
                        document.DisplayName == "security-policy"),
                It.IsAny<CancellationToken>()),
            Times.Once);

        processingService.Verify(
            x => x.ProcessWithOutcomeAsync(
                importedDocumentId.Value,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.ShowDocuments(
                It.Is<IReadOnlyList<DocumentListItem>>(
                    documents =>
                        documents.Count == 1 &&
                        documents[0].Id == importedDocumentId &&
                        documents[0].ProcessingState ==
                            (cancelProcessing ? "Cancelled" : "Failed") &&
                        documents[0].KeywordSearchAvailability == "Unavailable")),
            Times.Once);

        view.Verify(
            x => x.SetSelectedDocumentId(
                importedDocumentId),
            Times.Once);

        view.Verify(
            x => x.SetOpenEnabled(true),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                "Document imported successfully."),
            Times.Once);

        view.Verify(
            x => x.ShowInformation(
                "Document imported successfully.",
                UiMessages.ImportCompleteTitle),
            Times.Once);

        string diagnosticDescription =
            cancelProcessing
                ? "Document processing was cancelled."
                : "The document could not be processed because an unexpected error occurred.";

        string nextAction =
            cancelProcessing
                ? "Start processing again when ready."
                : "Try processing again. If the issue persists, contact support.";

        string expectedProcessingMessage =
            $"{diagnosticDescription}{Environment.NewLine}{Environment.NewLine}{nextAction}";

        view.Verify(
            x => x.SetStatus(diagnosticDescription),
            Times.Once);

        if (cancelProcessing)
        {
            view.Verify(
                x => x.ShowWarning(
                    expectedProcessingMessage,
                    UiMessages.DocumentProcessingTitle),
                Times.Once);

            view.Verify(
                x => x.ShowError(
                    expectedProcessingMessage,
                    UiMessages.DocumentProcessingTitle),
                Times.Never);

            Assert.DoesNotContain(
                logger.Entries,
                entry => entry.Level == LogLevel.Error);
        }
        else
        {
            view.Verify(
                x => x.ShowError(
                    expectedProcessingMessage,
                    UiMessages.DocumentProcessingTitle),
                Times.Once);

            view.Verify(
                x => x.ShowWarning(
                    expectedProcessingMessage,
                    UiMessages.DocumentProcessingTitle),
                Times.Never);

            RecordedLogEntry entry =
                Assert.Single(
                    logger.Entries,
                    item => item.Level == LogLevel.Error);

            Assert.Contains(
                ApplicationLogMessages.DocumentProcessingFailed,
                entry.Message);

            Assert.Contains(
                $"OperationCode={DiagnosticOperationCodes.DocumentProcessingFailure}",
                entry.Message);

            Assert.Contains(
                $"FailureType={nameof(InvalidOperationException)}",
                entry.Message);

            Assert.Null(entry.Exception);

            foreach (string marker in sensitiveMarkers)
            {
                Assert.DoesNotContain(marker, entry.Message);

                foreach (object? value in entry.Properties.Values)
                {
                    Assert.DoesNotContain(
                        marker,
                        value?.ToString() ?? string.Empty);
                }
            }
        }

        view.Verify(
            x => x.SetStatus(
                UiMessages.UnexpectedImportError),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnexpectedImportError,
                UiMessages.DeskVaultTitle),
            Times.Never);

        view.Verify(
            x => x.SetImportEnabled(true),
            Times.Once);

        foreach (string marker in sensitiveMarkers)
        {
            Assert.DoesNotContain(
                marker,
                expectedProcessingMessage);
        }
    }

    /// <summary>
    /// Verifies that unsuccessful and cancelled manual reprocessing refresh authoritative state and present safe, distinct outcomes.
    /// </summary>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReprocessRequested_WhenProcessingFailsOrIsCancelled_RefreshesAndPresentsSafeOutcome(
        bool cancelProcessing)
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        string[] sensitiveMarkers =
        [
            "DOCUMENT-CONTENT-SENTINEL-232",
            "ENCRYPTION-KEY-SENTINEL-232",
            @"C:\Sensitive\Vault\ReprocessReport-232.csv",
            "EXCEPTION-DETAIL-SENTINEL-232"
        ];

        string errorMessage =
            string.Join("|", sensitiveMarkers);

        Exception processingException =
            cancelProcessing
                ? new OperationCanceledException(errorMessage)
                : new InvalidOperationException(errorMessage);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns(documentId);

        view
            .SetupGet(x => x.SelectedDocumentFileName)
            .Returns("ReprocessReport-232.csv");

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                CreateProcessedDocument(
                    documentId,
                    "ReprocessReport-232.csv",
                    cancelProcessing
                        ? DocumentStatus.Available
                        : DocumentStatus.Failed,
                    cancelProcessing
                        ? DocumentProcessingState.Cancelled
                        : DocumentProcessingState.Failed,
                    DocumentKnowledgeAvailabilityState.Available,
                    2L,
                    1L)
            ]);

        var processingService =
            new Mock<IDocumentProcessingService>();

        processingService
            .Setup(x => x.ProcessWithOutcomeAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(processingException);

        var logger =
            new RecordingLogger<MainFormPresenter>();

        _ =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository,
                processingService: processingService,
                logger: logger);

        // Act
        view.Raise(
            x => x.ReprocessRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Assert
        processingService.Verify(
            x => x.ProcessWithOutcomeAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.ShowDocuments(
                It.Is<IReadOnlyList<DocumentListItem>>(
                    documents =>
                        documents.Count == 1 &&
                        documents[0].Id == documentId &&
                        documents[0].ProcessingState ==
                            (cancelProcessing ? "Cancelled" : "Failed") &&
                        documents[0].KeywordSearchAvailability == "Available")),
            Times.Once);

        string diagnosticDescription =
            cancelProcessing
                ? "Document processing was cancelled."
                : "The document could not be processed because an unexpected error occurred.";

        string nextAction =
            cancelProcessing
                ? "Start processing again when ready."
                : "Try processing again. If the issue persists, contact support.";

        string expectedProcessingMessage =
            $"{diagnosticDescription}{Environment.NewLine}{Environment.NewLine}{nextAction}";

        view.Verify(
            x => x.SetStatus(diagnosticDescription),
            Times.Once);

        if (cancelProcessing)
        {
            view.Verify(
                x => x.ShowWarning(
                    expectedProcessingMessage,
                    UiMessages.DocumentProcessingTitle),
                Times.Once);

            view.Verify(
                x => x.ShowError(
                    expectedProcessingMessage,
                    UiMessages.DocumentProcessingTitle),
                Times.Never);

            Assert.DoesNotContain(
                logger.Entries,
                entry => entry.Level == LogLevel.Error);
        }
        else
        {
            view.Verify(
                x => x.ShowError(
                    expectedProcessingMessage,
                    UiMessages.DocumentProcessingTitle),
                Times.Once);

            view.Verify(
                x => x.ShowWarning(
                    expectedProcessingMessage,
                    UiMessages.DocumentProcessingTitle),
                Times.Never);

            RecordedLogEntry entry =
                Assert.Single(
                    logger.Entries,
                    item => item.Level == LogLevel.Error);

            Assert.Contains(
                LogMessages.DocumentReprocessFailed,
                entry.Message);

            Assert.Contains(
                $"OperationCode={DiagnosticOperationCodes.DocumentReprocessFailure}",
                entry.Message);

            Assert.Contains(
                $"FailureType={nameof(InvalidOperationException)}",
                entry.Message);

            Assert.Null(entry.Exception);

            foreach (string marker in sensitiveMarkers)
            {
                Assert.DoesNotContain(marker, entry.Message);

                foreach (object? value in entry.Properties.Values)
                {
                    Assert.DoesNotContain(
                        marker,
                        value?.ToString() ?? string.Empty);
                }
            }

            Assert.DoesNotContain(
                documentId.ToString(),
                entry.Message);
        }

        view.Verify(
            x => x.SetImportEnabled(true),
            Times.Once);

        view.Verify(
            x => x.SetOpenEnabled(true),
            Times.AtLeastOnce);

        view.Verify(
            x => x.SetRemoveEnabled(true),
            Times.AtLeastOnce);

        view.Verify(
            x => x.SetStatus(
                UiMessages.UnableToReprocessDocumentStatus),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToReprocessDocument,
                UiMessages.ReprocessDocumentTitle),
            Times.Never);
    }
    /// <summary>
    /// Verifies that not-found and superseded processing outcomes refresh authoritative state and present their controlled warning diagnostics.
    /// </summary>
    /// <param name="isSuperseded">
    /// Whether the processing attempt was superseded by a newer processing generation instead of producing a not-found result.
    /// </param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReprocessRequested_WhenProcessingOutcomeIsNotFoundOrSuperseded_RefreshesAndShowsSafeWarning(
        bool isSuperseded)
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        const string fileName = "outcome-report.md";
        const string resultMessageSentinel = "PROCESSING-RESULT-SENTINEL-243";

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns(documentId);

        view
            .SetupGet(x => x.SelectedDocumentFileName)
            .Returns(fileName);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                CreateProcessedDocument(
                    documentId,
                    fileName,
                    DocumentStatus.Available,
                    DocumentProcessingState.Failed,
                    DocumentKnowledgeAvailabilityState.Available,
                    2L,
                    1L)
            ]);

        DocumentProcessingOutcome processingOutcome =
            isSuperseded
                ? DocumentProcessingOutcomeMapper.FromException(
                    new DocumentStaleProcessingGenerationException(
                        documentId,
                        1L,
                        2L))
                : DocumentProcessingOutcomeMapper.FromResult(
                    new ProcessDocumentResult(
                        ProcessDocumentResultStatus.NotFound,
                        null,
                        resultMessageSentinel));

        var processingService =
            new Mock<IDocumentProcessingService>();

        processingService
            .Setup(x => x.ProcessWithOutcomeAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(processingOutcome);

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository,
                processingService: processingService);

        // Act
        view.Raise(
            x => x.ReprocessRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Assert
        processingService.Verify(
            x => x.ProcessWithOutcomeAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.ShowDocuments(
                It.Is<IReadOnlyList<DocumentListItem>>(
                    documents =>
                        documents.Count == 1 &&
                        documents[0].Id == documentId)),
            Times.Once);

        string diagnosticDescription =
            isSuperseded
                ? "This processing attempt was superseded by a newer attempt."
                : "The document could not be found for processing.";

        string nextAction =
            isSuperseded
                ? "Refresh the document status to view the current processing result."
                : "Refresh the document list and try again. If the document is still listed, verify that it remains available in the vault.";

        string expectedProcessingMessage =
            $"{diagnosticDescription}{Environment.NewLine}{Environment.NewLine}{nextAction}";

        view.Verify(
            x => x.SetStatus(diagnosticDescription),
            Times.Once);

        view.Verify(
            x => x.ShowWarning(
                expectedProcessingMessage,
                UiMessages.DocumentProcessingTitle),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                UiMessages.DocumentProcessingTitle),
            Times.Never);

        view.Verify(
            x => x.ShowInformation(
                It.IsAny<string>(),
                UiMessages.ReprocessDocumentTitle),
            Times.Never);

        view.Verify(
            x => x.SetStatus(
                UiMessages.UnableToReprocessDocumentStatus),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToReprocessDocument,
                UiMessages.ReprocessDocumentTitle),
            Times.Never);

        Assert.DoesNotContain(
            resultMessageSentinel,
            diagnosticDescription);

        Assert.DoesNotContain(
            resultMessageSentinel,
            expectedProcessingMessage);
    }

    /// <summary>
    /// Verifies that a typed resource-limit processing failure refreshes authoritative state and presents the controlled failure diagnostic.
    /// </summary>
    [Fact]
    public async Task ReprocessRequested_WhenProcessingOutcomeFailsWithResourceLimit_ShowsSafeDiagnosticAndRefreshes()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        const string fileName = "ReprocessReport-232.csv";

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns(documentId);

        view
            .SetupGet(x => x.SelectedDocumentFileName)
            .Returns(fileName);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                CreateProcessedDocument(
                    documentId,
                    fileName,
                    DocumentStatus.Available,
                    DocumentProcessingState.Failed,
                    DocumentKnowledgeAvailabilityState.Available,
                    2L,
                    1L)
            ]);

        var processingService =
            new Mock<IDocumentProcessingService>();

        processingService
            .Setup(x => x.ProcessWithOutcomeAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new DocumentResourceLimitExceededException(
                    1_048_576L,
                    2_097_152L));

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository,
                processingService: processingService);

        // Act
        view.Raise(
            x => x.ReprocessRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Assert
        processingService.Verify(
            x => x.ProcessWithOutcomeAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.ShowDocuments(
                It.Is<IReadOnlyList<DocumentListItem>>(
                    documents =>
                        documents.Count == 1 &&
                        documents[0].Id == documentId)),
            Times.Once);

        const string diagnosticDescription =
            "The document exceeds the configured processing size limit.";

        const string nextAction =
            "Use a smaller document or ask an administrator to review the processing size limit.";

        string expectedProcessingMessage =
            $"{diagnosticDescription}{Environment.NewLine}{Environment.NewLine}{nextAction}";

        view.Verify(
            x => x.SetStatus(diagnosticDescription),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                expectedProcessingMessage,
                UiMessages.DocumentProcessingTitle),
            Times.Once);

        view.Verify(
            x => x.ShowWarning(
                It.IsAny<string>(),
                UiMessages.DocumentProcessingTitle),
            Times.Never);

        view.Verify(
            x => x.ShowInformation(
                It.IsAny<string>(),
                UiMessages.ReprocessDocumentTitle),
            Times.Never);

        view.Verify(
            x => x.SetStatus(
                UiMessages.UnableToReprocessDocumentStatus),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToReprocessDocument,
                UiMessages.ReprocessDocumentTitle),
            Times.Never);

        Assert.DoesNotContain(
            "DocumentResourceLimitExceededException",
            expectedProcessingMessage);

        Assert.DoesNotContain(
            "2097152",
            expectedProcessingMessage);
    }

    /// <summary>
    /// Verifies that successful reprocessing refreshes the document list and presents a success notification.
    /// </summary>
    [Fact]
    public async Task ReprocessRequested_WhenProcessingSucceeds_RefreshesDocumentsAndShowsSuccess()
    {
        Guid documentId =
            Guid.NewGuid();

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns(documentId);

        view
            .SetupGet(x => x.SelectedDocumentFileName)
            .Returns("security-policy.md");

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
            [
                Document.Restore(
                    documentId,
                    "security-policy.md",
                    "Security Policy",
                    "test-hash",
                    "document.dvault",
                    DateTime.UtcNow,
                    DocumentStatus.Available)
            ]);

        var processingService =
            new Mock<IDocumentProcessingService>();

        processingService
            .Setup(x => x.ProcessWithOutcomeAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                CreateSuccessfulProcessingOutcome(documentId));

        _ =
            CreatePresenter(
                view,
                searchStore,
                repository,
                processingService: processingService);

        view.Raise(
            x => x.ReprocessRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        processingService.Verify(
            x => x.ProcessWithOutcomeAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.ShowDocuments(
                It.Is<IReadOnlyList<DocumentListItem>>(
                    documents =>
                        documents.Count == 1 &&
                        documents[0].Id == documentId &&
                        documents[0].FileName == "security-policy.md")),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                UiMessages.DocumentReprocessedStatus),
            Times.Once);

        view.Verify(
            x => x.ShowInformation(
                UiMessages.DocumentReprocessedStatus,
                UiMessages.ReprocessDocumentTitle),
            Times.Once);

        view.Verify(
            x => x.SetImportEnabled(true),
            Times.Once);

        view.Verify(
            x => x.SetOpenEnabled(true),
            Times.AtLeastOnce);

        view.Verify(
            x => x.SetRemoveEnabled(true),
            Times.AtLeastOnce);

        view.Verify(
            x => x.SetReprocessEnabled(true),
            Times.AtLeastOnce);
    }

    /// <summary>
    /// Verifies that processing completion after a session lock cannot publish success or re-enable protected document actions.
    /// </summary>
    [Fact]
    public async Task ReprocessRequested_WhenSessionLocksDuringProcessing_DoesNotPublishStaleSuccessOrReenableControls()
    {
        Guid documentId =
            Guid.NewGuid();

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns(documentId);

        view
            .SetupGet(x => x.SelectedDocumentFileName)
            .Returns("security-policy.md");

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var processingStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var processingCompletion =
            new TaskCompletionSource<DocumentProcessingOutcome>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var processingService =
            new Mock<IDocumentProcessingService>();

        processingService
            .Setup(x => x.ProcessWithOutcomeAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>(
                (_, _) => processingStarted.TrySetResult())
            .Returns(processingCompletion.Task);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository,
                processingService: processingService,
                applicationSecuritySession: securitySession);

        view.Raise(
            x => x.ReprocessRequested += null,
            EventArgs.Empty);

        await processingStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Lock the session while processing is still in flight.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        processingCompletion.SetResult(CreateSuccessfulProcessingOutcome(documentId));

        await WaitForBackgroundOperationAsync();

        processingService.Verify(
            x => x.ProcessWithOutcomeAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);

        view.Verify(
            x => x.ShowLockedState(),
            Times.AtLeastOnce);

        view.Verify(
            x => x.SetStatus(
                UiMessages.DocumentReprocessedStatus),
            Times.Never);

        view.Verify(
            x => x.ShowInformation(
                UiMessages.DocumentReprocessedStatus,
                UiMessages.ReprocessDocumentTitle),
            Times.Never);

        view.Verify(
            x => x.SetImportEnabled(true),
            Times.Never);

        view.Verify(
            x => x.SetOpenEnabled(true),
            Times.Never);

        view.Verify(
            x => x.SetRemoveEnabled(true),
            Times.Never);

        view.Verify(
            x => x.SetReprocessEnabled(true),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a document without a supported text extractor cannot be reprocessed and has reprocessing disabled.
    /// </summary>
    [Fact]
    public async Task ReprocessRequested_UnsupportedDocument_DisablesReprocessAndDoesNotProcess()
    {
        Guid documentId =
            Guid.NewGuid();

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns(documentId);

        view
            .SetupGet(x => x.SelectedDocumentFileName)
            .Returns("PRIVATE_DOCUMENT_SENTINEL_232.docx");

        var processingService =
            new Mock<IDocumentProcessingService>();

        var logger =
            new RecordingLogger<MainFormPresenter>();

        _ =
            CreatePresenter(
                view,
                searchStore,
                processingService: processingService,
                logger: logger);

        view.Raise(
            x => x.ReprocessRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        processingService.Verify(
            x => x.ProcessWithOutcomeAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        var skipLog = Assert.Single(
            logger.Entries,
            entry => entry.Message.Contains(
                "Document reprocessing skipped because no text extractor is available for file extension",
                StringComparison.Ordinal));

        Assert.Null(skipLog.Exception);
        Assert.Equal(
            ".docx",
            Assert.IsType<string>(skipLog.Properties["FileExtension"]));
        Assert.DoesNotContain(
            "PRIVATE_DOCUMENT_SENTINEL_232.docx",
            skipLog.Message);
        Assert.DoesNotContain(
            "PRIVATE_DOCUMENT_SENTINEL_232",
            string.Join(
                Environment.NewLine,
                skipLog.Properties.Select(
                    property => $"{property.Key}={property.Value}")));

        view.Verify(
            x => x.SetReprocessEnabled(false),
            Times.AtLeastOnce);

        view.Verify(
            x => x.SetStatus(
                UiMessages.ReprocessingDocumentStatus),
            Times.Never);
    }

    /// <summary>
    /// Verifies that workspace-creation failures are logged safely and reported through a generic error.
    /// </summary>
    [Fact]
    public async Task WorkspaceCreateRequested_WhenCreationThrows_LogsSafeDiagnosticAndShowsGenericError()
    {
        string[] sensitiveMarkers =
        [
            "WORKSPACE-NAME-SENTINEL-232",
            "WORKSPACE-DESCRIPTION-SENTINEL-232",
            @"C:\Sensitive\Workspace\workspace.db",
            "EXCEPTION-DETAIL-SENTINEL-232"
        ];

        string exceptionMessage =
            string.Join("|", sensitiveMarkers);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(x => x.AddAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(exceptionMessage));

        var view =
            new Mock<IMainFormView>();

        view
            .Setup(x => x.ShowCreateWorkspaceDialog())
            .Returns(
                new WorkspaceCreateRequest(
                    sensitiveMarkers[0],
                    sensitiveMarkers[1]));

        var logger =
            new RecordingLogger<MainFormPresenter>();

        _ = CreatePresenter(
            view,
            new Mock<IDocumentSearchStore>(),
            workspaceRepository: workspaceRepository,
            logger: logger);

        view.Raise(
            x => x.WorkspaceCreateRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        workspaceRepository.Verify(
            x => x.AddAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                UiMessages.UnableToCreateWorkspace),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToCreateWorkspace,
                UiMessages.CreateWorkspaceTitle),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                It.Is<string>(
                    message => sensitiveMarkers.Any(
                        marker => message.Contains(
                            marker,
                            StringComparison.Ordinal))),
                It.IsAny<string>()),
            Times.Never);

        RecordedLogEntry entry =
            Assert.Single(
                logger.Entries,
                item => item.Level == LogLevel.Error);

        Assert.Contains(
            LogMessages.WorkspaceCreationUnexpectedFailure,
            entry.Message);

        Assert.Contains(
            $"OperationCode={DiagnosticOperationCodes.WorkspaceCreationFailure}",
            entry.Message);

        Assert.Contains(
            $"FailureType={nameof(InvalidOperationException)}",
            entry.Message);

        Assert.Null(entry.Exception);

        foreach (string marker in sensitiveMarkers)
        {
            Assert.DoesNotContain(marker, entry.Message);

            foreach (object? value in entry.Properties.Values)
            {
                Assert.DoesNotContain(
                    marker,
                    value?.ToString() ?? string.Empty);
            }
        }
    }

    /// <summary>
    /// Verifies that workspace-close failures produce a safe diagnostic and a generic user-facing error.
    /// </summary>
    [Fact]
    public async Task WorkspaceCloseRequested_WhenCloseThrows_LogsSafeDiagnosticAndShowsGenericError()
    {
        Guid workspaceId = Guid.NewGuid();

        string[] sensitiveMarkers =
        [
            "WORKSPACE-NAME-SENTINEL-232",
            "WORKSPACE-DESCRIPTION-SENTINEL-232",
            @"C:\Sensitive\Workspace\workspace.db",
            "EXCEPTION-DETAIL-SENTINEL-232"
        ];

        string exceptionMessage =
            string.Join("|", sensitiveMarkers);

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                sensitiveMarkers[0],
                sensitiveMarkers[1]);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        activeWorkspaceRegistry
            .Setup(x => x.Remove(workspaceId))
            .Throws(
                new InvalidOperationException(exceptionMessage));

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var workspaceView =
            new Mock<IWorkspacePresentationView>();

        var closeWorkspaceSecuritySession =
            new Mock<IApplicationSecuritySession>();

        WorkspacePresentation presentation =
            CreateWorkspacePresentationForCloseTesting(
                workspaceId,
                workspace.Name,
                workspace.Description,
                workspaceView,
                workspaceRepository,
                activeWorkspaceRegistry,
                closeWorkspaceSecuritySession);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        workspacePresentationManager
            .Setup(x => x.GetOrCreate(
                workspaceId,
                WorkspaceType.Persistent,
                workspace.Name,
                workspace.Description,
                0L))
            .Returns(presentation);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedWorkspaceId)
            .Returns(workspaceId);

        var logger =
            new RecordingLogger<MainFormPresenter>();

        _ = CreatePresenter(
            view,
            new Mock<IDocumentSearchStore>(),
            workspacePresentationManager: workspacePresentationManager,
            workspaceRepository: workspaceRepository,
            activeWorkspaceRegistry: activeWorkspaceRegistry,
            applicationSecuritySession: closeWorkspaceSecuritySession,
            logger: logger);

        // Open the workspace so the presenter subscribes to its close event.
        view.Raise(
            x => x.WorkspaceOpenRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Raise the actual WorkspacePresentation close event.
        workspaceView.Raise(
            x => x.CloseWorkspaceRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        activeWorkspaceRegistry.Verify(
            x => x.Remove(workspaceId),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                UiMessages.UnableToCloseWorkspace),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToCloseWorkspace,
                UiMessages.CloseWorkspace),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                It.Is<string>(
                    message => sensitiveMarkers.Any(
                        marker => message.Contains(
                            marker,
                            StringComparison.Ordinal))),
                It.IsAny<string>()),
            Times.Never);

        RecordedLogEntry entry =
            Assert.Single(
                logger.Entries,
                item => item.Level == LogLevel.Error);

        Assert.Contains(
            LogMessages.WorkspaceCloseUnexpectedFailure,
            entry.Message);

        Assert.Contains(
            $"OperationCode={DiagnosticOperationCodes.WorkspaceCloseFailure}",
            entry.Message);

        Assert.Contains(
            $"FailureType={nameof(InvalidOperationException)}",
            entry.Message);

        Assert.DoesNotContain(
            workspaceId.ToString(),
            entry.Message);

        Assert.Null(entry.Exception);

        foreach (string marker in sensitiveMarkers)
        {
            Assert.DoesNotContain(marker, entry.Message);

            foreach (object? value in entry.Properties.Values)
            {
                Assert.DoesNotContain(
                    marker,
                    value?.ToString() ?? string.Empty);
            }
        }

        foreach (object? value in entry.Properties.Values)
        {
            Assert.DoesNotContain(
                workspaceId.ToString(),
                value?.ToString() ?? string.Empty);
        }

        presentation.Dispose();
    }

    /// <summary>
    /// Verifies that a workspace revision conflict can trigger an explicit
    /// refresh that reloads persisted state without retrying the failed mutation.
    /// </summary>
    [Fact]
    public async Task WorkspaceConcurrencyConflict_WhenRefreshConfirmed_ReloadsPersistedWorkspaceWithoutRetryingMutation()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();

        Workspace staleWorkspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace",
                "Original description")
            .WithPersistedRevision(4L);

        Workspace persistedWorkspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace",
                "Latest persisted description")
            .WithPersistedRevision(5L);

        Workspace? activeWorkspace =
            staleWorkspace;

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(registry => registry.Get(workspaceId))
            .Returns(() => activeWorkspace);

        activeWorkspaceRegistry
            .Setup(registry => registry.Remove(workspaceId))
            .Callback(() => activeWorkspace = null)
            .Returns(true);

        activeWorkspaceRegistry
            .Setup(registry => registry.Add(It.IsAny<Workspace>()))
            .Callback<Workspace>(workspace => activeWorkspace = workspace);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.Is<Workspace>(candidate =>
                    candidate.Revision == 4L &&
                    candidate.Description == "Attempted description"),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new WorkspaceConcurrencyConflictException(
                    workspaceId,
                    4L,
                    5L));

        workspaceRepository
            .Setup(repository => repository.GetByIdAsync(
                workspaceId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(persistedWorkspace);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    0));

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        dialogService
            .Setup(dialog => dialog.ShowWorkspaceDetails(
                "Workspace",
                "Original description",
                UiMessages.UpdateWorkspaceDetailsTitle,
                0))
            .Returns(
                new WorkspaceDetailsDialogResult(
                    "Workspace",
                    "Attempted description"));

        var staleWorkspaceView =
            new Mock<IWorkspacePresentationView>();

        using WorkspacePresentation stalePresentation =
            CreateWorkspacePresentationForCloseTesting(
                workspaceId,
                staleWorkspace.Name,
                staleWorkspace.Description,
                staleWorkspaceView,
                workspaceRepository,
                activeWorkspaceRegistry,
                securitySession,
                dialogService);

        var refreshedWorkspaceView =
            new Mock<IWorkspacePresentationView>();

        using WorkspacePresentation refreshedPresentation =
            CreateWorkspacePresentationForCloseTesting(
                workspaceId,
                persistedWorkspace.Name,
                persistedWorkspace.Description,
                refreshedWorkspaceView,
                workspaceRepository,
                activeWorkspaceRegistry,
                securitySession);

        var refreshedPresentationCreated =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        MainFormPresenter? presenter = null;

        workspacePresentationManager
            .Setup(manager => manager.Close(workspaceId))
            .Callback(() =>
            {
                // The presenter must detach all callbacks before disposing
                // the stale presentation.
                AssertWorkspacePresentationUnsubscribed(
                    stalePresentation,
                    presenter!);

                stalePresentation.Dispose();
            })
            .Returns(true);

        workspacePresentationManager
            .Setup(manager => manager.GetOrCreate(
                workspaceId,
                WorkspaceType.Persistent,
                "Workspace",
                "Latest persisted description",
                0))
            .Returns(() =>
            {
                refreshedPresentationCreated.TrySetResult(true);

                return refreshedPresentation;
            });

        var mainView =
            new Mock<IMainFormView>();

        mainView
            .Setup(view => view.ConfirmWorkspaceRefresh(
                "Workspace",
                0))
            .Returns(true);

        using (presenter = CreatePresenter(
            mainView,
            new Mock<IDocumentSearchStore>(),
            workspacePresentationManager: workspacePresentationManager,
            workspaceRepository: workspaceRepository,
            activeWorkspaceRegistry: activeWorkspaceRegistry,
            applicationSecuritySession: securitySession))
        {
            SubscribeWorkspacePresentationForTest(
                presenter,
                stalePresentation);

            // Act: update the stale workspace description.
            // Persistence rejects the mutation and raises the conflict event.
            staleWorkspaceView.Raise(
                view => view.UpdateWorkspaceDetailsRequested += null,
                EventArgs.Empty);

            await refreshedPresentationCreated.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

            await WaitForBackgroundOperationAsync();

            // Assert: the failed mutation was attempted exactly once.
            workspaceRepository.Verify(
                repository => repository.UpdateWithRevisionAsync(
                    It.Is<Workspace>(candidate =>
                        candidate.Revision == 4L &&
                        candidate.Description == "Attempted description"),
                    It.IsAny<CancellationToken>()),
                Times.Once);

            // The latest persisted aggregate was loaded after closing the stale one.
            workspaceRepository.Verify(
                repository => repository.GetByIdAsync(
                    workspaceId,
                    It.IsAny<CancellationToken>()),
                Times.Once);

            Assert.NotNull(activeWorkspace);

            Assert.Equal(
                5L,
                activeWorkspace.Revision);

            Assert.Equal(
                "Latest persisted description",
                activeWorkspace.Description);

            mainView.Verify(
                view => view.ConfirmWorkspaceRefresh(
                    "Workspace",
                    0),
                Times.Once);

            workspacePresentationManager.Verify(
                manager => manager.Close(workspaceId),
                Times.Once);

            workspacePresentationManager.Verify(
                manager => manager.GetOrCreate(
                    workspaceId,
                    WorkspaceType.Persistent,
                    "Workspace",
                    "Latest persisted description",
                    0),
                Times.Once);

            Assert.True(stalePresentation.IsDisposed);

            AssertWorkspacePresentationUnsubscribed(
                stalePresentation,
                presenter);

            AssertWorkspacePresentationSubscribed(
                refreshedPresentation,
                presenter);
        }
    }

    /// <summary>
    /// Verifies that a stale workspace deletion can be explicitly refreshed
    /// without retrying the rejected deletion.
    /// </summary>
    [Fact]
    public async Task WorkspaceDeleteConcurrencyConflict_WhenRefreshConfirmed_ReloadsPersistedWorkspaceWithoutRetryingDelete()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();

        Workspace staleWorkspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace",
                "Original description")
            .WithPersistedRevision(4L);

        Workspace persistedWorkspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace",
                "Latest persisted description")
            .WithPersistedRevision(5L);

        Workspace? activeWorkspace =
            staleWorkspace;

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(registry => registry.Get(workspaceId))
            .Returns(() => activeWorkspace);

        activeWorkspaceRegistry
            .Setup(registry => registry.Remove(workspaceId))
            .Callback(() => activeWorkspace = null)
            .Returns(true);

        activeWorkspaceRegistry
            .Setup(registry => registry.Add(It.IsAny<Workspace>()))
            .Callback<Workspace>(workspace => activeWorkspace = workspace);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(repository => repository.DeleteAsync(
                workspaceId,
                4L,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new WorkspaceConcurrencyConflictException(
                    workspaceId,
                    4L,
                    5L));

        workspaceRepository
            .Setup(repository => repository.GetByIdAsync(
                workspaceId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(persistedWorkspace);

        workspaceRepository
            .Setup(repository => repository.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([persistedWorkspace]);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    0));

        var staleWorkspaceView =
            new Mock<IWorkspacePresentationView>();

        using WorkspacePresentation stalePresentation =
            CreateWorkspacePresentationForCloseTesting(
                workspaceId,
                staleWorkspace.Name,
                staleWorkspace.Description,
                staleWorkspaceView,
                workspaceRepository,
                activeWorkspaceRegistry,
                securitySession);

        var refreshedWorkspaceView =
            new Mock<IWorkspacePresentationView>();

        using WorkspacePresentation refreshedPresentation =
            CreateWorkspacePresentationForCloseTesting(
                workspaceId,
                persistedWorkspace.Name,
                persistedWorkspace.Description,
                refreshedWorkspaceView,
                workspaceRepository,
                activeWorkspaceRegistry,
                securitySession);

        var refreshedPresentationCreated =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        MainFormPresenter? presenterForCloseAssertion = null;

        workspacePresentationManager
            .Setup(manager => manager.Close(workspaceId))
            .Callback(() =>
            {
                // Detach presenter callbacks before disposing the stale presentation.
                AssertWorkspacePresentationUnsubscribed(
                    stalePresentation,
                    presenterForCloseAssertion!);

                stalePresentation.Dispose();
            })
            .Returns(true);

        workspacePresentationManager
            .Setup(manager => manager.GetOrCreate(
                workspaceId,
                WorkspaceType.Persistent,
                "Workspace",
                "Latest persisted description",
                0))
            .Returns(() =>
            {
                refreshedPresentationCreated.TrySetResult(true);

                return refreshedPresentation;
            });

        var mainView =
            new Mock<IMainFormView>();

        mainView
            .Setup(view => view.ConfirmWorkspaceRemoval(
                "Workspace",
                0))
            .Returns(true);

        mainView
            .Setup(view => view.ConfirmWorkspaceRefresh(
                "Workspace",
                0))
            .Returns(true);

        MainFormPresenter presenter =
            CreatePresenter(
                mainView,
                new Mock<IDocumentSearchStore>(),
                workspacePresentationManager: workspacePresentationManager,
                workspaceRepository: workspaceRepository,
                activeWorkspaceRegistry: activeWorkspaceRegistry,
                applicationSecuritySession: securitySession);

        presenterForCloseAssertion = presenter;

        using (presenter)
        {
            SubscribeWorkspacePresentationForTest(
                presenter,
                stalePresentation);

            // Act: request deletion through the real workspace presentation event.
            // The repository rejects the stale revision; the user confirms refresh.
            staleWorkspaceView.Raise(
                view => view.DeleteWorkspaceRequested += null,
                EventArgs.Empty);

            await refreshedPresentationCreated.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

            await WaitForBackgroundOperationAsync();

            // Assert: deletion was attempted once using the stale expected revision.
            workspaceRepository.Verify(
                repository => repository.DeleteAsync(
                    workspaceId,
                    4L,
                    It.IsAny<CancellationToken>()),
                Times.Once);

            // The authoritative aggregate was fetched after removing the stale
            // process-local active workspace.
            workspaceRepository.Verify(
                repository => repository.GetByIdAsync(
                    workspaceId,
                    It.IsAny<CancellationToken>()),
                Times.Once);

            activeWorkspaceRegistry.Verify(
                registry => registry.Remove(workspaceId),
                Times.Once);

            activeWorkspaceRegistry.Verify(
                registry => registry.Add(It.Is<Workspace>(
                    workspace =>
                        workspace.Id == workspaceId &&
                        workspace.Revision == 5L &&
                        workspace.Description ==
                            "Latest persisted description")),
                Times.Once);

            Workspace restoredWorkspace =
                Assert.IsType<Workspace>(activeWorkspace);

            Assert.Equal(5L, restoredWorkspace.Revision);
            Assert.Equal(
                "Latest persisted description",
                restoredWorkspace.Description);

            // The user confirmed both the original deletion and the separate refresh.
            mainView.Verify(
                view => view.ConfirmWorkspaceRemoval("Workspace", 0),
                Times.Once);

            mainView.Verify(
                view => view.ConfirmWorkspaceRefresh("Workspace", 0),
                Times.Once);

            // The stale presentation was detached before close and replaced.
            workspacePresentationManager.Verify(
                manager => manager.Close(workspaceId),
                Times.Once);

            workspacePresentationManager.Verify(
                manager => manager.GetOrCreate(
                    workspaceId,
                    WorkspaceType.Persistent,
                    "Workspace",
                    "Latest persisted description",
                    0),
                Times.Once);

            Assert.True(stalePresentation.IsDisposed);

            AssertWorkspacePresentationUnsubscribed(
                stalePresentation,
                presenter);

            AssertWorkspacePresentationSubscribed(
                refreshedPresentation,
                presenter);
        }
    }

    /// <summary>
    /// Lists the workspace presentation events whose presenter subscriptions are checked by lifecycle tests.
    /// </summary>
    private static readonly string[] WorkspacePresentationEventNames =
    [
        "DocumentRemoved",
        "WorkspaceDetailsUpdated",
        "WorkspaceConcurrencyConflict",
        "WorkspaceDeleteRequested",
        "WorkspaceDocumentsUpdated",
        "WorkspaceCloseRequested"
    ];

    /// <summary>
    /// Invokes the presenter's non-public workspace subscription routine for a test presentation.
    /// </summary>
    /// <param name="presenter">The presenter whose event handlers are subscribed.</param>
    /// <param name="presentation">The workspace presentation supplied to the subscription routine.</param>
    private static void SubscribeWorkspacePresentationForTest(
        MainFormPresenter presenter,
        WorkspacePresentation presentation)
    {
        MethodInfo subscribeMethod =
            typeof(MainFormPresenter).GetMethod(
                "SubscribeWorkspacePresentation",
                BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(
                "SubscribeWorkspacePresentation method was not found.");

        subscribeMethod.Invoke(
            presenter,
            [presentation]);
    }

    /// <summary>
    /// Determines whether the presenter is registered in the specified workspace event's invocation list.
    /// </summary>
    /// <param name="presentation">The presentation whose event backing field is inspected.</param>
    /// <param name="presenter">The presenter instance being searched for among the event handlers.</param>
    /// <param name="eventName">The name of the non-public event backing field to inspect.</param>
    /// <returns><see langword="true"/> when the presenter owns a handler for the event; otherwise, <see langword="false"/>.</returns>
    private static bool HasWorkspacePresentationSubscription(
        WorkspacePresentation presentation,
        MainFormPresenter presenter,
        string eventName)
    {
        FieldInfo eventField =
            typeof(WorkspacePresentation).GetField(
                eventName,
                BindingFlags.Instance | BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(
                $"Workspace event backing field '{eventName}' was not found.");

        Delegate? handlers =
            eventField.GetValue(presentation) as Delegate;

        return handlers?
            .GetInvocationList()
            .Any(handler =>
                ReferenceEquals(
                    handler.Target,
                    presenter)) == true;
    }

    /// <summary>
    /// Asserts that the presenter is subscribed to every workspace event listed for lifecycle verification.
    /// </summary>
    /// <param name="presentation">The workspace presentation whose event subscriptions are checked.</param>
    /// <param name="presenter">The presenter expected to own each event handler.</param>
    private static void AssertWorkspacePresentationSubscribed(
        WorkspacePresentation presentation,
        MainFormPresenter presenter)
    {
        foreach (string eventName in WorkspacePresentationEventNames)
        {
            Assert.True(
                HasWorkspacePresentationSubscription(
                    presentation,
                    presenter,
                    eventName),
                $"Presenter was not subscribed to {eventName}.");
        }
    }

    /// <summary>
    /// Asserts that the presenter has no remaining subscription to any workspace event listed for lifecycle verification.
    /// </summary>
    /// <param name="presentation">The workspace presentation whose event subscriptions are checked.</param>
    /// <param name="presenter">The presenter expected to have detached all event handlers.</param>
    private static void AssertWorkspacePresentationUnsubscribed(
        WorkspacePresentation presentation,
        MainFormPresenter presenter)
    {
        foreach (string eventName in WorkspacePresentationEventNames)
        {
            Assert.False(
                HasWorkspacePresentationSubscription(
                    presentation,
                    presenter,
                    eventName),
                $"Presenter remained subscribed to {eventName}.");
        }
    }

    /// <summary>
    /// Creates a persistent workspace presentation with mocked collaborators for close and lifecycle tests.
    /// </summary>
    /// <param name="workspaceId">The identifier assigned to the presentation.</param>
    /// <param name="workspaceName">The optional workspace name displayed by the presentation.</param>
    /// <param name="description">The optional workspace description displayed by the presentation.</param>
    /// <param name="view">The mocked view receiving presentation updates.</param>
    /// <param name="workspaceRepository">The mocked repository used by workspace command handlers.</param>
    /// <param name="activeWorkspaceRegistry">The mocked registry used by workspace command handlers.</param>
    /// <param name="workspaceSecuritySession">The security session supplied to the presentation.</param>
    /// <param name="dialogService">The optional dialog service; a mock is created when omitted.</param>
    /// <returns>A persistent workspace presentation configured with the supplied test collaborators.</returns>
    private static WorkspacePresentation CreateWorkspacePresentationForCloseTesting(
        Guid workspaceId,
        string? workspaceName,
        string? description,
        Mock<IWorkspacePresentationView> view,
        Mock<IWorkspaceRepository> workspaceRepository,
        Mock<IActiveWorkspaceRegistry> activeWorkspaceRegistry,
        Mock<IApplicationSecuritySession> workspaceSecuritySession,
        Mock<IWorkspaceDialogService>? dialogService = null)
    {
        dialogService ??=
            new Mock<IWorkspaceDialogService>();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var listDocumentsHandler =
            new ListDocumentsHandler(
                documentRepository.Object,
                NullLogger<ListDocumentsHandler>.Instance);

        var addDocumentToWorkspaceHandler =
            new AddDocumentToWorkspaceHandler(
                documentRepository.Object,
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<AddDocumentToWorkspaceHandler>.Instance);

        var removeDocumentFromWorkspaceHandler =
            new RemoveDocumentFromWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<RemoveDocumentFromWorkspaceHandler>.Instance);

        var renameWorkspaceHandler =
            new RenameWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<RenameWorkspaceHandler>.Instance);

        var saveTemporaryWorkspaceHandler =
            new SaveTemporaryWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<SaveTemporaryWorkspaceHandler>.Instance);

        var updateWorkspaceDescriptionHandler =
            new UpdateWorkspaceDescriptionHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<UpdateWorkspaceDescriptionHandler>.Instance);

        var updateWorkspaceLastActiveDocumentHandler =
            new UpdateWorkspaceLastActiveDocumentHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<UpdateWorkspaceLastActiveDocumentHandler>.Instance);

        workspaceSecuritySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    0));

        return new WorkspacePresentation(
            workspaceId,
            WorkspaceType.Persistent,
            workspaceName,
            description,
            documentPresentationFactory.Object,
            listDocumentsHandler,
            addDocumentToWorkspaceHandler,
            removeDocumentFromWorkspaceHandler,
            renameWorkspaceHandler,
            saveTemporaryWorkspaceHandler,
            updateWorkspaceDescriptionHandler,
            updateWorkspaceLastActiveDocumentHandler,
            dialogService.Object,
            view.Object,
            NullLogger<WorkspacePresentation>.Instance,
            workspaceSecuritySession.Object,
            0L);
    }

    /// <summary>
    /// Verifies that a document-removal handler failure is logged without sensitive details and shown as a generic error.
    /// </summary>
    [Fact]
    public async Task RemoveDocumentRequested_WhenHandlerThrows_LogsSafeDiagnosticAndShowsGenericError()
    {
        Guid documentId = Guid.NewGuid();

        string[] sensitiveMarkers =
        [
            "DOCUMENT-CONTENT-SENTINEL-232",
            "ENCRYPTION-KEY-SENTINEL-232",
            @"C:\Sensitive\Vault\RemoveReport-232.pdf",
            "EXCEPTION-DETAIL-SENTINEL-232"
        ];

        string errorMessage =
            string.Join("|", sensitiveMarkers);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(errorMessage));

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns(documentId);

        view
            .SetupGet(x => x.SelectedDocumentFileName)
            .Returns("RemoveReport-232.pdf");

        view
            .Setup(x => x.ConfirmRemoval(
                It.IsAny<string>()))
            .Returns(true);

        var logger =
            new RecordingLogger<MainFormPresenter>();

        _ = CreatePresenter(
            view,
            new Mock<IDocumentSearchStore>(),
            repository: repository,
            logger: logger);

        view.Raise(
            x => x.RemoveDocumentRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        repository.Verify(
            x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.ConfirmRemoval("RemoveReport-232.pdf"),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                UiMessages.UnableToRemoveDocumentStatus),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToRemoveDocument,
                UiMessages.DeskVaultTitle),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                It.Is<string>(
                    message => sensitiveMarkers.Any(
                        marker => message.Contains(
                            marker,
                            StringComparison.Ordinal))),
                It.IsAny<string>()),
            Times.Never);

        view.Verify(
            x => x.SetImportEnabled(true),
            Times.Once);

        RecordedLogEntry entry =
            Assert.Single(
                logger.Entries,
                item => item.Level == LogLevel.Error);

        Assert.Contains(
            LogMessages.DocumentRemovalFailed,
            entry.Message);

        Assert.Contains(
            $"OperationCode={DiagnosticOperationCodes.DocumentRemovalUnexpectedFailure}",
            entry.Message);

        string failureType =
            Assert.IsType<string>(
                entry.Properties["FailureType"]);

        Assert.False(
            string.IsNullOrWhiteSpace(failureType));

        Assert.Contains(
            $"FailureType={failureType}",
            entry.Message);

        Assert.DoesNotContain(
            documentId.ToString(),
            entry.Message);

        Assert.Null(entry.Exception);

        foreach (string marker in sensitiveMarkers)
        {
            Assert.DoesNotContain(marker, entry.Message);

            foreach (object? value in entry.Properties.Values)
            {
                Assert.DoesNotContain(
                    marker,
                    value?.ToString() ?? string.Empty);
            }
        }

        foreach (object? value in entry.Properties.Values)
        {
            Assert.DoesNotContain(
                documentId.ToString(),
                value?.ToString() ?? string.Empty);
        }
    }

    /// <summary>
    /// Verifies that locking the session during removal confirmation prevents the removal handler from being invoked.
    /// </summary>
    [Fact]
    public async Task RemoveDocumentRequested_WhenSessionLocksDuringConfirmation_DoesNotInvokeRemovalHandler()
    {
        Guid documentId = Guid.NewGuid();

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    "Removal handler must not run after session lock."));

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedDocumentId)
            .Returns(documentId);

        view
            .SetupGet(x => x.SelectedDocumentFileName)
            .Returns("security-policy.md");

        view
            .Setup(x => x.ConfirmRemoval("security-policy.md"))
            .Callback(() =>
            {
                currentSnapshot =
                    new ApplicationSecuritySessionSnapshot(
                        ApplicationSecuritySessionState.Locked,
                        1);

                securitySession.Raise(
                    x => x.StateChanged += null,
                    currentSnapshot);
            })
            .Returns(true);

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository: repository,
                applicationSecuritySession: securitySession);

        view.Raise(
            x => x.RemoveDocumentRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        view.Verify(
            x => x.ConfirmRemoval("security-policy.md"),
            Times.Once);

        repository.Verify(
            x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Never);

        view.Verify(
            x => x.ShowLockedState(),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToRemoveDocument,
                UiMessages.DeskVaultTitle),
            Times.Never);
    }

    /// <summary>
    /// Verifies that workspace-deletion failures are logged safely and reported through a generic error.
    /// </summary>
    [Fact]
    public async Task DeleteWorkspaceRequested_WhenDeletionThrows_LogsSafeDiagnosticAndShowsGenericError()
    {
        Guid workspaceId = Guid.NewGuid();

        string[] sensitiveMarkers =
        [
            "WORKSPACE-NAME-SENTINEL-232",
            "WORKSPACE-DESCRIPTION-SENTINEL-232",
            @"C:\Sensitive\Workspace\workspace.db",
            "EXCEPTION-DETAIL-SENTINEL-232"
        ];

        string exceptionMessage =
            string.Join("|", sensitiveMarkers);

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                sensitiveMarkers[0],
                sensitiveMarkers[1]);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(x => x.DeleteAsync(
                workspaceId,
                workspace.Revision,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(exceptionMessage));

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedWorkspaceId)
            .Returns(workspaceId);

        view
            .SetupGet(x => x.SelectedWorkspaceName)
            .Returns(sensitiveMarkers[0]);

        view
            .Setup(x => x.ConfirmWorkspaceRemoval(
                sensitiveMarkers[0]))
            .Returns(true);

        var logger =
            new RecordingLogger<MainFormPresenter>();

        _ = CreatePresenter(
            view,
            new Mock<IDocumentSearchStore>(),
            workspaceRepository: workspaceRepository,
            activeWorkspaceRegistry: activeWorkspaceRegistry,
            logger: logger);

        view.Raise(
            x => x.DeleteWorkspaceRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        workspaceRepository.Verify(
            x => x.DeleteAsync(
                workspaceId,
                workspace.Revision,
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                UiMessages.UnableToRemoveWorkspace),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToRemoveWorkspace,
                UiMessages.DeleteWorkspace),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                It.Is<string>(
                    message => sensitiveMarkers.Any(
                        marker => message.Contains(
                            marker,
                            StringComparison.Ordinal))),
                It.IsAny<string>()),
            Times.Never);

        RecordedLogEntry entry =
            Assert.Single(
                logger.Entries,
                item => item.Level == LogLevel.Error);

        Assert.Contains(
            LogMessages.WorkspaceRemovalUnexpectedFailure,
            entry.Message);

        Assert.Contains(
            $"OperationCode={DiagnosticOperationCodes.WorkspaceRemovalFailure}",
            entry.Message);

        Assert.Contains(
            $"FailureType={nameof(InvalidOperationException)}",
            entry.Message);

        Assert.DoesNotContain(
            workspaceId.ToString(),
            entry.Message);

        Assert.Null(entry.Exception);

        foreach (string marker in sensitiveMarkers)
        {
            Assert.DoesNotContain(marker, entry.Message);

            foreach (object? value in entry.Properties.Values)
            {
                Assert.DoesNotContain(
                    marker,
                    value?.ToString() ?? string.Empty);
            }
        }

        foreach (object? value in entry.Properties.Values)
        {
            Assert.DoesNotContain(
                workspaceId.ToString(),
                value?.ToString() ?? string.Empty);
        }
    }

    /// <summary>
    /// Verifies that a session lock during workspace-deletion confirmation prevents the revision-checked delete operation.
    /// </summary>
    [Fact]
    public async Task DeleteWorkspaceRequested_WhenSessionLocksDuringConfirmation_DoesNotDeleteWorkspace()
    {
        Guid workspaceId = Guid.NewGuid();

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace");

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(x => x.DeleteAsync(
                workspaceId,
                workspace.Revision,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedWorkspaceId)
            .Returns(workspaceId);

        view
            .SetupGet(x => x.SelectedWorkspaceName)
            .Returns("Workspace");

        view
            .Setup(x => x.ConfirmWorkspaceRemoval("Workspace"))
            .Callback(() =>
            {
                currentSnapshot =
                    new ApplicationSecuritySessionSnapshot(
                        ApplicationSecuritySessionState.Locked,
                        1);

                securitySession.Raise(
                    x => x.StateChanged += null,
                    currentSnapshot);
            })
            .Returns(true);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                workspacePresentationManager: workspacePresentationManager,
                workspaceRepository: workspaceRepository,
                activeWorkspaceRegistry: activeWorkspaceRegistry,
                applicationSecuritySession: securitySession);

        view.Raise(
            x => x.DeleteWorkspaceRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        view.Verify(
            x => x.ConfirmWorkspaceRemoval("Workspace"),
            Times.Once);

        workspaceRepository.Verify(
            x => x.DeleteAsync(
                workspaceId,
                workspace.Revision,
                It.IsAny<CancellationToken>()),
            Times.Never);

        workspacePresentationManager.Verify(
            x => x.Close(workspaceId),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a workspace presentation is not created when the session locks while the persisted workspace is being loaded.
    /// </summary>
    [Fact]
    public async Task WorkspaceOpenRequested_WhenSessionLocksDuringWorkspaceLookup_DoesNotCreatePresentation()
    {
        Guid workspaceId = Guid.NewGuid();

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Confidential Workspace",
                "Sensitive workspace description");

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var workspaceLookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var workspaceLookupCompletion =
            new TaskCompletionSource<Workspace?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        workspaceRepository
            .Setup(x => x.GetByIdAsync(
                workspaceId,
                It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>(
                (_, _) => workspaceLookupStarted.TrySetResult())
            .Returns(() => workspaceLookupCompletion.Task);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns((Workspace?)null);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedWorkspaceId)
            .Returns(workspaceId);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                workspacePresentationManager: workspacePresentationManager,
                workspaceRepository: workspaceRepository,
                activeWorkspaceRegistry: activeWorkspaceRegistry,
                applicationSecuritySession: securitySession);

        // Arrange: start workspace opening and pause its repository lookup.
        view.Raise(
            x => x.WorkspaceOpenRequested += null,
            EventArgs.Empty);

        await workspaceLookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Act: lock the session before the workspace lookup completes.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        // Complete the lookup with authenticated-era workspace metadata.
        workspaceLookupCompletion.SetResult(workspace);

        await WaitForBackgroundOperationAsync();

        // Assert: the old operation must not create a workspace presentation.
        workspacePresentationManager.Verify(
            x => x.GetOrCreate(
                workspaceId,
                WorkspaceType.Persistent,
                workspace.Name,
                workspace.Description,
                0L),
            Times.Never);

        view.Verify(
            x => x.SetStatus(
                "The workspace was opened."),
            Times.Never);

        view.Verify(
            x => x.ShowWarning(
                It.IsAny<string>(),
                UiMessages.OpenWorkspaceTitle),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                UiMessages.OpenWorkspaceTitle),
            Times.Never);

        view.Verify(
            x => x.ShowLockedState(),
            Times.AtLeastOnce);

        workspacePresentationManager.Verify(
            x => x.CloseAll(),
            Times.AtLeastOnce);
    }

    /// <summary>
    /// Verifies that workspace-opening failures are logged safely and reported through a generic user-facing error.
    /// </summary>
    [Fact]
    public async Task WorkspaceOpenRequested_WhenOpeningThrows_LogsSafeDiagnosticAndShowsGenericError()
    {
        Guid workspaceId = Guid.NewGuid();

        string[] sensitiveMarkers =
        [
            "WORKSPACE-NAME-SENTINEL-232",
            "WORKSPACE-DESCRIPTION-SENTINEL-232",
            @"C:\Sensitive\Workspace\workspace.db",
            "EXCEPTION-DETAIL-SENTINEL-232"
        ];

        string exceptionMessage =
            string.Join("|", sensitiveMarkers);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(x => x.GetByIdAsync(
                workspaceId,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(exceptionMessage));

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns((Workspace?)null);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedWorkspaceId)
            .Returns(workspaceId);

        var logger =
            new RecordingLogger<MainFormPresenter>();

        _ = CreatePresenter(
            view,
            new Mock<IDocumentSearchStore>(),
            workspaceRepository: workspaceRepository,
            activeWorkspaceRegistry: activeWorkspaceRegistry,
            logger: logger);

        view.Raise(
            x => x.WorkspaceOpenRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        workspaceRepository.Verify(
            x => x.GetByIdAsync(
                workspaceId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                UiMessages.UnableToOpenWorkspace),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToOpenWorkspace,
                UiMessages.OpenWorkspaceTitle),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                It.Is<string>(
                    message => sensitiveMarkers.Any(
                        marker => message.Contains(
                            marker,
                            StringComparison.Ordinal))),
                It.IsAny<string>()),
            Times.Never);

        RecordedLogEntry entry =
            Assert.Single(
                logger.Entries,
                item => item.Level == LogLevel.Error);

        Assert.Contains(
            LogMessages.WorkspaceOpenUnexpectedFailure,
            entry.Message);

        Assert.Contains(
            $"OperationCode={DiagnosticOperationCodes.WorkspaceOpenFailure}",
            entry.Message);

        Assert.Contains(
            $"FailureType={nameof(InvalidOperationException)}",
            entry.Message);

        Assert.DoesNotContain(
            workspaceId.ToString(),
            entry.Message);

        Assert.Null(entry.Exception);

        foreach (string marker in sensitiveMarkers)
        {
            Assert.DoesNotContain(marker, entry.Message);

            foreach (object? value in entry.Properties.Values)
            {
                Assert.DoesNotContain(
                    marker,
                    value?.ToString() ?? string.Empty);
            }
        }

        foreach (object? value in entry.Properties.Values)
        {
            Assert.DoesNotContain(
                workspaceId.ToString(),
                value?.ToString() ?? string.Empty);
        }
    }

    /// <summary>
    /// Verifies that the persisted last-active document is restored only after all workspace members have been presented.
    /// </summary>
    [Fact]
    public async Task WorkspaceOpenRequested_RestoresPersistedLastActiveDocumentAfterAllMembersArePresented()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        Document firstDocument =
            Document.Create(
                firstDocumentId,
                "first.md",
                "First document",
                "first-hash",
                "first.dvault");

        Document secondDocument =
            Document.Create(
                secondDocumentId,
                "second.md",
                "Second document",
                "second-hash",
                "second.dvault");

        Document[] documents =
        [
            firstDocument,
        secondDocument
        ];

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(documents);

        documentRepository
            .Setup(x => x.GetByIdAsync(
                firstDocumentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(firstDocument);

        documentRepository
            .Setup(x => x.GetByIdAsync(
                secondDocumentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(secondDocument);

        var documentReader =
            new Mock<IDocumentReader>();

        documentReader
            .Setup(x => x.OpenReadAsync(
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                () => new MemoryStream(
                    Encoding.UTF8.GetBytes("Document content")));

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace");

        workspace.AddDocument(firstDocumentId);
        workspace.AddDocument(secondDocumentId);
        workspace.SetLastActiveDocument(secondDocumentId);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(x => x.GetByIdAsync(
                workspaceId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(workspace);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns((Workspace?)null);

        var securitySession =
            new PresentationSessionRevisionTestSupport.SecuritySessionHarness(
                ApplicationSecuritySessionState.Authenticated,
                0);

        List<(string Action, Guid DocumentId)> presentationEvents = [];

        var workspaceView =
            new Mock<IWorkspacePresentationView>();

        workspaceView
            .Setup(x => x.AddDocumentPresentation(
                It.IsAny<Guid>(),
                It.IsAny<string?>(),
                It.IsAny<Form>()))
            .Callback<Guid, string?, Form>(
                (documentId, _, _) =>
                    presentationEvents.Add(
                        ("Added", documentId)));

        workspaceView
            .Setup(x => x.ActivateDocumentPresentation(
                It.IsAny<Guid>()))
            .Callback<Guid>(
                documentId =>
                    presentationEvents.Add(
                        ("Activated", documentId)))
            .Returns(true);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(firstDocumentId, 0))
            .Returns(
                () => CreateDocumentPresentation(firstDocumentId));

        documentPresentationFactory
            .Setup(x => x.Create(secondDocumentId, 0))
            .Returns(
                () => CreateDocumentPresentation(secondDocumentId));

        using WorkspacePresentation workspacePresentation =
            PresentationSessionRevisionTestSupport.CreateWorkspacePresentation(
                workspaceId,
                securitySession,
                0,
                workspaceView,
                documentPresentationFactory);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        workspacePresentationManager
            .Setup(x => x.GetOrCreate(
                workspaceId,
                WorkspaceType.Persistent,
                workspace.Name,
                workspace.Description,
                0))
            .Returns(workspacePresentation);

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SelectedWorkspaceId)
            .Returns(workspaceId);

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository: documentRepository,
                documentReader: documentReader,
                workspacePresentationManager: workspacePresentationManager,
                workspaceRepository: workspaceRepository,
                activeWorkspaceRegistry: activeWorkspaceRegistry,
                applicationSecuritySession: securitySession.Session);

        // Act
        view.Raise(
            x => x.WorkspaceOpenRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Assert
        Assert.Equal(
            new[]
            {
            firstDocumentId,
            secondDocumentId
            },
            presentationEvents
                .Where(entry => entry.Action == "Added")
                .Select(entry => entry.DocumentId)
                .ToArray());

        Assert.Equal(
            ("Activated", secondDocumentId),
            presentationEvents[^1]);

        int restoredActivationIndex =
            presentationEvents.Count - 1;

        foreach (Guid documentId in new[]
                 {
                 firstDocumentId,
                 secondDocumentId
             })
        {
            int presentedIndex =
                presentationEvents.FindIndex(
                    entry =>
                        entry.Action == "Added" &&
                        entry.DocumentId == documentId);

            Assert.True(presentedIndex >= 0);
            Assert.True(presentedIndex < restoredActivationIndex);
        }

        Assert.Equal(
            secondDocumentId,
            workspacePresentation.ActiveDocumentId);

        WorkspaceDocumentPresentation CreateDocumentPresentation(
            Guid documentId)
        {
            var documentView =
                new Mock<IDocumentView>();

            documentView
                .Setup(x => x.ShowDocumentAsync(
                    It.IsAny<Stream>(),
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            IDocumentView hostedDocumentView =
                PresentationSessionRevisionTestSupport.CreateHostedDocumentView(
                    documentView.Object);

            var getDocumentHandler =
                new GetDocumentHandler(
                    documentRepository.Object,
                    NullLogger<GetDocumentHandler>.Instance);

            var openDocumentHandler =
                new OpenDocumentHandler(
                    documentRepository.Object,
                    documentReader.Object,
                    new DocumentProcessingOptions(),
                    NullLogger<OpenDocumentHandler>.Instance);

            var removeDocumentHandler =
                new RemoveDocumentHandler(
                    documentRepository.Object,
                    new Mock<IWorkspaceRepository>().Object,
                    new Mock<IStorageService>().Object,
                    NoOpDocumentArtifactCoordinator.Instance,
                    NullLogger<RemoveDocumentHandler>.Instance);

            var documentPresenter =
                new DocumentWorkspacePresenter(
                    hostedDocumentView,
                    new Mock<IDocumentViewer>().Object,
                    getDocumentHandler,
                    openDocumentHandler,
                    removeDocumentHandler,
                    NullLogger<DocumentWorkspacePresenter>.Instance,
                    securitySession.Session.Object,
                    0);

            return new WorkspaceDocumentPresentation(
                documentId,
                documentPresenter,
                hostedDocumentView);
        }
    }

    /// <summary>
    /// Verifies that an initialization failure from the document repository produces a safe diagnostic and a generic error.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenDocumentRepositoryThrows_LogsSafeDiagnosticAndShowsGenericError()
    {
        string[] sensitiveMarkers =
        [
            "DOCUMENT-CONTENT-SENTINEL-232",
            "ENCRYPTION-KEY-SENTINEL-232",
            @"C:\Sensitive\Vault\InitializeReport-232.pdf",
            "EXCEPTION-DETAIL-SENTINEL-232"
        ];

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new InvalidOperationException(
                    string.Join("|", sensitiveMarkers)));

        var view =
            new Mock<IMainFormView>();

        var logger =
            new RecordingLogger<MainFormPresenter>();

        MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                repository: repository,
                logger: logger);

        await presenter.InitializeAsync();

        repository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.SetStatus(
                UiMessages.UnableToLoadDocumentsStatus),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToLoadDocuments,
                UiMessages.DeskVaultTitle),
            Times.Once);

        view.Verify(
            x => x.ShowError(
                It.Is<string>(
                    message => sensitiveMarkers.Any(
                        marker => message.Contains(
                            marker,
                            StringComparison.Ordinal))),
                It.IsAny<string>()),
            Times.Never);

        RecordedLogEntry entry =
            Assert.Single(
                logger.Entries,
                item => item.Level == LogLevel.Error);

        Assert.Contains(
            LogMessages.MainWorkspaceInitializationFailed,
            entry.Message);

        Assert.Contains(
            $"OperationCode={DiagnosticOperationCodes.MainWorkspaceInitializationFailure}",
            entry.Message);

        Assert.Contains(
            $"FailureType={nameof(InvalidOperationException)}",
            entry.Message);

        Assert.Null(entry.Exception);

        foreach (string marker in sensitiveMarkers)
        {
            Assert.DoesNotContain(marker, entry.Message);

            foreach (object? value in entry.Properties.Values)
            {
                Assert.DoesNotContain(
                    marker,
                    value?.ToString() ?? string.Empty);
            }
        }
    }

    /// <summary>
    /// Verifies that an exception from a search-cancellation callback does not prevent the locked state from being posted to the UI.
    /// </summary>
    [Fact]
    public async Task LockNotification_WhenSearchCancellationCallbackThrows_StillPostsLockedStateForUiApplication()
    {
        var searchStore =
            new Mock<IDocumentSearchStore>();

        var searchStarted =
            new TaskCompletionSource<CancellationToken>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var searchCompletion =
            new TaskCompletionSource<IReadOnlyList<SearchDocumentsResult>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        CancellationTokenRegistration cancellationRegistration = default;

        searchStore
            .Setup(x => x.SearchAsync(
                It.IsAny<SearchDocumentsQuery>(),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                SearchDocumentsQuery _,
                SearchDocumentsRankingKey? _,
                int _,
                CancellationToken cancellationToken) =>
            {
                cancellationRegistration =
                    cancellationToken.Register(
                        static () => throw new InvalidOperationException(
                            "Search cancellation callback failed."));

                searchStarted.TrySetResult(cancellationToken);

                return searchCompletion.Task;
            });

        var view =
            new Mock<IMainFormView>();

        view
            .SetupGet(x => x.SearchText)
            .Returns("security");

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        var postedActions =
            new List<Action>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                searchStore,
                workspacePresentationManager: workspacePresentationManager,
                applicationSecuritySession: securitySession,
                postToUi: postedActions.Add);

        // Arrange: start a search whose cancellation callback will throw.
        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        CancellationToken searchToken =
            await searchStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Act: lock the authoritative session.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        Exception? notificationException =
            Record.Exception(
                () => securitySession.Raise(
                    x => x.StateChanged += null,
                    currentSnapshot));

        try
        {
            // Revocation must be processed even when search cancellation callbacks fail.
            Assert.Null(notificationException);
            Assert.True(searchToken.IsCancellationRequested);

            Action postedAction =
                Assert.Single(postedActions);

            postedAction();

            view.Verify(
                x => x.ShowLockedState(),
                Times.Once);

            workspacePresentationManager.Verify(
                x => x.CloseAll(),
                Times.Once);

            searchCompletion.SetResult(
                CreateSearchResults(
                    Guid.NewGuid(),
                    Guid.NewGuid()));

            await WaitForBackgroundOperationAsync();

            view.Verify(
                x => x.ShowSearchResults(
                    It.IsAny<IReadOnlyList<SearchResultListItem>>()),
                Times.Never);
        }
        finally
        {
            cancellationRegistration.Dispose();

            searchCompletion.TrySetResult([]);

            presenter.Dispose();
        }
    }

    /// <summary>
    /// Verifies that a workspace-disposal exception does not interrupt the remaining protected UI cleanup.
    /// </summary>
    [Fact]
    public void LockNotification_WhenWorkspaceDisposalThrows_StillCompletesProtectedUiCleanup()
    {
        var view =
            new Mock<IMainFormView>();

        var searchStore =
            new Mock<IDocumentSearchStore>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        int closeAllInvocationCount = 0;

        workspacePresentationManager
            .Setup(x => x.CloseAll())
            .Callback(() =>
            {
                if (Interlocked.Increment(ref closeAllInvocationCount) == 1)
                {
                    throw new InvalidOperationException(
                        "Workspace presentation disposal failed.");
                }
            });

        var postedActions =
            new List<Action>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                searchStore,
                workspacePresentationManager: workspacePresentationManager,
                applicationSecuritySession: securitySession,
                postToUi: postedActions.Add);

        // Arrange: the authoritative session transitions to Locked.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        Action postedAction =
            Assert.Single(postedActions);

        // Act: apply the lock notification on the UI thread.
        Exception? cleanupException =
            Record.Exception(postedAction);

        // Assert: disposal failure must not escape the lock-cleanup callback.
        Assert.Null(cleanupException);

        view.Verify(
            x => x.ShowLockedState(),
            Times.Once);

        workspacePresentationManager.Verify(
            x => x.CloseAll(),
            Times.Once);

        // Allow presenter teardown to run independently of the simulated lock-cleanup failure.
        workspacePresentationManager
            .Setup(x => x.CloseAll());

        presenter.Dispose();
    }

    /// <summary>
    /// Verifies that a delete request from a superseded workspace session cannot display a confirmation dialog.
    /// </summary>
    [Fact]
    public void WorkspaceDeleteRequested_WhenSenderBelongsToSupersededSession_DoesNotShowConfirmation()
    {
        Guid workspaceId = Guid.NewGuid();

        var session =
            new PresentationSessionRevisionTestSupport.SecuritySessionHarness(
                ApplicationSecuritySessionState.Authenticated,
                revision: 150);

        WorkspacePresentation stalePresentation =
            PresentationSessionRevisionTestSupport.CreateWorkspacePresentation(
                workspaceId,
                session,
                revision: 150);

        var view = new Mock<IMainFormView>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                applicationSecuritySession: session.Session);

        // The old presentation still exists, but a newer authenticated session
        // is already authoritative.
        session.Set(
            ApplicationSecuritySessionState.Authenticated,
            revision: 152);

        MethodInfo handler =
            typeof(MainFormPresenter).GetMethod(
                "OnWorkspaceDeleteRequested",
                BindingFlags.Instance | BindingFlags.NonPublic)!;

        _ = handler.Invoke(
            presenter,
            [
                stalePresentation,
                EventArgs.Empty
            ]);

        view.Verify(
            x => x.ConfirmWorkspaceRemoval(
                It.IsAny<string>(),
                It.IsAny<long>()),
            Times.Never);

        stalePresentation.Dispose();
    }

    /// <summary>
    /// Verifies that a close request from a superseded workspace session cannot start closing the current presentation.
    /// </summary>
    [Fact]
    public void WorkspaceCloseRequested_WhenSenderBelongsToSupersededSession_DoesNotStartClose()
    {
        Guid workspaceId = Guid.NewGuid();

        var session =
            new PresentationSessionRevisionTestSupport.SecuritySessionHarness(
                ApplicationSecuritySessionState.Authenticated,
                revision: 160);

        WorkspacePresentation stalePresentation =
            PresentationSessionRevisionTestSupport.CreateWorkspacePresentation(
                workspaceId,
                session,
                revision: 160);

        var view = new Mock<IMainFormView>();
        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                new Mock<IDocumentSearchStore>(),
                activeWorkspaceRegistry: activeWorkspaceRegistry,
                applicationSecuritySession: session.Session);

        session.Set(
            ApplicationSecuritySessionState.Authenticated,
            revision: 162);

        MethodInfo handler =
            typeof(MainFormPresenter).GetMethod(
                "OnWorkspaceCloseRequested",
                BindingFlags.Instance | BindingFlags.NonPublic)!;

        handler.Invoke(
            presenter,
            [
                stalePresentation,
                EventArgs.Empty
            ]);

        activeWorkspaceRegistry.Verify(
            x => x.Remove(workspaceId),
            Times.Never);

        view.Verify(
            x => x.ShowWarning(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>()),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>()),
            Times.Never);

        stalePresentation.Dispose();
    }

    /// <summary>
    /// Asserts that a search failure is logged with its safe operation metadata and without sensitive diagnostic values.
    /// </summary>
    /// <param name="logger">The recording logger containing the operation's diagnostic entries.</param>
    /// <param name="operationCode">The operation code expected in the recorded failure message.</param>
    /// <param name="sensitiveMarkers">Values that must not appear in the message or structured log properties.</param>
    private static void AssertSafeSearchFailureLog(
        RecordingLogger<MainFormPresenter> logger,
        string operationCode,
        IReadOnlyCollection<string> sensitiveMarkers)
    {
        RecordedLogEntry entry =
            Assert.Single(
                logger.Entries,
                item => item.Level == LogLevel.Error);

        Assert.Contains(
            LogMessages.DocumentSearchFailed,
            entry.Message);

        Assert.Contains(
            $"OperationCode={operationCode}",
            entry.Message);

        Assert.Contains(
            $"FailureType={nameof(InvalidOperationException)}",
            entry.Message);

        Assert.Null(entry.Exception);

        foreach (string marker in sensitiveMarkers)
        {
            Assert.DoesNotContain(marker, entry.Message);

            foreach (object? value in entry.Properties.Values)
            {
                Assert.DoesNotContain(
                    marker,
                    value?.ToString() ?? string.Empty);
            }
        }
    }

    /// <summary>
    /// Creates two search-result samples with distinct document identifiers and processed-content matches.
    /// </summary>
    /// <param name="firstDocumentId">The identifier assigned to the security-policy result.</param>
    /// <param name="secondDocumentId">The identifier assigned to the incident-response result.</param>
    /// <returns>The two search results used by main-form search tests.</returns>
    private static IReadOnlyList<SearchDocumentsResult> CreateSearchResults(
        Guid firstDocumentId,
        Guid secondDocumentId)
    {
        return
        [
            new SearchDocumentsResult(
                firstDocumentId,
                "security-policy.md",
                "Security Policy",
                [
                    new SearchMatch(
                        SearchMatchSource.ProcessedContent,
                        SearchMatchKind.Exact,
                        "Security policy introduction."),

                    new SearchMatch(
                        SearchMatchSource.ProcessedContent,
                        SearchMatchKind.Exact,
                        "Security retention requirements.")
                ],
                2),

            new SearchDocumentsResult(
                secondDocumentId,
                "incident-response.md",
                "Incident Response",
                [
                    new SearchMatch(
                        SearchMatchSource.ProcessedContent,
                        SearchMatchKind.Exact,
                        "Security incident response procedure.")
                ],
                1)
        ];
    }

    /// <summary>
    /// Creates a requested number of synthetic search results for pagination and continuation tests.
    /// </summary>
    /// <param name="count">The number of distinct search results to create.</param>
    /// <returns>The generated results in their display order.</returns>
    private static IReadOnlyList<SearchDocumentsResult>
        CreateSearchResultsForBatching(
            int count)
    {
        return [.. Enumerable
            .Range(1, count)
            .Select(index =>
                CreateResult(
                    $"Search Result {index:D2}"))];
    }

    /// <summary>
    /// Creates one synthetic processed-content search result from a display name.
    /// </summary>
    /// <param name="displayName">The display name used to derive the result's file name and matching content.</param>
    /// <returns>A search result containing one exact processed-content match.</returns>
    private static SearchDocumentsResult CreateResult(
        string displayName)
    {
        return new SearchDocumentsResult(
            Guid.NewGuid(),
            $"{displayName.ToLowerInvariant().Replace(' ', '-')}.md",
            displayName,
            [
                new SearchMatch(
                    SearchMatchSource.ProcessedContent,
                    SearchMatchKind.Exact,
                    $"{displayName} matching content.")
            ],
            1);
    }

    /// <summary>
    /// Creates an import-validator mock that accepts every command with a successful validation result.
    /// </summary>
    /// <returns>The configured import-validator mock.</returns>
    private static Mock<IImportDocumentValidator>
        CreateSuccessfulImportValidator()
    {
        var validator =
            new Mock<IImportDocumentValidator>();

        validator
            .Setup(x => x.Validate(
                It.IsAny<ImportDocumentCommand>()))
            .Returns(
                new ImportDocumentResult(
                    ImportDocumentResultStatus.Success,
                    null,
                    "Validation successful."));

        return validator;
    }

    /// <summary>
    /// Creates a text-extractor resolver backed by a mock that supports TXT, Markdown, and CSV files.
    /// </summary>
    /// <returns>The resolver configured with the mock extractor.</returns>
    private static DocumentTextExtractorResolver
        CreateDocumentTextExtractorResolver()
    {
        var extractor =
            new Mock<IDocumentTextExtractor>();

        extractor
            .Setup(x => x.CanExtract(
                It.IsAny<string>()))
            .Returns(
                (string fileName) =>
                    fileName.EndsWith(
                        ".txt",
                        StringComparison.OrdinalIgnoreCase) ||
                    fileName.EndsWith(
                        ".md",
                        StringComparison.OrdinalIgnoreCase) ||
                    fileName.EndsWith(
                        ".csv",
                        StringComparison.OrdinalIgnoreCase));

        return new DocumentTextExtractorResolver(
            [extractor.Object]);
    }

    /// <summary>
    /// Verifies quiescence cancels and awaits an in-flight search while rejecting new search events.
    /// </summary>
    [Fact]
    public async Task QuiesceAsync_CancelsAndAwaitsInFlightSearchAndBlocksNewSearchEvents()
    {
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        var searchStarted = new TaskCompletionSource<CancellationToken>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var searchCompletion =
            new TaskCompletionSource<IReadOnlyList<SearchDocumentsResult>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        searchStore
            .Setup(x => x.SearchAsync(
                It.IsAny<SearchDocumentsQuery>(),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                SearchDocumentsQuery _,
                SearchDocumentsRankingKey? _,
                int _,
                CancellationToken cancellationToken) =>
            {
                searchStarted.TrySetResult(cancellationToken);
                return searchCompletion.Task;
            });

        view
            .SetupGet(x => x.SearchText)
            .Returns("quiescence");

        workspacePresentationManager
            .Setup(x => x.QuiesceAsync())
            .Returns(Task.CompletedTask);

        workspacePresentationManager
            .Setup(x => x.ResumeAfterQuiescence());

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            workspacePresentationManager: workspacePresentationManager);

        // Arrange: begin a search and hold its persistence-backed query open.
        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        CancellationToken searchToken =
            await searchStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Act: close operation admission and issue another event while the original search is draining.
        Task quiescence = presenter.QuiesceAsync();

        view.Raise(
            x => x.SearchRequested += null,
            EventArgs.Empty);

        // Assert: search cancellation is requested, but workspace quiescence waits for its completion.
        Assert.True(searchToken.IsCancellationRequested);

        searchStore.Verify(
            x => x.SearchAsync(
                It.IsAny<SearchDocumentsQuery>(),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        workspacePresentationManager.Verify(
            x => x.QuiesceAsync(),
            Times.Never);

        searchCompletion.TrySetResult(
            []);

        await quiescence.WaitAsync(
            TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        workspacePresentationManager.Verify(
            x => x.QuiesceAsync(),
            Times.Once);

        presenter.ResumeAfterQuiescence();
    }

    /// <summary>
    /// Verifies quiescence waits for initialization and blocks new vault-facing operations until admission
    /// resumes.
    /// </summary>
    [Fact]
    public async Task QuiesceAsync_WaitsForInFlightInitializationAndBlocksNewOperationsUntilResumed()
    {
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var repository = new Mock<IDocumentRepository>();
        var workspacePresentationManager =
            new Mock<IWorkspacePresentationManager>();

        var firstDocumentQueryStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseFirstDocumentQuery =
            new TaskCompletionSource<IReadOnlyList<Document>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        int documentQueryCount = 0;

        repository
            .Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken _) =>
            {
                int currentQuery = Interlocked.Increment(
                    ref documentQueryCount);

                if (currentQuery == 1)
                {
                    firstDocumentQueryStarted.TrySetResult();
                    return releaseFirstDocumentQuery.Task;
                }

                return Task.FromResult<IReadOnlyList<Document>>(
                    []);
            });

        workspacePresentationManager
            .Setup(x => x.QuiesceAsync())
            .Returns(Task.CompletedTask);

        workspacePresentationManager
            .Setup(x => x.ResumeAfterQuiescence());

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            repository: repository,
            workspacePresentationManager: workspacePresentationManager);

        // Arrange: hold initialization inside the document repository so the barrier must wait for it.
        Task initialization = presenter.InitializeAsync();

        await firstDocumentQueryStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Act: close admission while the first operation is still awaiting persistence.
        Task quiescence = presenter.QuiesceAsync();
        Task repeatedQuiescence = presenter.QuiesceAsync();
        Task rejectedInitialization = presenter.InitializeAsync();

        // Assert: the barrier is stable and new initialization work is rejected while draining.
        Assert.Same(quiescence, repeatedQuiescence);
        Assert.False(quiescence.IsCompleted);
        await rejectedInitialization;

        Assert.Equal(
            1,
            Volatile.Read(ref documentQueryCount));

        workspacePresentationManager.Verify(
            x => x.QuiesceAsync(),
            Times.Never);

        // Release the admitted operation and verify workspace quiescence starts only afterward.
        releaseFirstDocumentQuery.TrySetResult(
            []);

        await initialization.WaitAsync(
            TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await quiescence.WaitAsync(
            TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Each initialization performs one main-list read and one workspace-summary document read.
        Assert.Equal(
            2,
            Volatile.Read(ref documentQueryCount));



        workspacePresentationManager.Verify(
            x => x.QuiesceAsync(),
            Times.Once);

        // Resume child presentations before allowing another main-window operation.
        presenter.ResumeAfterQuiescence();

        workspacePresentationManager.Verify(
            x => x.ResumeAfterQuiescence(),
            Times.Once);

        // Re-run initialization to prove admission is open after resume.
        await presenter.InitializeAsync().WaitAsync(
            TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Each successful initialization reads documents for the main list and again for workspace summaries.
        // The first initialization therefore performs two reads, and the resumed initialization performs two more.
        Assert.Equal(
            4,
            Volatile.Read(ref documentQueryCount));
    }
    /// <summary>
    /// Verifies that backup progress is forwarded, duplicate requests are rejected, and the validated result is presented safely.
    /// </summary>
    [Fact]
    public async Task CreateVaultBackupAsync_WhenOperationIsActive_RejectsDuplicateAndForwardsProgressAndResult()
    {
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var backupService = new Mock<IVaultBackupPackageService>(MockBehavior.Strict);

        var serviceStarted = new TaskCompletionSource<
            (CancellationToken Token, IProgress<VaultBackupProgress> Progress)>(
                TaskCreationOptions.RunContinuationsAsynchronously);
        var completeBackup = new TaskCompletionSource<CreateVaultBackupPackageResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var progressReceived = new TaskCompletionSource<VaultBackupProgress>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        const string destinationDirectory = @"C:\DeskVaultBackups\DeskVault-Backup-Test.dvaultbackup";
        using var cancellationSource = new CancellationTokenSource();

        backupService
            .Setup(service => service.CreatePackageAsync(
                destinationDirectory,
                It.IsAny<CancellationToken>(),
                It.IsAny<IProgress<VaultBackupProgress>>()))
            .Returns((
                string _,
                CancellationToken cancellationToken,
                IProgress<VaultBackupProgress> progress) =>
            {
                serviceStarted.TrySetResult((cancellationToken, progress));
                return completeBackup.Task;
            });

        var progressObserver = new Mock<IProgress<VaultBackupProgress>>();
        progressObserver
            .Setup(observer => observer.Report(It.IsAny<VaultBackupProgress>()))
            .Callback<VaultBackupProgress>(progress =>
                progressReceived.TrySetResult(progress));

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            vaultBackupPackageService: backupService);

        // Arrange: hold the Application operation open after the handler has been invoked.
        Task<CreateVaultBackupPackageResult?> backupTask = presenter.CreateVaultBackupAsync(
            destinationDirectory,
            cancellationToken: cancellationSource.Token,
            progress: progressObserver.Object);

        (CancellationToken serviceToken, IProgress<VaultBackupProgress> serviceProgress) =
            await serviceStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Act: a second submission while the first operation is active must not invoke the service again.
        CreateVaultBackupPackageResult? duplicateResult = await presenter.CreateVaultBackupAsync(
            destinationDirectory,
            cancellationToken: cancellationSource.Token,
            progress: progressObserver.Object);

        serviceProgress.Report(
            new VaultBackupProgress(
                VaultBackupProgressStage.CapturingDocuments,
                canCancel: true));

        VaultBackupProgress reportedProgress = await progressReceived.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Guid backupId = Guid.NewGuid();
        string packageFilePath = Path.Combine(
            destinationDirectory,
            $"{backupId:N}.dvaultbackup");

        CreateVaultBackupPackageResult expectedResult = CreateVaultBackupPackageResult.Completed(
            backupId,
            packageFilePath,
            packageFileLength: 4096);

        string expectedInformationMessage =
            $"{expectedResult.Message}{Environment.NewLine}{expectedResult.PackageFilePath}";
        completeBackup.TrySetResult(expectedResult);

        CreateVaultBackupPackageResult? actualResult = await backupTask.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert: cancellation ownership, progress, duplicate prevention and safe completion are preserved.
        Assert.Null(duplicateResult);
        Assert.Equal(cancellationSource.Token, serviceToken);
        Assert.Equal(VaultBackupProgressStage.CapturingDocuments, reportedProgress.Stage);
        Assert.True(reportedProgress.CanCancel);
        Assert.Equal(expectedResult, actualResult);

        backupService.Verify(
            service => service.CreatePackageAsync(
                destinationDirectory,
                cancellationSource.Token,
                It.IsAny<IProgress<VaultBackupProgress>>()),
            Times.Once);

        view.Verify(
            target => target.UpdateVaultOperationProgress(
                UiMessages.CapturingVaultBackupDocumentsStatus),
            Times.Once);
        view.Verify(
            target => target.ShowInformation(
                expectedInformationMessage,
                UiMessages.VaultBackupTitle,
                0),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a locked application security session cannot start a backup operation.
    /// </summary>
    [Fact]
    public async Task CreateVaultBackupAsync_WhenSecuritySessionIsLocked_DoesNotInvokeApplicationHandler()
    {
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var backupService = new Mock<IVaultBackupPackageService>(MockBehavior.Strict);
        var securitySession = new Mock<IApplicationSecuritySession>();

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1));

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            vaultBackupPackageService: backupService,
            applicationSecuritySession: securitySession);

        // Act: request a backup while the authoritative session is locked.
        CreateVaultBackupPackageResult? result = await presenter.CreateVaultBackupAsync(
            @"C:\DeskVaultBackups\DeskVault-Backup-Test.dvaultbackup",
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert: the operation is not admitted and the Application service is never reached.
        Assert.Null(result);
        backupService.VerifyNoOtherCalls();
        view.Verify(target => target.ShowInformation(
            It.IsAny<string>(),
            It.IsAny<string>(),
            It.IsAny<long>()), Times.Never);
    }

    /// <summary>
    /// Verifies that a completed restore drains ordinary work, disposes stale workspace presentations,
    /// reacquires shared admission, reloads the restored vault and forwards safe progress.
    /// </summary>
    [Fact]
    public async Task RestoreVaultAsync_WhenRestoreCompletes_QuiescesAndReinitializesRestoredVault()
    {
        // Arrange
        const string backupDirectory = @"C:\DeskVaultBackups\published-backup";
        Guid backupId = Guid.NewGuid();
        RestoreVaultResult expectedResult = RestoreVaultResult.Completed(backupId);
        RestoreVaultProgress expectedProgress = new(
            RestoreVaultProgressStage.VerifyingRestoredVault,
            canCancel: false);

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var workspaceManager = new Mock<IWorkspacePresentationManager>();
        workspaceManager
            .Setup(manager => manager.QuiesceAsync())
            .Returns(Task.CompletedTask);

        var restoreService = new Mock<IVaultRestoreService>(MockBehavior.Strict);
        restoreService
            .Setup(service => service.RestoreAsync(
                backupDirectory,
                It.IsAny<CancellationToken>(),
                It.IsAny<IProgress<RestoreVaultProgress>>()))
            .Returns((
                string _,
                CancellationToken _,
                IProgress<RestoreVaultProgress> serviceProgress) =>
            {
                serviceProgress.Report(expectedProgress);
                return Task.FromResult(expectedResult);
            });

        var progressReceived = new TaskCompletionSource<RestoreVaultProgress>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var progressObserver = new Mock<IProgress<RestoreVaultProgress>>();
        progressObserver
            .Setup(observer => observer.Report(It.IsAny<RestoreVaultProgress>()))
            .Callback<RestoreVaultProgress>(notification =>
                progressReceived.TrySetResult(notification));

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            workspacePresentationManager: workspaceManager,
            vaultRestoreService: restoreService);

        // Act
        RestoreVaultResult? actualResult = await presenter.RestoreVaultAsync(
            backupDirectory,
            cancellationToken: TestContext.Current.CancellationToken,
            progress: progressObserver.Object);

        RestoreVaultProgress actualProgress = await progressReceived.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expectedResult, actualResult);
        Assert.Equal(expectedProgress, actualProgress);
        Assert.False(actualProgress.CanCancel);

        workspaceManager.Verify(
            manager => manager.QuiesceAsync(),
            Times.Once);
        workspaceManager.Verify(
            manager => manager.CloseAll(),
            Times.Once);
        workspaceManager.Verify(
            manager => manager.ResumeAfterQuiescence(),
            Times.Once);

        restoreService.Verify(
            service => service.RestoreAsync(
                backupDirectory,
                TestContext.Current.CancellationToken,
                It.IsAny<IProgress<RestoreVaultProgress>>()),
            Times.Once);

        view.Verify(
            target => target.ShowInformation(
                expectedResult.Message,
                UiMessages.VaultRestoreTitle,
                0),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a recovery-required outcome keeps presenter and workspace admission closed.
    /// </summary>
    [Fact]
    public async Task RestoreVaultAsync_WhenRecoveryIsRequired_KeepsVaultAdmissionClosed()
    {
        // Arrange
        const string backupDirectory = @"C:\DeskVaultBackups\published-backup";
        RestoreVaultResult expectedResult = RestoreVaultResult.RecoveryRequired();

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var workspaceManager = new Mock<IWorkspacePresentationManager>();
        workspaceManager
            .Setup(manager => manager.QuiesceAsync())
            .Returns(Task.CompletedTask);

        var restoreService = new Mock<IVaultRestoreService>(MockBehavior.Strict);
        restoreService
            .Setup(service => service.RestoreAsync(
                backupDirectory,
                It.IsAny<CancellationToken>(),
                It.IsAny<IProgress<RestoreVaultProgress>>()))
            .ReturnsAsync(expectedResult);

        var progressObserver = new Mock<IProgress<RestoreVaultProgress>>();

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            workspacePresentationManager: workspaceManager,
            vaultRestoreService: restoreService);

        // Act
        RestoreVaultResult? actualResult = await presenter.RestoreVaultAsync(
            backupDirectory,
            cancellationToken: TestContext.Current.CancellationToken,
            progress: progressObserver.Object);

        CreateVaultBackupPackageResult? laterBackupAttempt = await presenter.CreateVaultBackupAsync(
            @"C:\DeskVaultBackups\DeskVault-Backup-Test.dvaultbackup",
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expectedResult, actualResult);
        Assert.Null(laterBackupAttempt);

        workspaceManager.Verify(
            manager => manager.QuiesceAsync(),
            Times.Once);
        workspaceManager.Verify(
            manager => manager.CloseAll(),
            Times.Never);
        workspaceManager.Verify(
            manager => manager.ResumeAfterQuiescence(),
            Times.Never);

        view.Verify(
            target => target.ShowVaultAccessUnavailableState(
                UiMessages.VaultRestoreRecoveryRequiredMessage),
            Times.Once);

        view.Verify(
            target => target.SetStatus(
                UiMessages.VaultRestoreRecoveryRequiredMessage),
            Times.Once);

        view.Verify(
            target => target.SetVaultMaintenanceInProgress(true),
            Times.Once);

        view.Verify(
            target => target.SetVaultMaintenanceInProgress(false),
            Times.Never);

        view.Verify(
            target => target.ShowError(
                UiMessages.VaultRestoreRecoveryRequiredMessage,
                UiMessages.VaultRestoreTitle,
                0),
            Times.Once);
    }

    /// <summary>
    /// Verifies that every terminal outcome which guarantees a known authoritative vault state
    /// reacquires process-local admission before presenter admission is reopened.
    /// </summary>
    [Theory]
    [InlineData(RestoreVaultResultStatus.Rejected)]
    [InlineData(RestoreVaultResultStatus.ActiveSessionsRemain)]
    [InlineData(RestoreVaultResultStatus.Cancelled)]
    [InlineData(RestoreVaultResultStatus.Failed)]
    [InlineData(RestoreVaultResultStatus.RolledBack)]
    public async Task RestoreVaultAsync_WhenTerminalOutcomeIsSafe_ResumesPresenterAdmission(
        RestoreVaultResultStatus status)
    {
        // Arrange
        const string backupDirectory = @"C:\DeskVaultBackups\published-backup";
        RestoreVaultResult expectedResult = status switch
        {
            RestoreVaultResultStatus.Rejected => RestoreVaultResult.Rejected(),
            RestoreVaultResultStatus.ActiveSessionsRemain => RestoreVaultResult.ActiveSessionsRemain(),
            RestoreVaultResultStatus.Cancelled => RestoreVaultResult.Cancelled(),
            RestoreVaultResultStatus.Failed => RestoreVaultResult.Failed(),
            RestoreVaultResultStatus.RolledBack => RestoreVaultResult.RolledBack(),
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null)
        };

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var workspaceManager = new Mock<IWorkspacePresentationManager>();
        workspaceManager
            .Setup(manager => manager.QuiesceAsync())
            .Returns(Task.CompletedTask);

        var restoreService = new Mock<IVaultRestoreService>(MockBehavior.Strict);
        restoreService
            .Setup(service => service.RestoreAsync(
                backupDirectory,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedResult);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            workspacePresentationManager: workspaceManager,
            vaultRestoreService: restoreService);

        // Act
        RestoreVaultResult? actualResult = await presenter.RestoreVaultAsync(
            backupDirectory,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expectedResult, actualResult);
        workspaceManager.Verify(
            manager => manager.QuiesceAsync(),
            Times.Once);
        workspaceManager.Verify(
            manager => manager.CloseAll(),
            Times.Never);
        workspaceManager.Verify(
            manager => manager.ResumeAfterQuiescence(),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a locked security session prevents restore admission and handler invocation.
    /// </summary>
    [Fact]
    public async Task RestoreVaultAsync_WhenSecuritySessionIsLocked_DoesNotInvokeRestoreHandler()
    {
        // Arrange
        const string backupDirectory = @"C:\DeskVaultBackups\published-backup";
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var workspaceManager = new Mock<IWorkspacePresentationManager>();
        var securitySession = new Mock<IApplicationSecuritySession>();
        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                7));

        var restoreService = new Mock<IVaultRestoreService>(MockBehavior.Strict);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            workspacePresentationManager: workspaceManager,
            applicationSecuritySession: securitySession,
            vaultRestoreService: restoreService);

        // Act
        RestoreVaultResult? actualResult = await presenter.RestoreVaultAsync(
            backupDirectory,
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(actualResult);
        workspaceManager.Verify(
            manager => manager.QuiesceAsync(),
            Times.Never);
        restoreService.VerifyNoOtherCalls();
    }

    /// <summary>
    /// Verifies that a second restore request is rejected while the first Application operation is active.
    /// </summary>
    [Fact]
    public async Task RestoreVaultAsync_WhenOperationIsActive_RejectsDuplicateSubmission()
    {
        // Arrange
        const string backupDirectory = @"C:\DeskVaultBackups\published-backup";
        var restoreStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var restoreCompletion = new TaskCompletionSource<RestoreVaultResult>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var workspaceManager = new Mock<IWorkspacePresentationManager>();
        workspaceManager
            .Setup(manager => manager.QuiesceAsync())
            .Returns(Task.CompletedTask);

        var restoreService = new Mock<IVaultRestoreService>(MockBehavior.Strict);
        restoreService
            .Setup(service => service.RestoreAsync(
                backupDirectory,
                It.IsAny<CancellationToken>()))
            .Returns((string _, CancellationToken _) =>
            {
                restoreStarted.TrySetResult(true);
                return restoreCompletion.Task;
            });

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            workspacePresentationManager: workspaceManager,
            vaultRestoreService: restoreService);

        // Act
        Task<RestoreVaultResult?> firstRestore = presenter.RestoreVaultAsync(
            backupDirectory,
            cancellationToken: TestContext.Current.CancellationToken);

        await restoreStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        RestoreVaultResult? duplicateResult = await presenter.RestoreVaultAsync(
            backupDirectory,
            cancellationToken: TestContext.Current.CancellationToken);

        restoreCompletion.TrySetResult(RestoreVaultResult.Cancelled());

        RestoreVaultResult? firstResult = await firstRestore.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(duplicateResult);
        Assert.Equal(RestoreVaultResultStatus.Cancelled, firstResult?.Status);
        restoreService.Verify(
            service => service.RestoreAsync(
                backupDirectory,
                TestContext.Current.CancellationToken),
            Times.Once);
        workspaceManager.Verify(
            manager => manager.ResumeAfterQuiescence(),
            Times.Once);
    }

    /// <summary>
    /// Verifies that failed shared-admission reacquisition keeps presenter admission closed.
    /// </summary>
    [Fact]
    public async Task RestoreVaultAsync_WhenSharedAdmissionCannotResume_KeepsPresenterQuiesced()
    {
        // Arrange
        const string backupDirectory = @"C:\DeskVaultBackups\published-backup";
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var workspaceManager = new Mock<IWorkspacePresentationManager>();
        workspaceManager
            .Setup(manager => manager.QuiesceAsync())
            .Returns(Task.CompletedTask);

        var securitySession = new Mock<IApplicationSecuritySession>();
        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        var initialLease = new Mock<IAsyncDisposable>();
        initialLease
            .Setup(lease => lease.DisposeAsync())
            .Returns(ValueTask.CompletedTask);

        int admissionRequests = 0;
        var admissionService = new Mock<IVaultActiveUseAdmissionService>(MockBehavior.Strict);
        admissionService
            .Setup(service => service.AcquireAsync(It.IsAny<CancellationToken>()))
            .Returns((CancellationToken _) =>
            {
                admissionRequests++;
                return admissionRequests == 1
                    ? Task.FromResult<IAsyncDisposable>(initialLease.Object)
                    : Task.FromException<IAsyncDisposable>(new IOException("Test-only admission failure."));
            });

        var startupCoordinator = new DeskVaultStartupCoordinator(
            securitySession.Object,
            _ => Task.CompletedTask,
            _ => Task.CompletedTask,
            admissionService.Object);

        await startupCoordinator.InitializeDatabaseAsync(
            TestContext.Current.CancellationToken);

        var restoreService = new Mock<IVaultRestoreService>(MockBehavior.Strict);
        restoreService
            .Setup(service => service.RestoreAsync(
                backupDirectory,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(RestoreVaultResult.Cancelled());

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            workspacePresentationManager: workspaceManager,
            applicationSecuritySession: securitySession,
            vaultRestoreService: restoreService,
            startupCoordinator: startupCoordinator);

        // Act
        RestoreVaultResult? actualResult = await presenter.RestoreVaultAsync(
            backupDirectory,
            cancellationToken: TestContext.Current.CancellationToken);

        CreateVaultBackupPackageResult? laterBackupAttempt = await presenter.CreateVaultBackupAsync(
            @"C:\DeskVaultBackups\DeskVault-Backup-Test.dvaultbackup",
            cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(RestoreVaultResultStatus.Cancelled, actualResult?.Status);
        Assert.Null(laterBackupAttempt);
        Assert.Equal(2, admissionRequests);
        workspaceManager.Verify(
            manager => manager.ResumeAfterQuiescence(),
            Times.Never);
        view.Verify(
            target => target.ShowError(
                UiMessages.UnableToRestoreVault,
                UiMessages.VaultRestoreTitle,
                0),
            Times.Once);
    }
    /// <summary>
    /// Verifies that each typed rejection reason is presented with its own safe,
    /// actionable message rather than the generic Application rejection text.
    /// </summary>
    [Theory]
    [InlineData(
        RestoreVaultFailureReason.InvalidOrIncompleteBackup,
        UiMessages.InvalidOrIncompleteVaultBackupMessage)]
    [InlineData(
        RestoreVaultFailureReason.UnsupportedRecoveryTarget,
        UiMessages.UnsupportedVaultBackupRecoveryTargetMessage)]
    [InlineData(
        RestoreVaultFailureReason.RecoveryPrerequisiteUnavailable,
        UiMessages.VaultKeyRecoveryPrerequisiteUnavailableMessage)]
    public async Task RestoreVaultAsync_WhenBackupIsRejected_PresentsTheTypedSafeReason(
        RestoreVaultFailureReason failureReason,
        string expectedMessage)
    {
        // Arrange
        const string backupDirectory = @"C:\DeskVaultBackups\published-backup";

        RestoreVaultResult expectedResult =
            RestoreVaultResult.Rejected(failureReason);

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var workspaceManager = new Mock<IWorkspacePresentationManager>();

        workspaceManager
            .Setup(manager => manager.QuiesceAsync())
            .Returns(Task.CompletedTask);

        var restoreService =
            new Mock<IVaultRestoreService>(MockBehavior.Strict);

        restoreService
            .Setup(service => service.RestoreAsync(
                backupDirectory,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(expectedResult);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            workspacePresentationManager: workspaceManager,
            vaultRestoreService: restoreService);

        // Act
        RestoreVaultResult? actualResult =
            await presenter.RestoreVaultAsync(
                backupDirectory,
                cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(expectedResult, actualResult);
        Assert.Equal(failureReason, actualResult?.FailureReason);

        view.Verify(
            target => target.SetStatus(expectedMessage),
            Times.Once);

        view.Verify(
            target => target.ShowWarning(
                expectedMessage,
                UiMessages.VaultRestoreTitle,
                0),
            Times.Once);

        restoreService.Verify(
            service => service.RestoreAsync(
                backupDirectory,
                TestContext.Current.CancellationToken),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a workspace-quiescence failure leaves the MainForm visibly
    /// unavailable and never releases the process's shared active-use lease.
    /// </summary>
    [Fact]
    public async Task RestoreVaultAsync_WhenWorkspaceQuiescenceFails_LeavesVaultUnavailableWithoutSuspendingSharedAdmission()
    {
        // Arrange
        const string backupDirectory = @"C:\DeskVaultBackups\published-backup";

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var workspaceManager = new Mock<IWorkspacePresentationManager>();

        workspaceManager
            .Setup(manager => manager.QuiesceAsync())
            .ThrowsAsync(new IOException("Test-only workspace quiescence failure."));

        var securitySession = new Mock<IApplicationSecuritySession>();
        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        var activeLease = new Mock<IAsyncDisposable>();
        activeLease
            .Setup(lease => lease.DisposeAsync())
            .Returns(ValueTask.CompletedTask);

        var admissionService =
            new Mock<IVaultActiveUseAdmissionService>(MockBehavior.Strict);

        admissionService
            .Setup(service => service.AcquireAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(activeLease.Object);

        var startupCoordinator =
            new DeskVaultStartupCoordinator(
                securitySession.Object,
                _ => Task.CompletedTask,
                _ => Task.CompletedTask,
                admissionService.Object);

        await startupCoordinator.InitializeDatabaseAsync(cancellationToken);

        var restoreService =
            new Mock<IVaultRestoreService>(MockBehavior.Strict);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            workspacePresentationManager: workspaceManager,
            applicationSecuritySession: securitySession,
            vaultRestoreService: restoreService,
            startupCoordinator: startupCoordinator);

        // Act
        RestoreVaultResult? actualResult =
            await presenter.RestoreVaultAsync(
                backupDirectory,
                cancellationToken: cancellationToken);

        CreateVaultBackupPackageResult? subsequentBackup =
            await presenter.CreateVaultBackupAsync(
                @"C:\DeskVaultBackups\DeskVault-Backup-Test.dvaultbackup",
                cancellationToken: cancellationToken);

        // Assert
        Assert.Null(actualResult);
        Assert.Null(subsequentBackup);

        view.Verify(
            target => target.SetVaultMaintenanceInProgress(true),
            Times.Once);

        view.Verify(
            target => target.ShowVaultAccessUnavailableState(
                UiMessages.VaultAccessUnavailableStatus),
            Times.AtLeastOnce);

        view.Verify(
            target => target.SetVaultMaintenanceInProgress(false),
            Times.Never);

        view.Verify(
            target => target.ShowError(
                UiMessages.UnableToRestoreVault,
                UiMessages.VaultRestoreTitle,
                0),
            Times.Once);

        workspaceManager.Verify(
            manager => manager.QuiesceAsync(),
            Times.Once);

        workspaceManager.Verify(
            manager => manager.ResumeAfterQuiescence(),
            Times.Never);

        activeLease.Verify(
            lease => lease.DisposeAsync(),
            Times.Never);

        admissionService.Verify(
            service => service.AcquireAsync(It.IsAny<CancellationToken>()),
            Times.Once);

        restoreService.VerifyNoOtherCalls();
    }

    /// <summary>
    /// Verifies health assessment is serialized, cancelled and drained by quiescence.
    /// </summary>
    [Fact]
    public async Task QuiesceAsync_WhenHealthAssessmentIsActive_CancelsAndDrainsItAndRejectsDuplicateRequests()
    {
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var workspaceManager = new Mock<IWorkspacePresentationManager>();
        var securitySession = new Mock<IApplicationSecuritySession>();
        var healthSource = new BlockingVaultHealthCheckSource();
        var operationCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        workspaceManager
            .Setup(manager => manager.QuiesceAsync())
            .Returns(Task.CompletedTask);

        workspaceManager
            .Setup(manager => manager.ResumeAfterQuiescence());

        ConfigureVaultHealthRequestFlow(view, operationCompleted);

        AssessVaultHealthHandler healthHandler =
            MainFormDialogTests.CreateAssessVaultHealthHandler(
                securitySession.Object,
                [healthSource]);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            workspacePresentationManager: workspaceManager,
            applicationSecuritySession: securitySession,
            assessVaultHealthHandler: healthHandler);

        // Start the first assessment and hold its source open.
        view.Raise(
            target => target.VaultHealthCheckRequested += null,
            EventArgs.Empty);

        CancellationToken assessmentToken =
            await healthSource.AssessmentStarted.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // A second menu event must not start another request flow.
        view.Raise(
            target => target.VaultHealthCheckRequested += null,
            EventArgs.Empty);

        // Close admission. Quiescence must cancel and then await the tracked assessment.
        Task quiescence = presenter.QuiesceAsync();

        await healthSource.CancellationObserved.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(assessmentToken.IsCancellationRequested);
        Assert.False(quiescence.IsCompleted);
        Assert.Equal(1, healthSource.AssessmentCount);

        workspaceManager.Verify(
            manager => manager.QuiesceAsync(),
            Times.Never);

        // Allow the cancelled source to unwind; only then may workspace quiescence complete.
        healthSource.ReleaseAssessment();

        await Task.WhenAll(
            operationCompleted.Task,
            quiescence).WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        workspaceManager.Verify(
            manager => manager.QuiesceAsync(),
            Times.Once);

        view.Verify(
            target => target.ShowVaultOperationProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<Func<Task>>(),
                VaultOperationProgressPresentationMode.HealthAssessment),
            Times.Once);

        presenter.ResumeAfterQuiescence();
        view.Verify(
            target => target.ShowVaultHealthResults(
                It.IsAny<VaultHealthResultsViewData>(),
                It.IsAny<long>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies locked and unavailable session notifications cancel an active health assessment immediately.
    /// </summary>
    [Theory]
    [InlineData(ApplicationSecuritySessionState.Locked, 1L)]
    [InlineData(ApplicationSecuritySessionState.Unavailable, 1L)]
    public async Task OnApplicationSecuritySessionStateChanged_WhenSessionIsRevoked_CancelsHealthAssessment(
        ApplicationSecuritySessionState revokedState,
        long revokedRevision)
    {
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var securitySession = new Mock<IApplicationSecuritySession>();
        var healthSource = new BlockingVaultHealthCheckSource();
        var operationCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(ApplicationSecuritySessionState.Authenticated, 0);

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        ConfigureVaultHealthRequestFlow(view, operationCompleted);

        AssessVaultHealthHandler healthHandler =
            MainFormDialogTests.CreateAssessVaultHealthHandler(
                securitySession.Object,
                [healthSource]);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            applicationSecuritySession: securitySession,
            assessVaultHealthHandler: healthHandler);

        view.Raise(
            target => target.VaultHealthCheckRequested += null,
            EventArgs.Empty);

        CancellationToken assessmentToken =
            await healthSource.AssessmentStarted.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Revoke the originating session while its health source is still active.
        currentSnapshot = new ApplicationSecuritySessionSnapshot(
            revokedState,
            revokedRevision);

        securitySession.Raise(
            session => session.StateChanged += null,
            currentSnapshot);

        await healthSource.CancellationObserved.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(assessmentToken.IsCancellationRequested);

        healthSource.ReleaseAssessment();

        await operationCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        view.Verify(
            target => target.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>()),
            Times.Never);
        view.Verify(
            target => target.ShowVaultHealthResults(
                It.IsAny<VaultHealthResultsViewData>(),
                It.IsAny<long>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies an authenticated session revision change fences queued health
    /// progress and prevents completion from publishing an earlier session's result.
    /// </summary>
    [Fact]
    public async Task OnApplicationSecuritySessionStateChanged_WhenAuthenticatedRevisionChanges_DropsStaleHealthProgressAndResults()
    {
        // Arrange
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var securitySession = new Mock<IApplicationSecuritySession>();
        var healthSource = new BlockingVaultHealthCheckSource();

        var operationCompleted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var requestCompleted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var queuedUiActions =
            new ConcurrentQueue<Action>();

        using var uiActionAvailable =
            new SemaphoreSlim(0);

        Action? sessionNotificationAction = null;
        int captureNextPostAsSessionNotification = 0;

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        view
            .Setup(target => target.ShowVaultOperationProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<Func<Task>>(),
                VaultOperationProgressPresentationMode.HealthAssessment))
            .Returns((
                string _,
                string _,
                string _,
                string _,
                long _,
                Func<Task> operation,
                VaultOperationProgressPresentationMode _) =>
                    ExecuteVaultHealthOperationAsync(
                        operation,
                        operationCompleted));

        // Signal only after the Presenter has reached its final UI-dispatch boundary.
        view
            .Setup(target => target.SetVaultOperationControlsEnabled(true))
            .Callback(() => requestCompleted.TrySetResult(true));

        Action<Action> enqueueUiAction = action =>
        {
            if (Interlocked.Exchange(
                    ref captureNextPostAsSessionNotification,
                    0) == 1)
            {
                sessionNotificationAction = action;
            }

            queuedUiActions.Enqueue(action);
            uiActionAvailable.Release();
        };

        AssessVaultHealthHandler healthHandler =
            MainFormDialogTests.CreateAssessVaultHealthHandler(
                securitySession.Object,
                [healthSource]);

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                searchStore,
                applicationSecuritySession: securitySession,
                postToUi: enqueueUiAction,
                assessVaultHealthHandler: healthHandler);

        try
        {
            // Act 1: begin the assessment and hold its first source open.
            view.Raise(
                target => target.VaultHealthCheckRequested += null,
                EventArgs.Empty);

            _ = await healthSource.AssessmentStarted.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

            Assert.NotEmpty(queuedUiActions);

            // Act 2: the session remains authenticated, but its revision changes.
            // Capture the UI notification separately from the queued health progress.
            Volatile.Write(
                ref captureNextPostAsSessionNotification,
                1);

            currentSnapshot =
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    1);

            securitySession.Raise(
                session => session.StateChanged += null,
                currentSnapshot);

            Assert.NotNull(sessionNotificationAction);

            // The Application handler must reject the assessment because its
            // authenticated session revision changed while the source was active.
            healthSource.ReleaseAssessment();

            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                () => operationCompleted.Task.WaitAsync(
                    TimeSpan.FromSeconds(5),
                    TestContext.Current.CancellationToken));

            // Process queued UI work in order. The originating session notification
            // itself is withheld; every old progress callback must reject revision 0.
            while (!requestCompleted.Task.IsCompleted)
            {
                bool actionAvailable =
                    await uiActionAvailable.WaitAsync(
                        TimeSpan.FromSeconds(5),
                        TestContext.Current.CancellationToken);

                Assert.True(
                    actionAvailable,
                    "The Presenter did not queue its completion UI action.");

                Assert.True(
                    queuedUiActions.TryDequeue(out Action? queuedAction));

                if (!ReferenceEquals(
                        queuedAction,
                        sessionNotificationAction))
                {
                    queuedAction!();
                }
            }


            // Assert: no progress or result owned by revision 0 reaches the view.
            view.Verify(
                target => target.UpdateVaultHealthAssessmentProgress(
                    It.IsAny<string>(),
                    It.IsAny<string?>(),
                    It.IsAny<bool>()),
                Times.Never);

            view.Verify(
                target => target.ShowVaultHealthResults(
                    It.IsAny<VaultHealthResultsViewData>(),
                    It.IsAny<long>()),
                Times.Never);

            view.Verify(
                target => target.ShowError(
                    It.IsAny<string>(),
                    It.IsAny<string>(),
                    It.IsAny<long>()),
                Times.Never);
        }
        finally
        {
            healthSource.ReleaseAssessment();
        }
    }

    /// <summary>
    /// Verifies an unexpected progress-dialog failure produces a controlled
    /// error and never fabricates or displays a completed health assessment.
    /// </summary>
    [Fact]
    public async Task VaultHealthCheckRequested_WhenProgressPresentationFails_ShowsSafeErrorWithoutResults()
    {
        // Arrange
        const string failureSentinel =
            "PBI213_HEALTH_PRESENTATION_FAILURE_SENTINEL";

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var securitySession = new Mock<IApplicationSecuritySession>();

        var errorShown =
            new TaskCompletionSource<(string Message, string Title, long Revision)>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        view
            .Setup(target => target.ShowVaultOperationProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<Func<Task>>(),
                VaultOperationProgressPresentationMode.HealthAssessment))
            .Returns(Task.FromException(
                new InvalidOperationException(failureSentinel)));

        view
            .Setup(target => target.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>()))
            .Callback<string, string, long>(
                (message, title, revision) =>
                    errorShown.TrySetResult((
                        message,
                        title,
                        revision)));

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                searchStore,
                applicationSecuritySession: securitySession);

        // Act
        view.Raise(
            target => target.VaultHealthCheckRequested += null,
            EventArgs.Empty);

        (string Message, string Title, long Revision) displayedError =
            await errorShown.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            UiMessages.UnableToAssessVaultHealth,
            displayedError.Message);

        Assert.Equal(
            UiMessages.VaultHealthCheckTitle,
            displayedError.Title);

        Assert.Equal(
            0L,
            displayedError.Revision);

        Assert.DoesNotContain(
            failureSentinel,
            displayedError.Message,
            StringComparison.Ordinal);

        view.Verify(
            target => target.ShowError(
                UiMessages.UnableToAssessVaultHealth,
                UiMessages.VaultHealthCheckTitle,
                0),
            Times.Once);

        view.Verify(
            target => target.ShowVaultHealthResults(
                It.IsAny<VaultHealthResultsViewData>(),
                It.IsAny<long>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies an unexpected exception thrown by a health source propagates
    /// through the Application handler and Presenter request flow, produces
    /// a controlled error, and never displays fabricated assessment results.
    /// </summary>
    [Fact]
    public async Task VaultHealthCheckRequested_WhenHealthSourceThrows_ShowsSafeErrorWithoutResults()
    {
        // Arrange
        const string failureSentinel =
            "PBI213_HEALTH_SOURCE_FAILURE_SENTINEL";

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var securitySession = new Mock<IApplicationSecuritySession>();

        var errorShown =
            new TaskCompletionSource<(string Message, string Title, long Revision)>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        var healthSource =
            new Mock<IVaultHealthCheckSource>(MockBehavior.Strict);

        healthSource
            .SetupGet(source => source.SourceId)
            .Returns(VaultHealthSourceId.DatabaseIntegrity);

        // InvalidOperationException is deliberately outside the Application
        // handler's expected operational-failure filter. It must propagate.
        healthSource
            .Setup(source => source.AssessAsync(
                It.IsAny<CancellationToken>()))
            .Returns((CancellationToken _) =>
                Task.FromException<VaultHealthSourceResult>(
                    new InvalidOperationException(failureSentinel)));

        view
            .Setup(target => target.PostToUi(It.IsAny<Action>()))
            .Callback<Action>(action => action());

        // The progress presentation succeeds and invokes the supplied
        // operation delegate. The exception therefore originates in the
        // Application health-source assessment, not in the view.
        view
            .Setup(target => target.ShowVaultOperationProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<Func<Task>>(),
                VaultOperationProgressPresentationMode.HealthAssessment))
            .Returns((
                string _,
                string _,
                string _,
                string _,
                long _,
                Func<Task> operation,
                VaultOperationProgressPresentationMode _) =>
                    operation());

        view
            .Setup(target => target.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>()))
            .Callback<string, string, long>(
                (message, title, revision) =>
                    errorShown.TrySetResult((
                        message,
                        title,
                        revision)));

        AssessVaultHealthHandler healthHandler =
            MainFormDialogTests.CreateAssessVaultHealthHandler(
                securitySession.Object,
                [healthSource.Object]);

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                searchStore,
                applicationSecuritySession: securitySession,
                assessVaultHealthHandler: healthHandler);

        // Act: raise the actual Presenter event. Its progress-dialog callback
        // runs the Application handler and invokes the throwing source.
        view.Raise(
            target => target.VaultHealthCheckRequested += null,
            EventArgs.Empty);

        (string Message, string Title, long Revision) displayedError =
            await errorShown.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            UiMessages.UnableToAssessVaultHealth,
            displayedError.Message);

        Assert.Equal(
            UiMessages.VaultHealthCheckTitle,
            displayedError.Title);

        Assert.Equal(
            0L,
            displayedError.Revision);

        Assert.DoesNotContain(
            failureSentinel,
            displayedError.Message,
            StringComparison.Ordinal);

        // Prove the health source was invoked and its failure reached
        // the Presenter catch boundary.
        healthSource.Verify(
            source => source.AssessAsync(
                It.IsAny<CancellationToken>()),
            Times.Once);

        // Prove the progress presentation invoked the real operation delegate.
        view.Verify(
            target => target.ShowVaultOperationProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                0,
                It.IsAny<Func<Task>>(),
                VaultOperationProgressPresentationMode.HealthAssessment),
            Times.Once);

        view.Verify(
            target => target.ShowError(
                UiMessages.UnableToAssessVaultHealth,
                UiMessages.VaultHealthCheckTitle,
                0),
            Times.Once);

        view.Verify(
            target => target.ShowVaultHealthResults(
                It.IsAny<VaultHealthResultsViewData>(),
                It.IsAny<long>()),
            Times.Never);
    }
    /// <summary>
    /// Verifies Presenter disposal requests cancellation of an active health assessment.
    /// </summary>
    [Fact]
    public async Task Dispose_WhenHealthAssessmentIsActive_CancelsTheAssessment()
    {
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var securitySession = new Mock<IApplicationSecuritySession>();
        var healthSource = new BlockingVaultHealthCheckSource();
        var operationCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        ConfigureVaultHealthRequestFlow(view, operationCompleted);

        AssessVaultHealthHandler healthHandler =
            MainFormDialogTests.CreateAssessVaultHealthHandler(
                securitySession.Object,
                [healthSource]);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            applicationSecuritySession: securitySession,
            assessVaultHealthHandler: healthHandler);

        view.Raise(
            target => target.VaultHealthCheckRequested += null,
            EventArgs.Empty);

        CancellationToken assessmentToken =
            await healthSource.AssessmentStarted.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        presenter.Dispose();

        await healthSource.CancellationObserved.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(assessmentToken.IsCancellationRequested);

        healthSource.ReleaseAssessment();

        await operationCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);
        view.Verify(
            target => target.ShowVaultHealthResults(
                It.IsAny<VaultHealthResultsViewData>(),
                It.IsAny<long>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that the backup request event selects a destination and invokes
    /// the Application backup workflow exactly once.
    /// </summary>
    [Fact]
    public async Task VaultBackupRequested_WhenDestinationIsSelected_InvokesApplicationWorkflowOnce()
    {
        // Arrange
        const string destinationDirectory = @"C:\DeskVaultBackups\DeskVault-Backup-Test.dvaultbackup";

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var requestCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        view
            .Setup(target => target.SelectVaultBackupDestinationFilePath())
            .Returns(destinationDirectory);

        view
            .Setup(target => target.ConfirmVaultBackup(It.IsAny<long>()))
            .Returns(true);

        ConfigureVaultRequestFlow(view, requestCompleted);

        var backupService =
            new Mock<IVaultBackupPackageService>(MockBehavior.Strict);

        backupService
            .Setup(service => service.CreatePackageAsync(
                destinationDirectory,
                It.IsAny<CancellationToken>(),
                It.IsAny<IProgress<VaultBackupProgress>>()))
            .ReturnsAsync(CreateVaultBackupPackageResult.Cancelled());

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            vaultBackupPackageService: backupService);

        // Act
        view.Raise(
            target => target.VaultBackupRequested += null,
            EventArgs.Empty);

        await requestCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        view.Verify(
            target => target.SelectVaultBackupDestinationFilePath(),
            Times.Once);

        view.Verify(
            target => target.ConfirmVaultBackup(0),
            Times.Once);

        backupService.Verify(
            service => service.CreatePackageAsync(
                destinationDirectory,
                It.IsAny<CancellationToken>(),
                It.IsAny<IProgress<VaultBackupProgress>>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that declining backup confirmation prevents the
    /// Application package-creation workflow from starting.
    /// </summary>
    [Fact]
    public async Task VaultBackupRequested_WhenConfirmationIsDeclined_DoesNotInvokeApplicationWorkflow()
    {
        // Arrange
        const string destinationDirectory = @"C:\DeskVaultBackups\DeskVault-Backup-Test.dvaultbackup";

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var requestCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        view
            .Setup(target => target.SelectVaultBackupDestinationFilePath())
            .Returns(destinationDirectory);

        view
            .Setup(target => target.ConfirmVaultBackup(It.IsAny<long>()))
            .Returns(false);

        ConfigureVaultRequestFlow(view, requestCompleted);

        var backupService =
            new Mock<IVaultBackupPackageService>(MockBehavior.Strict);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            vaultBackupPackageService: backupService);

        // Act
        view.Raise(
            target => target.VaultBackupRequested += null,
            EventArgs.Empty);

        await requestCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        view.Verify(
            target => target.SelectVaultBackupDestinationFilePath(),
            Times.Once);

        view.Verify(
            target => target.ConfirmVaultBackup(0),
            Times.Once);

        view.Verify(
            target => target.ShowVaultOperationProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<Func<Task>>(),
                VaultOperationProgressPresentationMode.StandardVaultOperation),
            Times.Never);

        backupService.VerifyNoOtherCalls();
    }
    /// <summary>
    /// Verifies that cancelling the backup destination picker does not invoke
    /// the Application backup workflow.
    /// </summary>
    [Fact]
    public async Task VaultBackupRequested_WhenDestinationSelectionIsCancelled_DoesNotInvokeApplicationWorkflow()
    {
        // Arrange
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var requestCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        view
            .Setup(target => target.SelectVaultBackupDestinationFilePath())
            .Returns((string?)null);

        ConfigureVaultRequestFlow(view, requestCompleted);

        var backupService =
            new Mock<IVaultBackupPackageService>(MockBehavior.Strict);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            vaultBackupPackageService: backupService);

        // Act
        view.Raise(
            target => target.VaultBackupRequested += null,
            EventArgs.Empty);

        await requestCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        backupService.VerifyNoOtherCalls();

        view.Verify(
            target => target.ShowVaultOperationProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<Func<Task>>(),
                VaultOperationProgressPresentationMode.StandardVaultOperation),
            Times.Never);
    }

    /// <summary>
    /// Verifies that selecting and confirming a restore backup invokes the
    /// Application restore workflow exactly once.
    /// </summary>
    [Fact]
    public async Task VaultRestoreRequested_WhenBackupIsSelectedAndConfirmed_InvokesApplicationWorkflowOnce()
    {
        // Arrange
        const string backupDirectory = @"C:\DeskVaultBackups\published-backup";

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var requestCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        view
            .Setup(target => target.SelectVaultRestoreBackupPath())
            .Returns(backupDirectory);

        view
            .Setup(target => target.ConfirmVaultRestore(It.IsAny<long>()))
            .Returns(true);

        ConfigureVaultRequestFlow(view, requestCompleted);

        var restoreService =
            new Mock<IVaultRestoreService>(MockBehavior.Strict);

        restoreService
            .Setup(service => service.RestoreAsync(
                backupDirectory,
                It.IsAny<CancellationToken>(),
                It.IsAny<IProgress<RestoreVaultProgress>>()))
            .ReturnsAsync(RestoreVaultResult.Cancelled());

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            vaultRestoreService: restoreService);

        // Act
        view.Raise(
            target => target.VaultRestoreRequested += null,
            EventArgs.Empty);

        await requestCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        view.Verify(
            target => target.SelectVaultRestoreBackupPath(),
            Times.Once);

        view.Verify(
            target => target.ConfirmVaultRestore(0),
            Times.Once);

        restoreService.Verify(
            service => service.RestoreAsync(
                backupDirectory,
                It.IsAny<CancellationToken>(),
                It.IsAny<IProgress<RestoreVaultProgress>>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that declining the restore confirmation does not invoke the
    /// Application restore workflow.
    /// </summary>
    [Fact]
    public async Task VaultRestoreRequested_WhenConfirmationIsDeclined_DoesNotInvokeApplicationWorkflow()
    {
        // Arrange
        const string backupDirectory = @"C:\DeskVaultBackups\published-backup";

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var requestCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        view
            .Setup(target => target.SelectVaultRestoreBackupPath())
            .Returns(backupDirectory);

        view
            .Setup(target => target.ConfirmVaultRestore(It.IsAny<long>()))
            .Returns(false);

        ConfigureVaultRequestFlow(view, requestCompleted);

        var restoreService =
            new Mock<IVaultRestoreService>(MockBehavior.Strict);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            vaultRestoreService: restoreService);

        // Act
        view.Raise(
            target => target.VaultRestoreRequested += null,
            EventArgs.Empty);

        await requestCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        view.Verify(
            target => target.SelectVaultRestoreBackupPath(),
            Times.Once);

        view.Verify(
            target => target.ConfirmVaultRestore(0),
            Times.Once);

        restoreService.VerifyNoOtherCalls();
    }

    /// <summary>
    /// Verifies that a security-session revision change during restore-folder
    /// selection prevents confirmation and Application-handler invocation.
    /// </summary>
    [Fact]
    public async Task VaultRestoreRequested_WhenSecuritySessionChangesDuringSelection_DoesNotInvokeApplicationWorkflow()
    {
        // Arrange
        const string backupDirectory = @"C:\DeskVaultBackups\published-backup";

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        var securitySession = new Mock<IApplicationSecuritySession>();

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var requestCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        view
            .Setup(target => target.SelectVaultRestoreBackupPath())
            .Callback(() =>
                currentSnapshot = new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Locked,
                    1))
            .Returns(backupDirectory);

        ConfigureVaultRequestFlow(view, requestCompleted);

        var restoreService =
            new Mock<IVaultRestoreService>(MockBehavior.Strict);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            applicationSecuritySession: securitySession,
            vaultRestoreService: restoreService);

        // Act
        view.Raise(
            target => target.VaultRestoreRequested += null,
            EventArgs.Empty);

        await requestCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        view.Verify(
            target => target.SelectVaultRestoreBackupPath(),
            Times.Once);

        view.Verify(
            target => target.ConfirmVaultRestore(It.IsAny<long>()),
            Times.Never);

        restoreService.VerifyNoOtherCalls();
    }


    /// <summary>
    /// Verifies that package files and legacy manifest selections are forwarded
    /// unchanged through the authenticated restore request flow.
    /// </summary>
    [Theory]
    [InlineData(@"C:\DeskVaultBackups\published-backup.dvaultbackup")]
    [InlineData(@"C:\DeskVaultBackups\legacy-backup\manifest.json")]
    public async Task VaultRestoreRequested_WhenSupportedFileIsSelectedAndConfirmed_ForwardsPathToApplicationWorkflow(
        string backupPath)
    {
        // Arrange
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var requestCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        view
            .Setup(target => target.SelectVaultRestoreBackupPath())
            .Returns(backupPath);

        view
            .Setup(target => target.ConfirmVaultRestore(It.IsAny<long>()))
            .Returns(true);

        ConfigureVaultRequestFlow(view, requestCompleted);

        var restoreService =
            new Mock<IVaultRestoreService>(MockBehavior.Strict);

        restoreService
            .Setup(service => service.RestoreAsync(
                backupPath,
                It.IsAny<CancellationToken>(),
                It.IsAny<IProgress<RestoreVaultProgress>>()))
            .ReturnsAsync(RestoreVaultResult.Cancelled());

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            vaultRestoreService: restoreService);

        // Act
        view.Raise(
            target => target.VaultRestoreRequested += null,
            EventArgs.Empty);

        await requestCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        view.Verify(
            target => target.SelectVaultRestoreBackupPath(),
            Times.Once);

        view.Verify(
            target => target.ConfirmVaultRestore(0),
            Times.Once);

        restoreService.Verify(
            service => service.RestoreAsync(
                backupPath,
                It.IsAny<CancellationToken>(),
                It.IsAny<IProgress<RestoreVaultProgress>>()),
            Times.Once);
    }
    /// <summary>
    /// Configures the mocked main view to execute the operation supplied to
    /// its progress dialog and signal completion after the request has drained.
    /// </summary>
    /// <param name="view">The mocked view used by the presenter.</param>
    /// <param name="requestCompleted">The signal completed by request cleanup.</param>
    private static void ConfigureVaultRequestFlow(
        Mock<IMainFormView> view,
        TaskCompletionSource<bool> requestCompleted)
    {
        view.Setup(target => target.PostToUi(It.IsAny<Action>()))
            .Callback<Action>(action => action());

        view.Setup(target => target.ShowVaultOperationProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<Func<Task>>(),
                VaultOperationProgressPresentationMode.StandardVaultOperation))
            .Returns((
                string _,
                string _,
                string _,
                string _,
                long _,
                Func<Task> operation,
                VaultOperationProgressPresentationMode _) =>
                    operation());

        view.Setup(target => target.SetVaultOperationCancellationState(
                false,
                false))
            .Callback(() => requestCompleted.TrySetResult(true));
    }

    /// <summary>
    /// Verifies all registered health sources update the shared progress dialog
    /// in deterministic order without introducing determinate progress values.
    /// </summary>
    [Fact]
    public async Task VaultHealthCheckRequested_WhenAllSourcesAreRegistered_ReportsOrderedIndeterminateStages()
    {
        // Arrange
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var securitySession = new Mock<IApplicationSecuritySession>();
        var operationCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var reportedProgress =
            new List<(string Message, string? CheckName, bool IsFinalizing)>();

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        view
            .Setup(target => target.UpdateVaultHealthAssessmentProgress(
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<bool>()))
            .Callback<string, string?, bool>(
                (message, checkName, isFinalizing) =>
                    reportedProgress.Add((message, checkName, isFinalizing)));

        ConfigureVaultHealthRequestFlow(view, operationCompleted);

        IVaultHealthCheckSource[] healthSources =
        [
            CreateCompletedVaultHealthCheckSource(
                VaultHealthSourceId.DatabaseIntegrity),
            CreateCompletedVaultHealthCheckSource(
                VaultHealthSourceId.MigrationLifecycle),
            CreateCompletedVaultHealthCheckSource(
                VaultHealthSourceId.RestoreLifecycle)
        ];

        AssessVaultHealthHandler healthHandler =
            MainFormDialogTests.CreateAssessVaultHealthHandler(
                securitySession.Object,
                healthSources);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            applicationSecuritySession: securitySession,
            assessVaultHealthHandler: healthHandler);

        string[] expectedMessages =
        [
            UiMessages.VaultHealthDatabaseIntegrityStatus,
            UiMessages.VaultHealthDocumentArtifactReconciliationStatus,
            UiMessages.VaultHealthMigrationLifecycleStatus,
            UiMessages.VaultHealthRestoreLifecycleStatus,
            UiMessages.VaultHealthFinalizingAssessmentStatus
        ];

        // Act
        view.Raise(
            target => target.VaultHealthCheckRequested += null,
            EventArgs.Empty);

        await operationCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            expectedMessages,
            reportedProgress.Select(static update => update.Message));

        Assert.Equal(
            [
                UiMessages.VaultHealthSourceDatabaseIntegrity,
                UiMessages.VaultHealthSourceDocumentArtifactReconciliation,
                UiMessages.VaultHealthSourceMigrationLifecycle,
                UiMessages.VaultHealthSourceRestoreLifecycle,
                null
            ],
            reportedProgress.Select(static update => update.CheckName));

        Assert.Equal(
            [false, false, false, false, true],
            reportedProgress.Select(static update => update.IsFinalizing));

        // The four source stages remain cancellable; synchronous finalization does not.
        view.Verify(
            target => target.SetVaultOperationCancellationState(true, true),
            Times.Exactly(expectedMessages.Length - 1));

        // One non-cancellable state is established before the dialog starts and
        // another is reported by the finalization stage.
        view.Verify(
            target => target.SetVaultOperationCancellationState(true, false),
            Times.AtLeast(2));
    }

    /// <summary>
    /// Verifies finalization disables cancellation synchronously, even while
    /// its visual progress update is waiting for UI-thread dispatch.
    /// </summary>
    [Fact]
    public async Task CancelVaultOperationRequested_WhenFinalizationProgressAwaitsUiDispatch_CannotCancelAssessment()
    {
        // Arrange
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var securitySession = new Mock<IApplicationSecuritySession>();
        var databaseSource = new BlockingVaultHealthCheckSource();

        var operationCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        // The progress delegate can finish before the Presenter continuation
        // reaches results presentation. Observe that later lifecycle boundary
        // independently rather than relying on operationCompleted.
        var resultsDialogDisplayed = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        int resultsDialogInvocationCount = 0;

        var finalizationDispatchStarted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var allowFinalizationDispatch = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        int progressDispatchCount = 0;

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        ConfigureVaultHealthRequestFlow(view, operationCompleted);

        view.Setup(target => target.ShowVaultHealthResults(
                It.IsAny<VaultHealthResultsViewData>(),
                It.IsAny<long>()))
            .Returns((VaultHealthResultsViewData _, long _) =>
            {
                Interlocked.Increment(ref resultsDialogInvocationCount);
                resultsDialogDisplayed.TrySetResult(true);
                return false;
            });

        AssessVaultHealthHandler healthHandler =
            MainFormDialogTests.CreateAssessVaultHealthHandler(
                securitySession.Object,
                [
                    databaseSource,
                    CreateCompletedVaultHealthCheckSource(
                        VaultHealthSourceId.MigrationLifecycle),
                    CreateCompletedVaultHealthCheckSource(
                        VaultHealthSourceId.RestoreLifecycle)
                ]);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            applicationSecuritySession: securitySession,
            postToUi: action =>
            {
                int dispatchNumber =
                    Interlocked.Increment(ref progressDispatchCount);

                // The five actual notifications are:
                // database, reconciliation, migration, restore, finalization.
                // Hold only finalization before its UI action can run.
                if (dispatchNumber == 5)
                {
                    finalizationDispatchStarted.TrySetResult(true);

                    allowFinalizationDispatch.Task.GetAwaiter().GetResult();
                }

                action();
            },
            assessVaultHealthHandler: healthHandler);

        // Act: begin the assessment and release its database source.
        view.Raise(
            target => target.VaultHealthCheckRequested += null,
            EventArgs.Empty);

        CancellationToken assessmentToken =
            await databaseSource.AssessmentStarted.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        databaseSource.ReleaseAssessment();

        // Wait until Application finalization has been reported but its
        // corresponding UI-thread update is still deliberately blocked.
        await finalizationDispatchStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.False(assessmentToken.IsCancellationRequested);

        // A Cancel click during this interval must already be rejected.
        view.Raise(
            target => target.CancelVaultOperationRequested += null,
            EventArgs.Empty);

        Assert.False(assessmentToken.IsCancellationRequested);

        // Allow the finalization UI update and the operation to unwind.
        allowFinalizationDispatch.TrySetResult(true);

        await operationCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // The progress operation's completion signal is raised before the
        // Presenter continuation necessarily reaches results presentation.
        await resultsDialogDisplayed.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.False(assessmentToken.IsCancellationRequested);
        Assert.Equal(
            1,
            Volatile.Read(ref resultsDialogInvocationCount));
    }

    /// <summary>
    /// Verifies progress omits stages belonging to optional sources that are
    /// not registered with the Application health assessment.
    /// </summary>
    [Fact]
    public async Task VaultHealthCheckRequested_WhenOptionalSourcesAreNotRegistered_SkipsTheirStages()
    {
        // Arrange
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var securitySession = new Mock<IApplicationSecuritySession>();
        var operationCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var reportedProgress =
            new List<(string Message, string? CheckName, bool IsFinalizing)>();

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        view
            .Setup(target => target.UpdateVaultHealthAssessmentProgress(
                It.IsAny<string>(),
                It.IsAny<string?>(),
                It.IsAny<bool>()))
            .Callback<string, string?, bool>(
                (message, checkName, isFinalizing) =>
                    reportedProgress.Add((message, checkName, isFinalizing)));

        ConfigureVaultHealthRequestFlow(view, operationCompleted);

        AssessVaultHealthHandler healthHandler =
            MainFormDialogTests.CreateAssessVaultHealthHandler(
                securitySession.Object,
                [
                    CreateCompletedVaultHealthCheckSource(
                        VaultHealthSourceId.DatabaseIntegrity)
                ]);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            applicationSecuritySession: securitySession,
            assessVaultHealthHandler: healthHandler);

        string[] expectedMessages =
        [
            UiMessages.VaultHealthDatabaseIntegrityStatus,
            UiMessages.VaultHealthDocumentArtifactReconciliationStatus,
            UiMessages.VaultHealthFinalizingAssessmentStatus
        ];

        // Act
        view.Raise(
            target => target.VaultHealthCheckRequested += null,
            EventArgs.Empty);

        await operationCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            expectedMessages,
            reportedProgress.Select(static update => update.Message));

        Assert.Equal(
            [
                UiMessages.VaultHealthSourceDatabaseIntegrity,
                UiMessages.VaultHealthSourceDocumentArtifactReconciliation,
                null
            ],
            reportedProgress.Select(static update => update.CheckName));

        Assert.Equal(
            [false, false, true],
            reportedProgress.Select(static update => update.IsFinalizing));

        view.Verify(
            target => target.SetVaultOperationCancellationState(true, true),
            Times.Exactly(2));

        view.Verify(
            target => target.SetVaultOperationCancellationState(true, false),
            Times.AtLeast(2));
    }

    /// <summary>
    /// Verifies the shared Cancel action cancels the health assessment
    /// when its current Application stage permits cancellation.
    /// </summary>
    [Fact]
    public async Task CancelVaultOperationRequested_WhenHealthAssessmentAllowsCancellation_CancelsAssessment()
    {
        // Arrange
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var securitySession = new Mock<IApplicationSecuritySession>();
        var healthSource = new CancellableVaultHealthProgressSource();
        var operationCompleted = new TaskCompletionSource<bool>(
            TaskCreationOptions.RunContinuationsAsynchronously);

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        ConfigureVaultHealthRequestFlow(view, operationCompleted);

        AssessVaultHealthHandler healthHandler =
            MainFormDialogTests.CreateAssessVaultHealthHandler(
                securitySession.Object,
                [healthSource]);

        using MainFormPresenter presenter = CreatePresenter(
            view,
            searchStore,
            applicationSecuritySession: securitySession,
            assessVaultHealthHandler: healthHandler);

        // Act: start the assessment and wait for its database source to start.
        view.Raise(
            target => target.VaultHealthCheckRequested += null,
            EventArgs.Empty);

        CancellationToken assessmentToken =
            await healthSource.AssessmentStarted.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // The Application stage must have enabled the shared Cancel action.
        view.Verify(
            target => target.SetVaultOperationCancellationState(true, true),
            Times.Once);

        view.Raise(
            target => target.CancelVaultOperationRequested += null,
            EventArgs.Empty);

        await healthSource.CancellationObserved.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert cancellation reached the registered Application health source.
        Assert.True(assessmentToken.IsCancellationRequested);

        await operationCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        view.Verify(
            target => target.UpdateVaultHealthAssessmentProgress(
                UiMessages.VaultHealthDatabaseIntegrityStatus,
                UiMessages.VaultHealthSourceDatabaseIntegrity,
                false),
            Times.Once);

        view.Verify(
            target => target.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>()),
            Times.Never);
        view.Verify(
            target => target.ShowVaultHealthResults(
                It.IsAny<VaultHealthResultsViewData>(),
                It.IsAny<long>()),
            Times.Never);
    }

    /// <summary>
    /// Creates a strict health-source mock that completes without findings.
    /// </summary>
    /// <param name="sourceId">The health-source identity exercised by the test.</param>
    /// <returns>A source that reports the requested identity and completed result.</returns>
    private static IVaultHealthCheckSource CreateCompletedVaultHealthCheckSource(
        VaultHealthSourceId sourceId)
    {
        var source = new Mock<IVaultHealthCheckSource>(MockBehavior.Strict);

        source
            .SetupGet(healthSource => healthSource.SourceId)
            .Returns(sourceId);

        // Keep the result empty so the test isolates progress-reporting behavior.
        source
            .Setup(healthSource => healthSource.AssessAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new VaultHealthSourceResult(
                    sourceId,
                    VaultHealthSourceCompletion.Completed,
                    []));

        return source.Object;
    }

    /// <summary>
    /// Provides a cancellable source that signals when assessment begins
    /// and when the supplied cancellation token is observed.
    /// </summary>
    private sealed class CancellableVaultHealthProgressSource : IVaultHealthCheckSource
    {
        /// <summary>
        /// Signals the cancellation token received by the active assessment.
        /// </summary>
        private readonly TaskCompletionSource<CancellationToken> _assessmentStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Signals that cancellation reached the active source assessment.
        /// </summary>
        private readonly TaskCompletionSource<bool> _cancellationObserved =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Gets the stable identity of the database-integrity source.
        /// </summary>
        public VaultHealthSourceId SourceId =>
            VaultHealthSourceId.DatabaseIntegrity;

        /// <summary>
        /// Gets the task that completes when the source receives its cancellation token.
        /// </summary>
        public Task<CancellationToken> AssessmentStarted =>
            _assessmentStarted.Task;

        /// <summary>
        /// Gets the task that completes when source cancellation is observed.
        /// </summary>
        public Task CancellationObserved =>
            _cancellationObserved.Task;

        /// <summary>
        /// Holds the source operation until cancellation is requested.
        /// </summary>
        /// <param name="cancellationToken">The cancellation token supplied by the Application handler.</param>
        /// <returns>A completed source result if the operation is not cancelled.</returns>
        /// <exception cref="OperationCanceledException">The assessment was cancelled.</exception>
        public async Task<VaultHealthSourceResult> AssessAsync(
            CancellationToken cancellationToken = default)
        {
            _assessmentStarted.TrySetResult(cancellationToken);

            try
            {
                await Task.Delay(
                    Timeout.InfiniteTimeSpan,
                    cancellationToken);

                return new VaultHealthSourceResult(
                    SourceId,
                    VaultHealthSourceCompletion.Completed,
                    []);
            }
            catch (OperationCanceledException)
            {
                _cancellationObserved.TrySetResult(true);
                throw;
            }
        }
    }


    /// <summary>
    /// Verifies Check again starts a fresh assessment only after the previous
    /// results presentation has returned and the next progress cycle is admitted.
    /// </summary>
    [Fact]
    public async Task VaultHealthCheckRequested_WhenResultsRequestCheckAgain_RunsFreshAssessmentAfterResultsClose()
    {
        // Arrange
        var view = new Mock<IMainFormView>();
        var searchStore = new Mock<IDocumentSearchStore>();
        var securitySession = new Mock<IApplicationSecuritySession>();

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        int sourceAssessmentCount = 0;
        int progressDialogCount = 0;
        int resultsDialogCount = 0;
        int secondResultsReturned = 0;

        var requestCompleted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);




        view.Setup(target => target.ShowVaultOperationProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<Func<Task>>(),
                VaultOperationProgressPresentationMode.HealthAssessment))
            .Returns((
                string _,
                string _,
                string _,
                string _,
                long _,
                Func<Task> operation,
                VaultOperationProgressPresentationMode _) =>
            {
                int currentProgressDialog =
                    Interlocked.Increment(ref progressDialogCount);

                // The second assessment must not start until the first result
                // dialog has returned and selected Check again.
                if (currentProgressDialog == 2)
                {
                    Assert.Equal(1, Volatile.Read(ref resultsDialogCount));
                }

                return operation();
            });

        view.Setup(target => target.ShowVaultHealthResults(
                It.IsAny<VaultHealthResultsViewData>(),
                It.IsAny<long>()))
            .Returns((
                VaultHealthResultsViewData viewModel,
                long expectedSessionRevision) =>
            {
                Assert.Equal(0, expectedSessionRevision);

                int currentResultsDialog =
                    Interlocked.Increment(ref resultsDialogCount);

                if (currentResultsDialog == 2)
                {
                    Volatile.Write(ref secondResultsReturned, 1);
                }

                return currentResultsDialog == 1;
            });

        var healthSource =
            new Mock<IVaultHealthCheckSource>(MockBehavior.Strict);

        healthSource
            .SetupGet(source => source.SourceId)
            .Returns(VaultHealthSourceId.DatabaseIntegrity);

        healthSource
            .Setup(source => source.AssessAsync(
                It.IsAny<CancellationToken>()))
            .Returns((CancellationToken cancellationToken) =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                Interlocked.Increment(ref sourceAssessmentCount);

                return Task.FromResult(
                    new VaultHealthSourceResult(
                        VaultHealthSourceId.DatabaseIntegrity,
                        VaultHealthSourceCompletion.Completed,
                        []));
            });

        AssessVaultHealthHandler healthHandler =
            MainFormDialogTests.CreateAssessVaultHealthHandler(
                securitySession.Object,
                [healthSource.Object]);

        using MainFormPresenter presenter =
            CreatePresenter(
                view,
                searchStore,
                applicationSecuritySession: securitySession,
                assessVaultHealthHandler: healthHandler,
                postToUi: action =>
                {
                    action();

                    // Complete only after the final UI dispatch following the
                    // second results dialog's non-retry response.
                    if (Volatile.Read(ref secondResultsReturned) == 1)
                    {
                        requestCompleted.TrySetResult(true);
                    }
                });

        // Act
        view.Raise(
            target => target.VaultHealthCheckRequested += null,
            EventArgs.Empty);

        await requestCompleted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(2, Volatile.Read(ref sourceAssessmentCount));
        Assert.Equal(2, Volatile.Read(ref progressDialogCount));
        Assert.Equal(2, Volatile.Read(ref resultsDialogCount));

        view.Verify(
            target => target.ShowVaultOperationProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<Func<Task>>(),
                VaultOperationProgressPresentationMode.HealthAssessment),
            Times.Exactly(2));

        view.Verify(
            target => target.ShowVaultHealthResults(
                It.IsAny<VaultHealthResultsViewData>(),
                0),
            Times.Exactly(2));
    }

    /// <summary>
    /// Configures the mocked main view to execute a health assessment and signal
    /// when the supplied progress-operation delegate has fully unwound.
    /// </summary>
    /// <param name="view">The mocked main view used by the Presenter.</param>
    /// <param name="operationCompleted">Signals completion of the progress-operation delegate.</param>
    private static void ConfigureVaultHealthRequestFlow(
        Mock<IMainFormView> view,
        TaskCompletionSource<bool> operationCompleted)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(operationCompleted);

        view.Setup(target => target.PostToUi(It.IsAny<Action>()))
            .Callback<Action>(action => action());

        view.Setup(target => target.ShowVaultOperationProgressDialogAsync(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<Func<Task>>(),
                VaultOperationProgressPresentationMode.HealthAssessment))
            .Returns((
                string _,
                string _,
                string _,
                string _,
                long _,
                Func<Task> operation,
                VaultOperationProgressPresentationMode _) =>
                    ExecuteVaultHealthOperationAsync(
                        operation,
                        operationCompleted));
    }

    /// <summary>
    /// Executes a health progress operation and signals only after its delegate has unwound.
    /// </summary>
    /// <param name="operation">The progress-dialog operation delegate.</param>
    /// <param name="operationCompleted">Signals normal or cancelled operation completion.</param>
    /// <returns>A task representing the operation delegate.</returns>
    private static async Task ExecuteVaultHealthOperationAsync(
        Func<Task> operation,
        TaskCompletionSource<bool> operationCompleted)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(operationCompleted);

        try
        {
            await operation();
        }
        catch (OperationCanceledException)
        {
            operationCompleted.TrySetResult(true);
            throw;
        }
        catch (Exception exception)
        {
            operationCompleted.TrySetException(exception);
            throw;
        }

        operationCompleted.TrySetResult(true);
    }

    /// <summary>
    /// Provides a deterministic health source that remains active until a test releases it.
    /// </summary>
    private sealed class BlockingVaultHealthCheckSource : IVaultHealthCheckSource
    {
        /// <summary>
        /// Signals when the source begins its assessment and exposes the received cancellation token.
        /// </summary>
        private readonly TaskCompletionSource<CancellationToken> _assessmentStarted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Signals when the assessment cancellation token is requested.
        /// </summary>
        private readonly TaskCompletionSource<bool> _cancellationObserved =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Holds source completion until the test explicitly releases the assessment.
        /// </summary>
        private readonly TaskCompletionSource<bool> _releaseAssessment =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        /// <summary>
        /// Counts the assessment invocations received by this source.
        /// </summary>
        private int _assessmentCount;

        /// <summary>Gets the stable database-integrity source identity.</summary>
        public VaultHealthSourceId SourceId => VaultHealthSourceId.DatabaseIntegrity;

        /// <summary>Gets the task signalled when source assessment begins.</summary>
        public Task<CancellationToken> AssessmentStarted => _assessmentStarted.Task;

        /// <summary>Gets the task signalled when cancellation is observed.</summary>
        public Task CancellationObserved => _cancellationObserved.Task;

        /// <summary>Gets the number of assessment invocations.</summary>
        public int AssessmentCount => Volatile.Read(ref _assessmentCount);

        /// <inheritdoc />
        public async Task<VaultHealthSourceResult> AssessAsync(
            CancellationToken cancellationToken = default)
        {
            Interlocked.Increment(ref _assessmentCount);

            using CancellationTokenRegistration registration =
                cancellationToken.Register(
                    () => _cancellationObserved.TrySetResult(true));

            _assessmentStarted.TrySetResult(cancellationToken);

            // Deliberately hold the operation open after cancellation is requested.
            // This allows quiescence tests to prove that cleanup is actually drained.
            await _releaseAssessment.Task;

            cancellationToken.ThrowIfCancellationRequested();

            return new VaultHealthSourceResult(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthSourceCompletion.Completed,
                []);
        }

        /// <summary>
        /// Releases the assessment so its cancellation or completion can unwind.
        /// </summary>
        public void ReleaseAssessment()
        {
            _releaseAssessment.TrySetResult(true);
        }
    }

    /// <summary>
    /// Creates a MainFormPresenter using the supplied mocks and optional test-specific service overrides.
    /// </summary>
    /// <param name="view">The mocked main-form view.</param>
    /// <param name="searchStore">The mocked document-search store.</param>
    /// <param name="repository">The optional document repository mock.</param>
    /// <param name="documentReader">The optional encrypted document reader mock.</param>
    /// <param name="hashService">The optional document hash service mock.</param>
    /// <param name="importValidator">The optional import validator mock.</param>
    /// <param name="storageService">The optional document storage service mock.</param>
    /// <param name="processingService">The optional document-processing service mock.</param>
    /// <param name="documentTextExtractorResolver">The optional document text extractor resolver.</param>
    /// <param name="workspacePresentationManager">The optional workspace presentation manager mock.</param>
    /// <param name="workspaceRepository">The optional workspace repository mock.</param>
    /// <param name="activeWorkspaceRegistry">The optional active-workspace registry mock.</param>
    /// <param name="logger">The optional Presenter logger.</param>
    /// <param name="applicationSecuritySession">The optional authoritative security-session mock.</param>
    /// <param name="postToUi">An optional callback that controls UI-dispatch execution in tests.</param>
    /// <param name="vaultBackupPackageService">The optional Application backup-package service mock.</param>
    /// <param name="vaultRestoreService">The optional Application vault-restore service mock.</param>
    /// <param name="startupCoordinator">The optional startup coordinator used by restore tests.</param>
    /// <param name="assessVaultHealthHandler">An optional isolated health handler used by health lifecycle tests.</param>
    /// <returns>A Presenter configured with isolated Application and UI dependencies.</returns>
    private static MainFormPresenter CreatePresenter(
        Mock<IMainFormView> view,
        Mock<IDocumentSearchStore> searchStore,
        Mock<IDocumentRepository>? repository = null,
        Mock<IDocumentReader>? documentReader = null,
        Mock<IHashService>? hashService = null,
        Mock<IImportDocumentValidator>? importValidator = null,
        Mock<IStorageService>? storageService = null,
        Mock<IDocumentProcessingService>? processingService = null,
        DocumentTextExtractorResolver? documentTextExtractorResolver = null,
        Mock<IWorkspacePresentationManager>? workspacePresentationManager = null,
        Mock<IWorkspaceRepository>? workspaceRepository = null,
        Mock<IActiveWorkspaceRegistry>? activeWorkspaceRegistry = null,
        ILogger<MainFormPresenter>? logger = null,
        Mock<IApplicationSecuritySession>? applicationSecuritySession = null,
        Action<Action>? postToUi = null,
        Mock<IVaultBackupPackageService>? vaultBackupPackageService = null,
        Mock<IVaultRestoreService>? vaultRestoreService = null,
        DeskVaultStartupCoordinator? startupCoordinator = null,
        AssessVaultHealthHandler? assessVaultHealthHandler = null)
    {
        // Preserve caller-configured mock behavior. Defaults apply only to a helper-created mock.
        if (vaultBackupPackageService is null)
        {
            vaultBackupPackageService =
                new Mock<IVaultBackupPackageService>();

            vaultBackupPackageService
                .Setup(service => service.CreatePackageAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(CreateVaultBackupPackageResult.Cancelled());

            vaultBackupPackageService
                .Setup(service => service.CreatePackageAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<IProgress<VaultBackupProgress>>()))
                .ReturnsAsync(CreateVaultBackupPackageResult.Cancelled());
        }

        if (vaultRestoreService is null)
        {
            vaultRestoreService =
                new Mock<IVaultRestoreService>();

            vaultRestoreService
                .Setup(service => service.RestoreAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync(RestoreVaultResult.Cancelled());

            vaultRestoreService
                .Setup(service => service.RestoreAsync(
                    It.IsAny<string>(),
                    It.IsAny<CancellationToken>(),
                    It.IsAny<IProgress<RestoreVaultProgress>>()))
                .ReturnsAsync(RestoreVaultResult.Cancelled());
        }
        repository ??=
            new Mock<IDocumentRepository>();

        storageService ??=
            new Mock<IStorageService>();

        hashService ??=
            new Mock<IHashService>();

        importValidator ??=
            CreateSuccessfulImportValidator();

        documentReader ??=
            new Mock<IDocumentReader>();

        processingService ??=
            new Mock<IDocumentProcessingService>();

        documentTextExtractorResolver ??=
            CreateDocumentTextExtractorResolver();

        workspacePresentationManager ??=
            new Mock<IWorkspacePresentationManager>();

        workspaceRepository ??=
            new Mock<IWorkspaceRepository>();

        activeWorkspaceRegistry ??=
            new Mock<IActiveWorkspaceRegistry>();

        var importDocumentHandler =
            new ImportDocumentHandler(
                importValidator.Object,
                hashService.Object,
                storageService.Object,
                repository.Object,
                NoOpDocumentArtifactCoordinator.Instance,
                NullLogger<ImportDocumentHandler>.Instance);

        var removeDocumentHandler =
            new RemoveDocumentHandler(
                repository.Object,
                workspaceRepository.Object,
                storageService.Object,
                NoOpDocumentArtifactCoordinator.Instance,
                NullLogger<RemoveDocumentHandler>.Instance);

        var listDocumentsHandler =
            new ListDocumentsHandler(
                repository.Object,
                NullLogger<ListDocumentsHandler>.Instance);

        var searchDocumentsRetriever =
            new SearchDocumentsRetriever(
                searchStore.Object,
                new SearchDocumentsRanker(),
                new SearchDocumentsContinuationCodec(),
                NullLogger<SearchDocumentsRetriever>.Instance);

        var searchDocumentsHandler =
            new SearchDocumentsHandler(
                searchDocumentsRetriever);

        var createWorkspaceHandler =
            new CreateWorkspaceHandler(
                repository.Object,
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<CreateWorkspaceHandler>.Instance);

        var deleteWorkspaceHandler =
            new DeleteWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<DeleteWorkspaceHandler>.Instance);

        var getWorkspacesHandler =
            new GetWorkspacesHandler(
                workspaceRepository.Object);

        var openWorkspaceHandler =
            new OpenWorkspaceHandler(
                repository.Object,
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<OpenWorkspaceHandler>.Instance);

        var closeWorkspaceHandler =
            new CloseWorkspaceHandler(
                activeWorkspaceRegistry.Object,
                NullLogger<CloseWorkspaceHandler>.Instance);

        var searchOptions =
            Options.Create(
                new SearchOptions
                {
                    PageSize = SearchOptions.DefaultPageSize
                });

        if (applicationSecuritySession is null)
        {
            applicationSecuritySession =
                new Mock<IApplicationSecuritySession>();

            applicationSecuritySession
                .SetupGet(x => x.CurrentSnapshot)
                .Returns(
                    new ApplicationSecuritySessionSnapshot(
                        ApplicationSecuritySessionState.Authenticated,
                        0));
        }

        view
            .Setup(x => x.PostToUi(It.IsAny<Action>()))
            .Callback<Action>(action =>
            {
                if (postToUi is null)
                {
                    action();
                }
                else
                {
                    postToUi(action);
                }
            });

        startupCoordinator ??=
            CreateStartupCoordinator(applicationSecuritySession.Object);

        return new MainFormPresenter(
            view.Object,
            new CreateVaultBackupPackageHandler(vaultBackupPackageService.Object),
            new RestoreVaultHandler(vaultRestoreService.Object),
            assessVaultHealthHandler ?? MainFormDialogTests.CreateAssessVaultHealthHandler(
                applicationSecuritySession.Object),
            startupCoordinator,
            importDocumentHandler,
            removeDocumentHandler,
            listDocumentsHandler,
            searchDocumentsHandler,
            createWorkspaceHandler,
            deleteWorkspaceHandler,
            getWorkspacesHandler,
            openWorkspaceHandler,
            closeWorkspaceHandler,
            workspacePresentationManager.Object,
            processingService.Object,
            documentTextExtractorResolver,
            logger ?? NullLogger<MainFormPresenter>.Instance,
            searchOptions,
            applicationSecuritySession.Object);
    }

    /// <summary>
    /// Creates a startup coordinator with an isolated active-use admission service for presenter tests.
    /// </summary>
    /// <param name="securitySession">The security session observed by the presenter under test.</param>
    /// <returns>A coordinator whose shared admission can be reacquired deterministically.</returns>
    private static DeskVaultStartupCoordinator CreateStartupCoordinator(
        IApplicationSecuritySession securitySession)
    {
        var admissionService = new Mock<IVaultActiveUseAdmissionService>();
        admissionService
            .Setup(service => service.AcquireAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(Mock.Of<IAsyncDisposable>());

        return new DeskVaultStartupCoordinator(
            securitySession,
            _ => Task.CompletedTask,
            _ => Task.CompletedTask,
            admissionService.Object);
    }

    /// <summary>
    /// Creates a memory stream containing the UTF-8 representation of the supplied content.
    /// </summary>
    /// <param name="content">The text to encode into the stream.</param>
    /// <returns>A memory stream containing the encoded content, positioned at its beginning.</returns>
    private static MemoryStream CreateContentStream(
        string content)
    {
        return new MemoryStream(
            Encoding.UTF8.GetBytes(
                content));
    }

    /// <summary>
    /// Reads all text from a stream after resetting its position to the beginning.
    /// </summary>
    /// <param name="stream">The readable stream whose contents are returned.</param>
    /// <returns>The complete text read from the stream.</returns>
    private static string ReadStream(
        Stream stream)
    {
        stream.Position = 0;

        using var reader =
            new StreamReader(
                stream,
                leaveOpen: true);

        return reader.ReadToEnd();
    }

    /// <summary>
    /// Creates a successful Application processing outcome for presenter tests.
    /// </summary>
    /// <param name="documentId">The identifier of the processed document.</param>
    /// <returns>A successful processing outcome.</returns>
    private static DocumentProcessingOutcome CreateSuccessfulProcessingOutcome(
        Guid documentId)
    {
        return DocumentProcessingOutcomeMapper.FromResult(
            new ProcessDocumentResult(
                ProcessDocumentResultStatus.Success,
                documentId,
                UiMessages.DocumentProcessingCompletedStatus));
    }

    /// <summary>
    /// Creates a document snapshot with explicit processing and KeywordSearch availability.
    /// </summary>
    /// <param name="documentId">The document identifier.</param>
    /// <param name="fileName">The original document filename.</param>
    /// <param name="status">The legacy document status retained by the aggregate.</param>
    /// <param name="processingState">The processing execution state.</param>
    /// <param name="keywordSearchAvailability">The persisted KeywordSearch availability.</param>
    /// <param name="processingGeneration">The current processing generation.</param>
    /// <param name="lastSuccessfulProcessingGeneration">The last successful processing generation.</param>
    /// <returns>A document restored with the supplied authoritative state.</returns>
    private static Document CreateProcessedDocument(
        Guid documentId,
        string fileName,
        DocumentStatus status,
        DocumentProcessingState processingState,
        DocumentKnowledgeAvailabilityState keywordSearchAvailability,
        long processingGeneration,
        long lastSuccessfulProcessingGeneration)
    {
        string? processingRuleVersion =
            lastSuccessfulProcessingGeneration > 0L
                ? "processing-rule-v1"
                : null;

        long? availableProcessingGeneration =
            keywordSearchAvailability is
                DocumentKnowledgeAvailabilityState.Available or
                DocumentKnowledgeAvailabilityState.Stale
                    ? lastSuccessfulProcessingGeneration
                    : null;

        return Document.Restore(
            documentId,
            fileName,
            Path.GetFileNameWithoutExtension(fileName),
            "test-sha256",
            "document.dvault",
            DateTime.UtcNow,
            status,
            processingGeneration,
            lastSuccessfulProcessingGeneration,
            processingRuleVersion,
            DocumentLifecycleState.Active,
            processingState,
            [
                new DocumentKnowledgeAvailability(
                    DocumentKnowledgeRepresentationKind.KeywordSearch,
                    keywordSearchAvailability,
                    availableProcessingGeneration)
            ]);
    }

    /// <summary>
    /// Yields briefly so event-triggered background operations can progress before their effects are asserted.
    /// </summary>
    private static async Task WaitForBackgroundOperationAsync()
    {
        await Task.Delay(100);
    }

    /// <summary>
    /// Supplies supported file extensions for formats that do not provide text extraction.
    /// </summary>
    /// <returns>
    /// Strongly typed theory data containing one row for each supported extension
    /// without text-extraction capability.
    /// </returns>
    public static TheoryData<string> ImportableFormatsWithoutExtractors()
    {
        var theoryData = new TheoryData<string>();

        foreach (string extension in SupportedFileTypes.GetAll())
        {
            DocumentFormatCapability capability =
                SupportedFileTypes.GetForExtension(extension)
                ?? throw new InvalidOperationException(
                    $"No capability declaration exists for '{extension}'.");

            if (capability.TextExtraction
                == DocumentTextExtractionKind.None)
            {
                theoryData.Add(extension);
            }
        }

        return theoryData;
    }
}
