using DeskVault.Application.Vaults.Queries.AssessVaultHealth;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies construction, validation and immutability of vault-health findings.
/// </summary>
public sealed class VaultHealthFindingTests
{
    /// <summary>
    /// Verifies that a valid finding preserves every controlled contract value.
    /// </summary>
    [Fact]
    public void Constructor_WhenValuesAreValid_PreservesAllContractValues()
    {
        // Arrange
        const VaultHealthSourceId expectedSource =
            VaultHealthSourceId.DatabaseIntegrity;

        const VaultHealthFindingCategory expectedCategory =
            VaultHealthFindingCategory.DatabaseIntegrity;

        const VaultHealthFindingSeverity expectedSeverity =
            VaultHealthFindingSeverity.Unsafe;

        const VaultHealthEvidenceConfidence expectedConfidence =
            VaultHealthEvidenceConfidence.Verified;

        const VaultHealthDiagnosticCode expectedDiagnostic =
            VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed;

        const VaultHealthPresentationId expectedPresentation =
            VaultHealthPresentationId.DatabaseIntegrityFailure;

        const VaultHealthGuidanceId expectedGuidance =
            VaultHealthGuidanceId.InvestigateDatabaseIntegrity;

        const VaultHealthRecommendedAction expectedAction =
            VaultHealthRecommendedAction.StopAndInvestigate;

        // Act
        var finding = new VaultHealthFinding(
            expectedSource,
            expectedCategory,
            expectedSeverity,
            expectedConfidence,
            expectedDiagnostic,
            expectedPresentation,
            expectedGuidance,
            expectedAction);

        // Assert
        Assert.Equal(expectedSource, finding.SourceId);
        Assert.Equal(expectedCategory, finding.Category);
        Assert.Equal(expectedSeverity, finding.Severity);
        Assert.Equal(expectedConfidence, finding.EvidenceConfidence);
        Assert.Equal(expectedDiagnostic, finding.DiagnosticCode);
        Assert.Equal(expectedPresentation, finding.PresentationId);
        Assert.Equal(expectedGuidance, finding.GuidanceId);
        Assert.Equal(expectedAction, finding.RecommendedAction);
    }

    /// <summary>
    /// Verifies that no public finding property exposes a setter.
    /// </summary>
    [Fact]
    public void Properties_WhenInspected_AreReadOnly()
    {
        // Arrange
        var properties = typeof(VaultHealthFinding).GetProperties();

        // Act
        var writableProperties =
            properties
                .Where(property => property.SetMethod is not null)
                .ToArray();

        // Assert
        Assert.Empty(writableProperties);
    }

    /// <summary>
    /// Verifies that an undefined enumeration value is rejected
    /// for every controlled finding field.
    /// </summary>
    [Theory]
    [InlineData(
        "sourceId",
        (VaultHealthSourceId)999,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthFindingSeverity.Warning,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed,
        VaultHealthPresentationId.DatabaseIntegrityFailure,
        VaultHealthGuidanceId.InvestigateDatabaseIntegrity,
        VaultHealthRecommendedAction.StopAndInvestigate)]
    [InlineData(
        "category",
        VaultHealthSourceId.DatabaseIntegrity,
        (VaultHealthFindingCategory)999,
        VaultHealthFindingSeverity.Warning,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed,
        VaultHealthPresentationId.DatabaseIntegrityFailure,
        VaultHealthGuidanceId.InvestigateDatabaseIntegrity,
        VaultHealthRecommendedAction.StopAndInvestigate)]
    [InlineData(
        "severity",
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        (VaultHealthFindingSeverity)999,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed,
        VaultHealthPresentationId.DatabaseIntegrityFailure,
        VaultHealthGuidanceId.InvestigateDatabaseIntegrity,
        VaultHealthRecommendedAction.StopAndInvestigate)]
    [InlineData(
        "evidenceConfidence",
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthFindingSeverity.Warning,
        (VaultHealthEvidenceConfidence)999,
        VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed,
        VaultHealthPresentationId.DatabaseIntegrityFailure,
        VaultHealthGuidanceId.InvestigateDatabaseIntegrity,
        VaultHealthRecommendedAction.StopAndInvestigate)]
    [InlineData(
        "diagnosticCode",
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthFindingSeverity.Warning,
        VaultHealthEvidenceConfidence.Verified,
        (VaultHealthDiagnosticCode)999,
        VaultHealthPresentationId.DatabaseIntegrityFailure,
        VaultHealthGuidanceId.InvestigateDatabaseIntegrity,
        VaultHealthRecommendedAction.StopAndInvestigate)]
    [InlineData(
        "presentationId",
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthFindingSeverity.Warning,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed,
        (VaultHealthPresentationId)999,
        VaultHealthGuidanceId.InvestigateDatabaseIntegrity,
        VaultHealthRecommendedAction.StopAndInvestigate)]
    [InlineData(
        "guidanceId",
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthFindingSeverity.Warning,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed,
        VaultHealthPresentationId.DatabaseIntegrityFailure,
        (VaultHealthGuidanceId)999,
        VaultHealthRecommendedAction.StopAndInvestigate)]
    [InlineData(
        "recommendedAction",
        VaultHealthSourceId.DatabaseIntegrity,
        VaultHealthFindingCategory.DatabaseIntegrity,
        VaultHealthFindingSeverity.Warning,
        VaultHealthEvidenceConfidence.Verified,
        VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed,
        VaultHealthPresentationId.DatabaseIntegrityFailure,
        VaultHealthGuidanceId.InvestigateDatabaseIntegrity,
        (VaultHealthRecommendedAction)999)]
    public void Constructor_WhenAContractValueIsUndefined_ThrowsArgumentOutOfRangeException(
        string expectedParameterName,
        VaultHealthSourceId sourceId,
        VaultHealthFindingCategory category,
        VaultHealthFindingSeverity severity,
        VaultHealthEvidenceConfidence evidenceConfidence,
        VaultHealthDiagnosticCode diagnosticCode,
        VaultHealthPresentationId presentationId,
        VaultHealthGuidanceId guidanceId,
        VaultHealthRecommendedAction recommendedAction)
    {
        // Arrange

        // Act
        ArgumentOutOfRangeException exception =
            Assert.Throws<ArgumentOutOfRangeException>(
                () =>
                    new VaultHealthFinding(
                        sourceId,
                        category,
                        severity,
                        evidenceConfidence,
                        diagnosticCode,
                        presentationId,
                        guidanceId,
                        recommendedAction));

        // Assert
        Assert.Equal(
            expectedParameterName,
            exception.ParamName);
    }
}
