using DeskVault.Application.Vaults.Queries.AssessVaultHealth;

namespace DeskVault.Application.Interfaces;

/// <summary>
/// Defines the narrow Application-facing capability for reading safe
/// process-local vault startup observations.
/// </summary>
/// <remarks>
/// Reading returns a snapshot in publication order. It does not drain,
/// delete, acknowledge, or otherwise mutate the retained observations.
///
/// The returned observations remain separate from health findings and
/// aggregate health-state calculation.
/// </remarks>
public interface IVaultStartupObservationReader
{
    /// <summary>
    /// Reads an immutable snapshot of the observations currently retained
    /// by the process-local buffer.
    /// </summary>
    /// <returns>
    /// A read-only snapshot in publication order. The result is empty when
    /// no startup observations have been published.
    /// </returns>
    IReadOnlyList<VaultStartupObservation> ReadAll();
}
