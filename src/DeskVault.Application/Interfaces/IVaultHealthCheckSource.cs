using DeskVault.Application.Vaults.Queries.AssessVaultHealth;

namespace DeskVault.Application.Interfaces;

/// <summary>
/// Defines an Application-facing source of vault-health evidence.
/// </summary>
/// <remarks>
/// Implementations inspect only the responsibility owned by their authoritative
/// subsystem and return controlled findings with an explicit completion outcome.
/// Implementations must not perform repair, cleanup or lifecycle-state mutation.
/// This contract is independent of Infrastructure and presentation technologies.
/// </remarks>
public interface IVaultHealthCheckSource
{
    /// <summary>
    /// Gets the stable identity of the health-check source.
    /// </summary>
    VaultHealthSourceId SourceId { get; }

    /// <summary>
    /// Assesses the health evidence owned by this source.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token used to cancel this source assessment.
    /// </param>
    /// <returns>
    /// The source identity, completion outcome and findings established by the check.
    /// </returns>
    /// <remarks>
    /// The returned result must identify the same source as <see cref="SourceId"/>.
    /// An incomplete result may still contain verified findings. Cancellation is
    /// not a source-completion outcome and must propagate as cancellation.
    /// </remarks>
    /// <exception cref="OperationCanceledException">
    /// Thrown when the assessment is cancelled. Cancellation must not be converted
    /// into a completed or incomplete source result.
    /// </exception>
    Task<VaultHealthSourceResult> AssessAsync(
        CancellationToken cancellationToken = default);
}
