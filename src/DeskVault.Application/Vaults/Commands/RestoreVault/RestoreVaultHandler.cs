using DeskVault.Application.Interfaces;

namespace DeskVault.Application.Vaults.Commands.RestoreVault;

/// <summary>
/// Coordinates the Application use case for restoring a validated
/// encrypted backup of the current DeskVault vault.
/// </summary>
/// <remarks>
/// The handler delegates backup validation, filesystem operations,
/// cryptographic recovery, maintenance coordination, promotion and
/// rollback to the Application-facing restore service.
///
/// It does not implement persistence, perform raw filesystem operations,
/// access encryption keys or interpret backup manifests.
/// </remarks>
public sealed class RestoreVaultHandler
{
    private readonly IVaultRestoreService _vaultRestoreService;

    /// <summary>
    /// Initializes the handler with its restore-service dependency.
    /// </summary>
    /// <param name="vaultRestoreService">
    /// The service responsible for validating and restoring the backup.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the restore service is null.
    /// </exception>
    public RestoreVaultHandler(
        IVaultRestoreService vaultRestoreService)
    {
        ArgumentNullException.ThrowIfNull(
            vaultRestoreService);

        _vaultRestoreService = vaultRestoreService;
    }

    /// <summary>
    /// Executes a request to restore the current DeskVault vault.
    /// </summary>
    /// <param name="command">
    /// The restore request containing the published backup directory.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the restore operation.
    /// </param>
    /// <returns>
    /// The outcome returned by the restore service or the corresponding
    /// Application-level validation or cancellation result.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the supplied command is null.
    /// </exception>
    public Task<RestoreVaultResult> HandleAsync(
        RestoreVaultCommand command,
        CancellationToken cancellationToken = default)
    {
        return HandleCoreAsync(
            command,
            cancellationToken,
            progress: null);
    }

    /// <summary>
    /// Executes a request to restore the current DeskVault vault while
    /// forwarding operation-stage progress to the restore service.
    /// </summary>
    /// <param name="command">
    /// The restore request containing the published backup directory.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the restore operation.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe restore-stage notifications.
    /// </param>
    /// <returns>
    /// The outcome returned by the restore service or the corresponding
    /// Application-level validation or cancellation result.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the supplied command is null.
    /// </exception>
    public Task<RestoreVaultResult> HandleAsync(
        RestoreVaultCommand command,
        CancellationToken cancellationToken,
        IProgress<RestoreVaultProgress>? progress)
    {
        return HandleCoreAsync(
            command,
            cancellationToken,
            progress);
    }

    /// <summary>
    /// Performs shared restore-command validation and delegates to the
    /// appropriate service overload based on progress availability.
    /// </summary>
    /// <param name="command">
    /// The restore request containing the published backup directory.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel the restore operation.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe restore-stage notifications.
    /// </param>
    /// <returns>
    /// The validated outcome of the restore request.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the supplied command is null.
    /// </exception>
    private async Task<RestoreVaultResult> HandleCoreAsync(
        RestoreVaultCommand command,
        CancellationToken cancellationToken,
        IProgress<RestoreVaultProgress>? progress)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(
                command.BackupDirectory))
        {
            return RestoreVaultResult.Rejected();
        }

        // Do not begin a restore operation when cancellation
        // has already been requested.
        if (cancellationToken.IsCancellationRequested)
        {
            return RestoreVaultResult.Cancelled();
        }

        try
        {
            // Preserve the original service call for existing callers.
            // Only use the progress-aware overload when an observer exists.
            if (progress is null)
            {
                return await _vaultRestoreService.RestoreAsync(
                    command.BackupDirectory,
                    cancellationToken);
            }

            return await _vaultRestoreService.RestoreAsync(
                command.BackupDirectory,
                cancellationToken,
                progress);
        }
        catch (OperationCanceledException)
        {
            // Cancellation is represented by an explicit outcome so
            // presentation code can distinguish it from other failures.
            return RestoreVaultResult.Cancelled();
        }
    }
}
