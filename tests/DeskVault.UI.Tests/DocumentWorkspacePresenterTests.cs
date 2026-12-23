using DeskVault.Application.Configurations;
using DeskVault.Application.Documents;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Queries.GetDocument;
using DeskVault.Application.Documents.Queries.OpenDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Authentication;
using DeskVault.Application.Security.AutomaticLock;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Security.Workstation;
using DeskVault.Domain.Documents;
using DeskVault.UI.Presenters;
using DeskVault.UI.Rendering;
using DeskVault.UI.Resources;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Tests.TestDoubles;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using DiagnosticOperationCodes = DeskVault.Shared.Resources.DiagnosticOperationCodes;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies document-workspace presenter behavior across document operations, renderer lifecycle, security-session revisions, automatic locking, and disposal.
/// </summary>
public sealed partial class DocumentWorkspacePresenterTests
{
    /// <summary>
    /// Verifies a newly authenticated session can open a document through a new document-workspace presenter after automatic locking invalidates the previous session.
    /// </summary>
    [Fact]
    public async Task AutomaticLock_WhenSessionIsReauthenticated_AllowsNewDocumentWorkspaceToOpenDocument()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        var session = new ApplicationSecuritySession();

        var workstationReadiness =
            new Mock<IWorkstationSecurityReadiness>();

