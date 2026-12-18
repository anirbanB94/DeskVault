using DeskVault.Application.Vaults.Queries.AssessVaultHealth;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies deterministic vault-health assessment aggregation and precedence.
/// </summary>
public sealed class VaultHealthAssessmentAggregatorTests
{
    /// <summary>
    /// Verifies that complete required checks without findings produce a healthy assessment.
    /// </summary>
    [Fact]
    public void Aggregate_WhenAllRequiredSourcesCompleteWithoutFindings_ReturnsHealthyCompleteAssessment()
    {
        // Arrange
        VaultHealthSourceResult[] sourceResults =
            CreateAllCompletedSources();

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(VaultHealthState.Healthy, assessment.State);
        Assert.Equal(
            VaultHealthAssessmentCompleteness.Complete,
            assessment.Completeness);
        Assert.Equal(
            VaultHealthRecommendedAction.SafeToContinue,
            assessment.RecommendedAction);
        Assert.Equal(4, assessment.SourceResults.Count);
        Assert.Empty(assessment.Findings);
        Assert.Empty(assessment.IncompleteSourceIds);
    }

    /// <summary>
    /// Verifies that a missing required source cannot produce a healthy assessment.
    /// </summary>
    [Fact]
    public void Aggregate_WhenRequiredSourceIsMissing_ReturnsIndeterminateIncompleteAssessment()
    {
        // Arrange
        VaultHealthSourceResult[] sourceResults =
            [.. CreateAllCompletedSources()
                .Where(
                    result => result.SourceId != VaultHealthSourceId.RestoreLifecycle)];

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(VaultHealthState.Indeterminate, assessment.State);
        Assert.Equal(
            VaultHealthAssessmentCompleteness.Incomplete,
            assessment.Completeness);
        Assert.Equal(
            VaultHealthRecommendedAction.ContinueWithCaution,
            assessment.RecommendedAction);
        Assert.Contains(
            VaultHealthSourceId.RestoreLifecycle,
            assessment.IncompleteSourceIds);
    }

    /// <summary>
    /// Verifies that an explicitly incomplete source marks assessment completeness
    /// without creating a health finding.
    /// </summary>
    [Fact]
    public void Aggregate_WhenRequiredSourceReportsIncomplete_MarksAssessmentIncomplete()
    {
        // Arrange
        VaultHealthSourceResult[] sourceResults =
            [.. CreateAllCompletedSources()
                .Select(
                    result =>
                        result.SourceId == VaultHealthSourceId.MigrationLifecycle
                            ? CreateSourceResult(
                                VaultHealthSourceId.MigrationLifecycle,
                                VaultHealthSourceCompletion.Incomplete)
                            : result)];

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(VaultHealthState.Indeterminate, assessment.State);
        Assert.Equal(
            VaultHealthAssessmentCompleteness.Incomplete,
            assessment.Completeness);
        Assert.Equal(
            VaultHealthRecommendedAction.ContinueWithCaution,
            assessment.RecommendedAction);
        Assert.Contains(
            VaultHealthSourceId.MigrationLifecycle,
            assessment.IncompleteSourceIds);
    }

    /// <summary>
    /// Verifies that a verified unsafe finding remains unsafe when another
    /// required source is incomplete.
    /// </summary>
    [Fact]
    public void Aggregate_WhenVerifiedUnsafeFindingExistsAndAnotherSourceIsIncomplete_PreservesUnsafeState()
    {
        // Arrange
        VaultHealthFinding unsafeFinding =
            CreateFinding(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Unsafe,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthRecommendedAction.StopAndInvestigate);

        VaultHealthSourceResult[] sourceResults =
        [
            CreateSourceResult(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthSourceCompletion.Completed,
                unsafeFinding),
            CreateSourceResult(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthSourceCompletion.Completed),
            CreateSourceResult(
                VaultHealthSourceId.MigrationLifecycle,
                VaultHealthSourceCompletion.Incomplete),
            CreateSourceResult(
                VaultHealthSourceId.RestoreLifecycle,
                VaultHealthSourceCompletion.Completed)
        ];

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(VaultHealthState.Unsafe, assessment.State);
        Assert.Equal(
            VaultHealthAssessmentCompleteness.Incomplete,
            assessment.Completeness);
        Assert.Equal(
            VaultHealthRecommendedAction.StopAndInvestigate,
            assessment.RecommendedAction);
        Assert.Contains(unsafeFinding, assessment.Findings);
        Assert.Contains(
            VaultHealthSourceId.MigrationLifecycle,
            assessment.IncompleteSourceIds);
    }

