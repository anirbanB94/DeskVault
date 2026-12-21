using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Exceptions;
using DeskVault.Application.Documents.Queries.ReconcileDocumentArtifacts;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Domain.Documents;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Runtime.CompilerServices;
using System.Text.Json;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies the Application vault-health orchestrator, including source ordering,
/// incomplete-source behavior, document mapping, cancellation and session authorization.
/// </summary>
public sealed class AssessVaultHealthHandlerTests
{
    /// <summary>
    /// Verifies that all four required sources produce one healthy assessment
    /// and startup observations remain a separate collection.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenAllRequiredSourcesComplete_ReturnsHealthyAssessment()
    {
        // Arrange
        Mock<IApplicationSecuritySession> securitySession =
            CreateSecuritySession(
                ApplicationSecuritySessionState.Authenticated,
                revision: 7);

        VaultStartupObservation startupObservation =
            new(VaultStartupObservationCode.StartupRecoveryBlocked);

        Mock<IVaultStartupObservationReader> observationReader =
            CreateObservationReader([startupObservation]);

        AssessVaultHealthHandler handler =
            CreateHandler(
                CreateHealthySources(),
                securitySession.Object,
                observationReader.Object);

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(VaultHealthState.Healthy, assessment.State);
        Assert.Equal(
            VaultHealthAssessmentCompleteness.Complete,
            assessment.Completeness);
        Assert.Equal(
            VaultHealthRecommendedAction.SafeToContinue,
            assessment.RecommendedAction);

        VaultHealthSourceId[] expectedSourceIds =
        [
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceId.DocumentArtifactReconciliation,
            VaultHealthSourceId.MigrationLifecycle,
            VaultHealthSourceId.RestoreLifecycle
        ];

        Assert.Equal(
            expectedSourceIds,
            assessment.SourceResults.Select(static result => result.SourceId));

        Assert.Same(
            startupObservation,
            Assert.Single(assessment.StartupObservations));
    }

    /// <summary>
    /// Verifies health sources run sequentially in source-identifier order,
    /// even when dependency injection supplies them in another order.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenSourcesAreProvidedOutOfOrder_RunsSequentiallyInStableOrder()
    {
        // Arrange
        var executionOrder = new List<string>();

        IVaultHealthCheckSource[] sources =
        [
            CreateCompletedSource(
                VaultHealthSourceId.RestoreLifecycle,
                executionOrder),

            CreateCompletedSource(
                VaultHealthSourceId.MigrationLifecycle,
                executionOrder),

            CreateCompletedSource(
                VaultHealthSourceId.DatabaseIntegrity,
                executionOrder)
        ];

        AssessVaultHealthHandler handler =
            CreateHandler(
                sources,
                CreateSecuritySession().Object,
                executionOrder: executionOrder);

        // Act
        await handler.HandleAsync(
            new AssessVaultHealthQuery(),
            TestContext.Current.CancellationToken);

        // Assert
        string[] expectedOrder =
        [
            nameof(VaultHealthSourceId.DatabaseIntegrity),
            "DocumentMetadata",
            "ArtifactEnumeration",
            nameof(VaultHealthSourceId.MigrationLifecycle),
            nameof(VaultHealthSourceId.RestoreLifecycle)
        ];

        Assert.Equal(expectedOrder, executionOrder);
    }

    /// <summary>
    /// Verifies that existing callers can continue to use the original
    /// cancellation-token overload after the progress-aware overload is introduced.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenCancellationTokenProvided_UsesCompatibilityOverload()
    {
        // Arrange
        AssessVaultHealthHandler handler =
            CreateHandler(
                CreateHealthySources(),
                CreateSecuritySession().Object);

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(VaultHealthState.Healthy, assessment.State);
    }

    /// <summary>
    /// Verifies that the Application orchestrator reports each actual health
    /// source stage in its deterministic execution order.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenProgressObserverProvided_ReportsStagesInDeterministicOrder()
    {
        // Arrange
        var reportedProgress = new List<VaultHealthProgress>();

        var progressObserver =
            new Mock<IProgress<VaultHealthProgress>>();

        progressObserver
            .Setup(observer => observer.Report(
                It.IsAny<VaultHealthProgress>()))
            .Callback<VaultHealthProgress>(reportedProgress.Add);

        AssessVaultHealthHandler handler =
            CreateHandler(
                CreateHealthySources(),
                CreateSecuritySession().Object);

        VaultHealthProgressStage[] expectedStages =
        [
            VaultHealthProgressStage.DatabaseIntegrity,
            VaultHealthProgressStage.DocumentArtifactReconciliation,
            VaultHealthProgressStage.MigrationLifecycle,
            VaultHealthProgressStage.RestoreLifecycle,
            VaultHealthProgressStage.FinalizingAssessment
        ];

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                progressObserver.Object,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(VaultHealthState.Healthy, assessment.State);

        Assert.Equal(
            expectedStages,
            reportedProgress.Select(static notification => notification.Stage));

        Assert.Equal(
            [true, true, true, true, false],
            reportedProgress.Select(static notification => notification.CanCancel));
    }

