namespace DeskVault.Application.Interfaces;

/// <summary>
/// Establishes shared participation before a process accesses the active vault.
/// </summary>
/// <remarks>
/// Implementations must inspect and recover any interrupted whole-vault
/// restore operation before returning the shared admission lease.
///
/// The caller owns the returned lease and must retain it for the complete
/// period of normal active-vault access. The lease must be released before
/// the same process requests exclusive whole-vault maintenance.
/// </remarks>
public interface IVaultActiveUseAdmissionService
{
    /// <summary>
    /// Recovers interrupted restoration when necessary and acquires shared
    /// admission for normal active-vault use.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token used while waiting for maintenance ownership and acquiring
    /// shared admission. Once exclusive recovery has begun, recovery must
    /// continue to a safe terminal state.
    /// </param>
    /// <returns>
    /// The shared active-use lease. The caller is responsible for disposal.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The restore journal, recovery candidates or canonical vault state
    /// cannot be established safely. Normal vault access must remain blocked.
    /// </exception>
    /// <exception cref="IOException">
    /// A required coordination or filesystem resource cannot be accessed.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation occurs before exclusive recovery is selected.
    /// </exception>
    Task<IAsyncDisposable> AcquireAsync(
        CancellationToken cancellationToken = default);
}
