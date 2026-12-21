using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.UI.Resources;
using DeskVault.UI.Views;
using System.Text;

namespace DeskVault.UI.Presenters;

/// <summary>
/// Maps the controlled Application vault-health assessment contract to safe
/// user-facing result descriptions and a copyable diagnostic summary.
/// </summary>
/// <remarks>
/// The mapper is the only UI boundary that translates health state, completeness,
/// finding identifiers, guidance identifiers and startup observation codes into
/// their approved descriptions. It does not inspect or infer details from
/// exceptions, infrastructure objects, filesystem paths or provider messages.
/// Startup observations are rendered separately and never affect aggregate
/// health state or assessment completeness.
/// </remarks>
public static class VaultHealthPresentationMapper
{
    /// <summary>
    /// Creates the immutable UI result model for a completed Application assessment.
    /// </summary>
    /// <param name="assessment">The immutable Application health assessment.</param>
    /// <returns>A model containing only approved descriptions and controlled diagnostic values.</returns>
    /// <exception cref="ArgumentNullException">Thrown when the assessment is null.</exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when an Application contract value has no approved UI mapping.
    /// </exception>
    public static VaultHealthResultsViewData Map(
        VaultHealthAssessment assessment)
    {
        ArgumentNullException.ThrowIfNull(assessment);

        (string Heading, string Description) =
            MapState(assessment.State);

        string completenessDescription =
            MapCompleteness(assessment.Completeness);

        string recommendedActionDescription =
            MapRecommendedAction(assessment.RecommendedAction);

        string detailsText =
            BuildDetailsText(assessment);

        string diagnosticSummary =
            BuildDiagnosticSummary(
                assessment,
                Heading,
                completenessDescription,
                recommendedActionDescription);

        return new VaultHealthResultsViewData(
            assessment.State,
            assessment.Completeness,
            Heading,
            Description,
            completenessDescription,
            recommendedActionDescription,
            detailsText,
            diagnosticSummary);
    }

    /// <summary>
    /// Maps the independently calculated health state to a fixed heading and description.
    /// </summary>
    /// <param name="state">The aggregate Application health state.</param>
    /// <returns>The approved heading and description.</returns>
    private static (string Heading, string Description) MapState(
        VaultHealthState state)
    {
        return state switch
        {
            VaultHealthState.Healthy =>
                (
                    UiMessages.VaultHealthStateHealthyHeading,
                    UiMessages.VaultHealthStateHealthyDescription
                ),

            VaultHealthState.Warning =>
                (
                    UiMessages.VaultHealthStateWarningHeading,
                    UiMessages.VaultHealthStateWarningDescription
                ),

            VaultHealthState.Unsafe =>
                (
                    UiMessages.VaultHealthStateUnsafeHeading,
                    UiMessages.VaultHealthStateUnsafeDescription
                ),

            VaultHealthState.Indeterminate =>
                (
                    UiMessages.VaultHealthStateIndeterminateHeading,
                    UiMessages.VaultHealthStateIndeterminateDescription
                ),

            _ => throw new ArgumentOutOfRangeException(
                nameof(state),
                state,
                "The health state has no approved UI presentation.")
        };
    }

    /// <summary>
    /// Maps assessment completeness independently from the aggregate health state.
    /// </summary>
    /// <param name="completeness">The Application completeness contract.</param>
    /// <returns>The approved completeness description.</returns>
    private static string MapCompleteness(
        VaultHealthAssessmentCompleteness completeness)
    {
        return completeness switch
        {
            VaultHealthAssessmentCompleteness.Complete =>
                UiMessages.VaultHealthCompletenessCompleteDescription,

            VaultHealthAssessmentCompleteness.Incomplete =>
                UiMessages.VaultHealthCompletenessIncompleteDescription,

            _ => throw new ArgumentOutOfRangeException(
                nameof(completeness),
                completeness,
                "The assessment completeness has no approved UI presentation.")
        };
    }

