using DeskVault.Application.Vaults.Queries.AssessVaultHealth;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies cross-field consistency and safety invariants of vault-health findings.
/// </summary>
public sealed class VaultHealthFindingContractTests
{
    /// <summary>
    /// Verifies that every supported diagnostic maps to its authoritative
    /// source, category, confidence, presentation and guidance identifiers.
    /// </summary>
    /// <param name="sourceId">The expected authoritative source.</param>
    /// <param name="category">The expected finding category.</param>
    /// <param name="diagnosticCode">The supported diagnostic identifier.</param>
    /// <param name="presentationId">The expected presentation identifier.</param>
    /// <param name="guidanceId">The expected guidance identifier.</param>
    /// <param name="confidence">The required evidence confidence.</param>
    /// <param name="severity">The test finding severity.</param>
    /// <param name="recommendedAction">The compatible recommended action.</param>
    [Theory]
    [InlineData(
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed,
        VaultHealthPresentationId.DatabaseIntegrityFailure,
        VaultHealthGuidanceId.InvestigateDatabaseIntegrity,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthFindingSeverity.Unsafe,
        VaultHealthRecommendedAction.StopAndInvestigate)]
    [InlineData(
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthDiagnosticCode.DatabaseAccessUnavailable,
        VaultHealthPresentationId.DatabaseEvidenceUnavailable,
        VaultHealthGuidanceId.RetryDatabaseAssessment,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthFindingSeverity.Warning,
        VaultHealthRecommendedAction.ContinueWithCaution)]
    [InlineData(
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthDiagnosticCode.DatabaseKeyUnavailable,
        VaultHealthPresentationId.DatabaseKeyUnavailable,
        VaultHealthGuidanceId.RetryDatabaseAssessment,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthFindingSeverity.Warning,
        VaultHealthRecommendedAction.ContinueWithCaution)]
    [InlineData(
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthDiagnosticCode.DatabaseIntegrityCheckIncomplete,
        VaultHealthPresentationId.DatabaseEvidenceUnavailable,
        VaultHealthGuidanceId.RetryDatabaseAssessment,
        VaultHealthEvidenceConfidence.Unverified,
        VaultHealthFindingSeverity.Informational,
        VaultHealthRecommendedAction.SafeToContinue)]
    [InlineData(
        VaultHealthSourceId.DocumentArtifactReconciliation,
        VaultHealthFindingCategory.DocumentArtifactConsistency,
        VaultHealthDiagnosticCode.DocumentArtifactMissing,
        VaultHealthPresentationId.DocumentArtifactMissing,
        VaultHealthGuidanceId.ReviewDocumentArtifact,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthFindingSeverity.Warning,
        VaultHealthRecommendedAction.ContinueWithCaution)]
    [InlineData(
        VaultHealthSourceId.DocumentArtifactReconciliation,
        VaultHealthFindingCategory.DocumentArtifactConsistency,
        VaultHealthDiagnosticCode.DocumentArtifactOrphaned,
        VaultHealthPresentationId.DocumentArtifactOrphaned,
        VaultHealthGuidanceId.ReviewDocumentArtifact,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthFindingSeverity.Warning,
        VaultHealthRecommendedAction.ContinueWithCaution)]
    [InlineData(
        VaultHealthSourceId.DocumentArtifactReconciliation,
        VaultHealthFindingCategory.DocumentArtifactConsistency,
        VaultHealthDiagnosticCode.DocumentArtifactUnreadable,
        VaultHealthPresentationId.DocumentArtifactUnreadable,
        VaultHealthGuidanceId.ReviewDocumentArtifact,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthFindingSeverity.Warning,
        VaultHealthRecommendedAction.ContinueWithCaution)]
    [InlineData(
        VaultHealthSourceId.DocumentArtifactReconciliation,
        VaultHealthFindingCategory.DocumentArtifactConsistency,
        VaultHealthDiagnosticCode.DocumentArtifactPathMismatch,
        VaultHealthPresentationId.DocumentArtifactPathMismatch,
        VaultHealthGuidanceId.ReviewDocumentArtifact,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthFindingSeverity.Warning,
        VaultHealthRecommendedAction.ContinueWithCaution)]
    [InlineData(
        VaultHealthSourceId.DocumentArtifactReconciliation,
        VaultHealthFindingCategory.DocumentArtifactConsistency,
        VaultHealthDiagnosticCode.DocumentArtifactContentMismatch,
        VaultHealthPresentationId.DocumentArtifactContentMismatch,
        VaultHealthGuidanceId.ReviewDocumentArtifact,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthFindingSeverity.Warning,
        VaultHealthRecommendedAction.ContinueWithCaution)]
    [InlineData(
        VaultHealthSourceId.DocumentArtifactReconciliation,
        VaultHealthFindingCategory.DocumentArtifactConsistency,
        VaultHealthDiagnosticCode.DocumentArtifactUnassociated,
        VaultHealthPresentationId.DocumentArtifactUnassociated,
        VaultHealthGuidanceId.PreserveUnverifiedArtifact,
        VaultHealthEvidenceConfidence.Unverified,
        VaultHealthFindingSeverity.Informational,
        VaultHealthRecommendedAction.SafeToContinue)]
    [InlineData(
        VaultHealthSourceId.MigrationLifecycle,
        VaultHealthFindingCategory.MigrationLifecycle,
        VaultHealthDiagnosticCode.MigrationPlaintextBackupRetained,
        VaultHealthPresentationId.ResidualPlaintextMigrationBackup,
        VaultHealthGuidanceId.InvestigateMigrationState,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthFindingSeverity.Warning,
        VaultHealthRecommendedAction.ContinueWithCaution)]
    [InlineData(
        VaultHealthSourceId.MigrationLifecycle,
        VaultHealthFindingCategory.MigrationLifecycle,
        VaultHealthDiagnosticCode.MigrationArtifactAmbiguous,
        VaultHealthPresentationId.AmbiguousMigrationArtifact,
        VaultHealthGuidanceId.InvestigateMigrationState,
        VaultHealthEvidenceConfidence.Unverified,
        VaultHealthFindingSeverity.Informational,
        VaultHealthRecommendedAction.SafeToContinue)]
    [InlineData(
        VaultHealthSourceId.RestoreLifecycle,
        VaultHealthFindingCategory.RestoreLifecycle,
        VaultHealthDiagnosticCode.RestoreLifecycleStateUnexpected,
        VaultHealthPresentationId.UnexpectedRestoreLifecycleState,
        VaultHealthGuidanceId.InvestigateRestoreState,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthFindingSeverity.Warning,
        VaultHealthRecommendedAction.ContinueWithCaution)]
    [InlineData(
        VaultHealthSourceId.RestoreLifecycle,
        VaultHealthFindingCategory.RestoreLifecycle,
        VaultHealthDiagnosticCode.RestoreLifecycleEvidenceUnavailable,
        VaultHealthPresentationId.RestoreLifecycleEvidenceUnavailable,
        VaultHealthGuidanceId.InvestigateRestoreState,
        VaultHealthEvidenceConfidence.Unverified,
        VaultHealthFindingSeverity.Informational,
        VaultHealthRecommendedAction.SafeToContinue)]
    public void Constructor_WhenDiagnosticMetadataIsConsistent_AcceptsFinding(
        VaultHealthSourceId sourceId,
        VaultHealthFindingCategory category,
        VaultHealthDiagnosticCode diagnosticCode,
        VaultHealthPresentationId presentationId,
        VaultHealthGuidanceId guidanceId,
        VaultHealthEvidenceConfidence confidence,
        VaultHealthFindingSeverity severity,
        VaultHealthRecommendedAction recommendedAction)
    {
        // Arrange

        // Act
        var finding = new VaultHealthFinding(
            sourceId,
            category,
            severity,
            confidence,
            diagnosticCode,
            presentationId,
            guidanceId,
            recommendedAction);

        // Assert
        Assert.Equal(sourceId, finding.SourceId);
        Assert.Equal(category, finding.Category);
        Assert.Equal(severity, finding.Severity);
        Assert.Equal(confidence, finding.EvidenceConfidence);
        Assert.Equal(diagnosticCode, finding.DiagnosticCode);
        Assert.Equal(presentationId, finding.PresentationId);
        Assert.Equal(guidanceId, finding.GuidanceId);
        Assert.Equal(recommendedAction, finding.RecommendedAction);
    }

