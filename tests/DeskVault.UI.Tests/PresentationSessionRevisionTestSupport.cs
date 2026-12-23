using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Queries.GetDocument;
using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Application.Documents.Queries.OpenDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Workspaces.Commands.AddDocumentToWorkspace;
using DeskVault.Application.Workspaces.Commands.RemoveDocumentFromWorkspace;
using DeskVault.Application.Workspaces.Commands.RenameWorkspace;
using DeskVault.Application.Workspaces.Commands.SaveTemporaryWorkspace;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceDescription;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceLastActiveDocument;
using DeskVault.Domain.Workspaces;
using DeskVault.UI.Presenters;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Services.Workspace;
using DeskVault.UI.Tests.TestDoubles;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.UI.Tests;

/// <summary>
/// Provides reusable test helpers and controlled view wrappers for presentation security-session revision tests.
/// </summary>
internal static class PresentationSessionRevisionTestSupport
{
    /// <summary>
    /// Creates an application security-session mock with an authenticated snapshot at the supplied revision.
    /// </summary>
    /// <param name="revision">The revision assigned to the authenticated session snapshot.</param>
    /// <returns>An application security-session mock with protected access available.</returns>
    internal static IApplicationSecuritySession CreateAuthenticatedSession(
        long revision = 0)
    {
        var session = new Mock<IApplicationSecuritySession>();
        session
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                revision));

        return session.Object;
    }


    /// <summary>
    /// Wraps a document view in a hosted form while restoring the caller's synchronization context after form construction.
    /// </summary>
    /// <param name="innerView">The document view delegated to by the hosted wrapper.</param>
    /// <returns>A hosted document view that forwards operations to the supplied view.</returns>
    /// <exception cref="ArgumentNullException">Thrown when <paramref name="innerView"/> is <see langword="null"/>.</exception>
    internal static IDocumentView CreateHostedDocumentView(
        IDocumentView innerView)
    {
        ArgumentNullException.ThrowIfNull(innerView);

        // WinForms Form construction can install a WindowsFormsSynchronizationContext
        // on the current thread. These tests do not run a WinForms message loop, so
        // prevent that context from leaking into asynchronous test continuations.
        SynchronizationContext? originalSynchronizationContext =
            SynchronizationContext.Current;

        try
        {
            return new HostedDocumentView(innerView);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(
                originalSynchronizationContext);
        }
    }


    /// <summary>
    /// Provides a mutable security-session snapshot and mock for presentation revision tests.
    /// </summary>
    internal sealed class SecuritySessionHarness
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="SecuritySessionHarness"/> class.
        /// </summary>
        /// <param name="state">The initial security-session state.</param>
        /// <param name="revision">The initial security-session revision.</param>
        public SecuritySessionHarness(
            ApplicationSecuritySessionState state,
            long revision)
        {
            CurrentSnapshot = new ApplicationSecuritySessionSnapshot(
                state,
                revision);

            Session = new Mock<IApplicationSecuritySession>();
            Session
                .SetupGet(x => x.CurrentSnapshot)
                .Returns(() => CurrentSnapshot);
        }

        /// <summary>Gets the application security-session mock.</summary>
        public Mock<IApplicationSecuritySession> Session { get; }

        /// <summary>Gets the current security-session snapshot used by the mock.</summary>
        public ApplicationSecuritySessionSnapshot CurrentSnapshot { get; private set; }

        /// <summary>
        /// Replaces the current security-session snapshot with the supplied state and revision.
        /// </summary>
        /// <param name="state">The new security-session state.</param>
        /// <param name="revision">The new security-session revision.</param>
        public void Set(
            ApplicationSecuritySessionState state,
            long revision)
        {
            CurrentSnapshot = new ApplicationSecuritySessionSnapshot(
                state,
                revision);
        }
    }

    /// <summary>
    /// Creates a workspace presentation with mocked Application handlers and the supplied security-session revision.
    /// </summary>
    /// <param name="workspaceId">The identity assigned to the workspace presentation.</param>
    /// <param name="session">The security-session harness used by the presentation.</param>
    /// <param name="revision">The security-session revision bound to the presentation.</param>
    /// <param name="view">The optional workspace view mock.</param>
    /// <param name="documentPresentationFactory">The optional document-presentation factory mock.</param>
    /// <param name="workspaceType">The workspace type supplied to the presentation.</param>
    /// <param name="dialogService">The optional workspace dialog service mock.</param>
    /// <returns>A workspace presentation configured for isolated revision tests.</returns>
    internal static WorkspacePresentation CreateWorkspacePresentation(
        Guid workspaceId,
        SecuritySessionHarness session,
        long revision,
        Mock<IWorkspacePresentationView>? view = null,
        Mock<IWorkspaceDocumentPresentationFactory>? documentPresentationFactory = null,
        WorkspaceType workspaceType = WorkspaceType.Persistent,
        Mock<IWorkspaceDialogService>? dialogService = null)
    {
        view ??= new Mock<IWorkspacePresentationView>();
        documentPresentationFactory ??=
            new Mock<IWorkspaceDocumentPresentationFactory>();
        dialogService ??=
            new Mock<IWorkspaceDialogService>();

        var documentRepository = new Mock<IDocumentRepository>();
        documentRepository
            .Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                []);

        var workspaceRepository = new Mock<IWorkspaceRepository>();
        var activeWorkspaceRegistry = new Mock<IActiveWorkspaceRegistry>();

        var listDocumentsHandler = new ListDocumentsHandler(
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

        var renameWorkspaceHandler = new RenameWorkspaceHandler(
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

        return new WorkspacePresentation(
            workspaceId,
            workspaceType,
            "Workspace",
            null,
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
            session.Session.Object,
            revision);
    }

    /// <summary>
    /// Creates a document-workspace presenter with mocked document dependencies and the supplied security-session revision.
    /// </summary>
    /// <param name="view">The document view mock supplied to the presenter.</param>
    /// <param name="session">The security-session harness used by the presenter.</param>
    /// <param name="repository">The optional document repository mock.</param>
    /// <param name="securitySessionRevision">The security-session revision bound to the presenter.</param>
    /// <returns>A document-workspace presenter configured for isolated revision tests.</returns>
    internal static DocumentWorkspacePresenter CreateDocumentWorkspacePresenter(
        Mock<IDocumentView> view,
        SecuritySessionHarness session,
        Mock<IDocumentRepository>? repository = null,
        long securitySessionRevision = 0)
    {
        repository ??= new Mock<IDocumentRepository>();
        var documentReader = new Mock<IDocumentReader>();
        var workspaceRepository = new Mock<IWorkspaceRepository>();
        var storageService = new Mock<IStorageService>();

        var getDocumentHandler = new GetDocumentHandler(
            repository.Object,
            NullLogger<GetDocumentHandler>.Instance);
        var openDocumentHandler = new OpenDocumentHandler(
            repository.Object,
            documentReader.Object,
            new DocumentProcessingOptions(),
            NullLogger<OpenDocumentHandler>.Instance);
        var removeDocumentHandler = new RemoveDocumentHandler(
            repository.Object,
            workspaceRepository.Object,
            storageService.Object,
            NoOpDocumentArtifactCoordinator.Instance,
            NullLogger<RemoveDocumentHandler>.Instance);

        return new DocumentWorkspacePresenter(
            view.Object,
            new Mock<IDocumentViewer>().Object,
            getDocumentHandler,
            openDocumentHandler,
            removeDocumentHandler,
            NullLogger<DocumentWorkspacePresenter>.Instance,
            session.Session.Object,
            securitySessionRevision);
    }

    /// <summary>
    /// Creates a workspace presentation factory with mocked Application dependencies and the supplied security session.
    /// </summary>
    /// <param name="securitySession">The security session supplied to the factory.</param>
    /// <param name="documentFactory">The optional workspace document-presentation factory mock.</param>
    /// <returns>A workspace presentation factory configured for isolated tests.</returns>
    internal static WorkspacePresentationFactory CreateWorkspacePresentationFactory(
        IApplicationSecuritySession securitySession,
        Mock<IWorkspaceDocumentPresentationFactory>? documentFactory = null)
    {
        var documentRepository = new Mock<IDocumentRepository>();
        documentRepository
            .Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var workspaceRepository = new Mock<IWorkspaceRepository>();
        var activeWorkspaceRegistry = new Mock<IActiveWorkspaceRegistry>();
        documentFactory ??= new Mock<IWorkspaceDocumentPresentationFactory>();

        return new WorkspacePresentationFactory(
            documentFactory.Object,
            new ListDocumentsHandler(
                documentRepository.Object,
                NullLogger<ListDocumentsHandler>.Instance),
            new AddDocumentToWorkspaceHandler(
                documentRepository.Object,
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<AddDocumentToWorkspaceHandler>.Instance),
            new RemoveDocumentFromWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<RemoveDocumentFromWorkspaceHandler>.Instance),
            new RenameWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<RenameWorkspaceHandler>.Instance),
            new SaveTemporaryWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<SaveTemporaryWorkspaceHandler>.Instance),
            new UpdateWorkspaceDescriptionHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<UpdateWorkspaceDescriptionHandler>.Instance),
            new UpdateWorkspaceLastActiveDocumentHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<UpdateWorkspaceLastActiveDocumentHandler>.Instance),
            new Mock<IWorkspaceDialogService>().Object,
            securitySession);
    }

    /// <summary>
    /// Creates a workspace document-presentation factory with mocked Application dependencies and the supplied security session.
    /// </summary>
    /// <param name="securitySession">The security session supplied to the factory.</param>
    /// <param name="repository">The optional document repository mock.</param>
    /// <returns>A workspace document-presentation factory configured for isolated tests.</returns>
    internal static WorkspaceDocumentPresentationFactory CreateWorkspaceDocumentPresentationFactory(
        IApplicationSecuritySession securitySession,
        Mock<IDocumentRepository>? repository = null)
    {
        repository ??= new Mock<IDocumentRepository>(MockBehavior.Strict);
        var documentReader = new Mock<IDocumentReader>();
        var workspaceRepository = new Mock<IWorkspaceRepository>();
        var storageService = new Mock<IStorageService>();

        var getDocumentHandler = new GetDocumentHandler(
            repository.Object,
            NullLogger<GetDocumentHandler>.Instance);
        var openDocumentHandler = new OpenDocumentHandler(
            repository.Object,
            documentReader.Object,
            new DocumentProcessingOptions(),
            NullLogger<OpenDocumentHandler>.Instance);
        var removeDocumentHandler = new RemoveDocumentHandler(
            repository.Object,
            workspaceRepository.Object,
            storageService.Object,
            NoOpDocumentArtifactCoordinator.Instance,
            NullLogger<RemoveDocumentHandler>.Instance);

        return new WorkspaceDocumentPresentationFactory(
            new Mock<DeskVault.UI.Rendering.IDocumentContentRendererResolver>().Object,
            new Mock<IDocumentViewer>().Object,
            getDocumentHandler,
            openDocumentHandler,
            removeDocumentHandler,
            NullLogger<DocumentWorkspacePresenter>.Instance,
            securitySession,
            new Mock<ISessionBoundDialogCoordinator>().Object);
    }

    /// <summary>
    /// Provides a hosted WinForms wrapper that forwards document-view operations and events to an inner document view.
    /// </summary>
    private sealed class HostedDocumentView :
        Form,
        IDocumentView
    {
        /// <summary>Stores the document view receiving forwarded operations.</summary>
        private readonly IDocumentView _innerView;
        /// <summary>Indicates whether the owned inner document view has been disposed.</summary>
        private bool _innerViewDisposed;

        /// <summary>
        /// Initializes a new instance of the <see cref="HostedDocumentView"/> class.
        /// </summary>
        /// <param name="innerView">The document view receiving forwarded operations.</param>
        /// <exception cref="ArgumentNullException">Thrown when <paramref name="innerView"/> is <see langword="null"/>.</exception>
        public HostedDocumentView(IDocumentView innerView)
        {
            ArgumentNullException.ThrowIfNull(innerView);

            _innerView = innerView;
        }

        /// <inheritdoc />
        public event EventHandler OpenExternallyRequested
        {
            add => _innerView.OpenExternallyRequested += value;
            remove => _innerView.OpenExternallyRequested -= value;
        }

        /// <inheritdoc />
        public event EventHandler DocumentInformationRequested
        {
            add => _innerView.DocumentInformationRequested += value;
            remove => _innerView.DocumentInformationRequested -= value;
        }

        /// <inheritdoc />
        public event EventHandler RemoveDocumentRequested
        {
            add => _innerView.RemoveDocumentRequested += value;
            remove => _innerView.RemoveDocumentRequested -= value;
        }

        /// <inheritdoc />
        public Task ShowDocumentAsync(
            Stream documentStream,
            string fileName,
            CancellationToken cancellationToken = default)
        {
            return _innerView.ShowDocumentAsync(
                documentStream,
                fileName,
                cancellationToken);
        }

        /// <inheritdoc />
        public void ShowUnsupportedPreview(string message)
        {
            _innerView.ShowUnsupportedPreview(message);
        }

        /// <inheritdoc />
        public void SetDocumentChromeVisible(bool visible)
        {
            _innerView.SetDocumentChromeVisible(visible);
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
            _innerView.ShowDocumentInformation(
                displayName,
                fileName,
                fileType,
                importedAt,
                processingState,
                keywordSearchAvailability,
                sha256Hash,
                expectedSessionRevision);
        }

        /// <inheritdoc />
        public bool ConfirmRemoval(
            string fileName,
            long expectedSessionRevision = 0)
        {
            return _innerView.ConfirmRemoval(
                fileName,
                expectedSessionRevision);
        }

        /// <inheritdoc />
        public void ClearPresentation()
        {
            _innerView.ClearPresentation();
        }

        /// <inheritdoc />
        public void PostToUi(Action action)
        {
            _innerView.PostToUi(action);
        }

        /// <inheritdoc />
        public void ShowError(
            string message,
            string title,
            long expectedSessionRevision = 0)
        {
            _innerView.ShowError(
                message,
                title,
                expectedSessionRevision);
        }

        /// <inheritdoc />
        protected override void Dispose(bool disposing)
        {
            if (disposing && !_innerViewDisposed)
            {
                _innerViewDisposed = true;

                try
                {
                    if (_innerView is IDisposable disposable)
                    {
                        disposable.Dispose();
                    }
                }
                finally
                {
                    base.Dispose(disposing);
                }

                return;
            }

            base.Dispose(disposing);
        }
    }
}