    /// <summary>
    /// Verifies that unregistered optional source stages are omitted while
    /// reconciliation and final aggregate-assessment finalization remain visible.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenOptionalSourcesAreNotRegistered_ReportsOnlyExecutedStagesAndFinalization()
    {
        // Arrange
        var reportedProgress = new List<VaultHealthProgress>();

        var progressObserver =
            new Mock<IProgress<VaultHealthProgress>>();

        progressObserver
            .Setup(observer => observer.Report(
                It.IsAny<VaultHealthProgress>()))
            .Callback<VaultHealthProgress>(reportedProgress.Add);

        AssessVaultHealthHandler handler =
            CreateHandler(
                [
                    CreateCompletedSource(
                        VaultHealthSourceId.DatabaseIntegrity)
                ],
                CreateSecuritySession().Object);

        VaultHealthProgressStage[] expectedStages =
        [
            VaultHealthProgressStage.DatabaseIntegrity,
            VaultHealthProgressStage.DocumentArtifactReconciliation,
            VaultHealthProgressStage.FinalizingAssessment
        ];

        // Act
        _ = await handler.HandleAsync(
            new AssessVaultHealthQuery(),
            progressObserver.Object,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            expectedStages,
            reportedProgress.Select(static notification => notification.Stage));

        Assert.Equal(
            [true, true, false],
            reportedProgress.Select(static notification => notification.CanCancel));
    }

    /// <summary>
    /// Verifies that a progress-observer failure does not interrupt the
    /// underlying read-only health assessment.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenProgressObserverThrows_ContinuesAssessment()
    {
        // Arrange
        var progressObserver =
            new Mock<IProgress<VaultHealthProgress>>();

        progressObserver
            .Setup(observer => observer.Report(
                It.IsAny<VaultHealthProgress>()))
            .Throws(new InvalidOperationException("observer-only-failure"));

        AssessVaultHealthHandler handler =
            CreateHandler(
                CreateHealthySources(),
                CreateSecuritySession().Object);

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                progressObserver.Object,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(VaultHealthState.Healthy, assessment.State);

        progressObserver.Verify(
            observer => observer.Report(
                It.IsAny<VaultHealthProgress>()),
            Times.Exactly(5));
    }

    /// <summary>
    /// Verifies an expected source-access failure becomes an incomplete
    /// unverified result while a confirmed finding from another source is retained.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenSourceThrowsExpectedOperationalFailure_PreservesOtherFindings()
    {
        // Arrange
        VaultHealthSourceResult databaseWarning =
            CreateDatabaseWarningResult();

        IVaultHealthCheckSource[] sources =
        [
            new DelegateHealthCheckSource(
                VaultHealthSourceId.DatabaseIntegrity,
                _ => Task.FromResult(databaseWarning)),

            new DelegateHealthCheckSource(
                VaultHealthSourceId.MigrationLifecycle,
                _ => Task.FromException<VaultHealthSourceResult>(
                    new IOException("sensitive-path-must-not-be-published"))),

            CreateCompletedSource(
                VaultHealthSourceId.RestoreLifecycle)
        ];

        AssessVaultHealthHandler handler =
            CreateHandler(
                sources,
                CreateSecuritySession().Object);

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(VaultHealthState.Warning, assessment.State);
        Assert.Equal(
            VaultHealthAssessmentCompleteness.Incomplete,
            assessment.Completeness);
        Assert.Equal(
            VaultHealthRecommendedAction.ContinueWithCaution,
            assessment.RecommendedAction);

        Assert.Contains(
            assessment.Findings,
            static finding =>
                finding.DiagnosticCode ==
                VaultHealthDiagnosticCode.DatabaseAccessUnavailable);

        Assert.Contains(
            assessment.Findings,
            static finding =>
                finding.DiagnosticCode ==
                VaultHealthDiagnosticCode.MigrationArtifactAmbiguous);

        VaultHealthSourceResult migrationResult =
            Assert.Single(
                assessment.SourceResults,
                static result =>
                    result.SourceId == VaultHealthSourceId.MigrationLifecycle);

        Assert.Equal(
            VaultHealthSourceCompletion.Incomplete,
            migrationResult.Completion);
    }

    /// <summary>
    /// Verifies a required source that is not registered is reported as incomplete
    /// by the aggregate contract rather than silently treated as healthy.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenRequiredSourceIsNotRegistered_ReturnsIncompleteAssessment()
    {
        // Arrange
        IVaultHealthCheckSource[] sources =
        [
            CreateCompletedSource(
                VaultHealthSourceId.DatabaseIntegrity)
        ];

        AssessVaultHealthHandler handler =
            CreateHandler(
                sources,
                CreateSecuritySession().Object);

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthAssessmentCompleteness.Incomplete,
            assessment.Completeness);
        Assert.Equal(
            VaultHealthState.Indeterminate,
            assessment.State);

