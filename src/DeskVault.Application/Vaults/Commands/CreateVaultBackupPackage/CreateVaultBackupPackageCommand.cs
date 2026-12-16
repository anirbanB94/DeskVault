namespace DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;

/// <summary>
/// Represents a request to create a versioned single-file package
/// containing a complete encrypted backup of the current DeskVault vault.
/// </summary>
/// <param name="DestinationFilePath">
/// The selected destination path, including the completed .dvaultbackup filename.
/// </param>
public sealed record CreateVaultBackupPackageCommand(
    string DestinationFilePath);