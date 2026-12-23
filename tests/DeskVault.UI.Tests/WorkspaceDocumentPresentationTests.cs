using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Queries.GetDocument;
using DeskVault.Application.Documents.Queries.OpenDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.UI.Forms;
using DeskVault.UI.Presenters;
using DeskVault.UI.Rendering;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Services.Workspace;
using DeskVault.UI.Tests.TestDoubles;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies the workspace document-presentation facade preserves document identity, hosting, and
/// disposal contracts.
/// </summary>
public sealed class WorkspaceDocumentPresentationTests
{
    /// <summary>
    /// Verifies the facade retains the supplied document identity, presenter, and view.
    /// </summary>
    [Fact]
    public void Constructor_StoresDocumentIdPresenterAndView()
    {
        Guid documentId = Guid.NewGuid();

        DocumentWorkspacePresenter presenter =
            CreatePresenter();

        var view =
            new Mock<IDocumentView>();

        WorkspaceDocumentPresentation presentation =
            new(
                documentId,
                presenter,
                view.Object);

        Assert.Equal(
            documentId,
            presentation.DocumentId);

        Assert.Same(
            presenter,
            presentation.Presenter);

        Assert.Same(
            view.Object,
            presentation.View);

        Assert.Null(
            presentation.DisplayName);

        Assert.Null(
            presentation.FileName);
    }

    /// <summary>
    /// Verifies construction rejects a null document presenter.
    /// </summary>
    [Fact]
    public void Constructor_ThrowsWhenPresenterIsNull()
    {
        var view =
            new Mock<IDocumentView>();

        Assert.Throws<ArgumentNullException>(
            () => new WorkspaceDocumentPresentation(
                Guid.NewGuid(),
                null!,
                view.Object));
    }

    /// <summary>
    /// Verifies construction rejects a null document view.
    /// </summary>
    [Fact]
    public void Constructor_ThrowsWhenViewIsNull()
    {
        DocumentWorkspacePresenter presenter =
            CreatePresenter();

        Assert.Throws<ArgumentNullException>(
            () => new WorkspaceDocumentPresentation(
                Guid.NewGuid(),
                presenter,
                null!));
    }

    /// <summary>
    /// Verifies the hosted form is the same WinForms instance exposed by the document view.
    /// </summary>
    [Fact]
    public void HostedForm_ReturnsSameInstanceAsDocumentView()
    {
        // Arrange
        var view = new DocumentViewForm(
            new Mock<IDocumentContentRendererResolver>().Object,
            new Mock<ISessionBoundDialogCoordinator>().Object);

        using WorkspaceDocumentPresentation presentation =
            new(
                Guid.NewGuid(),
                CreatePresenter(view),
                view);

        // Act
        Form hostedForm = presentation.HostedForm;

        // Assert
        Assert.Same(view, presentation.View);
        Assert.Same(view, hostedForm);

        Assert.Equal(
            typeof(Form),
            typeof(WorkspaceDocumentPresentation)
                .GetProperty(nameof(WorkspaceDocumentPresentation.HostedForm))!
                .PropertyType);
    }

    /// <summary>
    /// Verifies a view without a WinForms hosting surface is rejected when the hosted form is requested.
    /// </summary>
    [Fact]
    public void HostedForm_ThrowsWhenDocumentViewDoesNotProvideFormHostingSurface()
    {
        // Arrange
        var view = new Mock<IDocumentView>();

        using WorkspaceDocumentPresentation presentation =
            new(
                Guid.NewGuid(),
                CreatePresenter(view.Object),
                view.Object);

        // Act
        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(
                () => _ = presentation.HostedForm);

        // Assert
        Assert.Contains(
            "WinForms Form hosting surface",
            exception.Message);
    }

