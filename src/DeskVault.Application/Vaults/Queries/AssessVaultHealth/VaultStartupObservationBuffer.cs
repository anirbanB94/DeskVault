using DeskVault.Application.Interfaces;

namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Stores a bounded, process-local sequence of safe vault startup observations.
/// </summary>
/// <remarks>
/// The buffer is intended to be registered as one Application singleton and
/// shared through the publisher and reader interfaces.
///
/// Publication and snapshot creation are thread-safe. When the fixed capacity
/// is reached, the oldest observation is discarded so the most recent
/// lifecycle outcomes remain available. Reading does not drain the buffer.
///
/// The implementation has no persistence, event dispatch, background worker,
/// timer, or lifecycle-state ownership.
/// </remarks>
public sealed class VaultStartupObservationBuffer
    : IVaultStartupObservationPublisher,
      IVaultStartupObservationReader
{
    /// <summary>
    /// Gets the maximum number of startup observations retained by one buffer.
    /// </summary>
    public const int MaximumObservationCount = 32;

    private readonly Lock _syncRoot = new();

    private readonly Queue<VaultStartupObservation> _observations = new();

    /// <inheritdoc />
    public void Publish(VaultStartupObservation observation)
    {
        ArgumentNullException.ThrowIfNull(observation);

        lock (_syncRoot)
        {
            // Keep the buffer bounded while preserving the most recent outcomes.
            if (_observations.Count >= MaximumObservationCount)
            {
                _observations.Dequeue();
            }

            _observations.Enqueue(observation);
        }
    }

    /// <inheritdoc />
    public IReadOnlyList<VaultStartupObservation> ReadAll()
    {
        lock (_syncRoot)
        {
            // Return a defensive read-only snapshot; callers cannot mutate
            // the retained queue or observe later publications through this copy.
            VaultStartupObservation[] snapshot =
                [.. _observations];

            return Array.AsReadOnly(snapshot);
        }
    }
}
