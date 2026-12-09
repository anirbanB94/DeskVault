namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Holds the validated candidates, durable journal and exclusive maintenance
/// ownership for a prepared restore operation.
/// </summary>
/// <remarks>
/// The operation remains protected by its exclusive maintenance lease until
/// the caller completes promotion, verification, rollback or recovery-required
/// handling and disposes this object.
///
/// Candidate directories and the previous-state backup are intentionally
/// preserved. They are required for rollback and restart recovery.
/// </remarks>
internal sealed class VaultRestorePreparedOperation : IAsyncDisposable
{
    private IAsyncDisposable? _maintenanceLease;

    public VaultRestorePreparedOperation(
        VaultRestoreJournal journal,
        VaultRestoreOperationPaths paths,
        VaultRestoreCandidate requestedCandidate,
        VaultRestoreCandidate previousCandidate,
        IAsyncDisposable maintenanceLease)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(paths);
        ArgumentNullException.ThrowIfNull(requestedCandidate);
        ArgumentNullException.ThrowIfNull(previousCandidate);
        ArgumentNullException.ThrowIfNull(maintenanceLease);

        Journal = journal;
        Paths = paths;
        RequestedCandidate = requestedCandidate;
        PreviousCandidate = previousCandidate;
        _maintenanceLease = maintenanceLease;
    }

    public VaultRestoreJournal Journal { get; }

    public VaultRestoreOperationPaths Paths { get; }

    public VaultRestoreCandidate RequestedCandidate { get; }

    public VaultRestoreCandidate PreviousCandidate { get; }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        IAsyncDisposable? lease =
            Interlocked.Exchange(
                ref _maintenanceLease,
                null);

        if (lease is not null)
        {
            await lease.DisposeAsync().ConfigureAwait(false);
        }
    }
}
