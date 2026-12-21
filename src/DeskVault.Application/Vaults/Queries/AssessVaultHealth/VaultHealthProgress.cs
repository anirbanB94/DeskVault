namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Describes the current stage of a read-only vault-health assessment.
/// </summary>
/// <remarks>
/// This contract contains only safe operation metadata. It does not expose
/// findings, provider details, document identities, paths, credentials,
/// protected key material, or arbitrary diagnostic text.
///
/// Source-assessment stages are read-only and support user-requested
/// cancellation. The final synchronous aggregation stage does not support
/// user-requested cancellation.
/// The progress contract does not provide document counts or estimated
/// completion percentages.
/// </remarks>
public sealed record VaultHealthProgress
{
    /// <summary>
    /// Initializes a progress notification for a health-assessment stage.
    /// </summary>
    /// <param name="stage">The actual assessment stage being reported.</param>
    /// <param name="canCancel">
    /// Whether user-requested cancellation is supported during the reported stage.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the supplied stage is not a defined progress stage.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the cancellation capability does not match the stage.
    /// </exception>
    public VaultHealthProgress(
        VaultHealthProgressStage stage,
        bool canCancel)
    {
        if (!Enum.IsDefined(stage))
        {
            throw new ArgumentOutOfRangeException(
                nameof(stage),
                stage,
                "The supplied vault-health progress stage is not supported.");
        }

        bool expectedCanCancel =
            stage != VaultHealthProgressStage.FinalizingAssessment;

        if (canCancel != expectedCanCancel)
        {
            throw new ArgumentException(
                "The cancellation capability does not match the supplied assessment stage.",
                nameof(canCancel));
        }

        Stage = stage;
        CanCancel = canCancel;
    }

    /// <summary>
    /// Gets the actual health-assessment stage currently being executed.
    /// </summary>
    public VaultHealthProgressStage Stage { get; }

    /// <summary>
    /// Gets whether the current stage accepts user-requested cancellation.
    /// </summary>
    public bool CanCancel { get; }
}