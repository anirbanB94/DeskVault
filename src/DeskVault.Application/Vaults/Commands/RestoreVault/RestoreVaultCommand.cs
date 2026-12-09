namespace DeskVault.Application.Vaults.Commands.RestoreVault;

/// <summary>
/// Represents a request to restore the current DeskVault vault from
/// a published encrypted backup.
/// </summary>
/// <param name="BackupDirectory">
/// The existing directory containing the published backup set.
/// </param>
public sealed record RestoreVaultCommand(
    string BackupDirectory);