    /// <summary>
    /// Maps the aggregate recommendation to an approved user-facing instruction.
    /// </summary>
    /// <param name="recommendedAction">The Application recommendation.</param>
    /// <returns>The safe recommendation description.</returns>
    private static string MapRecommendedAction(
        VaultHealthRecommendedAction recommendedAction)
    {
        return recommendedAction switch
        {
            VaultHealthRecommendedAction.SafeToContinue =>
                UiMessages.VaultHealthRecommendedActionSafeToContinue,

            VaultHealthRecommendedAction.ContinueWithCaution =>
                UiMessages.VaultHealthRecommendedActionContinueWithCaution,

            VaultHealthRecommendedAction.StopAndInvestigate =>
                UiMessages.VaultHealthRecommendedActionStopAndInvestigate,

            _ => throw new ArgumentOutOfRangeException(
                nameof(recommendedAction),
                recommendedAction,
                "The recommendation has no approved UI presentation.")
        };
    }

    /// <summary>
    /// Builds supplementary assessment details without repeating the state,
    /// completeness or recommendation already displayed in the summary.
    /// </summary>
    /// <param name="assessment">The immutable assessment.</param>
    /// <returns>The findings and applicable lifecycle details.</returns>
    private static string BuildDetailsText(
        VaultHealthAssessment assessment)
    {
        var details = new StringBuilder();

        AppendAssessmentDetails(
            details,
            assessment,
            includeDiagnosticCodes: false);

        return details.ToString().TrimEnd();
    }

    /// <summary>
    /// Appends the outcome of every required health-check source in the
    /// deterministic order defined by the Application assessment contract.
    /// </summary>
    /// <param name="target">The target presentation text builder.</param>
    /// <param name="assessment">The immutable aggregate assessment.</param>
    private static void AppendSourceResults(
        StringBuilder target,
        VaultHealthAssessment assessment)
    {
        target.AppendLine(
            $"{UiMessages.VaultHealthResultsCheckOutcomesHeading}:");

        VaultHealthSourceId[] requiredSourceIds =
        [
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceId.DocumentArtifactReconciliation,
            VaultHealthSourceId.MigrationLifecycle,
            VaultHealthSourceId.RestoreLifecycle
        ];

        foreach (VaultHealthSourceId sourceId in requiredSourceIds)
        {
            VaultHealthSourceResult? sourceResult =
                assessment.SourceResults.SingleOrDefault(
                    result => result.SourceId == sourceId);

            target.AppendLine(
                $"- {MapSource(sourceId)}: {MapSourceResultStatus(sourceResult)}");
        }

        target.AppendLine();
    }

    /// <summary>
    /// Maps the immutable source completion and finding evidence to a safe
    /// user-facing outcome without inferring success from aggregate health.
    /// </summary>
    /// <param name="sourceResult">The source result, or null when no result was reported.</param>
    /// <returns>The approved outcome description.</returns>
    private static string MapSourceResultStatus(
        VaultHealthSourceResult? sourceResult)
    {
        if (sourceResult is null)
        {
            return UiMessages.VaultHealthResultsCheckUnavailable;
        }

        if (sourceResult.Completion == VaultHealthSourceCompletion.Incomplete)
        {
            return UiMessages.VaultHealthResultsCheckIncomplete;
        }

        if (sourceResult.Findings.Any(
            static finding =>
                finding.EvidenceConfidence == VaultHealthEvidenceConfidence.Verified &&
                finding.Severity == VaultHealthFindingSeverity.Unsafe))
        {
            return UiMessages.VaultHealthResultsCheckUnsafe;
        }

        if (sourceResult.Findings.Any(
            static finding =>
                finding.EvidenceConfidence == VaultHealthEvidenceConfidence.Verified &&
                finding.Severity == VaultHealthFindingSeverity.Warning))
        {
            return UiMessages.VaultHealthResultsCheckWarning;
        }

        if (sourceResult.Findings.Any(
            static finding =>
                finding.EvidenceConfidence == VaultHealthEvidenceConfidence.Unverified))
        {
            return UiMessages.VaultHealthResultsCheckInconclusive;
        }

        return UiMessages.VaultHealthResultsCheckPassed;
    }

