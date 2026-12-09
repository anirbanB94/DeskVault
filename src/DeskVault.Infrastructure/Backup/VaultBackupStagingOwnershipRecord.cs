namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Describes the durable ownership state of one backup staging directory.
/// </summary>
/// <remarks>
/// The record contains only non-secret backup metadata. It deliberately
/// contains no filesystem paths, key material, credentials or document content.
///
/// The document inventory is persisted only after the encrypted database
/// snapshot has been completed and before document-artifact capture begins.
/// This allows recovery to distinguish an uncaptured inventory from a
/// successfully captured inventory containing zero documents.
/// </remarks>
internal sealed record VaultBackupStagingOwnershipRecord
{
    /// <summary>
    /// Gets the current staging-ownership record format version.
    /// </summary>
    public const int CurrentFormatVersion = 1;

    /// <summary>
    /// Gets the fixed name of the durable staging-ownership record.
    /// </summary>
    public const string OwnershipFileName =
        ".deskvault-staging-ownership.json";

    /// <summary>
    /// Gets the fixed name of the temporary atomic-replacement file.
    /// </summary>
    public const string TemporaryOwnershipFileName =
        ".deskvault-staging-ownership.tmp";
    /// <summary>
    /// Gets the serialized record format version.
    /// </summary>
    public int FormatVersion { get; init; } =
        CurrentFormatVersion;

    /// <summary>
    /// Gets the identity reserved for the backup staging operation.
    /// </summary>
    public Guid BackupId { get; init; }

    /// <summary>
    /// Gets the UTC time at which the backup staging operation was created.
    /// </summary>
    public DateTimeOffset CreatedAtUtc { get; init; }

    /// <summary>
    /// Gets whether the document inventory has been durably captured.
    /// </summary>
    public bool DocumentInventoryCaptured { get; init; }

    /// <summary>
    /// Gets the sorted document identities included in the backup snapshot.
    /// An empty collection is valid when the inventory has been captured.
    /// </summary>
    public IReadOnlyList<Guid> DocumentIds { get; init; } =
        [];

    /// <summary>
    /// Creates the initial ownership record before backup components are written.
    /// </summary>
    public static VaultBackupStagingOwnershipRecord Create(
        Guid backupId,
        DateTimeOffset createdAtUtc)
    {
        var record =
            new VaultBackupStagingOwnershipRecord
            {
                FormatVersion =
                    CurrentFormatVersion,

                BackupId =
                    backupId,

                CreatedAtUtc =
                    createdAtUtc,

                DocumentInventoryCaptured =
                    false,

                DocumentIds =
                    []
            };

        record.Validate();

        return record;
    }

    /// <summary>
    /// Returns the ownership record with the completed document inventory.
    /// </summary>
    /// <remarks>
    /// The input order is normalized so the persisted inventory is deterministic.
    /// Duplicate or empty identities are rejected rather than silently removed.
    /// </remarks>
    public VaultBackupStagingOwnershipRecord WithDocumentInventory(
        IReadOnlyCollection<Guid> documentIds)
    {
        ArgumentNullException.ThrowIfNull(documentIds);

        Validate();

        if (DocumentInventoryCaptured)
        {
            throw new InvalidOperationException(
                "The backup document inventory has already been captured.");
        }

        Guid[] sortedDocumentIds =
            [.. documentIds.OrderBy(documentId => documentId)];

        var uniqueDocumentIds =
            new HashSet<Guid>();

        foreach (Guid documentId in sortedDocumentIds)
        {
            if (documentId == Guid.Empty ||
                !uniqueDocumentIds.Add(documentId))
            {
                throw new InvalidDataException(
                    "The backup document inventory contains an empty or duplicate identity.");
            }
        }

        var updatedRecord =
            this with
            {
                DocumentInventoryCaptured =
                    true,

                DocumentIds =
                    Array.AsReadOnly(sortedDocumentIds)
            };

        updatedRecord.Validate();

        return updatedRecord;
    }

    /// <summary>
    /// Validates the format, identity, timestamp and inventory invariants.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The record contains unsupported or inconsistent state.
    /// </exception>
    public void Validate()
    {
        if (FormatVersion != CurrentFormatVersion)
        {
            throw new InvalidDataException(
                "The backup staging-ownership record format version is unsupported.");
        }

        if (BackupId == Guid.Empty)
        {
            throw new InvalidDataException(
                "The backup staging-ownership record contains an empty backup identity.");
        }

        if (CreatedAtUtc.Offset != TimeSpan.Zero)
        {
            throw new InvalidDataException(
                "The backup staging-ownership timestamp must use UTC.");
        }

        if (DocumentIds is null)
        {
            throw new InvalidDataException(
                "The backup staging-ownership record has no document inventory collection.");
        }

        if (!DocumentInventoryCaptured &&
            DocumentIds.Count != 0)
        {
            throw new InvalidDataException(
                "An uncaptured backup document inventory cannot contain document identities.");
        }

        var uniqueDocumentIds =
            new HashSet<Guid>();

        Guid? previousDocumentId = null;

        foreach (Guid documentId in DocumentIds)
        {
            if (documentId == Guid.Empty ||
                !uniqueDocumentIds.Add(documentId))
            {
                throw new InvalidDataException(
                    "The backup document inventory contains an empty or duplicate identity.");
            }

            if (previousDocumentId.HasValue &&
                previousDocumentId.Value.CompareTo(documentId) >= 0)
            {
                throw new InvalidDataException(
                    "The backup document inventory is not in strictly ascending identity order.");
            }

            previousDocumentId = documentId;
        }
    }
}
