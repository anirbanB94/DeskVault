using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using System.Reflection;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies the immutable result and source contracts for vault-health checks.
/// </summary>
public sealed class VaultHealthSourceResultTests
{
    /// <summary>
    /// Verifies that a valid result preserves its source identity, completion and findings.
    /// </summary>
    [Fact]
    public void Constructor_WhenValuesAreValid_PreservesSourceCompletionAndFindings()
    {
        // Arrange
        VaultHealthFinding finding = CreateDatabaseFinding();

        // Act
        var result = new VaultHealthSourceResult(
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceCompletion.Completed,
            [finding]);

        // Assert
        Assert.Equal(
            VaultHealthSourceId.DatabaseIntegrity,
            result.SourceId);

        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            result.Completion);

        VaultHealthFinding actualFinding = Assert.Single(result.Findings);
        Assert.Same(finding, actualFinding);
    }

    /// <summary>
    /// Verifies that a completed source may legitimately return no findings.
    /// </summary>
    [Fact]
    public void Constructor_WhenCompletedSourceHasNoFindings_AcceptsEmptyCollection()
    {
        // Arrange
        VaultHealthFinding[] findings = [];

        // Act
        var result = new VaultHealthSourceResult(
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceCompletion.Completed,
            findings);

        // Assert
        Assert.Empty(result.Findings);
        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            result.Completion);
    }

    /// <summary>
    /// Verifies that verified findings are retained when the source is incomplete.
    /// </summary>
    [Fact]
    public void Constructor_WhenSourceIsIncomplete_PreservesEstablishedFindings()
    {
        // Arrange
        VaultHealthFinding finding = CreateDatabaseFinding();

        // Act
        var result = new VaultHealthSourceResult(
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceCompletion.Incomplete,
            [finding]);

        // Assert
        Assert.Equal(
            VaultHealthSourceCompletion.Incomplete,
            result.Completion);

        VaultHealthFinding actualFinding = Assert.Single(result.Findings);
        Assert.Same(finding, actualFinding);
        Assert.Equal(
            VaultHealthEvidenceConfidence.Verified,
            actualFinding.EvidenceConfidence);
    }

    /// <summary>
    /// Verifies that the result takes a defensive snapshot of the supplied collection.
    /// </summary>
    [Fact]
    public void Constructor_WhenInputCollectionChanges_PreservesOriginalSnapshot()
    {
        // Arrange
        VaultHealthFinding finding = CreateDatabaseFinding();
        var mutableFindings = new List<VaultHealthFinding>
        {
            finding
        };

        // Act
        var result = new VaultHealthSourceResult(
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceCompletion.Completed,
            mutableFindings);

        mutableFindings.Clear();

        // Assert
        VaultHealthFinding actualFinding = Assert.Single(result.Findings);
        Assert.Same(finding, actualFinding);
    }

    /// <summary>
    /// Verifies that callers cannot mutate the exposed findings collection.
    /// </summary>
    [Fact]
    public void Findings_WhenCallerAttemptsMutation_ThrowsNotSupportedException()
    {
        // Arrange
        VaultHealthFinding finding = CreateDatabaseFinding();

        var result = new VaultHealthSourceResult(
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceCompletion.Completed,
            [finding]);

        ICollection<VaultHealthFinding> findings =
            (ICollection<VaultHealthFinding>)result.Findings;

        // Act
        // Assert
        Assert.Throws<NotSupportedException>(
            () => findings.Add(CreateDatabaseFinding()));
    }

    /// <summary>
    /// Verifies that an undefined source identity is rejected.
    /// </summary>
    [Fact]
    public void Constructor_WhenSourceIdIsUndefined_ThrowsArgumentOutOfRangeException()
    {
        // Arrange
        VaultHealthSourceId invalidSourceId =
            (VaultHealthSourceId)999;

        // Act
        ArgumentOutOfRangeException exception =
            Assert.Throws<ArgumentOutOfRangeException>(
                () =>
                    new VaultHealthSourceResult(
                        invalidSourceId,
                        VaultHealthSourceCompletion.Completed,
                        []));

        // Assert
        Assert.Equal("sourceId", exception.ParamName);
    }

    /// <summary>
    /// Verifies that an undefined source-completion value is rejected.
    /// </summary>
    [Fact]
    public void Constructor_WhenCompletionIsUndefined_ThrowsArgumentOutOfRangeException()
    {
        // Arrange
        VaultHealthSourceCompletion invalidCompletion =
            (VaultHealthSourceCompletion)999;

        // Act
        ArgumentOutOfRangeException exception =
            Assert.Throws<ArgumentOutOfRangeException>(
                () =>
                    new VaultHealthSourceResult(
                        VaultHealthSourceId.DatabaseIntegrity,
                        invalidCompletion,
                        []));

        // Assert
        Assert.Equal("completion", exception.ParamName);
    }

    /// <summary>
    /// Verifies that a null findings collection is rejected.
    /// </summary>
    [Fact]
    public void Constructor_WhenFindingsAreNull_ThrowsArgumentNullException()
    {
        // Arrange
        IEnumerable<VaultHealthFinding> findings = null!;

        // Act
        ArgumentNullException exception =
            Assert.Throws<ArgumentNullException>(
                () =>
                    new VaultHealthSourceResult(
                        VaultHealthSourceId.DatabaseIntegrity,
                        VaultHealthSourceCompletion.Completed,
                        findings));

        // Assert
        Assert.Equal("findings", exception.ParamName);
    }

    /// <summary>
    /// Verifies that null entries are rejected instead of entering the result.
    /// </summary>
    [Fact]
    public void Constructor_WhenFindingsContainNull_ThrowsArgumentException()
    {
        // Arrange
        VaultHealthFinding[] findings =
        [
            null!
        ];

        // Act
        ArgumentException exception =
            Assert.Throws<ArgumentException>(
                () =>
                    new VaultHealthSourceResult(
                        VaultHealthSourceId.DatabaseIntegrity,
                        VaultHealthSourceCompletion.Completed,
                        findings));

        // Assert
        Assert.Equal("findings", exception.ParamName);
    }

    /// <summary>
    /// Verifies that findings cannot be attributed to a different source.
    /// </summary>
    [Fact]
    public void Constructor_WhenFindingBelongsToAnotherSource_ThrowsArgumentException()
    {
        // Arrange
        VaultHealthFinding finding = CreateDatabaseFinding();

        // Act
        ArgumentException exception =
            Assert.Throws<ArgumentException>(
                () =>
                    new VaultHealthSourceResult(
                        VaultHealthSourceId.RestoreLifecycle,
                        VaultHealthSourceCompletion.Completed,
                        [finding]));

        // Assert
        Assert.Equal("findings", exception.ParamName);
    }

    /// <summary>
    /// Verifies that the source contract exposes a read-only stable source identity.
    /// </summary>
    [Fact]
    public void SourceContract_ExposesReadOnlySourceIdentity()
    {
        // Arrange
        PropertyInfo? sourceIdProperty =
            typeof(IVaultHealthCheckSource).GetProperty(
                nameof(IVaultHealthCheckSource.SourceId));

        // Act
        // Assert
        Assert.NotNull(sourceIdProperty);
        Assert.Equal(
            typeof(VaultHealthSourceId),
            sourceIdProperty.PropertyType);

        Assert.Null(sourceIdProperty.SetMethod);
    }

    /// <summary>
    /// Verifies that the source contract accepts cancellation and returns a typed result.
    /// </summary>
    [Fact]
    public void SourceContract_AssessAsyncAcceptsCancellationAndReturnsTypedResult()
    {
        // Arrange
        MethodInfo? assessMethod =
            typeof(IVaultHealthCheckSource).GetMethod(
                nameof(IVaultHealthCheckSource.AssessAsync));

        // Act
        // Assert
        Assert.NotNull(assessMethod);

        Assert.Equal(
            typeof(Task<VaultHealthSourceResult>),
            assessMethod.ReturnType);

        ParameterInfo parameter =
            Assert.Single(assessMethod.GetParameters());

        Assert.Equal(
            typeof(CancellationToken),
            parameter.ParameterType);
    }

    /// <summary>
    /// Creates a valid verified database finding for source-result tests.
    /// </summary>
    /// <returns>A controlled database health finding.</returns>
    private static VaultHealthFinding CreateDatabaseFinding()
    {
        return new VaultHealthFinding(
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthFindingCategory.DatabaseIntegrity,
            VaultHealthFindingSeverity.Warning,
            VaultHealthEvidenceConfidence.Verified,
            VaultHealthDiagnosticCode.DatabaseAccessUnavailable,
            VaultHealthPresentationId.DatabaseEvidenceUnavailable,
            VaultHealthGuidanceId.RetryDatabaseAssessment,
            VaultHealthRecommendedAction.ContinueWithCaution);
    }
}