    /// <summary>
    /// Verifies that a verified warning remains a warning when another
    /// required source is incomplete.
    /// </summary>
    [Fact]
    public void Aggregate_WhenVerifiedWarningExistsAndAnotherSourceIsIncomplete_PreservesWarningState()
    {
        // Arrange
        VaultHealthFinding warningFinding =
            CreateFinding(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthFindingSeverity.Warning,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthRecommendedAction.ContinueWithCaution);

        VaultHealthSourceResult[] sourceResults =
        [
            CreateSourceResult(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthSourceCompletion.Completed),
            CreateSourceResult(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthSourceCompletion.Completed,
                warningFinding),
            CreateSourceResult(
                VaultHealthSourceId.MigrationLifecycle,
                VaultHealthSourceCompletion.Completed),
            CreateSourceResult(
                VaultHealthSourceId.RestoreLifecycle,
                VaultHealthSourceCompletion.Incomplete)
        ];

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(VaultHealthState.Warning, assessment.State);
        Assert.Equal(
            VaultHealthAssessmentCompleteness.Incomplete,
            assessment.Completeness);
        Assert.Equal(
            VaultHealthRecommendedAction.ContinueWithCaution,
            assessment.RecommendedAction);
        Assert.Contains(warningFinding, assessment.Findings);
        Assert.Contains(
            VaultHealthSourceId.RestoreLifecycle,
            assessment.IncompleteSourceIds);
    }

    /// <summary>
    /// Verifies that an unverified unsafe observation does not become
    /// a confirmed unsafe aggregate state.
    /// </summary>
    [Fact]
    public void Aggregate_WhenOnlyUnsafeFindingIsUnverified_ReturnsIndeterminateRatherThanUnsafe()
    {
        // Arrange
        VaultHealthFinding unverifiedFinding =
            CreateFinding(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Unsafe,
                VaultHealthEvidenceConfidence.Unverified,
                VaultHealthRecommendedAction.SafeToContinue);

        VaultHealthSourceResult[] sourceResults =
            CreateAllCompletedSources(
                CreateSourceResult(
                    VaultHealthSourceId.DatabaseIntegrity,
                    VaultHealthSourceCompletion.Completed,
                    unverifiedFinding));

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(VaultHealthState.Indeterminate, assessment.State);
        Assert.Equal(
            VaultHealthAssessmentCompleteness.Complete,
            assessment.Completeness);
        Assert.Equal(
            VaultHealthRecommendedAction.ContinueWithCaution,
            assessment.RecommendedAction);
        Assert.Contains(unverifiedFinding, assessment.Findings);
    }

    /// <summary>
    /// Verifies that verified unsafe evidence takes precedence over verified warnings.
    /// </summary>
    [Fact]
    public void Aggregate_WhenVerifiedUnsafeAndWarningFindingsExist_PrioritizesUnsafe()
    {
        // Arrange
        VaultHealthFinding warningFinding =
            CreateFinding(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthFindingSeverity.Warning,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthRecommendedAction.ContinueWithCaution);

        VaultHealthFinding unsafeFinding =
            CreateFinding(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Unsafe,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthRecommendedAction.StopAndInvestigate);

        VaultHealthSourceResult[] sourceResults =
        [
            CreateSourceResult(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthSourceCompletion.Completed,
                unsafeFinding),
            CreateSourceResult(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthSourceCompletion.Completed,
                warningFinding),
            CreateSourceResult(
                VaultHealthSourceId.MigrationLifecycle,
                VaultHealthSourceCompletion.Completed),
            CreateSourceResult(
                VaultHealthSourceId.RestoreLifecycle,
                VaultHealthSourceCompletion.Completed)
        ];

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(VaultHealthState.Unsafe, assessment.State);
        Assert.Equal(
            VaultHealthRecommendedAction.StopAndInvestigate,
            assessment.RecommendedAction);
        Assert.Contains(warningFinding, assessment.Findings);
        Assert.Contains(unsafeFinding, assessment.Findings);
    }