        VaultHealthSourceId[] expectedIncompleteSourceIds =
        [
            VaultHealthSourceId.MigrationLifecycle,
            VaultHealthSourceId.RestoreLifecycle
        ];

        Assert.Equal(
            expectedIncompleteSourceIds,
            assessment.IncompleteSourceIds);
    }

    /// <summary>
    /// Verifies an artifact without an associable document identity is mapped
    /// to an informational unverified finding rather than a verified orphan.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenArtifactHasNoAssociableDocumentId_MapsUnverifiedFinding()
    {
        // Arrange
        AssessVaultHealthHandler handler =
            CreateHandler(
                CreateHealthySources(),
                CreateSecuritySession().Object,
                artifactPaths: ["unassociated-artifact.bin"]);

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                TestContext.Current.CancellationToken);

        // Assert
        VaultHealthFinding finding =
            Assert.Single(assessment.Findings);

        Assert.Equal(
            VaultHealthDiagnosticCode.DocumentArtifactUnassociated,
            finding.DiagnosticCode);
        Assert.Equal(
            VaultHealthEvidenceConfidence.Unverified,
            finding.EvidenceConfidence);
        Assert.Equal(
            VaultHealthFindingSeverity.Informational,
            finding.Severity);
        Assert.Equal(
            VaultHealthGuidanceId.PreserveUnverifiedArtifact,
            finding.GuidanceId);

        Assert.Equal(
            VaultHealthAssessmentCompleteness.Complete,
            assessment.Completeness);
        Assert.Equal(
            VaultHealthState.Indeterminate,
            assessment.State);
        Assert.Equal(
            VaultHealthRecommendedAction.ContinueWithCaution,
            assessment.RecommendedAction);
    }

    /// <summary>
    /// Verifies the assessment is denied before invoking any source when
    /// the current application security session is not authenticated.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenSessionIsNotAuthenticated_RejectsBeforeSourceAccess()
    {
        // Arrange
        int sourceInvocationCount = 0;

        IVaultHealthCheckSource source =
            new DelegateHealthCheckSource(
                VaultHealthSourceId.DatabaseIntegrity,
                _ =>
                {
                    sourceInvocationCount++;

                    return Task.FromResult(
                        CreateCompletedSourceResult(
                            VaultHealthSourceId.DatabaseIntegrity));
                });

        Mock<IVaultStartupObservationReader> observationReader =
            CreateObservationReader();

        AssessVaultHealthHandler handler =
            CreateHandler(
                [source],
                CreateSecuritySession(
                    ApplicationSecuritySessionState.Locked,
                    revision: 9).Object,
                observationReader.Object);

        // Act
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () =>
                handler.HandleAsync(
                    new AssessVaultHealthQuery(),
                    TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(0, sourceInvocationCount);

        observationReader.Verify(
            reader => reader.ReadAll(),
            Times.Never);
    }

    /// <summary>
    /// Verifies the result is not returned when the session revision changes
    /// while the health sources are being assessed.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenAuthenticatedSessionRevisionChanges_RejectsAssessment()
    {
        // Arrange
        var securitySession =
            new Mock<IApplicationSecuritySession>(MockBehavior.Strict);

        securitySession
            .SetupSequence(session => session.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    revision: 12))
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    revision: 13));

        Mock<IVaultStartupObservationReader> observationReader =
            CreateObservationReader();

        AssessVaultHealthHandler handler =
            CreateHandler(
                CreateHealthySources(),
                securitySession.Object,
                observationReader.Object);

        // Act / Assert
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () =>
                handler.HandleAsync(
                    new AssessVaultHealthQuery(),
                    TestContext.Current.CancellationToken));

        observationReader.Verify(
            reader => reader.ReadAll(),
            Times.Once);
    }

    /// <summary>
    /// Verifies cancellation propagates unchanged and prevents subsequent
    /// sources and startup-observation publication from being observed.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenSourceCancels_PropagatesWithoutReturningPartialAssessment()
    {
        // Arrange
        using CancellationTokenSource cancellationSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                TestContext.Current.CancellationToken);

        var invokedSourceIds =
            new List<VaultHealthSourceId>();

        IVaultHealthCheckSource[] sources =
        [
            new DelegateHealthCheckSource(
                VaultHealthSourceId.DatabaseIntegrity,
                cancellationToken =>
                {
                    invokedSourceIds.Add(
                        VaultHealthSourceId.DatabaseIntegrity);

                    cancellationSource.Cancel();

                    return Task.FromException<VaultHealthSourceResult>(
                        new OperationCanceledException(cancellationToken));
                }),

            CreateCompletedSource(
                VaultHealthSourceId.MigrationLifecycle),

            CreateCompletedSource(
                VaultHealthSourceId.RestoreLifecycle)
        ];

        Mock<IVaultStartupObservationReader> observationReader =
            CreateObservationReader();

        AssessVaultHealthHandler handler =
            CreateHandler(
                sources,
                CreateSecuritySession().Object,
                observationReader.Object);

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () =>
                handler.HandleAsync(
                    new AssessVaultHealthQuery(),
                    cancellationSource.Token));

        // Assert
        Assert.Equal(
            [VaultHealthSourceId.DatabaseIntegrity],
            invokedSourceIds);

        observationReader.Verify(
            reader => reader.ReadAll(),
            Times.Never);
    }

    /// <summary>
    /// Verifies duplicate source identities are rejected during composition.
    /// </summary>
    [Fact]
    public void Constructor_WhenSourceIdentityIsDuplicated_ThrowsArgumentException()
    {
        // Arrange
        IVaultHealthCheckSource[] duplicateSources =
        [
            CreateCompletedSource(VaultHealthSourceId.DatabaseIntegrity),
            CreateCompletedSource(VaultHealthSourceId.DatabaseIntegrity)
        ];

        // Act
        ArgumentException exception =
            Assert.Throws<ArgumentException>(
                () =>
                    new AssessVaultHealthHandler(
                        duplicateSources,
                        CreateReconciliationHandler(),
                        CreateObservationReader().Object,
                        CreateSecuritySession().Object,
                        NullLogger<AssessVaultHealthHandler>.Instance));

        // Assert
        Assert.Equal("healthCheckSources", exception.ParamName);
    }

    /// <summary>
    /// Verifies that a session which becomes locked or unavailable during
    /// assessment cannot publish the computed result.
    /// </summary>
    /// <param name="finalState">The non-authorized session state at publication time.</param>
    /// <param name="finalRevision">The revision observed after the state transition.</param>
    [Theory]
    [InlineData(ApplicationSecuritySessionState.Locked, 13L)]
    [InlineData(ApplicationSecuritySessionState.Unavailable, 14L)]
    public async Task HandleAsync_WhenSessionBecomesLockedOrUnavailableBeforePublication_RejectsAssessment(
        ApplicationSecuritySessionState finalState,
        long finalRevision)
    {
        // Arrange
        var securitySession =
            new Mock<IApplicationSecuritySession>(MockBehavior.Strict);

        securitySession
            .SetupSequence(session => session.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    revision: 12))
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    finalState,
                    finalRevision));

        Mock<IVaultStartupObservationReader> observationReader =
            CreateObservationReader();

        AssessVaultHealthHandler handler =
            CreateHandler(
                CreateHealthySources(),
                securitySession.Object,
                observationReader.Object);

        // Act
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () =>
                handler.HandleAsync(
                    new AssessVaultHealthQuery(),
                    TestContext.Current.CancellationToken));

        // Assert
        observationReader.Verify(
            reader => reader.ReadAll(),
            Times.Once);
    }

    /// <summary>
    /// Verifies that an unexpected programming or source-contract failure
    /// propagates instead of being converted into incomplete health evidence.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenSourceThrowsUnexpectedFailure_PropagatesException()
    {
        // Arrange
        const string unexpectedFailureMessage =
            "Unexpected health source failure.";

        IVaultHealthCheckSource[] sources =
        [
            new DelegateHealthCheckSource(
                VaultHealthSourceId.DatabaseIntegrity,
                _ => Task.FromException<VaultHealthSourceResult>(
                    new InvalidOperationException(unexpectedFailureMessage)))
        ];

        AssessVaultHealthHandler handler =
            CreateHandler(
                sources,
                CreateSecuritySession().Object);

        // Act
        InvalidOperationException exception =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () =>
                    handler.HandleAsync(
                        new AssessVaultHealthQuery(),
                        TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            unexpectedFailureMessage,
            exception.Message);
    }

    /// <summary>
    /// Verifies that a registered source cannot return evidence attributed
    /// to another source identity.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenSourceReturnsDifferentSourceIdentity_RejectsResult()
    {
        // Arrange
        IVaultHealthCheckSource[] sources =
        [
            new DelegateHealthCheckSource(
                VaultHealthSourceId.DatabaseIntegrity,
                _ => Task.FromResult(
                    CreateCompletedSourceResult(
                        VaultHealthSourceId.MigrationLifecycle)))
        ];

        AssessVaultHealthHandler handler =
            CreateHandler(
                sources,
                CreateSecuritySession().Object);

        // Act and assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () =>
                handler.HandleAsync(
                    new AssessVaultHealthQuery(),
                    TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies all document-artifact reconciliation statuses map to controlled
    /// diagnostics and that no artifact paths, document identifiers or raw
    /// reconciliation descriptions enter the aggregate assessment.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenReconciliationReturnsDocumentArtifactStatuses_MapsControlledFindingsWithoutArtifactDetails()
    {
        // Arrange
        Guid missingArtifactDocumentId = Guid.NewGuid();
        Guid pathMismatchDocumentId = Guid.NewGuid();
        Guid unreadableArtifactDocumentId = Guid.NewGuid();
        Guid contentMismatchDocumentId = Guid.NewGuid();
        Guid orphanedArtifactDocumentId = Guid.NewGuid();

        Document[] documents =
        [
            CreateHealthDocument(
                missingArtifactDocumentId,
                "missing-artifact"),

            CreateHealthDocument(
                pathMismatchDocumentId,
                "path-mismatch"),

            CreateHealthDocument(
                unreadableArtifactDocumentId,
                "unreadable-artifact"),

            CreateHealthDocument(
                contentMismatchDocumentId,
                "content-mismatch")
        ];

        string orphanedArtifactPath =
            Path.Combine(
                Path.GetTempPath(),
                "DeskVault-health-assessment-private",
                $"{orphanedArtifactDocumentId:D}.dvdoc");

        string unassociatedArtifactPath =
            Path.Combine(
                Path.GetTempPath(),
                "DeskVault-health-assessment-private",
                "unassociated-private-artifact.bin");

        ReconcileDocumentArtifactsHandler reconciliationHandler =
            CreateReconciliationHandlerWithDocumentScenarios(
                documents,
                missingArtifactDocumentId,
                pathMismatchDocumentId,
                unreadableArtifactDocumentId,
                contentMismatchDocumentId,
                [
                    orphanedArtifactPath,
                    unassociatedArtifactPath
                ]);

        AssessVaultHealthHandler handler =
            CreateHandler(
                CreateHealthySources(),
                CreateSecuritySession().Object,
                reconciliationHandler: reconciliationHandler);

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                TestContext.Current.CancellationToken);

        // Assert
        VaultHealthDiagnosticCode[] expectedDiagnosticCodes =
        [
            VaultHealthDiagnosticCode.DocumentArtifactMissing,
            VaultHealthDiagnosticCode.DocumentArtifactPathMismatch,
            VaultHealthDiagnosticCode.DocumentArtifactUnreadable,
            VaultHealthDiagnosticCode.DocumentArtifactContentMismatch,
            VaultHealthDiagnosticCode.DocumentArtifactOrphaned,
            VaultHealthDiagnosticCode.DocumentArtifactUnassociated
        ];

        Assert.Equal(
            expectedDiagnosticCodes.OrderBy(static code => (int)code),
            assessment.Findings
                .Select(static finding => finding.DiagnosticCode)
                .OrderBy(static code => (int)code));

        foreach (VaultHealthFinding finding in assessment.Findings)
        {
            Assert.Equal(
                VaultHealthSourceId.DocumentArtifactReconciliation,
                finding.SourceId);

            if (finding.DiagnosticCode ==
                VaultHealthDiagnosticCode.DocumentArtifactUnassociated)
            {
                Assert.Equal(
                    VaultHealthEvidenceConfidence.Unverified,
                    finding.EvidenceConfidence);

                Assert.Equal(
                    VaultHealthFindingSeverity.Informational,
                    finding.Severity);

                Assert.Equal(
                    VaultHealthGuidanceId.PreserveUnverifiedArtifact,
                    finding.GuidanceId);

                continue;
            }

            Assert.Equal(
                VaultHealthEvidenceConfidence.Verified,
                finding.EvidenceConfidence);

            // The diagnostic contract fixes the approved guidance identifier.
            // Severity remains determined by the reconciliation mapping.
            Assert.Equal(
                VaultHealthGuidanceId.ReviewDocumentArtifact,
                finding.GuidanceId);
        }

        string serializedAssessment =
            JsonSerializer.Serialize(assessment);

        foreach (Document document in documents)
        {
            Assert.False(
                serializedAssessment.Contains(
                    document.StoredFilePath,
                    StringComparison.Ordinal));

            Assert.False(
                serializedAssessment.Contains(
                    document.Id.ToString("D"),
                    StringComparison.OrdinalIgnoreCase));
        }

        Assert.False(
            serializedAssessment.Contains(
                orphanedArtifactPath,
                StringComparison.Ordinal));

        Assert.False(
            serializedAssessment.Contains(
                orphanedArtifactDocumentId.ToString("D"),
                StringComparison.OrdinalIgnoreCase));

        Assert.False(
            serializedAssessment.Contains(
                unassociatedArtifactPath,
                StringComparison.Ordinal));

        Assert.False(
            serializedAssessment.Contains(
                "The encrypted artifact has no corresponding persisted document record.",
                StringComparison.Ordinal));
    }

    /// <summary>
    /// Creates a handler with the real document reconciler and controlled
    /// source, session, observation-reader and logger dependencies.
    /// </summary>
    /// <param name="sources">The source implementations supplied to the orchestrator.</param>
    /// <param name="securitySession">The current application security session.</param>
    /// <param name="observationReader">The startup-observation reader, when supplied.</param>
    /// <param name="artifactPaths">The artifact paths returned by the reconciler test enumerator.</param>
    /// <param name="executionOrder">An optional sequence used to verify sequential execution.</param>
    /// <returns>A fully constructed Application health handler.</returns>
    private static AssessVaultHealthHandler CreateHandler(
        IEnumerable<IVaultHealthCheckSource> sources,
        IApplicationSecuritySession securitySession,
        IVaultStartupObservationReader? observationReader = null,
        IEnumerable<string>? artifactPaths = null,
        List<string>? executionOrder = null,
        ReconcileDocumentArtifactsHandler? reconciliationHandler = null)
    {
        return new AssessVaultHealthHandler(
            sources,
            reconciliationHandler ??
                CreateReconciliationHandler(
                    artifactPaths,
                    executionOrder),
            observationReader ?? CreateObservationReader().Object,
            securitySession,
            NullLogger<AssessVaultHealthHandler>.Instance);
    }

    /// <summary>
    /// Creates the authoritative reconciliation handler with strict test
    /// dependencies and a no-op document-lease implementation.
    /// </summary>
    /// <param name="artifactPaths">The paths returned by incremental enumeration.</param>
    /// <param name="executionOrder">An optional sequence used to record reconciler activity.</param>
    /// <returns>The document reconciliation handler used by the health assessment.</returns>
    private static ReconcileDocumentArtifactsHandler CreateReconciliationHandler(
        IEnumerable<string>? artifactPaths = null,
        List<string>? executionOrder = null)
    {
        string[] paths =
            artifactPaths?.ToArray() ?? [];

        var repository =
            new Mock<IDocumentRepository>(MockBehavior.Strict);

        repository
            .Setup(
                documentRepository =>
                    documentRepository.GetPageAsync(
                        It.IsAny<DocumentPageCursor?>(),
                        It.IsAny<int>(),
                        It.IsAny<CancellationToken>()))
            .Returns(
                (DocumentPageCursor? cursor, int pageSize, CancellationToken cancellationToken) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    executionOrder?.Add("DocumentMetadata");

                    return Task.FromResult<IReadOnlyList<Document>>(
                        []);
                });

        var artifactEnumerator =
            new Mock<IDocumentArtifactEnumerator>(MockBehavior.Strict);

        artifactEnumerator
            .Setup(
                enumerator =>
                    enumerator.EnumerateIncrementallyAsync(
                        It.IsAny<CancellationToken>()))
            .Returns(
                (CancellationToken cancellationToken) =>
                    EnumerateArtifactsAsync(
                        paths,
                        executionOrder,
                        cancellationToken));

        return new ReconcileDocumentArtifactsHandler(
            repository.Object,
            artifactEnumerator.Object,
            Mock.Of<IDocumentReader>(),
            Mock.Of<IStorageService>(),
            new DocumentProcessingOptions(),
            NullLogger<ReconcileDocumentArtifactsHandler>.Instance,
            new NoopDocumentArtifactCoordinator());
    }

    /// <summary>
    /// Creates a valid document record with an isolated canonical artifact path.
    /// </summary>
    /// <param name="documentId">The document identity.</param>
    /// <param name="pathMarker">A non-sensitive marker used to distinguish the test path.</param>
    /// <returns>A valid document record.</returns>
    private static Document CreateHealthDocument(
        Guid documentId,
        string pathMarker)
    {
        string storedFilePath =
            Path.Combine(
                Path.GetTempPath(),
                "DeskVault-health-assessment-private",
                pathMarker,
                $"{documentId:N}.dvdoc");

        return Document.Create(
            documentId,
            "health-test-document.txt",
            "Health test document",
            new string('A', 64),
            storedFilePath);
    }

    /// <summary>
    /// Creates the existing reconciliation handler with controlled document,
    /// artifact ownership, existence and content-validation outcomes.
    /// </summary>
    /// <param name="documents">The authoritative metadata page.</param>
    /// <param name="missingArtifactDocumentId">The document whose artifact is absent.</param>
    /// <param name="pathMismatchDocumentId">The document whose stored path is not owned.</param>
    /// <param name="unreadableArtifactDocumentId">The document whose existence check fails.</param>
    /// <param name="contentMismatchDocumentId">The document whose decrypted hash validation fails.</param>
    /// <param name="enumeratedArtifactPaths">The orphaned and unassociated paths to enumerate.</param>
    /// <returns>The existing coordinated reconciliation handler.</returns>
    private static ReconcileDocumentArtifactsHandler
        CreateReconciliationHandlerWithDocumentScenarios(
            IReadOnlyList<Document> documents,
            Guid missingArtifactDocumentId,
            Guid pathMismatchDocumentId,
            Guid unreadableArtifactDocumentId,
            Guid contentMismatchDocumentId,
            IReadOnlyList<string> enumeratedArtifactPaths)
    {
        Document[] documentSnapshot =
            [.. documents];

        string[] artifactPathSnapshot =
            [.. enumeratedArtifactPaths];

        var repository =
            new Mock<IDocumentRepository>(MockBehavior.Strict);

        repository
            .Setup(
                documentRepository =>
                    documentRepository.GetPageAsync(
                        It.IsAny<DocumentPageCursor?>(),
                        It.IsAny<int>(),
                        It.IsAny<CancellationToken>()))
            .Returns(
                (
                    DocumentPageCursor? cursor,
                    int pageSize,
                    CancellationToken cancellationToken) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    return Task.FromResult<IReadOnlyList<Document>>(
                        documentSnapshot);
                });

        repository
            .Setup(
                documentRepository =>
                    documentRepository.GetByIdAsync(
                        It.IsAny<Guid>(),
                        It.IsAny<CancellationToken>()))
            .Returns(
                (Guid documentId, CancellationToken cancellationToken) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    return Task.FromResult<Document?>(
                        documentSnapshot.SingleOrDefault(
                            document => document.Id == documentId));
                });

        var artifactEnumerator =
            new Mock<IDocumentArtifactEnumerator>(MockBehavior.Strict);

        artifactEnumerator
            .Setup(
                enumerator =>
                    enumerator.ExistsForDocument(
                        It.IsAny<Guid>()))
            .Returns(
                (Guid documentId) =>
                {
                    if (documentId == missingArtifactDocumentId)
                    {
                        return false;
                    }

                    if (documentId == unreadableArtifactDocumentId)
                    {
                        throw new IOException(
                            "The test artifact cannot be inspected.");
                    }

                    return true;
                });

        artifactEnumerator
            .Setup(
                enumerator =>
                    enumerator.EnumerateIncrementallyAsync(
                        It.IsAny<CancellationToken>()))
            .Returns(
                (CancellationToken cancellationToken) =>
                    EnumerateArtifactsAsync(
                        artifactPathSnapshot,
                        executionOrder: null,
                        cancellationToken));

        var storageService =
            new Mock<IStorageService>(MockBehavior.Strict);

        storageService
            .Setup(
                storage =>
                    storage.IsOwnedArtifactPath(
                        It.IsAny<Guid>(),
                        It.IsAny<string>()))
            .Returns(
                (Guid documentId, string storedFilePath) =>
                    documentId != pathMismatchDocumentId);

        var documentReader =
            new Mock<IDocumentReader>(MockBehavior.Strict);

        documentReader
            .Setup(
                reader =>
                    reader.ValidateContentHashAsync(
                        It.IsAny<Guid>(),
                        It.IsAny<string>(),
                        It.IsAny<long>(),
                        It.IsAny<CancellationToken>()))
            .Returns(
                (
                    Guid documentId,
                    string expectedSha256Hash,
                    long maximumPlaintextBytes,
                    CancellationToken cancellationToken) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    return documentId == contentMismatchDocumentId
                        ? Task.FromException(
                            new DocumentContentIntegrityException())
                        : Task.CompletedTask;
                });

        return new ReconcileDocumentArtifactsHandler(
            repository.Object,
            artifactEnumerator.Object,
            documentReader.Object,
            storageService.Object,
            new DocumentProcessingOptions(),
            NullLogger<ReconcileDocumentArtifactsHandler>.Instance,
            new NoopDocumentArtifactCoordinator());
    }

    /// <summary>
    /// Creates a controlled asynchronous artifact sequence for the reconciler.
    /// </summary>
    /// <param name="artifactPaths">The paths to enumerate.</param>
    /// <param name="executionOrder">An optional sequence used to record enumeration.</param>
    /// <param name="cancellationToken">Cancels enumeration.</param>
    /// <returns>The artifact paths in their supplied order.</returns>
    private static async IAsyncEnumerable<string> EnumerateArtifactsAsync(
        IReadOnlyList<string> artifactPaths,
        List<string>? executionOrder,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        executionOrder?.Add("ArtifactEnumeration");

        await Task.CompletedTask.ConfigureAwait(false);

        foreach (string artifactPath in artifactPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return artifactPath;
        }
    }

    /// <summary>
    /// Creates the three registered non-document health sources in reverse order
    /// so the orchestrator's stable execution order remains observable.
    /// </summary>
    /// <param name="executionOrder">An optional sequence receiving source invocations.</param>
    /// <returns>The registered health sources.</returns>
    private static IVaultHealthCheckSource[] CreateHealthySources(
        List<string>? executionOrder = null)
    {
        return
        [
            CreateCompletedSource(
                VaultHealthSourceId.RestoreLifecycle,
                executionOrder),

            CreateCompletedSource(
                VaultHealthSourceId.MigrationLifecycle,
                executionOrder),

            CreateCompletedSource(
                VaultHealthSourceId.DatabaseIntegrity,
                executionOrder)
        ];
    }

    /// <summary>
    /// Creates a successful health source that optionally records invocation order.
    /// </summary>
    /// <param name="sourceId">The stable identity reported by the source.</param>
    /// <param name="executionOrder">An optional sequence receiving the invocation.</param>
    /// <returns>A completed health-check source.</returns>
    private static DelegateHealthCheckSource CreateCompletedSource(
        VaultHealthSourceId sourceId,
        List<string>? executionOrder = null)
    {
        return new DelegateHealthCheckSource(
            sourceId,
            cancellationToken =>
            {
                cancellationToken.ThrowIfCancellationRequested();
                executionOrder?.Add(sourceId.ToString());

                return Task.FromResult(
                    CreateCompletedSourceResult(sourceId));
            });
    }

    /// <summary>
    /// Creates an empty completed source result for the supplied identity.
    /// </summary>
    /// <param name="sourceId">The stable source identity.</param>
    /// <returns>A completed source result without findings.</returns>
    private static VaultHealthSourceResult CreateCompletedSourceResult(
        VaultHealthSourceId sourceId)
    {
        return new VaultHealthSourceResult(
            sourceId,
            VaultHealthSourceCompletion.Completed,
            []);
    }

    /// <summary>
    /// Creates a verified database warning used to verify partial-result preservation.
    /// </summary>
    /// <returns>A completed database result containing one verified warning.</returns>
    private static VaultHealthSourceResult CreateDatabaseWarningResult()
    {
        VaultHealthFinding finding =
            new(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Warning,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthDiagnosticCode.DatabaseAccessUnavailable,
                VaultHealthPresentationId.DatabaseEvidenceUnavailable,
                VaultHealthGuidanceId.RetryDatabaseAssessment,
                VaultHealthRecommendedAction.ContinueWithCaution);

        return new VaultHealthSourceResult(
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceCompletion.Completed,
            [finding]);
    }

    /// <summary>
    /// Creates an authenticated application security session mock.
    /// </summary>
    /// <param name="state">The state exposed by the session.</param>
    /// <param name="revision">The current monotonically increasing revision.</param>
    /// <returns>A strict application security session mock.</returns>
    private static Mock<IApplicationSecuritySession> CreateSecuritySession(
        ApplicationSecuritySessionState state =
            ApplicationSecuritySessionState.Authenticated,
        long revision = 1)
    {
        var securitySession =
            new Mock<IApplicationSecuritySession>(MockBehavior.Strict);

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    state,
                    revision));

        return securitySession;
    }

    /// <summary>
    /// Creates a strict startup-observation reader mock.
    /// </summary>
    /// <param name="observations">The snapshot returned by the reader.</param>
    /// <returns>The configured reader mock.</returns>
    private static Mock<IVaultStartupObservationReader> CreateObservationReader(
        IReadOnlyList<VaultStartupObservation>? observations = null)
    {
        var reader =
            new Mock<IVaultStartupObservationReader>(MockBehavior.Strict);

        reader
            .Setup(observationReader => observationReader.ReadAll())
            .Returns(
                observations ?? []);

        return reader;
    }

    /// <summary>
    /// Supplies a test-controlled health source result or exception.
    /// </summary>
    private sealed class DelegateHealthCheckSource : IVaultHealthCheckSource
    {
        /// <summary>
        /// The asynchronous assessment operation supplied by the test.
        /// </summary>
        private readonly Func<CancellationToken, Task<VaultHealthSourceResult>>
            _assessAsync;

        /// <summary>
        /// Initializes the controlled health source.
        /// </summary>
        /// <param name="sourceId">The stable identity reported by the source.</param>
        /// <param name="assessAsync">The operation invoked by the orchestrator.</param>
        public DelegateHealthCheckSource(
            VaultHealthSourceId sourceId,
            Func<CancellationToken, Task<VaultHealthSourceResult>> assessAsync)
        {
            ArgumentNullException.ThrowIfNull(assessAsync);

            SourceId = sourceId;
            _assessAsync = assessAsync;
        }

        /// <inheritdoc />
        public VaultHealthSourceId SourceId { get; }

        /// <inheritdoc />
        public Task<VaultHealthSourceResult> AssessAsync(
            CancellationToken cancellationToken = default)
        {
            return _assessAsync(cancellationToken);
        }
    }

    /// <summary>
    /// Supplies a no-op document-artifact lease for tests that do not
    /// enumerate an artifact with an associable document identifier.
    /// </summary>
    private sealed class NoopDocumentArtifactCoordinator
        : IDocumentArtifactCoordinator
    {
        /// <inheritdoc />
        public Task<IAsyncDisposable> AcquireAsync(
            Guid documentId,
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult<IAsyncDisposable>(
                new NoopAsyncDisposable());
        }
    }

    /// <summary>
    /// Represents an asynchronously disposable test lease with no external resource.
    /// </summary>
    private sealed class NoopAsyncDisposable : IAsyncDisposable
    {
        /// <inheritdoc />
        public ValueTask DisposeAsync()
        {
            return ValueTask.CompletedTask;
        }
    }
}
