namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Defines the capability for staging a validated backup into a uniquely
/// identified, isolated restore candidate directory.
/// </summary>
public interface IVaultRestoreCandidateStager
{
    /// <summary>
    /// Stages a backup using the supplied deterministic candidate identity.
    /// </summary>
    Task<VaultRestoreCandidate> StageAsync(
        string backupDirectory,
        Guid candidateDirectoryId,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Attempts to remove a candidate whose staging ownership was transferred
    /// by this stager.
    /// </summary>
    /// <param name="candidate">
    /// The successfully staged candidate to discard.
    /// </param>
    /// <returns>
    /// True when all operation-owned candidate entries were safely removed;
    /// otherwise false. Candidates without staging ownership cannot be discarded.
    /// </returns>
    bool TryDiscard(VaultRestoreCandidate candidate);
}
