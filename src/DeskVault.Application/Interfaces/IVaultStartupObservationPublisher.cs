using DeskVault.Application.Vaults.Queries.AssessVaultHealth;

namespace DeskVault.Application.Interfaces;

/// <summary>
/// Defines the narrow Application-facing capability for publishing a safe
/// outcome reported by an existing vault startup lifecycle owner.
/// </summary>
/// <remarks>
/// Implementations must keep observations process-local and bounded.
/// Publishing an observation must not change or authorize the lifecycle
/// owner's migration, restore, recovery, cleanup, or admission outcome.
///
/// Only a controlled immutable observation may cross this boundary.
/// </remarks>
public interface IVaultStartupObservationPublisher
{
    /// <summary>
    /// Publishes one immutable, controlled startup observation.
    /// </summary>
    /// <param name="observation">The safe lifecycle observation to publish.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the observation is null.
    /// </exception>
    void Publish(VaultStartupObservation observation);
}
