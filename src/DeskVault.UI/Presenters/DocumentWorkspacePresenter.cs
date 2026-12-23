using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Queries.GetDocument;
using DeskVault.Application.Documents.Queries.OpenDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Domain.Documents;
using DeskVault.Shared.Extensions;
using DeskVault.UI.Rendering;
using DeskVault.UI.Resources;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging;
using DiagnosticOperationCodes = DeskVault.Shared.Resources.DiagnosticOperationCodes;
using DeskVault.UI.Mappers;

namespace DeskVault.UI.Presenters;

/// <summary>
/// Coordinates document presentation and stream ownership while enforcing security-session
/// authorization and restore quiescence.
/// </summary>
/// <remarks>
/// The presenter owns the current and pending document streams. Renderer and external-application
/// borrows are tracked so protected streams are not disposed while they are still in use. A presenter
/// remains bound to the security-session revision under which it was created.
/// </remarks>
public sealed class DocumentWorkspacePresenter :
    IDocumentWorkspace,
    IDisposable
{
    private readonly IDocumentView _view;
    private readonly IDocumentViewer _documentViewer;
    private readonly GetDocumentHandler _getDocumentHandler;
    private readonly OpenDocumentHandler _openDocumentHandler;
    private readonly RemoveDocumentHandler _removeDocumentHandler;
    private readonly ILogger<DocumentWorkspacePresenter> _logger;
    private GetDocumentResult? _currentDocument;
    private Stream? _currentDocumentStream;
    private Stream? _pendingDocumentStream;
    private long _pendingDocumentStreamOperationVersion;
    private readonly Dictionary<Stream, ExternalDocumentOpenOperation> _externalDocumentOpenOperations =
        new(ReferenceEqualityComparer.Instance);
    private readonly Dictionary<Stream, DocumentStreamBorrowState> _documentStreamBorrowStates =
        new(ReferenceEqualityComparer.Instance);
    private string? _currentFileName;
    private bool _disposed;
    /// <summary>
    /// Indicates that restore quiescence has stopped admission of new document operations.
    /// </summary>
    private bool _quiescing;
    /// <summary>
    /// Tracks asynchronous document operations that must finish before quiescence is complete.
    /// </summary>
    private readonly HashSet<TaskCompletionSource> _activePresenterOperations = [];
    private readonly Lock _openOperationSyncRoot = new();
    private CancellationTokenSource? _openOperationCancellationTokenSource;
    private long _openOperationVersion;
    private readonly IApplicationSecuritySession _applicationSecuritySession;
    private long _latestObservedSecuritySessionRevision;
    private long _activeOpenOperationSecuritySessionRevision;
    private long _currentDocumentSecuritySessionRevision;
    private int _sessionRevocationCleanupQueued;
    private readonly long _securitySessionRevision;

    /// <summary>
    /// Gets the current document identity only while the owning security session remains authorized.
    /// </summary>
    /// <value>
    /// The current document identity, or null when no authorized document is presented.
    /// </value>
    public Guid? CurrentDocumentId =>
        HasAuthorizedCurrentDocument()
            ? _currentDocument?.Id
            : null;

    /// <summary>
    /// Gets the current document display name only while the owning security session remains authorized.
    /// </summary>
    /// <value>
    /// The authorized document display name, or null when no document is presented.
    /// </value>
    public string? CurrentDocumentDisplayName =>
        HasAuthorizedCurrentDocument()
            ? _currentDocument?.DisplayName
            : null;

    /// <summary>
    /// Gets the current document file name only while the owning security session remains authorized.
    /// </summary>
    /// <value>
    /// The authorized document file name, or null when no document is presented.
    /// </value>
    public string? CurrentDocumentFileName =>
        HasAuthorizedCurrentDocument()
            ? _currentDocument?.FileName
            : null;

    /// <summary>
    /// Occurs after the current document has been removed and its presentation state has been cleared.
    /// </summary>
    public event EventHandler DocumentRemoved = null!;

    /// <summary>
    /// Initializes a document presenter with its view, application handlers, logging dependency, and owning
    /// security session.
    /// </summary>
    /// <param name="view">
    /// The document view receiving protected presentation updates.
    /// </param>
    /// <param name="documentViewer">
    /// The renderer that displays document content.
    /// </param>
    /// <param name="getDocumentHandler">
    /// Retrieves document metadata for presentation.
    /// </param>
    /// <param name="openDocumentHandler">
    /// Opens the document content stream.
    /// </param>
    /// <param name="removeDocumentHandler">
    /// Removes the document and its related artifacts.
    /// </param>
    /// <param name="logger">
    /// Records safe presenter diagnostics.
    /// </param>
    /// <param name="applicationSecuritySession">
    /// Provides the authoritative security-session state.
    /// </param>
    /// <param name="securitySessionRevision">
    /// The session revision that permanently owns this presenter, or null to capture the current revision.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a required dependency is null.
    /// </exception>
    public DocumentWorkspacePresenter(
        IDocumentView view,
        IDocumentViewer documentViewer,
        GetDocumentHandler getDocumentHandler,
        OpenDocumentHandler openDocumentHandler,
        RemoveDocumentHandler removeDocumentHandler,
        ILogger<DocumentWorkspacePresenter> logger,
        IApplicationSecuritySession applicationSecuritySession,
        long? securitySessionRevision = null)
    {
        ArgumentNullException.ThrowIfNull(view);
        ArgumentNullException.ThrowIfNull(documentViewer);
        ArgumentNullException.ThrowIfNull(getDocumentHandler);
        ArgumentNullException.ThrowIfNull(openDocumentHandler);
        ArgumentNullException.ThrowIfNull(removeDocumentHandler);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(applicationSecuritySession);

        _view = view;
        _documentViewer = documentViewer;
        _getDocumentHandler = getDocumentHandler;
        _openDocumentHandler = openDocumentHandler;
        _removeDocumentHandler = removeDocumentHandler;
        _logger = logger;
        _applicationSecuritySession = applicationSecuritySession;
        _securitySessionRevision =
            securitySessionRevision ??
            applicationSecuritySession.CurrentSnapshot.Revision;

        ApplicationSecuritySessionSnapshot initialSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        _latestObservedSecuritySessionRevision =
            initialSnapshot.Revision;

        _applicationSecuritySession.StateChanged +=
            OnApplicationSecuritySessionStateChanged;

        _view.OpenExternallyRequested +=
            OnOpenExternallyRequested;

        _view.DocumentInformationRequested +=
            OnDocumentInformationRequested;

        _view.RemoveDocumentRequested +=
            OnRemoveDocumentRequested;

    }

    /// <summary>
    /// Opens the requested document through the Application handler and presents its returned stream.
    /// </summary>
    /// <param name="documentId">
    /// The identity of the document to open.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the open operation.
    /// </param>
    /// <returns>
    /// A task that completes when the document has been presented or the operation has been abandoned.
    /// </returns>
    public async Task OpenAsync(
        Guid documentId,
        CancellationToken cancellationToken = default)
    {
        OpenOperation operation =
            BeginOpenOperation(cancellationToken);

        Stream? documentStream = null;

        try
        {
            OpenDocumentResult result =
                await _openDocumentHandler.HandleAsync(
                    new OpenDocumentQuery(documentId),
                    operation.Token);

            documentStream = result.Content;

            EnsureOpenOperationCurrent(operation);

            Stream streamForPresentation =
                documentStream;

            documentStream = null;

            await OpenDocumentCoreAsync(
                documentId,
                streamForPresentation,
                result.FileName,
                operation);
        }
        finally
        {
            // Attempt stream cleanup without preventing operation completion.
            try
            {
                DisposePendingDocumentStream(documentStream);
            }
            finally
            {
                CompleteOpenOperation(operation);
            }
        }
    }

    /// <summary>
    /// Presents a caller-supplied document stream under a new session-owned open operation.
    /// </summary>
    /// <param name="documentId">
    /// The identity of the document represented by the stream.
    /// </param>
    /// <param name="documentStream">
    /// The readable document stream transferred to presenter ownership.
    /// </param>
    /// <param name="fileName">
    /// The document file name displayed by the view.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the open operation.
    /// </param>
    /// <returns>
    /// A task that completes when the stream has been presented or safely released.
    /// </returns>
    public async Task OpenAsync(
        Guid documentId,
        Stream documentStream,
        string fileName,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(documentStream);

        OpenOperation? operation = null;

        try
        {
            operation =
                BeginOpenOperation(cancellationToken);

            await OpenDocumentCoreAsync(
                documentId,
                documentStream,
                fileName,
                operation);
        }
        finally
        {
            if (operation is null)
            {
                DisposePendingDocumentStream(documentStream);
            }
            else
            {
                CompleteOpenOperation(operation);
            }
        }
    }

    /// <summary>
    /// Registers, validates, and presents a document stream while retaining the current open-operation
    /// ownership boundary.
    /// </summary>
    private async Task OpenDocumentCoreAsync(
        Guid documentId,
        Stream documentStream,
        string fileName,
        OpenOperation operation)
    {
        bool streamRegistered = false;
        bool streamRetained = false;
        bool presentationStreamBorrowed = false;

        try
        {
            if (!TryRegisterPendingDocumentStream(
                    operation,
                    documentStream))
            {
                DisposePendingDocumentStream(documentStream);

                throw new OperationCanceledException(
                    operation.Token);
            }

            streamRegistered = true;

            GetDocumentResult document =
                await _getDocumentHandler.HandleAsync(
                    new GetDocumentQuery(documentId),
                    operation.Token);

            if (!TryPromotePendingDocumentStream(
                    operation,
                    document,
                    documentStream,
                    fileName,
                    out Stream? previousDocumentStream,
                    out CancellationTokenSource? previousExternalOpenCancellation))
            {
                throw new OperationCanceledException(
                    operation.Token);
            }

            presentationStreamBorrowed = true;
            streamRetained = true;

            try
            {
                CancelOpenOperation(
                    previousExternalOpenCancellation);
            }
            finally
            {
                DisposeCurrentDocumentStream(
                    previousDocumentStream);
            }

            _logger.LogInformation(
                LogMessages.DocumentWorkspaceOpenStarted);

            await _view.ShowDocumentAsync(
                documentStream,
                fileName,
                operation.Token);

            EnsureOpenOperationCurrent(operation);

            _logger.LogInformation(
                LogMessages.DocumentWorkspaceOpenCompleted);
        }
        catch (DocumentContentRendererNotFoundException)
        {
            if (!IsOpenOperationCurrent(operation))
            {
                ClearCurrentDocumentIfOwned(documentStream);

                throw new OperationCanceledException(
                    operation.Token);
            }

            _logger.LogInformation(
                LogMessages.DocumentWorkspacePreviewUnsupported);

            _view.ShowUnsupportedPreview(
                UiMessages.UnsupportedDocumentPreviewMessage);
        }
        catch (OperationCanceledException)
        {
            ClearCurrentDocumentIfOwned(documentStream);

            _logger.LogDebug(
                LogMessages.DocumentWorkspaceOpenCancelled);

            throw;
        }
        catch (Exception ex)
        {
            if (!IsOpenOperationCurrent(operation))
            {
                ClearCurrentDocumentIfOwned(documentStream);

                throw new OperationCanceledException(
                    "The document-open operation was invalidated before presentation.",
                    ex,
                    operation.Token);
            }

            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentWorkspaceOpenFailure,
                LogMessages.DocumentWorkspaceOpenFailed,
                ex);

            _view.ShowError(
                UiMessages.UnableToOpenDocument,
                UiMessages.DeskVaultTitle,
                _securitySessionRevision);
        }
        finally
        {
            if (presentationStreamBorrowed)
            {
                CompleteDocumentStreamBorrow(documentStream);
            }

            if (!streamRetained && streamRegistered)
            {
                DisposePendingDocumentStream(
                    TakePendingDocumentStream(operation));
            }
        }
    }

    /// <summary>
    /// Creates a versioned open-operation context and invalidates any superseded operation before new work
    /// is admitted.
    /// </summary>
    private OpenOperation BeginOpenOperation(
        CancellationToken cancellationToken)
    {
        CancellationTokenSource? previousCancellationTokenSource = null;
        OpenOperation? operation = null;
        Stream? pendingStreamToDispose = null;

        try
        {
            lock (_openOperationSyncRoot)
            {
                // Take ownership of the pending stream before validating
                // the next operation. Cleanup is guaranteed by the finally block.
                pendingStreamToDispose =
                    TakePendingDocumentStreamLocked();

                previousCancellationTokenSource =
                    _openOperationCancellationTokenSource;

                _openOperationCancellationTokenSource = null;
                _activeOpenOperationSecuritySessionRevision = 0;

                // Invalidate the previous operation even when this new
                // operation is rejected by the authorization check.
                long version =
                    ++_openOperationVersion;

                ThrowIfDisposed();

                if (_quiescing)
                {
                    throw new OperationCanceledException(
                        "Document operations are temporarily unavailable during vault quiescence.",
                        cancellationToken);
                }

                ApplicationSecuritySessionSnapshot securitySnapshot =
                    _applicationSecuritySession.CurrentSnapshot;

                ObserveSecuritySessionRevision(
                    securitySnapshot.Revision);

                long latestObservedRevision =
                    Volatile.Read(
                        ref _latestObservedSecuritySessionRevision);

                if (!securitySnapshot.IsProtectedAccessAvailable ||
                    securitySnapshot.Revision != _securitySessionRevision ||
                    securitySnapshot.Revision < latestObservedRevision)
                {
                    throw new OperationCanceledException(
                        "Protected document presentation is not authorized.",
                        cancellationToken);
                }

                var cancellationTokenSource =
                    CancellationTokenSource.CreateLinkedTokenSource(
                        cancellationToken);

                _openOperationCancellationTokenSource =
                    cancellationTokenSource;

                _activeOpenOperationSecuritySessionRevision =
                    securitySnapshot.Revision;

                operation =
                    new OpenOperation(
                        version,
                        securitySnapshot.Revision,
                        cancellationTokenSource);

                _activePresenterOperations.Add(
                    operation.CompletionSource);
            }
        }
        finally
        {
            // Cancellation callback failures must not prevent stream cleanup.
            try
            {
                CancelOpenOperation(
                    previousCancellationTokenSource);
            }
            finally
            {
                DisposePendingDocumentStream(
                    pendingStreamToDispose);
            }
        }

        return operation
            ?? throw new InvalidOperationException(
                "The authorized document-open operation was not created.");
    }

    /// <summary>
    /// Determines whether an open operation still owns the presenter operation generation and authorized
    /// session.
    /// </summary>
    private bool IsOpenOperationCurrent(
        OpenOperation operation)
    {
        lock (_openOperationSyncRoot)
        {
            if (_disposed ||
                operation.Version != _openOperationVersion ||
                !ReferenceEquals(
                    _openOperationCancellationTokenSource,
                    operation.CancellationTokenSource) ||
                operation.Token.IsCancellationRequested ||
                operation.SecuritySessionRevision != _securitySessionRevision)
            {
                return false;
            }

            ApplicationSecuritySessionSnapshot currentSnapshot =
                _applicationSecuritySession.CurrentSnapshot;

            ObserveSecuritySessionRevision(
                currentSnapshot.Revision);

            return currentSnapshot.IsProtectedAccessAvailable &&
                   currentSnapshot.Revision ==
                       operation.SecuritySessionRevision &&
                   Volatile.Read(
                       ref _latestObservedSecuritySessionRevision) <=
                       operation.SecuritySessionRevision;
        }
    }

    /// <summary>
    /// Registers an incoming stream as pending only while its open operation remains current and
    /// authorized.
    /// </summary>
    private bool TryRegisterPendingDocumentStream(
        OpenOperation operation,
        Stream documentStream)
    {
        lock (_openOperationSyncRoot)
        {
            if (_disposed ||
                operation.Version != _openOperationVersion ||
                !ReferenceEquals(
                    _openOperationCancellationTokenSource,
                    operation.CancellationTokenSource) ||
                operation.Token.IsCancellationRequested ||
                operation.SecuritySessionRevision != _securitySessionRevision)
            {
                return false;
            }

            ApplicationSecuritySessionSnapshot currentSnapshot =
                _applicationSecuritySession.CurrentSnapshot;

            ObserveSecuritySessionRevision(
                currentSnapshot.Revision);

            if (!currentSnapshot.IsProtectedAccessAvailable ||
                currentSnapshot.Revision !=
                    operation.SecuritySessionRevision ||
                Volatile.Read(
                    ref _latestObservedSecuritySessionRevision) >
                    operation.SecuritySessionRevision)
            {
                return false;
            }

            if (_pendingDocumentStream is not null)
            {
                return false;
            }

            _pendingDocumentStream = documentStream;
            _pendingDocumentStreamOperationVersion =
                operation.Version;

            return true;
        }
    }

    /// <summary>
    /// Atomically promotes a validated pending stream to current presentation ownership and captures
    /// superseded resources for cleanup.
    /// </summary>
    private bool TryPromotePendingDocumentStream(
        OpenOperation operation,
        GetDocumentResult document,
        Stream documentStream,
        string fileName,
        out Stream? previousDocumentStream,
        out CancellationTokenSource? previousExternalOpenCancellation)
    {
        lock (_openOperationSyncRoot)
        {
            previousDocumentStream = null;
            previousExternalOpenCancellation = null;

            if (_disposed ||
                operation.Version != _openOperationVersion ||
                !ReferenceEquals(
                    _openOperationCancellationTokenSource,
                    operation.CancellationTokenSource) ||
                operation.Token.IsCancellationRequested ||
                operation.SecuritySessionRevision != _securitySessionRevision ||
                !ReferenceEquals(
                    _pendingDocumentStream,
                    documentStream) ||
                _pendingDocumentStreamOperationVersion !=
                    operation.Version)
            {
                return false;
            }

            ApplicationSecuritySessionSnapshot currentSnapshot =
                _applicationSecuritySession.CurrentSnapshot;

            ObserveSecuritySessionRevision(
                currentSnapshot.Revision);

            if (!currentSnapshot.IsProtectedAccessAvailable ||
                currentSnapshot.Revision !=
                    operation.SecuritySessionRevision ||
                Volatile.Read(
                    ref _latestObservedSecuritySessionRevision) >
                    operation.SecuritySessionRevision)
            {
                return false;
            }

            // The renderer borrows the promoted source stream for the complete
            // asynchronous presentation operation. Acquire the borrow while the
            // presenter synchronization boundary still protects promotion.
            BeginDocumentStreamBorrowLocked(documentStream);

            _pendingDocumentStream = null;
            _pendingDocumentStreamOperationVersion = 0;

            if (!ReferenceEquals(
                    _currentDocumentStream,
                    documentStream))
            {
                previousDocumentStream =
                    ReleaseDocumentStreamLocked(
                        _currentDocumentStream,
                        out previousExternalOpenCancellation);
            }

            _currentDocument = document;
            _currentDocumentStream = documentStream;
            _currentFileName = fileName;

            Volatile.Write(
                ref _currentDocumentSecuritySessionRevision,
                operation.SecuritySessionRevision);

            return true;
        }
    }

    /// <summary>
    /// Takes the pending stream associated with the supplied operation for deterministic cleanup.
    /// </summary>
    private Stream? TakePendingDocumentStream(
        OpenOperation operation)
    {
        lock (_openOperationSyncRoot)
        {
            return TakePendingDocumentStreamLocked(
                operation.Version);
        }
    }

    /// <summary>
    /// Takes the pending stream while the caller holds the presenter synchronization lock.
    /// </summary>
    private Stream? TakePendingDocumentStreamLocked(
        long? operationVersion = null)
    {
        if (_pendingDocumentStream is null ||
            (operationVersion.HasValue &&
             _pendingDocumentStreamOperationVersion !=
                 operationVersion.Value))
        {
            return null;
        }

        Stream documentStream = _pendingDocumentStream;

        _pendingDocumentStream = null;
        _pendingDocumentStreamOperationVersion = 0;

        return documentStream;
    }

    /// <summary>
    /// Rejects an open operation that has been cancelled, superseded, or invalidated by a session change.
    /// </summary>
    private void EnsureOpenOperationCurrent(
        OpenOperation operation)
    {
        if (!IsOpenOperationCurrent(operation))
        {
            throw new OperationCanceledException(
                operation.Token);
        }
    }

    /// <summary>
    /// Releases the active-open cancellation source and signals completion
    /// after the renderer stream borrow has been returned.
    /// </summary>
    /// <param name="operation">The open operation whose lifetime has ended.</param>
    private void CompleteOpenOperation(
        OpenOperation operation)
    {
        try
        {
            lock (_openOperationSyncRoot)
            {
                if (ReferenceEquals(
                        _openOperationCancellationTokenSource,
                        operation.CancellationTokenSource))
                {
                    _openOperationCancellationTokenSource = null;
                    _activeOpenOperationSecuritySessionRevision = 0;
                }
            }

            operation.CancellationTokenSource.Dispose();
        }
        finally
        {
            CompleteTrackedPresenterOperation(
                operation.CompletionSource);
        }
    }

    /// <summary>
    /// Registers a short-lived asynchronous presenter operation unless
    /// disposal or restore quiescence has already stopped admission.
    /// </summary>
    /// <returns>
    /// The operation completion source, or <see langword="null"/> when admission is closed.
    /// </returns>
    private TaskCompletionSource? TryBeginTrackedPresenterOperation()
    {
        lock (_openOperationSyncRoot)
        {
            if (_disposed || _quiescing)
            {
                return null;
            }

            var completionSource = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

            _activePresenterOperations.Add(
                completionSource);

            return completionSource;
        }
    }

    /// <summary>
    /// Removes a tracked operation and signals its completion atomically
    /// with respect to a concurrent quiescence snapshot.
    /// </summary>
    /// <param name="completionSource">The completion source registered for the operation.</param>
    private void CompleteTrackedPresenterOperation(
        TaskCompletionSource completionSource)
    {
        ArgumentNullException.ThrowIfNull(completionSource);

        lock (_openOperationSyncRoot)
        {
            _activePresenterOperations.Remove(
                completionSource);

            completionSource.TrySetResult();
        }
    }

    /// <summary>
    /// Releases presenter ownership of a stream and returns any external-open cancellation that must run
    /// outside the lock.
    /// </summary>
    private Stream? ReleaseDocumentStreamLocked(
        Stream? documentStream,
        out CancellationTokenSource? externalOperationToCancel)
    {
        externalOperationToCancel = null;

        if (documentStream is null)
        {
            return null;
        }

        if (_externalDocumentOpenOperations.TryGetValue(
                documentStream,
                out ExternalDocumentOpenOperation? externalOperation))
        {
            externalOperation.ReleaseDocumentStreamOnCompletion = true;

            externalOperationToCancel =
                externalOperation.CancellationTokenSource;
        }

        if (_documentStreamBorrowStates.TryGetValue(
                documentStream,
                out DocumentStreamBorrowState? borrowState)
            && borrowState.ActiveBorrowCount > 0)
        {
            borrowState.ReleaseRequested = true;
            return null;
        }

        _documentStreamBorrowStates.Remove(documentStream);

        return documentStream;
    }

    /// <summary>
    /// Disposes a current document stream only after all active renderer and external-open borrowers have
    /// released it.
    /// </summary>
    private void DisposeCurrentDocumentStream(
        Stream? documentStream)
    {
        if (documentStream is null)
        {
            return;
        }

        try
        {
            documentStream.Dispose();
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Current document stream cleanup failed. FailureType={FailureType}",
                exception.GetType().Name);
        }
    }

    /// <summary>
    /// Begins an external-application viewing operation by borrowing the current stream under the owning
    /// session revision.
    /// </summary>
    private ExternalDocumentOpenOperation? TryBeginExternalDocumentOpen()
    {
        lock (_openOperationSyncRoot)
        {
            if (_disposed ||
                _quiescing ||
                _currentDocument is null ||
                _currentDocumentStream is not { } documentStream ||
                _currentFileName is not { } fileName ||
                string.IsNullOrWhiteSpace(fileName) ||
                _externalDocumentOpenOperations.ContainsKey(documentStream))
            {
                return null;
            }

            ApplicationSecuritySessionSnapshot currentSnapshot =
                _applicationSecuritySession.CurrentSnapshot;

            ObserveSecuritySessionRevision(
                currentSnapshot.Revision);

            long currentDocumentRevision =
                Volatile.Read(
                    ref _currentDocumentSecuritySessionRevision);

            if (!currentSnapshot.IsProtectedAccessAvailable ||
                currentSnapshot.Revision != _securitySessionRevision ||
                currentDocumentRevision != _securitySessionRevision ||
                Volatile.Read(
                    ref _latestObservedSecuritySessionRevision) >
                        _securitySessionRevision)
            {
                return null;
            }

            var operation = new ExternalDocumentOpenOperation(
                documentStream,
                fileName,
                _securitySessionRevision);

            BeginDocumentStreamBorrowLocked(documentStream);

            _externalDocumentOpenOperations.Add(
                documentStream,
                operation);

            _activePresenterOperations.Add(
                operation.CompletionSource);

            return operation;
        }
    }

    /// <summary>
    /// Determines whether an external-open operation still belongs to the current document and authorized
    /// session.
    /// </summary>
    private bool IsExternalDocumentOpenOperationCurrent(
        ExternalDocumentOpenOperation operation)
    {
        lock (_openOperationSyncRoot)
        {
            if (_disposed ||
                _quiescing ||
                !_externalDocumentOpenOperations.TryGetValue(
                    operation.DocumentStream,
                    out ExternalDocumentOpenOperation? activeOperation) ||
                !ReferenceEquals(activeOperation, operation) ||
                !ReferenceEquals(
                    _currentDocumentStream,
                    operation.DocumentStream))
            {
                return false;
            }

            ApplicationSecuritySessionSnapshot currentSnapshot =
                _applicationSecuritySession.CurrentSnapshot;

            ObserveSecuritySessionRevision(
                currentSnapshot.Revision);

            return currentSnapshot.IsProtectedAccessAvailable &&
                   currentSnapshot.Revision ==
                       operation.SecuritySessionRevision &&
                   Volatile.Read(
                       ref _latestObservedSecuritySessionRevision) <=
                           operation.SecuritySessionRevision;
        }
    }

    /// <summary>
    /// Completes external-open tracking and releases the associated stream borrow and cancellation
    /// resources.
    /// </summary>
    private void CompleteExternalDocumentOpenOperation(
        ExternalDocumentOpenOperation operation)
    {
        Stream? streamToDispose = null;

        lock (_openOperationSyncRoot)
        {
            if (_externalDocumentOpenOperations.TryGetValue(
                    operation.DocumentStream,
                    out ExternalDocumentOpenOperation? activeOperation)
                && ReferenceEquals(activeOperation, operation))
            {
                _externalDocumentOpenOperations.Remove(
                    operation.DocumentStream);

                bool releaseStream =
                    operation.ReleaseDocumentStreamOnCompletion
                    || _disposed
                    || !ReferenceEquals(
                        _currentDocumentStream,
                        operation.DocumentStream);

                if (releaseStream)
                {
                    if (_documentStreamBorrowStates.TryGetValue(
                            operation.DocumentStream,
                            out DocumentStreamBorrowState? borrowState))
                    {
                        borrowState.ReleaseRequested = true;
                    }
                    else
                    {
                        streamToDispose = operation.DocumentStream;
                    }
                }

                streamToDispose ??=
                    CompleteDocumentStreamBorrowLocked(
                        operation.DocumentStream);
            }
        }

        try
        {
            DisposeCurrentDocumentStream(streamToDispose);
        }
        finally
        {
            try
            {
                operation.CancellationTokenSource.Dispose();
            }
            finally
            {
                CompleteTrackedPresenterOperation(
                    operation.CompletionSource);
            }
        }
    }

    /// <summary>
    /// Determines whether the currently presented document still belongs to the presenter’s authorized
    /// owning session.
    /// </summary>
    private bool HasAuthorizedCurrentDocument()
    {
        Stream? documentStream =
            _currentDocumentStream;

        if (_currentDocument is null ||
            documentStream is null)
        {
            return false;
        }

        ApplicationSecuritySessionSnapshot securitySnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        ObserveSecuritySessionRevision(
            securitySnapshot.Revision);

        long documentRevision =
            Volatile.Read(
                ref _currentDocumentSecuritySessionRevision);

        bool isAuthorized =
            securitySnapshot.IsProtectedAccessAvailable &&
            securitySnapshot.Revision == _securitySessionRevision &&
            documentRevision == _securitySessionRevision &&
            Volatile.Read(
                ref _latestObservedSecuritySessionRevision) <=
                    _securitySessionRevision;

        if (isAuthorized)
        {
            return true;
        }

        // The retained presentation belongs to an earlier or
        // non-authorized session. Clear it before exposing metadata.
        ClearCurrentDocumentIfOwned(documentStream);

        return false;
    }

    /// <summary>
    /// Clears document presentation state only when the supplied stream still owns the current
    /// presentation.
    /// </summary>
    private void ClearCurrentDocumentIfOwned(
        Stream documentStream)
    {
        Stream? streamToDispose;
        CancellationTokenSource? externalOperationToCancel;

        lock (_openOperationSyncRoot)
        {
            if (!ReferenceEquals(
                    _currentDocumentStream,
                    documentStream))
            {
                return;
            }

            _currentDocument = null;
            _currentDocumentStream = null;
            _currentFileName = null;

            Volatile.Write(
                ref _currentDocumentSecuritySessionRevision,
                0);

            streamToDispose =
                ReleaseDocumentStreamLocked(
                    documentStream,
                    out externalOperationToCancel);
        }

        try
        {
            CancelOpenOperation(
                externalOperationToCancel);
        }
        finally
        {
            try
            {
                _view.ClearPresentation();
            }
            finally
            {
                DisposeCurrentDocumentStream(
                    streamToDispose);
            }
        }
    }

    /// <summary>
    /// Observes a security-session revision and invalidates presenter state when the owning authorization
    /// is no longer current.
    /// </summary>
    private void ObserveSecuritySessionRevision(
        long revision)
    {
        long observedRevision =
            Volatile.Read(
                ref _latestObservedSecuritySessionRevision);

        while (revision > observedRevision)
        {
            long previousRevision =
                Interlocked.CompareExchange(
                    ref _latestObservedSecuritySessionRevision,
                    revision,
                    observedRevision);

            if (previousRevision == observedRevision)
            {
                return;
            }

            observedRevision = previousRevision;
        }
    }

    /// <summary>
    /// Handles security-session changes by invalidating protected operations and scheduling presentation
    /// cleanup when required.
    /// </summary>
    private void OnApplicationSecuritySessionStateChanged(
        ApplicationSecuritySessionSnapshot notification)
    {
        ObserveSecuritySessionRevision(
            notification.Revision);

        // This presenter belongs permanently to its construction revision.
        // A later authenticated revision is just as invalid as a locked state.
        if (notification.Revision < _securitySessionRevision ||
            (notification.Revision == _securitySessionRevision &&
             notification.IsProtectedAccessAvailable))
        {
            return;
        }

        CancellationTokenSource? operationToCancel = null;
        Stream? pendingStreamToDispose = null;
        CancellationTokenSource[] externalOperationsToCancel = [];

        lock (_openOperationSyncRoot)
        {
            if (!_disposed)
            {
                externalOperationsToCancel =
                    [.. _externalDocumentOpenOperations.Values.Select(operation => operation.CancellationTokenSource)];
            }

            if (!_disposed &&
                _openOperationCancellationTokenSource is not null &&
                (notification.Revision >
                    _activeOpenOperationSecuritySessionRevision ||
                 !notification.IsProtectedAccessAvailable))
            {
                operationToCancel =
                    _openOperationCancellationTokenSource;

                _openOperationCancellationTokenSource = null;
                _activeOpenOperationSecuritySessionRevision = 0;

                // Invalidate the operation before running cancellation callbacks.
                long invalidatedOperationVersion =
                    ++_openOperationVersion;

                pendingStreamToDispose =
                    TakePendingDocumentStreamLocked(
                        invalidatedOperationVersion - 1);
            }
        }

        try
        {
            CancelOpenOperation(operationToCancel);

            foreach (CancellationTokenSource externalOperationToCancel
                     in externalOperationsToCancel)
            {
                CancelOpenOperation(
                    externalOperationToCancel);
            }
        }
        finally
        {
            DisposePendingDocumentStream(
                pendingStreamToDispose);
        }

        if (Interlocked.Exchange(
                ref _sessionRevocationCleanupQueued,
                1) != 0)
        {
            return;
        }

        try
        {
            // Control access and current-stream release must happen on the
            // owning WinForms thread. The view dispatcher also works before
            // the child form handle has been created.
            _view.PostToUi(
                ClearPresentationAfterSessionRevocation);
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Document presentation could not schedule session-revocation cleanup. FailureType={FailureType}",
                exception.GetType().Name);
        }
    }

    /// <summary>
    /// Clears rendered document content and retained metadata on the owning UI thread after session
    /// revocation.
    /// </summary>
    private void ClearPresentationAfterSessionRevocation()
    {
        Stream? currentDocumentStream;

        lock (_openOperationSyncRoot)
        {
            if (_disposed)
            {
                return;
            }

            currentDocumentStream =
                ReleaseDocumentStreamLocked(
                    _currentDocumentStream,
                    out _);

            _currentDocument = null;
            _currentDocumentStream = null;
            _currentFileName = null;

            Volatile.Write(
                ref _currentDocumentSecuritySessionRevision,
                0);
        }

        try
        {
            // Clear rendered controls, labels and unsupported-preview text.
            _view.ClearPresentation();
        }
        catch (Exception exception)
        {
            _logger.LogError(
                "Document presentation view cleanup after session revocation failed. FailureType={FailureType}",
                exception.GetType().Name);
        }
        finally
        {
            DisposeCurrentDocumentStream(
                currentDocumentStream);
        }
    }

    /// <summary>
    /// Displays metadata and independently mapped processing and KeywordSearch
    /// availability values for the current document while the owning session
    /// remains authorized.
    /// </summary>
    public void ShowDocumentInformation()
    {
        ThrowIfDisposed();

        if (!HasAuthorizedCurrentDocument() ||
            _currentDocument is not { } currentDocument)
        {
            _logger.LogDebug(
                LogMessages.DocumentInformationSkippedWithoutDocument);

            return;
        }

        string fileType =
            Path.GetExtension(currentDocument.FileName)
                .TrimStart('.')
                .ToUpperInvariant();

        DocumentKnowledgeAvailability keywordSearchAvailability =
            currentDocument.KnowledgeAvailability.Single(
                availability =>
                    availability.Representation ==
                    DocumentKnowledgeRepresentationKind.KeywordSearch);

        _view.ShowDocumentInformation(
            currentDocument.DisplayName,
            currentDocument.FileName,
            fileType,
            currentDocument.ImportedAt,
            DocumentProcessingPresentationMapper.MapProcessingState(
                currentDocument.ProcessingState),
            DocumentProcessingPresentationMapper.MapKeywordSearchAvailability(
                keywordSearchAvailability.State),
            currentDocument.Sha256Hash,
            _securitySessionRevision);
    }

    /// <summary>
    /// Raises the document-view removal request for the currently authorized document.
    /// </summary>
    public void RequestRemoveDocument()
    {
        ThrowIfDisposed();

        OnRemoveDocumentRequested(
            this,
            EventArgs.Empty);
    }

    /// <summary>
    /// Handles a user request to open the current document externally while retaining a tracked stream
    /// borrow.
    /// </summary>
    private async void OnOpenExternallyRequested(
        object? sender,
        EventArgs e)
    {
        if (!HasAuthorizedCurrentDocument())
        {
            _logger.LogDebug(
                LogMessages.DocumentWorkspaceOpenExternallySkipped);

            return;
        }

        ExternalDocumentOpenOperation? operation =
            TryBeginExternalDocumentOpen();

        if (operation is null)
        {
            _logger.LogDebug(
                LogMessages.DocumentWorkspaceOpenExternallySkipped);

            return;
        }

        _logger.LogInformation(
            LogMessages.DocumentWorkspaceOpenExternallyStarted);

        try
        {
            operation.CancellationTokenSource.Token
                .ThrowIfCancellationRequested();

            operation.DocumentStream.Position = 0;

            await _documentViewer.OpenAsync(
                operation.DocumentStream,
                operation.FileName,
                operation.CancellationTokenSource.Token);

            _logger.LogInformation(
                LogMessages.DocumentWorkspaceOpenExternallyCompleted);
        }
        catch (OperationCanceledException)
            when (operation.CancellationTokenSource.IsCancellationRequested ||
                  !IsExternalDocumentOpenOperationCurrent(operation))
        {
            _logger.LogDebug(
                LogMessages.DocumentWorkspaceOpenCancelled);
        }
        catch (Exception exception)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentWorkspaceOpenExternallyFailure,
                LogMessages.DocumentWorkspaceOpenExternallyFailed,
                exception);

            if (!IsExternalDocumentOpenOperationCurrent(operation))
            {
                return;
            }

            _view.ShowError(
                UiMessages.UnableToOpenDocument,
                UiMessages.OpenDocumentTitle,
                operation.SecuritySessionRevision);
        }
        finally
        {
            CompleteExternalDocumentOpenOperation(
                operation);
        }
    }

    /// <summary>
    /// Handles the document-view request to display the current document information.
    /// </summary>
    private void OnDocumentInformationRequested(
        object? sender,
        EventArgs e)
    {
        ShowDocumentInformation();
    }

    /// <summary>
    /// Handles a user-requested document removal and keeps the entire
    /// confirmation and persistence workflow visible to restore quiescence.
    /// </summary>
    /// <param name="sender">The object that raised the removal request.</param>
    /// <param name="e">The event data.</param>
    private async void OnRemoveDocumentRequested(
        object? sender,
        EventArgs e)
    {
        TaskCompletionSource? operationCompletionSource =
            TryBeginTrackedPresenterOperation();

        if (operationCompletionSource is null)
        {
            return;
        }

        try
        {
            if (!HasAuthorizedCurrentDocument() ||
                _currentDocument is not { } currentDocument)
            {
                _logger.LogDebug(
                    LogMessages.DocumentWorkspaceRemovalSkippedWithoutDocument);

                return;
            }

            bool removalConfirmed;

            try
            {
                removalConfirmed = _view.ConfirmRemoval(
                    currentDocument.FileName,
                    _securitySessionRevision);
            }
            catch (Exception ex)
            {
                _logger.LogSafeFailure(
                    LogLevel.Error,
                    DiagnosticOperationCodes.DocumentWorkspaceRemovalConfirmationFailure,
                    LogMessages.DocumentWorkspaceRemovalConfirmationFailed,
                    ex);

                _view.ShowError(
                    UiMessages.UnableToRemoveDocument,
                    UiMessages.DeskVaultTitle,
                    _securitySessionRevision);

                return;
            }

            if (!removalConfirmed)
            {
                _logger.LogDebug(
                    LogMessages.DocumentWorkspaceRemovalCancelled);

                return;
            }

            // Revalidate after the confirmation dialog. The session or
            // current document may have changed while the dialog was open.
            if (!HasAuthorizedCurrentDocument() ||
                _currentDocument?.Id != currentDocument.Id)
            {
                _logger.LogDebug(
                    LogMessages.DocumentWorkspaceRemovalSkippedWithoutDocument);

                return;
            }

            _logger.LogInformation(
                LogMessages.DocumentWorkspaceRemovalStarted);

            try
            {
                var result =
                    await _removeDocumentHandler.HandleAsync(
                        new RemoveDocumentCommand(
                            currentDocument.Id));

                // The removal handler may complete after session revocation but
                // before the UI-dispatched presentation cleanup has run. Recheck
                // the authoritative owning session before publishing its result.
                if (!IsOwningSessionCurrent())
                {
                    return;
                }

                if (result.Status ==
                    RemoveDocumentResultStatus.Success)
                {
                    Stream? streamToDispose = null;
                    CancellationTokenSource? externalOperationToCancel = null;

                    lock (_openOperationSyncRoot)
                    {
                        // Do not clear a different document that may have become current
                        // while the removal operation was awaiting storage/repository work.
                        if (_currentDocument?.Id == currentDocument.Id)
                        {
                            streamToDispose =
                                ReleaseDocumentStreamLocked(
                                    _currentDocumentStream,
                                    out externalOperationToCancel);

                            _currentDocument = null;
                            _currentDocumentStream = null;
                            _currentFileName = null;

                            Volatile.Write(
                                ref _currentDocumentSecuritySessionRevision,
                                0);
                        }
                    }

                    try
                    {
                        CancelOpenOperation(
                            externalOperationToCancel);
                    }
                    finally
                    {
                        DisposeCurrentDocumentStream(
                            streamToDispose);
                    }

                    _logger.LogInformation(
                        LogMessages.DocumentWorkspaceRemovalCompleted);

                    DocumentRemoved?.Invoke(
                        this,
                        EventArgs.Empty);

                    return;
                }

                _logger.LogWarning(
                    LogMessages.DocumentWorkspaceRemovalRejected);

                _view.ShowError(
                    result.Message,
                    UiMessages.RemoveFailedTitle,
                    _securitySessionRevision);
            }
            catch (Exception ex)
            {
                // Do not show an error from a protected operation in a later or
                // locked session. The owning view cleanup handles its teardown.
                if (!IsOwningSessionCurrent())
                {
                    return;
                }

                _logger.LogSafeFailure(
                    LogLevel.Error,
                    DiagnosticOperationCodes.DocumentWorkspaceRemovalFailure,
                    LogMessages.DocumentWorkspaceRemovalFailed,
                    ex);

                _view.ShowError(
                    UiMessages.UnableToRemoveDocument,
                    UiMessages.DeskVaultTitle,
                    _securitySessionRevision);
            }
        }
        finally
        {
            CompleteTrackedPresenterOperation(
                operationCompletionSource);
        }
    }
    /// <summary>
    /// Stops admission of new document operations, cancels active open and
    /// external-viewing work, and awaits every tracked operation and stream borrow.
    /// </summary>
    /// <remarks>
    /// This method deliberately has no cancellation token: once vault recovery
    /// requests quiescence, the caller must not proceed until all document work
    /// has reached a safe completion boundary. Document removal is awaited rather
    /// than abandoned because its Application handler does not expose cancellation.
    /// The method does not dispose the presenter; ordinary synchronous disposal
    /// remains owned by the workspace/form lifecycle.
    /// </remarks>
    /// <returns>A task that completes when no tracked operation or stream borrow remains.</returns>
    public async Task QuiesceAsync()
    {
        Task[] activeOperationTasks;
        CancellationTokenSource? openOperationToCancel;
        CancellationTokenSource[] externalOperationsToCancel;

        lock (_openOperationSyncRoot)
        {
            // Even a synchronously disposed presenter can still have async
            // operations unwinding. Keep waiting for those completion signals.
            _quiescing = true;

            // Invalidate a pending promotion before cancellation callbacks run.
            _openOperationVersion++;

            openOperationToCancel =
                _openOperationCancellationTokenSource;

            externalOperationsToCancel =
                [.. _externalDocumentOpenOperations.Values.Select(
                    operation => operation.CancellationTokenSource)];

            // Snapshot while admission and operation registration share this lock.
            activeOperationTasks =
                [.. _activePresenterOperations.Select(
                    completionSource => completionSource.Task)];
        }

        void CancelSafely(
            CancellationTokenSource? cancellationTokenSource)
        {
            try
            {
                CancelOpenOperation(
                    cancellationTokenSource);
            }
            catch (Exception exception)
            {
                // One failing cancellation callback must not prevent the
                // remaining operations from receiving cancellation or being awaited.
                try
                {
                    _logger.LogError(
                        "Document operation cancellation during quiescence failed. FailureType={FailureType}",
                        exception.GetType().Name);
                }
                catch (Exception)
                {
                    // Diagnostic logging cannot replace the quiescence barrier.
                }
            }
        }

        CancelSafely(
            openOperationToCancel);

        foreach (CancellationTokenSource externalOperationToCancel
                 in externalOperationsToCancel)
        {
            CancelSafely(
                externalOperationToCancel);
        }

        if (activeOperationTasks.Length > 0)
        {
            await Task.WhenAll(
                activeOperationTasks).ConfigureAwait(false);
        }

        lock (_openOperationSyncRoot)
        {
            if (_activePresenterOperations.Count != 0)
            {
                throw new InvalidOperationException(
                    "Document presenter operations remained active after quiescence completed.");
            }

            if (_documentStreamBorrowStates.Values.Any(
                    borrowState => borrowState.ActiveBorrowCount > 0))
            {
                throw new InvalidOperationException(
                    "A document source stream remained borrowed after quiescence completed.");
            }
        }
    }

    /// <summary>
    /// Reopens document-operation admission after a restore attempt has
    /// safely abandoned quiescence without disposing this presenter.
    /// </summary>
    /// <remarks>
    /// The presenter must have no active asynchronous operations or borrowed
    /// source streams before admission can resume. A previously cancelled
    /// document presentation is not recreated automatically.
    /// </remarks>
    public void ResumeAfterQuiescence()
    {
        lock (_openOperationSyncRoot)
        {
            ThrowIfDisposed();

            if (_activePresenterOperations.Count != 0 ||
                _documentStreamBorrowStates.Values.Any(
                    borrowState => borrowState.ActiveBorrowCount > 0))
            {
                throw new InvalidOperationException(
                    "Document presenter admission cannot resume while operations or stream borrows remain active.");
            }

            _quiescing = false;
        }
    }
    /// <summary>
    /// Stops further presenter operations, detaches event handlers, cancels active work, and releases owned
    /// streams after outstanding borrows finish.
    /// </summary>
    /// <remarks>
    /// Cleanup attempts are isolated so one failing cancellation callback or event detachment cannot
    /// prevent the remaining protected-state cleanup.
    /// </remarks>
    public void Dispose()
    {
        CancellationTokenSource? activeOpenOperation;
        CancellationTokenSource[] externalOperationsToCancel;
        Stream? pendingDocumentStream;
        Stream? currentDocumentStreamToDispose;

        lock (_openOperationSyncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _quiescing = true;
            _openOperationVersion++;

            activeOpenOperation =
                _openOperationCancellationTokenSource;

            externalOperationsToCancel =
                [.. _externalDocumentOpenOperations.Values.Select(operation => operation.CancellationTokenSource)];

            pendingDocumentStream =
                TakePendingDocumentStreamLocked();

            _openOperationCancellationTokenSource = null;

            currentDocumentStreamToDispose =
                ReleaseDocumentStreamLocked(
                    _currentDocumentStream,
                    out _);

            _currentDocument = null;
            _currentDocumentStream = null;
            _currentFileName = null;

            Volatile.Write(
                ref _currentDocumentSecuritySessionRevision,
                0);
        }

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

        // Cancellation callbacks must not prevent the remaining cleanup.
        TryCleanup(() =>
            CancelOpenOperation(activeOpenOperation));

        foreach (CancellationTokenSource externalOperationToCancel
                 in externalOperationsToCancel)
        {
            TryCleanup(() =>
                CancelOpenOperation(externalOperationToCancel));
        }

        // Detach event handlers independently.
        TryCleanup(() =>
            _view.OpenExternallyRequested -= OnOpenExternallyRequested);

        TryCleanup(() =>
            _view.DocumentInformationRequested -= OnDocumentInformationRequested);

        TryCleanup(() =>
            _view.RemoveDocumentRequested -= OnRemoveDocumentRequested);

        TryCleanup(() =>
            _applicationSecuritySession.StateChanged -=
                OnApplicationSecuritySessionStateChanged);

        // Clear the protected view even if cancellation or event detachment failed.
        TryCleanup(_view.ClearPresentation);

        // Disposal waits until renderer and external-open borrows
        // have both completed.
        TryCleanup(() =>
            DisposeCurrentDocumentStream(
                currentDocumentStreamToDispose));

        if (!ReferenceEquals(
                pendingDocumentStream,
                currentDocumentStreamToDispose))
        {
            TryCleanup(() =>
                DisposePendingDocumentStream(
                    pendingDocumentStream));
        }

        // Preserve the first exception after all cleanup attempts.
        if (disposalException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(disposalException)
                .Throw();
        }
    }

    /// <summary>
    /// Requests cancellation of an open operation without allowing callback failures to interrupt resource
    /// cleanup.
    /// </summary>
    private void CancelOpenOperation(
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
            // The operation completed and disposed its source concurrently.
        }
        catch (AggregateException exception)
        {
            // Cancellation has been requested. A failing callback must not
            // interrupt session invalidation or pending-resource cleanup.
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentWorkspaceCancellationCallbackFailure,
                LogMessages.DocumentWorkspaceCancellationCallbackFailed,
                exception);
        }
    }

    /// <summary>
    /// Disposes a pending stream that was not promoted into current document ownership.
    /// </summary>
    private void DisposePendingDocumentStream(
        Stream? documentStream)
    {
        if (documentStream is null)
        {
            return;
        }

        try
        {
            documentStream.Dispose();
        }
        catch (Exception exception)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentWorkspacePendingStreamCleanupFailure,
                LogMessages.DocumentWorkspacePendingStreamCleanupFailed,
                exception);
        }
    }

    /// <summary>
    /// Throws when the presenter has already been disposed.
    /// </summary>
    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);
    }

    /// <summary>
    /// Determines whether protected access remains available for the security-session revision that created
    /// this presenter.
    /// </summary>
    private bool IsOwningSessionCurrent()
    {
        if (_disposed)
        {
            return false;
        }

        ApplicationSecuritySessionSnapshot currentSnapshot =
            _applicationSecuritySession.CurrentSnapshot;

        ObserveSecuritySessionRevision(
            currentSnapshot.Revision);

        return currentSnapshot.IsProtectedAccessAvailable &&
               currentSnapshot.Revision == _securitySessionRevision &&
               Volatile.Read(
                   ref _latestObservedSecuritySessionRevision) <=
                       _securitySessionRevision;
    }

    /// <summary>
    /// Increments the active-borrow count while the caller holds the stream-ownership synchronization lock.
    /// </summary>
    private void BeginDocumentStreamBorrowLocked(
        Stream documentStream)
    {
        if (_documentStreamBorrowStates.TryGetValue(
                documentStream,
                out DocumentStreamBorrowState? borrowState))
        {
            if (borrowState.ReleaseRequested)
            {
                throw new InvalidOperationException(
                    "A document stream pending release cannot acquire another borrow.");
            }

            borrowState.ActiveBorrowCount =
                checked(borrowState.ActiveBorrowCount + 1);

            return;
        }

        _documentStreamBorrowStates.Add(
            documentStream,
            new DocumentStreamBorrowState());
    }

    /// <summary>
    /// Decrements the active-borrow count and returns the stream when a pending release can now be
    /// completed.
    /// </summary>
    private Stream? CompleteDocumentStreamBorrowLocked(
        Stream documentStream)
    {
        if (!_documentStreamBorrowStates.TryGetValue(
                documentStream,
                out DocumentStreamBorrowState? borrowState))
        {
            return null;
        }

        if (borrowState.ActiveBorrowCount <= 0)
        {
            return null;
        }

        borrowState.ActiveBorrowCount--;

        if (borrowState.ActiveBorrowCount > 0)
        {
            return null;
        }

        _documentStreamBorrowStates.Remove(documentStream);

        return borrowState.ReleaseRequested
            ? documentStream
            : null;
    }

    /// <summary>
    /// Completes a stream borrow and disposes the stream outside the synchronization lock when ownership
    /// has been released.
    /// </summary>
    private void CompleteDocumentStreamBorrow(
        Stream documentStream)
    {
        Stream? streamToDispose;

        lock (_openOperationSyncRoot)
        {
            streamToDispose =
                CompleteDocumentStreamBorrowLocked(
                    documentStream);
        }

        DisposeCurrentDocumentStream(streamToDispose);
    }

    /// <summary>
    /// Tracks an external document-opening operation and the session revision that authorized its stream
    /// borrow.
    /// </summary>
    private sealed class ExternalDocumentOpenOperation
    {
        /// <summary>
        /// Initializes an external-open operation with its borrowed stream, display name, and owning session
        /// revision.
        /// </summary>
        /// <param name="documentStream">
        /// The current document stream borrowed by the external operation.
        /// </param>
        /// <param name="fileName">
        /// The document file name supplied to the external application.
        /// </param>
        /// <param name="securitySessionRevision">
        /// The security-session revision authorizing this operation.
        /// </param>
        public ExternalDocumentOpenOperation(
            Stream documentStream,
            string fileName,
            long securitySessionRevision)
        {
            ArgumentNullException.ThrowIfNull(documentStream);
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);

            DocumentStream = documentStream;
            FileName = fileName;
            SecuritySessionRevision = securitySessionRevision;
            CancellationTokenSource = new CancellationTokenSource();
            CompletionSource = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>
        /// Gets the completion signal used by presenter quiescence.
        /// </summary>
        public TaskCompletionSource CompletionSource { get; }

        /// <summary>
        /// Gets the document stream borrowed by the external-open operation.
        /// </summary>
        public Stream DocumentStream { get; }

        /// <summary>
        /// Gets the file name associated with the external-open operation.
        /// </summary>
        public string FileName { get; }

        /// <summary>
        /// Gets the security-session revision that authorized the external-open operation.
        /// </summary>
        public long SecuritySessionRevision { get; }

        /// <summary>
        /// Gets the cancellation source used to invalidate the external-open operation.
        /// </summary>
        public CancellationTokenSource CancellationTokenSource { get; }

        /// <summary>
        /// Gets or sets whether completing the external-open operation releases the document stream.
        /// </summary>
        public bool ReleaseDocumentStreamOnCompletion { get; set; }
    }

    /// <summary>
    /// Captures the version, owning security-session revision, cancellation token, and completion signal
    /// for one document-open attempt.
    /// </summary>
    private sealed class OpenOperation
    {
        /// <summary>
        /// Initializes a versioned document-open operation for the supplied owning session and cancellation
        /// source.
        /// </summary>
        /// <param name="version">
        /// The monotonically increasing open-operation version.
        /// </param>
        /// <param name="securitySessionRevision">
        /// The security-session revision authorizing this operation.
        /// </param>
        /// <param name="cancellationTokenSource">
        /// The cancellation source controlling this operation.
        /// </param>
        public OpenOperation(
            long version,
            long securitySessionRevision,
            CancellationTokenSource cancellationTokenSource)
        {
            Version = version;
            SecuritySessionRevision = securitySessionRevision;
            CancellationTokenSource = cancellationTokenSource;
            Token = cancellationTokenSource.Token;
            CompletionSource = new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);
        }

        /// <summary>
        /// Gets the completion signal used by presenter quiescence.
        /// </summary>
        public TaskCompletionSource CompletionSource { get; }

        /// <summary>
        /// Gets the version used to determine whether this open operation has been superseded.
        /// </summary>
        public long Version { get; }

        /// <summary>
        /// Gets the security-session revision that owns this open operation.
        /// </summary>
        public long SecuritySessionRevision { get; }

        /// <summary>
        /// Gets the cancellation source associated with this open operation.
        /// </summary>
        public CancellationTokenSource CancellationTokenSource { get; }

        /// <summary>
        /// Gets the cancellation token observed by the asynchronous open workflow.
        /// </summary>
        public CancellationToken Token { get; }
    }

    /// <summary>
    /// Tracks active consumers of a document stream and whether its release has been requested.
    /// </summary>
    private sealed class DocumentStreamBorrowState
    {
        /// <summary>
        /// Gets or sets the number of consumers currently borrowing the stream.
        /// </summary>
        public int ActiveBorrowCount { get; set; } = 1;

        /// <summary>
        /// Gets or sets whether stream disposal is pending until the final consumer releases its borrow.
        /// </summary>
        public bool ReleaseRequested { get; set; }
    }
}