    /// <summary>
    /// Verifies that a verified warning takes precedence over an unverified
    /// unsafe observation for overall state calculation.
    /// </summary>
    [Fact]
    public void Aggregate_WhenVerifiedWarningAndUnverifiedUnsafeFindingExist_PrioritizesVerifiedWarning()
    {
        // Arrange
        VaultHealthFinding warningFinding =
            CreateFinding(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthFindingSeverity.Warning,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthRecommendedAction.ContinueWithCaution);

        VaultHealthFinding unverifiedUnsafeFinding =
            CreateFinding(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Unsafe,
                VaultHealthEvidenceConfidence.Unverified,
                VaultHealthRecommendedAction.ContinueWithCaution);

        VaultHealthSourceResult[] sourceResults =
        [
            CreateSourceResult(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthSourceCompletion.Completed,
                unverifiedUnsafeFinding),
            CreateSourceResult(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthSourceCompletion.Completed,
                warningFinding),
            CreateSourceResult(
                VaultHealthSourceId.MigrationLifecycle,
                VaultHealthSourceCompletion.Completed),
            CreateSourceResult(
                VaultHealthSourceId.RestoreLifecycle,
                VaultHealthSourceCompletion.Completed)
        ];

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(VaultHealthState.Warning, assessment.State);
        Assert.Equal(
            VaultHealthAssessmentCompleteness.Complete,
            assessment.Completeness);
        Assert.Contains(warningFinding, assessment.Findings);
        Assert.Contains(unverifiedUnsafeFinding, assessment.Findings);
    }

    /// <summary>
    /// Verifies that informational findings do not independently downgrade
    /// a complete assessment.
    /// </summary>
    [Fact]
    public void Aggregate_WhenOnlyVerifiedInformationalFindingsExist_ReturnsHealthyAssessment()
    {
        // Arrange
        VaultHealthFinding informationalFinding =
            CreateFinding(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Informational,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthRecommendedAction.SafeToContinue);

        VaultHealthSourceResult[] sourceResults =
            CreateAllCompletedSources(
                CreateSourceResult(
                    VaultHealthSourceId.DatabaseIntegrity,
                    VaultHealthSourceCompletion.Completed,
                    informationalFinding));

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(VaultHealthState.Healthy, assessment.State);
        Assert.Equal(
            VaultHealthAssessmentCompleteness.Complete,
            assessment.Completeness);
        Assert.Equal(
            VaultHealthRecommendedAction.SafeToContinue,
            assessment.RecommendedAction);
        Assert.Contains(informationalFinding, assessment.Findings);
    }

    /// <summary>
    /// Verifies that an empty source collection identifies all required
    /// source checks as incomplete.
    /// </summary>
    [Fact]
    public void Aggregate_WhenNoSourceResultsAreProvided_MarksAllRequiredSourcesIncomplete()
    {
        // Arrange
        VaultHealthSourceResult[] sourceResults = [];

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(VaultHealthState.Indeterminate, assessment.State);
        Assert.Equal(
            VaultHealthAssessmentCompleteness.Incomplete,
            assessment.Completeness);
        Assert.Equal(
            VaultHealthRecommendedAction.ContinueWithCaution,
            assessment.RecommendedAction);
        Assert.Equal(4, assessment.IncompleteSourceIds.Count);
        Assert.Empty(assessment.SourceResults);
        Assert.Empty(assessment.Findings);
    }

    /// <summary>
    /// Verifies that duplicate results from a source are rejected.
    /// </summary>
    [Fact]
    public void Aggregate_WhenDuplicateSourceResultsAreProvided_ThrowsArgumentException()
    {
        // Arrange
        VaultHealthSourceResult firstResult =
            CreateSourceResult(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthSourceCompletion.Completed);

        VaultHealthSourceResult secondResult =
            CreateSourceResult(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthSourceCompletion.Incomplete);

        VaultHealthSourceResult[] sourceResults =
        [
            firstResult,
            secondResult
        ];

        // Act
        void act()
        {
            _ = VaultHealthAssessmentAggregator.Aggregate(sourceResults);
        }

        // Assert
        ArgumentException exception =
            Assert.Throws<ArgumentException>(act);

        Assert.Equal("sourceResults", exception.ParamName);
    }

