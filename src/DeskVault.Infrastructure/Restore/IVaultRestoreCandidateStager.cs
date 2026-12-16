using DeskVault.Application.Vaults.Commands.RestoreVault;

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
    /// Stages a backup using the supplied deterministic candidate identity
    /// while reporting meaningful restore-stage progress.
    /// </summary>
    /// <param name="backupDirectory">
    /// The path to a legacy directory-backed backup set or a .dvaultbackup package file.
    /// </param>
    /// <param name="candidateDirectoryId">
    /// The non-empty identity used to derive the isolated candidate directory.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel supported candidate-staging operations.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe restore-stage notifications.
    /// </param>
    /// <returns>
    /// A verified, non-authoritative restore candidate.
    /// </returns>
    Task<VaultRestoreCandidate> StageAsync(
        string backupDirectory,
        Guid candidateDirectoryId,
        CancellationToken cancellationToken,
        IProgress<RestoreVaultProgress>? progress);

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