    /// <summary>
    /// Verifies that the workspace-document facade exposes its presenter's
    /// quiescence fence and explicit operation-admission resume boundary.
    /// </summary>
    [Fact]
    public async Task QuiesceAsync_StopsNewDocumentOperationsUntilAdmissionIsResumed()
    {
        // Arrange
        var view = new Mock<IDocumentView>();
        DocumentWorkspacePresenter presenter = CreatePresenter(view.Object);
        var presentation = new WorkspaceDocumentPresentation(
            Guid.NewGuid(),
            presenter,
            view.Object);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        // Act: stop operation admission through the owning presentation.
        await presentation.QuiesceAsync();

        var blockedStream = new MemoryStream([1, 2, 3]);

        // Assert: the child presenter rejects new work while quiesced and
        // disposes a stream supplied by a rejected operation.
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => presenter.OpenAsync(
                Guid.NewGuid(),
                blockedStream,
                "blocked.csv",
                cancellationToken));

        Assert.False(blockedStream.CanRead);

        // Resume is available when the restore attempt is safely abandoned.
        presentation.ResumeAfterQuiescence();

        var resumedStream = new MemoryStream([4, 5, 6]);
        await presenter.OpenAsync(
            Guid.NewGuid(),
            resumedStream,
            "resumed.csv",
            cancellationToken);

        Assert.False(resumedStream.CanRead);

