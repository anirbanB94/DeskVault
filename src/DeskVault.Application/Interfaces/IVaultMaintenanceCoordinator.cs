namespace DeskVault.Application.Interfaces;

/// <summary>
/// Coordinates shared active-vault use and exclusive whole-vault maintenance.
/// </summary>
/// <remarks>
/// Normal DeskVault processes acquire shared participation before accessing
/// canonical vault resources. Restore and interrupted-restore recovery
/// require exclusive ownership.
///
/// The returned asynchronous lease must remain alive for the complete
/// protected lifetime. Infrastructure uses operating-system resource
/// ownership so process termination releases the coordination handle.
/// </remarks>
public interface IVaultMaintenanceCoordinator
{
    /// <summary>
    /// Acquires shared participation for normal active-vault use.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token used to cancel acquisition while exclusive maintenance
    /// ownership prevents shared participation.
    /// </param>
    /// <returns>
    /// An asynchronously disposable lease representing shared participation.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Acquisition was cancelled before shared participation was granted.
    /// </exception>
    /// <exception cref="IOException">
    /// An unexpected filesystem coordination failure prevented acquisition.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// Access to the coordination resource was denied.
    /// </exception>
    Task<IAsyncDisposable> AcquireSharedAsync(
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Attempts to acquire exclusive ownership for whole-vault maintenance.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token used to cancel acquisition.
    /// </param>
    /// <returns>
    /// The exclusive lease when acquired; otherwise <see langword="null"/>
    /// when another shared or exclusive owner currently holds the resource.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Cancellation was requested before ownership could be granted.
    /// </exception>
    /// <exception cref="IOException">
    /// An unexpected filesystem coordination failure prevented acquisition.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// Access to the coordination resource was denied.
    /// </exception>
    Task<IAsyncDisposable?> TryAcquireExclusiveAsync(
        CancellationToken cancellationToken = default);
}