    /// <summary>
    /// Appends findings and only those supplementary lifecycle sections
    /// for which the assessment contains information.
    /// </summary>
    /// <param name="target">The target text builder.</param>
    /// <param name="assessment">The immutable assessment.</param>
    /// <param name="includeDiagnosticCodes">
    /// Whether controlled diagnostic codes should be included in the output.
    /// </param>
    private static void AppendAssessmentDetails(
        StringBuilder target,
        VaultHealthAssessment assessment,
        bool includeDiagnosticCodes)
    {
        AppendSourceResults(
            target,
            assessment);

        target.AppendLine(
            $"{UiMessages.VaultHealthResultsFindingsHeading}:");

        if (assessment.Findings.Count == 0)
        {
            target.AppendLine(
                UiMessages.VaultHealthResultsNoFindings);
        }
        else
        {
            for (int index = 0; index < assessment.Findings.Count; index++)
            {
                VaultHealthFinding finding = assessment.Findings[index];

                if (index > 0)
                {
                    target.AppendLine();
                }

                if (includeDiagnosticCodes)
                {
                    target.AppendLine(
                        $"- {finding.DiagnosticCode}: {MapPresentation(finding.PresentationId)}");

                    target.AppendLine(
                        $"  Category: {MapCategory(finding.Category)}");

                    target.AppendLine(
                        $"  Severity: {MapSeverity(finding.Severity)}; Evidence: {MapEvidenceConfidence(finding.EvidenceConfidence)}");

                    target.AppendLine(
                        $"  {UiMessages.VaultHealthResultsGuidanceLabel} {MapGuidance(finding.GuidanceId)}");
                }
                else
                {
                    target.AppendLine(BuildFindingDetails(finding));
                }
            }
        }

        if (assessment.IncompleteSourceIds.Count > 0)
        {
            target.AppendLine();
            target.AppendLine(
                $"{UiMessages.VaultHealthResultsIncompleteSourcesHeading}:");

            foreach (VaultHealthSourceId sourceId in assessment.IncompleteSourceIds)
            {
                target.AppendLine($"- {MapSource(sourceId)}");
            }
        }

        if (assessment.StartupObservations.Count > 0)
        {
            target.AppendLine();
            target.AppendLine(
                $"{UiMessages.VaultHealthResultsStartupObservationsHeading}:");

            foreach (VaultStartupObservation observation in assessment.StartupObservations)
            {
                target.AppendLine(
                    $"- {MapStartupObservation(observation.Code)}");
            }
        }
    }

    /// <summary>
    /// Builds one safe finding entry from controlled category, severity,
    /// confidence, presentation and guidance identifiers.
    /// </summary>
    /// <param name="finding">The immutable controlled health finding.</param>
    /// <returns>The approved multi-line finding details.</returns>
    private static string BuildFindingDetails(
        VaultHealthFinding finding)
    {
        string heading =
            $"{MapCategory(finding.Category)} — {MapSeverity(finding.Severity)} ({MapEvidenceConfidence(finding.EvidenceConfidence)})";

        string description =
            MapPresentation(finding.PresentationId);

        string guidance =
            MapGuidance(finding.GuidanceId);

        return string.Join(
            Environment.NewLine,
            heading,
            description,
            $"{UiMessages.VaultHealthResultsGuidanceLabel} {guidance}");
    }

