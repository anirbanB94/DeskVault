using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.UI.Presenters;
using DeskVault.UI.Resources;
using DeskVault.UI.Views;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies safe mapping of aggregate health state, completeness, findings,
/// recommendations and startup observations into the UI results contract.
/// </summary>
public sealed class VaultHealthPresentationMapperTests
{
    /// <summary>
    /// Verifies the presentation mapper returns a DTO owned by Views and the
    /// MainForm view contract consumes that same View-owned data type.
    /// </summary>
    [Fact]
    public void Map_ResultAndMainFormViewContract_UseViewOwnedDataTransferObject()
    {
        // Arrange
        Type expectedDataType = typeof(VaultHealthResultsViewData);

        // Act
        var mapperMethod =
            typeof(VaultHealthPresentationMapper).GetMethod(
                nameof(VaultHealthPresentationMapper.Map));

        var viewMethod =
            typeof(IMainFormView).GetMethod(
                nameof(IMainFormView.ShowVaultHealthResults));

        // Assert
        Assert.NotNull(mapperMethod);
        Assert.Equal(expectedDataType, mapperMethod!.ReturnType);

        Assert.NotNull(viewMethod);

        var parameters = viewMethod!.GetParameters();

        Assert.Equal(2, parameters.Length);
        Assert.Equal(expectedDataType, parameters[0].ParameterType);
        Assert.Equal(typeof(long), parameters[1].ParameterType);
        Assert.Equal("DeskVault.UI.Views", expectedDataType.Namespace);
    }

    /// <summary>
    /// Verifies a complete assessment without findings maps to the healthy state
    /// and produces a summary without inventing diagnostic findings.
    /// </summary>
    [Fact]
    public void Map_WhenAllRequiredSourcesCompleteWithoutFindings_ProducesHealthyResults()
    {
        // Arrange
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(
                CreateCompleteSourceResults(),
                []);

        // Act
        VaultHealthResultsViewData viewModel =
            VaultHealthPresentationMapper.Map(assessment);

        // Assert
        Assert.Equal(
            UiMessages.VaultHealthStateHealthyHeading,
            viewModel.StateHeading);

        Assert.Equal(
            UiMessages.VaultHealthCompletenessCompleteDescription,
            viewModel.CompletenessDescription);

        Assert.Equal(
            UiMessages.VaultHealthRecommendedActionSafeToContinue,
            viewModel.RecommendedActionDescription);

        Assert.Contains(
            UiMessages.VaultHealthResultsCheckOutcomesHeading,
            viewModel.DetailsText);

        Assert.Contains(
            $"{UiMessages.VaultHealthSourceDatabaseIntegrity}: {UiMessages.VaultHealthResultsCheckPassed}",
            viewModel.DetailsText);

        Assert.Contains(
            $"{UiMessages.VaultHealthSourceDocumentArtifactReconciliation}: {UiMessages.VaultHealthResultsCheckPassed}",
            viewModel.DetailsText);

        Assert.Contains(
            $"{UiMessages.VaultHealthSourceMigrationLifecycle}: {UiMessages.VaultHealthResultsCheckPassed}",
            viewModel.DetailsText);

        Assert.Contains(
            $"{UiMessages.VaultHealthSourceRestoreLifecycle}: {UiMessages.VaultHealthResultsCheckPassed}",
            viewModel.DetailsText);

        Assert.Contains(
            UiMessages.VaultHealthResultsNoFindings,
            viewModel.DetailsText);

        Assert.DoesNotContain(
            UiMessages.VaultHealthResultsNoStartupObservations,
            viewModel.DetailsText);

        Assert.DoesNotContain(
            UiMessages.VaultHealthResultsStartupObservationsHeading,
            viewModel.DetailsText);

        Assert.DoesNotContain(
            UiMessages.VaultHealthResultsIncompleteSourcesHeading,
            viewModel.DetailsText);

        Assert.DoesNotContain(
            UiMessages.VaultHealthResultsNoIncompleteSources,
            viewModel.DiagnosticSummary);

        Assert.DoesNotContain(
            UiMessages.VaultHealthResultsNoStartupObservations,
            viewModel.DiagnosticSummary);

        Assert.DoesNotContain(
            UiMessages.VaultHealthResultsStartupObservationsHeading,
            viewModel.DiagnosticSummary);

        Assert.DoesNotContain(
            UiMessages.VaultHealthResultsIncompleteSourcesHeading,
            viewModel.DiagnosticSummary);

        Assert.DoesNotContain(
            UiMessages.VaultHealthStateHealthyDescription,
            viewModel.DetailsText);

        Assert.DoesNotContain(
            UiMessages.VaultHealthCompletenessCompleteDescription,
            viewModel.DetailsText);

        Assert.DoesNotContain(
            UiMessages.VaultHealthRecommendedActionSafeToContinue,
            viewModel.DetailsText);
    }

