using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Workspaces.Commands.AddDocumentToWorkspace;
using DeskVault.Application.Workspaces.Commands.RemoveDocumentFromWorkspace;
using DeskVault.Application.Workspaces.Commands.RenameWorkspace;
using DeskVault.Application.Workspaces.Commands.SaveTemporaryWorkspace;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceDescription;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceLastActiveDocument;
using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Domain.Workspaces;
using DeskVault.Shared.Extensions;
using DeskVault.UI.Resources;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging;
using DeskVaultDocument = DeskVault.Domain.Documents.Document;
using DiagnosticOperationCodes = DeskVault.Shared.Resources.DiagnosticOperationCodes;

namespace DeskVault.UI.Services.Workspace;

/// <summary>
/// Coordinates the presentation of a workspace and its hosted document presentations.
/// </summary>
/// <remarks>
/// Maintains workspace presentation state, manages child document presentations,
/// and coordinates view events and application security-session changes.
/// </remarks>
public sealed class WorkspacePresentation : IDisposable
{
    /// <summary>
    /// Creates the child document presentations hosted by this workspace.
    /// </summary>
    private readonly IWorkspaceDocumentPresentationFactory _documentPresentationFactory;
    /// <summary>
    /// Retrieves document metadata used to populate workspace membership and presentations.
    /// </summary>
    private readonly ListDocumentsHandler _listDocumentsHandler;
    /// <summary>
    /// Persists additions to a workspace's document membership.
    /// </summary>
    private readonly AddDocumentToWorkspaceHandler _addDocumentToWorkspaceHandler;
    /// <summary>
    /// Persists removals from a workspace's document membership.
    /// </summary>
    private readonly RemoveDocumentFromWorkspaceHandler _removeDocumentFromWorkspaceHandler;
    /// <summary>
    /// Persists workspace name changes.
    /// </summary>
    private readonly RenameWorkspaceHandler _renameWorkspaceHandler;
    /// <summary>
    /// Converts a temporary workspace into a persistent workspace.
    /// </summary>
    private readonly SaveTemporaryWorkspaceHandler _saveTemporaryWorkspaceHandler;
    /// <summary>
    /// Persists workspace description changes.
    /// </summary>
    private readonly UpdateWorkspaceDescriptionHandler _updateWorkspaceDescriptionHandler;
    /// <summary>
    /// Displays workspace document-selection and detail dialogs.
    /// </summary>
    private readonly IWorkspaceDialogService _dialogService;
    /// <summary>
    /// Provides the view hosted and controlled by this workspace presentation.
    /// </summary>
    private readonly IWorkspacePresentationView _view;
    /// <summary>
    /// Records workspace presentation operations and safe failure diagnostics.
    /// </summary>
    private readonly ILogger<WorkspacePresentation> _logger;
    /// <summary>
    /// Tracks the child document presentations owned by this workspace, keyed by document identifier.
    /// </summary>
    private readonly Dictionary<Guid, WorkspaceDocumentPresentation> _documentPresentations = [];
    /// <summary>
    /// Holds the document identifiers belonging to the workspace membership displayed by this presentation.
    /// </summary>
    private readonly HashSet<Guid> _workspaceDocumentIds = [];
    /// <summary>
    /// Indicates whether this presentation has begun disposal.
    /// </summary>
    private bool _disposed;
    /// <summary>
    /// Serializes workspace-operation admission and quiescence state.
    /// </summary>
    private readonly Lock _workspaceQuiescenceSyncRoot = new();
    /// <summary>
    /// Indicates that new workspace event operations are temporarily blocked.
    /// </summary>
    private bool _quiescing;
    /// <summary>
    /// Tracks workspace event operations that must finish before child quiescence begins.
    /// </summary>
    private readonly HashSet<TaskCompletionSource> _activeWorkspaceOperations = [];
    /// <summary>
    /// Represents the current workspace quiescence operation.
    /// </summary>
    private Task _quiescenceTask = Task.CompletedTask;
    /// <summary>
    /// Supplies the authoritative application security-session snapshot.
    /// </summary>
    private readonly IApplicationSecuritySession _applicationSecuritySession;
    /// <summary>
    /// Stores the security-session revision to which this presentation is permanently bound.
    /// </summary>
    private readonly long _securitySessionRevision;
    /// <summary>
    /// Persists the last active document for this workspace.
    /// </summary>
    private readonly UpdateWorkspaceLastActiveDocumentHandler _updateWorkspaceLastActiveDocumentHandler;
    /// <summary>
    /// Serializes registration of active-document persistence tasks.
    /// </summary>
    private readonly Lock _activeDocumentPersistenceSync = new();
    /// <summary>
    /// Cancels pending workspace operations when the presentation is disposed or its session is revoked.
    /// </summary>
    private readonly CancellationTokenSource _lifetimeCancellationTokenSource = new();
    /// <summary>
    /// Tracks the latest task in the ordered active-document persistence chain.
    /// </summary>
    private Task _activeDocumentPersistenceTask = Task.CompletedTask;
    /// <summary>
    /// Fences persistence and activation work superseded by a later document selection.
    /// </summary>
    private long _activeDocumentSelectionVersion;

    /// <summary>
    /// Initializes a workspace presentation and connects it to its view and application services.
    /// </summary>
    /// <param name="workspaceId">The identifier of the workspace.</param>
    /// <param name="workspaceType">The initial workspace type.</param>
    /// <param name="workspaceName">The workspace name, or <see langword="null"/> when unavailable.</param>
    /// <param name="description">The workspace description, or <see langword="null"/> when unavailable.</param>
    /// <param name="documentPresentationFactory">Creates presentations for documents hosted by the workspace.</param>
    /// <param name="listDocumentsHandler">Retrieves documents available to the workspace.</param>
    /// <param name="addDocumentToWorkspaceHandler">Adds documents to persistent workspace membership.</param>
    /// <param name="removeDocumentFromWorkspaceHandler">Removes documents from persistent workspace membership.</param>
    /// <param name="renameWorkspaceHandler">Persists workspace name changes.</param>
    /// <param name="saveTemporaryWorkspaceHandler">Persists a temporary workspace as a persistent workspace.</param>
    /// <param name="updateWorkspaceDescriptionHandler">Persists workspace description changes.</param>
    /// <param name="updateWorkspaceLastActiveDocumentHandler">Persists the last active document selection.</param>
    /// <param name="dialogService">Displays workspace-related dialogs.</param>
    /// <param name="view">The view owned by this presentation.</param>
    /// <param name="logger">Records workspace presentation diagnostics.</param>
    /// <param name="applicationSecuritySession">Provides the current application security-session state.</param>
    /// <param name="securitySessionRevision">The owning security-session revision, or <see langword="null"/> to capture the current revision.</param>
    public WorkspacePresentation(
        Guid workspaceId,
        WorkspaceType workspaceType,
        string? workspaceName,
        string? description,
        IWorkspaceDocumentPresentationFactory documentPresentationFactory,
        ListDocumentsHandler listDocumentsHandler,
        AddDocumentToWorkspaceHandler addDocumentToWorkspaceHandler,
        RemoveDocumentFromWorkspaceHandler removeDocumentFromWorkspaceHandler,
        RenameWorkspaceHandler renameWorkspaceHandler,
        SaveTemporaryWorkspaceHandler saveTemporaryWorkspaceHandler,
        UpdateWorkspaceDescriptionHandler updateWorkspaceDescriptionHandler,
        UpdateWorkspaceLastActiveDocumentHandler updateWorkspaceLastActiveDocumentHandler,
        IWorkspaceDialogService dialogService,
        IWorkspacePresentationView view,
        ILogger<WorkspacePresentation> logger,
        IApplicationSecuritySession applicationSecuritySession,
        long? securitySessionRevision = null)
    {
        ArgumentNullException.ThrowIfNull(documentPresentationFactory);
        ArgumentNullException.ThrowIfNull(listDocumentsHandler);
        ArgumentNullException.ThrowIfNull(addDocumentToWorkspaceHandler);
        ArgumentNullException.ThrowIfNull(removeDocumentFromWorkspaceHandler);
        ArgumentNullException.ThrowIfNull(renameWorkspaceHandler);
        ArgumentNullException.ThrowIfNull(saveTemporaryWorkspaceHandler);
        ArgumentNullException.ThrowIfNull(updateWorkspaceDescriptionHandler);
        ArgumentNullException.ThrowIfNull(updateWorkspaceLastActiveDocumentHandler);
        ArgumentNullException.ThrowIfNull(dialogService);
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(applicationSecuritySession);

        WorkspaceId = workspaceId;
        WorkspaceType = workspaceType;
        WorkspaceName = workspaceName;
        WorkspaceDescription = description;
        _documentPresentationFactory = documentPresentationFactory;
        _listDocumentsHandler = listDocumentsHandler;
        _addDocumentToWorkspaceHandler = addDocumentToWorkspaceHandler;
        _removeDocumentFromWorkspaceHandler = removeDocumentFromWorkspaceHandler;
        _renameWorkspaceHandler = renameWorkspaceHandler;
        _saveTemporaryWorkspaceHandler = saveTemporaryWorkspaceHandler;
        _updateWorkspaceDescriptionHandler = updateWorkspaceDescriptionHandler;
        _updateWorkspaceLastActiveDocumentHandler = updateWorkspaceLastActiveDocumentHandler;
        _dialogService = dialogService;
        _view = view;
        _logger = logger;
        _applicationSecuritySession = applicationSecuritySession;
        _securitySessionRevision =
            securitySessionRevision ??
            applicationSecuritySession.CurrentSnapshot.Revision;

        if (IsTemporary)
        {
            _view.SetTemporaryDocumentPresentation(
                workspaceName ?? UiMessages.DocumentWorkspaceFallbackName);
        }
        else
        {
            _view.SetWorkspaceIdentity(
                workspaceName ?? UiMessages.Workspace,
                description);
        }

        _view.DocumentActivated += OnDocumentActivated;
        _view.NavigationModeChanged += OnNavigationModeChanged;
        _view.AddDocumentsRequested += OnAddDocumentsRequested;
        _view.RemoveDocumentsRequested += OnRemoveDocumentsRequested;
        _view.RemoveDocumentRequested += OnRemoveDocumentRequested;
        _view.UpdateWorkspaceDetailsRequested += OnUpdateWorkspaceDetailsRequested;
        _view.SaveAsWorkspaceRequested += OnSaveAsWorkspaceRequested;
        _view.DocumentInformationRequested += OnDocumentInformationRequested;
        _view.DeleteWorkspaceRequested += OnDeleteWorkspaceRequested;
        _view.CloseWorkspaceRequested += OnCloseWorkspaceRequested;
        _view.CloseDocumentRequested += OnCloseDocumentRequested;

        _applicationSecuritySession.StateChanged +=
            OnApplicationSecuritySessionStateChanged;

        // Close the construction race: the owning revision may have been
        // revoked between factory validation and event subscription.
        ApplicationSecuritySessionSnapshot currentSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        if (!IsSessionRevisionCurrent(_securitySessionRevision))
        {
            OnApplicationSecuritySessionStateChanged(currentSnapshot);
        }
    }