    /// <summary>
    /// Maps a finding presentation identifier to its approved description.
    /// </summary>
    /// <param name="presentationId">The controlled Application presentation identifier.</param>
    /// <returns>The approved finding description.</returns>
    private static string MapPresentation(
        VaultHealthPresentationId presentationId)
    {
        return presentationId switch
        {
            VaultHealthPresentationId.DatabaseIntegrityFailure =>
                UiMessages.VaultHealthFindingDatabaseIntegrityFailure,

            VaultHealthPresentationId.DatabaseEvidenceUnavailable =>
                UiMessages.VaultHealthFindingDatabaseEvidenceUnavailable,

            VaultHealthPresentationId.DatabaseKeyUnavailable =>
                UiMessages.VaultHealthFindingDatabaseKeyUnavailable,

            VaultHealthPresentationId.DocumentArtifactMissing =>
                UiMessages.VaultHealthFindingDocumentArtifactMissing,

            VaultHealthPresentationId.DocumentArtifactOrphaned =>
                UiMessages.VaultHealthFindingDocumentArtifactOrphaned,

            VaultHealthPresentationId.DocumentArtifactUnreadable =>
                UiMessages.VaultHealthFindingDocumentArtifactUnreadable,

            VaultHealthPresentationId.DocumentArtifactPathMismatch =>
                UiMessages.VaultHealthFindingDocumentArtifactPathMismatch,

            VaultHealthPresentationId.DocumentArtifactContentMismatch =>
                UiMessages.VaultHealthFindingDocumentArtifactContentMismatch,

            VaultHealthPresentationId.DocumentArtifactUnassociated =>
                UiMessages.VaultHealthFindingDocumentArtifactUnassociated,

            VaultHealthPresentationId.ResidualPlaintextMigrationBackup =>
                UiMessages.VaultHealthFindingResidualPlaintextMigrationBackup,

            VaultHealthPresentationId.AmbiguousMigrationArtifact =>
                UiMessages.VaultHealthFindingAmbiguousMigrationArtifact,

            VaultHealthPresentationId.UnexpectedRestoreLifecycleState =>
                UiMessages.VaultHealthFindingUnexpectedRestoreLifecycleState,

            VaultHealthPresentationId.RestoreLifecycleEvidenceUnavailable =>
                UiMessages.VaultHealthFindingRestoreLifecycleEvidenceUnavailable,

            _ => throw new ArgumentOutOfRangeException(
                nameof(presentationId),
                presentationId,
                "The finding presentation identifier has no approved description.")
        };
    }

    /// <summary>
    /// Maps a guidance identifier to its approved user instruction.
    /// </summary>
    /// <param name="guidanceId">The controlled Application guidance identifier.</param>
    /// <returns>The approved guidance text.</returns>
    private static string MapGuidance(
        VaultHealthGuidanceId guidanceId)
    {
        return guidanceId switch
        {
            VaultHealthGuidanceId.InvestigateDatabaseIntegrity =>
                UiMessages.VaultHealthGuidanceInvestigateDatabaseIntegrity,

            VaultHealthGuidanceId.RetryDatabaseAssessment =>
                UiMessages.VaultHealthGuidanceRetryDatabaseAssessment,

            VaultHealthGuidanceId.ReviewDocumentArtifact =>
                UiMessages.VaultHealthGuidanceReviewDocumentArtifact,

            VaultHealthGuidanceId.PreserveUnverifiedArtifact =>
                UiMessages.VaultHealthGuidancePreserveUnverifiedArtifact,

            VaultHealthGuidanceId.InvestigateMigrationState =>
                UiMessages.VaultHealthGuidanceInvestigateMigrationState,

            VaultHealthGuidanceId.InvestigateRestoreState =>
                UiMessages.VaultHealthGuidanceInvestigateRestoreState,

            _ => throw new ArgumentOutOfRangeException(
                nameof(guidanceId),
                guidanceId,
                "The guidance identifier has no approved UI presentation.")
        };
    }

    /// <summary>
    /// Maps a finding category to a fixed UI label.
    /// </summary>
    /// <param name="category">The controlled finding category.</param>
    /// <returns>The approved category label.</returns>
    private static string MapCategory(
        VaultHealthFindingCategory category)
    {
        return category switch
        {
            VaultHealthFindingCategory.DatabaseIntegrity =>
                UiMessages.VaultHealthCategoryDatabaseIntegrity,

            VaultHealthFindingCategory.DocumentArtifactConsistency =>
                UiMessages.VaultHealthCategoryDocumentArtifactConsistency,

            VaultHealthFindingCategory.MigrationLifecycle =>
                UiMessages.VaultHealthCategoryMigrationLifecycle,

            VaultHealthFindingCategory.RestoreLifecycle =>
                UiMessages.VaultHealthCategoryRestoreLifecycle,

            _ => throw new ArgumentOutOfRangeException(
                nameof(category),
                category,
                "The finding category has no approved UI label.")
        };
    }

    /// <summary>
    /// Maps finding severity to its safe display label.
    /// </summary>
    /// <param name="severity">The controlled severity.</param>
    /// <returns>The approved severity label.</returns>
    private static string MapSeverity(
        VaultHealthFindingSeverity severity)
    {
        return severity switch
        {
            VaultHealthFindingSeverity.Informational => "Informational",
            VaultHealthFindingSeverity.Warning => "Warning",
            VaultHealthFindingSeverity.Unsafe => "Unsafe",

            _ => throw new ArgumentOutOfRangeException(
                nameof(severity),
                severity,
                "The finding severity has no approved UI label.")
        };
    }

