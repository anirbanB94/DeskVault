using DeskVault.Application.Interfaces;

namespace DeskVault.UI.Hosting;

/// <summary>
/// Coordinates authentication, normal vault admission and database startup.
/// </summary>
/// <remarks>
/// The shared active-use lease is retained until the application is shut down
/// or the UI explicitly suspends normal vault access before exclusive
/// maintenance.
///
/// The restore UI workflow must stop and await its active-vault operations
/// before calling SuspendVaultAccessAsync. It must call
/// ResumeVaultAccessAsync after restore or verified rollback has completed.
/// </remarks>
public sealed class DeskVaultStartupCoordinator : IAsyncDisposable
{
    private readonly IApplicationSecuritySession _securitySession;
    private readonly Func<CancellationToken, Task> _authenticate;
    private readonly Func<CancellationToken, Task> _initializeDatabase;
    private readonly IVaultActiveUseAdmissionService? _activeUseAdmissionService;

    private readonly SemaphoreSlim _vaultAccessGate = new(1, 1);

    private IAsyncDisposable? _activeUseLease;
    private bool _disposed;

    /// <summary>
    /// Creates a coordinator without an admission service.
    /// This overload remains available for isolated tests that exercise
    /// authentication and initialization behavior independently.
    /// Production composition must use the admission-service overload.
    /// </summary>
    public DeskVaultStartupCoordinator(
        IApplicationSecuritySession securitySession,
        Func<CancellationToken, Task> authenticate,
        Func<CancellationToken, Task> initializeDatabase)
        : this(
            securitySession,
            authenticate,
            initializeDatabase,
            activeUseAdmissionService: null)
    {
    }

    /// <summary>
    /// Creates a coordinator with the production active-use admission service.
    /// </summary>
    public DeskVaultStartupCoordinator(
        IApplicationSecuritySession securitySession,
        Func<CancellationToken, Task> authenticate,
        Func<CancellationToken, Task> initializeDatabase,
        IVaultActiveUseAdmissionService? activeUseAdmissionService)
    {
        ArgumentNullException.ThrowIfNull(securitySession);
        ArgumentNullException.ThrowIfNull(authenticate);
        ArgumentNullException.ThrowIfNull(initializeDatabase);

        _securitySession = securitySession;
        _authenticate = authenticate;
        _initializeDatabase = initializeDatabase;
        _activeUseAdmissionService = activeUseAdmissionService;
    }

    /// <summary>
    /// Authenticates the application session and returns whether protected
    /// access is available.
    /// </summary>
    public async Task<bool> AuthenticateAsync(
        CancellationToken cancellationToken = default)
    {
        ThrowIfDisposed();

        try
        {
            await _authenticate(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
            when (cancellationToken.IsCancellationRequested)
        {
            // A successful completion racing with cancellation must not
            // leave protected access granted as the startup form closes.
            if (_securitySession.CurrentSnapshot.IsProtectedAccessAvailable)
            {
                _securitySession.Lock();
            }

            throw;
        }

        if (cancellationToken.IsCancellationRequested)
        {
            if (_securitySession.CurrentSnapshot.IsProtectedAccessAvailable)
            {
                _securitySession.Lock();
            }

            cancellationToken.ThrowIfCancellationRequested();
        }

        return _securitySession.CurrentSnapshot.IsProtectedAccessAvailable;
    }

    /// <summary>
    /// Establishes shared normal-use admission before initializing the
    /// canonical database.
    /// </summary>
    public async Task InitializeDatabaseAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _vaultAccessGate
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            ThrowIfDisposed();

            if (!_securitySession.CurrentSnapshot.IsProtectedAccessAvailable)
            {
                throw new InvalidOperationException(
                    "Protected database initialization requires an authenticated application security session.");
            }

            // Admission and interrupted-restore recovery must complete before
            // DatabaseInitializer can access canonical vault resources.
            if (_activeUseAdmissionService is not null &&
                _activeUseLease is null)
            {
                IAsyncDisposable acquiredLease =
                    await _activeUseAdmissionService.AcquireAsync(
                        cancellationToken).ConfigureAwait(false);

                try
                {
                    // Authentication can be revoked while admission waits
                    // behind another process's exclusive maintenance lease.
                    cancellationToken.ThrowIfCancellationRequested();

                    if (!_securitySession.CurrentSnapshot.IsProtectedAccessAvailable)
                    {
                        throw new InvalidOperationException(
                            "Protected database initialization requires an authenticated application security session.");
                    }

                    _activeUseLease = acquiredLease;
                }
                catch
                {
                    // Do not retain a shared lease when startup cannot
                    // proceed with an authenticated security session.
                    await acquiredLease.DisposeAsync().ConfigureAwait(false);
                    throw;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            await _initializeDatabase(
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _vaultAccessGate.Release();
        }
    }

    /// <summary>
    /// Releases this process's shared active-use lease before exclusive
    /// whole-vault maintenance is requested.
    /// </summary>
    /// <remarks>
    /// The caller must first stop and await all normal vault operations
    /// belonging to this process. Releasing the lease alone does not quiesce
    /// database contexts, document operations or background work.
    /// </remarks>
    public async Task SuspendVaultAccessAsync(
        CancellationToken cancellationToken = default)
    {
        await _vaultAccessGate
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            ThrowIfDisposed();

            IAsyncDisposable? lease =
                Interlocked.Exchange(
                    ref _activeUseLease,
                    null);

            if (lease is not null)
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _vaultAccessGate.Release();
        }
    }

    /// <summary>
    /// Re-establishes shared active-use admission after exclusive maintenance
    /// has completed.
    /// </summary>
    /// <remarks>
    /// The admission service rechecks the durable journal before returning.
    /// Consequently, normal access remains blocked if restore recovery is
    /// still required or its result is ambiguous.
    /// </remarks>
    public async Task ResumeVaultAccessAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await _vaultAccessGate
            .WaitAsync(cancellationToken)
            .ConfigureAwait(false);

        try
        {
            ThrowIfDisposed();

            if (!_securitySession.CurrentSnapshot.IsProtectedAccessAvailable)
            {
                throw new InvalidOperationException(
                    "Normal vault access cannot resume without an authenticated application security session.");
            }

            if (_activeUseLease is not null)
            {
                return;
            }

            if (_activeUseAdmissionService is null)
            {
                throw new InvalidOperationException(
                    "The active-use admission service is not configured.");
            }

            IAsyncDisposable acquiredLease =
                await _activeUseAdmissionService.AcquireAsync(
                    cancellationToken).ConfigureAwait(false);

            try
            {
                // The security session may have been locked while shared
                // admission was waiting behind exclusive maintenance.
                cancellationToken.ThrowIfCancellationRequested();

                if (!_securitySession.CurrentSnapshot.IsProtectedAccessAvailable)
                {
                    throw new InvalidOperationException(
                        "Normal vault access cannot resume without an authenticated application security session.");
                }

                _activeUseLease = acquiredLease;
            }
            catch
            {
                // A lease acquired after cancellation or session revocation
                // must not be retained as normal active-vault admission.
                await acquiredLease.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }
        finally
        {
            _vaultAccessGate.Release();
        }
    }

    /// <summary>
    /// Releases the shared active-use lease during host disposal.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _vaultAccessGate
            .WaitAsync()
            .ConfigureAwait(false);

        try
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;

            IAsyncDisposable? lease =
                Interlocked.Exchange(
                    ref _activeUseLease,
                    null);

            if (lease is not null)
            {
                await lease.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _vaultAccessGate.Release();
        }
    }

    private void ThrowIfDisposed()
    {
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);
    }
}
