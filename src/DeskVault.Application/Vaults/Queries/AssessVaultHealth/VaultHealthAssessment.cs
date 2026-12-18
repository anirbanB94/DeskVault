namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Represents the immutable aggregate outcome of a vault-health assessment.
/// </summary>
/// <remarks>
/// The assessment preserves the independently reported result of every
/// available source, all findings established by those sources, and the
/// required sources that remain incomplete or unavailable.
///
/// Overall health state and assessment completeness are independent.
/// A verified warning or unsafe finding remains authoritative even when
/// another required source is incomplete.
///
/// The assessment contains only controlled contract values and stable
/// identifiers. It does not contain protected document data, filesystem
/// paths, raw exception details, or arbitrary provider messages.
/// </remarks>
public sealed class VaultHealthAssessment
{
    /// <summary>
    /// Initializes an assessment with the values calculated by the
    /// deterministic vault-health assessment aggregator.
    /// </summary>
    /// <param name="state">The overall health state.</param>
    /// <param name="completeness">Whether all required source checks completed.</param>
    /// <param name="recommendedAction">The aggregate controlled user guidance.</param>
    /// <param name="sourceResults">The available source results.</param>
    /// <param name="findings">All findings retained by the assessment.</param>
    /// <param name="incompleteSourceIds">
    /// Required sources that were incomplete or did not provide a result.
    /// </param>
    /// <param name="startupObservations">
    /// The controlled startup lifecycle observations captured separately from health findings.
    /// </param>
    internal VaultHealthAssessment(
        VaultHealthState state,
        VaultHealthAssessmentCompleteness completeness,
        VaultHealthRecommendedAction recommendedAction,
        IEnumerable<VaultHealthSourceResult> sourceResults,
        IEnumerable<VaultHealthFinding> findings,
        IEnumerable<VaultHealthSourceId> incompleteSourceIds,
        IEnumerable<VaultStartupObservation> startupObservations)
    {
        State = ValidateDefinedValue(state, nameof(state));
        Completeness = ValidateDefinedValue(completeness, nameof(completeness));
        RecommendedAction = ValidateDefinedValue(
            recommendedAction,
            nameof(recommendedAction));

        ArgumentNullException.ThrowIfNull(sourceResults);
        ArgumentNullException.ThrowIfNull(findings);
        ArgumentNullException.ThrowIfNull(incompleteSourceIds);
        ArgumentNullException.ThrowIfNull(startupObservations);

        VaultHealthSourceResult[] sourceResultsSnapshot =
            [.. sourceResults];

        VaultHealthFinding[] findingsSnapshot =
            [.. findings];

        VaultHealthSourceId[] incompleteSourceIdsSnapshot =
            [.. incompleteSourceIds];

        VaultStartupObservation[] startupObservationsSnapshot =
            [.. startupObservations];

        if (sourceResultsSnapshot.Any(static result => result is null))
        {
            throw new ArgumentException(
                "Source results cannot contain null entries.",
                nameof(sourceResults));
        }

        if (findingsSnapshot.Any(static finding => finding is null))
        {
            throw new ArgumentException(
                "Findings cannot contain null entries.",
                nameof(findings));
        }

        if (startupObservationsSnapshot.Any(static observation => observation is null))
        {
            throw new ArgumentException(
                "Startup observations cannot contain null entries.",
                nameof(startupObservations));
        }

        foreach (VaultHealthSourceId sourceId in incompleteSourceIdsSnapshot)
        {
            ValidateDefinedValue(sourceId, nameof(incompleteSourceIds));
        }

        SourceResults = Array.AsReadOnly(sourceResultsSnapshot);
        Findings = Array.AsReadOnly(findingsSnapshot);
        IncompleteSourceIds = Array.AsReadOnly(incompleteSourceIdsSnapshot);
        StartupObservations = Array.AsReadOnly(startupObservationsSnapshot);
    }

    /// <summary>
    /// Gets the overall vault-health state calculated from the available evidence.
    /// </summary>
    public VaultHealthState State { get; }

    /// <summary>
    /// Gets whether every required health-check source completed reliably.
    /// </summary>
    public VaultHealthAssessmentCompleteness Completeness { get; }

    /// <summary>
    /// Gets the aggregate controlled guidance for continued vault use.
    /// </summary>
    public VaultHealthRecommendedAction RecommendedAction { get; }

    /// <summary>
    /// Gets the immutable, deterministically ordered results reported by available sources.
    /// </summary>
    public IReadOnlyList<VaultHealthSourceResult> SourceResults { get; }

    /// <summary>
    /// Gets all findings retained by the aggregate assessment.
    /// </summary>
    public IReadOnlyList<VaultHealthFinding> Findings { get; }

    /// <summary>
    /// Gets the required source identifiers that were incomplete or unavailable.
    /// </summary>
    public IReadOnlyList<VaultHealthSourceId> IncompleteSourceIds { get; }

    /// <summary>
    /// Gets the immutable startup lifecycle observations captured for this assessment.
    /// </summary>
    /// <remarks>
    /// These observations remain separate from health findings and do not affect
    /// aggregate state, completeness, or recommended action.
    /// </remarks>
    public IReadOnlyList<VaultStartupObservation> StartupObservations { get; }

    /// <summary>
    /// Ensures an aggregate contract enumeration contains a defined member.
    /// </summary>
    /// <typeparam name="TEnum">The enumeration type to validate.</typeparam>
    /// <param name="value">The enumeration value to validate.</param>
    /// <param name="parameterName">The parameter name associated with the value.</param>
    /// <returns>The validated enumeration value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the supplied value is not a defined enumeration member.
    /// </exception>
    private static TEnum ValidateDefinedValue<TEnum>(
        TEnum value,
        string parameterName)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                value,
                "The value must be a defined contract enumeration member.");
        }

        return value;
    }
}