    /// <summary>
    /// Gets the identifier of the workspace represented by this presentation.
    /// </summary>
    public Guid WorkspaceId { get; }

    /// <summary>
    /// Gets the current type of the workspace.
    /// </summary>
    public WorkspaceType WorkspaceType { get; private set; }

    /// <summary>
    /// Gets whether the workspace is currently temporary.
    /// </summary>
    public bool IsTemporary =>
        WorkspaceType == WorkspaceType.Temporary;

    /// <summary>
    /// Gets the current workspace name.
    /// </summary>
    public string? WorkspaceName { get; private set; }

    /// <summary>
    /// Gets the current workspace description.
    /// </summary>
    public string? WorkspaceDescription { get; private set; }

    /// <summary>
    /// Gets the current navigation mode of the workspace presentation.
    /// </summary>
    public WorkspacePresentationNavigationMode NavigationMode { get; private set; } =
        WorkspacePresentationNavigationMode.Tabs;

    /// <summary>
    /// Gets the identifier of the currently active document, if one is active.
    /// </summary>
    public Guid? ActiveDocumentId { get; private set; }

    /// <summary>
    /// Gets the document identifiers belonging to the current workspace membership.
    /// </summary>
    public IReadOnlyCollection<Guid> WorkspaceDocumentIds =>
        _workspaceDocumentIds;

    /// <summary>
    /// Gets the identifiers of documents that currently have a presentation hosted by this workspace.
    /// </summary>
    public IReadOnlyCollection<Guid> PresentedDocumentIds =>
        _documentPresentations.Keys;

    /// <summary>
    /// Gets the document presentations currently owned by this workspace presentation.
    /// </summary>
    public IReadOnlyCollection<WorkspaceDocumentPresentation> DocumentPresentations =>
        _documentPresentations.Values;

    /// <summary>
    /// Gets the security-session revision that owns this presentation.
    /// </summary>
    internal long SecuritySessionRevision => _securitySessionRevision;

    /// <summary>
    /// Gets whether this presentation has been disposed.
    /// </summary>
    internal bool IsDisposed => _disposed;

    /// <summary>
    /// Occurs when a document presentation is removed from the workspace.
    /// </summary>
    public event EventHandler<DocumentRemovedEventArgs> DocumentRemoved = null!;

    /// <summary>
    /// Occurs when the workspace document membership displayed by this presentation is updated.
    /// </summary>
    public event EventHandler WorkspaceDocumentsUpdated = null!;

    /// <summary>
    /// Occurs when the workspace details held by this presentation are updated.
    /// </summary>
    public event EventHandler WorkspaceDetailsUpdated = null!;

    /// <summary>
    /// Occurs when the workspace view requests deletion of the persistent workspace.
    /// </summary>
    public event EventHandler WorkspaceDeleteRequested = null!;

    /// <summary>
    /// Occurs when the workspace view requests that the presentation be closed.
    /// </summary>
    public event EventHandler WorkspaceCloseRequested = null!;

    /// <summary>
    /// Raised when a persistent workspace mutation is rejected because
    /// its expected revision is no longer current.
    /// </summary>
    public event EventHandler<WorkspaceConcurrencyConflictEventArgs>
        WorkspaceConcurrencyConflict = null!;

    /// <summary>
    /// Gets the presentation currently associated with a document.
    /// </summary>
    /// <param name="documentId">The identifier of the document.</param>
    /// <returns>
    /// The existing document presentation, or <see langword="null"/> when the document
    /// does not currently have a presentation.
    /// </returns>
    public WorkspaceDocumentPresentation? GetDocumentPresentation(
        Guid documentId)
    {
        ThrowIfDisposed();

        return _documentPresentations.TryGetValue(
            documentId,
            out WorkspaceDocumentPresentation? presentation)
                ? presentation
                : null;
    }

    /// <summary>
    /// Determines whether a document currently has a presentation hosted by this workspace.
    /// </summary>
    /// <param name="documentId">The identifier of the document.</param>
    /// <returns><see langword="true"/> when the document is presented; otherwise, <see langword="false"/>.</returns>
    public bool ContainsDocument(Guid documentId)
    {
        ThrowIfDisposed();

        return _documentPresentations.ContainsKey(documentId);
    }

    /// <summary>
    /// Determines whether a document belongs to the current workspace membership.
    /// </summary>
    /// <param name="documentId">The identifier of the document.</param>
    /// <returns><see langword="true"/> when the document belongs to the workspace; otherwise, <see langword="false"/>.</returns>
    public bool IsWorkspaceDocument(Guid documentId)
    {
        ThrowIfDisposed();

        return _workspaceDocumentIds.Contains(documentId);
    }

    /// <summary>
    /// Replaces the document membership held by this presentation and updates the view.
    /// </summary>
    /// <param name="documentIds">The document identifiers to include in the presentation's workspace membership.</param>
    /// <param name="cancellationToken">A token used to cancel the document lookup.</param>
    /// <returns>A task that represents the asynchronous update.</returns>
    /// <remarks>
    /// This method updates the presentation's in-memory membership and view.
    /// It does not persist workspace membership changes.
    /// </remarks>
    public async Task SetWorkspaceDocumentsAsync(
        IEnumerable<Guid> documentIds,
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();
        ArgumentNullException.ThrowIfNull(documentIds);

        ApplicationSecuritySessionSnapshot operationSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
        {
            throw new OperationCanceledException(
                "Workspace presentation is not authorized for its owning session revision.",
                cancellationToken);
        }

        Guid[] workspaceDocumentIds =
            [.. documentIds];

        foreach (Guid documentId in workspaceDocumentIds)
        {
            if (documentId == Guid.Empty)
            {
                throw new ArgumentException(
                    "Workspace document ID cannot be empty.",
                    nameof(documentIds));
            }
        }

        HashSet<Guid> requestedDocumentIds =
            [.. workspaceDocumentIds];

        IReadOnlyList<DeskVaultDocument> documents =
            await _listDocumentsHandler.HandleAsync(
                new ListDocumentsQuery(),
                cancellationToken);

        // Workspace disposal can occur while the document lookup is pending.
        // A result obtained under an older session revision must never
        // be published, including when the user has since re-authenticated.
        if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
        {
            return;
        }

        Dictionary<Guid, string> workspaceDocuments =
            documents
                .Where(document =>
                    requestedDocumentIds.Contains(document.Id))
                .ToDictionary(
                    document => document.Id,
                    document => document.FileName);

        // Commit membership only after the session revision is verified.
        _workspaceDocumentIds.Clear();

        foreach (Guid documentId in workspaceDocumentIds)
        {
            _workspaceDocumentIds.Add(documentId);
        }

        _view.SetWorkspaceDocuments(
            workspaceDocuments);
    }