    /// <summary>
    /// Maps evidence confidence to its safe display label.
    /// </summary>
    /// <param name="confidence">The controlled evidence-confidence value.</param>
    /// <returns>The approved confidence label.</returns>
    private static string MapEvidenceConfidence(
        VaultHealthEvidenceConfidence confidence)
    {
        return confidence switch
        {
            VaultHealthEvidenceConfidence.Verified => "Verified",
            VaultHealthEvidenceConfidence.Unverified => "Unverified",

            _ => throw new ArgumentOutOfRangeException(
                nameof(confidence),
                confidence,
                "The evidence confidence has no approved UI label.")
        };
    }

    /// <summary>
    /// Maps an incomplete source identifier to its safe user-facing area.
    /// </summary>
    /// <param name="sourceId">The required source that did not complete.</param>
    /// <returns>The approved source label.</returns>
    private static string MapSource(
        VaultHealthSourceId sourceId)
    {
        return sourceId switch
        {
            VaultHealthSourceId.DatabaseIntegrity =>
                UiMessages.VaultHealthSourceDatabaseIntegrity,

            VaultHealthSourceId.DocumentArtifactReconciliation =>
                UiMessages.VaultHealthSourceDocumentArtifactReconciliation,

            VaultHealthSourceId.MigrationLifecycle =>
                UiMessages.VaultHealthSourceMigrationLifecycle,

            VaultHealthSourceId.RestoreLifecycle =>
                UiMessages.VaultHealthSourceRestoreLifecycle,

            _ => throw new ArgumentOutOfRangeException(
                nameof(sourceId),
                sourceId,
                "The health source has no approved UI label.")
        };
    }

    /// <summary>
    /// Maps a controlled startup observation to an informational description.
    /// </summary>
    /// <param name="code">The bounded Application startup observation code.</param>
    /// <returns>The approved informational text.</returns>
    private static string MapStartupObservation(
        VaultStartupObservationCode code)
    {
        return code switch
        {
            VaultStartupObservationCode.MigrationCompleted =>
                UiMessages.VaultHealthStartupObservationMigrationCompleted,

            VaultStartupObservationCode.InterruptedRestoreRollbackCompleted =>
                UiMessages.VaultHealthStartupObservationInterruptedRestoreRollbackCompleted,

            VaultStartupObservationCode.RestorePreparationCleanupCompleted =>
                UiMessages.VaultHealthStartupObservationRestorePreparationCleanupCompleted,

            VaultStartupObservationCode.RestoreTerminalCleanupCompleted =>
                UiMessages.VaultHealthStartupObservationRestoreTerminalCleanupCompleted,

            VaultStartupObservationCode.StartupRecoveryBlocked =>
                UiMessages.VaultHealthStartupObservationRecoveryBlocked,

            _ => throw new ArgumentOutOfRangeException(
                nameof(code),
                code,
                "The startup observation has no approved UI description.")
        };
    }

    /// <summary>
    /// Builds a copyable summary exclusively from controlled assessment values
    /// and approved presentation descriptions.
    /// </summary>
    /// <param name="assessment">The immutable Application assessment.</param>
    /// <param name="stateHeading">The approved state heading.</param>
    /// <param name="completenessDescription">The approved completeness description.</param>
    /// <param name="recommendedActionDescription">The approved recommendation.</param>
    /// <returns>A plain-text diagnostic summary without protected or arbitrary source data.</returns>
    private static string BuildDiagnosticSummary(
        VaultHealthAssessment assessment,
        string stateHeading,
        string completenessDescription,
        string recommendedActionDescription)
    {
        var summary = new StringBuilder();

        summary.AppendLine(UiMessages.VaultHealthResultsTitle);
        summary.AppendLine($"Health state: {stateHeading}");
        summary.AppendLine($"Assessment completeness: {completenessDescription}");
        summary.AppendLine($"Recommended action: {recommendedActionDescription}");
        summary.AppendLine();

        AppendAssessmentDetails(
            summary,
            assessment,
            includeDiagnosticCodes: true);

        return summary.ToString().TrimEnd();
    }
}
