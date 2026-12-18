namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Calculates a deterministic aggregate vault-health assessment from source results.
/// </summary>
/// <remarks>
/// All four currently defined health-check source identifiers are required:
/// database integrity, document-artifact reconciliation, migration lifecycle,
/// and restore lifecycle.
///
/// Verified unsafe findings take precedence over verified warnings.
/// Verified warnings take precedence over incomplete checks and unverified findings.
/// Unverified findings are retained but never establish confirmed unsafe corruption.
///
/// Assessment completeness is calculated independently from overall health state.
/// Explicit finding guidance is preserved, while incomplete checks and unverified
/// findings establish a minimum ContinueWithCaution recommendation.
///
/// This aggregator performs no source invocation, persistence, repair, cleanup,
/// lifecycle mutation, logging, or presentation work.
/// </remarks>
public static class VaultHealthAssessmentAggregator
{
    /// <summary>
    /// Defines the required health-check source identifiers in deterministic assessment order.
    /// </summary>
    private static readonly IReadOnlyList<VaultHealthSourceId> RequiredSourceIds =
        Array.AsReadOnly<VaultHealthSourceId>(
        [
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceId.DocumentArtifactReconciliation,
            VaultHealthSourceId.MigrationLifecycle,
            VaultHealthSourceId.RestoreLifecycle
        ]);

    /// <summary>
    /// Aggregates the reported results into one immutable vault-health assessment.
    /// </summary>
    /// <param name="sourceResults">
    /// The results reported by available health-check sources.
    /// A required source may be absent or report an incomplete result.
    /// </param>
    /// <returns>
    /// The deterministic aggregate state, completeness, guidance, source results,
    /// retained findings, and identifiers of incomplete or unavailable sources.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the source-results collection is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the collection contains null entries, duplicate source results,
    /// or a source identity not included in the required source contract.
    /// </exception>
    public static VaultHealthAssessment Aggregate(
        IEnumerable<VaultHealthSourceResult> sourceResults)
    {
        return Aggregate(
            sourceResults,
            []);
    }

    /// <summary>
    /// Aggregates source results and attaches startup observations separately
    /// without using those observations to calculate health precedence.
    /// </summary>
    /// <param name="sourceResults">The results reported by available health-check sources.</param>
    /// <param name="startupObservations">The controlled process-local startup observations.</param>
    /// <returns>The immutable aggregate assessment with separate startup observations.</returns>
    /// <exception cref="ArgumentNullException">Thrown when either collection is null.</exception>
    public static VaultHealthAssessment Aggregate(
        IEnumerable<VaultHealthSourceResult> sourceResults,
        IEnumerable<VaultStartupObservation> startupObservations)
    {
        ArgumentNullException.ThrowIfNull(sourceResults);
        ArgumentNullException.ThrowIfNull(startupObservations);

        VaultHealthSourceResult[] suppliedResults =
            [.. sourceResults];

        if (suppliedResults.Any(static result => result is null))
        {
            throw new ArgumentException(
                "Source results cannot contain null entries.",
                nameof(sourceResults));
        }

        if (suppliedResults.Any(
                result => !RequiredSourceIds.Contains(result.SourceId)))
        {
            throw new ArgumentException(
                "A source result contains an unsupported source identifier.",
                nameof(sourceResults));
        }

        if (suppliedResults
            .GroupBy(static result => result.SourceId)
            .Any(static group => group.Count() > 1))
        {
            throw new ArgumentException(
                "Each required source may contribute at most one result.",
                nameof(sourceResults));
        }

        VaultHealthSourceResult[] orderedSourceResults =
            [.. suppliedResults.OrderBy(static result => (int)result.SourceId)];

        VaultHealthSourceId[] incompleteSourceIds =
            GetIncompleteSourceIds(orderedSourceResults);

        VaultHealthFinding[] orderedFindings =
            [.. orderedSourceResults
                .SelectMany(static result => result.Findings)
                .OrderBy(static finding => (int)finding.SourceId)
                .ThenBy(static finding => (int)finding.Category)
                .ThenBy(static finding => (int)finding.Severity)
                .ThenBy(static finding => (int)finding.EvidenceConfidence)
                .ThenBy(static finding => (int)finding.DiagnosticCode)
                .ThenBy(static finding => (int)finding.PresentationId)
                .ThenBy(static finding => (int)finding.GuidanceId)
                .ThenBy(static finding => (int)finding.RecommendedAction)];

        bool hasVerifiedUnsafeFinding =
            orderedFindings.Any(
                static finding =>
                    finding.EvidenceConfidence == VaultHealthEvidenceConfidence.Verified &&
                    finding.Severity == VaultHealthFindingSeverity.Unsafe);

        bool hasVerifiedWarningFinding =
            orderedFindings.Any(
                static finding =>
                    finding.EvidenceConfidence == VaultHealthEvidenceConfidence.Verified &&
                    finding.Severity == VaultHealthFindingSeverity.Warning);

        bool hasUnverifiedFinding =
            orderedFindings.Any(
                static finding =>
                    finding.EvidenceConfidence == VaultHealthEvidenceConfidence.Unverified);

        VaultHealthState state =
            DetermineHealthState(
                hasVerifiedUnsafeFinding,
                hasVerifiedWarningFinding,
                incompleteSourceIds.Length > 0,
                hasUnverifiedFinding);

        VaultHealthAssessmentCompleteness completeness =
            incompleteSourceIds.Length == 0
                ? VaultHealthAssessmentCompleteness.Complete
                : VaultHealthAssessmentCompleteness.Incomplete;

        VaultHealthRecommendedAction recommendedAction =
            DetermineRecommendedAction(
                orderedFindings,
                incompleteSourceIds.Length > 0,
                hasUnverifiedFinding);

        return new VaultHealthAssessment(
            state,
            completeness,
            recommendedAction,
            orderedSourceResults,
            orderedFindings,
            incompleteSourceIds,
            startupObservations);
    }