        presentation.Dispose();
    }
    /// <summary>
    /// Verifies disposing the facade disposes both its presenter and a disposable hosted view.
    /// </summary>
    [Fact]
    public async Task Dispose_DisposesPresenterAndDisposableView()
    {
        var view =
            new DisposableDocumentView();

        DocumentWorkspacePresenter presenter =
            CreatePresenter(view);

        WorkspaceDocumentPresentation presentation =
            new(
                Guid.NewGuid(),
                presenter,
                view);

        presentation.Dispose();

        Assert.True(view.IsDisposed);

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => presenter.OpenAsync(
                Guid.NewGuid(),
                TestContext.Current.CancellationToken));

        Assert.True(view.IsPresentationCleared);
        Assert.True(view.IsDisposed);
    }

    /// <summary>
    /// Verifies repeated facade disposal does not dispose owned resources more than once.
    /// </summary>
    [Fact]
    public async Task Dispose_IsIdempotent()
    {
        var view =
            new Mock<IDocumentView>();

        DocumentWorkspacePresenter presenter =
            CreatePresenter(view);

        WorkspaceDocumentPresentation presentation =
            new(
                Guid.NewGuid(),
                presenter,
                view.Object);

        presentation.Dispose();
        presentation.Dispose();

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => presenter.OpenAsync(
                Guid.NewGuid(),
                TestContext.Current.CancellationToken));

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);
    }

    /// <summary>
    /// Verifies repeated disposal releases the presenter and view exactly once.
    /// </summary>
    [Fact]
    public void Dispose_WhenRepeated_DisposesPresenterThenDisposableViewExactlyOnce()
    {
        // Arrange
        List<string> disposalOrder = [];

        var view = new Mock<IDocumentView>();

        view
            .Setup(x => x.ClearPresentation())
            .Callback(() => disposalOrder.Add("presenter"));

        var disposableView = view.As<IDisposable>();

        disposableView
            .Setup(x => x.Dispose())
            .Callback(() => disposalOrder.Add("view"));

        DocumentWorkspacePresenter presenter =
            CreatePresenter(view);

        WorkspaceDocumentPresentation presentation =
            new(
                Guid.NewGuid(),
                presenter,
                view.Object);

        // Act
        presentation.Dispose();
        presentation.Dispose();

        // Assert
        Assert.Equal(
            [
                "presenter",
            "view"
            ],
            disposalOrder);

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        disposableView.Verify(
            x => x.Dispose(),
            Times.Once);
    }

    /// <summary>
    /// Verifies the hosted view is still disposed when presenter disposal throws.
    /// </summary>
    [Fact]
    public void Dispose_WhenPresenterDisposalThrows_StillDisposesViewExactlyOnce()
    {
        // Arrange
        List<string> disposalOrder = [];

        var presenterException =
            new InvalidOperationException(
                "Presenter disposal failed.");

        var view = new Mock<IDocumentView>();

        view
            .Setup(x => x.ClearPresentation())
            .Callback(() => disposalOrder.Add("presenter"))
            .Throws(presenterException);

        var disposableView = view.As<IDisposable>();

        disposableView
            .Setup(x => x.Dispose())
            .Callback(() => disposalOrder.Add("view"));

        DocumentWorkspacePresenter presenter =
            CreatePresenter(view);

        WorkspaceDocumentPresentation presentation =
            new(
                Guid.NewGuid(),
                presenter,
                view.Object);

        // Act
        InvalidOperationException thrownException =
            Assert.Throws<InvalidOperationException>(
                () => presentation.Dispose());

        // A repeated disposal must remain a no-op, even after the first
        // invocation encountered a presenter cleanup failure.
        presentation.Dispose();

        // Assert
        Assert.Same(
            presenterException,
            thrownException);

        Assert.Equal(
            [
                "presenter",
            "view"
            ],
            disposalOrder);

        view.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        disposableView.Verify(
            x => x.Dispose(),
            Times.Once);
    }

    /// <summary>
    /// Verifies the facade reads the current display name from its presenter.
    /// </summary>
    [Fact]
    public void DisplayName_DelegatesToPresenter()
    {
        DocumentWorkspacePresenter presenter =
            CreatePresenter();

        WorkspaceDocumentPresentation presentation =
            new(
                Guid.NewGuid(),
                presenter,
                new Mock<IDocumentView>().Object);

        Assert.Null(
            presentation.DisplayName);
    }

    /// <summary>
    /// Verifies the facade reads the current file name from its presenter.
    /// </summary>
    [Fact]
    public void FileName_DelegatesToPresenter()
    {
        DocumentWorkspacePresenter presenter =
            CreatePresenter();

        WorkspaceDocumentPresentation presentation =
            new(
                Guid.NewGuid(),
                presenter,
                new Mock<IDocumentView>().Object);

        Assert.Null(
            presentation.FileName);
    }

    /// <summary>
    /// Provides a controllable document-view implementation for presentation and disposal tests.
    /// </summary>
    private sealed class DisposableDocumentView :
        IDocumentView,
        IDisposable
    {
        /// <summary>
        /// Gets whether the test view has received a presentation-clear request.
        /// </summary>
        public bool IsPresentationCleared { get; private set; }

        /// <inheritdoc />
        public event EventHandler OpenExternallyRequested
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public event EventHandler DocumentInformationRequested
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public event EventHandler RemoveDocumentRequested
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public static event EventHandler CloseWorkspaceRequested
        {
            add { }
            remove { }
        }

        /// <summary>
        /// Gets whether the test view has been disposed.
        /// </summary>
        public bool IsDisposed { get; private set; }

        /// <inheritdoc />
        public Task ShowDocumentAsync(
            Stream documentStream,
            string fileName,
            CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public void ShowUnsupportedPreview(string message)
        {
        }

        /// <inheritdoc />
        public void SetDocumentChromeVisible(bool visible)
        {
        }

        /// <inheritdoc />
        public void ShowDocumentInformation(
            string displayName,
            string fileName,
            string fileType,
            DateTime importedAt,
            string processingState,
            string keywordSearchAvailability,
            string sha256Hash,
            long expectedSessionRevision = 0)
        {
        }

        /// <inheritdoc />
        public bool ConfirmRemoval(
            string fileName,
            long expectedSessionRevision = 0)
        {
            return false;
        }

        /// <inheritdoc />
        public void ClearPresentation()
        {
            IsPresentationCleared = true;
        }

        /// <inheritdoc />
        public void ShowError(
            string message,
            string title,
            long expectedSessionRevision = 0)
        {
        }

        /// <inheritdoc />
        public void PostToUi(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            action();
        }

        /// <inheritdoc />
        public void Dispose()
        {
            IsDisposed = true;
        }
    }

    /// <summary>
    /// Creates a document presenter with mocked Application dependencies and an authenticated test session.
    /// </summary>
    /// <param name="view">
    /// The document view supplied to the presenter.
    /// </param>
    /// <returns>
    /// A presenter configured for isolated workspace-document tests.
    /// </returns>
    private static DocumentWorkspacePresenter CreatePresenter(
        IDocumentView view)
    {
        var documentRepository = new Mock<IDocumentRepository>();
        var documentReader = new Mock<IDocumentReader>();
        var workspaceRepository = new Mock<IWorkspaceRepository>();
        var storageService = new Mock<IStorageService>();

        var documentViewer = new Mock<IDocumentViewer>();

        var getDocumentHandler = new GetDocumentHandler(
            documentRepository.Object,
            NullLogger<GetDocumentHandler>.Instance);

        var openDocumentHandler = new OpenDocumentHandler(
            documentRepository.Object,
            documentReader.Object,
            new DocumentProcessingOptions(),
            NullLogger<OpenDocumentHandler>.Instance);

        var removeDocumentHandler = new RemoveDocumentHandler(
            documentRepository.Object,
            workspaceRepository.Object,
            storageService.Object,
            NoOpDocumentArtifactCoordinator.Instance,
            NullLogger<RemoveDocumentHandler>.Instance);

        return new DocumentWorkspacePresenter(
            view,
            documentViewer.Object,
            getDocumentHandler,
            openDocumentHandler,
            removeDocumentHandler,
            NullLogger<DocumentWorkspacePresenter>.Instance,
            CreateAuthenticatedApplicationSecuritySession());
    }

    /// <summary>
    /// Creates an application security-session mock whose current snapshot is authenticated.
    /// </summary>
    /// <returns>
    /// An authenticated application security-session dependency.
    /// </returns>
    private static IApplicationSecuritySession CreateAuthenticatedApplicationSecuritySession()
    {
        var applicationSecuritySession =
            new Mock<IApplicationSecuritySession>();

        applicationSecuritySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    0));

        return applicationSecuritySession.Object;
    }

    /// <summary>
    /// Creates a document presenter using an optional mocked view and isolated Application dependencies.
    /// </summary>
    /// <param name="view">
    /// The optional document-view mock; a new mock is created when omitted.
    /// </param>
    /// <returns>
    /// A presenter configured for isolated workspace-document tests.
    /// </returns>
    private static DocumentWorkspacePresenter CreatePresenter(
    Mock<IDocumentView>? view = null)
    {
        view ??= new Mock<IDocumentView>();

        var documentRepository = new Mock<IDocumentRepository>();
        var documentReader = new Mock<IDocumentReader>();
        var workspaceRepository = new Mock<IWorkspaceRepository>();
        var storageService = new Mock<IStorageService>();

        var documentViewer = new Mock<IDocumentViewer>();

        var getDocumentHandler = new GetDocumentHandler(
            documentRepository.Object,
            NullLogger<GetDocumentHandler>.Instance);

        var openDocumentHandler = new OpenDocumentHandler(
            documentRepository.Object,
            documentReader.Object,
            new DocumentProcessingOptions(),
            NullLogger<OpenDocumentHandler>.Instance);

        var removeDocumentHandler = new RemoveDocumentHandler(
            documentRepository.Object,
            workspaceRepository.Object,
            storageService.Object,
            NoOpDocumentArtifactCoordinator.Instance,
            NullLogger<RemoveDocumentHandler>.Instance);

        return new DocumentWorkspacePresenter(
            view.Object,
            documentViewer.Object,
            getDocumentHandler,
            openDocumentHandler,
            removeDocumentHandler,
            NullLogger<DocumentWorkspacePresenter>.Instance,
            CreateAuthenticatedApplicationSecuritySession());
    }
}