    /// <summary>
    /// Verifies multiple verified findings and startup observations are retained
    /// in their own safe presentation sections.
    /// </summary>
    [Fact]
    public void Map_WhenMultipleFindingsAndStartupObservationsExist_PreservesSeparateSections()
    {
        // Arrange
        VaultHealthFinding missingArtifact =
            new(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthFindingSeverity.Warning,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthDiagnosticCode.DocumentArtifactMissing,
                VaultHealthPresentationId.DocumentArtifactMissing,
                VaultHealthGuidanceId.ReviewDocumentArtifact,
                VaultHealthRecommendedAction.ContinueWithCaution);

        VaultHealthFinding pathMismatch =
            new(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthFindingSeverity.Warning,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthDiagnosticCode.DocumentArtifactPathMismatch,
                VaultHealthPresentationId.DocumentArtifactPathMismatch,
                VaultHealthGuidanceId.ReviewDocumentArtifact,
                VaultHealthRecommendedAction.ContinueWithCaution);

        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(
                CreateCompleteSourceResults(
                    CreateSource(
                        VaultHealthSourceId.DocumentArtifactReconciliation,
                        missingArtifact,
                        pathMismatch)),
                [
                    new VaultStartupObservation(
                        VaultStartupObservationCode.MigrationCompleted),
                    new VaultStartupObservation(
                        VaultStartupObservationCode.InterruptedRestoreRollbackCompleted)
                ]);

        // Act
        VaultHealthResultsViewData viewModel =
            VaultHealthPresentationMapper.Map(assessment);

        // Assert
        Assert.Equal(
            UiMessages.VaultHealthStateWarningHeading,
            viewModel.StateHeading);

        Assert.Contains(
            $"{UiMessages.VaultHealthSourceDocumentArtifactReconciliation}: {UiMessages.VaultHealthResultsCheckWarning}",
            viewModel.DetailsText);

        Assert.Contains(
            UiMessages.VaultHealthFindingDocumentArtifactMissing,
            viewModel.DetailsText);

        Assert.Contains(
            UiMessages.VaultHealthFindingDocumentArtifactPathMismatch,
            viewModel.DetailsText);

        Assert.Contains(
            UiMessages.VaultHealthResultsStartupObservationsHeading,
            viewModel.DetailsText);

        Assert.Contains(
            UiMessages.VaultHealthStartupObservationMigrationCompleted,
            viewModel.DetailsText);

        Assert.DoesNotContain(
            UiMessages.VaultHealthResultsIncompleteSourcesHeading,
            viewModel.DetailsText);

        Assert.Contains(
            "DocumentArtifactMissing",
            viewModel.DiagnosticSummary);

        Assert.Contains(
            "DocumentArtifactPathMismatch",
            viewModel.DiagnosticSummary);
    }

    /// <summary>
    /// Verifies a verified unsafe finding remains unsafe even when other
    /// required sources are unavailable and assessment completeness is incomplete.
    /// </summary>
    [Fact]
    public void Map_WhenUnsafeFindingExistsAndRequiredSourcesAreMissing_PreservesIndependentStateAndCompleteness()
    {
        // Arrange
        VaultHealthFinding unsafeFinding =
            new(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Unsafe,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed,
                VaultHealthPresentationId.DatabaseIntegrityFailure,
                VaultHealthGuidanceId.InvestigateDatabaseIntegrity,
                VaultHealthRecommendedAction.StopAndInvestigate);

        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(
                [
                    CreateSource(
                        VaultHealthSourceId.DatabaseIntegrity,
                        unsafeFinding)
                ],
                [
                    new VaultStartupObservation(
                        VaultStartupObservationCode.StartupRecoveryBlocked)
                ]);

        // Act
        VaultHealthResultsViewData viewModel =
            VaultHealthPresentationMapper.Map(assessment);

        // Assert
        Assert.Equal(
            UiMessages.VaultHealthStateUnsafeHeading,
            viewModel.StateHeading);

        Assert.Contains(
            $"{UiMessages.VaultHealthSourceDatabaseIntegrity}: {UiMessages.VaultHealthResultsCheckUnsafe}",
            viewModel.DetailsText);

        Assert.Contains(
            $"{UiMessages.VaultHealthSourceMigrationLifecycle}: {UiMessages.VaultHealthResultsCheckUnavailable}",
            viewModel.DetailsText);

        Assert.Equal(
            UiMessages.VaultHealthCompletenessIncompleteDescription,
            viewModel.CompletenessDescription);

        Assert.Equal(
            UiMessages.VaultHealthRecommendedActionStopAndInvestigate,
            viewModel.RecommendedActionDescription);

        Assert.Contains(
            UiMessages.VaultHealthResultsIncompleteSourcesHeading,
            viewModel.DetailsText);

        Assert.Contains(
            UiMessages.VaultHealthSourceMigrationLifecycle,
            viewModel.DetailsText);

        Assert.Contains(
            UiMessages.VaultHealthStartupObservationRecoveryBlocked,
            viewModel.DetailsText);
    }

