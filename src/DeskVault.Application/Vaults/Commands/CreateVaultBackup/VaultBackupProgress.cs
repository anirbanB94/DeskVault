namespace DeskVault.Application.Vaults.Commands.CreateVaultBackup;

/// <summary>
/// Describes the current stage of an encrypted vault-backup operation.
/// </summary>
/// <remarks>
/// The progress contract contains only safe operation metadata.
/// It must not expose document content, encryption key material,
/// protected key blobs, manifests or filesystem paths.
/// </remarks>
public sealed record VaultBackupProgress
{
    /// <summary>
    /// Initializes a progress notification for a backup operation.
    /// </summary>
    /// <param name="stage">
    /// The meaningful backup stage being reported.
    /// </param>
    /// <param name="canCancel">
    /// Whether the operation currently accepts user-requested cancellation
    /// at a supported safe boundary.
    /// </param>
    /// <param name="completedDocuments">The number of completely captured document artifacts, or null outside document capture.</param>
    /// <param name="totalDocuments">The total number of document artifacts in the snapshot, or null outside document capture.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="stage"/> is not a defined progress stage.
    /// </exception>
    public VaultBackupProgress(
        VaultBackupProgressStage stage,
        bool canCancel,
        int? completedDocuments = null,
        int? totalDocuments = null)
    {
        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(
                nameof(stage),
                stage,
                "The supplied backup progress stage is not supported.");
        }

        // Keep document counts as an all-or-nothing pair so progress consumers cannot interpret a partial inventory.
        if (completedDocuments.HasValue != totalDocuments.HasValue)
        {
            throw new ArgumentException(
                "Completed and total document counts must be supplied together.",
                nameof(totalDocuments));
        }

        if (completedDocuments is int completed && totalDocuments is int total)
        {
            if (completed < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(completedDocuments));
            }

            if (total < 0)
            {
                throw new ArgumentOutOfRangeException(nameof(totalDocuments));
            }

            if (completed > total)
            {
                throw new ArgumentOutOfRangeException(nameof(completedDocuments));
            }

            // Only the document-capture stage owns completed-artifact counts; all other stages remain indeterminate.
            if (stage != VaultBackupProgressStage.CapturingDocuments)
            {
                throw new ArgumentException(
                    "Document counts are valid only while encrypted document artifacts are being captured.",
                    nameof(stage));
            }
        }

        Stage = stage;
        CanCancel = canCancel;
        CompletedDocuments = completedDocuments;
        TotalDocuments = totalDocuments;
    }

    /// <summary>
    /// Gets the current backup operation stage.
    /// </summary>
    public VaultBackupProgressStage Stage { get; }

    /// <summary>
    /// Gets whether user-requested cancellation is currently supported.
    /// </summary>
    public bool CanCancel { get; }

    /// <summary>
    /// Gets the number of encrypted document artifacts completely captured,
    /// when the current stage reports document-level progress.
    /// </summary>
    public int? CompletedDocuments { get; }

    /// <summary>
    /// Gets the total number of encrypted document artifacts in the snapshot,
    /// when the current stage reports document-level progress.
    /// </summary>
    public int? TotalDocuments { get; }
}
