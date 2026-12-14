using DeskVault.Application.Interfaces;

namespace DeskVault.Application.Vaults.Commands.CreateVaultBackup;

/// <summary>
/// Coordinates the Application use case for creating a validated
/// encrypted backup of the current DeskVault vault.
/// </summary>
/// <remarks>
/// The handler delegates database, filesystem, cryptographic and
/// publication responsibilities to the Application-facing backup
/// service.
///
/// It does not implement persistence, perform raw filesystem copying,
/// access encryption keys or interpret backup manifests.
/// </remarks>
public sealed class CreateVaultBackupHandler
{
    private readonly IVaultBackupService _vaultBackupService;

    /// <summary>
    /// Initializes the handler with its backup-service dependency.
    /// </summary>
    /// <param name="vaultBackupService">
    /// The service responsible for creating and validating the backup.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the backup service is null.
    /// </exception>
    public CreateVaultBackupHandler(
        IVaultBackupService vaultBackupService)
    {
        ArgumentNullException.ThrowIfNull(
            vaultBackupService);

        _vaultBackupService = vaultBackupService;
    }

    /// <summary>
    /// Executes a request to create an encrypted vault backup.
    /// </summary>
    /// <param name="command">
    /// The backup request containing the destination directory.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel backup creation.
    /// </param>
    /// <returns>
    /// The outcome returned by the backup service or the corresponding
    /// application-level validation/cancellation result.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the supplied command is null.
    /// </exception>
    public Task<CreateVaultBackupResult> HandleAsync(
        CreateVaultBackupCommand command,
        CancellationToken cancellationToken = default)
    {
        return HandleCoreAsync(
            command,
            cancellationToken,
            progress: null);
    }

    /// <summary>
    /// Executes a request to create an encrypted vault backup while
    /// forwarding operation-stage progress to the backup service.
    /// </summary>
    /// <param name="command">
    /// The backup request containing the destination directory.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel backup creation.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe backup-stage notifications.
    /// </param>
    /// <returns>
    /// The outcome returned by the backup service or the corresponding
    /// application-level validation/cancellation result.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the supplied command is null.
    /// </exception>
    public Task<CreateVaultBackupResult> HandleAsync(
        CreateVaultBackupCommand command,
        CancellationToken cancellationToken,
        IProgress<VaultBackupProgress>? progress)
    {
        return HandleCoreAsync(
            command,
            cancellationToken,
            progress);
    }

    /// <summary>
    /// Performs shared backup-command validation and delegates to the
    /// appropriate service overload based on progress availability.
    /// </summary>
    /// <param name="command">
    /// The backup request containing the destination directory.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel backup creation.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe backup-stage notifications.
    /// </param>
    /// <returns>
    /// The validated outcome of the backup request.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the supplied command is null.
    /// </exception>
    private async Task<CreateVaultBackupResult> HandleCoreAsync(
        CreateVaultBackupCommand command,
        CancellationToken cancellationToken,
        IProgress<VaultBackupProgress>? progress)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(
                command.DestinationDirectory))
        {
            return CreateVaultBackupResult.UnsupportedDestination();
        }

        // Do not begin a backup operation when cancellation has
        // already been requested.
        if (cancellationToken.IsCancellationRequested)
        {
            return CreateVaultBackupResult.Cancelled();
        }

        try
        {
            // Preserve the original service call for existing callers.
            // Only use the progress-aware overload when an observer exists.
            if (progress is null)
            {
                return await _vaultBackupService.CreateAsync(
                    command.DestinationDirectory,
                    cancellationToken);
            }

            return await _vaultBackupService.CreateAsync(
                command.DestinationDirectory,
                cancellationToken,
                progress);
        }
        catch (OperationCanceledException)
        {
            // Cancellation is represented by an explicit outcome so
            // presentation code can distinguish it from operational failure.
            return CreateVaultBackupResult.Cancelled();
        }
    }
}