    /// <summary>
    /// Identifies required sources that did not report a result or reported
    /// an incomplete source assessment.
    /// </summary>
    /// <param name="orderedSourceResults">
    /// Source results ordered by their stable source identifiers.
    /// </param>
    /// <returns>
    /// The identifiers of all incomplete or unavailable required sources,
    /// ordered by their stable source identifiers.
    /// </returns>
    private static VaultHealthSourceId[] GetIncompleteSourceIds(
        IReadOnlyList<VaultHealthSourceResult> orderedSourceResults)
    {
        var incompleteSourceIds =
            new List<VaultHealthSourceId>();

        foreach (VaultHealthSourceId requiredSourceId in RequiredSourceIds)
        {
            VaultHealthSourceResult? sourceResult =
                orderedSourceResults.SingleOrDefault(
                    result => result.SourceId == requiredSourceId);

            if (sourceResult is null ||
                sourceResult.Completion == VaultHealthSourceCompletion.Incomplete)
            {
                incompleteSourceIds.Add(requiredSourceId);
            }
        }

        return [.. incompleteSourceIds];
    }

    /// <summary>
    /// Applies the documented state precedence without treating unverified
    /// evidence as confirmed corruption.
    /// </summary>
    /// <param name="hasVerifiedUnsafeFinding">Whether any verified unsafe finding exists.</param>
    /// <param name="hasVerifiedWarningFinding">Whether any verified warning finding exists.</param>
    /// <param name="hasIncompleteSource">Whether a required source is incomplete or unavailable.</param>
    /// <param name="hasUnverifiedFinding">Whether any finding has unverified evidence confidence.</param>
    /// <returns>The deterministic aggregate health state.</returns>
    private static VaultHealthState DetermineHealthState(
        bool hasVerifiedUnsafeFinding,
        bool hasVerifiedWarningFinding,
        bool hasIncompleteSource,
        bool hasUnverifiedFinding)
    {
        if (hasVerifiedUnsafeFinding)
        {
            return VaultHealthState.Unsafe;
        }

        if (hasVerifiedWarningFinding)
        {
            return VaultHealthState.Warning;
        }

        if (hasIncompleteSource || hasUnverifiedFinding)
        {
            return VaultHealthState.Indeterminate;
        }

        return VaultHealthState.Healthy;
    }

    /// <summary>
    /// Combines explicit finding guidance and applies a caution floor when
    /// evidence is unverified or required source assessment is incomplete.
    /// </summary>
    /// <param name="findings">The deterministically ordered findings.</param>
    /// <param name="hasIncompleteSource">Whether a required source is incomplete or unavailable.</param>
    /// <param name="hasUnverifiedFinding">Whether an unverified finding was retained.</param>
    /// <returns>The most restrictive controlled recommendation.</returns>
    private static VaultHealthRecommendedAction DetermineRecommendedAction(
        IReadOnlyList<VaultHealthFinding> findings,
        bool hasIncompleteSource,
        bool hasUnverifiedFinding)
    {
        VaultHealthRecommendedAction recommendedAction =
            VaultHealthRecommendedAction.SafeToContinue;

        foreach (VaultHealthFinding finding in findings)
        {
            recommendedAction =
                GetMoreRestrictiveAction(
                    recommendedAction,
                    finding.RecommendedAction);
        }

        if (hasIncompleteSource || hasUnverifiedFinding)
        {
            recommendedAction =
                GetMoreRestrictiveAction(
                    recommendedAction,
                    VaultHealthRecommendedAction.ContinueWithCaution);
        }

        return recommendedAction;
    }

    /// <summary>
    /// Returns the more restrictive of two controlled user recommendations.
    /// </summary>
    /// <param name="first">The first recommendation.</param>
    /// <param name="second">The second recommendation.</param>
    /// <returns>The recommendation with the higher restriction priority.</returns>
    private static VaultHealthRecommendedAction GetMoreRestrictiveAction(
        VaultHealthRecommendedAction first,
        VaultHealthRecommendedAction second)
    {
        return GetActionPriority(first) >= GetActionPriority(second)
            ? first
            : second;
    }

    /// <summary>
    /// Returns the explicit restriction priority of a controlled recommendation.
    /// </summary>
    /// <param name="action">The recommendation to rank.</param>
    /// <returns>The priority used only to combine multiple recommendations.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the recommendation is undefined.
    /// </exception>
    private static int GetActionPriority(
        VaultHealthRecommendedAction action)
    {
        return action switch
        {
            VaultHealthRecommendedAction.SafeToContinue => 1,
            VaultHealthRecommendedAction.ContinueWithCaution => 2,
            VaultHealthRecommendedAction.StopAndInvestigate => 3,
            _ => throw new ArgumentOutOfRangeException(
                nameof(action),
                action,
                "The recommendation must be a defined contract value.")
        };
    }
}
