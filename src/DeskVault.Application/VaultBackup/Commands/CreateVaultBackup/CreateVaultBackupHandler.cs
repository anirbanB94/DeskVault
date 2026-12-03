using DeskVault.Application.Interfaces;

namespace DeskVault.Application.VaultBackup.Commands.CreateVaultBackup;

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
    public async Task<CreateVaultBackupResult> HandleAsync(
        CreateVaultBackupCommand command,
        CancellationToken cancellationToken = default)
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
            return await _vaultBackupService.CreateAsync(
                command.DestinationDirectory,
                cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Cancellation is represented by an explicit outcome so
            // presentation code can distinguish it from operational failure.
            return CreateVaultBackupResult.Cancelled();
        }
    }
}