    /// <summary>
    /// Verifies an incomplete source and absent source results are not presented as passed.
    /// </summary>
    [Fact]
    public void Map_WhenSourceIsIncompleteAndOtherSourcesAreMissing_ReportsDistinctOutcomes()
    {
        // Arrange
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(
                [
                    new VaultHealthSourceResult(
                        VaultHealthSourceId.MigrationLifecycle,
                        VaultHealthSourceCompletion.Incomplete,
                        [])
                ],
                []);

        // Act
        VaultHealthResultsViewData viewModel =
            VaultHealthPresentationMapper.Map(assessment);

        // Assert
        Assert.Contains(
            $"{UiMessages.VaultHealthSourceMigrationLifecycle}: {UiMessages.VaultHealthResultsCheckIncomplete}",
            viewModel.DetailsText);

        Assert.Contains(
            $"{UiMessages.VaultHealthSourceDatabaseIntegrity}: {UiMessages.VaultHealthResultsCheckUnavailable}",
            viewModel.DetailsText);

        Assert.Contains(
            $"{UiMessages.VaultHealthSourceRestoreLifecycle}: {UiMessages.VaultHealthResultsCheckUnavailable}",
            viewModel.DetailsText);

        Assert.Equal(
            UiMessages.VaultHealthCompletenessIncompleteDescription,
            viewModel.CompletenessDescription);
    }

    /// <summary>
    /// Verifies a completed source with unverified evidence is not labelled as passed.
    /// </summary>
    [Fact]
    public void Map_WhenCompletedSourceHasUnverifiedEvidence_ReportsInconclusiveOutcome()
    {
        // Arrange
        VaultHealthFinding unverifiedFinding =
            new(
                VaultHealthSourceId.MigrationLifecycle,
                VaultHealthFindingCategory.MigrationLifecycle,
                VaultHealthFindingSeverity.Informational,
                VaultHealthEvidenceConfidence.Unverified,
                VaultHealthDiagnosticCode.MigrationArtifactAmbiguous,
                VaultHealthPresentationId.AmbiguousMigrationArtifact,
                VaultHealthGuidanceId.InvestigateMigrationState,
                VaultHealthRecommendedAction.SafeToContinue);

        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(
                [
                    CreateSource(
                        VaultHealthSourceId.MigrationLifecycle,
                        unverifiedFinding)
                ],
                []);

        // Act
        VaultHealthResultsViewData viewModel =
            VaultHealthPresentationMapper.Map(assessment);

        // Assert
        Assert.Contains(
            $"{UiMessages.VaultHealthSourceMigrationLifecycle}: {UiMessages.VaultHealthResultsCheckInconclusive}",
            viewModel.DetailsText);

        Assert.Equal(
            UiMessages.VaultHealthStateIndeterminateHeading,
            viewModel.StateHeading);
    }

    /// <summary>
    /// Creates a complete source-result set, replacing the document result
    /// when a test needs specific document-artifact findings.
    /// </summary>
    /// <param name="documentResult">The optional replacement document result.</param>
    /// <returns>All four required source results in arbitrary input order.</returns>
    private static IReadOnlyList<VaultHealthSourceResult> CreateCompleteSourceResults(
        VaultHealthSourceResult? documentResult = null)
    {
        return
        [
            CreateSource(VaultHealthSourceId.RestoreLifecycle),
            CreateSource(VaultHealthSourceId.MigrationLifecycle),
            documentResult ?? CreateSource(
                VaultHealthSourceId.DocumentArtifactReconciliation),
            CreateSource(VaultHealthSourceId.DatabaseIntegrity)
        ];
    }

    /// <summary>
    /// Creates a completed source result for a stable source identity.
    /// </summary>
    /// <param name="sourceId">The source identity.</param>
    /// <param name="findings">The optional findings established by that source.</param>
    /// <returns>A completed immutable source result.</returns>
    private static VaultHealthSourceResult CreateSource(
        VaultHealthSourceId sourceId,
        params VaultHealthFinding[] findings)
    {
        return new VaultHealthSourceResult(
            sourceId,
            VaultHealthSourceCompletion.Completed,
            findings);
    }
}