    /// <summary>
    /// Verifies that diagnostic metadata cannot be attributed to the wrong
    /// source, category, confidence, presentation or guidance identifier.
    /// </summary>
    /// <param name="expectedParameterName">The constructor parameter rejected.</param>
    /// <param name="sourceId">The supplied source identity.</param>
    /// <param name="category">The supplied finding category.</param>
    /// <param name="diagnosticCode">The supplied diagnostic identifier.</param>
    /// <param name="presentationId">The supplied presentation identifier.</param>
    /// <param name="guidanceId">The supplied guidance identifier.</param>
    /// <param name="confidence">The supplied evidence confidence.</param>
    [Theory]
    [InlineData(
        "sourceId",
        VaultHealthSourceId.RestoreLifecycle,
        VaultHealthFindingCategory.RestoreLifecycle,
        VaultHealthDiagnosticCode.DatabaseAccessUnavailable,
        VaultHealthPresentationId.DatabaseEvidenceUnavailable,
        VaultHealthGuidanceId.RetryDatabaseAssessment,
        VaultHealthEvidenceConfidence.Verified)]
    [InlineData(
        "category",
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DocumentArtifactConsistency,
        VaultHealthDiagnosticCode.DatabaseAccessUnavailable,
        VaultHealthPresentationId.DatabaseEvidenceUnavailable,
        VaultHealthGuidanceId.RetryDatabaseAssessment,
        VaultHealthEvidenceConfidence.Verified)]
    [InlineData(
        "presentationId",
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthDiagnosticCode.DatabaseAccessUnavailable,
        VaultHealthPresentationId.DatabaseIntegrityFailure,
        VaultHealthGuidanceId.RetryDatabaseAssessment,
        VaultHealthEvidenceConfidence.Verified)]
    [InlineData(
        "guidanceId",
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthDiagnosticCode.DatabaseAccessUnavailable,
        VaultHealthPresentationId.DatabaseEvidenceUnavailable,
        VaultHealthGuidanceId.InvestigateDatabaseIntegrity,
        VaultHealthEvidenceConfidence.Verified)]
    [InlineData(
        "evidenceConfidence",
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthDiagnosticCode.DatabaseIntegrityCheckIncomplete,
        VaultHealthPresentationId.DatabaseEvidenceUnavailable,
        VaultHealthGuidanceId.RetryDatabaseAssessment,
        VaultHealthEvidenceConfidence.Verified)]
    public void Constructor_WhenDiagnosticMetadataIsInconsistent_ThrowsArgumentException(
        string expectedParameterName,
        VaultHealthSourceId sourceId,
        VaultHealthFindingCategory category,
        VaultHealthDiagnosticCode diagnosticCode,
        VaultHealthPresentationId presentationId,
        VaultHealthGuidanceId guidanceId,
        VaultHealthEvidenceConfidence confidence)
    {
        // Arrange

        // Act
        ArgumentException exception =
            Assert.Throws<ArgumentException>(
                () =>
                    new VaultHealthFinding(
                        sourceId,
                        category,
                        VaultHealthFindingSeverity.Warning,
                        confidence,
                        diagnosticCode,
                        presentationId,
                        guidanceId,
                        VaultHealthRecommendedAction.ContinueWithCaution));

        // Assert
        Assert.Equal(expectedParameterName, exception.ParamName);
    }

