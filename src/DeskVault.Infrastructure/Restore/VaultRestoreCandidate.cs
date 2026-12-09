using DeskVault.Infrastructure.Backup;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Represents a fully staged and validated vault candidate that has not yet
/// been promoted to the canonical vault.
/// </summary>
/// <remarks>
/// The candidate contains encrypted vault components, a migrated candidate
/// database and its post-migration SHA-256 fingerprint. It does not contain
/// plaintext document keys or database keys.
/// </remarks>
public sealed record VaultRestoreCandidate
{
    /// <summary>
    /// Initializes a new instance of the candidate.
    /// </summary>
    internal VaultRestoreCandidate(
        string candidateDirectory,
        VaultBackupManifest manifest,
        string databaseSha256,
        VaultRestoreCandidateStagingOwnership? stagingOwnership = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateDirectory);
        ArgumentNullException.ThrowIfNull(manifest);
        ArgumentException.ThrowIfNullOrWhiteSpace(databaseSha256);

        if (!VaultRestoreDatabaseFingerprint.IsValidSha256(databaseSha256))
        {
            throw new ArgumentException(
                "The candidate database fingerprint must be a valid SHA-256 digest.",
                nameof(databaseSha256));
        }

        CandidateDirectory = Path.GetFullPath(candidateDirectory);

        DatabasePath = Path.Combine(
            CandidateDirectory,
            "Database",
            "DeskVault.db");

        DocumentsDirectory = Path.Combine(
            CandidateDirectory,
            "Documents");

        SecurityDirectory = Path.Combine(
            CandidateDirectory,
            "Security");

        Manifest = manifest;
        DatabaseSha256 = databaseSha256.ToUpperInvariant();
        StagingOwnership = stagingOwnership;
    }

    /// <summary>
    /// Gets the internal filesystem ownership receipt created by candidate staging.
    /// Rehydrated candidates do not receive a staging ownership receipt.
    /// </summary>
    internal VaultRestoreCandidateStagingOwnership? StagingOwnership { get; }

    /// <summary>
    /// Gets the isolated candidate root directory.
    /// </summary>
    public string CandidateDirectory { get; }

    /// <summary>
    /// Gets the migrated candidate database path.
    /// </summary>
    public string DatabasePath { get; }

    /// <summary>
    /// Gets the encrypted document artifact directory.
    /// </summary>
    public string DocumentsDirectory { get; }

    /// <summary>
    /// Gets the protected key artifact directory.
    /// </summary>
    public string SecurityDirectory { get; }

    /// <summary>
    /// Gets the validated backup manifest.
    /// </summary>
    public VaultBackupManifest Manifest { get; }

    /// <summary>
    /// Gets the SHA-256 fingerprint of the migrated candidate database.
    /// </summary>
    /// <remarks>
    /// This is calculated after candidate migrations and backfills. It is
    /// distinct from the original database snapshot digest in the manifest.
    /// </remarks>
    public string DatabaseSha256 { get; }
}

/// <summary>
/// Records the exact filesystem entries created by one successful candidate-staging
/// invocation so a later preparation failure can safely discard that candidate.
/// </summary>
internal sealed class VaultRestoreCandidateStagingOwnership
{
    /// <summary>
    /// Initializes an immutable ownership receipt for one staged candidate.
    /// </summary>
    /// <param name="candidateDirectory">The candidate directory created by staging.</param>
    /// <param name="restoreStagingRoot">The shared restore staging parent.</param>
    /// <param name="ownedFiles">The exact files created by the staging invocation.</param>
    /// <param name="ownedDirectories">The exact directories created by the staging invocation.</param>
    /// <param name="restoreStagingRootCreated">
    /// Whether this invocation exclusively created the shared staging parent.
    /// </param>
    internal VaultRestoreCandidateStagingOwnership(
        string candidateDirectory,
        string restoreStagingRoot,
        IEnumerable<string> ownedFiles,
        IEnumerable<string> ownedDirectories,
        bool restoreStagingRootCreated)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(restoreStagingRoot);
        ArgumentNullException.ThrowIfNull(ownedFiles);
        ArgumentNullException.ThrowIfNull(ownedDirectories);

        CandidateDirectory =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(candidateDirectory));

        RestoreStagingRoot =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(restoreStagingRoot));

        string? candidateParent =
            Path.GetDirectoryName(CandidateDirectory);

        if (!string.Equals(
                candidateParent,
                RestoreStagingRoot,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "A staged candidate must be a direct child of its restore staging root.",
                nameof(candidateDirectory));
        }

        OwnedFiles =
            Array.AsReadOnly(
                ownedFiles
                    .Select(path => Path.GetFullPath(path))
                    .ToArray());

        OwnedDirectories =
            Array.AsReadOnly(
                ownedDirectories
                    .Select(path => Path.GetFullPath(path))
                    .ToArray());

        RestoreStagingRootCreated =
            restoreStagingRootCreated;
    }

    /// <summary>
    /// Gets the exact candidate directory created by staging.
    /// </summary>
    internal string CandidateDirectory { get; }

    /// <summary>
    /// Gets the shared staging parent containing the candidate.
    /// </summary>
    internal string RestoreStagingRoot { get; }

    /// <summary>
    /// Gets the immutable list of files created by the staging invocation.
    /// </summary>
    internal IReadOnlyList<string> OwnedFiles { get; }

    /// <summary>
    /// Gets the immutable list of directories created by the staging invocation.
    /// </summary>
    internal IReadOnlyList<string> OwnedDirectories { get; }

    /// <summary>
    /// Gets whether the staging invocation exclusively created the shared parent.
    /// </summary>
    internal bool RestoreStagingRootCreated { get; }
}
