namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Identifies a restore operation whose candidate preparation has started
/// but whose complete Prepared journal has not yet become authoritative.
/// </summary>
/// <remarks>
/// The intent is published before restore-owned candidate or rollback
/// artifacts are created. It contains only non-secret identifiers and the
/// canonical database fingerprint captured before preparation begins.
///
/// It deliberately contains no filesystem paths, encryption keys,
/// protected key bytes, credentials or document content. Paths are derived
/// from the operation and candidate identifiers during recovery.
/// </remarks>
internal sealed record VaultRestorePreparationIntent
{
    /// <summary>
    /// Gets the current preparation-intent format version.
    /// </summary>
    public const int CurrentFormatVersion = 2;

    /// <summary>
    /// Gets the preparation-intent format version.
    /// </summary>
    public int FormatVersion { get; init; } =
        CurrentFormatVersion;

    /// <summary>
    /// Gets the identity assigned to this restore operation.
    /// </summary>
    public Guid OperationId { get; init; }

    /// <summary>
    /// Gets the staging-directory identity reserved for the requested backup.
    /// </summary>
    public Guid RequestedCandidateDirectoryId { get; init; }

    /// <summary>
    /// Gets the staging-directory identity reserved for the previous vault.
    /// </summary>
    public Guid PreviousCandidateDirectoryId { get; init; }

    /// <summary>
    /// Gets the backup identity reserved for the previous-state rollback backup.
    /// </summary>
    public Guid PreviousBackupId { get; init; }

    /// <summary>
    /// Gets the SHA-256 fingerprint of the canonical database captured
    /// before restore preparation creates any candidate artifacts.
    /// </summary>
    public string CanonicalDatabaseSha256 { get; init; } =
        string.Empty;

    /// <summary>
    /// Gets the UTC time when the preparation intent was created.
    /// This value is diagnostic metadata and is not an authority decision.
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>
    /// Creates and validates the initial durable preparation intent.
    /// </summary>
    public static VaultRestorePreparationIntent Create(
        Guid operationId,
        Guid requestedCandidateDirectoryId,
        Guid previousCandidateDirectoryId,
        Guid previousBackupId,
        string canonicalDatabaseSha256,
        DateTimeOffset createdAtUtc)
    {
        var intent =
            new VaultRestorePreparationIntent
            {
                FormatVersion =
                    CurrentFormatVersion,

                OperationId =
                    operationId,

                RequestedCandidateDirectoryId =
                    requestedCandidateDirectoryId,

                PreviousCandidateDirectoryId =
                    previousCandidateDirectoryId,

                PreviousBackupId =
                    previousBackupId,

                CanonicalDatabaseSha256 =
                    canonicalDatabaseSha256,

                CreatedAtUtc =
                    createdAtUtc
            };

        intent.Validate();

        return intent;
    }

    /// <summary>
    /// Validates the supported format, unique identities, database
    /// fingerprint and UTC timestamp.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The intent contains unsupported or inconsistent state.
    /// </exception>
    public void Validate()
    {
        if (FormatVersion != CurrentFormatVersion)
        {
            throw new InvalidDataException(
                "The restore preparation-intent format version is unsupported.");
        }

        if (OperationId == Guid.Empty ||
            RequestedCandidateDirectoryId == Guid.Empty ||
            PreviousCandidateDirectoryId == Guid.Empty ||
            PreviousBackupId == Guid.Empty)
        {
            throw new InvalidDataException(
                "The restore preparation intent contains an empty identity.");
        }

        var identifiers = new HashSet<Guid>
        {
            OperationId,
            RequestedCandidateDirectoryId,
            PreviousCandidateDirectoryId,
            PreviousBackupId
        };

        if (identifiers.Count != 4)
        {
            throw new InvalidDataException(
                "Restore preparation-intent identifiers must be unique.");
        }

        if (!VaultRestoreDatabaseFingerprint.IsValidSha256(
                CanonicalDatabaseSha256))
        {
            throw new InvalidDataException(
                "The restore preparation intent contains an invalid canonical database fingerprint.");
        }

        if (CreatedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new InvalidDataException(
                "The restore preparation-intent timestamp must use UTC.");
        }
    }
}