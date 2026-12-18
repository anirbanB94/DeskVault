using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Queries.ReconcileDocumentArtifacts;
using DeskVault.Application.Interfaces;
using DeskVault.Domain.Documents;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Runtime.CompilerServices;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies the opt-in coordinated document-artifact health-assessment mode.
/// </summary>
/// <remarks>
/// These tests exercise the Application coordination boundary using deterministic
/// contract doubles. Existing reconciliation tests continue to cover the default
/// behavior used by legacy reconciliation and recovery callers.
/// </remarks>
public sealed class CoordinatedDocumentArtifactReconciliationTests
{
    /// <summary>
    /// Verifies that authoritative metadata is reread only after acquiring
    /// the document lifecycle lease.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenCoordinatedAssessmentUsesPagedMetadata_ReReadsRecordUnderLease()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        Document pagedDocument = CreateDocument(
            documentId,
            "stale-hash",
            Path.Combine("Documents", $"{documentId}-stale.dvault"));

        Document currentDocument = CreateDocument(
            documentId,
            "current-hash",
            Path.Combine("Documents", $"{documentId}.dvault"));

        bool leaseHeld = false;
        bool leaseDisposed = false;

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, [pagedDocument]);

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
            {
                Assert.True(leaseHeld);
                return Task.FromResult<Document?>(currentDocument);
            });

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
            {
                leaseHeld = true;

                return Task.FromResult<IAsyncDisposable>(
                    new TrackingLease(() =>
                    {
                        leaseHeld = false;
                        leaseDisposed = true;
                    }));
            });

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(
            artifactEnumerator,
            [],
            _ => true);

        var reader = new Mock<IDocumentReader>();
        reader
            .Setup(x => x.ValidateContentHashAsync(
                documentId,
                "current-hash",
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            reader,
            CreateStorageService(),
            coordinator);

        // Act
        ReconcileDocumentArtifactsResult result =
            await handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken);

        // Assert
        DocumentArtifactReconciliationResult finding =
            Assert.Single(result.Findings);

        Assert.True(result.IsComplete);
        Assert.Equal(
            DocumentArtifactReconciliationStatus.Matched,
            finding.Status);
        Assert.Equal(
            Path.GetFullPath(currentDocument.StoredFilePath),
            finding.ArtifactPath);
        Assert.True(leaseDisposed);

        reader.Verify(
            x => x.ValidateContentHashAsync(
                documentId,
                "current-hash",
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        reader.Verify(
            x => x.ValidateContentHashAsync(
                documentId,
                "stale-hash",
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a document removed while assessment waits for its lease
    /// is not reported from the stale metadata page.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenDocumentWasRemovedBeforeLeaseAcquisitionCompletes_SkipsStalePageEntry()
    {
        // Arrange
        Document pagedDocument = CreateDocument(
            Guid.NewGuid(),
            "stale-hash",
            Path.Combine("Documents", "stale-document.dvault"));

        bool leaseDisposed = false;

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, [pagedDocument]);

        repository
            .Setup(x => x.GetByIdAsync(
                pagedDocument.Id,
                It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<Document?>(null));

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                pagedDocument.Id,
                It.IsAny<CancellationToken>()))
            .Returns(
                Task.FromResult<IAsyncDisposable>(
                    new TrackingLease(() => leaseDisposed = true)));

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(artifactEnumerator, []);

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            new Mock<IDocumentReader>(),
            CreateStorageService(),
            coordinator);

        // Act
        ReconcileDocumentArtifactsResult result =
            await handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(result.Findings);
        Assert.True(result.IsComplete);
        Assert.True(leaseDisposed);

        artifactEnumerator.Verify(
            x => x.ExistsForDocument(It.IsAny<Guid>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that an enumerated artifact disappearing before coordinated
    /// revalidation is discarded rather than reported as a stale orphan.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenEnumeratedArtifactDisappearsBeforeRevalidation_DoesNotRetainStaleOrphan()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();
        string artifactPath = GetCanonicalArtifactPath(documentId);

        bool leaseHeld = false;
        bool leaseDisposed = false;

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, []);

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
            {
                Assert.True(leaseHeld);
                return Task.FromResult<Document?>(null);
            });

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
            {
                leaseHeld = true;

                return Task.FromResult<IAsyncDisposable>(
                    new TrackingLease(() =>
                    {
                        leaseHeld = false;
                        leaseDisposed = true;
                    }));
            });

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(
            artifactEnumerator,
            [artifactPath],
            _ =>
            {
                Assert.True(leaseHeld);
                return false;
            });

        var storage = CreateStorageService();
        storage
            .Setup(x => x.IsOwnedArtifactPath(
                documentId,
                artifactPath))
            .Returns((Guid _, string _) =>
            {
                Assert.True(leaseHeld);
                return true;
            });

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            new Mock<IDocumentReader>(),
            storage,
            coordinator);

        // Act
        ReconcileDocumentArtifactsResult result =
            await handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(result.Findings);
        Assert.True(result.IsComplete);
        Assert.True(leaseDisposed);

        artifactEnumerator.Verify(
            x => x.ExistsForDocument(documentId),
            Times.Once);
    }

    /// <summary>
    /// Verifies that an artifact currently associated with its document
    /// metadata is not classified as an orphan.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenEnumeratedArtifactIsCurrentlyAssociated_DoesNotReportOrphan()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();
        string artifactPath = GetCanonicalArtifactPath(documentId);

        Document currentDocument = CreateDocument(
            documentId,
            "current-hash",
            artifactPath);

        bool leaseHeld = false;

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, []);

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
            {
                Assert.True(leaseHeld);
                return Task.FromResult<Document?>(currentDocument);
            });

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
            {
                leaseHeld = true;

                return Task.FromResult<IAsyncDisposable>(
                    new TrackingLease(() => leaseHeld = false));
            });

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(
            artifactEnumerator,
            [artifactPath]);

        var storage = CreateStorageService();
        storage
            .Setup(x => x.IsOwnedArtifactPath(
                documentId,
                artifactPath))
            .Returns((Guid _, string _) =>
            {
                Assert.True(leaseHeld);
                return true;
            });

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            new Mock<IDocumentReader>(),
            storage,
            coordinator);

        // Act
        ReconcileDocumentArtifactsResult result =
            await handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(result.Findings);
        Assert.True(result.IsComplete);

        artifactEnumerator.Verify(
            x => x.ExistsForDocument(documentId),
            Times.Never);
    }

    /// <summary>
    /// Verifies that an enumerated candidate whose canonical ownership
    /// cannot be established makes the scan incomplete.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenEnumeratedArtifactIsNotOwned_DoesNotReportOrphan()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();
        string artifactPath = GetCanonicalArtifactPath(documentId);

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, []);

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<Document?>(null));

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns(
                Task.FromResult<IAsyncDisposable>(
                    new TrackingLease(() => { })));

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(
            artifactEnumerator,
            [artifactPath],
            _ => true);

        var storage = CreateStorageService();
        storage
            .Setup(x => x.IsOwnedArtifactPath(
                documentId,
                artifactPath))
            .Returns(false);

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            new Mock<IDocumentReader>(),
            storage,
            coordinator);

        // Act
        ReconcileDocumentArtifactsResult result =
            await handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(result.Findings);
        Assert.False(result.IsComplete);

        artifactEnumerator.Verify(
            x => x.ExistsForDocument(documentId),
            Times.Never);
    }

    /// <summary>
    /// Verifies that lease-acquisition failures make the result incomplete
    /// rather than producing a false missing-artifact finding.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenDocumentLeaseCannotBeAcquired_ReturnsIncompleteWithoutClassifyingArtifact()
    {
        // Arrange
        Document document = CreateDocument(
            Guid.NewGuid(),
            "current-hash",
            Path.Combine("Documents", "unassessed-document.dvault"));

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, [document]);

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                document.Id,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new IOException("Private coordination detail."));

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(artifactEnumerator, []);

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            new Mock<IDocumentReader>(),
            CreateStorageService(),
            coordinator);

        // Act
        ReconcileDocumentArtifactsResult result =
            await handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(result.Findings);
        Assert.False(result.IsComplete);

        repository.Verify(
            x => x.GetByIdAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        artifactEnumerator.Verify(
            x => x.ExistsForDocument(It.IsAny<Guid>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that an artifact without a parseable document identity is
    /// retained conservatively without acquiring a document lease.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenArtifactCannotBeAssociated_PreservesUnassociatedObservation()
    {
        // Arrange
        string artifactPath = Path.GetFullPath(
            Path.Combine("Documents", "unassociated-artifact.dvault"));

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, []);

        var coordinator = new Mock<IDocumentArtifactCoordinator>();

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(
            artifactEnumerator,
            [artifactPath]);

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            new Mock<IDocumentReader>(),
            CreateStorageService(),
            coordinator);

        // Act
        ReconcileDocumentArtifactsResult result =
            await handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken);

        // Assert
        DocumentArtifactReconciliationResult finding =
            Assert.Single(result.Findings);

        Assert.True(result.IsComplete);
        Assert.Null(finding.DocumentId);
        Assert.Equal(
            DocumentArtifactReconciliationStatus.OrphanedArtifact,
            finding.Status);
        Assert.Equal(
            DocumentArtifactReconciliationRecoveryAction.PreserveForRecovery,
            finding.RecoveryAction);

        coordinator.Verify(
            x => x.AcquireAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that assessment never holds more than one document lease
    /// at a time when reconciling multiple documents.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenAssessingMultipleDocuments_HoldsAtMostOneLeaseAtATime()
    {
        // Arrange
        Document firstDocument = CreateDocument(
            Guid.NewGuid(),
            "first-hash",
            Path.Combine("Documents", "first.dvault"));

        Document secondDocument = CreateDocument(
            Guid.NewGuid(),
            "second-hash",
            Path.Combine("Documents", "second.dvault"));

        int activeLeases = 0;
        int maximumActiveLeases = 0;
        int disposedLeases = 0;

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, [firstDocument, secondDocument]);

        repository
            .Setup(x => x.GetByIdAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns((Guid id, CancellationToken _) =>
            {
                Assert.Equal(1, activeLeases);

                Document? current = id == firstDocument.Id
                    ? firstDocument
                    : id == secondDocument.Id
                        ? secondDocument
                        : null;

                return Task.FromResult(current);
            });

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
            {
                activeLeases++;
                maximumActiveLeases = Math.Max(
                    maximumActiveLeases,
                    activeLeases);

                return Task.FromResult<IAsyncDisposable>(
                    new TrackingLease(() =>
                    {
                        activeLeases--;
                        disposedLeases++;
                    }));
            });

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(artifactEnumerator, [], _ => true);

        var reader = new Mock<IDocumentReader>();
        reader
            .Setup(x => x.ValidateContentHashAsync(
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            reader,
            CreateStorageService(),
            coordinator);

        // Act
        ReconcileDocumentArtifactsResult result =
            await handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(2, result.Findings.Count);
        Assert.True(result.IsComplete);
        Assert.Equal(1, maximumActiveLeases);
        Assert.Equal(0, activeLeases);
        Assert.Equal(2, disposedLeases);
    }

    /// <summary>
    /// Verifies that cancellation while waiting for a document lease
    /// propagates instead of producing a completed scan result.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenLeaseWaitIsCancelled_PropagatesCancellation()
    {
        // Arrange
        Document document = CreateDocument(
            Guid.NewGuid(),
            "current-hash",
            Path.Combine("Documents", "cancelled-document.dvault"));

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, [document]);

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                document.Id,
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(new OperationCanceledException());

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            new Mock<IDocumentArtifactEnumerator>(),
            new Mock<IDocumentReader>(),
            CreateStorageService(),
            coordinator);

        // Act / Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that the default query remains uncoordinated and does
    /// not require a registered document-artifact coordinator.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenDefaultQueryIsUsed_PreservesUncoordinatedBehavior()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        Document document = CreateDocument(
            documentId,
            "current-hash",
            GetCanonicalArtifactPath(documentId));

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, [document]);

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(
            artifactEnumerator,
            [document.StoredFilePath],
            candidateId => candidateId == documentId);

        var reader = new Mock<IDocumentReader>();
        reader
            .Setup(x => x.ValidateContentHashAsync(
                documentId,
                document.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        // Deliberately omit the coordinator to prove default compatibility.
        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            reader,
            CreateStorageService());

        // Act
        ReconcileDocumentArtifactsResult result =
            await handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(),
                TestContext.Current.CancellationToken);

        // Assert
        DocumentArtifactReconciliationResult finding =
            Assert.Single(result.Findings);

        Assert.False(
            new ReconcileDocumentArtifactsQuery().UseDocumentArtifactCoordination);

        Assert.True(result.IsComplete);
        Assert.Equal(
            DocumentArtifactReconciliationStatus.Matched,
            finding.Status);

        repository.Verify(
            x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that an artifact-enumerator failure preserves confirmed document
    /// findings and returns an incomplete coordinated result.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenArtifactEnumerationFailsAfterConfirmedFinding_PreservesFindingAndReturnsIncomplete()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();
        Document document = CreateDocument(
            documentId,
            "current-hash",
            GetCanonicalArtifactPath(documentId));

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, [document]);
        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
                Task.FromResult<IAsyncDisposable>(
                    new TrackingLease(() => { })));

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        artifactEnumerator
            .Setup(x => x.EnumerateIncrementallyAsync(
                It.IsAny<CancellationToken>()))
            .Returns((CancellationToken cancellationToken) =>
                EnumerateArtifactsThenThrowAsync(
                    document.StoredFilePath,
                    cancellationToken));
        artifactEnumerator
            .Setup(x => x.ExistsForDocument(documentId))
            .Returns(true);

        var reader = new Mock<IDocumentReader>();
        reader
            .Setup(x => x.ValidateContentHashAsync(
                documentId,
                document.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            reader,
            CreateStorageService(),
            coordinator);

        // Act
        ReconcileDocumentArtifactsResult result =
            await handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.False(result.IsComplete);
        Assert.Contains(
            result.Findings,
            finding => finding.Status == DocumentArtifactReconciliationStatus.Matched);
    }

    /// <summary>
    /// Verifies that expected post-lease metadata or ownership failures preserve
    /// established findings and do not block later document candidates.
    /// </summary>
    /// <param name="failDuringMetadataRead">
    /// True to fail the authoritative metadata reread; false to fail the
    /// canonical artifact-ownership check.
    /// </param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task HandleAsync_WhenExpectedPerDocumentEvidenceFails_PreservesFindingsAndContinues(
        bool failDuringMetadataRead)
    {
        // Arrange
        Guid confirmedDocumentId = Guid.NewGuid();
        Guid inaccessibleDocumentId = Guid.NewGuid();
        Guid laterDocumentId = Guid.NewGuid();
        Document confirmedDocument = CreateDocument(
            confirmedDocumentId,
            "confirmed-hash",
            GetCanonicalArtifactPath(confirmedDocumentId));
        Document inaccessibleDocument = CreateDocument(
            inaccessibleDocumentId,
            "inaccessible-hash",
            GetCanonicalArtifactPath(inaccessibleDocumentId));
        Document laterDocument = CreateDocument(
            laterDocumentId,
            "later-hash",
            GetCanonicalArtifactPath(laterDocumentId));

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(
            repository,
            [confirmedDocument, inaccessibleDocument, laterDocument]);
        repository
            .Setup(x => x.GetByIdAsync(
                confirmedDocumentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(confirmedDocument);
        repository
            .Setup(x => x.GetByIdAsync(
                inaccessibleDocumentId,
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
                failDuringMetadataRead
                    ? Task.FromException<Document?>(
                        new IOException("Test-only metadata access failure."))
                    : Task.FromResult<Document?>(inaccessibleDocument));
        repository
            .Setup(x => x.GetByIdAsync(
                laterDocumentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(laterDocument);

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
                Task.FromResult<IAsyncDisposable>(
                    new TrackingLease(() => { })));

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(artifactEnumerator, [], _ => true);

        Mock<IStorageService> storage = CreateStorageService();

        if (!failDuringMetadataRead)
        {
            storage
                .Setup(x => x.IsOwnedArtifactPath(
                    inaccessibleDocumentId,
                    It.IsAny<string>()))
                .Throws(new IOException("Test-only ownership access failure."));
        }

        var reader = new Mock<IDocumentReader>();
        reader
            .Setup(x => x.ValidateContentHashAsync(
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            reader,
            storage,
            coordinator);

        // Act
        ReconcileDocumentArtifactsResult result =
            await handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.False(result.IsComplete);
        Assert.Equal(2, result.Findings.Count);
        Assert.All(
            result.Findings,
            finding => Assert.Equal(
                DocumentArtifactReconciliationStatus.Matched,
                finding.Status));
    }

    /// <summary>
    /// Verifies that failure to retrieve a later metadata page preserves all
    /// confirmed findings from the already processed page.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenMetadataPagingFailsAfterACompletePage_PreservesPageFindings()
    {
        // Arrange
        Document[] firstPage =
            [.. Enumerable.Range(0, IDocumentRepository.MaximumDocumentPageSize)
                .Select(index =>
                {
                    Guid documentId = Guid.NewGuid();
                    return CreateDocument(
                        documentId,
                        $"content-hash-{index}",
                        GetCanonicalArtifactPath(documentId));
                })];

        var repository = new Mock<IDocumentRepository>();
        repository
            .SetupSequence(x => x.GetPageAsync(
                It.IsAny<DocumentPageCursor?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(firstPage)
            .ThrowsAsync(new IOException("Test-only metadata paging failure."));
        repository
            .Setup(x => x.GetByIdAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns((Guid documentId, CancellationToken _) =>
                Task.FromResult<Document?>(
                    firstPage.Single(document => document.Id == documentId)));

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
                Task.FromResult<IAsyncDisposable>(
                    new TrackingLease(() => { })));

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(artifactEnumerator, [], _ => true);

        var reader = new Mock<IDocumentReader>();
        reader
            .Setup(x => x.ValidateContentHashAsync(
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            reader,
            CreateStorageService(),
            coordinator);

        // Act
        ReconcileDocumentArtifactsResult result =
            await handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.False(result.IsComplete);
        Assert.Equal(
            firstPage.Length,
            result.Findings.Count(finding =>
                finding.Status == DocumentArtifactReconciliationStatus.Matched));
    }

    /// <summary>
    /// Verifies that a coordinator returning a null lease is treated as a
    /// contract violation instead of an expected coordination failure.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenCoordinatorReturnsNullLease_ThrowsInvalidOperationException()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();
        Document document = CreateDocument(
            documentId,
            "current-hash",
            GetCanonicalArtifactPath(documentId));

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, [document]);

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.FromResult<IAsyncDisposable>(null!));

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(artifactEnumerator, []);

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            new Mock<IDocumentReader>(),
            CreateStorageService(),
            coordinator);

        // Act
        InvalidOperationException exception =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => handler.HandleAsync(
                    new ReconcileDocumentArtifactsQuery(
                        UseDocumentArtifactCoordination: true),
                    TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            "The document-artifact coordinator returned a null lease.",
            exception.Message);

        coordinator.Verify(
            x => x.AcquireAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Once);
    }
    /// <summary>
    /// Verifies that unexpected programming failures are not reclassified as
    /// incomplete coordinated evidence.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenUnexpectedDocumentValidationFailureOccurs_Propagates()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();
        Document document = CreateDocument(
            documentId,
            "current-hash",
            GetCanonicalArtifactPath(documentId));

        var repository = new Mock<IDocumentRepository>();
        ConfigurePage(repository, [document]);
        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var coordinator = new Mock<IDocumentArtifactCoordinator>();
        coordinator
            .Setup(x => x.AcquireAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns((Guid _, CancellationToken _) =>
                Task.FromResult<IAsyncDisposable>(
                    new TrackingLease(() => { })));

        var artifactEnumerator = new Mock<IDocumentArtifactEnumerator>();
        ConfigureArtifacts(artifactEnumerator, []);

        Mock<IStorageService> storage = CreateStorageService();
        storage
            .Setup(x => x.IsOwnedArtifactPath(
                documentId,
                It.IsAny<string>()))
            .Throws(new InvalidOperationException("Test-only contract failure."));

        ReconcileDocumentArtifactsHandler handler = CreateHandler(
            repository,
            artifactEnumerator,
            new Mock<IDocumentReader>(),
            storage,
            coordinator);

        // Act / Assert
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => handler.HandleAsync(
                new ReconcileDocumentArtifactsQuery(
                    UseDocumentArtifactCoordination: true),
                TestContext.Current.CancellationToken));
    }
    /// <summary>
    /// Creates a reconciliation handler with deterministic test dependencies.
    /// </summary>
    /// <param name="repository">The repository mock.</param>
    /// <param name="artifactEnumerator">The artifact enumerator mock.</param>
    /// <param name="reader">The encrypted document reader mock.</param>
    /// <param name="storage">The canonical artifact-ownership mock.</param>
    /// <param name="coordinator">The optional document-artifact coordinator mock.</param>
    /// <returns>A handler configured for the focused test.</returns>
    private static ReconcileDocumentArtifactsHandler CreateHandler(
        Mock<IDocumentRepository> repository,
        Mock<IDocumentArtifactEnumerator> artifactEnumerator,
        Mock<IDocumentReader> reader,
        Mock<IStorageService> storage,
        Mock<IDocumentArtifactCoordinator>? coordinator = null)
    {
        return new ReconcileDocumentArtifactsHandler(
            repository.Object,
            artifactEnumerator.Object,
            reader.Object,
            storage.Object,
            new DocumentProcessingOptions(),
            NullLogger<ReconcileDocumentArtifactsHandler>.Instance,
            coordinator?.Object);
    }

    /// <summary>
    /// Configures the document repository to return the supplied bounded page.
    /// </summary>
    /// <param name="repository">The repository mock.</param>
    /// <param name="documents">The document records in the page.</param>
    private static void ConfigurePage(
        Mock<IDocumentRepository> repository,
        IReadOnlyList<Document> documents)
    {
        repository
            .Setup(x => x.GetPageAsync(
                It.IsAny<DocumentPageCursor?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(documents);
    }

    /// <summary>
    /// Configures deterministic artifact enumeration and existence evidence.
    /// </summary>
    /// <param name="enumerator">The artifact enumerator mock.</param>
    /// <param name="artifactPaths">The paths returned by incremental enumeration.</param>
    /// <param name="existsForDocument">Optional rule for canonical artifact existence.</param>
    private static void ConfigureArtifacts(
        Mock<IDocumentArtifactEnumerator> enumerator,
        IReadOnlyList<string> artifactPaths,
        Func<Guid, bool>? existsForDocument = null)
    {
        enumerator
            .Setup(x => x.EnumerateIncrementallyAsync(
                It.IsAny<CancellationToken>()))
            .Returns((CancellationToken cancellationToken) =>
                EnumerateArtifactsAsync(
                    artifactPaths,
                    cancellationToken));

        enumerator
            .Setup(x => x.ExistsForDocument(
                It.IsAny<Guid>()))
            .Returns((Guid documentId) =>
                existsForDocument?.Invoke(documentId) ??
                artifactPaths.Any(path =>
                    Guid.TryParse(
                        Path.GetFileNameWithoutExtension(path),
                        out Guid artifactId) &&
                    artifactId == documentId));
    }

    /// <summary>
    /// Yields one artifact candidate and then simulates an operational failure
    /// from the asynchronous enumerator.
    /// </summary>
    /// <param name="artifactPath">The artifact path yielded before failure.</param>
    /// <param name="cancellationToken">The token used to cancel enumeration.</param>
    /// <returns>An asynchronous sequence that fails after its first candidate.</returns>
    private static async IAsyncEnumerable<string> EnumerateArtifactsThenThrowAsync(
        string artifactPath,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();
        cancellationToken.ThrowIfCancellationRequested();
        yield return artifactPath;
        cancellationToken.ThrowIfCancellationRequested();
        throw new IOException("Test-only artifact enumeration failure.");
    }
    /// <summary>
    /// Yields the configured artifact paths incrementally while observing cancellation.
    /// </summary>
    /// <param name="artifactPaths">The artifact paths to yield.</param>
    /// <param name="cancellationToken">The enumeration cancellation token.</param>
    /// <returns>The configured artifact paths in their supplied order.</returns>
    private static async IAsyncEnumerable<string> EnumerateArtifactsAsync(
        IReadOnlyList<string> artifactPaths,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        await Task.Yield();

        foreach (string artifactPath in artifactPaths)
        {
            cancellationToken.ThrowIfCancellationRequested();
            yield return artifactPath;
        }
    }

    /// <summary>
    /// Creates an artifact-ownership mock that accepts paths by default.
    /// </summary>
    /// <returns>The configured storage service mock.</returns>
    private static Mock<IStorageService> CreateStorageService()
    {
        var storage = new Mock<IStorageService>();

        storage
            .Setup(x => x.IsOwnedArtifactPath(
                It.IsAny<Guid>(),
                It.IsAny<string>()))
            .Returns(true);

        return storage;
    }

    /// <summary>
    /// Creates a valid test document record.
    /// </summary>
    /// <param name="documentId">The document identity.</param>
    /// <param name="hash">The persisted content identity.</param>
    /// <param name="storedFilePath">The persisted artifact path.</param>
    /// <returns>The restored document record.</returns>
    private static Document CreateDocument(
        Guid documentId,
        string hash,
        string storedFilePath)
    {
        return Document.Restore(
            documentId,
            "document.txt",
            "Test Document",
            hash,
            storedFilePath,
            new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            DocumentStatus.Imported);
    }

    /// <summary>
    /// Returns the canonical test artifact path for a document identity.
    /// </summary>
    /// <param name="documentId">The document identity encoded in the artifact filename.</param>
    /// <returns>The normalized relative canonical test path.</returns>
    private static string GetCanonicalArtifactPath(Guid documentId)
    {
        return Path.GetFullPath(
            Path.Combine(
                "Documents",
                $"{documentId}.dvault"));
    }

    /// <summary>
    /// Represents a test-owned document lease and invokes its disposal callback once.
    /// </summary>
    private sealed class TrackingLease : IAsyncDisposable
    {
        /// <summary>
        /// Gets the callback invoked when the test lease is disposed.
        /// </summary>
        private readonly Action _onDispose;

        /// <summary>
        /// Tracks whether the test lease has already been disposed.
        /// </summary>
        private bool _disposed;

        /// <summary>
        /// Initializes the lease with the callback used to record disposal.
        /// </summary>
        /// <param name="onDispose">The callback invoked when the lease is disposed.</param>
        public TrackingLease(Action onDispose)
        {
            ArgumentNullException.ThrowIfNull(onDispose);
            _onDispose = onDispose;
        }

        /// <summary>
        /// Releases the test lease exactly once.
        /// </summary>
        /// <returns>A completed asynchronous disposal operation.</returns>
        public ValueTask DisposeAsync()
        {
            if (!_disposed)
            {
                _disposed = true;
                _onDispose();
            }

            return ValueTask.CompletedTask;
        }
    }
}