    /// <summary>
    /// Verifies that a null source-results collection is rejected.
    /// </summary>
    [Fact]
    public void Aggregate_WhenSourceResultsAreNull_ThrowsArgumentNullException()
    {
        // Arrange
        IEnumerable<VaultHealthSourceResult> sourceResults = null!;

        // Act
        void act()
        {
            _ = VaultHealthAssessmentAggregator.Aggregate(sourceResults);
        }

        // Assert
        ArgumentNullException exception =
            Assert.Throws<ArgumentNullException>(act);

        Assert.Equal("sourceResults", exception.ParamName);
    }

    /// <summary>
    /// Verifies that null source-result entries are rejected.
    /// </summary>
    [Fact]
    public void Aggregate_WhenSourceResultsContainNull_ThrowsArgumentException()
    {
        // Arrange
        VaultHealthSourceResult[] sourceResults =
        [
            null!
        ];

        // Act
        void act()
        {
            _ = VaultHealthAssessmentAggregator.Aggregate(sourceResults);
        }

        // Assert
        ArgumentException exception =
            Assert.Throws<ArgumentException>(act);

        Assert.Equal("sourceResults", exception.ParamName);
    }

    /// <summary>
    /// Verifies that source results are returned in stable source-identifier order.
    /// </summary>
    [Fact]
    public void Aggregate_WhenSourceResultsAreProvidedInDifferentOrders_ReturnsStableSourceOrder()
    {
        // Arrange
        VaultHealthSourceResult[] sourceResults =
            [.. CreateAllCompletedSources().Reverse()];

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(
            [
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthSourceId.MigrationLifecycle,
                VaultHealthSourceId.RestoreLifecycle
            ],
            assessment.SourceResults.Select(
                static result => result.SourceId));
    }

    /// <summary>
    /// Verifies that findings from different sources are returned in stable order.
    /// </summary>
    [Fact]
    public void Aggregate_WhenFindingsAreReportedInDifferentSourceOrders_ReturnsStableFindingOrder()
    {
        // Arrange
        VaultHealthFinding databaseFinding =
            CreateFinding(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Informational,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthRecommendedAction.SafeToContinue);

        VaultHealthFinding restoreFinding =
            CreateFinding(
                VaultHealthSourceId.RestoreLifecycle,
                VaultHealthFindingCategory.RestoreLifecycle,
                VaultHealthFindingSeverity.Informational,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthRecommendedAction.SafeToContinue);

        VaultHealthSourceResult[] sourceResults =
        [
            CreateSourceResult(
                VaultHealthSourceId.RestoreLifecycle,
                VaultHealthSourceCompletion.Completed,
                restoreFinding),
            CreateSourceResult(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthSourceCompletion.Completed,
                databaseFinding),
            CreateSourceResult(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthSourceCompletion.Completed),
            CreateSourceResult(
                VaultHealthSourceId.MigrationLifecycle,
                VaultHealthSourceCompletion.Completed)
        ];

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(
            [
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthSourceId.RestoreLifecycle
            ],
            assessment.Findings.Select(
                static finding => finding.SourceId));
    }

    /// <summary>
    /// Verifies that the assessment exposes read-only snapshots of all collections.
    /// </summary>
    [Fact]
    public void Aggregate_WhenCollectionsAreExposed_PreventsCallerMutation()
    {
        // Arrange
        VaultHealthFinding finding =
            CreateFinding(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Warning,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthRecommendedAction.ContinueWithCaution);

        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(
                CreateAllCompletedSources(
                    CreateSourceResult(
                        VaultHealthSourceId.DatabaseIntegrity,
                        VaultHealthSourceCompletion.Completed,
                        finding)));

        ICollection<VaultHealthSourceResult> sourceResults =
            (ICollection<VaultHealthSourceResult>)assessment.SourceResults;

        ICollection<VaultHealthFinding> findings =
            (ICollection<VaultHealthFinding>)assessment.Findings;

        ICollection<VaultHealthSourceId> incompleteSourceIds =
            (ICollection<VaultHealthSourceId>)assessment.IncompleteSourceIds;

        // Act
        // Assert
        Assert.Throws<NotSupportedException>(() => sourceResults.Clear());
        Assert.Throws<NotSupportedException>(() => findings.Clear());
        Assert.Throws<NotSupportedException>(() => incompleteSourceIds.Clear());
    }

