namespace DeskVault.Application.VaultBackup.Commands.CreateVaultBackup;

/// <summary>
/// Represents a request to create an encrypted backup of the
/// current DeskVault vault.
/// </summary>
/// <param name="DestinationDirectory">
/// The existing parent directory under which the completed backup
/// will be published.
/// </param>
public sealed record CreateVaultBackupCommand(
    string DestinationDirectory);