        workstationReadiness
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new WorkstationSecurityReadinessSnapshot(
                    WorkstationSecurityReadinessState.Ready,
                    revision: 1));

        workstationReadiness
            .Setup(x => x.TryRestoreSessionAvailability(1))
            .Returns(true);

        var authenticationService =
            new ApplicationAuthenticationService(
                new SuccessfulAuthenticationProvider(),
                session,
                workstationReadiness.Object,
                NullLogger<ApplicationAuthenticationService>.Instance);

        var lifecycleService =
            new ApplicationSecuritySessionLifecycleService(
                session,
                authenticationService);

        var timeProvider =
            new AutomaticLockPresentationTimeProvider();

        using var automaticLockService =
            new ApplicationAutomaticLockService(
                session,
                lifecycleService,
                new AutomaticLockSettings(
                    enabled: true,
                    inactivityTimeoutMinutes: 1),
                timeProvider);

        automaticLockService.Start();

        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "automatic-lock-document.csv");

        Mock<IDocumentRepository> repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var firstView =
            new Mock<IDocumentView>();

        firstView
            .Setup(view => view.PostToUi(
                It.IsAny<Action>()))
            .Callback<Action>(action => action());

        firstView
            .Setup(view => view.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var firstDocumentViewer =
            new Mock<IDocumentViewer>();

        DocumentWorkspacePresenter? firstPresenter = null;
        DocumentWorkspacePresenter? secondPresenter = null;

        MemoryStream firstStream = CreateDocumentStream();
        MemoryStream secondStream = CreateDocumentStream();

        try
        {
            // Establish the first authenticated session through the
            // production Application authentication service.
            ApplicationAuthenticationServiceResult initialAuthentication =
                await authenticationService.AuthenticateAsync(
                    cancellationToken);

            Assert.Equal(
                ApplicationAuthenticationServiceResult.Succeeded,
                initialAuthentication);

            ApplicationSecuritySessionSnapshot firstAuthenticatedSnapshot =
                session.CurrentSnapshot;

            Assert.Equal(
                ApplicationSecuritySessionState.Authenticated,
                firstAuthenticatedSnapshot.State);

            // Open the document through a presenter bound to the first
            // authenticated session revision.
            firstPresenter =
                CreatePresenterForSession(
                    firstView,
                    firstDocumentViewer,
                    repository,
                    storageService,
                    session);

            await firstPresenter.OpenAsync(
                documentId,
                firstStream,
                document.FileName,
                cancellationToken);

            Assert.Equal(
                documentId,
                firstPresenter.CurrentDocumentId);

            Assert.True(firstStream.CanRead);

            firstView.Verify(
                view => view.ShowDocumentAsync(
                    firstStream,
                    document.FileName,
                    It.IsAny<CancellationToken>()),
                Times.Once);

            // Expire the first session through the real automatic-lock
            // service and its lifecycle-owned conditional lock operation.
            timeProvider.Advance(TimeSpan.FromMinutes(1));

            automaticLockService.EvaluateInactivity();

            Assert.Equal(
                ApplicationSecuritySessionState.Locked,
                session.CurrentSnapshot.State);

            Assert.False(
                session.CurrentSnapshot.IsProtectedAccessAvailable);

            // The old document workspace must immediately clear its
            // presentation and release the retained document stream.
            Assert.Null(firstPresenter.CurrentDocumentId);
            Assert.False(firstStream.CanRead);

            firstView.Verify(
                view => view.ClearPresentation(),
                Times.Once);

            // Re-authenticate through the production lifecycle service.
            ApplicationAuthenticationServiceResult unlockResult =
                await lifecycleService.UnlockAsync(cancellationToken);

            Assert.Equal(
                ApplicationAuthenticationServiceResult.Succeeded,
                unlockResult);

            ApplicationSecuritySessionSnapshot secondAuthenticatedSnapshot =
                session.CurrentSnapshot;

            Assert.Equal(
                ApplicationSecuritySessionState.Authenticated,
                secondAuthenticatedSnapshot.State);

            Assert.True(
                secondAuthenticatedSnapshot.IsProtectedAccessAvailable);

            Assert.True(
                secondAuthenticatedSnapshot.Revision >
                firstAuthenticatedSnapshot.Revision);

            // A presenter permanently bound to the first revision must
            // not regain access merely because authentication succeeded.
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => firstPresenter.OpenAsync(
                    documentId,
                    CreateDocumentStream(),
                    document.FileName,
                    cancellationToken));

            Assert.Null(firstPresenter.CurrentDocumentId);

            // A fresh document workspace bound to the new authenticated
            // revision must be able to open the same document.
            var secondView =
                new Mock<IDocumentView>();

            secondView
                .Setup(view => view.PostToUi(
                    It.IsAny<Action>()))
                .Callback<Action>(action => action());

            secondView
                .Setup(view => view.ShowDocumentAsync(
                    It.IsAny<Stream>(),
                    document.FileName,
                    It.IsAny<CancellationToken>()))
                .Returns(Task.CompletedTask);

            var secondDocumentViewer =
                new Mock<IDocumentViewer>();

            secondPresenter =
                CreatePresenterForSession(
                    secondView,
                    secondDocumentViewer,
                    repository,
                    storageService,
                    session);

            await secondPresenter.OpenAsync(
                documentId,
                secondStream,
                document.FileName,
                cancellationToken);

            // Assert
            Assert.Equal(
                documentId,
                secondPresenter.CurrentDocumentId);

            Assert.True(secondStream.CanRead);

            secondView.Verify(
                view => view.ShowDocumentAsync(
                    secondStream,
                    document.FileName,
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            secondPresenter?.Dispose();
            firstPresenter?.Dispose();

            automaticLockService.Stop();
        }
    }
    /// <summary>
    /// Verifies opening a supported document presents the document through the view and establishes the current document state.
    /// </summary>
    [Fact]
    public async Task OpenAsync_SupportedDocument_ShowsDocument()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        var repository =
            CreateRepository(
                document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        using var stream =
            CreateDocumentStream();

        await presenter.OpenAsync(documentId, stream, document.FileName, TestContext.Current.CancellationToken);

        view.Verify(
            x => x.ShowDocumentAsync(
                stream,
                document.FileName,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies opening a document without an in-app renderer presents the unsupported-preview state.
    /// </summary>
    [Fact]
    public async Task OpenAsync_UnsupportedDocument_ShowsUnsupportedPreview()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.pdf");

        var repository =
            CreateRepository(
                document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        view
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new DocumentContentRendererNotFoundException(
                    document.FileName));

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        using var stream =
            CreateDocumentStream();

        await presenter.OpenAsync(documentId, stream, document.FileName, TestContext.Current.CancellationToken);

        view.Verify(
            x => x.ShowUnsupportedPreview(
                UiMessages.UnsupportedDocumentPreviewMessage),
            Times.Once);
    }

    /// <summary>
    /// Verifies cancellation of a document-opening operation propagates to the caller.
    /// </summary>
    [Fact]
    public async Task OpenAsync_Cancellation_PropagatesCancellation()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        var repository =
            CreateRepository(
                document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        using var cancellationTokenSource =
            new CancellationTokenSource();

        CancellationToken cancellationToken =
            cancellationTokenSource.Token;

        view
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                cancellationToken))
            .ThrowsAsync(
                new OperationCanceledException(
                    cancellationToken));

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        using var stream =
            CreateDocumentStream();

        cancellationTokenSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () =>
                presenter.OpenAsync(
                    documentId,
                    stream,
                    document.FileName,
                    cancellationToken));
    }

    /// <summary>
    /// Verifies cancellation during renderer execution propagates without presenting an error message.
    /// </summary>
    [Fact]
    public async Task OpenAsync_CancelledDuringRendering_PropagatesWithoutFailureUi()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        var repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        using var cancellationTokenSource =
            new CancellationTokenSource();

        var renderingStarted =
            new TaskCompletionSource<CancellationToken>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        view
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns((
                Stream documentStream,
                string fileName,
                CancellationToken renderingToken) =>
            {
                renderingStarted.TrySetResult(renderingToken);

                return Task.Delay(
                    Timeout.Infinite,
                    renderingToken);
            });

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        using var stream =
            CreateDocumentStream();

        Task openTask =
            presenter.OpenAsync(
                documentId,
                stream,
                document.FileName,
                cancellationTokenSource.Token);

        CancellationToken renderingToken =
            await renderingStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        Assert.True(stream.CanRead);
        Assert.True(renderingToken.CanBeCanceled);

        cancellationTokenSource.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => openTask);

        Assert.False(stream.CanRead);
        Assert.Null(presenter.CurrentDocumentId);
        Assert.Null(presenter.CurrentDocumentDisplayName);

        view.Verify(
            x => x.ShowUnsupportedPreview(
                It.IsAny<string>()),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>()),
            Times.Never);

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        presenter.Dispose();
    }

    /// <summary>
    /// Verifies an unexpected renderer failure is presented through the document view error boundary.
    /// </summary>
    [Fact]
    public async Task OpenAsync_UnexpectedRendererFailure_ShowsError()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        var repository =
            CreateRepository(
                document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        view
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new IOException(
                    "PBI232_DOCUMENT_WORKSPACE_OPEN_SENTINEL"));

        var documentViewer =
            new Mock<IDocumentViewer>();

        var logger = new RecordingLogger<DocumentWorkspacePresenter>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                logger);

        using var stream =
            CreateDocumentStream();

        await presenter.OpenAsync(documentId, stream, document.FileName, TestContext.Current.CancellationToken);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToOpenDocument,
                UiMessages.DeskVaultTitle),
            Times.Once);

        AssertSafeFailureLog(
            logger,
            DiagnosticOperationCodes.DocumentWorkspaceOpenFailure,
            LogMessages.DocumentWorkspaceOpenFailed,
            "PBI232_DOCUMENT_WORKSPACE_OPEN_SENTINEL");
    }

    /// <summary>
    /// Verifies a renderer-raised NotSupportedException is handled as a rendering failure and presented as an error.
    /// </summary>
    [Fact]
    public async Task OpenAsync_RendererThrowsNotSupportedException_ShowsError()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        const string sensitiveMarker =
            "PBI159_RENDERER_NOT_SUPPORTED_SENTINEL";

        var repository =
            CreateRepository(
                document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        view
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new NotSupportedException(
                    sensitiveMarker));

        var documentViewer =
            new Mock<IDocumentViewer>();

        var logger =
            new RecordingLogger<DocumentWorkspacePresenter>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                logger);

        using var stream =
            CreateDocumentStream();

        await presenter.OpenAsync(
            documentId,
            stream,
            document.FileName,
            TestContext.Current.CancellationToken);

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToOpenDocument,
                UiMessages.DeskVaultTitle),
            Times.Once);

        view.Verify(
            x => x.ShowUnsupportedPreview(
                It.IsAny<string>()),
            Times.Never);

        AssertSafeFailureLog(
            logger,
            DiagnosticOperationCodes.DocumentWorkspaceOpenFailure,
            LogMessages.DocumentWorkspaceOpenFailed,
            sensitiveMarker,
            typeof(NotSupportedException));
    }

    /// <summary>
    /// Verifies a renderer failure arriving after an operation is superseded does not produce stale error presentation.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenSupersededDuringRendering_SuppressesLateRendererFailure()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        var repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var firstRenderingStarted =
            new TaskCompletionSource<CancellationToken>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var firstRenderingCompletion =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        using var firstStream =
            CreateDocumentStream();

        using var secondStream =
            CreateDocumentStream();

        view
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns((
                Stream documentStream,
                string requestedFileName,
                CancellationToken cancellationToken) =>
            {
                if (ReferenceEquals(documentStream, firstStream))
                {
                    firstRenderingStarted.TrySetResult(
                        cancellationToken);

                    return firstRenderingCompletion.Task;
                }

                return Task.CompletedTask;
            });

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        Task firstOpenTask =
            presenter.OpenAsync(
                documentId,
                firstStream,
                document.FileName,
                TestContext.Current.CancellationToken);

        CancellationToken firstRenderingToken =
            await firstRenderingStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        Assert.True(firstStream.CanRead);

        // Starting another open supersedes and cancels the first operation.
        await presenter.OpenAsync(
            documentId,
            secondStream,
            document.FileName,
            TestContext.Current.CancellationToken);

        Assert.True(firstRenderingToken.IsCancellationRequested);

        // The renderer still holds its borrow until its pending task completes.
        Assert.True(firstStream.CanRead);
        Assert.True(secondStream.CanRead);

        // Simulate a renderer that ignores cancellation and fails late.
        firstRenderingCompletion.SetException(
            new NotSupportedException(
                "PBI159_SUPERSEDED_RENDERER_FAILURE_SENTINEL"));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => firstOpenTask);

        // The open operation has now released its renderer borrow.
        Assert.False(firstStream.CanRead);

        view.Verify(
            x => x.ShowUnsupportedPreview(
                It.IsAny<string>()),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>()),
            Times.Never);

        // The stale operation must not clear or dispose the newer document.
        Assert.Equal(
            documentId,
            presenter.CurrentDocumentId);

        Assert.True(secondStream.CanRead);

        presenter.Dispose();

        Assert.False(secondStream.CanRead);
    }

    /// <summary>
    /// Verifies external viewing uses a reset document stream and opens the currently selected document.
    /// </summary>
    [Fact]
    public async Task OpenExternally_WithCurrentDocument_ResetsStreamAndOpensDocument()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        var repository =
            CreateRepository(
                document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        using var stream =
            CreateDocumentStream();

        await presenter.OpenAsync(documentId, stream, document.FileName, TestContext.Current.CancellationToken);

        stream.Position =
            stream.Length;

        view.Raise(
            x => x.OpenExternallyRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        Assert.Equal(
            0,
            stream.Position);

        documentViewer.Verify(
            x => x.OpenAsync(
                stream,
                document.FileName,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies an HTML document remains eligible for external viewing without losing its in-app preview availability.
    /// </summary>
    [Theory]
    [InlineData("document.html")]
    [InlineData("document.htm")]
    public async Task OpenExternally_HtmlDocument_RemainsAvailableWithInAppPreview(
        string fileName)
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                fileName);

        var repository =
            CreateRepository(
                document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        view
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        using var stream =
            CreateDocumentStream();

        await presenter.OpenAsync(
            documentId,
            stream,
            document.FileName,
            TestContext.Current.CancellationToken);

        view.Verify(
            x => x.ShowDocumentAsync(
                stream,
                document.FileName,
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.ShowUnsupportedPreview(
                UiMessages.UnsupportedDocumentPreviewMessage),
            Times.Never);

        DocumentFormatCapability capability =
            SupportedFileTypes.GetForExtension(
                Path.GetExtension(fileName))
            ?? throw new InvalidOperationException(
                $"No capability declaration exists for '{fileName}'.");

        Assert.Equal(
            DocumentTextExtractionKind.None,
            capability.TextExtraction);

        Assert.Equal(
            DocumentInAppPreviewKind.Html,
            capability.InAppPreview);

        Assert.True(capability.SupportsInAppPreview);
        Assert.False(capability.SupportsExternalViewFallback);

        stream.Position =
            stream.Length;

        view.Raise(
            x => x.OpenExternallyRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        Assert.Equal(
            0,
            stream.Position);

        documentViewer.Verify(
            x => x.OpenAsync(
                stream,
                document.FileName,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies an external-open request without a current document does not invoke the document viewer.
    /// </summary>
    [Fact]
    public async Task OpenExternally_WithoutCurrentDocument_DoesNothing()
    {
        var repository =
            new Mock<IDocumentRepository>();

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        _ =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        view.Raise(
            x => x.OpenExternallyRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        documentViewer.Verify(
            x => x.OpenAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies a document-viewer failure is presented through the document view error boundary.
    /// </summary>
    [Fact]
    public async Task OpenExternally_WhenViewerFails_ShowsError()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        var repository =
            CreateRepository(
                document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        documentViewer
            .Setup(x => x.OpenAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new IOException(
                    "PBI232_DOCUMENT_WORKSPACE_EXTERNAL_OPEN_SENTINEL"));

        var logger = new RecordingLogger<DocumentWorkspacePresenter>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                logger);

        using var stream =
            CreateDocumentStream();

        await presenter.OpenAsync(documentId, stream, document.FileName, TestContext.Current.CancellationToken);

        view.Raise(
            x => x.OpenExternallyRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToOpenDocument,
                UiMessages.OpenDocumentTitle),
            Times.Once);

        AssertSafeFailureLog(
            logger,
            DiagnosticOperationCodes.DocumentWorkspaceOpenExternallyFailure,
            LogMessages.DocumentWorkspaceOpenExternallyFailed,
            "PBI232_DOCUMENT_WORKSPACE_EXTERNAL_OPEN_SENTINEL");
    }

    /// <summary>
    /// Verifies cancelling the removal confirmation leaves the current document and its resources unchanged.
    /// </summary>
    [Fact]
    public async Task RemoveDocument_WhenUserCancels_DoesNothing()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        var repository =
            CreateRepository(
                document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        view
            .Setup(x => x.ConfirmRemoval(
                document.FileName))
            .Returns(false);

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        using var stream =
            CreateDocumentStream();

        await presenter.OpenAsync(documentId, stream, document.FileName, TestContext.Current.CancellationToken);

        view.Raise(
            x => x.RemoveDocumentRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        view.Verify(
            x => x.ConfirmRemoval(
                document.FileName),
            Times.Once);

        storageService.Verify(
            x => x.DeleteAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        repository.Verify(
            x => x.DeleteAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

    }

    /// <summary>
    /// Verifies successful document removal releases the retained document stream and raises the document-removed event.
    /// </summary>
    [Fact]
    public async Task RemoveDocument_Success_DisposesStreamAndRaisesEvent()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        var repository =
            CreateRepository(
                document);

        repository
            .Setup(x => x.DeleteAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var storageService =
            new Mock<IStorageService>();

        storageService
            .Setup(x => x.DeleteAsync(
                document.Id,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var view =
            new Mock<IDocumentView>();

        view
            .Setup(x => x.ConfirmRemoval(
                document.FileName))
            .Returns(true);

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        bool documentRemovedRaised =
            false;

        presenter.DocumentRemoved +=
            (_, _) =>
            {
                documentRemovedRaised = true;
            };

        var stream =
            CreateDocumentStream();

        await presenter.OpenAsync(documentId, stream, document.FileName, TestContext.Current.CancellationToken);

        view.Raise(
            x => x.RemoveDocumentRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        Assert.False(
            stream.CanRead);

        storageService.Verify(
            x => x.DeleteAsync(
                document.Id,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.DeleteAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        Assert.True(
            documentRemovedRaised);
    }

    /// <summary>
    /// Verifies disposing the presenter during removal suppresses the document-removed event.
    /// </summary>
    [Fact]
    public async Task RemoveDocument_WhenDisposedDuringRemoval_DoesNotRaiseDocumentRemoved()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(documentId, "document.csv");

        var repository =
            CreateRepository(document);

        var deleteStarted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var deleteRelease =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        repository
            .Setup(x => x.DeleteAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>(
                (_, _) => deleteStarted.TrySetResult(true))
            .Returns(deleteRelease.Task);

        var storageService =
            new Mock<IStorageService>();

        storageService
            .Setup(x => x.DeleteAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var view =
            new Mock<IDocumentView>();

        view
            .Setup(x => x.ConfirmRemoval(document.FileName))
            .Returns(true);

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        int documentRemovedCount = 0;

        presenter.DocumentRemoved +=
            (_, _) => documentRemovedCount++;

        MemoryStream stream = CreateDocumentStream();

        await presenter.OpenAsync(
            documentId,
            stream,
            document.FileName,
            TestContext.Current.CancellationToken);

        view.Raise(
            x => x.RemoveDocumentRequested += null,
            EventArgs.Empty);

        await deleteStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        presenter.Dispose();

        Assert.False(stream.CanRead);

        deleteRelease.TrySetResult();

        await Task.Delay(
            100,
            TestContext.Current.CancellationToken);

        Assert.Equal(0, documentRemovedCount);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies a removal failure arriving after presenter disposal does not display stale error UI.
    /// </summary>
    [Fact]
    public async Task RemoveDocument_WhenDisposedDuringRemovalFailure_DoesNotShowError()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(documentId, "document.csv");

        var repository =
            CreateRepository(document);

        var removalLookupStarted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var removalLookup =
            new TaskCompletionSource<Document?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        view
            .Setup(x => x.ConfirmRemoval(document.FileName))
            .Returns(true);

        var documentViewer =
            new Mock<IDocumentViewer>();

        var logger =
            new RecordingLogger<DocumentWorkspacePresenter>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                logger);

        using var stream = CreateDocumentStream();

        await presenter.OpenAsync(
            documentId,
            stream,
            document.FileName,
            TestContext.Current.CancellationToken);

        // Replace the repository response for the subsequent removal operation.
        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>(
                (_, _) => removalLookupStarted.TrySetResult(true))
            .Returns(removalLookup.Task);

        view.Raise(
            x => x.RemoveDocumentRequested += null,
            EventArgs.Empty);

        await removalLookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        presenter.Dispose();

        Assert.False(stream.CanRead);

        removalLookup.TrySetException(
            new InvalidOperationException(
                "PBI320_DOCUMENT_REMOVE_AFTER_DISPOSE_SENTINEL"));

        await Task.Delay(
            100,
            TestContext.Current.CancellationToken);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);

        storageService.Verify(
            x => x.DeleteAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Never);

        Assert.DoesNotContain(
            logger.Entries,
            entry => entry.Level == LogLevel.Error);
    }

    /// <summary>
    /// Verifies a storage deletion failure is presented as a document-removal error.
    /// </summary>
    [Fact]
    public async Task RemoveDocument_StorageDeletionFails_ShowsError()
    {
        // Arrange
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        var repository =
            CreateRepository(
                document);

        var storageService =
            new Mock<IStorageService>();

        storageService
            .Setup(x => x.DeleteAsync(
                document.Id,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(
                new IOException(
                    "Storage deletion failed."));

        var view =
            new Mock<IDocumentView>();

        view
            .Setup(x => x.ConfirmRemoval(
                document.FileName))
            .Returns(true);

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        using var stream =
            CreateDocumentStream();

        await presenter.OpenAsync(documentId, stream, document.FileName, TestContext.Current.CancellationToken);

        // Act
        view.Raise(
            x => x.RemoveDocumentRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        // Assert
        view.Verify(
            x => x.ShowError(
                "The document could not be removed because its stored artifact could not be deleted.",
                UiMessages.RemoveFailedTitle),
            Times.Once);

        storageService.Verify(
            x => x.DeleteAsync(
                document.Id,
                It.IsAny<CancellationToken>()),
            Times.Once);

        repository.Verify(
            x => x.DeleteAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

    }

    /// <summary>
    /// Verifies an exception from removal confirmation produces a safe diagnostic and an error presentation.
    /// </summary>
    [Fact]
    public async Task RemoveDocument_WhenConfirmationThrows_LogsSafeFailureAndShowsError()
    {
        Guid documentId = Guid.NewGuid();
        Document document = CreateDocument(documentId, "document.csv");

        var repository = CreateRepository(document);
        var storageService = new Mock<IStorageService>();
        var view = new Mock<IDocumentView>();

        const string sentinel = "PBI232_DOCUMENT_WORKSPACE_REMOVE_SENTINEL";

        view
            .Setup(x => x.ConfirmRemoval(document.FileName))
            .Throws(new IOException(sentinel));

        var documentViewer = new Mock<IDocumentViewer>();
        var logger = new RecordingLogger<DocumentWorkspacePresenter>();

        var presenter = CreatePresenter(
            view,
            documentViewer,
            repository,
            storageService,
            logger);

        using var stream = CreateDocumentStream();

        await presenter.OpenAsync(
            documentId,
            stream,
            document.FileName,
            TestContext.Current.CancellationToken);

        view.Raise(
            x => x.RemoveDocumentRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        view.Verify(
            x => x.ShowError(
                UiMessages.UnableToRemoveDocument,
                UiMessages.DeskVaultTitle),
            Times.Once);

        AssertSafeFailureLog(
            logger,
            DiagnosticOperationCodes.DocumentWorkspaceRemovalConfirmationFailure,
            LogMessages.DocumentWorkspaceRemovalConfirmationFailed,
            sentinel);

        storageService.Verify(
            x => x.DeleteAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies document information is displayed when a current document is available.
    /// </summary>
    [Fact]
    public async Task DocumentInformation_WithCurrentDocument_ShowsInformation()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        Document document =
            Document.Restore(
                documentId,
                "Report.CSV",
                "Report",
                "test-sha256",
                Path.Combine("Data", documentId.ToString(), "Report.CSV"),
                DateTime.UtcNow,
                DocumentStatus.Failed,
                2L,
                1L,
                "processing-rule-v1",
                DocumentLifecycleState.Active,
                DocumentProcessingState.Failed,
                [
                    new DocumentKnowledgeAvailability(
                        DocumentKnowledgeRepresentationKind.KeywordSearch,
                        DocumentKnowledgeAvailabilityState.Available,
                        1L)
                ]);

        var repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        using var stream =
            CreateDocumentStream();

        // Act
        await presenter.OpenAsync(
            documentId,
            stream,
            document.FileName,
            TestContext.Current.CancellationToken);

        view.Raise(
            x => x.DocumentInformationRequested += null,
            EventArgs.Empty);

        // Assert
        view.Verify(
            x => x.ShowDocumentInformation(
                document.DisplayName,
                document.FileName,
                "CSV",
                document.ImportedAt,
                "Failed",
                "Available",
                document.Sha256Hash),
            Times.Once);
    }

    /// <summary>
    /// Verifies a document-information request without a current document does not display a dialog.
    /// </summary>
    [Fact]
    public async Task DocumentInformation_WithoutCurrentDocument_DoesNothing()
    {
        var repository =
            new Mock<IDocumentRepository>();

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        _ =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        view.Raise(
            x => x.DocumentInformationRequested += null,
            EventArgs.Empty);

        view.Verify(
            x => x.ShowDocumentInformation(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<DateTime>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies retained document metadata is not exposed when the security-session revision changes without a state-change notification.
    /// </summary>
    [Fact]
    public async Task DocumentInformation_AfterSessionRevisionChangesWithoutNotification_DoesNotExposeRetainedMetadata()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(documentId, "document.csv");

        var repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                applicationSecuritySession: securitySession);

        var stream =
            CreateDocumentStream();

        await presenter.OpenAsync(
            documentId,
            stream,
            document.FileName,
            TestContext.Current.CancellationToken);

        Assert.Equal(documentId, presenter.CurrentDocumentId);
        Assert.Equal(document.DisplayName, presenter.CurrentDocumentDisplayName);
        Assert.Equal(document.FileName, presenter.CurrentDocumentFileName);

        // Lock and reauthenticate without delivering state notifications.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                2);

        Assert.Null(presenter.CurrentDocumentId);
        Assert.Null(presenter.CurrentDocumentDisplayName);
        Assert.Null(presenter.CurrentDocumentFileName);

        view.Raise(
            x => x.DocumentInformationRequested += null,
            EventArgs.Empty);

        view.Verify(
            x => x.ShowDocumentInformation(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<DateTime>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);

        presenter.Dispose();

        Assert.False(stream.CanRead);
    }

    /// <summary>
    /// Verifies disposing the presenter clears the document presentation and releases its retained stream.
    /// </summary>
    [Fact]
    public async Task Dispose_ClearsCurrentDocumentPresentationAndDisposesStream()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(documentId, "document.csv");

        var repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        var stream =
            CreateDocumentStream();

        await presenter.OpenAsync(
            documentId,
            stream,
            document.FileName,
            TestContext.Current.CancellationToken);

        Assert.Equal(documentId, presenter.CurrentDocumentId);
        Assert.Equal(document.DisplayName, presenter.CurrentDocumentDisplayName);
        Assert.True(stream.CanRead);

        presenter.Dispose();
        presenter.Dispose();

        Assert.Null(presenter.CurrentDocumentId);
        Assert.Null(presenter.CurrentDocumentDisplayName);
        Assert.Null(presenter.CurrentDocumentFileName);
        Assert.False(stream.CanRead);

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);
    }

    /// <summary>
    /// Creates a document repository mock that returns the supplied document for its identity.
    /// </summary>
    /// <param name="document">The document returned by the repository mock.</param>
    /// <returns>A repository mock configured for the supplied document.</returns>
    private static Mock<IDocumentRepository> CreateRepository(
        Document document)
    {
        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetByIdAsync(
                document.Id,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        return repository;
    }

    /// <summary>
    /// Verifies that a failure log contains the approved diagnostic information without exposing sensitive values.
    /// </summary>
    /// <param name="logger">The logger containing the recorded diagnostic entries.</param>
    /// <param name="operationCode">The expected diagnostic operation code.</param>
    /// <param name="safeMessage">The expected safe message.</param>
    /// <param name="sensitiveMarker">A value that must not appear in the log message or properties.</param>
    /// <param name="expectedExceptionType">The expected exception type, defaulting to <see cref="IOException"/>.</param>
    private static void AssertSafeFailureLog(
        RecordingLogger<DocumentWorkspacePresenter> logger,
        string operationCode,
        string safeMessage,
        string sensitiveMarker,
        Type? expectedExceptionType = null)
    {
        expectedExceptionType ??= typeof(IOException);

        RecordedLogEntry entry = Assert.Single(
            logger.Entries,
            item => item.Level == LogLevel.Error);

        Assert.Contains(safeMessage, entry.Message);
        Assert.Contains($"OperationCode={operationCode}", entry.Message);
        Assert.Contains($"FailureType={expectedExceptionType.Name}", entry.Message);

        Assert.Equal(
            operationCode,
            Assert.IsType<string>(entry.Properties["OperationCode"]));

        Assert.Equal(
            expectedExceptionType.Name,
            Assert.IsType<string>(entry.Properties["FailureType"]));

        Assert.Null(entry.Exception);
        Assert.DoesNotContain(sensitiveMarker, entry.Message);

        foreach (object? propertyValue in entry.Properties.Values)
        {
            Assert.DoesNotContain(
                sensitiveMarker,
                propertyValue?.ToString() ?? string.Empty);
        }
    }

    /// <summary>
    /// Verifies disposal during document lookup cancels the pending open and prevents a late result from reaching the view.
    /// </summary>
    [Fact]
    public async Task Dispose_DuringDocumentLookup_CancelsOpenAndSuppressesLatePresentation()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        var repository =
            new Mock<IDocumentRepository>();

        var lookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var lookupCompletion =
            new TaskCompletionSource<Document?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        CancellationToken lookupToken = default;

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>(
                (_, cancellationToken) =>
                {
                    lookupToken = cancellationToken;
                    lookupStarted.TrySetResult();
                })
            .Returns(
                (Guid _, CancellationToken _) =>
                    lookupCompletion.Task);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        var stream =
            CreateDocumentStream();

        Task openTask =
            presenter.OpenAsync(
                documentId,
                stream,
                document.FileName,
                TestContext.Current.CancellationToken);

        await lookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        presenter.Dispose();

        Assert.True(lookupToken.IsCancellationRequested);

        lookupCompletion.SetResult(document);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => openTask);

        Assert.False(stream.CanRead);

        view.Verify(
            x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);
    }

    /// <summary>
    /// Verifies disposal during metadata lookup releases the stream acquired for the pending document operation.
    /// </summary>
    [Fact]
    public async Task Dispose_DuringMetadataLookupAfterStreamAcquisition_DisposesStreamImmediately()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(documentId, "document.csv");

        var repository =
            new Mock<IDocumentRepository>();

        var metadataLookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var metadataLookupCompletion =
            new TaskCompletionSource<Document?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        int lookupCount = 0;

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>(
                (_, _) =>
                {
                    if (Interlocked.Increment(ref lookupCount) == 2)
                    {
                        metadataLookupStarted.TrySetResult();
                    }
                })
            .Returns(
                (Guid _, CancellationToken _) =>
                    Volatile.Read(ref lookupCount) == 1
                        ? Task.FromResult<Document?>(document)
                        : metadataLookupCompletion.Task);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var documentReader =
            new Mock<IDocumentReader>();

        var stream =
            CreateDocumentStream();

        documentReader
            .Setup(x => x.OpenReadAsync(
                documentId,
                document.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(stream);

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                documentReader: documentReader);

        Task openTask =
            presenter.OpenAsync(
                documentId,
                TestContext.Current.CancellationToken);

        await metadataLookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // The stream has been acquired, but metadata lookup is still pending.
        Assert.True(stream.CanRead);

        presenter.Dispose();

        // Capture whether disposal released the stream before metadata lookup completes.
        bool streamWasDisposedImmediately =
            !stream.CanRead;

        // Complete the deliberately delayed lookup so the operation can settle.
        metadataLookupCompletion.SetResult(document);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => openTask);

        Assert.True(
            streamWasDisposedImmediately,
            "The acquired document stream must be disposed immediately when the presenter is disposed.");

        Assert.False(stream.CanRead);

        view.Verify(
            x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);
    }

    /// <summary>
    /// Verifies disposal during rendering suppresses a late renderer-resolution failure from reaching the view.
    /// </summary>
    [Fact]
    public async Task Dispose_DuringRendering_SuppressesLateResolverMiss()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(documentId, "document.csv");

        var repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var renderingStarted =
            new TaskCompletionSource<CancellationToken>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var renderingCompletion =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        view
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns((
                Stream _,
                string _,
                CancellationToken token) =>
            {
                renderingStarted.TrySetResult(token);

                return renderingCompletion.Task;
            });

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService);

        var stream =
            CreateDocumentStream();

        Task openTask =
            presenter.OpenAsync(
                documentId,
                stream,
                document.FileName,
                TestContext.Current.CancellationToken);

        CancellationToken renderingToken =
            await renderingStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        Assert.True(stream.CanRead);

        presenter.Dispose();

        Assert.True(renderingToken.IsCancellationRequested);

        // The presenter still owns the source stream while the
        // asynchronous rendering operation is outstanding.
        Assert.True(
            stream.CanRead,
            "The source stream must remain available until the rendering operation releases its borrow.");

        renderingCompletion.SetException(
            new DocumentContentRendererNotFoundException(
                document.FileName));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => openTask);

        // The renderer has completed. The disposed presenter can now
        // release its source stream.
        Assert.False(stream.CanRead);

        Assert.Null(presenter.CurrentDocumentId);
        Assert.Null(presenter.CurrentDocumentDisplayName);

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        view.Verify(
            x => x.ShowUnsupportedPreview(It.IsAny<string>()),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies a rendering result from an earlier security-session revision is rejected after locking and reauthentication.
    /// </summary>
    [Fact]
    public async Task OpenAsync_LockAndReauthenticationDuringRendering_RejectsStaleResult()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(documentId, "document.csv");

        var repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var renderingStarted =
            new TaskCompletionSource<CancellationToken>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var renderingCompletion =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        view
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns((
                Stream _,
                string _,
                CancellationToken token) =>
            {
                renderingStarted.TrySetResult(token);

                // Deliberately ignore cancellation and complete normally later.
                return renderingCompletion.Task;
            });

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                applicationSecuritySession: securitySession);

        var stream =
            CreateDocumentStream();

        Task openTask =
            presenter.OpenAsync(
                documentId,
                stream,
                document.FileName,
                TestContext.Current.CancellationToken);

        CancellationToken renderingToken =
            await renderingStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Lock the session while rendering is in progress.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        Assert.True(renderingToken.IsCancellationRequested);

        // Re-authenticate before the previous renderer completes.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                2);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        renderingCompletion.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => openTask);

        Assert.Null(presenter.CurrentDocumentId);
        Assert.Null(presenter.CurrentDocumentDisplayName);
        Assert.False(stream.CanRead);

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        view.Verify(
            x => x.ShowUnsupportedPreview(It.IsAny<string>()),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies a late renderer-resolution failure is suppressed when the security session is locked during rendering.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenSessionIsLockedDuringRendering_SuppressesLateResolverMiss()
    {
        Guid documentId =
            Guid.NewGuid();

        Document document =
            CreateDocument(
                documentId,
                "document.csv");

        var repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var renderingStarted =
            new TaskCompletionSource<CancellationToken>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var renderingCompletion =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        view
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns((
                Stream documentStream,
                string fileName,
                CancellationToken cancellationToken) =>
            {
                renderingStarted.TrySetResult(
                    cancellationToken);

                // Deliberately ignore cancellation and fail later.
                return renderingCompletion.Task;
            });

        // Execute session-revocation cleanup synchronously in this test.
        view
            .Setup(x => x.PostToUi(It.IsAny<Action>()))
            .Callback<Action>(action => action());

        var documentViewer =
            new Mock<IDocumentViewer>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                applicationSecuritySession: securitySession);

        var stream =
            CreateDocumentStream();

        Task openTask =
            presenter.OpenAsync(
                documentId,
                stream,
                document.FileName,
                TestContext.Current.CancellationToken);

        CancellationToken renderingToken =
            await renderingStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Withdraw protected access while rendering is pending.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        Assert.True(renderingToken.IsCancellationRequested);

        // Session revocation requests release, but the pending renderer
        // retains its borrow until the rendering operation completes.
        Assert.True(stream.CanRead);

        // Simulate a resolver miss arriving after session invalidation.
        renderingCompletion.SetException(
            new DocumentContentRendererNotFoundException(
                document.FileName));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => openTask);

        // The open operation has now released its renderer borrow.
        Assert.False(stream.CanRead);

        view.Verify(
            x => x.ShowUnsupportedPreview(
                It.IsAny<string>()),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>()),
            Times.Never);

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        Assert.Null(presenter.CurrentDocumentId);
        Assert.Null(presenter.CurrentDocumentDisplayName);

        presenter.Dispose();
    }

    /// <summary>
    /// Verifies an open operation rejects results from an outdated security-session revision even before its state-change notification is delivered.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenRevisionAdvancesBeforeStateChangeNotification_RejectsStaleResult()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(documentId, "document.csv");

        var repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var renderingStarted =
            new TaskCompletionSource<CancellationToken>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var renderingCompletion =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        view
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns((
                Stream _,
                string _,
                CancellationToken token) =>
            {
                renderingStarted.TrySetResult(token);

                // Deliberately ignore cancellation and complete normally later.
                return renderingCompletion.Task;
            });

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                applicationSecuritySession: securitySession);

        var stream =
            CreateDocumentStream();

        Task openTask =
            presenter.OpenAsync(
                documentId,
                stream,
                document.FileName,
                TestContext.Current.CancellationToken);

        CancellationToken renderingToken =
            await renderingStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Advance the authoritative session through lock and reauthentication.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                2);

        // Deliberately do not raise StateChanged.
        // The presenter must rely on the authoritative CurrentSnapshot as well.
        Assert.False(renderingToken.IsCancellationRequested);

        renderingCompletion.SetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => openTask);

        Assert.Null(presenter.CurrentDocumentId);
        Assert.Null(presenter.CurrentDocumentDisplayName);
        Assert.False(stream.CanRead);

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        view.Verify(
            x => x.ShowUnsupportedPreview(It.IsAny<string>()),
            Times.Never);

        view.Verify(
            x => x.ShowError(
                It.IsAny<string>(),
                It.IsAny<string>()),
            Times.Never);

        presenter.Dispose();
    }

    /// <summary>
    /// Verifies a document stream supplied after the session is locked is disposed without beginning document access.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenSessionIsLockedBeforeOperationBegins_DisposesIncomingStream()
    {
        Guid documentId = Guid.NewGuid();

        var repository =
            new Mock<IDocumentRepository>();

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Locked,
                    1));

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                applicationSecuritySession: securitySession);

        var stream =
            CreateDocumentStream();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => presenter.OpenAsync(
                documentId,
                stream,
                "document.csv",
                TestContext.Current.CancellationToken));

        Assert.False(stream.CanRead);

        repository.Verify(
            x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Never);

        view.Verify(
            x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        presenter.Dispose();
    }

    /// <summary>
    /// Verifies external document viewing is rejected when the security-session revision changes without a state-change notification.
    /// </summary>
    [Fact]
    public async Task OpenExternally_AfterSessionRevisionChangesWithoutNotification_DoesNotOpenDocument()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(documentId, "document.csv");

        var repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                applicationSecuritySession: securitySession);

        var stream = CreateDocumentStream();

        await presenter.OpenAsync(
            documentId,
            stream,
            document.FileName,
            TestContext.Current.CancellationToken);

        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                2);

        view.Raise(
            x => x.OpenExternallyRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        documentViewer.Verify(
            x => x.OpenAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>()),
            Times.Never);

        Assert.False(stream.CanRead);

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        presenter.Dispose();
    }

    /// <summary>
    /// Verifies document removal does not request confirmation when the security-session revision is no longer current.
    /// </summary>
    [Fact]
    public async Task RemoveDocument_AfterSessionRevisionChangesWithoutNotification_DoesNotRequestConfirmation()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(documentId, "document.csv");

        var repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                applicationSecuritySession: securitySession);

        var stream = CreateDocumentStream();

        await presenter.OpenAsync(
            documentId,
            stream,
            document.FileName,
            TestContext.Current.CancellationToken);

        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                2);

        view.Raise(
            x => x.RemoveDocumentRequested += null,
            EventArgs.Empty);

        await WaitForBackgroundOperationAsync();

        view.Verify(
            x => x.ConfirmRemoval(It.IsAny<string>()),
            Times.Never);

        storageService.Verify(
            x => x.DeleteAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        repository.Verify(
            x => x.DeleteAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        Assert.False(stream.CanRead);

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        presenter.Dispose();
    }

    /// <summary>
    /// Verifies locking the session during metadata lookup releases the stream already acquired for the pending operation.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenSessionIsLockedDuringMetadataLookupAfterStreamAcquisition_DisposesPendingStream()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(documentId, "document.csv");

        var repository =
            new Mock<IDocumentRepository>();

        var metadataLookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var metadataLookupCompletion =
            new TaskCompletionSource<Document?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        int lookupCount = 0;
        CancellationToken metadataLookupToken = default;

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken token) =>
            {
                int invocation =
                    Interlocked.Increment(ref lookupCount);

                if (invocation == 1)
                {
                    return Task.FromResult<Document?>(document);
                }

                metadataLookupToken = token;
                metadataLookupStarted.TrySetResult();

                return metadataLookupCompletion.Task;
            });

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var documentReader =
            new Mock<IDocumentReader>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var stream =
            CreateDocumentStream();

        documentReader
            .Setup(x => x.OpenReadAsync(
                documentId,
                document.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(stream);

        var logger =
            new RecordingLogger<DocumentWorkspacePresenter>();

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                logger: logger,
                applicationSecuritySession: securitySession,
                documentReader: documentReader);

        Task openTask =
            presenter.OpenAsync(
                documentId,
                TestContext.Current.CancellationToken);

        await metadataLookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(stream.CanRead);

        using CancellationTokenRegistration failingCancellationRegistration =
            metadataLookupToken.Register(
                static () => throw new InvalidOperationException(
                    "PBI320_LOCK_CANCELLATION_CALLBACK_SENTINEL"));

        // Lock the session while the acquired stream is pending.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        Assert.True(metadataLookupToken.IsCancellationRequested);
        Assert.False(stream.CanRead);

        // The repository deliberately ignores cancellation and completes late.
        metadataLookupCompletion.SetResult(document);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => openTask);

        Assert.Null(presenter.CurrentDocumentId);
        Assert.False(stream.CanRead);

        view.Verify(
            x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        Assert.True(metadataLookupToken.IsCancellationRequested);
        Assert.False(stream.CanRead);

        RecordedLogEntry cancellationFailure =
            Assert.Single(
                logger.Entries,
                entry => entry.Level == LogLevel.Error);

        Assert.Contains(
            LogMessages.DocumentWorkspaceCancellationCallbackFailed,
            cancellationFailure.Message);

        Assert.Contains(
            $"OperationCode={DiagnosticOperationCodes.DocumentWorkspaceCancellationCallbackFailure}",
            cancellationFailure.Message);

        Assert.Null(cancellationFailure.Exception);

        presenter.Dispose();
    }

    /// <summary>
    /// Verifies superseding an operation during metadata lookup releases its pending stream.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenSupersededDuringMetadataLookupAfterStreamAcquisition_DisposesPendingStream()
    {
        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        Document firstDocument =
            CreateDocument(firstDocumentId, "first-document.csv");

        Document secondDocument =
            CreateDocument(secondDocumentId, "second-document.csv");

        var repository =
            new Mock<IDocumentRepository>();

        var metadataLookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var metadataLookupCompletion =
            new TaskCompletionSource<Document?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        int firstDocumentLookupCount = 0;

        CancellationToken firstMetadataLookupToken = default;

        repository
            .Setup(x => x.GetByIdAsync(
                firstDocumentId,
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken token) =>
            {
                int invocation =
                    Interlocked.Increment(ref firstDocumentLookupCount);

                if (invocation == 1)
                {
                    return Task.FromResult<Document?>(firstDocument);
                }

                firstMetadataLookupToken = token;
                metadataLookupStarted.TrySetResult();

                return metadataLookupCompletion.Task;
            });

        repository
            .Setup(x => x.GetByIdAsync(
                secondDocumentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(secondDocument);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var documentReader =
            new Mock<IDocumentReader>();

        var firstStream =
            CreateDocumentStream();

        var secondStream =
            CreateDocumentStream();

        documentReader
            .Setup(x => x.OpenReadAsync(
                firstDocumentId,
                firstDocument.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(firstStream);

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                documentReader: documentReader);

        Task firstOpenTask =
            presenter.OpenAsync(
                firstDocumentId,
                TestContext.Current.CancellationToken);

        await metadataLookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        using CancellationTokenRegistration failingCancellationRegistration =
            firstMetadataLookupToken.Register(
                static () => throw new InvalidOperationException(
                    "PBI320_REPLACEMENT_CANCELLATION_CALLBACK_SENTINEL"));

        Assert.True(firstStream.CanRead);

        await presenter.OpenAsync(
            secondDocumentId,
            secondStream,
            secondDocument.FileName,
            TestContext.Current.CancellationToken);

        Assert.True(firstMetadataLookupToken.IsCancellationRequested);

        Assert.False(firstStream.CanRead);
        Assert.True(secondStream.CanRead);
        Assert.Equal(secondDocumentId, presenter.CurrentDocumentId);

        metadataLookupCompletion.SetResult(firstDocument);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => firstOpenTask);

        Assert.Equal(secondDocumentId, presenter.CurrentDocumentId);
        Assert.True(secondStream.CanRead);

        view.Verify(
            x => x.ShowDocumentAsync(
                secondStream,
                secondDocument.FileName,
                It.IsAny<CancellationToken>()),
            Times.Once);

        view.Verify(
            x => x.ShowDocumentAsync(
                firstStream,
                firstDocument.FileName,
                It.IsAny<CancellationToken>()),
            Times.Never);

        presenter.Dispose();

        Assert.False(secondStream.CanRead);
    }

    /// <summary>
    /// Verifies a security-session revision change before replacement releases detached, pending, and incoming streams.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenSessionRevisionChangesBeforeReplacement_DisposesDetachedPendingAndIncomingStreams()
    {
        // Arrange
        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        Document firstDocument =
            CreateDocument(firstDocumentId, "first-document.csv");

        Document secondDocument =
            CreateDocument(secondDocumentId, "second-document.csv");

        var repository =
            new Mock<IDocumentRepository>();

        var metadataLookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var metadataLookupCompletion =
            new TaskCompletionSource<Document?>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        int firstDocumentLookupCount = 0;
        CancellationToken firstMetadataLookupToken = default;

        repository
            .Setup(x => x.GetByIdAsync(
                firstDocumentId,
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken token) =>
            {
                int invocation =
                    Interlocked.Increment(ref firstDocumentLookupCount);

                if (invocation == 1)
                {
                    return Task.FromResult<Document?>(firstDocument);
                }

                firstMetadataLookupToken = token;
                metadataLookupStarted.TrySetResult();

                return metadataLookupCompletion.Task;
            });

        repository
            .Setup(x => x.GetByIdAsync(
                secondDocumentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(secondDocument);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var documentReader =
            new Mock<IDocumentReader>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var firstStream =
            CreateDocumentStream();

        var secondStream =
            CreateDocumentStream();

        documentReader
            .Setup(x => x.OpenReadAsync(
                firstDocumentId,
                firstDocument.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(firstStream);

        var presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                applicationSecuritySession: securitySession,
                documentReader: documentReader);

        Task firstOpenTask =
            presenter.OpenAsync(
                firstDocumentId,
                TestContext.Current.CancellationToken);

        await metadataLookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(firstStream.CanRead);

        // Act
        // Change the authoritative session snapshot without raising a
        // notification. The next operation must detect this revision.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => presenter.OpenAsync(
                secondDocumentId,
                secondStream,
                secondDocument.FileName,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.True(firstMetadataLookupToken.IsCancellationRequested);
        Assert.False(firstStream.CanRead);
        Assert.False(secondStream.CanRead);

        // Complete the repository operation that deliberately ignored
        // cancellation and verify that it cannot publish stale content.
        metadataLookupCompletion.SetResult(firstDocument);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => firstOpenTask);

        Assert.Null(presenter.CurrentDocumentId);

        view.Verify(
            x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        presenter.Dispose();
    }

    /// <summary>
    /// Verifies a cancellation callback failure during disposal does not prevent presentation cleanup or release of the current stream.
    /// </summary>
    [Fact]
    public async Task Dispose_WhenOpenCancellationCallbackThrows_StillClearsPresentationAndDisposesCurrentStream()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            CreateDocument(documentId, "document.csv");

        var repository =
            CreateRepository(document);

        var storageService =
            new Mock<IStorageService>();

        var view =
            new Mock<IDocumentView>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var documentReader =
            new Mock<IDocumentReader>();

        MemoryStream stream =
            CreateDocumentStream();

        documentReader
            .Setup(x => x.OpenReadAsync(
                documentId,
                document.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(stream);

        var showStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var showCompletion =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        CancellationToken operationToken = default;
        CancellationTokenRegistration cancellationRegistration = default;

        view
            .Setup(x => x.ShowDocumentAsync(
                stream,
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns((
                Stream _,
                string _,
                CancellationToken cancellationToken) =>
            {
                operationToken = cancellationToken;

                cancellationRegistration =
                    cancellationToken.Register(
                        static () => throw new InvalidOperationException(
                            "Document-open cancellation callback failed."));

                showStarted.TrySetResult();

                return showCompletion.Task;
            });

        DocumentWorkspacePresenter presenter =
            CreatePresenter(
                view,
                documentViewer,
                repository,
                storageService,
                documentReader: documentReader);

        Task openTask =
            presenter.OpenAsync(
                documentId,
                TestContext.Current.CancellationToken);

        await showStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        Assert.True(stream.CanRead);

        try
        {
            // Cancellation callback failures are logged and must not escape disposal.
            presenter.Dispose();

            // The pending renderer still owns an active stream borrow.
            Assert.True(stream.CanRead);

            view.Verify(
                x => x.ClearPresentation(),
                Times.Once);
        }
        finally
        {
            cancellationRegistration.Dispose();

            showCompletion.TrySetCanceled(operationToken);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => openTask);

            // The renderer borrow is released when the open operation completes.
            Assert.False(stream.CanRead);

            presenter.Dispose();
        }
    }

    /// <summary>
    /// Creates a document-workspace presenter using the supplied view, viewer, repository, storage service, and security session.
    /// </summary>
    /// <param name="view">The document view supplied to the presenter.</param>
    /// <param name="documentViewer">The external document viewer.</param>
    /// <param name="repository">The document repository used by the Application handlers.</param>
    /// <param name="storageService">The storage service used by document removal.</param>
    /// <param name="applicationSecuritySession">The security session governing document access.</param>
    /// <returns>A presenter bound to the supplied security session.</returns>
    private static DocumentWorkspacePresenter CreatePresenterForSession(
        Mock<IDocumentView> view,
        Mock<IDocumentViewer> documentViewer,
        Mock<IDocumentRepository> repository,
        Mock<IStorageService> storageService,
        IApplicationSecuritySession applicationSecuritySession)
    {
        return new DocumentWorkspacePresenter(
            view.Object,
            documentViewer.Object,
            new GetDocumentHandler(
                repository.Object,
                NullLogger<GetDocumentHandler>.Instance),
            new OpenDocumentHandler(
                repository.Object,
                new Mock<IDocumentReader>().Object,
                new DocumentProcessingOptions(),
                NullLogger<OpenDocumentHandler>.Instance),
            new RemoveDocumentHandler(
                repository.Object,
                new Mock<IWorkspaceRepository>().Object,
                storageService.Object,
                NoOpDocumentArtifactCoordinator.Instance,
                NullLogger<RemoveDocumentHandler>.Instance),
            NullLogger<DocumentWorkspacePresenter>.Instance,
            applicationSecuritySession);
    }

    /// <summary>
    /// Provides a deterministic successful authentication implementation for automatic-lock lifecycle tests.
    /// </summary>
    private sealed class SuccessfulAuthenticationProvider :
        IApplicationAuthenticationProvider
    {
        /// <inheritdoc />
        public Task<ApplicationAuthenticationAvailability> CheckAvailabilityAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(
                ApplicationAuthenticationAvailability.Available);
        }

        /// <inheritdoc />
        public Task<ApplicationAuthenticationProviderResult> RequestAuthenticationAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(
                ApplicationAuthenticationProviderResult.Succeeded);
        }
    }

    /// <summary>
    /// Provides controllable monotonic time for automatic-lock presentation tests.
    /// </summary>
    private sealed class AutomaticLockPresentationTimeProvider : TimeProvider
    {
        /// <summary>
        /// Stores the test time-provider timestamp in ticks.
        /// </summary>
        private long _timestamp;

        /// <inheritdoc />
        public override long TimestampFrequency =>
            TimeSpan.TicksPerSecond;

        /// <inheritdoc />
        public override long GetTimestamp() =>
            Interlocked.Read(ref _timestamp);

        /// <summary>
        /// Advances the controllable timestamp by the supplied non-negative duration.
        /// </summary>
        /// <param name="elapsed">The elapsed duration added to the current timestamp.</param>
        public void Advance(TimeSpan elapsed)
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(elapsed, TimeSpan.Zero);

            Interlocked.Add(
                ref _timestamp,
                elapsed.Ticks);
        }
    }
    /// <summary>
    /// Creates a document-workspace presenter with mocked dependencies and an authenticated session by default.
    /// </summary>
    /// <param name="view">The document view supplied to the presenter.</param>
    /// <param name="documentViewer">The external document viewer.</param>
    /// <param name="repository">The document repository used by the Application handlers.</param>
    /// <param name="storageService">The storage service used by document removal.</param>
    /// <param name="logger">The optional recording logger used to inspect diagnostics.</param>
    /// <param name="applicationSecuritySession">The optional security-session mock; an authenticated session is created when omitted.</param>
    /// <param name="documentReader">The optional document reader supplied to the open handler.</param>
    /// <returns>A document-workspace presenter configured for isolated tests.</returns>
    private static DocumentWorkspacePresenter CreatePresenter(
        Mock<IDocumentView> view,
        Mock<IDocumentViewer> documentViewer,
        Mock<IDocumentRepository> repository,
        Mock<IStorageService> storageService,
        RecordingLogger<DocumentWorkspacePresenter>? logger = null,
        Mock<IApplicationSecuritySession>? applicationSecuritySession = null,
        Mock<IDocumentReader>? documentReader = null)
    {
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

        return new DocumentWorkspacePresenter(
            view.Object,
            documentViewer.Object,
            new GetDocumentHandler(
                repository.Object,
                NullLogger<GetDocumentHandler>.Instance),
            new OpenDocumentHandler(
                repository.Object,
                documentReader?.Object ?? new Mock<IDocumentReader>().Object,
                new DocumentProcessingOptions(),
                NullLogger<OpenDocumentHandler>.Instance),
            new RemoveDocumentHandler(
                repository.Object,
                new Mock<IWorkspaceRepository>().Object,
                storageService.Object,
                NoOpDocumentArtifactCoordinator.Instance,
                NullLogger<RemoveDocumentHandler>.Instance),
            (ILogger<DocumentWorkspacePresenter>?)logger ?? NullLogger<DocumentWorkspacePresenter>.Instance,
            applicationSecuritySession.Object);
    }

    /// <summary>
    /// Creates a document with the supplied identity and filename for presenter tests.
    /// </summary>
    /// <param name="id">The document identity.</param>
    /// <param name="fileName">The document filename.</param>
    /// <returns>A document with test metadata and a deterministic artifact path.</returns>
    private static Document CreateDocument(
        Guid id,
        string fileName)
    {
        return Document.Create(
            id,
            fileName,
            Path.GetFileNameWithoutExtension(
                fileName),
            "test-sha256",
            $"Data\\{id}\\{fileName}");
    }

    /// <summary>
    /// Creates a memory stream containing the controlled CSV document used by presenter tests.
    /// </summary>
    /// <returns>A readable memory stream containing test document content.</returns>
    private static MemoryStream CreateDocumentStream()
    {
        return new MemoryStream(
            "Id,Name\r\n1,Alice\r\n"u8.ToArray());
    }

    /// <summary>
    /// Allows the queued background operation to advance during asynchronous presenter tests.
    /// </summary>
    /// <returns>A task representing the test synchronization delay.</returns>
    private static async Task WaitForBackgroundOperationAsync()
    {
        await Task.Delay(
            100);
    }
}