    /// <summary>
    /// Opens a document asynchronously and activates its presentation in the workspace.
    /// </summary>
    /// <param name="documentId">The identifier of the document to open.</param>
    /// <param name="cancellationToken">A token used to cancel the open operation.</param>
    /// <returns>A task that represents the asynchronous open operation.</returns>
    public Task OpenDocumentAsync(
        Guid documentId,
        CancellationToken cancellationToken = default)
    {
        return OpenDocumentCoreAsync(
            documentId,
            activate: true,
            cancellationToken);
    }

    // Opens and hosts a child presentation while fencing asynchronous
    // completion to the security session that started the operation.
    /// <summary>
    /// Opens and hosts a child document presentation within this workspace.
    /// </summary>
    /// <param name="documentId">The identifier of the document to open.</param>
    /// <param name="activate">Whether to activate the document after it is hosted.</param>
    /// <param name="cancellationToken">A token used to cancel the open operation.</param>
    /// <returns>A task representing the asynchronous open operation.</returns>
    /// <remarks>
    /// The operation is bound to the initiating security-session revision. A newly created
    /// child presentation is removed when opening or hosting fails.
    /// </remarks>
    private async Task OpenDocumentCoreAsync(
        Guid documentId,
        bool activate,
        CancellationToken cancellationToken)
    {
        ThrowIfDisposed();

        ApplicationSecuritySessionSnapshot operationSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
        {
            throw new OperationCanceledException(
                "Workspace presentation is not authorized for its owning session revision.",
                cancellationToken);
        }

        bool presentationCreated = false;

        WorkspaceDocumentPresentation presentation;

        if (_documentPresentations.TryGetValue(
                documentId,
                out WorkspaceDocumentPresentation? existingPresentation))
        {
            presentation = existingPresentation;
        }
        else
        {
            presentation = GetOrCreateDocumentPresentation(
                documentId);

            presentationCreated = true;
        }

        try
        {
            await presentation.Presenter.OpenAsync(
                documentId,
                cancellationToken);

            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                throw new OperationCanceledException(
                    "The workspace document-open operation was invalidated.",
                    cancellationToken);
            }

            presentation.View.SetDocumentChromeVisible(!IsTemporary);

            if (IsTemporary &&
                !string.IsNullOrWhiteSpace(presentation.FileName))
            {
                _view.SetTemporaryDocumentPresentation(
                    presentation.FileName);
            }

            _view.AddDocumentPresentation(
                presentation.DocumentId,
                presentation.FileName,
                presentation.HostedForm);

            if (activate)
            {
                ActivateDocumentPresentation(
                    documentId);
            }

            _logger.LogInformation(
                LogMessages.WorkspacePresentationDocumentOpened,
                WorkspaceId,
                documentId);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (presentationCreated)
            {
                RemoveFailedDocumentPresentation(
                    documentId,
                    presentation);
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspacePresentationDocumentOpenFailure,
                LogMessages.WorkspacePresentationDocumentOpenSafeFailure,
                exception);

            throw;
        }
        catch
        {
            if (presentationCreated)
            {
                RemoveFailedDocumentPresentation(
                    documentId,
                    presentation);
            }

            throw;
        }
    }

    /// <summary>
    /// Creates or retrieves a document presentation, hosts it, and activates it.
    /// </summary>
    /// <param name="documentId">The identifier of the document to present.</param>
    /// <returns>The document presentation hosted by this workspace.</returns>
    public WorkspaceDocumentPresentation OpenDocument(
        Guid documentId)
    {
        ThrowIfDisposed();

        if (!IsProtectedAccessAvailable())
        {
            throw new OperationCanceledException(
                "Workspace presentation is not authorized for the current session.");
        }

        bool presentationCreated =
            !_documentPresentations.ContainsKey(documentId);

        WorkspaceDocumentPresentation presentation =
            GetOrCreateDocumentPresentation(documentId);

        try
        {
            _view.AddDocumentPresentation(
                presentation.DocumentId,
                presentation.FileName,
                presentation.HostedForm);

            ActivateDocumentPresentation(
                documentId);

            return presentation;
        }
        catch
        {
            if (presentationCreated)
            {
                RemoveFailedDocumentPresentation(
                    documentId,
                    presentation);
            }

            throw;
        }
    }

    /// <summary>
    /// Activates an already presented document.
    /// </summary>
    /// <param name="documentId">The identifier of the document to activate.</param>
    /// <returns>
    /// <see langword="true"/> when the document is activated; otherwise,
    /// <see langword="false"/> when it is not presented or protected access is unavailable.
    /// </returns>
    public bool ActivateDocument(Guid documentId)
    {
        ThrowIfDisposed();

        if (!IsProtectedAccessAvailable())
        {
            return false;
        }

        if (!_documentPresentations.ContainsKey(documentId))
        {
            return false;
        }

        ActivateDocumentPresentation(
            documentId);

        return true;
    }

    /// <summary>
    /// Activates the workspace and attempts to activate its current active document.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when the active document is activated; otherwise,
    /// <see langword="false"/> when protected access is unavailable or no active document can be activated.
    /// </returns>
    public bool Activate()
    {
        ThrowIfDisposed();

        if (!IsProtectedAccessAvailable())
        {
            return false;
        }

        _view.SetNavigationMode(
            NavigationMode);

        _view.ActivateWorkspace();

        if (ActiveDocumentId is not Guid documentId)
        {
            return false;
        }

        return ActivateDocument(documentId);
    }

    /// <summary>
    /// Changes the navigation mode used by the workspace presentation.
    /// </summary>
    /// <param name="navigationMode">The navigation mode to apply.</param>
    /// <remarks>
    /// Navigation-mode changes are ignored for temporary workspaces.
    /// </remarks>
    public void SetNavigationMode(
        WorkspacePresentationNavigationMode navigationMode)
    {
        ThrowIfDisposed();

        if (!IsProtectedAccessAvailable())
        {
            return;
        }

        if (IsTemporary)
        {
            return;
        }

        if (NavigationMode == navigationMode)
        {
            return;
        }

        NavigationMode = navigationMode;

        _view.SetNavigationMode(
            navigationMode);
    }

    /// <summary>
    /// Removes and disposes the document presentation associated with an identifier.
    /// </summary>
    /// <param name="documentId">The identifier of the document presentation to close.</param>
    /// <returns>
    /// <see langword="true"/> when a presentation was found and removed; otherwise,
    /// <see langword="false"/> when no presentation was registered for the identifier.
    /// </returns>
    /// <remarks>
    /// Cleanup operations are attempted independently. The first cleanup failure
    /// is rethrown after the remaining applicable cleanup operations have been attempted.
    /// </remarks>
    public bool CloseDocumentPresentation(
        Guid documentId)
    {
        ThrowIfDisposed();

        if (!_documentPresentations.Remove(
                documentId,
                out WorkspaceDocumentPresentation? presentation))
        {
            return false;
        }

        Exception? cleanupException = null;

        void TryCleanup(Action cleanup)
        {
            try
            {
                cleanup();
            }
            catch (Exception exception)
            {
                cleanupException ??= exception;
            }
        }

        // Stop receiving child events before detaching or disposing the pair.
        TryCleanup(() =>
            presentation.Presenter.DocumentRemoved -= OnDocumentRemoved);

        // Detach the hosted Form before its owner disposes the presenter and view.
        // Owner disposal must still be attempted when view removal fails.
        TryCleanup(() =>
            _view.RemoveDocumentPresentation(documentId));

        TryCleanup(presentation.Dispose);

        if (ActiveDocumentId == documentId)
        {
            ActiveDocumentId =
                _documentPresentations.Keys.FirstOrDefault();

            if (ActiveDocumentId == Guid.Empty)
            {
                ActiveDocumentId = null;
            }

            if (ActiveDocumentId is Guid nextDocumentId)
            {
                TryCleanup(() =>
                    ActivateDocumentPresentation(nextDocumentId));
            }
        }

        _logger.LogInformation(
            LogMessages.WorkspacePresentationDocumentClosed,
            WorkspaceId,
            documentId);

        // Preserve the first cleanup exception after all applicable cleanup
        // operations have been attempted.
        if (cleanupException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(cleanupException)
                .Throw();
        }

        return true;
    }

    /// <summary>
    /// Releases the workspace view, child document presentations, and associated event subscriptions.
    /// </summary>
    /// <remarks>
    /// Disposal is idempotent. Cleanup is attempted for all owned resources even when
    /// an individual cleanup operation fails.
    /// </remarks>
    /// <summary>
    /// Stops admission of new workspace event operations, awaits current workspace
    /// operations and active-document persistence, then quiesces all child presentations.
    /// </summary>
    /// <returns>A task that completes when this workspace and its child presenters are quiescent.</returns>
    public Task QuiesceAsync()
    {
        TaskCompletionSource completionSource;
        Task[] activeOperationTasks;

        lock (_workspaceQuiescenceSyncRoot)
        {
            ThrowIfDisposed();

            if (_quiescing)
            {
                return _quiescenceTask;
            }

            _quiescing = true;
            completionSource = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _quiescenceTask = completionSource.Task;
            activeOperationTasks = [.. _activeWorkspaceOperations.Select(
                operation => operation.Task)];
        }

        _ = CompleteQuiescenceAsync(
            activeOperationTasks,
            completionSource);

        return completionSource.Task;
    }

    /// <summary>
    /// Reopens workspace and child-document admission after a successful
    /// quiescence barrier has been safely abandoned.
    /// </summary>
    public void ResumeAfterQuiescence()
    {
        WorkspaceDocumentPresentation[] documentPresentations;

        lock (_workspaceQuiescenceSyncRoot)
        {
            ThrowIfDisposed();

            if (!_quiescing)
            {
                return;
            }

            if (!_quiescenceTask.IsCompletedSuccessfully ||
                _activeWorkspaceOperations.Count != 0)
            {
                throw new InvalidOperationException(
                    "Workspace admission cannot resume before its quiescence barrier completes successfully.");
            }

            documentPresentations = [.. _documentPresentations.Values];
        }

        foreach (WorkspaceDocumentPresentation presentation in documentPresentations)
        {
            presentation.ResumeAfterQuiescence();
        }

        lock (_workspaceQuiescenceSyncRoot)
        {
            ThrowIfDisposed();
            _quiescing = false;
            _quiescenceTask = Task.CompletedTask;
        }
    }

    /// <summary>
    /// Awaits workspace operations and active-document persistence before quiescing children.
    /// </summary>
    /// <param name="activeOperationTasks">The workspace operations admitted before the barrier.</param>
    /// <param name="completionSource">The completion source shared with concurrent callers.</param>
    private async Task CompleteQuiescenceAsync(
        Task[] activeOperationTasks,
        TaskCompletionSource completionSource)
    {
        try
        {
            await Task.WhenAll(activeOperationTasks);

            Task activeDocumentPersistenceTask;
            lock (_activeDocumentPersistenceSync)
            {
                activeDocumentPersistenceTask = _activeDocumentPersistenceTask;
            }

            await activeDocumentPersistenceTask;

            // Workspace event operations have drained, so this is the stable child snapshot.
            WorkspaceDocumentPresentation[] documentPresentations =
                [.. _documentPresentations.Values];

            Task[] childQuiescenceTasks = [.. documentPresentations.Select(
                presentation => presentation.QuiesceAsync())];

            await Task.WhenAll(childQuiescenceTasks);

            lock (_workspaceQuiescenceSyncRoot)
            {
                if (_activeWorkspaceOperations.Count != 0)
                {
                    throw new InvalidOperationException(
                        "Workspace event operations remained active after quiescence completed.");
                }
            }

            completionSource.TrySetResult();
        }
        catch (Exception exception)
        {
            completionSource.TrySetException(exception);
        }
    }

    /// <summary>
    /// Registers one workspace event operation unless disposal or quiescence has closed admission.
    /// </summary>
    /// <returns>The operation completion source, or null when admission is closed.</returns>
    private TaskCompletionSource? TryBeginWorkspaceOperation()
    {
        lock (_workspaceQuiescenceSyncRoot)
        {
            if (_disposed || _quiescing)
            {
                return null;
            }

            var completionSource = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

            _activeWorkspaceOperations.Add(completionSource);
            return completionSource;
        }
    }

    /// <summary>
    /// Removes and signals one workspace event operation.
    /// </summary>
    /// <param name="completionSource">The operation completion source to release.</param>
    private void CompleteWorkspaceOperation(
        TaskCompletionSource completionSource)
    {
        lock (_workspaceQuiescenceSyncRoot)
        {
            _activeWorkspaceOperations.Remove(completionSource);
            completionSource.TrySetResult();
        }
    }

    /// <summary>
    /// Starts one tracked asynchronous workspace event operation and observes all failures.
    /// </summary>
    /// <param name="operation">The asynchronous workspace operation to run.</param>
    private void StartTrackedWorkspaceOperation(
        Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        TaskCompletionSource? completionSource =
            TryBeginWorkspaceOperation();

        if (completionSource is null)
        {
            return;
        }

        _ = RunTrackedWorkspaceOperationAsync(
            operation,
            completionSource);
    }

    /// <summary>
    /// Runs one admitted workspace operation and always releases its tracking entry.
    /// </summary>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <param name="completionSource">The tracking entry to complete in the finally block.</param>
    private async Task RunTrackedWorkspaceOperationAsync(
        Func<Task> operation,
        TaskCompletionSource completionSource)
    {
        try
        {
            await operation();
        }
        catch (Exception exception)
        {
            // Event dispatch must not leave an unobserved task or an incomplete quiescence signal.
            try
            {
                _logger.LogError(
                    "Workspace event operation failed. FailureType={FailureType}",
                    exception.GetType().Name);
            }
            catch (Exception)
            {
                // Diagnostic logging cannot replace the workspace cleanup barrier.
            }
        }
        finally
        {
            CompleteWorkspaceOperation(
                completionSource);
        }
    }

    /// <summary>
    /// Gets whether workspace event admission is currently closed.
    /// </summary>
    private bool IsQuiescing
    {
        get
        {
            lock (_workspaceQuiescenceSyncRoot)
            {
                return _quiescing;
            }
        }
    }
    /// <summary>
    /// Disposes the workspace presentation and releases its event subscriptions, document presentations,
    /// and operation resources.
    /// </summary>
    public void Dispose()
    {
        lock (_workspaceQuiescenceSyncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _quiescing = true;
        }

        Interlocked.Increment(
            ref _activeDocumentSelectionVersion);

        Exception? disposalException = null;

        void TryCleanup(Action cleanup)
        {
            try
            {
                cleanup();
            }
            catch (Exception exception)
            {
                disposalException ??= exception;
            }
        }

        // Cancellation callbacks are external cleanup participants and can
        // throw. Capture that failure without preventing event detachment,
        // retained-state clearing, child disposal, or view disposal.
        TryCleanup(_lifetimeCancellationTokenSource.Cancel);

        // Detach workspace event handlers independently.
        TryCleanup(() =>
            _applicationSecuritySession.StateChanged -=
                OnApplicationSecuritySessionStateChanged);

        TryCleanup(() =>
            _view.DocumentActivated -= OnDocumentActivated);

        TryCleanup(() =>
            _view.NavigationModeChanged -= OnNavigationModeChanged);

        TryCleanup(() =>
            _view.AddDocumentsRequested -= OnAddDocumentsRequested);

        TryCleanup(() =>
            _view.RemoveDocumentsRequested -= OnRemoveDocumentsRequested);

        TryCleanup(() =>
            _view.RemoveDocumentRequested -= OnRemoveDocumentRequested);

        TryCleanup(() =>
            _view.UpdateWorkspaceDetailsRequested -= OnUpdateWorkspaceDetailsRequested);

        TryCleanup(() =>
            _view.SaveAsWorkspaceRequested -= OnSaveAsWorkspaceRequested);

        TryCleanup(() =>
            _view.DocumentInformationRequested -= OnDocumentInformationRequested);

        TryCleanup(() =>
            _view.DeleteWorkspaceRequested -= OnDeleteWorkspaceRequested);

        TryCleanup(() =>
            _view.CloseWorkspaceRequested -= OnCloseWorkspaceRequested);

        TryCleanup(() =>
            _view.CloseDocumentRequested -= OnCloseDocumentRequested);

        // Snapshot and clear retained workspace state before disposing children.
        WorkspaceDocumentPresentation[] documentPresentations =
            [.. _documentPresentations.Values];

        _documentPresentations.Clear();
        _workspaceDocumentIds.Clear();

        ActiveDocumentId = null;
        WorkspaceName = null;
        WorkspaceDescription = null;

        // Detach every hosted document Form before disposing its owner.
        TryCleanup(_view.ClearPresentation);

        // One failing document presentation must not prevent cleanup of others.
        foreach (WorkspaceDocumentPresentation presentation
            in documentPresentations)
        {
            TryCleanup(() =>
                presentation.Presenter.DocumentRemoved -= OnDocumentRemoved);

            TryCleanup(presentation.Dispose);
        }

        // Always attempt workspace-view cleanup and disposal.
        TryCleanup(_view.Dispose);

        _logger.LogDebug(
            LogMessages.WorkspacePresentationDisposed,
            WorkspaceId);

        // Preserve the original exception and stack trace.
        if (disposalException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(disposalException)
                .Throw();
        }
    }

    // Reuses an existing child or registers a newly created presentation
    // and attaches its removal notification before returning it.
    /// <summary>
    /// Retrieves an existing child presentation or creates and registers a new one.
    /// </summary>
    /// <param name="documentId">The identifier of the document to present.</param>
    /// <returns>The registered document presentation.</returns>
    /// <remarks>
    /// Attaches the child removal notification before registering the presentation.
    /// </remarks>
    private WorkspaceDocumentPresentation GetOrCreateDocumentPresentation(
        Guid documentId)
    {
        if (_documentPresentations.TryGetValue(
                documentId,
                out WorkspaceDocumentPresentation? existing))
        {
            return existing;
        }

        WorkspaceDocumentPresentation presentation =
            _documentPresentationFactory.Create(
                documentId,
                _securitySessionRevision);

        presentation.Presenter.DocumentRemoved +=
            OnDocumentRemoved;

        _documentPresentations.Add(
            documentId,
            presentation);

        return presentation;
    }

    // Rolls back a partially created child presentation without replacing
    // the original failure that caused the open or hosting operation to fail.
    /// <summary>
    /// Removes and disposes a child presentation whose creation or hosting operation failed.
    /// </summary>
    /// <param name="documentId">The identifier under which the child presentation was registered.</param>
    /// <param name="presentation">The child presentation being rolled back.</param>
    /// <remarks>
    /// Removes the registration only when it still refers to the supplied instance.
    /// Cleanup failures are logged without replacing the original operation failure.
    /// </remarks>
    private void RemoveFailedDocumentPresentation(
        Guid documentId,
        WorkspaceDocumentPresentation presentation)
    {
        if (!_documentPresentations.TryGetValue(
                documentId,
                out WorkspaceDocumentPresentation? registeredPresentation) ||
            !ReferenceEquals(
                registeredPresentation,
                presentation))
        {
            return;
        }

        _documentPresentations.Remove(documentId);

        registeredPresentation.Presenter.DocumentRemoved -=
            OnDocumentRemoved;

        Exception? cleanupException = null;

        try
        {
            _view.RemoveDocumentPresentation(
                documentId);
        }
        catch (Exception exception)
        {
            cleanupException = exception;
        }

        try
        {
            registeredPresentation.Dispose();
        }
        catch (Exception exception)
        {
            cleanupException =
                cleanupException is null
                    ? exception
                    : new AggregateException(
                        cleanupException,
                        exception);
        }

        // Cleanup failures are diagnosed safely without replacing
        // the original document-open or hosting exception.
        if (cleanupException is not null)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspacePresentationDocumentOpenFailure,
                LogMessages.WorkspacePresentationDocumentOpenSafeFailure,
                cleanupException);
        }
    }

    /// <summary>
    /// Activates a hosted document in the workspace view and updates the active document identifier.
    /// </summary>
    /// <param name="documentId">The identifier of the document to activate.</param>
    private void ActivateDocumentPresentation(
        Guid documentId)
    {
        _view.ActivateDocumentPresentation(
            documentId);

        ActiveDocumentId = documentId;
    }

    // Chains active-document persistence requests so their writes are
    // processed in selection order.
    /// <summary>
    /// Adds an active-document persistence request to the ordered persistence chain.
    /// </summary>
    /// <param name="documentId">The identifier of the selected document.</param>
    /// <param name="expectedSessionRevision">The security-session revision that initiated the selection.</param>
    /// <param name="selectionVersion">The selection version assigned to this request.</param>
    /// <returns>The task representing this persistence request.</returns>
    /// <remarks>
    /// Each request is chained after the preceding request so persistence follows selection order.
    /// </remarks>
    private Task PersistActiveDocumentSelectionAsync(
        Guid documentId,
        long expectedSessionRevision,
        long selectionVersion)
    {
        lock (_activeDocumentPersistenceSync)
        {
            _activeDocumentPersistenceTask =
                PersistActiveDocumentSelectionAfterAsync(
                    _activeDocumentPersistenceTask,
                    documentId,
                    expectedSessionRevision,
                    selectionVersion);

            return _activeDocumentPersistenceTask;
        }
    }

    // Persists a selection only while its selection version, active document
    // and owning security-session revision remain current.
    /// <summary>
    /// Persists an active-document selection after the preceding persistence request completes.
    /// </summary>
    /// <param name="previousPersistenceTask">The preceding task in the persistence chain.</param>
    /// <param name="documentId">The identifier of the selected document.</param>
    /// <param name="expectedSessionRevision">The security-session revision that initiated the selection.</param>
    /// <param name="selectionVersion">The selection version assigned to this request.</param>
    /// <returns>A task representing the conditional persistence operation.</returns>
    /// <remarks>
    /// Writes only while the selection version, active document and owning session remain current.
    /// A revision conflict is forwarded to the workspace owner instead of being left unobserved.
    /// </remarks>
    private async Task PersistActiveDocumentSelectionAfterAsync(
        Task previousPersistenceTask,
        Guid documentId,
        long expectedSessionRevision,
        long selectionVersion)
    {
        try
        {
            await previousPersistenceTask;
        }
        catch (OperationCanceledException)
        {
        }
        catch
        {
            // The preceding activation reports its own persistence failure.
            // A failed update must not prevent a later selection from being saved.
        }

        CancellationToken cancellationToken =
            _lifetimeCancellationTokenSource.Token;

        cancellationToken.ThrowIfCancellationRequested();

        if (selectionVersion !=
                Interlocked.Read(ref _activeDocumentSelectionVersion) ||
            !IsSessionRevisionCurrent(expectedSessionRevision) ||
            ActiveDocumentId != documentId)
        {
            return;
        }

        try
        {
            await _updateWorkspaceLastActiveDocumentHandler.HandleAsync(
                new UpdateWorkspaceLastActiveDocumentCommand(
                    WorkspaceId,
                    documentId),
                cancellationToken);
        }
        catch (WorkspaceConcurrencyConflictException exception)
        {
            // Active-document selection is persisted asynchronously.
            // Surface the conflict rather than leaving it as an unobserved
            // failed selection task.
            NotifyWorkspaceConcurrencyConflict(
                exception,
                expectedSessionRevision);

            return;
        }

        if (!IsSessionRevisionCurrent(expectedSessionRevision) ||
            selectionVersion !=
                Interlocked.Read(ref _activeDocumentSelectionVersion) ||
            ActiveDocumentId != documentId)
        {
            return;
        }
    }

    /// <summary>
    /// Adds the documents selected for a persistent workspace.
    /// </summary>
    /// <param name="sender">The object that raised the request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Stops processing the selected documents after the first revision conflict
    /// and notifies the workspace owner so the user can choose an explicit refresh.
    /// </remarks>
    private void OnAddDocumentsRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedWorkspaceOperation(
            () => OnAddDocumentsRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the document-addition workflow admitted by the workspace event boundary.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data.</param>
    private async Task OnAddDocumentsRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        ApplicationSecuritySessionSnapshot operationSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        if (!IsSessionRevisionCurrent(operationSnapshot.Revision) ||
            _disposed ||
            IsTemporary)
        {
            return;
        }

        try
        {
            IReadOnlyList<DeskVault.Domain.Documents.Document> documents =
                await _listDocumentsHandler.HandleAsync(
                    new ListDocumentsQuery());

            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            WorkspaceDocumentSelectionResult? result =
                _dialogService.ShowDocumentPicker(
                    documents,
                    _workspaceDocumentIds,
                    operationSnapshot.Revision);

            // A modal picker may have remained open across a lock transition.
            if (!IsSessionRevisionCurrent(operationSnapshot.Revision) ||
                result is null)
            {
                return;
            }

            List<Guid> addedDocumentIds = [];

            foreach (Guid documentId in result.SelectedDocumentIds)
            {
                if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
                {
                    return;
                }

                AddDocumentToWorkspaceResult addResult =
                    await _addDocumentToWorkspaceHandler.HandleAsync(
                        new AddDocumentToWorkspaceCommand(
                            WorkspaceId,
                            documentId));

                if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
                {
                    return;
                }

                if (addResult.Status !=
                    AddDocumentToWorkspaceResultStatus.Success)
                {
                    _logger.LogWarning(
                        LogMessages.WorkspacePresentationDocumentAddRejected,
                        WorkspaceId,
                        documentId);

                    continue;
                }

                _workspaceDocumentIds.Add(documentId);
                addedDocumentIds.Add(documentId);

                _logger.LogInformation(
                    LogMessages.WorkspacePresentationDocumentAdded,
                    WorkspaceId,
                    documentId);
            }

            if (addedDocumentIds.Count == 0 ||
                !IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            await SetWorkspaceDocumentsAsync(
                _workspaceDocumentIds);

            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            foreach (Guid documentId in addedDocumentIds)
            {
                if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
                {
                    return;
                }

                await OpenDocumentAsync(documentId);

                if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
                {
                    return;
                }
            }

            if (IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                WorkspaceDocumentsUpdated?.Invoke(
                    this,
                    EventArgs.Empty);
            }
        }
        catch (WorkspaceConcurrencyConflictException exception)
        {
            // Stop processing selected documents after the first conflict.
            // The owner can offer an explicit refresh; no selection is replayed.
            NotifyWorkspaceConcurrencyConflict(
                exception,
                operationSnapshot.Revision);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            // Do not report an obsolete operation as a current-session failure.
            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspacePresentationAddDocumentsFailure,
                LogMessages.WorkspacePresentationAddDocumentsSafeFailure,
                exception);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Removes the documents selected for removal from a persistent workspace.
    /// </summary>
    /// <param name="sender">The object that raised the request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Stops processing the selected removals after the first revision conflict
    /// and forwards the conflict to the workspace owner.
    /// </remarks>
    private void OnRemoveDocumentsRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedWorkspaceOperation(
            () => OnRemoveDocumentsRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the document-removal workflow admitted by the workspace event boundary.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data.</param>
    private async Task OnRemoveDocumentsRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        ApplicationSecuritySessionSnapshot operationSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        if (!IsSessionRevisionCurrent(operationSnapshot.Revision) ||
            _disposed ||
            IsTemporary)
        {
            return;
        }

        try
        {
            IReadOnlyList<DeskVault.Domain.Documents.Document> documents =
                await _listDocumentsHandler.HandleAsync(
                    new ListDocumentsQuery());

            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            IReadOnlyList<DeskVault.Domain.Documents.Document> workspaceDocuments =
                [.. documents
                    .Where(document =>
                        _workspaceDocumentIds.Contains(document.Id))
                    .OrderBy(document => document.FileName)];

            WorkspaceDocumentSelectionResult? result =
                _dialogService.ShowDocumentRemoval(
                    workspaceDocuments,
                    operationSnapshot.Revision);

            // A modal dialog may return after the session has changed.
            if (!IsSessionRevisionCurrent(operationSnapshot.Revision) ||
                result is null)
            {
                return;
            }

            foreach (Guid documentId in result.SelectedDocumentIds)
            {
                if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
                {
                    return;
                }

                RemoveDocumentFromWorkspaceResult removeResult =
                    await _removeDocumentFromWorkspaceHandler.HandleAsync(
                        new RemoveDocumentFromWorkspaceCommand(
                            WorkspaceId,
                            documentId));

                if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
                {
                    return;
                }

                if (removeResult.Status !=
                    RemoveDocumentFromWorkspaceResultStatus.Success)
                {
                    _logger.LogWarning(
                        LogMessages.WorkspacePresentationDocumentRemoveRejected,
                        WorkspaceId,
                        documentId);

                    continue;
                }

                _workspaceDocumentIds.Remove(documentId);

                CloseDocumentPresentation(
                    documentId);

                _logger.LogInformation(
                    LogMessages.WorkspacePresentationDocumentRemoved,
                    WorkspaceId,
                    documentId);
            }

            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            await SetWorkspaceDocumentsAsync(
                _workspaceDocumentIds);

            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            WorkspaceDocumentsUpdated?.Invoke(
                this,
                EventArgs.Empty);
        }
        catch (WorkspaceConcurrencyConflictException exception)
        {
            // Stop processing selected removals after the first conflict.
            NotifyWorkspaceConcurrencyConflict(
                exception,
                operationSnapshot.Revision);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspacePresentationRemoveDocumentsFailure,
                LogMessages.WorkspacePresentationRemoveDocumentsSafeFailure,
                exception);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Forwards a document-removal request from the active document in a temporary workspace.
    /// </summary>
    /// <param name="sender">The object that raised the request.</param>
    /// <param name="e">The event data.</param>
    private void OnRemoveDocumentRequested(
        object? sender,
        EventArgs e)
    {
        if (IsQuiescing ||
            !IsProtectedAccessAvailable() ||
            !IsTemporary)
        {
            return;
        }

        WorkspaceDocumentPresentation? presentation =
            GetActiveDocumentPresentation();

        if (presentation is null)
        {
            return;
        }

        presentation.Presenter.RequestRemoveDocument();
    }

    /// <summary>
    /// Saves the temporary workspace as a persistent workspace using the supplied workspace details.
    /// </summary>
    /// <param name="sender">The object that raised the request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Revalidates the owning security-session revision after the modal dialog and
    /// asynchronous persistence operation before updating the presentation.
    /// </remarks>
    private void OnSaveAsWorkspaceRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedWorkspaceOperation(
            () => OnSaveAsWorkspaceRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the temporary-workspace save workflow admitted by the workspace event boundary.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data.</param>
    private async Task OnSaveAsWorkspaceRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        ApplicationSecuritySessionSnapshot operationSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        if (!IsSessionRevisionCurrent(operationSnapshot.Revision) ||
            _disposed ||
            !IsTemporary)
        {
            return;
        }

        try
        {
            string currentName =
                WorkspaceName ?? string.Empty;

            WorkspaceDetailsDialogResult? dialogResult =
                _dialogService.ShowWorkspaceDetails(
                    currentName,
                    WorkspaceDescription,
                    UiMessages.SaveAsWorkspace,
                    operationSnapshot.Revision);

            // The session may have changed while the modal dialog was open.
            if (!IsSessionRevisionCurrent(operationSnapshot.Revision) ||
                dialogResult is null)
            {
                return;
            }

            SaveTemporaryWorkspaceResult result =
                await _saveTemporaryWorkspaceHandler.HandleAsync(
                    new SaveTemporaryWorkspaceCommand(
                        WorkspaceId,
                        dialogResult.WorkspaceName,
                        dialogResult.WorkspaceDescription));

            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            if (result.Status !=
                SaveTemporaryWorkspaceResultStatus.Success ||
                result.Workspace is null)
            {
                _logger.LogWarning(
                    LogMessages.WorkspacePresentationSaveAsRejected,
                    WorkspaceId);

                return;
            }

            WorkspaceType =
                result.Workspace.TypeOfWorkspace;

            WorkspaceName =
                result.Workspace.Name;

            WorkspaceDescription =
                result.Workspace.Description;

            _view.SetWorkspaceIdentity(
                WorkspaceName ?? UiMessages.Workspace,
                WorkspaceDescription);

            foreach (WorkspaceDocumentPresentation childPresentation in
                     _documentPresentations.Values)
            {
                childPresentation.View.SetDocumentChromeVisible(true);
            }

            WorkspaceDetailsUpdated?.Invoke(
                this,
                EventArgs.Empty);

            _logger.LogInformation(
                LogMessages.WorkspacePresentationSavedAsWorkspace,
                WorkspaceId);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspacePresentationSaveAsWorkspaceFailure,
                LogMessages.WorkspacePresentationSaveAsWorkspaceSafeFailure,
                exception);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Requests document information from the active child document presentation.
    /// </summary>
    /// <param name="sender">The object that raised the request.</param>
    /// <param name="e">The event data.</param>
    private void OnDocumentInformationRequested(
        object? sender,
        EventArgs e)
    {
        if (IsQuiescing || !IsProtectedAccessAvailable())
        {
            return;
        }

        WorkspaceDocumentPresentation? presentation =
            GetActiveDocumentPresentation();

        presentation?.Presenter.ShowDocumentInformation();
    }

    /// <summary>
    /// Starts the workspace-details update flow for a persistent workspace.
    /// </summary>
    /// <param name="sender">The object that raised the request.</param>
    /// <param name="e">The event data.</param>
    private void OnUpdateWorkspaceDetailsRequested(
        object? sender,
        EventArgs e)
    {
        if (IsQuiescing ||
            !IsProtectedAccessAvailable() ||
            IsTemporary)
        {
            return;
        }

        StartTrackedWorkspaceOperation(UpdateWorkspaceDetailsCoreAsync);
    }

    // Applies the requested workspace detail changes and stops processing
    // further fields when a revision conflict is detected.
    /// <summary>
    /// Collects workspace detail changes and applies the changed fields to persistence.
    /// </summary>
    /// <remarks>
    /// Applies name and description changes sequentially. When a mutation reports
    /// a revision conflict, the remaining field update is not attempted and the
    /// conflict is forwarded to the workspace owner.
    /// </remarks>
    private async Task UpdateWorkspaceDetailsCoreAsync()
    {
        ApplicationSecuritySessionSnapshot operationSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        if (!IsSessionRevisionCurrent(operationSnapshot.Revision) ||
            _disposed)
        {
            return;
        }

        try
        {
            string currentName =
                WorkspaceName ?? string.Empty;

            WorkspaceDetailsDialogResult? dialogResult =
                _dialogService.ShowWorkspaceDetails(
                    currentName,
                    WorkspaceDescription,
                    UiMessages.UpdateWorkspaceDetailsTitle,
                    operationSnapshot.Revision);

            // The session may have changed while the modal dialog was open.
            if (!IsSessionRevisionCurrent(operationSnapshot.Revision) ||
                dialogResult is null)
            {
                return;
            }

            string updatedName =
                dialogResult.WorkspaceName;

            string? updatedDescription =
                dialogResult.WorkspaceDescription;

            bool nameChanged =
                !string.Equals(
                    currentName,
                    updatedName,
                    StringComparison.Ordinal);

            bool descriptionChanged =
                !string.Equals(
                    WorkspaceDescription,
                    updatedDescription,
                    StringComparison.Ordinal);

            if (!nameChanged && !descriptionChanged)
            {
                return;
            }

            bool updateSucceeded = true;

            if (nameChanged)
            {
                RenameWorkspaceResult renameResult =
                    await _renameWorkspaceHandler.HandleAsync(
                        new RenameWorkspaceCommand(
                            WorkspaceId,
                            updatedName));

                if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
                {
                    return;
                }

                if (renameResult.Status ==
                    RenameWorkspaceResultStatus.Success)
                {
                    WorkspaceName =
                        updatedName;
                }
                else
                {
                    updateSucceeded = false;
                }
            }

            if (descriptionChanged)
            {
                if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
                {
                    return;
                }

                UpdateWorkspaceDescriptionResult descriptionResult =
                    await _updateWorkspaceDescriptionHandler.HandleAsync(
                        new UpdateWorkspaceDescriptionCommand(
                            WorkspaceId,
                            updatedDescription));

                if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
                {
                    return;
                }

                if (descriptionResult.Status ==
                    UpdateWorkspaceDescriptionResultStatus.Success)
                {
                    WorkspaceDescription =
                        updatedDescription;
                }
                else
                {
                    updateSucceeded = false;
                }
            }

            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            _view.SetWorkspaceIdentity(
                WorkspaceName ?? UiMessages.Workspace,
                WorkspaceDescription);

            if (updateSucceeded)
            {
                WorkspaceDetailsUpdated?.Invoke(
                    this,
                    EventArgs.Empty);

                _logger.LogInformation(
                    LogMessages.WorkspacePresentationDetailsUpdated,
                    WorkspaceId);
            }
            else
            {
                _logger.LogWarning(
                    LogMessages.WorkspacePresentationDetailsUpdateRejected,
                    WorkspaceId);
            }
        }
        catch (WorkspaceConcurrencyConflictException exception)
        {
            // Do not continue applying the other field after a conflict.
            // The owner will decide whether to reload the latest aggregate.
            NotifyWorkspaceConcurrencyConflict(
                exception,
                operationSnapshot.Revision);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspacePresentationUpdateDetailsFailure,
                LogMessages.WorkspacePresentationUpdateDetailsSafeFailure,
                exception);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Raises the workspace deletion request for the owning presenter.
    /// </summary>
    /// <param name="sender">The object that raised the request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Deletion is handled by the workspace owner; this presentation does not
    /// delete the persisted workspace itself.
    /// </remarks>
    private void OnDeleteWorkspaceRequested(
        object? sender,
        EventArgs e)
    {
        if (IsQuiescing ||
            !IsProtectedAccessAvailable() ||
            IsTemporary)
        {
            return;
        }

        WorkspaceDeleteRequested?.Invoke(
            this,
            EventArgs.Empty);
    }

    /// <summary>
    /// Raises a request for the owning presenter to close this workspace presentation.
    /// </summary>
    /// <param name="sender">The object that raised the request.</param>
    /// <param name="e">The event data.</param>
    private void OnCloseWorkspaceRequested(
        object? sender,
        EventArgs e)
    {
        if (IsQuiescing || !IsProtectedAccessAvailable())
        {
            return;
        }

        WorkspaceCloseRequested?.Invoke(
            this,
            EventArgs.Empty);
    }

    /// <summary>
    /// Raises a workspace-close request when the active document requests closure in a temporary workspace.
    /// </summary>
    /// <param name="sender">The object that raised the request.</param>
    /// <param name="e">The event data.</param>
    private void OnCloseDocumentRequested(
        object? sender,
        EventArgs e)
    {
        if (IsQuiescing ||
            !IsProtectedAccessAvailable() ||
            !IsTemporary)
        {
            return;
        }

        WorkspaceCloseRequested?.Invoke(
            this,
            EventArgs.Empty);
    }

    // Loads a document when necessary, then activates and persists it only
    // if the user's selection has not been superseded by a later selection.
    /// <summary>
    /// Activates the selected workspace document and persists it as the last active document.
    /// </summary>
    /// <param name="sender">The object that raised the activation event.</param>
    /// <param name="e">The activated document identifier.</param>
    /// <remarks>
    /// Uses a selection version and the owning security-session revision to prevent
    /// a slower, superseded activation from replacing a later document selection.
    /// </remarks>
    private void OnDocumentActivated(
        object? sender,
        DocumentActivatedEventArgs e)
    {
        StartTrackedWorkspaceOperation(
            () => OnDocumentActivatedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the document-activation workflow admitted by the workspace event boundary.
    /// </summary>
    /// <param name="sender">The object that raised the activation event.</param>
    /// <param name="e">The activated document event data.</param>
    private async Task OnDocumentActivatedCoreAsync(
        object? sender,
        DocumentActivatedEventArgs e)
    {
        ApplicationSecuritySessionSnapshot operationSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        if (!IsSessionRevisionCurrent(operationSnapshot.Revision) ||
            _disposed ||
            IsTemporary ||
            !_workspaceDocumentIds.Contains(e.DocumentId))
        {
            return;
        }

        long selectionVersion =
            Interlocked.Increment(
                ref _activeDocumentSelectionVersion);

        try
        {
            if (_documentPresentations.ContainsKey(e.DocumentId))
            {
                if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
                {
                    return;
                }

                ActiveDocumentId = e.DocumentId;
            }
            else
            {
                // Load first; activate only if this remains the latest user selection.
                await OpenDocumentCoreAsync(
                    e.DocumentId,
                    activate: false,
                    _lifetimeCancellationTokenSource.Token);

                if (!IsSessionRevisionCurrent(operationSnapshot.Revision) ||
                    selectionVersion !=
                        Interlocked.Read(ref _activeDocumentSelectionVersion))
                {
                    if (ActiveDocumentId is Guid activeDocumentId &&
                        _documentPresentations.ContainsKey(activeDocumentId))
                    {
                        ActivateDocumentPresentation(activeDocumentId);
                    }

                    return;
                }

                ActivateDocumentPresentation(e.DocumentId);
            }

            if (!IsSessionRevisionCurrent(operationSnapshot.Revision) ||
                selectionVersion !=
                    Interlocked.Read(ref _activeDocumentSelectionVersion) ||
                ActiveDocumentId != e.DocumentId)
            {
                return;
            }

            await PersistActiveDocumentSelectionAsync(
                e.DocumentId,
                operationSnapshot.Revision,
                selectionVersion);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            if (!IsSessionRevisionCurrent(operationSnapshot.Revision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspacePresentationActivateDocumentFailure,
                LogMessages.WorkspacePresentationActivateDocumentSafeFailure,
                exception);
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>
    /// Applies a navigation-mode change raised by the workspace view.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The selected navigation mode.</param>
    /// <remarks>Navigation-mode changes are ignored for temporary workspaces.</remarks>
    private void OnNavigationModeChanged(
        object? sender,
        NavigationModeChangedEventArgs e)
    {
        if (IsTemporary)
        {
            return;
        }

        NavigationMode = e.NavigationMode;
    }

    /// <summary>
    /// Handles removal of a child document presentation and updates workspace membership notifications.
    /// </summary>
    /// <param name="sender">The child document presenter that raised the removal event.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Closes the matching child presentation, removes its identifier from the
    /// in-memory membership and notifies the workspace owner of the removal.
    /// </remarks>
    private void OnDocumentRemoved(
        object? sender,
        EventArgs e)
    {
        if (sender is not Presenters.DocumentWorkspacePresenter presenter)
        {
            return;
        }

        WorkspaceDocumentPresentation? presentation =
            _documentPresentations.Values.FirstOrDefault(
                candidate =>
                    ReferenceEquals(
                        candidate.Presenter,
                        presenter));

        if (presentation is null)
        {
            return;
        }

        Guid documentId =
            presentation.DocumentId;

        CloseDocumentPresentation(
            documentId);

        _workspaceDocumentIds.Remove(
            documentId);

        DocumentRemoved?.Invoke(
            this,
            new DocumentRemovedEventArgs(
                documentId));

        WorkspaceDocumentsUpdated?.Invoke(
            this,
            EventArgs.Empty);

        if (IsTemporary)
        {
            WorkspaceCloseRequested?.Invoke(
                this,
                EventArgs.Empty);
        }
    }

    /// <summary>
    /// Retrieves the child presentation associated with the active document.
    /// </summary>
    /// <returns>The active document presentation, or <see langword="null"/> when no document is active.</returns>
    private WorkspaceDocumentPresentation? GetActiveDocumentPresentation()
    {
        if (ActiveDocumentId is not Guid documentId)
        {
            return null;
        }

        return GetDocumentPresentation(
            documentId);
    }

    /// <summary>
    /// Invalidates this presentation when its owning security session is revoked or superseded.
    /// </summary>
    /// <param name="notification">The security-session snapshot that triggered the notification.</param>
    /// <remarks>
    /// Cancels pending work and schedules disposal on the workspace view's owning UI thread.
    /// </remarks>
    private void OnApplicationSecuritySessionStateChanged(
        ApplicationSecuritySessionSnapshot notification)
    {
        // Ignore notifications that predate the presentation's owning session.
        if (notification.Revision < _securitySessionRevision ||
            (notification.Revision == _securitySessionRevision &&
             notification.IsProtectedAccessAvailable))
        {
            return;
        }

        Interlocked.Increment(
            ref _activeDocumentSelectionVersion);

        // Cancellation must not prevent cleanup from being scheduled on the
        // workspace view's owning UI thread.
        try
        {
            _lifetimeCancellationTokenSource.Cancel();
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Workspace presentation cancellation after session revocation failed. FailureType={FailureType}",
                exception.GetType().Name);
        }

        try
        {
            _view.PostToUi(() =>
            {
                if (_disposed ||
                    IsSessionRevisionCurrent(_securitySessionRevision))
                {
                    return;
                }

                try
                {
                    // A workspace presentation is permanently bound to the
                    // revision that created it. Dispose it on its owning UI
                    // thread rather than leaving stale tabs or metadata visible.
                    Dispose();
                }
                catch (Exception exception)
                {
                    _logger.LogError(
                        "Workspace presentation cleanup after session revocation failed. FailureType={FailureType}",
                        exception.GetType().Name);
                }
            });
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Workspace presentation could not schedule session-revocation cleanup. FailureType={FailureType}",
                exception.GetType().Name);
        }
    }

    /// <summary>
    /// Determines whether the security session that owns this presentation still permits protected access.
    /// </summary>
    /// <returns><see langword="true"/> when the owning session remains authorized; otherwise, <see langword="false"/>.</returns>
    private bool IsProtectedAccessAvailable()
    {
        return IsSessionRevisionCurrent(
            _securitySessionRevision);
    }

    /// <summary>
    /// Determines whether the supplied revision matches this presentation's currently authorized session.
    /// </summary>
    /// <param name="expectedRevision">The security-session revision to validate.</param>
    /// <returns><see langword="true"/> when the presentation is active and the revision is current; otherwise, <see langword="false"/>.</returns>
    private bool IsSessionRevisionCurrent(
        long expectedRevision)
    {
        if (_disposed ||
            expectedRevision != _securitySessionRevision)
        {
            return false;
        }

        ApplicationSecuritySessionSnapshot currentSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        return currentSnapshot.IsProtectedAccessAvailable &&
               currentSnapshot.Revision == _securitySessionRevision;
    }

    /// <summary>
    /// Throws when this workspace presentation has already been disposed.
    /// </summary>
    /// <exception cref="ObjectDisposedException">The workspace presentation has been disposed.</exception>
    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);
    }

    // Forwards a persistence conflict only while the presentation remains
    // authorized by the security-session revision that owns it.
    /// <summary>
    /// Raises the workspace concurrency-conflict event while the originating security session remains valid.
    /// </summary>
    /// <param name="exception">The persistence conflict containing the expected and current workspace revisions.</param>
    /// <param name="expectedSessionRevision">The security-session revision that initiated the failed mutation.</param>
    /// <exception cref="ArgumentNullException"><paramref name="exception"/> is <see langword="null"/>.</exception>
    private void NotifyWorkspaceConcurrencyConflict(
        WorkspaceConcurrencyConflictException exception,
        long expectedSessionRevision)
    {
        ArgumentNullException.ThrowIfNull(exception);

        // Do not forward a conflict from a revoked or superseded session.
        if (!IsSessionRevisionCurrent(expectedSessionRevision))
        {
            return;
        }

        WorkspaceConcurrencyConflict?.Invoke(
            this,
            new WorkspaceConcurrencyConflictEventArgs(
                exception.WorkspaceId,
                exception.ExpectedRevision,
                exception.CurrentRevision));
    }
}

/// <summary>
/// Provides the identifier of a document removed from a workspace presentation.
/// </summary>
public sealed class DocumentRemovedEventArgs : EventArgs
{
    /// <summary>
    /// Initializes event arguments for a removed document.
    /// </summary>
    /// <param name="documentId">The identifier of the removed document.</param>
    public DocumentRemovedEventArgs(Guid documentId)
    {
        DocumentId = documentId;
    }

    /// <summary>
    /// Gets the identifier of the document associated with the event.
    /// </summary>
    public Guid DocumentId { get; }
}

/// <summary>
/// Provides the identifier of a document activated in a workspace presentation.
/// </summary>
public sealed class DocumentActivatedEventArgs : EventArgs
{
    /// <summary>
    /// Initializes event arguments for an activated document.
    /// </summary>
    /// <param name="documentId">The identifier of the activated document.</param>
    public DocumentActivatedEventArgs(Guid documentId)
    {
        DocumentId = documentId;
    }

    /// <summary>
    /// Gets the identifier of the document associated with the event.
    /// </summary>
    public Guid DocumentId { get; }
}

/// <summary>
/// Provides the navigation mode selected for a workspace presentation.
/// </summary>
public sealed class NavigationModeChangedEventArgs : EventArgs
{
    /// <summary>
    /// Initializes event arguments for a workspace navigation-mode change.
    /// </summary>
    /// <param name="navigationMode">The navigation mode selected by the user.</param>
    public NavigationModeChangedEventArgs(
        WorkspacePresentationNavigationMode navigationMode)
    {
        NavigationMode = navigationMode;
    }

    /// <summary>
    /// Gets the navigation mode associated with the event.
    /// </summary>
    public WorkspacePresentationNavigationMode NavigationMode { get; }
}

/// <summary>
/// Provides the workspace revision details associated with a concurrency
/// conflict surfaced by a workspace presentation.
/// </summary>
public sealed class WorkspaceConcurrencyConflictEventArgs : EventArgs
{
    /// <summary>
    /// Initializes the event arguments for a workspace concurrency conflict.
    /// </summary>
    /// <param name="workspaceId">
    /// The identifier of the affected workspace.
    /// </param>
    /// <param name="expectedRevision">
    /// The revision supplied by the rejected caller.
    /// </param>
    /// <param name="currentRevision">
    /// The authoritative persisted revision at conflict detection.
    /// </param>
    public WorkspaceConcurrencyConflictEventArgs(
        Guid workspaceId,
        long expectedRevision,
        long currentRevision)
    {
        WorkspaceId = workspaceId;
        ExpectedRevision = expectedRevision;
        CurrentRevision = currentRevision;
    }

    /// <summary>
    /// Gets the identifier of the affected workspace.
    /// </summary>
    public Guid WorkspaceId { get; }

    /// <summary>
    /// Gets the revision supplied by the rejected caller.
    /// </summary>
    public long ExpectedRevision { get; }

    /// <summary>
    /// Gets the authoritative persisted revision at conflict detection.
    /// </summary>
    public long CurrentRevision { get; }
}