    /// <summary>
    /// Verifies that incomplete or unverified evidence raises a safe
    /// recommendation even when the source-provided action is permissive.
    /// </summary>
    [Theory]
    [InlineData(VaultHealthSourceCompletion.Incomplete, false)]
    [InlineData(VaultHealthSourceCompletion.Completed, true)]
    public void Aggregate_WhenEvidenceIsIncompleteOrUnverified_RequiresCaution(
        VaultHealthSourceCompletion completion,
        bool useUnverifiedFinding)
    {
        // Arrange
        VaultHealthSourceResult databaseResult;

        if (useUnverifiedFinding)
        {
            VaultHealthFinding finding =
                CreateFinding(
                    VaultHealthSourceId.DatabaseIntegrity,
                    VaultHealthFindingCategory.DatabaseIntegrity,
                    VaultHealthFindingSeverity.Informational,
                    VaultHealthEvidenceConfidence.Unverified,
                    VaultHealthRecommendedAction.SafeToContinue);

            databaseResult =
                CreateSourceResult(
                    VaultHealthSourceId.DatabaseIntegrity,
                    completion,
                    finding);
        }
        else
        {
            databaseResult =
                CreateSourceResult(
                    VaultHealthSourceId.DatabaseIntegrity,
                    completion);
        }

        VaultHealthSourceResult[] sourceResults =
            CreateAllCompletedSources(databaseResult);

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(
            VaultHealthRecommendedAction.ContinueWithCaution,
            assessment.RecommendedAction);
    }

    /// <summary>
    /// Verifies that the most restrictive explicit finding recommendation is retained.
    /// </summary>
    [Fact]
    public void Aggregate_WhenFindingsProvideDifferentRecommendations_UsesMostRestrictiveRecommendation()
    {
        // Arrange
        VaultHealthFinding cautionFinding =
            CreateFinding(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Warning,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthRecommendedAction.ContinueWithCaution);

        VaultHealthFinding stopFinding =
            CreateFinding(
                VaultHealthSourceId.RestoreLifecycle,
                VaultHealthFindingCategory.RestoreLifecycle,
                VaultHealthFindingSeverity.Informational,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthRecommendedAction.StopAndInvestigate);

        VaultHealthSourceResult[] sourceResults =
        [
            CreateSourceResult(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthSourceCompletion.Completed,
                cautionFinding),
            CreateSourceResult(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthSourceCompletion.Completed),
            CreateSourceResult(
                VaultHealthSourceId.MigrationLifecycle,
                VaultHealthSourceCompletion.Completed),
            CreateSourceResult(
                VaultHealthSourceId.RestoreLifecycle,
                VaultHealthSourceCompletion.Completed,
                stopFinding)
        ];

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        // Assert
        Assert.Equal(
            VaultHealthRecommendedAction.StopAndInvestigate,
            assessment.RecommendedAction);
    }

    /// <summary>
    /// Verifies startup observations are preserved separately and do not
    /// influence the aggregate health outcome or its source findings.
    /// </summary>
    [Fact]
    public void Aggregate_WhenStartupObservationsAreSupplied_PreservesSeparateImmutableSnapshot()
    {
        // Arrange
        VaultHealthSourceResult[] sourceResults =
            CreateAllCompletedSources();

        VaultHealthAssessment baseline =
            VaultHealthAssessmentAggregator.Aggregate(sourceResults);

        List<VaultStartupObservation> startupObservations =
        [
            new(VaultStartupObservationCode.MigrationCompleted),
            new(VaultStartupObservationCode.StartupRecoveryBlocked)
        ];

        // Act
        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(
                sourceResults,
                startupObservations);

        startupObservations.Add(
            new VaultStartupObservation(
                VaultStartupObservationCode.RestoreTerminalCleanupCompleted));

        // Assert
        Assert.Equal(baseline.State, assessment.State);
        Assert.Equal(baseline.Completeness, assessment.Completeness);
        Assert.Equal(baseline.RecommendedAction, assessment.RecommendedAction);
        Assert.Equal(baseline.SourceResults, assessment.SourceResults);
        Assert.Equal(baseline.Findings, assessment.Findings);
        Assert.Equal(baseline.IncompleteSourceIds, assessment.IncompleteSourceIds);

        Assert.Equal(
            [
                VaultStartupObservationCode.MigrationCompleted,
                VaultStartupObservationCode.StartupRecoveryBlocked
            ],
            assessment.StartupObservations.Select(
                static observation => observation.Code));

        ICollection<VaultStartupObservation> exposedObservations =
            (ICollection<VaultStartupObservation>)assessment.StartupObservations;

        Assert.Throws<NotSupportedException>(
            () => exposedObservations.Clear());
    }