    /// <summary>
    /// Verifies that verified unsafe and warning findings cannot permit
    /// an action that is more permissive than their severity allows.
    /// </summary>
    /// <param name="severity">The verified finding severity.</param>
    /// <param name="recommendedAction">The incompatible recommendation.</param>
    [Theory]
    [InlineData(
        VaultHealthFindingSeverity.Unsafe,
        VaultHealthRecommendedAction.SafeToContinue)]
    [InlineData(
        VaultHealthFindingSeverity.Unsafe,
        VaultHealthRecommendedAction.ContinueWithCaution)]
    [InlineData(
        VaultHealthFindingSeverity.Warning,
        VaultHealthRecommendedAction.SafeToContinue)]
    public void Constructor_WhenVerifiedSeverityHasPermissiveAction_ThrowsArgumentException(
        VaultHealthFindingSeverity severity,
        VaultHealthRecommendedAction recommendedAction)
    {
        // Arrange
        bool isUnsafe = severity == VaultHealthFindingSeverity.Unsafe;

        VaultHealthDiagnosticCode diagnosticCode =
            isUnsafe
                ? VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed
                : VaultHealthDiagnosticCode.DatabaseAccessUnavailable;

        VaultHealthPresentationId presentationId =
            isUnsafe
                ? VaultHealthPresentationId.DatabaseIntegrityFailure
                : VaultHealthPresentationId.DatabaseEvidenceUnavailable;

        VaultHealthGuidanceId guidanceId =
            isUnsafe
                ? VaultHealthGuidanceId.InvestigateDatabaseIntegrity
                : VaultHealthGuidanceId.RetryDatabaseAssessment;

        // Act
        ArgumentException exception =
            Assert.Throws<ArgumentException>(
                () =>
                    new VaultHealthFinding(
                        VaultHealthSourceId.DatabaseIntegrity,
                        VaultHealthFindingCategory.DatabaseIntegrity,
                        severity,
                        VaultHealthEvidenceConfidence.Verified,
                        diagnosticCode,
                        presentationId,
                        guidanceId,
                        recommendedAction));

        // Assert
        Assert.Equal("recommendedAction", exception.ParamName);
    }

    /// <summary>
    /// Verifies that an unverified unsafe observation remains representable
    /// without being forced into a confirmed unsafe recommendation.
    /// </summary>
    [Fact]
    public void Constructor_WhenUnsafeEvidenceIsUnverified_AllowsUnverifiedGuidance()
    {
        // Arrange

        // Act
        var finding = new VaultHealthFinding(
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthFindingCategory.DatabaseIntegrity,
            VaultHealthFindingSeverity.Unsafe,
            VaultHealthEvidenceConfidence.Unverified,
            VaultHealthDiagnosticCode.DatabaseIntegrityCheckIncomplete,
            VaultHealthPresentationId.DatabaseEvidenceUnavailable,
            VaultHealthGuidanceId.RetryDatabaseAssessment,
            VaultHealthRecommendedAction.SafeToContinue);

        // Assert
        Assert.Equal(VaultHealthEvidenceConfidence.Unverified, finding.EvidenceConfidence);
        Assert.Equal(
            VaultHealthRecommendedAction.SafeToContinue,
            finding.RecommendedAction);
    }
}
