namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Executes or resumes the persisted cleanup plan for an interrupted
/// restore-preparation operation.
/// </summary>
internal interface IVaultRestorePreparationCleanupExecutor
{
    /// <summary>
    /// Executes the cleanup plan associated with the supplied durable intent.
    /// </summary>
    /// <param name="intent">The intent identifying the operation-owned artifacts.</param>
    /// <param name="cancellationToken">Cancels cleanup before completion.</param>
    /// <returns>A task representing cleanup completion and metadata retirement.</returns>
    Task ExecuteAsync(
        VaultRestorePreparationIntent intent,
        CancellationToken cancellationToken = default);
}