    /// <summary>
    /// Verifies that a null startup-observation collection is rejected.
    /// </summary>
    [Fact]
    public void Aggregate_WhenStartupObservationsAreNull_ThrowsArgumentNullException()
    {
        // Arrange
        VaultHealthSourceResult[] sourceResults =
            CreateAllCompletedSources();

        IEnumerable<VaultStartupObservation> startupObservations = null!;

        // Act
        ArgumentNullException exception =
            Assert.Throws<ArgumentNullException>(
                () =>
                    VaultHealthAssessmentAggregator.Aggregate(
                        sourceResults,
                        startupObservations));

        // Assert
        Assert.Equal("startupObservations", exception.ParamName);
    }

    /// <summary>
    /// Verifies that null entries cannot enter the assessment observation snapshot.
    /// </summary>
    [Fact]
    public void Aggregate_WhenStartupObservationsContainNull_ThrowsArgumentException()
    {
        // Arrange
        VaultHealthSourceResult[] sourceResults =
            CreateAllCompletedSources();

        VaultStartupObservation[] startupObservations =
        [
            null!
        ];

        // Act
        ArgumentException exception =
            Assert.Throws<ArgumentException>(
                () =>
                    VaultHealthAssessmentAggregator.Aggregate(
                        sourceResults,
                        startupObservations));

        // Assert
        Assert.Equal("startupObservations", exception.ParamName);
    }

    /// <summary>
    /// Creates completed, finding-free results for all currently required sources.
    /// </summary>
    /// <param name="overrides">
    /// Optional source results that replace the default completed result for a source.
    /// </param>
    /// <returns>All required source results in stable source order.</returns>
    private static VaultHealthSourceResult[] CreateAllCompletedSources(
        params VaultHealthSourceResult[] overrides)
    {
        Dictionary<VaultHealthSourceId, VaultHealthSourceResult> overrideBySource =
            overrides.ToDictionary(
                static result => result.SourceId);

        VaultHealthSourceId[] requiredSourceIds =
        [
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceId.DocumentArtifactReconciliation,
            VaultHealthSourceId.MigrationLifecycle,
            VaultHealthSourceId.RestoreLifecycle
        ];

        return [.. requiredSourceIds
            .Select(
                sourceId =>
                {
                    if (overrideBySource.TryGetValue(
                            sourceId,
                            out VaultHealthSourceResult? sourceResult))
                    {
                        return sourceResult!;
                    }

                    return CreateSourceResult(
                        sourceId,
                        VaultHealthSourceCompletion.Completed);
                })];
    }

    /// <summary>
    /// Creates one immutable source result for an aggregation test.
    /// </summary>
    /// <param name="sourceId">The source identity.</param>
    /// <param name="completion">The source completion outcome.</param>
    /// <param name="findings">The findings established by the source.</param>
    /// <returns>The constructed source result.</returns>
    private static VaultHealthSourceResult CreateSourceResult(
        VaultHealthSourceId sourceId,
        VaultHealthSourceCompletion completion,
        params VaultHealthFinding[] findings)
    {
        return new VaultHealthSourceResult(
            sourceId,
            completion,
            findings);
    }

