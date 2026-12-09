namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Identifies one candidate directory created while staging a validated
/// backup for a restore operation.
/// </summary>
/// <remarks>
/// The record is persisted inside the candidate directory before its
/// component directories and component files are created. It contains
/// identifiers and a UTC creation timestamp only; it never contains
/// filesystem paths, encryption keys or document content.
/// </remarks>
internal sealed record VaultRestoreCandidateStagingOwnershipRecord
{
    /// <summary>
    /// Gets the current candidate-ownership record format version.
    /// </summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>
    /// Gets the fixed name of the candidate-ownership record.
    /// </summary>
    public const string OwnershipFileName =
        ".deskvault-candidate-ownership.json";

    /// <summary>
    /// Gets the fixed same-directory temporary name used before atomic
    /// publication of the candidate-ownership record.
    /// </summary>
    public const string TemporaryOwnershipFileName =
        ".deskvault-candidate-ownership.json.tmp";

    /// <summary>
    /// Gets the record format version.
    /// </summary>
    public int FormatVersion { get; init; } =
        CurrentFormatVersion;

    /// <summary>
    /// Gets the identity reserved for the candidate directory.
    /// </summary>
    public Guid CandidateDirectoryId { get; init; }

    /// <summary>
    /// Gets the identity of the source backup being staged.
    /// </summary>
    public Guid BackupId { get; init; }

    /// <summary>
    /// Gets the UTC time when candidate staging ownership was established.
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>
    /// Creates and validates a candidate-ownership record.
    /// </summary>
    public static VaultRestoreCandidateStagingOwnershipRecord Create(
        Guid candidateDirectoryId,
        Guid backupId,
        DateTimeOffset createdAtUtc)
    {
        if (candidateDirectoryId == Guid.Empty)
        {
            throw new ArgumentException(
                "A candidate-ownership record requires a non-empty candidate directory identity.",
                nameof(candidateDirectoryId));
        }

        if (backupId == Guid.Empty)
        {
            throw new ArgumentException(
                "A candidate-ownership record requires a non-empty source backup identity.",
                nameof(backupId));
        }

        var record =
            new VaultRestoreCandidateStagingOwnershipRecord
            {
                FormatVersion =
                    CurrentFormatVersion,

                CandidateDirectoryId =
                    candidateDirectoryId,

                BackupId =
                    backupId,

                CreatedAtUtc =
                    createdAtUtc
            };

        record.Validate();

        return record;
    }

    /// <summary>
    /// Validates the format version, identities and UTC creation timestamp.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The record contains unsupported or inconsistent state.
    /// </exception>
    public void Validate()
    {
        if (FormatVersion != CurrentFormatVersion)
        {
            throw new InvalidDataException(
                "The candidate-ownership record format version is unsupported.");
        }

        if (CandidateDirectoryId == Guid.Empty ||
            BackupId == Guid.Empty)
        {
            throw new InvalidDataException(
                "The candidate-ownership record contains an empty identity.");
        }

        if (CreatedAtUtc == default ||
            CreatedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new InvalidDataException(
                "The candidate-ownership record timestamp must be a non-default UTC value.");
        }
    }
}