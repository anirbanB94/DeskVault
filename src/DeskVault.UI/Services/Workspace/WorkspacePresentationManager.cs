using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Domain.Workspaces;
using DeskVault.UI.Services.Interfaces;

namespace DeskVault.UI.Services.Workspace;

/// <summary>
/// Manages workspace presentation instances, their activation and disposal, and their restore-
/// quiescence lifecycle.
/// </summary>
/// <remarks>
/// Each managed presentation is bound to the security-session revision under which it was created.
/// Disposed or stale presentations are removed from the live registry before they can be reused.
/// </remarks>
public sealed class WorkspacePresentationManager :
    IWorkspacePresentationManager,
    IDisposable
{
    private readonly IWorkspacePresentationFactory _factory;
    private readonly Dictionary<Guid, WorkspacePresentation> _presentations = [];
    private readonly IApplicationSecuritySession _applicationSecuritySession;
    private bool _disposed;
    /// <summary>
    /// Serializes workspace-manager quiescence state transitions.
    /// </summary>
    private readonly Lock _quiescenceSyncRoot = new();
    /// <summary>
    /// Indicates that new state-changing workspace-manager operations are blocked.
    /// </summary>
    private bool _quiescing;
    /// <summary>
    /// Represents the current manager-wide quiescence operation.
    /// </summary>
    private Task _quiescenceTask = Task.CompletedTask;

    /// <summary>
    /// Initializes the manager with a workspace-presentation factory and the authoritative security-session
    /// service.
    /// </summary>
    /// <param name="factory">
    /// Creates workspace presentation instances.
    /// </param>
    /// <param name="applicationSecuritySession">
    /// Provides the current protected-access state and session revision.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a required dependency is null.
    /// </exception>
    public WorkspacePresentationManager(
        IWorkspacePresentationFactory factory,
        IApplicationSecuritySession applicationSecuritySession)
    {
        ArgumentNullException.ThrowIfNull(factory);
        ArgumentNullException.ThrowIfNull(applicationSecuritySession);

        _factory = factory;
        _applicationSecuritySession = applicationSecuritySession;
    }

    /// <summary>
    /// Gets a managed workspace presentation when the requested workspace is currently registered and not
    /// disposed.
    /// </summary>
    /// <param name="workspaceId">
    /// The workspace identity to look up.
    /// </param>
    /// <returns>
    /// The live managed presentation, or null when no live presentation is registered.
    /// </returns>
    public WorkspacePresentation? Get(
        Guid workspaceId)
    {
        ThrowIfDisposed();

        return TryGetManagedPresentation(
            workspaceId,
            out WorkspacePresentation presentation)
                ? presentation
                : null;
    }

    /// <summary>
    /// Finds an authorized temporary workspace presentation containing the specified document.
    /// </summary>
    /// <param name="documentId">
    /// The identity of the document to locate.
    /// </param>
    /// <returns>
    /// The matching temporary presentation, or null when no eligible presentation exists.
    /// </returns>
    public WorkspacePresentation? FindTemporaryByDocument(
        Guid documentId)
    {
        ThrowIfDisposed();
        ThrowIfQuiescing();

        PruneDisposedPresentations();

        ApplicationSecuritySessionSnapshot snapshot =
            _applicationSecuritySession.CurrentSnapshot;

        if (!snapshot.IsProtectedAccessAvailable)
        {
            return null;
        }

        return _presentations.Values.FirstOrDefault(
            presentation =>
                presentation.IsTemporary &&
                presentation.SecuritySessionRevision == snapshot.Revision &&
                presentation.IsWorkspaceDocument(documentId));
    }

    /// <summary>
    /// Returns an existing presentation owned by the expected session or creates and activates a new
    /// presentation.
    /// </summary>
    /// <param name="workspaceId">
    /// The identity of the workspace.
    /// </param>
    /// <param name="workspaceType">
    /// The persistent or temporary workspace type.
    /// </param>
    /// <param name="workspaceName">
    /// The workspace name, when available.
    /// </param>
    /// <param name="description">
    /// The workspace description, when available.
    /// </param>
    /// <param name="expectedSessionRevision">
    /// The security-session revision that must authorize the presentation.
    /// </param>
    /// <returns>
    /// The live workspace presentation owned by the expected session.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the factory returns a disposed presentation or admission is blocked.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when the expected security-session revision is no longer authorized.
    /// </exception>
    public WorkspacePresentation GetOrCreate(
        Guid workspaceId,
        WorkspaceType workspaceType,
        string? workspaceName,
        string? description,
        long expectedSessionRevision)
    {
        ThrowIfDisposed();
        ThrowIfQuiescing();

        EnsureSessionRevisionCurrent(expectedSessionRevision);

        if (TryGetManagedPresentation(
                workspaceId,
                out WorkspacePresentation existing))
        {
            if (existing.SecuritySessionRevision ==
                expectedSessionRevision)
            {
                // Activating a workspace can return false when it has no active
                // document. That does not mean the owning security session is stale.
                existing.Activate();

                if (!IsSessionRevisionCurrent(expectedSessionRevision))
                {
                    throw new OperationCanceledException(
                        "The workspace presentation session was invalidated.");
                }

                return existing;
            }

            // Do not reuse a presentation created by an older session.
            _presentations.Remove(workspaceId);
            existing.Dispose();

            EnsureSessionRevisionCurrent(expectedSessionRevision);
        }

        WorkspacePresentation presentation =
            _factory.Create(
                workspaceId,
                workspaceType,
                workspaceName,
                description,
                expectedSessionRevision);

        if (presentation.IsDisposed)
        {
            throw new InvalidOperationException(
                "The workspace presentation factory returned a disposed presentation.");
        }

        if (presentation.SecuritySessionRevision != expectedSessionRevision ||
            !IsSessionRevisionCurrent(expectedSessionRevision))
        {
            presentation.Dispose();

            throw new OperationCanceledException(
                "The workspace creation session was invalidated.");
        }

        _presentations.Add(
            workspaceId,
            presentation);

        try
        {
            // A workspace with no active document is still a valid presentation.
            // Validate the session revision separately from the activation result.
            presentation.Activate();

            if (!IsSessionRevisionCurrent(expectedSessionRevision))
            {
                throw new OperationCanceledException(
                    "The workspace activation session was invalidated.");
            }

            return presentation;
        }
        catch
        {
            _presentations.Remove(workspaceId);
            presentation.Dispose();

            throw;
        }
    }

    /// <summary>
    /// Determines whether the manager currently owns a live presentation for the specified workspace.
    /// </summary>
    /// <param name="workspaceId">
    /// The workspace identity to check.
    /// </param>
    /// <returns>
    /// true when a live managed presentation exists; otherwise false.
    /// </returns>
    public bool Contains(
        Guid workspaceId)
    {
        ThrowIfDisposed();

        return TryGetManagedPresentation(
            workspaceId,
            out _);
    }

    /// <summary>
    /// Activates a managed workspace presentation when its owning security session remains current.
    /// </summary>
    /// <param name="workspaceId">
    /// The identity of the workspace to activate.
    /// </param>
    /// <returns>
    /// true when the presentation remains authorized after activation; otherwise false.
    /// </returns>
    public bool Activate(Guid workspaceId)
    {
        ThrowIfDisposed();
        ThrowIfQuiescing();

        if (!TryGetManagedPresentation(
                workspaceId,
                out WorkspacePresentation presentation))
        {
            return false;
        }

        if (!IsSessionRevisionCurrent(
                presentation.SecuritySessionRevision))
        {
            return false;
        }

        // The workspace view can be activated even when there is no active
        // document. The manager reports whether the owning session remained valid.
        presentation.Activate();

        return IsSessionRevisionCurrent(
            presentation.SecuritySessionRevision);
    }

    /// <summary>
    /// Removes the specified presentation from the live registry and disposes it.
    /// </summary>
    /// <param name="workspaceId">
    /// The identity of the workspace to close.
    /// </param>
    /// <returns>
    /// true when a registered presentation was closed; otherwise false.
    /// </returns>
    public bool Close(
        Guid workspaceId)
    {
        ThrowIfDisposed();
        ThrowIfQuiescing();

        if (!TryGetManagedPresentation(
                workspaceId,
                out WorkspacePresentation presentation))
        {
            return false;
        }

        // Remove the live entry before beginning disposal.
        _presentations.Remove(workspaceId);

        presentation.Dispose();

        return true;
    }

    /// <summary>
    /// Removes and disposes every workspace presentation currently managed by this instance.
    /// </summary>
    public void CloseAll()
    {
        ThrowIfDisposed();

        DisposeManagedPresentations();
    }

    /// <summary>
    /// Stops new state-changing manager operations and awaits every managed
    /// workspace presentation reaching its own quiescence boundary.
    /// </summary>
    /// <returns>A task that completes after every registered workspace is quiescent.</returns>
    public Task QuiesceAsync()
    {
        WorkspacePresentation[] presentations;
        TaskCompletionSource completionSource;

        lock (_quiescenceSyncRoot)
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

            presentations = [.. _presentations.Values.Where(
                presentation => !presentation.IsDisposed)];
        }

        // The manager remains quiescing if any workspace cannot establish its barrier.
        _ = CompleteQuiescenceAsync(
            presentations,
            completionSource);

        return completionSource.Task;
    }

    /// <summary>
    /// Reopens manager and child-workspace admission after a successful
    /// quiescence barrier has been safely abandoned.
    /// </summary>
    public void ResumeAfterQuiescence()
    {
        WorkspacePresentation[] presentations;

        lock (_quiescenceSyncRoot)
        {
            ThrowIfDisposed();

            if (!_quiescing)
            {
                return;
            }

            if (!_quiescenceTask.IsCompletedSuccessfully)
            {
                throw new InvalidOperationException(
                    "Workspace manager admission cannot resume before quiescence completes successfully.");
            }

            presentations = [.. _presentations.Values.Where(
                presentation => !presentation.IsDisposed)];
        }

        foreach (WorkspacePresentation presentation in presentations)
        {
            presentation.ResumeAfterQuiescence();
        }

        lock (_quiescenceSyncRoot)
        {
            ThrowIfDisposed();
            _quiescing = false;
            _quiescenceTask = Task.CompletedTask;
        }
    }

    /// <summary>
    /// Awaits every workspace even when one workspace reports a quiescence failure.
    /// </summary>
    /// <param name="presentations">The workspace snapshot captured when admission closed.</param>
    /// <param name="completionSource">The completion source published to concurrent callers.</param>
    private static async Task CompleteQuiescenceAsync(
        WorkspacePresentation[] presentations,
        TaskCompletionSource completionSource)
    {
        try
        {
            Task[] quiescenceTasks = [.. presentations.Select(
                QuiescePresentationAsync)];

            await Task.WhenAll(quiescenceTasks);
            completionSource.TrySetResult();
        }
        catch (Exception exception)
        {
            completionSource.TrySetException(exception);
        }
    }

    /// <summary>
    /// Awaits one workspace presentation's quiescence boundary.
    /// </summary>
    /// <param name="presentation">The workspace presentation to quiesce.</param>
    private static async Task QuiescePresentationAsync(
        WorkspacePresentation presentation)
    {
        await presentation.QuiesceAsync();
    }
    /// <summary>
    /// Stops manager admission and disposes all remaining managed workspace presentations.
    /// </summary>
    /// <remarks>
    /// Synchronous disposal preserves the existing application-shutdown cleanup path. Restore quiescence is
    /// handled separately through QuiesceAsync.
    /// </remarks>
    public void Dispose()
    {
        lock (_quiescenceSyncRoot)
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            _quiescing = true;
        }

        // Application shutdown retains the existing synchronous cleanup path.
        DisposeManagedPresentations();
    }

    /// <summary>
    /// Clears the registry before attempting to dispose every captured presentation and rethrows the first
    /// cleanup failure after all attempts.
    /// </summary>
    private void DisposeManagedPresentations()
    {
        WorkspacePresentation[] presentations =
            [.. _presentations.Values];

        // Remove all managed presentations from the registry before cleanup.
        _presentations.Clear();

        Exception? disposalException = null;

        // Attempt to dispose every presentation, even when one fails.
        foreach (WorkspacePresentation presentation in presentations)
        {
            try
            {
                presentation.Dispose();
            }
            catch (Exception exception)
            {
                disposalException ??= exception;
            }
        }

        // Preserve the first failure after all cleanup attempts.
        if (disposalException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(disposalException)
                .Throw();
        }
    }

    /// <summary>
    /// Returns a registered presentation only when it remains live, removing stale disposed entries from
    /// the registry.
    /// </summary>
    /// <param name="workspaceId">
    /// The workspace identity to resolve.
    /// </param>
    /// <param name="presentation">
    /// Receives the managed presentation when a live entry exists.
    /// </param>
    /// <returns>
    /// true when a live presentation was found; otherwise false.
    /// </returns>
    private bool TryGetManagedPresentation(
        Guid workspaceId,
        out WorkspacePresentation presentation)
    {
        if (_presentations.TryGetValue(
                workspaceId,
                out WorkspacePresentation? registeredPresentation) &&
            !registeredPresentation.IsDisposed)
        {
            presentation = registeredPresentation;
            return true;
        }

        // A presentation disposed outside this manager must not remain
        // discoverable or be reused.
        _presentations.Remove(workspaceId);

        presentation = null!;
        return false;
    }

    /// <summary>
    /// Removes all externally disposed presentations from the manager registry.
    /// </summary>
    private void PruneDisposedPresentations()
    {
        Guid[] disposedWorkspaceIds =
            [.. _presentations
                .Where(entry => entry.Value.IsDisposed)
                .Select(entry => entry.Key)];

        foreach (Guid workspaceId in disposedWorkspaceIds)
        {
            _presentations.Remove(workspaceId);
        }
    }

    /// <summary>
    /// Rejects operations after the manager has been disposed.
    /// </summary>
    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);
    }

    /// <summary>
    /// Rejects state-changing manager operations while restore quiescence is active.
    /// </summary>
    private void ThrowIfQuiescing()
    {
        lock (_quiescenceSyncRoot)
        {
            if (_quiescing)
            {
                throw new InvalidOperationException(
                    "Workspace presentation operations are unavailable during vault quiescence.");
            }
        }
    }

    /// <summary>
    /// Checks whether protected access is currently available for the expected security-session revision.
    /// </summary>
    /// <param name="expectedSessionRevision">
    /// The session revision required by the operation.
    /// </param>
    /// <returns>
    /// true when the current session is authorized and its revision matches the expected revision.
    /// </returns>
    private bool IsSessionRevisionCurrent(
        long expectedSessionRevision)
    {
        ApplicationSecuritySessionSnapshot snapshot =
            _applicationSecuritySession.CurrentSnapshot;

        return snapshot.IsProtectedAccessAvailable &&
               snapshot.Revision == expectedSessionRevision;
    }

    /// <summary>
    /// Rejects presentation creation when the expected security-session revision is no longer authorized.
    /// </summary>
    /// <param name="expectedSessionRevision">
    /// The session revision required by the operation.
    /// </param>
    /// <exception cref="OperationCanceledException">
    /// Thrown when protected access is unavailable or the current revision differs.
    /// </exception>
    private void EnsureSessionRevisionCurrent(
        long expectedSessionRevision)
    {
        if (!IsSessionRevisionCurrent(expectedSessionRevision))
        {
            throw new OperationCanceledException(
                "Workspace presentation is not authorized for the expected session revision.");
        }
    }
}
