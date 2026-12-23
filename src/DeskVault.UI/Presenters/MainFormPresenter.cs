using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Extraction;
using DeskVault.Application.Documents.Processing;
using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Application.Documents.Queries.SearchDocuments;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Application.Workspaces.Commands.CloseWorkspace;
using DeskVault.Application.Workspaces.Commands.CreateWorkspace;
using DeskVault.Application.Workspaces.Commands.DeleteWorkspace;
using DeskVault.Application.Workspaces.Commands.OpenWorkspace;
using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Application.Workspaces.Queries.GetWorkspaces;
using DeskVault.Domain.Workspaces;
using DeskVault.Shared.Extensions;
using DeskVault.UI.Hosting;
using DeskVault.UI.Mappers;
using DeskVault.UI.Resources;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Services.Workspace;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using ApplicationLogMessages = DeskVault.Shared.Resources.LogMessages;
using DiagnosticOperationCodes = DeskVault.Shared.Resources.DiagnosticOperationCodes;

namespace DeskVault.UI.Presenters;

/// <summary>
/// Coordinates main-window application workflows and workspace presentations.
/// </summary>
/// <remarks>
/// Security-session revisions fence asynchronous operations and presentation callbacks
/// so work started under an earlier authenticated session cannot update a later session.
/// </remarks>
public sealed class MainFormPresenter : IDisposable
{
    /// <summary>
    /// Provides the main-window view operations and user interaction events.
    /// </summary>
    private readonly IMainFormView _view;
    /// <summary>
    /// Handles document import requests.
    /// </summary>
    private readonly ImportDocumentHandler _importDocumentHandler;
    /// <summary>
    /// Handles document removal requests.
    /// </summary>
    private readonly RemoveDocumentHandler _removeDocumentHandler;
    /// <summary>
    /// Retrieves the documents displayed by the main window and workspaces.
    /// </summary>
    private readonly ListDocumentsHandler _listDocumentsHandler;
    /// <summary>
    /// Executes document searches and continuation-page requests.
    /// </summary>
    private readonly SearchDocumentsHandler _searchDocumentsHandler;
    /// <summary>
    /// Creates persistent and temporary workspace aggregates.
    /// </summary>
    private readonly CreateWorkspaceHandler _createWorkspaceHandler;
    /// <summary>
    /// Deletes persistent workspace aggregates.
    /// </summary>
    private readonly DeleteWorkspaceHandler _deleteWorkspaceHandler;
    /// <summary>
    /// Retrieves the workspace list displayed by the main window.
    /// </summary>
    private readonly GetWorkspacesHandler _getWorkspacesHandler;
    /// <summary>
    /// Opens or activates a workspace aggregate.
    /// </summary>
    private readonly OpenWorkspaceHandler _openWorkspaceHandler;
    /// <summary>
    /// Removes an active workspace aggregate from the process-local registry.
    /// </summary>
    private readonly CloseWorkspaceHandler _closeWorkspaceHandler;
    /// <summary>
    /// Creates, retrieves and releases workspace UI presentations.
    /// </summary>
    private readonly IWorkspacePresentationManager _workspacePresentationManager;
    /// <summary>
    /// Tracks workspace presentations whose events are subscribed by this presenter.
    /// </summary>
    private readonly HashSet<WorkspacePresentation> _subscribedWorkspacePresentations = [];
    /// <summary>
    /// Prevents overlapping conflict-refresh flows for the same workspace.
    /// </summary>
    private readonly HashSet<Guid> _workspaceRefreshesInProgress = [];
    /// <summary>
    /// Processes imported documents when a supported text extractor is available.
    /// </summary>
    private readonly IDocumentProcessingService _documentProcessingService;
    /// <summary>
    /// Determines whether an imported document has a supported text extractor.
    /// </summary>
    private readonly DocumentTextExtractorResolver _documentTextExtractorResolver;
    /// <summary>
    /// Records presenter workflow, concurrency and lifecycle outcomes.
    /// </summary>
    private readonly ILogger<MainFormPresenter> _logger;
    /// <summary>
    /// Stores the configured number of results requested for each search page.
    /// </summary>
    private readonly int _searchPageSize;
    /// <summary>
    /// Stores the search text associated with the current continuation state.
    /// </summary>
    private string? _currentSearchText;
    /// <summary>
    /// Stores the continuation token for the next page of the current search.
    /// </summary>
    private SearchDocumentsContinuation? _currentSearchContinuation;
    /// <summary>
    /// Identifies the cancellation source for the currently registered search operation.
    /// </summary>
    private CancellationTokenSource? _searchCancellationTokenSource;
    /// <summary>
    /// Fences completion callbacks from superseded search operations.
    /// </summary>
    private long _searchOperationVersion;
    /// <summary>
    /// Supplies the authoritative authenticated-session snapshot and state notifications.
    /// </summary>
    private readonly IApplicationSecuritySession _applicationSecuritySession;
    /// <summary>
    /// Records the newest security-session revision applied to presenter state.
    /// </summary>
    private long _lastAppliedSecuritySessionRevision;
    /// <summary>
    /// Indicates whether the currently observed security session permits protected access.
    /// </summary>
    private bool _isProtectedAccessAvailable;
    /// <summary>
    /// Tracks revocation notifications immediately, including before UI-thread dispatch.
    /// </summary>
    private long _latestObservedRevocationRevision;
    /// <summary>
    /// Indicates whether the presenter has released its subscriptions and presentations.
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// Serializes admission and completion of main-window vault operations.
    /// </summary>
    private readonly Lock _operationSyncRoot = new();
    /// <summary>
    /// Tracks every admitted asynchronous main-window operation until its completion is observed.
    /// </summary>
    private readonly HashSet<Task> _activeOperations = [];
    /// <summary>
    /// Represents the current barrier that drains operations and quiesces workspace presentations.
    /// </summary>
    private Task? _quiescenceTask;
    /// <summary>
    /// Prevents new vault-facing event operations from entering during restore maintenance.
    /// </summary>
    private bool _isQuiescing;
    /// <summary>
    /// Handles the Application use case for creating a validated encrypted vault backup.
    /// </summary>
    private readonly CreateVaultBackupPackageHandler _createVaultBackupPackageHandler;
    /// <summary>
    /// Handles Application-level vault restoration requests.
    /// </summary>
    private readonly RestoreVaultHandler _restoreVaultHandler;

    /// <summary>
    /// Handles read-only Application-level vault-health assessments.
    /// </summary>
    private readonly AssessVaultHealthHandler _assessVaultHealthHandler;
    /// <summary>
    /// Controls process-local shared active-use admission around vault maintenance.
    /// </summary>
    private readonly DeskVaultStartupCoordinator _startupCoordinator;
    /// <summary>
    /// Prevents concurrent backup, restore and health-assessment operations.
    /// </summary>
    private int _isVaultOperationInProgress;
    /// <summary>
    /// Fences queued progress callbacks from an earlier vault operation.
    /// </summary>
    private long _vaultOperationVersion;
    /// <summary>
    /// Prevents overlapping UI request flows, including while a native folder picker is open.
    /// </summary>
    private int _vaultOperationRequestInProgress;
    /// <summary>
    /// Carries user cancellation to the currently admitted backup or restore operation.
    /// </summary>
    private CancellationTokenSource? _vaultOperationCancellationTokenSource;

    /// <summary>
    /// Carries lock, disposal and quiescence cancellation to the active health assessment.
    /// </summary>
    private CancellationTokenSource? _vaultHealthCancellationTokenSource;
    /// <summary>
    /// Mirrors the current Application progress contract cancellation boundary.
    /// </summary>
    private int _vaultOperationCanCancel;

    /// <summary>
    /// Initializes the presenter with its application handlers, services and view.
    /// </summary>
    /// <param name="view">The main-window view controlled by this presenter.</param>
    /// <param name="restoreVaultHandler">Handles Application-level vault restoration requests.</param>
    /// <param name="assessVaultHealthHandler">Runs the read-only Application vault-health assessment.</param>
    /// <param name="startupCoordinator">Coordinates process-local vault admission around exclusive maintenance.</param>
    /// <param name="createVaultBackupPackageHandler">Creates and validates encrypted vault backups through the Application boundary.</param>
    /// <param name="importDocumentHandler">Handles document imports.</param>
    /// <param name="removeDocumentHandler">Handles document removals.</param>
    /// <param name="listDocumentsHandler">Retrieves document metadata.</param>
    /// <param name="searchDocumentsHandler">Executes document searches.</param>
    /// <param name="createWorkspaceHandler">Creates workspace aggregates.</param>
    /// <param name="deleteWorkspaceHandler">Deletes persistent workspace aggregates.</param>
    /// <param name="getWorkspacesHandler">Retrieves workspace metadata.</param>
    /// <param name="openWorkspaceHandler">Opens or activates workspace aggregates.</param>
    /// <param name="closeWorkspaceHandler">Closes active workspace aggregates.</param>
    /// <param name="workspacePresentationManager">Manages workspace UI presentations.</param>
    /// <param name="documentProcessingService">Processes supported imported documents.</param>
    /// <param name="documentTextExtractorResolver">Resolves text extractors for imported files.</param>
    /// <param name="logger">Records presenter workflow and failure information.</param>
    /// <param name="searchOptions">Provides the configured search page size.</param>
    /// <param name="applicationSecuritySession">Provides the authoritative security-session state.</param>
    /// <exception cref="ArgumentOutOfRangeException">The configured search page size is not positive.</exception>
    /// <remarks>
    /// Captures the initial security-session revision and subscribes to view and session events.
    /// </remarks>
    public MainFormPresenter(
        IMainFormView view,
        CreateVaultBackupPackageHandler createVaultBackupPackageHandler,
        RestoreVaultHandler restoreVaultHandler,
        AssessVaultHealthHandler assessVaultHealthHandler,
        DeskVaultStartupCoordinator startupCoordinator,
        ImportDocumentHandler importDocumentHandler,
        RemoveDocumentHandler removeDocumentHandler,
        ListDocumentsHandler listDocumentsHandler,
        SearchDocumentsHandler searchDocumentsHandler,
        CreateWorkspaceHandler createWorkspaceHandler,
        DeleteWorkspaceHandler deleteWorkspaceHandler,
        GetWorkspacesHandler getWorkspacesHandler,
        OpenWorkspaceHandler openWorkspaceHandler,
        CloseWorkspaceHandler closeWorkspaceHandler,
        IWorkspacePresentationManager workspacePresentationManager,
        IDocumentProcessingService documentProcessingService,
        DocumentTextExtractorResolver documentTextExtractorResolver,
        ILogger<MainFormPresenter> logger,
        IOptions<SearchOptions> searchOptions,
        IApplicationSecuritySession applicationSecuritySession)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(createVaultBackupPackageHandler);
        ArgumentNullException.ThrowIfNull(restoreVaultHandler);
        ArgumentNullException.ThrowIfNull(assessVaultHealthHandler);
        ArgumentNullException.ThrowIfNull(startupCoordinator);
        ArgumentNullException.ThrowIfNull(importDocumentHandler);
        ArgumentNullException.ThrowIfNull(removeDocumentHandler);
        ArgumentNullException.ThrowIfNull(listDocumentsHandler);
        ArgumentNullException.ThrowIfNull(searchDocumentsHandler);
        ArgumentNullException.ThrowIfNull(createWorkspaceHandler);
        ArgumentNullException.ThrowIfNull(deleteWorkspaceHandler);
        ArgumentNullException.ThrowIfNull(getWorkspacesHandler);
        ArgumentNullException.ThrowIfNull(openWorkspaceHandler);
        ArgumentNullException.ThrowIfNull(closeWorkspaceHandler);
        ArgumentNullException.ThrowIfNull(workspacePresentationManager);
        ArgumentNullException.ThrowIfNull(documentProcessingService);
        ArgumentNullException.ThrowIfNull(documentTextExtractorResolver);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(searchOptions);
        ArgumentNullException.ThrowIfNull(applicationSecuritySession);

        _view = view;
        _createVaultBackupPackageHandler = createVaultBackupPackageHandler;
        _restoreVaultHandler = restoreVaultHandler;
        _assessVaultHealthHandler = assessVaultHealthHandler;
        _startupCoordinator = startupCoordinator;
        _importDocumentHandler = importDocumentHandler;
        _removeDocumentHandler = removeDocumentHandler;
        _listDocumentsHandler = listDocumentsHandler;
        _searchDocumentsHandler = searchDocumentsHandler;
        _createWorkspaceHandler = createWorkspaceHandler;
        _deleteWorkspaceHandler = deleteWorkspaceHandler;
        _getWorkspacesHandler = getWorkspacesHandler;
        _openWorkspaceHandler = openWorkspaceHandler;
        _closeWorkspaceHandler = closeWorkspaceHandler;
        _workspacePresentationManager = workspacePresentationManager;
        _documentProcessingService = documentProcessingService;
        _documentTextExtractorResolver = documentTextExtractorResolver;
        _logger = logger;

        _searchPageSize = searchOptions.Value.PageSize;

