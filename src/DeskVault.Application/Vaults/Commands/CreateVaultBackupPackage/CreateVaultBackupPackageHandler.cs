using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;

namespace DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;

/// <summary>
/// Coordinates the Application use case for creating a validated,
/// encrypted vault backup as a versioned single-file package.
/// </summary>
/// <remarks>
/// The handler delegates source capture, validation, package serialization
/// and publication to the Application-facing package-service boundary.
/// It does not implement persistence, raw filesystem copying,
/// cryptographic operations or package-format interpretation.
/// </remarks>
public sealed class CreateVaultBackupPackageHandler
{
    private readonly IVaultBackupPackageService _vaultBackupPackageService;

    /// <summary>
    /// Initializes the handler with its package-service dependency.
    /// </summary>
    /// <param name="vaultBackupPackageService">
    /// The service responsible for creating, validating and publishing the package.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the package service is null.
    /// </exception>
    public CreateVaultBackupPackageHandler(
        IVaultBackupPackageService vaultBackupPackageService)
    {
        ArgumentNullException.ThrowIfNull(
            vaultBackupPackageService);

        _vaultBackupPackageService = vaultBackupPackageService;
    }

    /// <summary>
    /// Executes a request to create a versioned single-file backup package.
    /// </summary>
    /// <param name="command">The package request containing the selected destination file path.</param>
    /// <param name="cancellationToken">The token used to cancel package creation.</param>
    /// <returns>The outcome of the package operation.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the supplied command is null.
    /// </exception>
    public Task<CreateVaultBackupPackageResult> HandleAsync(
        CreateVaultBackupPackageCommand command,
        CancellationToken cancellationToken = default)
    {
        return HandleCoreAsync(
            command,
            cancellationToken,
            progress: null);
    }

    /// <summary>
    /// Executes a package request while forwarding safe operation-stage progress.
    /// </summary>
    /// <param name="command">The package request containing the selected destination file path.</param>
    /// <param name="cancellationToken">The token used to cancel package creation.</param>
    /// <param name="progress">The optional observer receiving safe backup-stage notifications.</param>
    /// <returns>The outcome of the package operation.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the supplied command is null.
    /// </exception>
    public Task<CreateVaultBackupPackageResult> HandleAsync(
        CreateVaultBackupPackageCommand command,
        CancellationToken cancellationToken,
        IProgress<VaultBackupProgress>? progress)
    {
        return HandleCoreAsync(
            command,
            cancellationToken,
            progress);
    }

    /// <summary>
    /// Validates the package command and delegates to the appropriate
    /// package-service overload based on progress-observer availability.
    /// </summary>
    /// <param name="command">The package request.</param>
    /// <param name="cancellationToken">The token used to cancel package creation.</param>
    /// <param name="progress">The optional safe progress observer.</param>
    /// <returns>The validated outcome of the package request.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the supplied command is null.
    /// </exception>
    private async Task<CreateVaultBackupPackageResult> HandleCoreAsync(
        CreateVaultBackupPackageCommand command,
        CancellationToken cancellationToken,
        IProgress<VaultBackupProgress>? progress)
    {
        ArgumentNullException.ThrowIfNull(command);

        if (string.IsNullOrWhiteSpace(
                command.DestinationFilePath))
        {
            return CreateVaultBackupPackageResult.UnsupportedDestination();
        }

        // Do not begin package creation when cancellation has already been requested.
        if (cancellationToken.IsCancellationRequested)
        {
            return CreateVaultBackupPackageResult.Cancelled();
        }

        try
        {
            if (progress is null)
            {
                return await _vaultBackupPackageService.CreatePackageAsync(
                    command.DestinationFilePath,
                    cancellationToken).ConfigureAwait(false);
            }

            return await _vaultBackupPackageService.CreatePackageAsync(
                command.DestinationFilePath,
                cancellationToken,
                progress).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Cancellation is an explicit terminal outcome, not an operational failure.
            return CreateVaultBackupPackageResult.Cancelled();
        }
    }
}