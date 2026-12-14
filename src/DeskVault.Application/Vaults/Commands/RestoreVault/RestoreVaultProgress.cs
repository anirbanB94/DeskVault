namespace DeskVault.Application.Vaults.Commands.RestoreVault;

/// <summary>
/// Describes the current stage of a vault-restore operation.
/// </summary>
/// <remarks>
/// The progress contract contains only safe operation metadata.
/// It must not expose document content, encryption key material,
/// protected key blobs, restore-journal contents or filesystem paths.
/// </remarks>
public sealed record RestoreVaultProgress
{
    /// <summary>
    /// Initializes a progress notification for a restore operation.
    /// </summary>
    /// <param name="stage">
    /// The meaningful restore stage being reported.
    /// </param>
    /// <param name="canCancel">
    /// Whether the operation currently accepts user-requested cancellation
    /// at a supported safe boundary.
    /// </param>
    /// <param name="completedDocuments">The number of encrypted document artifacts successfully verified, or null outside document verification.</param>
    /// <param name="totalDocuments">The total number of encrypted document artifacts being verified, or null outside document verification.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when <paramref name="stage"/> is not a defined progress stage.
    /// </exception>
    public RestoreVaultProgress(
        RestoreVaultProgressStage stage,
        bool canCancel,
        int? completedDocuments = null,
        int? totalDocuments = null)
    {
        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(
                nameof(stage),
                stage,
                "The supplied restore progress stage is not supported.");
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

            // Only backup verification owns document counts; recovery, promotion, and commit stages remain indeterminate.
            if (stage != RestoreVaultProgressStage.ValidatingBackup)
            {
                throw new ArgumentException(
                    "Document counts are valid only while encrypted backup artifacts are being verified.",
                    nameof(stage));
            }
        }

        Stage = stage;
        CanCancel = canCancel;
        CompletedDocuments = completedDocuments;
        TotalDocuments = totalDocuments;
    }

    /// <summary>
    /// Gets the current restore operation stage.
    /// </summary>
    public RestoreVaultProgressStage Stage { get; }

    /// <summary>
    /// Gets whether user-requested cancellation is currently supported.
    /// </summary>
    public bool CanCancel { get; }

    /// <summary>
    /// Gets the number of encrypted document artifacts successfully verified,
    /// when the current stage reports document-level progress.
    /// </summary>
    public int? CompletedDocuments { get; }

    /// <summary>
    /// Gets the total number of encrypted document artifacts being verified,
    /// when the current stage reports document-level progress.
    /// </summary>
    public int? TotalDocuments { get; }
}