        if (_searchPageSize <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(searchOptions),
                "Search page size must be greater than zero.");
        }

        _applicationSecuritySession = applicationSecuritySession;

        ApplicationSecuritySessionSnapshot initialSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        _lastAppliedSecuritySessionRevision =
            initialSnapshot.Revision;

        _isProtectedAccessAvailable =
            initialSnapshot.IsProtectedAccessAvailable;

        _applicationSecuritySession.StateChanged +=
            OnApplicationSecuritySessionStateChanged;

        _view.ImportRequested += OnImportRequested;
        _view.OpenRequested += OnOpenRequested;
        _view.RemoveDocumentRequested += OnRemoveDocumentRequested;
        _view.DocumentSelectionChanged += OnDocumentSelectionChanged;
        _view.SearchRequested += OnSearchRequested;
        _view.LoadMoreSearchResultsRequested += OnLoadMoreSearchResultsRequested;
        _view.ReprocessRequested += OnReprocessRequested;
        _view.WorkspaceSelectionChanged += OnWorkspaceSelectionChanged;
        _view.WorkspaceCreateRequested += OnWorkspaceCreateRequested;
        _view.WorkspaceOpenRequested += OnWorkspaceOpenRequested;
        _view.DeleteWorkspaceRequested += OnMainFormDeleteWorkspaceRequested;
        _view.VaultBackupRequested += OnVaultBackupRequested;
        _view.VaultHealthCheckRequested += OnVaultHealthCheckRequested;
        _view.VaultRestoreRequested += OnVaultRestoreRequested;
        _view.CancelVaultOperationRequested += OnCancelVaultOperationRequested;
    }

    /// <summary>
    /// Records security-session changes and dispatches their application to the UI thread.
    /// </summary>
    /// <param name="notification">The security-session snapshot associated with the notification.</param>
    /// <remarks>
    /// Revocation revisions are recorded and active search work is invalidated before UI dispatch.
    /// </remarks>
    private void OnApplicationSecuritySessionStateChanged(
        ApplicationSecuritySessionSnapshot notification)
    {
        if (!notification.IsProtectedAccessAvailable)
        {
            long observedRevision =
                Volatile.Read(ref _latestObservedRevocationRevision);

            while (notification.Revision > observedRevision)
            {
                long previousRevision =
                    Interlocked.CompareExchange(
                        ref _latestObservedRevocationRevision,
                        notification.Revision,
                        observedRevision);

                if (previousRevision == observedRevision)
                {
                    break;
                }

                observedRevision = previousRevision;
            }

            CancelVaultHealthAssessmentImmediately();
            InvalidateSearchOperationImmediately();
        }

        _view.PostToUi(
            () => ApplyLatestApplicationSecuritySessionSnapshot(notification));
    }

    /// <summary>
    /// Applies the current security-session state and clears protected presentation when required.
    /// </summary>
    /// <param name="notification">The session notification being processed.</param>
    /// <remarks>
    /// Uses the authoritative current snapshot so an older queued notification cannot restore stale access.
    /// </remarks>
    private void ApplyLatestApplicationSecuritySessionSnapshot(
        ApplicationSecuritySessionSnapshot notification)
    {
        if (_disposed)
        {
            return;
        }

        ApplicationSecuritySessionSnapshot currentSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        if (currentSnapshot.Revision < notification.Revision)
        {
            return;
        }

        long latestObservedRevocationRevision =
            Volatile.Read(ref _latestObservedRevocationRevision);

        bool hasUnappliedRevocation =
            latestObservedRevocationRevision >
            _lastAppliedSecuritySessionRevision;

        bool hasUnappliedNotification =
            notification.Revision >
            _lastAppliedSecuritySessionRevision;

        bool hasNewerSnapshot =
            currentSnapshot.Revision >
            _lastAppliedSecuritySessionRevision;

        if (!hasUnappliedRevocation &&
            !hasUnappliedNotification &&
            !hasNewerSnapshot &&
            currentSnapshot.IsProtectedAccessAvailable ==
                _isProtectedAccessAvailable)
        {
            return;
        }

        bool wasProtectedAccessAvailable =
            _isProtectedAccessAvailable;

        bool mustClearPresentation =
            hasUnappliedRevocation ||
            (hasUnappliedNotification &&
             !notification.IsProtectedAccessAvailable) ||
            !currentSnapshot.IsProtectedAccessAvailable;

        _lastAppliedSecuritySessionRevision =
            Math.Max(
                currentSnapshot.Revision,
                Math.Max(
                    notification.Revision,
                    latestObservedRevocationRevision));

        _isProtectedAccessAvailable =
            currentSnapshot.IsProtectedAccessAvailable;

        if (mustClearPresentation)
        {
            ClearProtectedPresentation();

            if (_isProtectedAccessAvailable)
            {
                _ = InitializeAsync();
            }

            return;
        }

        if (!wasProtectedAccessAvailable &&
            _isProtectedAccessAvailable)
        {
            _ = InitializeAsync();
        }
    }

    /// <summary>
    /// Reads the presenter admission state under the same lock used to close and reopen it.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> while normal vault-facing presentation work is quiesced.
    /// </returns>
    private bool IsQuiescing()
    {
        lock (_operationSyncRoot)
        {
            return _isQuiescing;
        }
    }

    /// <summary>
    /// Checks disposal, restore quiescence, and the current security-session revision before admitting
    /// main-window initialization.
    /// </summary>
    /// <remarks>
    /// An unapplied revocation notification forces protected presentation cleanup even if the current
    /// snapshot has already advanced to an authenticated state.
    /// </remarks>
    /// <returns>
    /// true when protected initialization may proceed; otherwise false.
    /// </returns>
    private bool TryBeginAuthorizedInitialization()
    {
        if (_disposed)
        {
            return false;
        }

        if (IsQuiescing())
        {
            _view.ShowVaultAccessUnavailableState(
                UiMessages.VaultAccessUnavailableStatus);

            return false;
        }

        ApplicationSecuritySessionSnapshot currentSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        long latestObservedRevocationRevision =
            Volatile.Read(ref _latestObservedRevocationRevision);

        bool hasUnappliedRevocation =
            latestObservedRevocationRevision >
            _lastAppliedSecuritySessionRevision;

        _lastAppliedSecuritySessionRevision =
            Math.Max(
                _lastAppliedSecuritySessionRevision,
                Math.Max(
                    currentSnapshot.Revision,
                    latestObservedRevocationRevision));

        _isProtectedAccessAvailable =
            currentSnapshot.IsProtectedAccessAvailable;

        if (!_isProtectedAccessAvailable ||
            hasUnappliedRevocation)
        {
            ClearProtectedPresentation();

            if (!_isProtectedAccessAvailable)
            {
                return false;
            }
        }

        _view.ShowAuthenticatedState();
        _view.SetVaultOperationControlsEnabled(
            Volatile.Read(ref _isVaultOperationInProgress) == 0);

        return true;
    }

    /// <summary>
    /// Verifies protected access and reconciles any unapplied session revocation.
    /// </summary>
    /// <returns>
    /// <see langword="true"/> when protected operations may proceed; otherwise, <see langword="false"/>.
    /// </returns>
    /// <remarks>
    /// When access is restored after revocation, the invalidated presentation is cleared
    /// and initialization reloads data instead of restoring the earlier content.
    /// </remarks>
    private bool EnsureProtectedAccessAvailable()
    {
        if (_disposed)
        {
            return false;
        }

        if (IsQuiescing())
        {
            _view.ShowVaultAccessUnavailableState(
                UiMessages.VaultAccessUnavailableStatus);

            return false;
        }

        ApplicationSecuritySessionSnapshot currentSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        long latestObservedRevocationRevision =
            Volatile.Read(ref _latestObservedRevocationRevision);

        bool hasUnappliedRevocation =
            latestObservedRevocationRevision >
            _lastAppliedSecuritySessionRevision;

        bool wasProtectedAccessAvailable =
            _isProtectedAccessAvailable;

        if (!currentSnapshot.IsProtectedAccessAvailable ||
            hasUnappliedRevocation)
        {
            _lastAppliedSecuritySessionRevision =
                Math.Max(
                    _lastAppliedSecuritySessionRevision,
                    Math.Max(
                        currentSnapshot.Revision,
                        latestObservedRevocationRevision));

            _isProtectedAccessAvailable =
                currentSnapshot.IsProtectedAccessAvailable;

            ClearProtectedPresentation();

            if (!_isProtectedAccessAvailable)
            {
                return false;
            }

            _view.ShowAuthenticatedState();
        _view.SetVaultOperationControlsEnabled(
            Volatile.Read(ref _isVaultOperationInProgress) == 0);

            // The session is authenticated again, but the earlier presentation
            // was invalidated. Start a fresh load; never restore old content.
            _ = InitializeAsync();

            return true;
        }

        if (currentSnapshot.Revision >
            _lastAppliedSecuritySessionRevision)
        {
            _lastAppliedSecuritySessionRevision =
                currentSnapshot.Revision;

            _isProtectedAccessAvailable = true;

            if (!wasProtectedAccessAvailable)
            {
                _view.ShowAuthenticatedState();
        _view.SetVaultOperationControlsEnabled(
            Volatile.Read(ref _isVaultOperationInProgress) == 0);
                _ = InitializeAsync();
            }
        }

        return true;
    }

    /// <summary>
    /// Determines whether an operation still belongs to the current authorized security session.
    /// </summary>
    /// <param name="expectedRevision">The security-session revision captured when the operation began.</param>
    /// <returns>
    /// <see langword="true"/> when the expected revision remains authorized; otherwise, <see langword="false"/>.
    /// </returns>
    private bool IsAuthorizedSessionRevisionCurrent(
        long expectedRevision)
    {
        if (_disposed)
        {
            return false;
        }

        ApplicationSecuritySessionSnapshot currentSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        long latestObservedRevocationRevision =
            Volatile.Read(ref _latestObservedRevocationRevision);

        long lastAppliedRevision =
            Volatile.Read(ref _lastAppliedSecuritySessionRevision);

        return currentSnapshot.IsProtectedAccessAvailable &&
               currentSnapshot.Revision == expectedRevision &&
               lastAppliedRevision == expectedRevision &&
               latestObservedRevocationRevision <= lastAppliedRevision;
    }

    /// <summary>
    /// Clears the active search text and continuation and invalidates the current search operation.
    /// </summary>
    private void InvalidateSearchState()
    {
        _currentSearchText = null;
        _currentSearchContinuation = null;

        Interlocked.Increment(
            ref _searchOperationVersion);

        CancelSearchOperation(
            Volatile.Read(ref _searchCancellationTokenSource));
    }

    /// <summary>
    /// Invalidates the current search operation without changing the displayed search criteria.
    /// </summary>
    /// <remarks>
    /// Used when revocation must fence search completion before its notification reaches the UI thread.
    /// </remarks>
    private void InvalidateSearchOperationImmediately()
    {
        Interlocked.Increment(
            ref _searchOperationVersion);

        CancelSearchOperation(
            Volatile.Read(ref _searchCancellationTokenSource));
    }

    /// <summary>
    /// Requests cancellation of a search operation while handling concurrent completion safely.
    /// </summary>
    /// <param name="cancellationTokenSource">The cancellation source to cancel, if one is registered.</param>
    /// <remarks>
    /// Disposed sources and cancellation callback failures do not prevent security-state cleanup.
    /// </remarks>
    private void CancelSearchOperation(
        CancellationTokenSource? cancellationTokenSource)
    {
        if (cancellationTokenSource is null)
        {
            return;
        }

        try
        {
            cancellationTokenSource.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // The search completed and disposed its source concurrently.
        }
        catch (AggregateException exception)
        {
            // Cancellation is already requested. A failing callback must not
            // prevent security-session invalidation or protected-view cleanup.
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentSearchCancellationCallbackFailure,
                LogMessages.DocumentSearchCancellationCallbackFailed,
                exception);
        }
    }

    /// <summary>
    /// Clears protected main-window and workspace presentation after access is invalidated.
    /// </summary>
    /// <remarks>
    /// Locks the main view first, detaches workspace callbacks, and then attempts to close all presentations.
    /// </remarks>
    private void ClearProtectedPresentation()
    {
        InvalidateSearchState();

        // A session transition during restore must not expose normal access
        // while the whole-vault maintenance barrier is still closed.
        if (IsQuiescing())
        {
            _view.ShowVaultAccessUnavailableState(
                UiMessages.VaultAccessUnavailableStatus);
        }
        else
        {
            // Lock the main application surface before disposing child workspace views.
            _view.ShowLockedState();
        }

        // Detach presenter callbacks before workspace presentations are released.
        UnsubscribeAllWorkspacePresentations();

        // Attempt workspace cleanup without allowing disposal failures to
        // interrupt security-session processing.
        try
        {
            _workspacePresentationManager.CloseAll();
        }
        catch (Exception exception)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspacePresentationCleanupFailure,
                LogMessages.WorkspacePresentationCleanupFailed,
                exception);
        }
    }

    /// <summary>
    /// Loads the document and workspace lists for the currently authorized security session.
    /// </summary>
    /// <returns>A task representing the asynchronous initialization.</returns>
    /// <remarks>
    /// Checks the captured session revision before publishing retrieved data or failure messages.
    /// </remarks>
    public Task InitializeAsync()
    {
        return TrackOperationAsync(InitializeCoreAsync);
    }

    /// <summary>
    /// Performs the authorized initial document and workspace refresh.
    /// </summary>
    /// <returns>A task representing the initialization workflow.</returns>
    private async Task InitializeCoreAsync()
    {
        if (!TryBeginAuthorizedInitialization())
        {
            return;
        }

        // Capture the revision after the authorization gate has been applied.
        ApplicationSecuritySessionSnapshot initializationSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        long initializationRevision =
            initializationSnapshot.Revision;

        if (!IsAuthorizedSessionRevisionCurrent(initializationRevision))
        {
            return;
        }

        _logger.LogInformation(
            LogMessages.MainWorkspaceInitializationStarted);

        try
        {
            var documentCount =
                await RefreshDocumentsAsync(
                    initializationRevision);

            if (!IsAuthorizedSessionRevisionCurrent(initializationRevision))
            {
                return;
            }

            await RefreshWorkspacesAsync(initializationRevision);

            if (!IsAuthorizedSessionRevisionCurrent(initializationRevision))
            {
                return;
            }

            if (documentCount == 0)
            {
                _logger.LogInformation(
                    LogMessages.MainWorkspaceInitializedWithoutDocuments);

                _view.SetStatus(
                    UiMessages.ReadyStatus);

                return;
            }

            _view.SetOpenEnabled(true);

            UpdateReprocessEnabled();

            if (!IsAuthorizedSessionRevisionCurrent(initializationRevision))
            {
                return;
            }

            _view.SetStatus(
                $"{documentCount} document(s) imported.");

            _logger.LogInformation(
                LogMessages.MainWorkspaceInitializedWithDocuments,
                documentCount);
        }
        catch (Exception ex)
        {
            // Do not expose stale errors or status updates after revocation.
            if (!IsAuthorizedSessionRevisionCurrent(initializationRevision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.MainWorkspaceInitializationFailure,
                LogMessages.MainWorkspaceInitializationFailed,
                ex);

            _view.SetStatus(
                UiMessages.UnableToLoadDocumentsStatus);

            _view.ShowError(
                UiMessages.UnableToLoadDocuments,
                UiMessages.DeskVaultTitle,
                initializationRevision);
        }
    }

    /// <summary>
    /// Releases presenter subscriptions, invalidates pending search work and closes workspace presentations.
    /// </summary>
    /// <remarks>
    /// Disposal is idempotent. The presenter detaches from the security session and main-view events
    /// before releasing the workspace presentations.
    /// </remarks>
    public void Dispose()
    {
        lock (_operationSyncRoot)
        {
            if (_disposed)
            {
                return;
            }

            // Synchronous disposal remains available for security revocation and application teardown.
            _disposed = true;
            _isQuiescing = true;
        }

        CancelVaultHealthAssessmentImmediately();

        _applicationSecuritySession.StateChanged -=
            OnApplicationSecuritySessionStateChanged;

        _view.ImportRequested -= OnImportRequested;
        _view.OpenRequested -= OnOpenRequested;
        _view.RemoveDocumentRequested -= OnRemoveDocumentRequested;
        _view.DocumentSelectionChanged -= OnDocumentSelectionChanged;
        _view.SearchRequested -= OnSearchRequested;
        _view.LoadMoreSearchResultsRequested -= OnLoadMoreSearchResultsRequested;
        _view.ReprocessRequested -= OnReprocessRequested;
        _view.WorkspaceSelectionChanged -= OnWorkspaceSelectionChanged;
        _view.WorkspaceCreateRequested -= OnWorkspaceCreateRequested;
        _view.WorkspaceOpenRequested -= OnWorkspaceOpenRequested;
        _view.DeleteWorkspaceRequested -= OnMainFormDeleteWorkspaceRequested;
        _view.VaultBackupRequested -= OnVaultBackupRequested;
        _view.VaultHealthCheckRequested -= OnVaultHealthCheckRequested;
        _view.VaultRestoreRequested -= OnVaultRestoreRequested;
        _view.CancelVaultOperationRequested -= OnCancelVaultOperationRequested;

        InvalidateSearchState();

        UnsubscribeAllWorkspacePresentations();

        _workspacePresentationManager.CloseAll();
    }


    /// <summary>
    /// Stops admission of new main-window operations, drains admitted work, and quiesces all workspace presentations.
    /// </summary>
    /// <returns>A task that completes after main-window and workspace operations have reached quiescence.</returns>
    /// <remarks>
    /// Call this method on the WinForms UI thread before releasing the process-local active-use lease.
    /// The operation gate closes before the active-operation snapshot is taken, so no later event can
    /// begin database or document work while the barrier is draining.
    /// </remarks>
    public Task QuiesceAsync()
    {
        Task[] activeOperations;
        TaskCompletionSource completion;

        lock (_operationSyncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _isQuiescing = true;

            if (_quiescenceTask is not null)
            {
                return _quiescenceTask;
            }

            completion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _quiescenceTask = completion.Task;
            activeOperations = [.. _activeOperations];
        }

        // Cancel the health scan first so its tracked task can unwind before maintenance proceeds.
        CancelVaultHealthAssessmentImmediately();

        // Cancel a potentially long search immediately, then await its tracked cleanup before maintenance.
        InvalidateSearchOperationImmediately();

        _ = CompleteQuiescenceAsync(
            activeOperations,
            completion);

        return completion.Task;
    }

    /// <summary>
    /// Reopens main-window and workspace operation admission after the maintenance boundary has been released.
    /// </summary>
    /// <remarks>
    /// The workspace manager is resumed first. Main-window events remain fenced if child resumption fails.
    /// </remarks>
    public void ResumeAfterQuiescence()
    {
        lock (_operationSyncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);

            if (!_isQuiescing)
            {
                return;
            }

            if (_quiescenceTask is null ||
                !_quiescenceTask.IsCompletedSuccessfully)
            {
                throw new InvalidOperationException(
                    "Main-window operation admission cannot resume before quiescence completes successfully.");
            }
        }

        _workspacePresentationManager.ResumeAfterQuiescence();

        lock (_operationSyncRoot)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            _isQuiescing = false;
            _quiescenceTask = null;
        }
    }

    /// <summary>
    /// Registers and executes an operation only while the presenter admits protected work.
    /// </summary>
    /// <param name="operation">The asynchronous operation to execute.</param>
    /// <returns>The tracked operation task, or a completed task when admission is closed.</returns>
    private Task TrackOperationAsync(
        Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        TaskCompletionSource completion;

        lock (_operationSyncRoot)
        {
            if (_disposed || _isQuiescing)
            {
                return Task.CompletedTask;
            }

            completion = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
            _activeOperations.Add(completion.Task);
        }

        _ = CompleteTrackedOperationAsync(
            operation,
            completion);

        return completion.Task;
    }

    /// <summary>
    /// Executes a tracked operation and completes its registration after all asynchronous work has ended.
    /// </summary>
    /// <param name="operation">The admitted asynchronous operation.</param>
    /// <param name="completion">The completion source registered in the active-operation set.</param>
    /// <returns>A task representing execution and completion of the registered operation.</returns>
    private async Task CompleteTrackedOperationAsync(
        Func<Task> operation,
        TaskCompletionSource completion)
    {
        Exception? failure = null;

        try
        {
            await operation();
        }
        catch (Exception exception)
        {
            failure = exception;
        }
        finally
        {
            lock (_operationSyncRoot)
            {
                _activeOperations.Remove(completion.Task);
            }
        }

        if (failure is null)
        {
            completion.TrySetResult();
        }
        else
        {
            completion.TrySetException(failure);
        }
    }

    /// <summary>
    /// Starts an asynchronous event workflow when operation admission is open.
    /// </summary>
    /// <param name="operationName">The stable event-handler name used for safe diagnostics.</param>
    /// <param name="operation">The asynchronous event workflow.</param>
    private void StartTrackedOperation(
        string operationName,
        Func<Task> operation)
    {
        Task trackedOperation = TrackOperationAsync(operation);

        _ = ObserveTrackedEventOperationAsync(
            operationName,
            trackedOperation);
    }

    /// <summary>
    /// Observes an event operation so unexpected failures never escape an async-void UI callback.
    /// </summary>
    /// <param name="operationName">The stable event-handler name used for safe diagnostics.</param>
    /// <param name="trackedOperation">The task registered with the presenter quiescence barrier.</param>
    /// <returns>A task representing observation and safe logging of the event operation.</returns>
    private async Task ObserveTrackedEventOperationAsync(
        string operationName,
        Task trackedOperation)
    {
        try
        {
            await trackedOperation;
        }
        catch (OperationCanceledException)
        {
            _logger.LogDebug(
                "Main-window event operation {OperationName} was cancelled.",
                operationName);
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Main-window event operation {OperationName} failed. FailureType={FailureType}.",
                operationName,
                exception.GetType().Name);
        }
    }

    /// <summary>
    /// Awaits all operations admitted before the gate closed, then establishes workspace-level quiescence.
    /// </summary>
    /// <param name="activeOperations">The immutable snapshot of operations admitted before quiescence.</param>
    /// <param name="completion">The barrier completion source returned to the caller.</param>
    /// <returns>A task representing drainage and workspace quiescence.</returns>
    private async Task CompleteQuiescenceAsync(
        Task[] activeOperations,
        TaskCompletionSource completion)
    {
        try
        {
            try
            {
                await Task.WhenAll(activeOperations);
            }
            catch (OperationCanceledException)
            {
                // A cancelled search is fully drained once its tracked task completes.
            }
            catch (Exception exception)
            {
                // Failed operations are complete and cannot retain vault resources; preserve safe diagnostics.
                _logger.LogError(
                    "A main-window operation failed while quiescence was draining. FailureType={FailureType}.",
                    exception.GetType().Name);
            }

            await _workspacePresentationManager.QuiesceAsync();
            completion.TrySetResult();
        }
        catch (Exception exception)
        {
            completion.TrySetException(exception);
        }
    }

    /// <summary>
    /// Executes the read-only health assessment as a tracked main-window operation.
    /// </summary>
    /// <param name="expectedSessionRevision">The authenticated session revision that owns the request.</param>
    /// <param name="cancellationToken">Cancels the assessment when access is revoked or admission is quiesced.</param>
    /// <returns>The completed assessment, or null when the request is no longer admitted or authorized.</returns>
    /// <remarks>
    /// The assessment uses ordinary shared-vault access and participates in the presenter
    /// quiescence barrier. It never requests exclusive vault-maintenance admission.
    /// Progress callbacks are fenced until the owning modal request has drained.
    /// </remarks>
    private async Task<VaultHealthAssessment?> AssessVaultHealthTrackedAsync(
        long expectedSessionRevision,
        CancellationToken cancellationToken)
    {
        VaultHealthAssessment? assessment = null;

        await TrackOperationAsync(async () =>
        {
            // Share the same operation slot as backup and restore.
            if (Interlocked.CompareExchange(
                    ref _isVaultOperationInProgress,
                    1,
                    0) != 0)
            {
                return;
            }

            // Capture a generation used to reject callbacks from earlier operations.
            long operationVersion =
                Interlocked.Increment(ref _vaultOperationVersion);

            try
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (!EnsureProtectedAccessAvailable() ||
                    !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                {
                    return;
                }

                // Reuse the presenter's callback-backed progress adapter.
                // PostToUi keeps every view update on the owning UI thread.
                IProgress<VaultHealthProgress> progress =
                    new DelegateProgress<VaultHealthProgress>(notification =>
                    {
                        string stageMessage =
                            GetVaultHealthProgressMessage(notification.Stage);

                        // Cancellation authority changes with the Application stage,
                        // not when its visual update eventually reaches the UI thread.
                        // In particular, finalization must become non-cancellable before
                        // the synchronous aggregate calculation begins.
                        if (_disposed ||
                            IsQuiescing() ||
                            !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision) ||
                            Volatile.Read(ref _vaultOperationVersion) != operationVersion)
                        {
                            return;
                        }

                        Volatile.Write(
                            ref _vaultOperationCanCancel,
                            notification.CanCancel ? 1 : 0);

                        try
                        {
                            _view.PostToUi(() =>
                            {
                                // Retain the generation until the modal operation has drained.
                                if (_disposed ||
                                    IsQuiescing() ||
                                    !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision) ||
                                    Volatile.Read(ref _vaultOperationVersion) != operationVersion)
                                {
                                    return;
                                }

                                try
                                {
                                    // Health progress remains indeterminate and retains completed check rows.
                                    bool isFinalizing =
                                        notification.Stage == VaultHealthProgressStage.FinalizingAssessment;

                                    string? checkName =
                                        isFinalizing
                                            ? null
                                            : GetVaultHealthProgressCheckName(notification.Stage);

                                    _view.UpdateVaultHealthAssessmentProgress(
                                        stageMessage,
                                        checkName,
                                        isFinalizing);

                                    _view.SetVaultOperationCancellationState(
                                        operationInProgress: true,
                                        canCancel: notification.CanCancel);
                                }
                                catch (Exception presentationException)
                                {
                                    // Progress presentation cannot change the Application assessment outcome.
                                    _logger.LogError(
                                        "Vault-health progress presentation failed. FailureType={FailureType}.",
                                        presentationException.GetType().Name);
                                }
                            });
                        }
                        catch (Exception dispatchException)
                        {
                            // UI dispatch is optional presentation metadata, not an assessment dependency.
                            _logger.LogWarning(
                                "Vault-health progress dispatch failed. FailureType={FailureType}.",
                                dispatchException.GetType().Name);
                        }
                    });

                // The Application overload is ordered query, progress, cancellation token.
                assessment = await _assessVaultHealthHandler.HandleAsync(
                    new AssessVaultHealthQuery(),
                    progress: progress,
                    cancellationToken: cancellationToken);

                // Do not return a result across a security-session revision boundary.
                if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                {
                    assessment = null;
                }
            }
            finally
            {
                // The request wrapper invalidates queued callbacks after the modal request drains.
                Volatile.Write(ref _vaultOperationCanCancel, 0);
                Volatile.Write(ref _isVaultOperationInProgress, 0);
            }
        });

        return assessment;
    }

    /// <summary>
    /// Resolves an Application health stage to its safe presentation message.
    /// </summary>
    /// <param name="stage">The actual stage reported by the Application assessment.</param>
    /// <returns>A fixed UI message that does not expose diagnostic or protected data.</returns>
    private static string GetVaultHealthProgressMessage(
        VaultHealthProgressStage stage)
    {
        return stage switch
        {
            VaultHealthProgressStage.DatabaseIntegrity =>
                UiMessages.VaultHealthDatabaseIntegrityStatus,

            VaultHealthProgressStage.DocumentArtifactReconciliation =>
                UiMessages.VaultHealthDocumentArtifactReconciliationStatus,

            VaultHealthProgressStage.MigrationLifecycle =>
                UiMessages.VaultHealthMigrationLifecycleStatus,

            VaultHealthProgressStage.RestoreLifecycle =>
                UiMessages.VaultHealthRestoreLifecycleStatus,

            VaultHealthProgressStage.FinalizingAssessment =>
                UiMessages.VaultHealthFinalizingAssessmentStatus,

            _ => UiMessages.AssessingVaultHealthStatus
        };
    }

    /// <summary>
    /// Resolves an actual health-check stage to its safe checklist name.
    /// Finalization is intentionally not represented as a health-check row.
    /// </summary>
    /// <param name="stage">The actual health-check stage that started.</param>
    /// <returns>The approved health-check name.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the supplied stage is not an individual health check.
    /// </exception>
    private static string GetVaultHealthProgressCheckName(
        VaultHealthProgressStage stage)
    {
        return stage switch
        {
            VaultHealthProgressStage.DatabaseIntegrity =>
                UiMessages.VaultHealthSourceDatabaseIntegrity,

            VaultHealthProgressStage.DocumentArtifactReconciliation =>
                UiMessages.VaultHealthSourceDocumentArtifactReconciliation,

            VaultHealthProgressStage.MigrationLifecycle =>
                UiMessages.VaultHealthSourceMigrationLifecycle,

            VaultHealthProgressStage.RestoreLifecycle =>
                UiMessages.VaultHealthSourceRestoreLifecycle,

            _ => throw new ArgumentOutOfRangeException(
                nameof(stage),
                stage,
                "The progress stage does not identify an individual health check.")
        };
    }

    /// <summary>
    /// Creates a validated encrypted backup through the Application use case.
    /// </summary>
    /// <param name="destinationFilePath">The selected destination package path, including its .dvaultbackup filename.</param>
    /// <param name="progress">An optional observer for safe backup-stage progress notifications.</param>
    /// <param name="cancellationToken">The token used to request cancellation at a supported safe boundary.</param>
    /// <returns>
    /// The package-operation outcome, or <see langword="null"/> when the request is not admitted
    /// because another vault operation is active, the presenter is quiescing, or protected access is unavailable.
    /// </returns>
    /// <remarks>
    /// The operation participates in the MainFormPresenter quiescence barrier. It is therefore
    /// drained before restore can release normal active-use admission. The UI observer receives
    /// only the safe stage metadata defined by <see cref="VaultBackupProgress"/>.
    /// </remarks>
    public async Task<CreateVaultBackupPackageResult?> CreateVaultBackupAsync(
        string destinationFilePath,
        IProgress<VaultBackupProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        CreateVaultBackupPackageResult? result = null;

        await TrackOperationAsync(async () =>
        {
            // One shared guard prevents backup and restore from being submitted concurrently.
            if (Interlocked.CompareExchange(
                    ref _isVaultOperationInProgress,
                    1,
                    0) != 0)
            {
                return;
            }

            long operationVersion =
                Interlocked.Increment(ref _vaultOperationVersion);

            long expectedSessionRevision =
                _applicationSecuritySession.CurrentSnapshot.Revision;

            try
            {
                if (!EnsureProtectedAccessAvailable() ||
                    !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                {
                    return;
                }

                IProgress<VaultBackupProgress>? operationProgress =
                    progress is null
                        ? null
                        : new DelegateProgress<VaultBackupProgress>(notification =>
                        {
                            // Progress is presentation metadata; marshal it through the existing view boundary.
                            try
                            {
                                _view.PostToUi(() =>
                                {
                                    // A queued notification must not overwrite the terminal status of this or a later operation.
                                    if (Volatile.Read(ref _isVaultOperationInProgress) == 0 ||
                                        Volatile.Read(ref _vaultOperationVersion) != operationVersion ||
                                        !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                                    {
                                        return;
                                    }

                                    _view.UpdateVaultOperationProgress(
                                        GetVaultBackupProgressMessage(notification.Stage),
                                        notification.CompletedDocuments,
                                        notification.TotalDocuments);

                                    try
                                    {
                                        progress?.Report(notification);
                                    }
                                    catch (Exception observerException)
                                    {
                                        // A view observer must not abort or corrupt the Application backup operation.
                                        _logger.LogWarning(
                                            "Vault-backup progress observer failed. FailureType={FailureType}.",
                                            observerException.GetType().Name);
                                    }
                                });
                            }
                            catch (Exception dispatchException)
                            {
                                // Failure to dispatch optional progress must not change backup authority or completion.
                                _logger.LogWarning(
                                    "Vault-backup progress dispatch failed. FailureType={FailureType}.",
                                    dispatchException.GetType().Name);
                            }
                        });

                result = await _createVaultBackupPackageHandler.HandleAsync(
                    new CreateVaultBackupPackageCommand(destinationFilePath),
                    cancellationToken,
                    operationProgress);

                // A result from an earlier session must never update the newly locked or reauthenticated view.
                if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                {
                    return;
                }

                _view.SetStatus(result.Message);

                switch (result.Status)
                {
                    case CreateVaultBackupPackageResultStatus.Completed:
                    {
                        string packageFilePath = result.PackageFilePath
                            ?? throw new InvalidOperationException(
                                "A completed backup package must provide its published file path.");

                        string completedMessage =
                            $"{result.Message}{Environment.NewLine}{packageFilePath}";

                        _view.ShowInformation(
                            completedMessage,
                            UiMessages.VaultBackupTitle,
                            expectedSessionRevision);
                        break;
                    }

                    case CreateVaultBackupPackageResultStatus.Cancelled:
                        // Cancellation is an expected terminal result, not an error dialog.
                        break;

                    case CreateVaultBackupPackageResultStatus.InvalidSourceState:
                    case CreateVaultBackupPackageResultStatus.UnsupportedDestination:
                        _view.ShowWarning(
                            result.Message,
                            UiMessages.VaultBackupTitle,
                            expectedSessionRevision);
                        break;

                    case CreateVaultBackupPackageResultStatus.IoOrSecurityFailure:
                        _view.ShowError(
                            UiMessages.UnableToCreateVaultBackup,
                            UiMessages.VaultBackupTitle,
                            expectedSessionRevision);
                        break;

                    default:
                        throw new InvalidOperationException(
                            "The backup handler returned an unsupported result status.");
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // Keep direct cancellation separate from unexpected failures. The Application handler
                // normally converts supported cancellation to an explicit Cancelled result.
                if (IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                {
                    _view.SetStatus(CreateVaultBackupPackageResult.Cancelled().Message);
                }
            }
            catch (Exception exception)
            {
                _logger.LogError(
                    "Vault-backup presentation failed. FailureType={FailureType}.",
                    exception.GetType().Name);

                result = CreateVaultBackupPackageResult.IoOrSecurityFailure();

                if (IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                {
                    _view.SetStatus(result.Message);
                    _view.ShowError(
                        UiMessages.UnableToCreateVaultBackup,
                        UiMessages.VaultBackupTitle,
                        expectedSessionRevision);
                }
            }
            finally
            {
                // Invalidate callbacks already queued by this operation before reopening submission.
                Interlocked.Increment(ref _vaultOperationVersion);
                Volatile.Write(
                    ref _isVaultOperationInProgress,
                    0);
            }
        });

        return result;
    }

    /// <summary>
    /// Restores a published vault backup after closing and draining normal process-local vault access.
    /// </summary>
    /// <param name="backupDirectory">The selected complete published backup directory.</param>
    /// <param name="progress">The optional observer receiving safe restore-stage metadata, including cancellation availability.</param>
    /// <param name="cancellationToken">The token used by the Application restore workflow at supported safe boundaries.</param>
    /// <returns>The restore outcome, or <see langword="null"/> when the request was not admitted.</returns>
    /// <remarks>
    /// This orchestration is deliberately not registered through <see cref="TrackOperationAsync"/>:
    /// it closes and drains that operation set before requesting exclusive vault maintenance.
    /// Recovery-required outcomes and failures after lease suspension retain both admission barriers.
    /// </remarks>
    public async Task<RestoreVaultResult?> RestoreVaultAsync(
        string backupDirectory,
        IProgress<RestoreVaultProgress>? progress = null,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(backupDirectory))
        {
            return RestoreVaultResult.Rejected();
        }

        // Share one interlocked admission slot with backup so the two maintenance
        // operations can never overlap within this MainForm presenter.
        if (Interlocked.CompareExchange(
                ref _isVaultOperationInProgress,
                1,
                0) != 0)
        {
            return null;
        }

        long operationVersion =
            Interlocked.Increment(ref _vaultOperationVersion);

        long expectedSessionRevision =
            _applicationSecuritySession.CurrentSnapshot.Revision;

        bool quiescenceSucceeded = false;
        bool suspensionAttempted = false;
        bool keepAdmissionClosed = false;
        RestoreVaultResult? result = null;

        try
        {
            if (!EnsureProtectedAccessAvailable() ||
                !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return null;
            }

            // Close presenter and workspace admission and drain all ordinary work.
            // The restore workflow itself is intentionally outside that tracked set.
            keepAdmissionClosed = true;

            // Close visible MainForm interaction before draining admitted
            // operations so users cannot continue submitting work during the
            // restore-maintenance transition.
            _view.SetVaultMaintenanceInProgress(true);

            await QuiesceAsync();
            quiescenceSucceeded = true;

            // Authentication can be revoked while existing work is draining.
            // The shared lease is still held at this point, so reopening the
            // successfully established presenter barrier is safe.
            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                ResumeAfterQuiescence();
                keepAdmissionClosed = false;

                // The shared lease was never suspended. Restore the view gate,
                // then reconcile against the current session instead of the stale revision.
                _view.SetVaultMaintenanceInProgress(false);
                EnsureProtectedAccessAvailable();

                return null;
            }

            // Releasing the process-local shared lease is the final step before
            // Application restore requests exclusive whole-vault maintenance.
            // Do not let user cancellation interrupt this admission transition.
            suspensionAttempted = true;
            await _startupCoordinator.SuspendVaultAccessAsync(
                CancellationToken.None);

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                // The active-use lease is now suspended. Without the original
                // authorized session, do not begin restore or reopen admission.
                _view.ShowVaultAccessUnavailableState(
                    UiMessages.VaultAccessUnavailableStatus);

                return null;
            }

            IProgress<RestoreVaultProgress>? operationProgress =
                progress is null
                    ? null
                    : new DelegateProgress<RestoreVaultProgress>(notification =>
                    {
                        // Progress carries only the safe stage and cancellation boundary.
                        try
                        {
                            _view.PostToUi(() =>
                            {
                                if (Volatile.Read(ref _isVaultOperationInProgress) == 0 ||
                                    Volatile.Read(ref _vaultOperationVersion) != operationVersion ||
                                    !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                                {
                                    return;
                                }

                                _view.UpdateVaultOperationProgress(
                                    GetVaultRestoreProgressMessage(notification.Stage),
                                    notification.CompletedDocuments,
                                    notification.TotalDocuments);

                                try
                                {
                                    progress.Report(notification);
                                }
                                catch (Exception observerException)
                                {
                                    _logger.LogWarning(
                                        "Vault-restore progress observer failed. FailureType={FailureType}.",
                                        observerException.GetType().Name);
                                }
                            });
                        }
                        catch (Exception dispatchException)
                        {
                            // Optional progress dispatch must not change restore authority.
                            _logger.LogWarning(
                                "Vault-restore progress dispatch failed. FailureType={FailureType}.",
                                dispatchException.GetType().Name);
                        }
                    });

            result = await _restoreVaultHandler.HandleAsync(
                new RestoreVaultCommand(backupDirectory),
                cancellationToken,
                operationProgress);

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                // Never present a terminal result into a different or revoked session.
                // Admission remains closed because the restore may have changed vault state.
                _view.ShowVaultAccessUnavailableState(
                    UiMessages.VaultAccessUnavailableStatus);

                return result;
            }

            string outcomeMessage =
                result.Status == RestoreVaultResultStatus.Rejected
                    ? GetRestoreRejectedMessage(result.FailureReason)
                    : result.Message;

            switch (result.Status)
            {
                case RestoreVaultResultStatus.RecoveryRequired:
                    // Startup recovery is the next recovery boundary.
                    // Keep this process unavailable and explain that a fresh
                    // application start must verify the durable restore state.
                    _view.ShowVaultAccessUnavailableState(
                        UiMessages.VaultRestoreRecoveryRequiredMessage);
                    _view.SetStatus(
                        UiMessages.VaultRestoreRecoveryRequiredMessage);
                    _view.ShowError(
                        UiMessages.VaultRestoreRecoveryRequiredMessage,
                        UiMessages.VaultRestoreTitle,
                        expectedSessionRevision);
                    return result;

                case RestoreVaultResultStatus.Completed:
                    // All old workspace and document presentations refer to the
                    // pre-restore vault. Dispose them while the UI remains quiescent.
                    UnsubscribeAllWorkspacePresentations();
                    _workspacePresentationManager.CloseAll();
                    break;

                case RestoreVaultResultStatus.Rejected:
                case RestoreVaultResultStatus.ActiveSessionsRemain:
                case RestoreVaultResultStatus.Cancelled:
                case RestoreVaultResultStatus.Failed:
                case RestoreVaultResultStatus.RolledBack:
                    // The Application result contract guarantees the previous
                    // authoritative vault remains intact for these terminal outcomes.
                    break;

                default:
                    throw new InvalidOperationException(
                        "The restore handler returned an unsupported result status.");
            }

            // Resume is not governed by the user's restore-cancellation token.
            // The coordinator rechecks the durable recovery journal before admitting use.
            await _startupCoordinator.ResumeVaultAccessAsync(
                CancellationToken.None);

            // Reopen presenter admission only after shared active-use admission succeeds.
            ResumeAfterQuiescence();
            keepAdmissionClosed = false;

            if (result.Status == RestoreVaultResultStatus.Completed &&
                IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                // Keep the prior view disabled until the new authoritative vault
                // has been reloaded; never briefly expose stale document/workspace data.
                await InitializeAsync();
            }

            // Reopen normal interaction only after the result is safe and the
            // completed restore, when applicable, has refreshed the main view.
            _view.SetVaultMaintenanceInProgress(false);

            if (IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                _view.SetStatus(outcomeMessage);

                switch (result.Status)
                {
                    case RestoreVaultResultStatus.Completed:
                        _view.ShowInformation(
                            result.Message,
                            UiMessages.VaultRestoreTitle,
                            expectedSessionRevision);
                        break;

                    case RestoreVaultResultStatus.Rejected:
                        _view.ShowWarning(
                            outcomeMessage,
                            UiMessages.VaultRestoreTitle,
                            expectedSessionRevision);
                        break;

                    case RestoreVaultResultStatus.ActiveSessionsRemain:
                    case RestoreVaultResultStatus.RolledBack:
                        _view.ShowWarning(
                            result.Message,
                            UiMessages.VaultRestoreTitle,
                            expectedSessionRevision);
                        break;

                    case RestoreVaultResultStatus.Cancelled:
                        // Cancellation is an expected terminal outcome, not an error dialog.
                        break;

                    case RestoreVaultResultStatus.Failed:
                        _view.ShowError(
                            result.Message,
                            UiMessages.VaultRestoreTitle,
                            expectedSessionRevision);
                        break;
                }
            }

            return result;
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Vault-restore presentation failed. FailureType={FailureType}.",
                exception.GetType().Name);

            // If quiescence completed but active-use suspension was never attempted,
            // the original shared lease is still retained and presenter admission
            // can be safely reopened. Once suspension was attempted, remain closed.
            if (quiescenceSucceeded && !suspensionAttempted)
            {
                try
                {
                    ResumeAfterQuiescence();
                    keepAdmissionClosed = false;

                    // Suspension was never attempted, so the shared lease is retained.
                    // Reconcile against the current session before reopening ordinary UI.
                    _view.SetVaultMaintenanceInProgress(false);
                    EnsureProtectedAccessAvailable();
                }
                catch (Exception resumeException)
                {
                    _logger.LogError(
                        "Vault-restore pre-maintenance resume failed. FailureType={FailureType}.",
                        resumeException.GetType().Name);
                }
            }

            if (suspensionAttempted)
            {
                // Once exclusive-maintenance admission has been attempted,
                // an unresolved failure must not expose the previous view as usable.
                _view.ShowVaultAccessUnavailableState(
                    UiMessages.VaultAccessUnavailableStatus);
            }
            else if (keepAdmissionClosed && !quiescenceSucceeded)
            {
                // Quiescence failure leaves some presentation operations
                // undrained. Retain the presenter barrier and make the visible
                // MainForm unavailable rather than implying that normal use resumed.
                _view.ShowVaultAccessUnavailableState(
                    UiMessages.VaultAccessUnavailableStatus);
            }

            if (IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                _view.SetStatus(UiMessages.UnableToRestoreVault);
                _view.ShowError(
                    UiMessages.UnableToRestoreVault,
                    UiMessages.VaultRestoreTitle,
                    expectedSessionRevision);
            }

            return result;
        }
        finally
        {
            // Invalidate progress callbacks queued before the terminal boundary.
            Interlocked.Increment(ref _vaultOperationVersion);

            if (!keepAdmissionClosed)
            {
                Volatile.Write(
                    ref _isVaultOperationInProgress,
                    0);
            }
            // A RecoveryRequired result or an unresolved post-suspension failure
            // intentionally retains the shared maintenance guard and closed barriers.
        }
    }

    /// <summary>
    /// Maps a typed Application rejection reason to a safe, actionable user message.
    /// </summary>
    /// <param name="failureReason">The safe rejection classification.</param>
    /// <returns>A user-facing message that does not expose exceptions or local paths.</returns>
    private static string GetRestoreRejectedMessage(
        RestoreVaultFailureReason failureReason)
    {
        return failureReason switch
        {
            RestoreVaultFailureReason.InvalidOrIncompleteBackup =>
                UiMessages.InvalidOrIncompleteVaultBackupMessage,

            RestoreVaultFailureReason.UnsupportedRecoveryTarget =>
                UiMessages.UnsupportedVaultBackupRecoveryTargetMessage,

            RestoreVaultFailureReason.RecoveryPrerequisiteUnavailable =>
                UiMessages.VaultKeyRecoveryPrerequisiteUnavailableMessage,

            _ => UiMessages.InvalidOrIncompleteVaultBackupMessage
        };
    }

    /// <summary>
    /// Maps an Application restore stage to safe main-window status text.
    /// </summary>
    /// <param name="stage">The restore stage reported by the Application contract.</param>
    /// <returns>Safe presentation text that does not expose backup paths or vault internals.</returns>
    private static string GetVaultRestoreProgressMessage(
        RestoreVaultProgressStage stage)
    {
        return stage switch
        {
            RestoreVaultProgressStage.ValidatingBackup => UiMessages.ValidatingVaultBackupForRestoreStatus,
            RestoreVaultProgressStage.RecoveringKeys => UiMessages.RecoveringVaultKeysStatus,
            RestoreVaultProgressStage.PreparingRollback => UiMessages.PreparingVaultRestoreRollbackStatus,
            RestoreVaultProgressStage.PromotingComponents => UiMessages.PromotingVaultRestoreStatus,
            RestoreVaultProgressStage.VerifyingRestoredVault => UiMessages.VerifyingRestoredVaultStatus,
            RestoreVaultProgressStage.CommittingRestore => UiMessages.CommittingVaultRestoreStatus,
            RestoreVaultProgressStage.RollingBack => UiMessages.RollingBackVaultRestoreStatus,
            _ => UiMessages.RestoringVaultStatus
        };
    }

    /// <summary>
    /// Maps a backup progress stage to safe dialog text without exposing paths or component details.
    /// </summary>
    /// <param name="stage">The stage reported by the Application backup contract.</param>
    /// <returns>Safe presentation text for the active progress dialog.</returns>
    private static string GetVaultBackupProgressMessage(
        VaultBackupProgressStage stage)
    {
        return stage switch
        {
            VaultBackupProgressStage.Preparing => UiMessages.PreparingVaultBackupStatus,
            VaultBackupProgressStage.CapturingDatabase => UiMessages.CapturingVaultBackupDatabaseStatus,
            VaultBackupProgressStage.CapturingDocuments => UiMessages.CapturingVaultBackupDocumentsStatus,
            VaultBackupProgressStage.ValidatingBackup => UiMessages.ValidatingVaultBackupStatus,
            VaultBackupProgressStage.PublishingBackup => UiMessages.PublishingVaultBackupStatus,
            _ => UiMessages.CreatingVaultBackupStatus
        };
    }

    /// <summary>
    /// Adapts a callback to the progress contract without capturing a synchronization context.
    /// </summary>
    /// <typeparam name="T">The type of progress notification.</typeparam>
    private sealed class DelegateProgress<T> : IProgress<T>
    {
        /// <summary>
        /// Receives progress notifications from the Application operation.</summary>
        private readonly Action<T> _report;

        /// <summary>
        /// Initializes the callback-backed progress observer.
        /// </summary>
        /// <param name="report">The callback invoked for each notification.</param>
        public DelegateProgress(Action<T> report)
        {
            ArgumentNullException.ThrowIfNull(report);
            _report = report;
        }

        /// <summary>
        /// Publishes one progress notification to the configured callback.
        /// </summary>
        /// <param name="value">The progress notification.</param>
        public void Report(T value)
        {
            _report(value);
        }
    }

    /// <summary>
    /// Starts the asynchronous read-only health-check request flow raised by the main form.
    /// </summary>
    /// <param name="sender">The view that raised the request.</param>
    /// <param name="e">The event data.</param>
    private async void OnVaultHealthCheckRequested(
        object? sender,
        EventArgs e)
    {
        await RunVaultHealthCheckRequestAsync();
    }

    /// <summary>
    /// Starts the asynchronous backup request flow raised by the main form.
    /// </summary>
    /// <param name="sender">The view that raised the request.</param>
    /// <param name="e">The event data.</param>
    private async void OnVaultBackupRequested(
        object? sender,
        EventArgs e)
    {
        await RunVaultBackupRequestAsync();
    }

    /// <summary>
    /// Starts the asynchronous restore request flow raised by the main form.
    /// </summary>
    /// <param name="sender">The view that raised the request.</param>
    /// <param name="e">The event data.</param>
    private async void OnVaultRestoreRequested(
        object? sender,
        EventArgs e)
    {
        await RunVaultRestoreRequestAsync();
    }

    /// <summary>
    /// Requests cancellation only when the latest Application progress notification
    /// explicitly marks the current stage as safely cancellable.
    /// </summary>
    /// <param name="sender">The view that raised the request.</param>
    /// <param name="e">The event data.</param>
    private void OnCancelVaultOperationRequested(
        object? sender,
        EventArgs e)
    {
        if (Volatile.Read(ref _vaultOperationCanCancel) == 0)
        {
            return;
        }

        CancellationTokenSource? cancellationSource =
            Volatile.Read(ref _vaultOperationCancellationTokenSource)
            ?? Volatile.Read(ref _vaultHealthCancellationTokenSource);

        try
        {
            cancellationSource?.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Completion may dispose the source between the read and cancellation.
        }
        catch (Exception cancellationException)
        {
            _logger.LogError(
                "Vault-operation cancellation request failed. FailureType={FailureType}.",
                cancellationException.GetType().Name);
        }
    }

    /// <summary>
    /// Runs the health-check progress dialog, Application assessment and
    /// results presentation as one duplicate-protected main-window request.
    /// </summary>
    /// <returns>A task representing the complete health-check request flow.</returns>
    /// <remarks>
    /// A Check again request starts a new assessment using a fresh cancellation
    /// source. The preceding results Form has returned from its session-bound
    /// modal coordinator and has been disposed before the next progress Form opens.
    /// </remarks>
    private async Task RunVaultHealthCheckRequestAsync()
    {
        if (Interlocked.CompareExchange(
                ref _vaultOperationRequestInProgress,
                1,
                0) != 0)
        {
            return;
        }

        long expectedSessionRevision =
            _applicationSecuritySession.CurrentSnapshot.Revision;

        CancellationTokenSource? cancellationSource = null;

        try
        {
            if (!EnsureProtectedAccessAvailable() ||
                !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision) ||
                IsQuiescing() ||
                Volatile.Read(ref _isVaultOperationInProgress) != 0)
            {
                return;
            }

            while (true)
            {
                // Revalidate admission before creating each assessment cycle.
                if (!EnsureProtectedAccessAvailable() ||
                    !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision) ||
                    IsQuiescing() ||
                    Volatile.Read(ref _isVaultOperationInProgress) != 0)
                {
                    break;
                }

                // Each assessment cycle owns a fresh cancellation source.
                var healthCancellationSource =
                    new CancellationTokenSource();

                cancellationSource = healthCancellationSource;

                if (Interlocked.CompareExchange(
                        ref _vaultHealthCancellationTokenSource,
                        healthCancellationSource,
                        null) is not null)
                {
                    healthCancellationSource.Dispose();
                    cancellationSource = null;
                    break;
                }

                // Close the publication race with lock and quiescence transitions.
                if (healthCancellationSource.IsCancellationRequested ||
                    !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision) ||
                    IsQuiescing() ||
                    Volatile.Read(ref _isVaultOperationInProgress) != 0)
                {
                    break;
                }

                Volatile.Write(ref _vaultOperationCanCancel, 0);

                _view.SetVaultOperationControlsEnabled(false);
                _view.SetVaultOperationCancellationState(true, false);

                VaultHealthAssessment? assessment = null;

                await _view.ShowVaultOperationProgressDialogAsync(
                    UiMessages.VaultHealthCheckTitle,
                    UiMessages.VaultHealthProgressHeading,
                    UiMessages.VaultHealthProgressDescription,
                    UiMessages.AssessingVaultHealthStatus,
                    expectedSessionRevision,
                    async () =>
                    {
                        // Preserve the typed result while using the shared Task-based view contract.
                        assessment = await AssessVaultHealthTrackedAsync(
                            expectedSessionRevision,
                            healthCancellationSource.Token);
                    },
                    presentationMode: VaultOperationProgressPresentationMode.HealthAssessment);

                // The progress dialog has returned, drained its operation and been disposed.
                ReleaseVaultHealthCancellationSource(cancellationSource);
                cancellationSource = null;

                // Never present an assessment after cancellation or session revocation.
                if (assessment is null ||
                    !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision) ||
                    IsQuiescing())
                {
                    break;
                }

                VaultHealthResultsViewData results =
                    VaultHealthPresentationMapper.Map(assessment);

                // MainForm returns only after the results Form has been closed and disposed.
                bool checkAgain =
                    _view.ShowVaultHealthResults(
                        results,
                        expectedSessionRevision);

                if (!checkAgain ||
                    !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision) ||
                    IsQuiescing())
                {
                    break;
                }

                // The next iteration starts only after the previous results dialog returned.
            }
        }
        catch (OperationCanceledException) when (
            cancellationSource?.IsCancellationRequested == true)
        {
            // Revocation, disposal and quiescence are expected cancellation boundaries.
            // A cancelled operation deliberately produces no results dialog.
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Vault-health request presentation failed. FailureType={FailureType}.",
                exception.GetType().Name);

            if (IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                _view.ShowError(
                    UiMessages.UnableToAssessVaultHealth,
                    UiMessages.VaultHealthCheckTitle,
                    expectedSessionRevision);
            }
        }
        finally
        {
            // Reject progress callbacks queued by the completed assessment cycle.
            Interlocked.Increment(ref _vaultOperationVersion);

            ReleaseVaultHealthCancellationSource(cancellationSource);

            // Release request admission before restoring the protected menu controls.
            Interlocked.Exchange(
                ref _vaultOperationRequestInProgress,
                0);

            CompleteVaultOperationRequest();
        }
    }

    /// <summary>
    /// Runs backup folder selection and Application-handler invocation as one
    /// duplicate-protected UI request flow.
    /// </summary>
    /// <returns>A task representing the user-facing backup request flow.</returns>
    private async Task RunVaultBackupRequestAsync()
    {
        if (Interlocked.CompareExchange(
                ref _vaultOperationRequestInProgress,
                1,
                0) != 0)
        {
            return;
        }

        long expectedSessionRevision =
            _applicationSecuritySession.CurrentSnapshot.Revision;

        CancellationTokenSource? cancellationSource = null;

        try
        {
            if (!EnsureProtectedAccessAvailable() ||
                !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            // Disable both maintenance entry points before opening the picker so
            // repeated clicks cannot open competing native dialogs.
            _view.SetVaultOperationControlsEnabled(false);

            string? destinationFilePath =
                _view.SelectVaultBackupDestinationFilePath();

            // Native modal dialogs can outlive the session that opened them.
            // Revalidate before passing any selection to the Application layer.
            if (string.IsNullOrWhiteSpace(destinationFilePath) ||
                !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            // The selected destination does not start backup creation.
            // Require explicit confirmation from the authenticated session.
            if (!_view.ConfirmVaultBackup(expectedSessionRevision) ||
                !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            cancellationSource = new CancellationTokenSource();

            if (Interlocked.CompareExchange(
                    ref _vaultOperationCancellationTokenSource,
                    cancellationSource,
                    null) is not null)
            {
                cancellationSource.Dispose();
                cancellationSource = null;
                return;
            }

            Volatile.Write(ref _vaultOperationCanCancel, 0);
            _view.SetVaultOperationCancellationState(true, false);

            IProgress<VaultBackupProgress> operationProgress =
                new DelegateProgress<VaultBackupProgress>(notification =>
                {
                    Volatile.Write(
                        ref _vaultOperationCanCancel,
                        notification.CanCancel ? 1 : 0);

                    _view.SetVaultOperationCancellationState(
                        true,
                        notification.CanCancel);
                });

            await _view.ShowVaultOperationProgressDialogAsync(
                UiMessages.VaultBackupTitle,
                UiMessages.VaultBackupProgressHeading,
                UiMessages.VaultBackupProgressDescription,
                UiMessages.CreatingVaultBackupStatus,
                expectedSessionRevision,
                () => CreateVaultBackupAsync(
                    destinationFilePath,
                    operationProgress,
                    cancellationSource.Token));
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Vault-backup request presentation failed. FailureType={FailureType}.",
                exception.GetType().Name);

            if (IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                _view.ShowError(
                    UiMessages.UnableToCreateVaultBackup,
                    UiMessages.VaultBackupTitle,
                    expectedSessionRevision);
            }
        }
        finally
        {
            ReleaseVaultOperationCancellationSource(cancellationSource);
            CompleteVaultOperationRequest();
            Interlocked.Exchange(ref _vaultOperationRequestInProgress, 0);
        }
    }

    /// <summary>
    /// Runs restore folder selection, explicit replacement confirmation and
    /// Application-handler invocation as one duplicate-protected UI request flow.
    /// </summary>
    /// <returns>A task representing the user-facing restore request flow.</returns>
    private async Task RunVaultRestoreRequestAsync()
    {
        if (Interlocked.CompareExchange(
                ref _vaultOperationRequestInProgress,
                1,
                0) != 0)
        {
            return;
        }

        long expectedSessionRevision =
            _applicationSecuritySession.CurrentSnapshot.Revision;

        CancellationTokenSource? cancellationSource = null;

        try
        {
            if (!EnsureProtectedAccessAvailable() ||
                !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            _view.SetVaultOperationControlsEnabled(false);

            string? backupDirectory =
                _view.SelectVaultRestoreBackupPath();

            if (string.IsNullOrWhiteSpace(backupDirectory) ||
                !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            // The confirmation explicitly describes replacement and the supported
            // DPAPI recovery target. It is bound to the session that opened the picker.
            if (!_view.ConfirmVaultRestore(expectedSessionRevision) ||
                !IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            cancellationSource = new CancellationTokenSource();

            if (Interlocked.CompareExchange(
                    ref _vaultOperationCancellationTokenSource,
                    cancellationSource,
                    null) is not null)
            {
                cancellationSource.Dispose();
                cancellationSource = null;
                return;
            }

            Volatile.Write(ref _vaultOperationCanCancel, 0);
            _view.SetVaultOperationCancellationState(true, false);

            IProgress<RestoreVaultProgress> operationProgress =
                new DelegateProgress<RestoreVaultProgress>(notification =>
                {
                    Volatile.Write(
                        ref _vaultOperationCanCancel,
                        notification.CanCancel ? 1 : 0);

                    _view.SetVaultOperationCancellationState(
                        true,
                        notification.CanCancel);
                });

            // Restore is intentionally not wrapped in TrackOperationAsync:
            // it must quiesce and drain that operation set before maintenance.
            await _view.ShowVaultOperationProgressDialogAsync(
                UiMessages.VaultRestoreTitle,
                UiMessages.VaultRestoreProgressHeading,
                UiMessages.VaultRestoreProgressDescription,
                UiMessages.RestoringVaultStatus,
                expectedSessionRevision,
                () => RestoreVaultAsync(
                    backupDirectory,
                    operationProgress,
                    cancellationSource.Token));
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Vault-restore request presentation failed. FailureType={FailureType}.",
                exception.GetType().Name);

            if (IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                _view.ShowError(
                    UiMessages.UnableToRestoreVault,
                    UiMessages.VaultRestoreTitle,
                    expectedSessionRevision);
            }
        }
        finally
        {
            ReleaseVaultOperationCancellationSource(cancellationSource);
            CompleteVaultOperationRequest();
            Interlocked.Exchange(ref _vaultOperationRequestInProgress, 0);
        }
    }

    /// <summary>
    /// Detaches and disposes the cancellation source owned by a completed UI request.
    /// </summary>
    /// <param name="cancellationSource">The source created by the request, if it was admitted.</param>
    private void ReleaseVaultOperationCancellationSource(
        CancellationTokenSource? cancellationSource)
    {
        if (cancellationSource is null)
        {
            return;
        }

        Interlocked.CompareExchange(
            ref _vaultOperationCancellationTokenSource,
            null,
            cancellationSource);

        cancellationSource.Dispose();
    }

    /// <summary>
    /// Requests immediate cancellation of the active health assessment.
    /// </summary>
    /// <remarks>
    /// Called before UI dispatch on session revocation and before quiescence or
    /// disposal drains the tracked operation.
    /// </remarks>
    private void CancelVaultHealthAssessmentImmediately()
    {
        CancellationTokenSource? cancellationSource =
            Volatile.Read(ref _vaultHealthCancellationTokenSource);

        if (cancellationSource is null)
        {
            return;
        }

        try
        {
            cancellationSource.Cancel();
        }
        catch (ObjectDisposedException)
        {
            // Request completion may dispose the source after this read.
        }
        catch (Exception cancellationException)
        {
            _logger.LogError(
                "Vault-health cancellation request failed. FailureType={FailureType}.",
                cancellationException.GetType().Name);
        }
    }

    /// <summary>
    /// Detaches and disposes the cancellation source owned by the health request.
    /// </summary>
    /// <param name="cancellationSource">The source created by the request, if it was admitted.</param>
    private void ReleaseVaultHealthCancellationSource(
        CancellationTokenSource? cancellationSource)
    {
        if (cancellationSource is null)
        {
            return;
        }

        Interlocked.CompareExchange(
            ref _vaultHealthCancellationTokenSource,
            null,
            cancellationSource);

        cancellationSource.Dispose();
    }

    /// <summary>
    /// Hides the cancel action and restores maintenance entry points only when
    /// the current authenticated session and presenter admission permit new work.
    /// The originating session revision was already revalidated after each modal picker
    /// and restore confirmation before any Application handler was invoked.
    /// </summary>
    private void CompleteVaultOperationRequest()
    {
        Volatile.Write(ref _vaultOperationCanCancel, 0);

        try
        {
            _view.PostToUi(() =>
            {
                _view.SetVaultOperationCancellationState(false, false);

                bool maySubmitAnotherOperation =
                    Volatile.Read(ref _isVaultOperationInProgress) == 0 &&
                    !IsQuiescing() &&
                    EnsureProtectedAccessAvailable();

                _view.SetVaultOperationControlsEnabled(
                    maySubmitAnotherOperation);
            });
        }
        catch (Exception dispatchException)
        {
            // A disposed form must not turn a completed background operation into an unobserved failure.
            _logger.LogError(
                "Vault-operation completion dispatch failed. FailureType={FailureType}.",
                dispatchException.GetType().Name);
        }
    }

    /// <summary>
    /// Imports the file selected by the user and processes it when a compatible text extractor is available.
    /// </summary>
    private void OnImportRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnImportRequested),
            () => OnImportRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnImportRequested event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnImportRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        ApplicationSecuritySessionSnapshot importSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        long importSessionRevision =
            importSnapshot.Revision;

        if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
        {
            return;
        }

        string? filePath = _view.SelectFileToImport();

        // The native file picker may return after protected access has been withdrawn.
        // Discard its selection rather than starting an import from the earlier session.
        if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(filePath))
        {
            _logger.LogDebug(
                LogMessages.DocumentImportCancelled);

            return;
        }

        _logger.LogInformation(
            LogMessages.DocumentImportStarted);

        _view.SetImportEnabled(false);
        _view.SetStatus(
            UiMessages.ImportingDocumentStatus);

        try
        {
            var command = new ImportDocumentCommand(
                filePath,
                null);

            var result =
                await _importDocumentHandler.HandleAsync(command);

            // Do not continue an import from a revoked or superseded session.
            if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
            {
                return;
            }

            if (result.Status ==
                ImportDocumentResultStatus.Success)
            {
                if (result.DocumentId is not Guid documentId)
                {
                    throw new InvalidOperationException(
                        "A successful document import did not return a document identifier.");
                }

                string fileName =
                    Path.GetFileName(filePath);

                DocumentProcessingOutcome? processingOutcome = null;

                if (_documentTextExtractorResolver.CanResolve(
                    fileName))
                {
                    if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
                    {
                        return;
                    }

                    DocumentProcessingOutcome currentProcessingOutcome;

                    try
                    {
                        currentProcessingOutcome =
                            await _documentProcessingService.ProcessWithOutcomeAsync(
                                documentId);
                    }
                    catch (Exception processingException)
                    {
                        // Processing has its own outcome boundary. A failure here
                        // must not be reported as a failure to import the document.
                        currentProcessingOutcome =
                            DocumentProcessingOutcomeMapper.FromException(
                                processingException);

                        if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
                        {
                            return;
                        }

                        if (currentProcessingOutcome.Status ==
                            DocumentProcessingOutcomeStatus.Failed)
                        {
                            _logger.LogSafeFailure(
                                LogLevel.Error,
                                DiagnosticOperationCodes.DocumentProcessingFailure,
                                ApplicationLogMessages.DocumentProcessingFailed,
                                processingException);
                        }
                    }

                    processingOutcome = currentProcessingOutcome;

                    if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
                    {
                        return;
                    }

                    if (currentProcessingOutcome.Status ==
                        DocumentProcessingOutcomeStatus.Succeeded)
                    {
                        _logger.LogInformation(
                            ApplicationLogMessages.DocumentProcessingCompleted);
                    }
                    else if (currentProcessingOutcome.Status ==
                        DocumentProcessingOutcomeStatus.NotFound)
                    {
                        _logger.LogWarning(
                            ApplicationLogMessages.DocumentProcessingNotFound);
                    }
                }
                else
                {
                    _logger.LogDebug(
                        LogMessages.DocumentProcessingSkippedWithoutTextExtractor,
                        Path.GetExtension(fileName));
                }

                await RefreshDocumentsAsync(importSessionRevision);

                if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
                {
                    return;
                }

                _view.SetSelectedDocumentId(
                    result.DocumentId);

                if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
                {
                    return;
                }

                _view.SetOpenEnabled(
                    result.DocumentId.HasValue);

                if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
                {
                    return;
                }

                UpdateReprocessEnabled();

                if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
                {
                    return;
                }

                _view.SetStatus(
                    result.Description);

                if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
                {
                    return;
                }

                _logger.LogInformation(
                    LogMessages.DocumentImportCompleted);

                _view.ShowInformation(
                    result.Description,
                    UiMessages.ImportCompleteTitle,
                    importSessionRevision);

                if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
                {
                    return;
                }

                if (processingOutcome is null)
                {
                    _view.SetStatus(
                        UiMessages.DocumentProcessingUnsupportedStatus);

                    if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
                    {
                        return;
                    }

                    _view.ShowWarning(
                        UiMessages.DocumentProcessingUnsupportedMessage,
                        UiMessages.DocumentProcessingTitle,
                        importSessionRevision);

                    return;
                }

                PresentDocumentProcessingOutcome(
                    processingOutcome,
                    UiMessages.DocumentProcessingCompletedStatus,
                    UiMessages.DocumentProcessingCompletedTitle,
                    importSessionRevision);

                return;
            }

            _logger.LogWarning(
                LogMessages.DocumentImportRejected);

            if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
            {
                return;
            }

            _view.SetStatus(
                result.Description);

            if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
            {
                return;
            }

            _view.ShowWarning(
                result.Description,
                UiMessages.ImportFailedTitle,
                importSessionRevision);
        }
        catch (Exception ex)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentImportUnexpectedFailure,
                LogMessages.DocumentImportFailed,
                ex);

            if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
            {
                return;
            }

            _view.SetStatus(
                UiMessages.UnexpectedImportError);

            if (!IsAuthorizedSessionRevisionCurrent(importSessionRevision))
            {
                return;
            }

            _view.ShowError(
                UiMessages.UnexpectedImportError,
                UiMessages.DeskVaultTitle,
                importSessionRevision);
        }
        finally
        {
            // An old operation must not re-enable controls in a locked
            // or newly authenticated session.
            if (IsAuthorizedSessionRevisionCurrent(importSessionRevision))
            {
                _view.SetImportEnabled(true);
            }
        }
    }


    /// <summary>
    /// Opens the selected document in an existing temporary presentation or a newly created temporary workspace.
    /// </summary>
    /// <param name="sender">The object that raised the open request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Keeps the operation bound to the initiating security-session revision and does not
    /// publish presentation updates after that session has been superseded.
    /// </remarks>
    private void OnOpenRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnOpenRequested),
            () => OnOpenRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnOpenRequested event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnOpenRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        ApplicationSecuritySessionSnapshot openSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        long openSessionRevision =
            openSnapshot.Revision;

        if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
        {
            return;
        }

        if (_view.SelectedDocumentId is not Guid documentId)
        {
            _logger.LogDebug(
                LogMessages.DocumentOpenSkippedWithoutSelection);

            return;
        }

        _logger.LogInformation(
            LogMessages.DocumentOpenStarted);

        _view.SetOpenEnabled(false);
        _view.SetStatus(
            UiMessages.OpeningDocumentStatus);

        try
        {
            WorkspacePresentation? existingTemporaryPresentation =
                _workspacePresentationManager.FindTemporaryByDocument(
                    documentId);

            if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
            {
                return;
            }

            if (existingTemporaryPresentation is not null)
            {
                existingTemporaryPresentation.Activate();

                if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
                {
                    return;
                }

                _view.SetStatus(
                    UiMessages.DocumentOpenedStatus);

                _logger.LogInformation(
                    LogMessages.DocumentOpenCompleted);

                return;
            }

            var workspaceResult =
                await _createWorkspaceHandler.HandleAsync(
                    new CreateWorkspaceCommand(
                        Name: null,
                        Description: null,
                        IsPersistent: false,
                        DocumentIds: [documentId]));

            // Workspace creation may complete after session revocation.
            if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
            {
                return;
            }

            if (workspaceResult.Status !=
                CreateWorkspaceResultStatus.Success ||
                workspaceResult.Workspace is null)
            {
                _logger.LogWarning(
                    LogMessages.TemporaryWorkspaceCreationFailed);

                if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
                {
                    return;
                }

                _view.SetStatus(
                    workspaceResult.Description);

                if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
                {
                    return;
                }

                _view.ShowError(
                    workspaceResult.Description,
                    UiMessages.OpenDocumentTitle,
                    openSessionRevision);

                return;
            }

            var presentation =
                GetOrCreateWorkspacePresentation(
                    workspaceResult.Workspace.Id,
                    workspaceResult.Workspace.TypeOfWorkspace,
                    workspaceResult.Workspace.Name,
                    workspaceResult.Workspace.Description,
                    openSessionRevision);

            if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
            {
                return;
            }

            SubscribeWorkspacePresentation(
                presentation);

            if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
            {
                return;
            }

            await presentation.SetWorkspaceDocumentsAsync(
                workspaceResult.Workspace.Memberships.Select(
                    membership => membership.DocumentId));

            if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
            {
                return;
            }

            await presentation.OpenDocumentAsync(
                documentId);

            if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
            {
                return;
            }

            _view.SetStatus(
                UiMessages.DocumentOpenedStatus);

            _logger.LogInformation(
                LogMessages.DocumentOpenCompleted);
        }
        catch (Exception ex)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentOpenFailure,
                LogMessages.DocumentOpenFailed,
                ex);

            if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
            {
                return;
            }

            _view.SetStatus(
                UiMessages.UnableToOpenDocumentStatus);

            if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
            {
                return;
            }

            _view.ShowError(
                UiMessages.UnableToOpenDocument,
                UiMessages.OpenDocumentTitle,
                openSessionRevision);
        }
        finally
        {
            // Do not restore controls for a revoked or superseded session.
            if (IsAuthorizedSessionRevisionCurrent(openSessionRevision))
            {
                _view.SetOpenEnabled(
                    _view.SelectedDocumentId.HasValue);

                UpdateReprocessEnabled();
            }
        }
    }

    /// <summary>
    /// Updates the workspace actions available for the current main-window selection.
    /// </summary>
    /// <param name="sender">The object that raised the selection event.</param>
    /// <param name="e">The event data.</param>
    private void OnWorkspaceSelectionChanged(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        if (_view.SelectedWorkspaceId is not Guid workspaceId)
        {
            _view.SetWorkspaceOpenEnabled(false);
            _view.SetWorkspaceRemoveEnabled(false);

            return;
        }

        _view.SetWorkspaceOpenEnabled(true);
        _view.SetWorkspaceRemoveEnabled(true);

        _logger.LogDebug(
            LogMessages.WorkspaceSelected,
            workspaceId);
    }

    /// <summary>
    /// Collects workspace details, creates the persistent workspace and opens its presentation.
    /// </summary>
    /// <param name="sender">The object that raised the create request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Revalidates the initiating security-session revision after modal interaction and
    /// asynchronous operations before updating the main view.
    /// </remarks>
    private void OnWorkspaceCreateRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnWorkspaceCreateRequested),
            () => OnWorkspaceCreateRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnWorkspaceCreateRequested event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnWorkspaceCreateRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        ApplicationSecuritySessionSnapshot createSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        long createSessionRevision =
            createSnapshot.Revision;

        if (!IsAuthorizedSessionRevisionCurrent(createSessionRevision))
        {
            return;
        }

        _logger.LogInformation(
            LogMessages.WorkspaceCreationRequested);

        WorkspaceCreateRequest? request =
            _view.ShowCreateWorkspaceDialog();

        if (!IsAuthorizedSessionRevisionCurrent(createSessionRevision))
        {
            return;
        }

        if (request is null)
        {
            return;
        }

        try
        {
            var result =
                await _createWorkspaceHandler.HandleAsync(
                    new CreateWorkspaceCommand(
                        Name: request.Name,
                        Description: request.Description,
                        IsPersistent: true,
                        DocumentIds: []));

            if (!IsAuthorizedSessionRevisionCurrent(createSessionRevision))
            {
                return;
            }

            if (result.Status !=
                CreateWorkspaceResultStatus.Success ||
                result.Workspace is null)
            {
                _logger.LogWarning(
                    LogMessages.WorkspaceCreationFailed,
                    result.Description);

                if (!IsAuthorizedSessionRevisionCurrent(createSessionRevision))
                {
                    return;
                }

                _view.SetStatus(
                    result.Description);

                if (!IsAuthorizedSessionRevisionCurrent(createSessionRevision))
                {
                    return;
                }

                _view.ShowWarning(
                    result.Description,
                    UiMessages.CreateWorkspaceTitle,
                    createSessionRevision);

                return;
            }

            await RefreshWorkspacesAsync(createSessionRevision);

            if (!IsAuthorizedSessionRevisionCurrent(createSessionRevision))
            {
                return;
            }

            _view.SetSelectedWorkspaceId(
                result.Workspace.Id);

            if (!IsAuthorizedSessionRevisionCurrent(createSessionRevision))
            {
                return;
            }

            await OpenWorkspaceAsync(
                result.Workspace.Id,
                createSessionRevision);

            if (!IsAuthorizedSessionRevisionCurrent(createSessionRevision))
            {
                return;
            }

            _logger.LogInformation(
                LogMessages.WorkspaceCreatedAndOpened,
                result.Workspace.Id);
        }
        catch (Exception ex)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspaceCreationFailure,
                LogMessages.WorkspaceCreationUnexpectedFailure,
                ex);

            if (!IsAuthorizedSessionRevisionCurrent(createSessionRevision))
            {
                return;
            }

            _view.SetStatus(
                UiMessages.UnableToCreateWorkspace);

            if (!IsAuthorizedSessionRevisionCurrent(createSessionRevision))
            {
                return;
            }

            _view.ShowError(
                UiMessages.UnableToCreateWorkspace,
                UiMessages.CreateWorkspaceTitle,
                createSessionRevision);
        }
    }

    /// <summary>
    /// Opens the workspace selected in the main window.
    /// </summary>
    /// <param name="sender">The object that raised the open request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// The operation is bound to the security-session revision captured when it begins.
    /// </remarks>
    private void OnWorkspaceOpenRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnWorkspaceOpenRequested),
            () => OnWorkspaceOpenRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnWorkspaceOpenRequested event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnWorkspaceOpenRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        ApplicationSecuritySessionSnapshot openSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        long openSessionRevision =
            openSnapshot.Revision;

        if (!IsAuthorizedSessionRevisionCurrent(openSessionRevision))
        {
            return;
        }

        if (_view.SelectedWorkspaceId is not Guid workspaceId)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceOpenSkippedWithoutSelection);

            return;
        }

        await OpenWorkspaceAsync(
            workspaceId,
            openSessionRevision);
    }

    /// <summary>
    /// Initiates deletion of the workspace selected in the main window.
    /// </summary>
    /// <param name="sender">The object that raised the delete request.</param>
    /// <param name="e">The event data.</param>
    private void OnMainFormDeleteWorkspaceRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnMainFormDeleteWorkspaceRequested),
            () => OnMainFormDeleteWorkspaceRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnMainFormDeleteWorkspaceRequested event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnMainFormDeleteWorkspaceRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        if (_view.SelectedWorkspaceId is not Guid workspaceId)
        {
            _logger.LogDebug(
                LogMessages.WorkspaceRemovalSkippedWithoutSelection);

            return;
        }

        string workspaceName =
            _view.SelectedWorkspaceName ??
            UiMessages.CurrentWorkspaceFallbackName;

        await DeleteWorkspaceAsync(
            workspaceId,
            workspaceName,
            clearMainWorkspaceSelection: true);
    }

    /// <summary>
    /// Refreshes the main workspace list after a presentation reports changed document membership.
    /// </summary>
    /// <param name="sender">The workspace presentation that raised the notification.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Ignores notifications from presentations that do not belong to the currently authorized session.
    /// </remarks>
    private void OnWorkspaceDocumentsUpdated(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnWorkspaceDocumentsUpdated),
            () => OnWorkspaceDocumentsUpdatedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnWorkspaceDocumentsUpdated event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnWorkspaceDocumentsUpdatedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        if (sender is not WorkspacePresentation presentation ||
            !IsAuthorizedSessionRevisionCurrent(
                presentation.SecuritySessionRevision))
        {
            return;
        }

        await RefreshWorkspacesAsync(
            presentation.SecuritySessionRevision);
    }

    /// <summary>
    /// Refreshes the main workspace list after a presentation reports changed workspace details.
    /// </summary>
    /// <param name="sender">The workspace presentation that raised the notification.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Ignores notifications from presentations that do not belong to the currently authorized session.
    /// </remarks>
    private void OnWorkspaceDetailsUpdated(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnWorkspaceDetailsUpdated),
            () => OnWorkspaceDetailsUpdatedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnWorkspaceDetailsUpdated event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnWorkspaceDetailsUpdatedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        if (sender is not WorkspacePresentation presentation ||
            !IsAuthorizedSessionRevisionCurrent(
                presentation.SecuritySessionRevision))
        {
            return;
        }

        await RefreshWorkspacesAsync(
            presentation.SecuritySessionRevision);
    }

    /// <summary>
    /// Routes a workspace revision conflict from its originating presentation to the conflict handler.
    /// </summary>
    /// <param name="sender">The workspace presentation that reported the conflict.</param>
    /// <param name="e">The workspace identifier and expected and current persisted revisions.</param>
    /// <remarks>
    /// Discards notifications from disposed, mismatched or unauthorized presentations.
    /// </remarks>
    private void OnWorkspaceConcurrencyConflict(
        object? sender,
        WorkspaceConcurrencyConflictEventArgs e)
    {
        StartTrackedOperation(
            nameof(OnWorkspaceConcurrencyConflict),
            () => OnWorkspaceConcurrencyConflictCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnWorkspaceConcurrencyConflict event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnWorkspaceConcurrencyConflictCoreAsync(
        object? sender,
        WorkspaceConcurrencyConflictEventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        if (sender is not WorkspacePresentation presentation ||
            presentation.IsDisposed ||
            presentation.WorkspaceId != e.WorkspaceId)
        {
            return;
        }

        long expectedSessionRevision =
            presentation.SecuritySessionRevision;

        if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
        {
            return;
        }

        await HandleWorkspaceConcurrencyConflictAsync(
            e.WorkspaceId,
            presentation.WorkspaceName ??
                UiMessages.CurrentWorkspaceFallbackName,
            e.ExpectedRevision,
            e.CurrentRevision,
            expectedSessionRevision);
    }

    /// <summary>
    /// Initiates deletion of the persistent workspace represented by the requesting presentation.
    /// </summary>
    /// <param name="sender">The workspace presentation that raised the delete request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Carries the presentation's security-session revision into the deletion workflow.
    /// </remarks>
    private void OnWorkspaceDeleteRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnWorkspaceDeleteRequested),
            () => OnWorkspaceDeleteRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnWorkspaceDeleteRequested event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnWorkspaceDeleteRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        if (sender is not WorkspacePresentation presentation)
        {
            _logger.LogWarning(
                LogMessages.WorkspaceDeletionUnexpectedSender);

            return;
        }

        long expectedSessionRevision =
            presentation.SecuritySessionRevision;

        if (!IsAuthorizedSessionRevisionCurrent(
                expectedSessionRevision))
        {
            return;
        }

        await DeleteWorkspaceAsync(
            presentation.WorkspaceId,
            presentation.WorkspaceName ??
                UiMessages.CurrentWorkspaceFallbackName,
            clearMainWorkspaceSelection:
                _view.SelectedWorkspaceId ==
                presentation.WorkspaceId,
            expectedSecuritySessionRevision:
                expectedSessionRevision);
    }

    /// <summary>
    /// Closes the active workspace and releases its subscribed presentation.
    /// </summary>
    /// <param name="sender">The workspace presentation that raised the close request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Separates closing the process-local active workspace from deleting its persisted workspace.
    /// </remarks>
    private void OnWorkspaceCloseRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnWorkspaceCloseRequested),
            () => OnWorkspaceCloseRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnWorkspaceCloseRequested event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnWorkspaceCloseRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        if (sender is not WorkspacePresentation presentation)
        {
            _logger.LogWarning(
                LogMessages.WorkspaceCloseUnexpectedSender);

            return;
        }

        long closeSessionRevision =
            presentation.SecuritySessionRevision;

        if (!IsAuthorizedSessionRevisionCurrent(
                closeSessionRevision))
        {
            return;
        }

        Guid workspaceId =
            presentation.WorkspaceId;

        _logger.LogInformation(
            LogMessages.WorkspaceCloseRequested,
            workspaceId);

        try
        {
            var result =
                await _closeWorkspaceHandler.HandleAsync(
                    new CloseWorkspaceCommand(
                        workspaceId));

            if (!IsAuthorizedSessionRevisionCurrent(closeSessionRevision))
            {
                return;
            }

            if (result.Status !=
                CloseWorkspaceResultStatus.Success)
            {
                _logger.LogWarning(
                    LogMessages.WorkspaceCloseRejected,
                    workspaceId,
                    result.Description);

                _view.SetStatus(
                    result.Description);

                if (!IsAuthorizedSessionRevisionCurrent(closeSessionRevision))
                {
                    return;
                }

                _view.ShowWarning(
                    result.Description,
                    UiMessages.CloseWorkspace,
                    closeSessionRevision);

                return;
            }

            UnsubscribeWorkspacePresentation(presentation);

            _workspacePresentationManager.Close(
                workspaceId);

            if (!IsAuthorizedSessionRevisionCurrent(closeSessionRevision))
            {
                return;
            }

            _view.SetStatus(
                result.Description);

            _logger.LogInformation(
                LogMessages.WorkspaceClosed,
                workspaceId);
        }
        catch (Exception ex)
        {
            if (!IsAuthorizedSessionRevisionCurrent(closeSessionRevision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspaceCloseFailure,
                LogMessages.WorkspaceCloseUnexpectedFailure,
                ex);

            _view.SetStatus(
                UiMessages.UnableToCloseWorkspace);

            if (!IsAuthorizedSessionRevisionCurrent(closeSessionRevision))
            {
                return;
            }

            _view.ShowError(
                UiMessages.UnableToCloseWorkspace,
                UiMessages.CloseWorkspace,
                closeSessionRevision);
        }
    }

    // Offers an explicit refresh after a revision conflict; the failed
    // mutation is never retried.
    /// <summary>
    /// Offers an explicit user-confirmed refresh after a workspace revision conflict.
    /// </summary>
    /// <param name="workspaceId">The identifier of the conflicted workspace.</param>
    /// <param name="workspaceName">The workspace name displayed in the confirmation.</param>
    /// <param name="expectedWorkspaceRevision">The revision carried by the stale workspace snapshot.</param>
    /// <param name="currentWorkspaceRevision">The revision currently persisted for the workspace.</param>
    /// <param name="expectedSessionRevision">The security-session revision that owns the conflict interaction.</param>
    /// <returns>A task representing the confirmation and optional refresh workflow.</returns>
    /// <remarks>
    /// The failed mutation is never retried. Only one refresh flow per workspace is allowed
    /// at a time, and the session is revalidated after the modal confirmation.
    /// </remarks>
    private async Task HandleWorkspaceConcurrencyConflictAsync(
        Guid workspaceId,
        string workspaceName,
        long expectedWorkspaceRevision,
        long currentWorkspaceRevision,
        long expectedSessionRevision)
    {
        if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
        {
            return;
        }

        // A workspace can generate multiple conflicts while an earlier
        // confirmation or refresh is still being processed.
        if (!_workspaceRefreshesInProgress.Add(workspaceId))
        {
            return;
        }

        try
        {
            _logger.LogWarning(
                LogMessages.WorkspaceConcurrencyConflictDetected,
                expectedWorkspaceRevision,
                currentWorkspaceRevision);

            bool refreshConfirmed =
                _view.ConfirmWorkspaceRefresh(
                    workspaceName,
                    expectedSessionRevision);

            // The confirmation dialog is modal; revalidate its owning session.
            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision) ||
                !refreshConfirmed)
            {
                return;
            }

            await RefreshWorkspaceFromPersistenceAsync(
                workspaceId,
                expectedSessionRevision);
        }
        finally
        {
            _workspaceRefreshesInProgress.Remove(workspaceId);
        }
    }

    // Evicts the stale process-local snapshot before reopening from persistence.
    /// <summary>
    /// Evicts the stale active workspace and presentation before opening the persisted workspace again.
    /// </summary>
    /// <param name="workspaceId">The identifier of the workspace to reload.</param>
    /// <param name="expectedSessionRevision">The security-session revision that owns the refresh.</param>
    /// <returns>A task representing the workspace reload operation.</returns>
    /// <remarks>
    /// Closes the process-local aggregate before reopening so the open handler must retrieve
    /// the current workspace snapshot from persistence. It does not repeat the failed mutation.
    /// </remarks>
    private async Task RefreshWorkspaceFromPersistenceAsync(
        Guid workspaceId,
        long expectedSessionRevision)
    {
        if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
        {
            return;
        }

        try
        {
            // OpenWorkspaceHandler intentionally returns an already-active
            // aggregate without querying persistence. Remove the stale active
            // aggregate before reopening so the repository is queried again.
            await _closeWorkspaceHandler.HandleAsync(
                new CloseWorkspaceCommand(workspaceId));

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            // Detach callbacks before disposing the old presentation.
            UnsubscribeWorkspacePresentations(workspaceId);

            _workspacePresentationManager.Close(
                workspaceId);

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            // This is a fresh open only. The failed mutation is not repeated.
            await OpenWorkspaceAsync(
                workspaceId,
                expectedSessionRevision);
        }
        catch (Exception exception)
        {
            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspaceOpenFailure,
                LogMessages.WorkspaceOpenUnexpectedFailure,
                exception);

            _view.SetStatus(
                UiMessages.UnableToOpenWorkspace);

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            _view.ShowError(
                UiMessages.UnableToOpenWorkspace,
                UiMessages.OpenWorkspaceTitle,
                expectedSessionRevision);
        }
    }

    /// <summary>
    /// Confirms and deletes a persistent workspace, then releases its presentation and refreshes the workspace list.
    /// </summary>
    /// <param name="workspaceId">The identifier of the workspace to delete.</param>
    /// <param name="workspaceName">The workspace name displayed in the confirmation.</param>
    /// <param name="clearMainWorkspaceSelection">Whether the main-window selection is cleared after successful deletion.</param>
    /// <param name="expectedSecuritySessionRevision">The owning session revision, or <see langword="null"/> to capture the current revision.</param>
    /// <returns>A task representing the deletion workflow.</returns>
    /// <remarks>
    /// A stale deletion is not retried. A concurrency conflict is routed to the separate
    /// explicit refresh workflow, and presentation state is changed only after successful deletion.
    /// </remarks>
    private async Task DeleteWorkspaceAsync(
        Guid workspaceId,
        string workspaceName,
        bool clearMainWorkspaceSelection,
        long? expectedSecuritySessionRevision = null)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        ApplicationSecuritySessionSnapshot operationSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        long operationRevision =
            expectedSecuritySessionRevision ??
            operationSnapshot.Revision;

        if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
        {
            return;
        }

        if (!_view.ConfirmWorkspaceRemoval(
            workspaceName,
            operationRevision))
        {
            _logger.LogInformation(
                LogMessages.WorkspaceRemovalCancelled,
                workspaceId);

            return;
        }

        // The session may have changed while confirmation was open.
        if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
        {
            return;
        }

        _logger.LogInformation(
            LogMessages.WorkspaceRemovalRequested,
            workspaceId);

        try
        {
            var openResult =
                await _openWorkspaceHandler.HandleAsync(
                    new OpenWorkspaceCommand(workspaceId));

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            if (openResult.Status !=
                    OpenWorkspaceResultStatus.Activated &&
                openResult.Status !=
                    OpenWorkspaceResultStatus.AlreadyActive)
            {
                _logger.LogWarning(
                    LogMessages.WorkspaceRemovalActivationFailed,
                    workspaceId,
                    openResult.Description);

                if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
                {
                    return;
                }

                _view.SetStatus(
                    openResult.Description);

                if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
                {
                    return;
                }

                _view.ShowWarning(
                    openResult.Description,
                    UiMessages.DeleteWorkspace,
                    operationRevision);

                return;
            }

            // Revalidate immediately before starting the delete operation.
            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            var result =
                await _deleteWorkspaceHandler.HandleAsync(
                    new DeleteWorkspaceCommand(workspaceId));

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            if (result.Status !=
                DeleteWorkspaceResultStatus.Success)
            {
                _logger.LogWarning(
                    LogMessages.WorkspaceRemovalRejected,
                    workspaceId,
                    result.Description);

                if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
                {
                    return;
                }

                _view.SetStatus(
                    result.Description);

                if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
                {
                    return;
                }

                _view.ShowWarning(
                    result.Description,
                    UiMessages.DeleteWorkspace,
                    operationRevision);

                return;
            }

            // Domain deletion succeeded. Do not publish stale presentation state.
            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            UnsubscribeWorkspacePresentations(workspaceId);

            _workspacePresentationManager.Close(
                workspaceId);

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            await RefreshWorkspacesAsync(operationRevision);

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            if (clearMainWorkspaceSelection)
            {
                _view.SetSelectedWorkspaceId(null);
            }

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            _view.SetStatus(
                result.Description);

            _logger.LogInformation(
                LogMessages.WorkspaceRemoved,
                workspaceId);
        }
        catch (WorkspaceConcurrencyConflictException exception)
        {
            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            // A stale deletion must not be retried. Offer a separate,
            // explicit refresh of the authoritative persisted workspace.
            await HandleWorkspaceConcurrencyConflictAsync(
                workspaceId,
                workspaceName,
                exception.ExpectedRevision,
                exception.CurrentRevision,
                operationRevision);
        }
        catch (Exception ex)
        {
            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspaceRemovalFailure,
                LogMessages.WorkspaceRemovalUnexpectedFailure,
                ex);

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            _view.SetStatus(
                UiMessages.UnableToRemoveWorkspace);

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            _view.ShowError(
                UiMessages.UnableToRemoveWorkspace,
                UiMessages.DeleteWorkspace,
                operationRevision);
        }
    }

    /// <summary>
    /// Opens a workspace, restores its document presentations and activates its last active document when available.
    /// </summary>
    /// <param name="workspaceId">The identifier of the workspace to open.</param>
    /// <param name="expectedSessionRevision">The security-session revision that owns the open operation.</param>
    /// <returns>A task representing the workspace open and presentation-restoration workflow.</returns>
    /// <remarks>
    /// Restores documents in persisted membership order and checks the session revision
    /// before publishing presentation changes after asynchronous operations.
    /// </remarks>
    private async Task OpenWorkspaceAsync(
        Guid workspaceId,
        long expectedSessionRevision)
    {
        if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
        {
            return;
        }

        _logger.LogInformation(
            LogMessages.WorkspaceOpenStarted,
            workspaceId);

        try
        {
            var result =
                await _openWorkspaceHandler.HandleAsync(
                    new OpenWorkspaceCommand(workspaceId));

            // The handler may finish after the initiating session was revoked.
            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            if (result.Status != OpenWorkspaceResultStatus.Activated &&
                result.Status != OpenWorkspaceResultStatus.AlreadyActive)
            {
                _logger.LogWarning(
                    LogMessages.WorkspaceOpenRejected,
                    workspaceId,
                    result.Description);

                if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                {
                    return;
                }

                _view.SetStatus(
                    result.Description);

                if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                {
                    return;
                }

                _view.ShowWarning(
                    result.Description,
                    UiMessages.OpenWorkspaceTitle,
                    expectedSessionRevision);

                return;
            }

            if (result.MissingDocumentIds.Count > 0)
            {
                _logger.LogWarning(
                    LogMessages.WorkspaceOpenedWithMissingDocuments,
                    workspaceId,
                    result.MissingDocumentIds.Count);

                if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                {
                    return;
                }

                _view.ShowWarning(
                    result.Description,
                    UiMessages.OpenWorkspaceTitle,
                    expectedSessionRevision);
            }

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            if (result.Workspace is null)
            {
                throw new InvalidOperationException(
                    "A successful workspace open did not return a workspace.");
            }

            var presentation =
                GetOrCreateWorkspacePresentation(
                    result.Workspace.Id,
                    result.Workspace.TypeOfWorkspace,
                    result.Workspace.Name,
                    result.Workspace.Description,
                    expectedSessionRevision);

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            SubscribeWorkspacePresentation(
                presentation);

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            await presentation.SetWorkspaceDocumentsAsync(
                result.Workspace.Memberships.Select(
                    membership => membership.DocumentId));

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            foreach (var membership in
                     result.Workspace.Memberships.OrderBy(
                         membership => membership.Order))
            {
                if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                {
                    return;
                }

                bool documentAlreadyPresented =
                    presentation.ContainsDocument(
                        membership.DocumentId);

                if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                {
                    return;
                }

                if (!documentAlreadyPresented)
                {
                    await presentation.OpenDocumentAsync(
                        membership.DocumentId);

                    if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                    {
                        return;
                    }
                }
            }

            if (result.Workspace.LastActiveDocumentId is Guid lastActiveDocumentId)
            {
                if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
                {
                    return;
                }

                presentation.ActivateDocument(
                    lastActiveDocumentId);
            }

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            _view.SetStatus(
                result.Description);

            _logger.LogInformation(
                LogMessages.WorkspaceOpened,
                workspaceId);
        }
        catch (Exception ex)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.WorkspaceOpenFailure,
                LogMessages.WorkspaceOpenUnexpectedFailure,
                ex);

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            _view.SetStatus(
                UiMessages.UnableToOpenWorkspace);

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            _view.ShowError(
                UiMessages.UnableToOpenWorkspace,
                UiMessages.OpenWorkspaceTitle,
                expectedSessionRevision);
        }
    }

    /// <summary>
    /// Subscribes the presenter to the events raised by a live workspace presentation.
    /// </summary>
    /// <param name="presentation">The workspace presentation to subscribe.</param>
    /// <remarks>
    /// Detaches superseded presentations first and records the subscription to prevent duplicate handlers.
    /// </remarks>
    private void SubscribeWorkspacePresentation(
        WorkspacePresentation presentation)
    {
        if (_disposed ||
            presentation.IsDisposed)
        {
            return;
        }

        DetachSupersededWorkspacePresentations(
            presentation.WorkspaceId,
            presentation.SecuritySessionRevision);

        if (!_subscribedWorkspacePresentations.Add(presentation))
        {
            return;
        }

        presentation.DocumentRemoved +=
            OnDocumentRemoved;

        presentation.WorkspaceDetailsUpdated +=
            OnWorkspaceDetailsUpdated;

        presentation.WorkspaceConcurrencyConflict +=
            OnWorkspaceConcurrencyConflict;

        presentation.WorkspaceDeleteRequested +=
            OnWorkspaceDeleteRequested;

        presentation.WorkspaceDocumentsUpdated +=
            OnWorkspaceDocumentsUpdated;

        presentation.WorkspaceCloseRequested +=
            OnWorkspaceCloseRequested;
    }

    /// <summary>
    /// Detaches all presenter event handlers from a previously subscribed workspace presentation.
    /// </summary>
    /// <param name="presentation">The workspace presentation to unsubscribe.</param>
    /// <remarks>
    /// Does nothing when the presentation is not tracked as subscribed.
    /// </remarks>
    private void UnsubscribeWorkspacePresentation(
        WorkspacePresentation presentation)
    {
        if (!_subscribedWorkspacePresentations.Remove(presentation))
        {
            return;
        }

        presentation.DocumentRemoved -=
            OnDocumentRemoved;

        presentation.WorkspaceDetailsUpdated -=
            OnWorkspaceDetailsUpdated;

        presentation.WorkspaceConcurrencyConflict -=
            OnWorkspaceConcurrencyConflict;

        presentation.WorkspaceDeleteRequested -=
            OnWorkspaceDeleteRequested;

        presentation.WorkspaceDocumentsUpdated -=
            OnWorkspaceDocumentsUpdated;

        presentation.WorkspaceCloseRequested -=
            OnWorkspaceCloseRequested;
    }

    /// <summary>
    /// Detaches presenter event handlers from every subscribed presentation for the specified workspace.
    /// </summary>
    /// <param name="workspaceId">The identifier of the workspace whose presentations are unsubscribed.</param>
    private void UnsubscribeWorkspacePresentations(
        Guid workspaceId)
    {
        WorkspacePresentation[] presentations =
            [.. _subscribedWorkspacePresentations
                .Where(presentation =>
                    presentation.WorkspaceId == workspaceId)];

        foreach (WorkspacePresentation presentation in presentations)
        {
            UnsubscribeWorkspacePresentation(presentation);
        }
    }

    /// <summary>
    /// Detaches presenter event handlers from every tracked workspace presentation.
    /// </summary>
    private void UnsubscribeAllWorkspacePresentations()
    {
        WorkspacePresentation[] presentations =
            [.. _subscribedWorkspacePresentations];

        foreach (WorkspacePresentation presentation in presentations)
        {
            UnsubscribeWorkspacePresentation(presentation);
        }
    }

    /// <summary>
    /// Unsubscribes disposed or older-session presentations for the specified workspace.
    /// </summary>
    /// <param name="workspaceId">The identifier of the workspace being checked.</param>
    /// <param name="expectedSessionRevision">The session revision required by the replacement presentation.</param>
    /// <remarks>
    /// Prevents callbacks from a superseded presentation from updating the current session.
    /// </remarks>
    private void DetachSupersededWorkspacePresentations(
        Guid workspaceId,
        long expectedSessionRevision)
    {
        WorkspacePresentation[] supersededPresentations =
            [.. _subscribedWorkspacePresentations
                .Where(presentation =>
                    presentation.WorkspaceId == workspaceId &&
                    (presentation.IsDisposed ||
                     presentation.SecuritySessionRevision != expectedSessionRevision))];

        foreach (WorkspacePresentation presentation in supersededPresentations)
        {
            UnsubscribeWorkspacePresentation(presentation);
        }
    }

    /// <summary>
    /// Retrieves or creates a workspace presentation for the specified workspace and session.
    /// </summary>
    /// <param name="workspaceId">The identifier of the workspace.</param>
    /// <param name="workspaceType">The workspace type.</param>
    /// <param name="workspaceName">The optional workspace name.</param>
    /// <param name="description">The optional workspace description.</param>
    /// <param name="expectedSessionRevision">The security-session revision that owns the presentation.</param>
    /// <returns>The matching workspace presentation.</returns>
    /// <remarks>
    /// Detaches superseded presenter subscriptions before the manager can replace an older-session presentation.
    /// </remarks>
    private WorkspacePresentation GetOrCreateWorkspacePresentation(
        Guid workspaceId,
        WorkspaceType workspaceType,
        string? workspaceName,
        string? description,
        long expectedSessionRevision)
    {
        // The manager may replace an older-session presentation inside
        // GetOrCreate. Detach the presenter's handlers before that can happen.
        DetachSupersededWorkspacePresentations(
            workspaceId,
            expectedSessionRevision);

        return _workspacePresentationManager.GetOrCreate(
            workspaceId,
            workspaceType,
            workspaceName,
            description,
            expectedSessionRevision);
    }

    /// <summary>
    /// Confirms and removes the selected document, then refreshes the document and workspace lists.
    /// </summary>
    /// <param name="sender">The object that raised the removal request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Revalidates the security-session revision after confirmation and asynchronous work
    /// before publishing refreshed data or restoring the action controls.
    /// </remarks>
    private void OnRemoveDocumentRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnRemoveDocumentRequested),
            () => OnRemoveDocumentRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnRemoveDocumentRequested event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnRemoveDocumentRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        ApplicationSecuritySessionSnapshot operationSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        long operationRevision =
            operationSnapshot.Revision;

        if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
        {
            return;
        }

        if (_view.SelectedDocumentId is not Guid documentId)
        {
            _logger.LogDebug(
                LogMessages.DocumentRemovalSkippedWithoutSelection);

            return;
        }

        string? fileName =
            _view.SelectedDocumentFileName;

        if (string.IsNullOrWhiteSpace(fileName))
        {
            _logger.LogWarning(
                LogMessages.DocumentRemovalSkippedWithoutFileName);

            return;
        }

        bool confirmed =
            _view.ConfirmRemoval(
                fileName,
                operationRevision);

        // Confirmation is modal; the session may have locked while it was open.
        if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
        {
            return;
        }

        if (!confirmed)
        {
            _logger.LogDebug(
                LogMessages.DocumentRemovalCancelled);

            return;
        }

        _logger.LogInformation(
            LogMessages.DocumentRemovalStarted);

        if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
        {
            return;
        }

        _view.SetRemoveEnabled(false);
        _view.SetOpenEnabled(false);
        _view.SetImportEnabled(false);
        _view.SetReprocessEnabled(false);
        _view.SetStatus(UiMessages.RemovingDocumentStatus);

        try
        {
            var result =
                await _removeDocumentHandler.HandleAsync(
                    new RemoveDocumentCommand(documentId));

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            if (result.Status ==
                RemoveDocumentResultStatus.Success)
            {
                await RefreshDocumentsAsync(operationRevision);

                if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
                {
                    return;
                }

                await RefreshWorkspacesAsync(operationRevision);

                if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
                {
                    return;
                }

                _view.SetStatus(result.Message);

                if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
                {
                    return;
                }

                _logger.LogInformation(
                    LogMessages.DocumentRemovalCompleted);

                _view.ShowInformation(
                    result.Message,
                    UiMessages.DocumentRemovedTitle,
                    operationRevision);

                return;
            }

            _logger.LogWarning(
                LogMessages.DocumentRemovalRejected);

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            _view.SetStatus(result.Message);

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            _view.ShowWarning(
                result.Message,
                UiMessages.RemoveFailedTitle,
                operationRevision);
        }
        catch (Exception ex)
        {
            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentRemovalUnexpectedFailure,
                LogMessages.DocumentRemovalFailed,
                ex);

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            _view.SetStatus(
                UiMessages.UnableToRemoveDocumentStatus);

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            _view.ShowError(
                UiMessages.UnableToRemoveDocument,
                UiMessages.DeskVaultTitle,
                operationRevision);
        }
        finally
        {
            // Do not restore enabled controls after the session has been revoked.
            if (IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                _view.SetImportEnabled(true);

                if (IsAuthorizedSessionRevisionCurrent(operationRevision))
                {
                    bool hasSelection =
                        _view.SelectedDocumentId.HasValue;

                    _view.SetOpenEnabled(hasSelection);

                    if (IsAuthorizedSessionRevisionCurrent(operationRevision))
                    {
                        _view.SetRemoveEnabled(hasSelection);

                        if (IsAuthorizedSessionRevisionCurrent(operationRevision))
                        {
                            UpdateReprocessEnabled();
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Reprocesses the selected document when its file type has a registered text extractor.
    /// </summary>
    /// <param name="sender">The object that raised the reprocess request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Updates the document list after processing and restores action controls only while
    /// the security-session revision that initiated the operation remains current.
    /// </remarks>
    private void OnReprocessRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnReprocessRequested),
            () => OnReprocessRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnReprocessRequested event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnReprocessRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        ApplicationSecuritySessionSnapshot operationSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        long operationRevision =
            operationSnapshot.Revision;

        if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
        {
            return;
        }

        if (_view.SelectedDocumentId is not Guid documentId)
        {
            _logger.LogDebug(
                LogMessages.DocumentReprocessSkippedWithoutSelection);

            return;
        }

        string? fileName =
            _view.SelectedDocumentFileName;

        if (string.IsNullOrWhiteSpace(fileName))
        {
            _logger.LogDebug(
                LogMessages.DocumentReprocessSkippedWithoutFileName);

            if (IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                _view.SetReprocessEnabled(false);
            }

            return;
        }

        if (!_documentTextExtractorResolver.CanResolve(fileName))
        {
            _logger.LogDebug(
                LogMessages.DocumentReprocessSkippedWithoutTextExtractor,
                Path.GetExtension(fileName));

            if (IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                _view.SetReprocessEnabled(false);
            }

            return;
        }

        if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
        {
            return;
        }

        _logger.LogInformation(
            LogMessages.DocumentReprocessStarted);

        _view.SetReprocessEnabled(false);

        if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
        {
            return;
        }

        _view.SetOpenEnabled(false);

        if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
        {
            return;
        }

        _view.SetRemoveEnabled(false);

        if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
        {
            return;
        }

        _view.SetImportEnabled(false);

        if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
        {
            return;
        }

        _view.SetStatus(
            UiMessages.ReprocessingDocumentStatus);

        try
        {
            DocumentProcessingOutcome processingOutcome;
            Exception? processingException = null;

            try
            {
                processingOutcome =
                    await _documentProcessingService.ProcessWithOutcomeAsync(
                        documentId);
            }
            catch (Exception ex)
            {
                processingException = ex;
                processingOutcome =
                    DocumentProcessingOutcomeMapper.FromException(ex);
            }

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            if (processingOutcome.Status ==
                    DocumentProcessingOutcomeStatus.Failed &&
                processingException is not null)
            {
                _logger.LogSafeFailure(
                    LogLevel.Error,
                    DiagnosticOperationCodes.DocumentReprocessFailure,
                    LogMessages.DocumentReprocessFailed,
                    processingException);
            }
            else if (processingOutcome.Status ==
                DocumentProcessingOutcomeStatus.NotFound)
            {
                _logger.LogWarning(
                    ApplicationLogMessages.DocumentProcessingNotFound);
            }
            else if (processingOutcome.Status ==
                DocumentProcessingOutcomeStatus.Failed)
            {
                _logger.LogWarning(
                    ApplicationLogMessages.DocumentProcessingFailed);
            }

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            // Refresh persisted processing and knowledge availability even
            // when the attempt failed, was cancelled, or was superseded.
            await RefreshDocumentsAsync(operationRevision);

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            if (processingOutcome.Status ==
                DocumentProcessingOutcomeStatus.Succeeded)
            {
                _logger.LogInformation(
                    LogMessages.DocumentReprocessCompleted);
            }

            PresentDocumentProcessingOutcome(
                processingOutcome,
                UiMessages.DocumentReprocessedStatus,
                UiMessages.ReprocessDocumentTitle,
                operationRevision);
        }
        catch (Exception ex)
        {
            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentReprocessFailure,
                LogMessages.DocumentReprocessFailed,
                ex);

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            _view.SetStatus(
                UiMessages.UnableToReprocessDocumentStatus);

            if (!IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                return;
            }

            _view.ShowError(
                UiMessages.UnableToReprocessDocument,
                UiMessages.ReprocessDocumentTitle,
                operationRevision);
        }
        finally
        {
            // Do not re-enable protected controls for a stale operation.
            if (IsAuthorizedSessionRevisionCurrent(operationRevision))
            {
                _view.SetImportEnabled(true);

                if (IsAuthorizedSessionRevisionCurrent(operationRevision))
                {
                    bool hasSelection =
                        _view.SelectedDocumentId.HasValue;

                    _view.SetOpenEnabled(hasSelection);

                    if (IsAuthorizedSessionRevisionCurrent(operationRevision))
                    {
                        _view.SetRemoveEnabled(hasSelection);

                        if (IsAuthorizedSessionRevisionCurrent(operationRevision))
                        {
                            string? selectedFileName =
                                _view.SelectedDocumentFileName;

                            bool canReprocess =
                                hasSelection &&
                                !string.IsNullOrWhiteSpace(selectedFileName) &&
                                _documentTextExtractorResolver.CanResolve(
                                    selectedFileName);

                            if (IsAuthorizedSessionRevisionCurrent(operationRevision))
                            {
                                _view.SetReprocessEnabled(canReprocess);
                            }
                        }
                    }
                }
            }
        }
    }

    /// <summary>
    /// Presents a safe processing outcome while the initiating security-session revision remains authorized.
    /// </summary>
    /// <param name="outcome">The Application processing outcome and its controlled diagnostic.</param>
    /// <param name="successMessage">The success message displayed when processing succeeds.</param>
    /// <param name="successTitle">The title displayed when processing succeeds.</param>
    /// <param name="expectedSessionRevision">The authenticated session revision that owns the result.</param>
    private void PresentDocumentProcessingOutcome(
        DocumentProcessingOutcome outcome,
        string successMessage,
        string successTitle,
        long expectedSessionRevision)
    {
        if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
        {
            return;
        }

        if (outcome.Status ==
            DocumentProcessingOutcomeStatus.Succeeded)
        {
            _view.SetStatus(successMessage);

            if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
            {
                return;
            }

            _view.ShowInformation(
                successMessage,
                successTitle,
                expectedSessionRevision);

            return;
        }

        DocumentProcessingDiagnostic diagnostic =
            outcome.Diagnostic ??
            throw new InvalidOperationException(
                "A non-success processing outcome must contain a diagnostic.");

        string message =
            $"{diagnostic.Description}{Environment.NewLine}{Environment.NewLine}" +
            diagnostic.NextAction;

        _view.SetStatus(
            diagnostic.Description);

        if (!IsAuthorizedSessionRevisionCurrent(expectedSessionRevision))
        {
            return;
        }

        switch (outcome.Status)
        {
            case DocumentProcessingOutcomeStatus.Failed:
                _view.ShowError(
                    message,
                    UiMessages.DocumentProcessingTitle,
                    expectedSessionRevision);

                break;

            case DocumentProcessingOutcomeStatus.NotFound:
            case DocumentProcessingOutcomeStatus.Cancelled:
            case DocumentProcessingOutcomeStatus.Superseded:
                _view.ShowWarning(
                    message,
                    UiMessages.DocumentProcessingTitle,
                    expectedSessionRevision);

                break;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(outcome),
                    outcome.Status,
                    "The document-processing outcome is not supported.");
        }
    }

    /// <summary>
    /// Executes a new document search or restores the unfiltered document list when the search text is empty.
    /// </summary>
    /// <param name="sender">The object that raised the search request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// A new operation supersedes the previous search. Results are applied only when both
    /// the search-operation version and owning security-session revision remain current.
    /// </remarks>
    private void OnSearchRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnSearchRequested),
            () => OnSearchRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnSearchRequested event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnSearchRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        long searchSessionRevision =
            _applicationSecuritySession.CurrentSnapshot.Revision;

        if (!IsAuthorizedSessionRevisionCurrent(searchSessionRevision))
        {
            return;
        }

        var operation =
            BeginSearchOperation();

        CancellationTokenSource cancellationTokenSource =
            operation.CancellationTokenSource;

        CancellationToken cancellationToken =
            cancellationTokenSource.Token;

        long operationVersion =
            operation.Version;

        try
        {
            string searchText =
                _view.SearchText?.Trim() ?? string.Empty;

            if (string.IsNullOrWhiteSpace(searchText))
            {
                _currentSearchText = null;
                _currentSearchContinuation = null;

                _logger.LogDebug(
                    LogMessages.DocumentSearchCleared);

                if (!IsCurrentSearchOperation(
                        operationVersion,
                        searchSessionRevision))
                {
                    return;
                }

                await RefreshDocumentsAsync(
                    searchSessionRevision);

                return;
            }

            _currentSearchText = searchText;
            _currentSearchContinuation = null;

            _logger.LogInformation(
                LogMessages.DocumentSearchStarted);

            string? searchFileType =
                _view.SearchFileType;

            IReadOnlyList<string>? fileTypes =
                string.IsNullOrWhiteSpace(searchFileType)
                    ? null
                    : [searchFileType];

            var page =
                await _searchDocumentsHandler.HandleAsync(
                    new SearchDocumentsQuery(
                        searchText,
                        FileTypes: fileTypes,
                        Continuation: null,
                        Limit: _searchPageSize),
                    cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            var searchResults =
                MapSearchResults(page.Results);

            if (searchResults.Count == 0)
            {
                if (!IsCurrentSearchOperation(
                        operationVersion,
                        searchSessionRevision))
                {
                    return;
                }

                _logger.LogInformation(
                    LogMessages.DocumentSearchCompletedWithoutResults);

                _view.ShowEmptyState();

                if (!IsCurrentSearchOperation(
                        operationVersion,
                        searchSessionRevision))
                {
                    return;
                }

                _view.SetOpenEnabled(false);
                _view.SetRemoveEnabled(false);
                _view.SetReprocessEnabled(false);
                _view.SetLoadMoreEnabled(false);

                return;
            }

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _currentSearchContinuation =
                page.Continuation;

            _logger.LogInformation(
                LogMessages.DocumentSearchCompletedWithResults,
                searchResults.Count);

            _view.ShowSearchResults(
                searchResults);

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _view.SetLoadMoreEnabled(
                page.HasMore);

            bool hasSelection =
                _view.SelectedDocumentId.HasValue;

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _view.SetOpenEnabled(hasSelection);

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _view.SetRemoveEnabled(hasSelection);

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            UpdateReprocessEnabled();
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(
                LogMessages.DocumentSearchSuperseded);
        }
        catch (Exception ex)
        {
            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentSearchFailure,
                LogMessages.DocumentSearchFailed,
                ex);

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _view.SetStatus(
                UiMessages.SearchFailedStatus);

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _view.ShowError(
                UiMessages.SearchFailedMessage,
                UiMessages.DeskVaultTitle,
                searchSessionRevision);
        }
        finally
        {
            CompleteSearchOperation(
                cancellationTokenSource);
        }
    }

    /// <summary>
    /// Loads and appends the next page for the current document search.
    /// </summary>
    /// <param name="sender">The object that raised the load-more request.</param>
    /// <param name="e">The event data.</param>
    /// <remarks>
    /// Uses the stored search text and continuation token. The page is appended only when
    /// the search operation and its owning security session remain current.
    /// </remarks>
    private void OnLoadMoreSearchResultsRequested(
        object? sender,
        EventArgs e)
    {
        StartTrackedOperation(
            nameof(OnLoadMoreSearchResultsRequested),
            () => OnLoadMoreSearchResultsRequestedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnLoadMoreSearchResultsRequested event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnLoadMoreSearchResultsRequestedCoreAsync(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        long searchSessionRevision =
            _applicationSecuritySession.CurrentSnapshot.Revision;

        if (!IsAuthorizedSessionRevisionCurrent(searchSessionRevision))
        {
            return;
        }

        if (string.IsNullOrWhiteSpace(_currentSearchText) ||
            _currentSearchContinuation is null)
        {
            if (IsAuthorizedSessionRevisionCurrent(searchSessionRevision))
            {
                _view.SetLoadMoreEnabled(false);
            }

            return;
        }

        var operation =
            BeginSearchOperation();

        CancellationTokenSource cancellationTokenSource =
            operation.CancellationTokenSource;

        CancellationToken cancellationToken =
            cancellationTokenSource.Token;

        long operationVersion =
            operation.Version;

        try
        {
            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _logger.LogInformation(
                LogMessages.DocumentSearchStarted);

            _view.SetLoadMoreEnabled(false);

            string? searchFileType =
                _view.SearchFileType;

            IReadOnlyList<string>? fileTypes =
                string.IsNullOrWhiteSpace(searchFileType)
                    ? null
                    : [searchFileType];

            SearchDocumentsContinuation continuation =
                _currentSearchContinuation;

            string searchText =
                _currentSearchText;

            var page =
                await _searchDocumentsHandler.HandleAsync(
                    new SearchDocumentsQuery(
                        searchText,
                        FileTypes: fileTypes,
                        Continuation: continuation,
                        Limit: _searchPageSize),
                    cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            var searchResults =
                MapSearchResults(page.Results);

            if (searchResults.Count == 0)
            {
                if (!IsCurrentSearchOperation(
                        operationVersion,
                        searchSessionRevision))
                {
                    return;
                }

                _currentSearchContinuation = null;

                _view.SetLoadMoreEnabled(false);

                return;
            }

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _view.AppendSearchResults(
                searchResults);

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _currentSearchContinuation =
                page.Continuation;

            _view.SetLoadMoreEnabled(
                page.HasMore);

            _logger.LogInformation(
                LogMessages.DocumentSearchCompletedWithResults,
                searchResults.Count);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            _logger.LogDebug(
                LogMessages.DocumentSearchSuperseded);

            if (IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                _view.SetLoadMoreEnabled(
                    _currentSearchContinuation is not null);
            }
        }
        catch (Exception ex)
        {
            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentSearchLoadMoreFailure,
                LogMessages.DocumentSearchFailed,
                ex);

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _view.SetLoadMoreEnabled(true);

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _view.SetStatus(
                UiMessages.SearchFailedStatus);

            if (!IsCurrentSearchOperation(
                    operationVersion,
                    searchSessionRevision))
            {
                return;
            }

            _view.ShowError(
                UiMessages.SearchFailedMessage,
                UiMessages.DeskVaultTitle,
                searchSessionRevision);
        }
        finally
        {
            CompleteSearchOperation(
                cancellationTokenSource);
        }
    }

    /// <summary>
    /// Supersedes the registered search and creates a new versioned cancellation source.
    /// </summary>
    /// <returns>The cancellation source and operation version assigned to the new search.</returns>
    /// <remarks>
    /// The operation version fences late completions independently of cancellation delivery.
    /// </remarks>
    private (
        CancellationTokenSource CancellationTokenSource,
        long Version) BeginSearchOperation()
    {
        CancelSearchOperation(
            Volatile.Read(ref _searchCancellationTokenSource));

        CancellationTokenSource current = new();

        Volatile.Write(
            ref _searchCancellationTokenSource,
            current);

        long version =
            Interlocked.Increment(
                ref _searchOperationVersion);

        return (
            current,
            version);
    }

    /// <summary>
    /// Determines whether a search operation is the latest operation in the currently authorized session.
    /// </summary>
    /// <param name="operationVersion">The version captured when the search began.</param>
    /// <returns><see langword="true"/> when the operation remains current; otherwise, <see langword="false"/>.</returns>
    /// <remarks>
    /// Checks the operation version, disposal state and authoritative security-session state.
    /// </remarks>
    private bool IsCurrentSearchOperation(
        long operationVersion)
    {
        if (_disposed ||
            operationVersion !=
                Volatile.Read(ref _searchOperationVersion))
        {
            return false;
        }

        ApplicationSecuritySessionSnapshot currentSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        long latestObservedRevocationRevision =
            Volatile.Read(ref _latestObservedRevocationRevision);

        long lastAppliedSecuritySessionRevision =
            Volatile.Read(ref _lastAppliedSecuritySessionRevision);

        return currentSnapshot.IsProtectedAccessAvailable &&
               currentSnapshot.Revision ==
                   lastAppliedSecuritySessionRevision &&
               latestObservedRevocationRevision <=
                   lastAppliedSecuritySessionRevision;
    }

    /// <summary>
    /// Determines whether a search operation and its owning security-session revision remain current.
    /// </summary>
    /// <param name="operationVersion">The version captured when the search began.</param>
    /// <param name="expectedSessionRevision">The security-session revision captured for the search.</param>
    /// <returns><see langword="true"/> when both revisions remain current; otherwise, <see langword="false"/>.</returns>
    private bool IsCurrentSearchOperation(
        long operationVersion,
        long expectedSessionRevision)
    {
        return IsCurrentSearchOperation(operationVersion) &&
               IsAuthorizedSessionRevisionCurrent(expectedSessionRevision);
    }

    /// <summary>
    /// Unregisters the completed search cancellation source when it is still current and disposes it.
    /// </summary>
    /// <param name="cancellationTokenSource">The cancellation source owned by the completed search.</param>
    /// <remarks>
    /// A superseded operation must not clear the cancellation source registered by a newer search.
    /// </remarks>
    private void CompleteSearchOperation(
        CancellationTokenSource cancellationTokenSource)
    {
        if (ReferenceEquals(
                Volatile.Read(ref _searchCancellationTokenSource),
                cancellationTokenSource))
        {
            Volatile.Write(
                ref _searchCancellationTokenSource,
                null);
        }

        cancellationTokenSource.Dispose();
    }

    /// <summary>
    /// Converts application search results into the list items displayed by the main window.
    /// </summary>
    /// <param name="results">The application search results to map.</param>
    /// <returns>The display items containing document identity, names and match context.</returns>
    /// <remarks>
    /// Uses the first non-empty match context for each document and an empty string when none is available.
    /// </remarks>
    private static List<SearchResultListItem> MapSearchResults(
        IReadOnlyList<SearchDocumentsResult> results)
    {
        return [.. results
            .Select(result => new SearchResultListItem(
                result.DocumentId,
                result.DisplayName,
                result.FileName,
                result.Matches
                    .Select(match => match.Context)
                    .FirstOrDefault(
                        context => !string.IsNullOrWhiteSpace(context))
                    ?? string.Empty,
                result.MatchCount))];
    }

    /// <summary>
    /// Retrieves and presents the current document list for an authorized security session.
    /// </summary>
    /// <param name="expectedSecuritySessionRevision">The owning session revision, or <see langword="null"/> to capture the current revision.</param>
    /// <returns>The number of documents retrieved, or zero when access is not authorized for the refresh.</returns>
    /// <remarks>
    /// Revalidates the session after retrieval and before publishing document metadata or changing view state.
    /// </remarks>
    private async Task<int> RefreshDocumentsAsync(
        long? expectedSecuritySessionRevision = null)
    {
        long sessionRevision;

        if (expectedSecuritySessionRevision is long expectedRevision)
        {
            sessionRevision = expectedRevision;

            if (!IsAuthorizedSessionRevisionCurrent(sessionRevision))
            {
                return 0;
            }
        }
        else
        {
            if (!EnsureProtectedAccessAvailable())
            {
                return 0;
            }

            sessionRevision =
                _applicationSecuritySession.CurrentSnapshot.Revision;

            if (!IsAuthorizedSessionRevisionCurrent(sessionRevision))
            {
                return 0;
            }
        }

        _logger.LogDebug(
            LogMessages.DocumentListRefreshStarted);

        IReadOnlyList<ListDocumentResult> documents =
            await _listDocumentsHandler.HandleAsync(
                new ListDocumentsQuery());

        // Reject results belonging to an earlier or revoked session.
        if (!IsAuthorizedSessionRevisionCurrent(sessionRevision))
        {
            return 0;
        }

        if (documents.Count == 0)
        {
            _logger.LogDebug(
                LogMessages.DocumentListRefreshCompletedWithoutDocuments);

            if (!IsAuthorizedSessionRevisionCurrent(sessionRevision))
            {
                return 0;
            }

            _view.ShowEmptyState();
            _view.SetDocumentsCount(0);
            _view.SetOpenEnabled(false);
            _view.SetRemoveEnabled(false);
            _view.SetReprocessEnabled(false);

            return 0;
        }

        var items = documents
            .Select(document => new DocumentListItem(
                document.Id,
                document.FileName,
                Path.GetExtension(document.FileName)
                    .TrimStart('.')
                    .ToUpperInvariant(),
                new DateTimeOffset(
                    DateTime.SpecifyKind(
                        document.ImportedAt,
                        DateTimeKind.Utc)),
                DocumentProcessingPresentationMapper.MapProcessingState(
                    document.ProcessingState))
            {
                KeywordSearchAvailability =
                    DocumentProcessingPresentationMapper.MapKeywordSearchAvailability(
                        document.KeywordSearchAvailability.State)
            })
            .ToList();

        // Validate again immediately before exposing the retrieved metadata.
        if (!IsAuthorizedSessionRevisionCurrent(sessionRevision))
        {
            return 0;
        }

        _view.ShowDocuments(items);
        _view.SetDocumentsCount(documents.Count);

        bool hasSelection =
            _view.SelectedDocumentId.HasValue;

        _view.SetOpenEnabled(hasSelection);
        _view.SetRemoveEnabled(hasSelection);

        UpdateReprocessEnabled();

        if (!IsAuthorizedSessionRevisionCurrent(sessionRevision))
        {
            return 0;
        }

        _logger.LogDebug(
            LogMessages.DocumentListRefreshCompleted,
            documents.Count);

        return documents.Count;
    }

    /// <summary>
    /// Retrieves and presents the current workspace list and its ordered document-name summaries.
    /// </summary>
    /// <param name="expectedSecuritySessionRevision">The owning session revision, or <see langword="null"/> to capture the current revision.</param>
    /// <returns>A task representing the workspace-list refresh.</returns>
    /// <remarks>
    /// Retrieves document names for workspace membership display and revalidates the session
    /// before publishing either the workspace or document metadata.
    /// </remarks>
    private async Task RefreshWorkspacesAsync(
        long? expectedSecuritySessionRevision = null)
    {
        long sessionRevision;

        if (expectedSecuritySessionRevision is long expectedRevision)
        {
            sessionRevision = expectedRevision;

            if (!IsAuthorizedSessionRevisionCurrent(sessionRevision))
            {
                return;
            }
        }
        else
        {
            if (!EnsureProtectedAccessAvailable())
            {
                return;
            }

            sessionRevision =
                _applicationSecuritySession.CurrentSnapshot.Revision;

            if (!IsAuthorizedSessionRevisionCurrent(sessionRevision))
            {
                return;
            }
        }

        _logger.LogDebug(
            LogMessages.WorkspaceListRefreshStarted);

        var result =
            await _getWorkspacesHandler.HandleAsync(
                new GetWorkspacesQuery());

        // Do not expose stale workspace results or failure messages.
        if (!IsAuthorizedSessionRevisionCurrent(sessionRevision))
        {
            return;
        }

        if (result.Status != GetWorkspacesResultStatus.Success)
        {
            _logger.LogWarning(
                LogMessages.WorkspaceListRefreshFailed,
                result.Description);

            if (!IsAuthorizedSessionRevisionCurrent(sessionRevision))
            {
                return;
            }

            _view.ShowWarning(
                result.Description,
                UiMessages.Workspaces,
                sessionRevision);

            return;
        }

        IReadOnlyList<ListDocumentResult> documents =
            await _listDocumentsHandler.HandleAsync(
                new ListDocumentsQuery());

        // Document names are also protected metadata.
        if (!IsAuthorizedSessionRevisionCurrent(sessionRevision))
        {
            return;
        }

        var documentNames =
            documents.ToDictionary(
                document => document.Id,
                document => document.FileName);

        var items = result.Workspaces
            .Select(workspace => new WorkspaceListItem(
                workspace.Id,
                workspace.Name ?? string.Empty,
                workspace.Description ?? string.Empty,
                string.Join(
                    ", ",
                    workspace.Memberships
                        .OrderBy(
                            membership => membership.Order)
                        .Select(
                            membership => documentNames.TryGetValue(
                                membership.DocumentId,
                                out string? fileName)
                                    ? fileName
                                    : string.Empty)
                        .Where(
                            fileName => !string.IsNullOrWhiteSpace(fileName))),
                workspace.LastUpdated))
            .ToList();

        // Final revision check before presenting workspace metadata.
        if (!IsAuthorizedSessionRevisionCurrent(sessionRevision))
        {
            return;
        }

        _view.ShowWorkspaces(items);
        _view.SetWorkspacesCount(items.Count);

        _logger.LogDebug(
            LogMessages.WorkspaceListRefreshCompleted,
            items.Count);
    }

    /// <summary>
    /// Updates document actions when the selected document changes.
    /// </summary>
    /// <param name="sender">The object that raised the selection event.</param>
    /// <param name="e">The event data.</param>
    private void OnDocumentSelectionChanged(
        object? sender,
        EventArgs e)
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        bool hasSelection =
            _view.SelectedDocumentId.HasValue;

        _view.SetOpenEnabled(hasSelection);
        _view.SetRemoveEnabled(hasSelection);

        UpdateReprocessEnabled();
    }

    /// <summary>
    /// Enables document reprocessing only when the selected file has a registered text extractor.
    /// </summary>
    private void UpdateReprocessEnabled()
    {
        if (!EnsureProtectedAccessAvailable())
        {
            return;
        }

        if (_view.SelectedDocumentId is not Guid)
        {
            _view.SetReprocessEnabled(false);

            return;
        }

        string? fileName =
            _view.SelectedDocumentFileName;

        bool canReprocess =
            !string.IsNullOrWhiteSpace(fileName) &&
            _documentTextExtractorResolver.CanResolve(fileName);

        _view.SetReprocessEnabled(
            canReprocess);
    }

    /// <summary>
    /// Refreshes the main document list after a workspace presentation reports document removal.
    /// </summary>
    /// <param name="sender">The workspace presentation that raised the removal notification.</param>
    /// <param name="e">The document-removal event details.</param>
    /// <remarks>
    /// Uses the originating presentation's security-session revision so a notification
    /// from an earlier session cannot initiate a refresh in a newer session.
    /// </remarks>
    private void OnDocumentRemoved(
        object? sender,
        DocumentRemovedEventArgs e)
    {
        StartTrackedOperation(
            nameof(OnDocumentRemoved),
            () => OnDocumentRemovedCoreAsync(sender, e));
    }

    /// <summary>
    /// Executes the tracked asynchronous workflow for the OnDocumentRemoved event.
    /// </summary>
    /// <param name="sender">The object that raised the event.</param>
    /// <param name="e">The event data associated with the request.</param>
    /// <returns>A task representing the asynchronous event workflow.</returns>
    private async Task OnDocumentRemovedCoreAsync(
        object? sender,
        DocumentRemovedEventArgs e)
    {
        // A document-removal notification belongs to the workspace
        // presentation that raised it. Never let a callback from an
        // earlier session revision initiate work in a newer session.
        if (sender is not WorkspacePresentation presentation)
        {
            return;
        }

        long expectedSessionRevision =
            presentation.SecuritySessionRevision;

        if (!IsAuthorizedSessionRevisionCurrent(
                expectedSessionRevision))
        {
            return;
        }

        if (!EnsureProtectedAccessAvailable() ||
            !IsAuthorizedSessionRevisionCurrent(
                expectedSessionRevision))
        {
            return;
        }

        _logger.LogDebug(
            LogMessages.DocumentWorkspaceRemovalNotificationReceived);

        await RefreshDocumentsAsync(
            expectedSessionRevision);
    }
}
