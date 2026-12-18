namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Represents a request to assess the health of the active protected vault.
/// </summary>
/// <remarks>
/// The assessment uses the current authenticated application session and
/// the active-vault dependencies already established by the host.
/// </remarks>
public sealed record AssessVaultHealthQuery;