    /// <summary>
    /// Creates a controlled finding using metadata appropriate to its
    /// authoritative source and evidence confidence.
    /// </summary>
    /// <param name="sourceId">The source that established the finding.</param>
    /// <param name="category">The affected vault-health category.</param>
    /// <param name="severity">The finding severity.</param>
    /// <param name="confidence">The confidence of the evidence.</param>
    /// <param name="recommendedAction">The explicit controlled guidance.</param>
    /// <returns>The constructed finding.</returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the source, category and confidence combination is unsupported.
    /// </exception>
    private static VaultHealthFinding CreateFinding(
        VaultHealthSourceId sourceId,
        VaultHealthFindingCategory category,
        VaultHealthFindingSeverity severity,
        VaultHealthEvidenceConfidence confidence,
        VaultHealthRecommendedAction recommendedAction)
    {
        // Keep test findings semantically attributed to their source.
        // The production finding constructor independently validates this mapping.
        (
            VaultHealthDiagnosticCode DiagnosticCode,
            VaultHealthPresentationId PresentationId,
            VaultHealthGuidanceId GuidanceId
        ) = (sourceId, category, confidence) switch
        {
            (
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthEvidenceConfidence.Verified
            ) =>
            (
                VaultHealthDiagnosticCode.DatabaseAccessUnavailable,
                VaultHealthPresentationId.DatabaseEvidenceUnavailable,
                VaultHealthGuidanceId.RetryDatabaseAssessment
            ),

            (
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthEvidenceConfidence.Unverified
            ) =>
            (
                VaultHealthDiagnosticCode.DatabaseIntegrityCheckIncomplete,
                VaultHealthPresentationId.DatabaseEvidenceUnavailable,
                VaultHealthGuidanceId.RetryDatabaseAssessment
            ),

            (
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthEvidenceConfidence.Verified
            ) =>
            (
                VaultHealthDiagnosticCode.DocumentArtifactMissing,
                VaultHealthPresentationId.DocumentArtifactMissing,
                VaultHealthGuidanceId.ReviewDocumentArtifact
            ),

            (
                VaultHealthSourceId.DocumentArtifactReconciliation,
                VaultHealthFindingCategory.DocumentArtifactConsistency,
                VaultHealthEvidenceConfidence.Unverified
            ) =>
            (
                VaultHealthDiagnosticCode.DocumentArtifactUnassociated,
                VaultHealthPresentationId.DocumentArtifactUnassociated,
                VaultHealthGuidanceId.PreserveUnverifiedArtifact
            ),

            (
                VaultHealthSourceId.MigrationLifecycle,
                VaultHealthFindingCategory.MigrationLifecycle,
                VaultHealthEvidenceConfidence.Verified
            ) =>
            (
                VaultHealthDiagnosticCode.MigrationPlaintextBackupRetained,
                VaultHealthPresentationId.ResidualPlaintextMigrationBackup,
                VaultHealthGuidanceId.InvestigateMigrationState
            ),

            (
                VaultHealthSourceId.MigrationLifecycle,
                VaultHealthFindingCategory.MigrationLifecycle,
                VaultHealthEvidenceConfidence.Unverified
            ) =>
            (
                VaultHealthDiagnosticCode.MigrationArtifactAmbiguous,
                VaultHealthPresentationId.AmbiguousMigrationArtifact,
                VaultHealthGuidanceId.InvestigateMigrationState
            ),

            (
                VaultHealthSourceId.RestoreLifecycle,
                VaultHealthFindingCategory.RestoreLifecycle,
                VaultHealthEvidenceConfidence.Verified
            ) =>
            (
                VaultHealthDiagnosticCode.RestoreLifecycleStateUnexpected,
                VaultHealthPresentationId.UnexpectedRestoreLifecycleState,
                VaultHealthGuidanceId.InvestigateRestoreState
            ),

            (
                VaultHealthSourceId.RestoreLifecycle,
                VaultHealthFindingCategory.RestoreLifecycle,
                VaultHealthEvidenceConfidence.Unverified
            ) =>
            (
                VaultHealthDiagnosticCode.RestoreLifecycleEvidenceUnavailable,
                VaultHealthPresentationId.RestoreLifecycleEvidenceUnavailable,
                VaultHealthGuidanceId.InvestigateRestoreState
            ),

            _ => throw new ArgumentException(
                "The source, category and confidence combination is unsupported by the test finding factory.",
                nameof(category))
        };

        return new VaultHealthFinding(
            sourceId,
            category,
            severity,
            confidence,
            DiagnosticCode,
            PresentationId,
            GuidanceId,
            recommendedAction);
    }
}
