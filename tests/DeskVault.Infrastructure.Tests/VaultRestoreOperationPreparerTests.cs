using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies preparation of a durable restore operation and its independent
/// rollback candidate while exclusive maintenance ownership is retained.
/// </summary>
public sealed class VaultRestoreOperationPreparerTests
{
    private const string RequestedVaultIdentity =
        "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";

    private const string PreviousVaultIdentity =
        "BBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBBB";

    /// <summary>
    /// Verifies that preparation captures both candidates, persists the
    /// initial journal and retains exclusive maintenance ownership.
    /// </summary>
    [Fact]
    public async Task PrepareAsync_WhenBothCandidatesAreValid_PersistsPreparedJournalAndRetainsLease()
    {
        // Arrange
        using var fixture = new TestFixture();

        Guid requestedBackupId = Guid.NewGuid();
        Guid previousBackupId = Guid.NewGuid();

        var lease = new ProbeLease();

        Mock<IVaultMaintenanceCoordinator> maintenance =
            CreateMaintenanceMock(lease);

        Mock<IVaultBackupService> backup =
            CreateBackupMock(
                onBackupIdSelected: backupId => previousBackupId = backupId);

        VaultRestorePreparationIntent? observedPreparationIntent = null;

        Mock<IVaultRestoreCandidateStager> stager =
            CreateStagerMock(
                fixture,
                requestedBackupId,
                () => previousBackupId,
                RequestedVaultIdentity,
                RequestedVaultIdentity,
                onStageStarted: (candidateDirectoryId, callNumber) =>
                {
                    if (callNumber == 1)
                    {
                        observedPreparationIntent =
                            fixture.JournalStore.ReadPreparationIntentAsync(
                                TestContext.Current.CancellationToken)
                            .GetAwaiter()
                            .GetResult();
                    }
                });

        string canonicalDatabaseSha256 =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                fixture.DataPaths.DatabasePath,
                TestContext.Current.CancellationToken);

        VaultRestoreOperationPreparer preparer =
            fixture.CreatePreparer(
                maintenance.Object,
                backup.Object,
                stager.Object);

        // Act
        VaultRestorePreparedOperation prepared =
            Assert.IsType<VaultRestorePreparedOperation>(
                await preparer.PrepareAsync(
                    fixture.RequestedBackupDirectory,
                    TestContext.Current.CancellationToken));

        try
        {
            // The first staging callback must have observed the durable
            // write-ahead intent before the candidate stager created files.
            Assert.NotNull(observedPreparationIntent);

            Assert.Equal(
                prepared.Journal.OperationId,
                observedPreparationIntent.OperationId);

            Assert.Equal(
                prepared.Journal.CandidateDirectoryId,
                observedPreparationIntent.RequestedCandidateDirectoryId);

            Assert.Equal(
                prepared.Journal.PreviousCandidateDirectoryId,
                observedPreparationIntent.PreviousCandidateDirectoryId);

            Assert.Equal(
                prepared.Journal.PreviousBackupId,
                observedPreparationIntent.PreviousBackupId);

            Assert.Equal(
                canonicalDatabaseSha256,
                observedPreparationIntent.CanonicalDatabaseSha256);

            // Assert: both candidates and the rollback backup were prepared.
            Assert.Equal(
                requestedBackupId,
                prepared.RequestedCandidate.Manifest.BackupId);

            Assert.Equal(
                previousBackupId,
                prepared.PreviousCandidate.Manifest.BackupId);

            Assert.Equal(
                previousBackupId,
                prepared.Journal.PreviousBackupId);

            Assert.True(
                Directory.Exists(
                    prepared.Paths.RollbackBackupDestinationDirectory));

            Assert.Equal(
                prepared.RequestedCandidate.CandidateDirectory,
                prepared.Paths.RequestedCandidateDirectory);

            Assert.Equal(
                prepared.PreviousCandidate.CandidateDirectory,
                prepared.Paths.PreviousCandidateDirectory);

            Assert.Equal(
                Path.Combine(
                    prepared.Paths.RollbackBackupDestinationDirectory,
                    $"DeskVault-Backup-{previousBackupId:N}"),
                prepared.Paths.PreviousBackupDirectory);

            // Assert: journal state and immutable fingerprints.
            Assert.Equal(
                VaultRestoreJournalPhase.Prepared,
                prepared.Journal.Phase);

            Assert.Equal(
                canonicalDatabaseSha256,
                prepared.Journal.CanonicalDatabaseSha256);

            Assert.Equal(
                prepared.RequestedCandidate.DatabaseSha256,
                prepared.Journal.RequestedCandidateDatabaseSha256);

            Assert.Equal(
                prepared.PreviousCandidate.DatabaseSha256,
                prepared.Journal.PreviousCandidateDatabaseSha256);

            string journalPath =
                Path.Combine(
                    fixture.DataPaths.SecurityDirectory,
                    "Coordination",
                    "VaultRestore",
                    "restore.journal");

            Assert.True(
                File.Exists(journalPath));

            Assert.Null(
                await fixture.JournalStore.ReadPreparationIntentAsync(
                    TestContext.Current.CancellationToken));

            // The prepared operation owns the exclusive lease until disposal.
            Assert.False(lease.IsDisposed);

            backup.Verify(
                service => service.CreateWithIdAsync(
                    It.IsAny<string>(),
                    It.IsAny<Guid>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);

            stager.Verify(
                service => service.StageAsync(
                    It.IsAny<string>(),
                    It.IsAny<Guid>(),
                    It.IsAny<CancellationToken>()),
                Times.Exactly(2));

            stager.Verify(
                service => service.TryDiscard(
                    It.IsAny<VaultRestoreCandidate>()),
                Times.Never);

            fixture.CleanupExecutorMock.Verify(
                executor => executor.ExecuteAsync(
                    It.IsAny<VaultRestorePreparationIntent>(),
                    It.IsAny<CancellationToken>()),
                Times.Never);
        }
        finally
        {
            await prepared.DisposeAsync();
        }

        Assert.True(lease.IsDisposed);
    }

    /// <summary>
    /// Verifies that active-session contention prevents staging, backup
    /// creation and journal publication.
    /// </summary>
    [Fact]
    public async Task PrepareAsync_WhenExclusiveMaintenanceIsUnavailable_ReturnsNullWithoutPreparing()
    {
        // Arrange
        using var fixture = new TestFixture();

        Mock<IVaultMaintenanceCoordinator> maintenance =
            new(MockBehavior.Strict);

        maintenance
            .Setup(coordinator => coordinator.TryAcquireExclusiveAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync((IAsyncDisposable?)null);

        Mock<IVaultBackupService> backup =
            new(MockBehavior.Strict);

        Mock<IVaultRestoreCandidateStager> stager =
            new(MockBehavior.Strict);

        VaultRestoreOperationPreparer preparer =
            fixture.CreatePreparer(
                maintenance.Object,
                backup.Object,
                stager.Object);

        // Act
        VaultRestorePreparedOperation? prepared =
            await preparer.PrepareAsync(
                fixture.RequestedBackupDirectory,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(prepared);

        backup.Verify(
            service => service.CreateWithIdAsync(
                It.IsAny<string>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        stager.Verify(
            service => service.StageAsync(
                It.IsAny<string>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        fixture.CleanupExecutorMock.Verify(
            executor => executor.ExecuteAsync(
                It.IsAny<VaultRestorePreparationIntent>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        Assert.False(
            Directory.Exists(
                Path.Combine(
                    fixture.TemporaryRoot,
                    ".DeskVault-Restore-Rollback")));
    }

    /// <summary>
    /// Verifies that a canonical database change during rollback-backup
    /// creation prevents publication of the Prepared journal.
    /// </summary>
    [Fact]
    public async Task PrepareAsync_WhenCanonicalDatabaseChangesDuringBackup_RejectsWithoutPublishingJournal()
    {
        // Arrange
        using var fixture = new TestFixture();

        Guid requestedBackupId = Guid.NewGuid();
        Guid previousBackupId = Guid.NewGuid();

        var lease = new ProbeLease();

        Mock<IVaultMaintenanceCoordinator> maintenance =
            CreateMaintenanceMock(lease);

        Mock<IVaultBackupService> backup =
            CreateBackupMock(
                onBackupIdSelected: backupId => previousBackupId = backupId,
                onBackupPublished: () =>
                    File.WriteAllBytes(
                        fixture.DataPaths.DatabasePath,
                        Encoding.UTF8.GetBytes(
                            "canonical database changed during backup")));

        Mock<IVaultRestoreCandidateStager> stager =
            CreateStagerMock(
                fixture,
                requestedBackupId,
                () => previousBackupId,
                RequestedVaultIdentity,
                RequestedVaultIdentity);

        VaultRestorePreparationIntent? cleanupIntent = null;
        bool cleanupRanWhileExclusiveLeaseWasHeld = false;

        fixture.CleanupCallback = (intent, token) =>
        {
            cleanupIntent = intent;
            cleanupRanWhileExclusiveLeaseWasHeld =
                !lease.IsDisposed &&
                token == CancellationToken.None;
        };

        VaultRestoreOperationPreparer preparer =
            fixture.CreatePreparer(
                maintenance.Object,
                backup.Object,
                stager.Object);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => preparer.PrepareAsync(
                fixture.RequestedBackupDirectory,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.True(lease.IsDisposed);
        Assert.NotNull(cleanupIntent);
        Assert.NotEqual(Guid.Empty, cleanupIntent!.OperationId);
        Assert.True(cleanupRanWhileExclusiveLeaseWasHeld);

        fixture.CleanupExecutorMock.Verify(
            executor => executor.ExecuteAsync(
                It.IsAny<VaultRestorePreparationIntent>(),
                CancellationToken.None),
            Times.Once);

        stager.Verify(
            service => service.StageAsync(
                It.IsAny<string>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        stager.Verify(
            service => service.TryDiscard(
                It.IsAny<VaultRestoreCandidate>()),
            Times.Never);

        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.DataPaths.SecurityDirectory,
                    "Coordination",
                    "VaultRestore",
                    "restore.journal")));
    }

    /// <summary>
    /// Verifies that failed operation-owned cleanup preserves the durable
    /// preparation intent and reports that startup recovery is required.
    /// </summary>
    [Fact]
    public async Task PrepareAsync_WhenCleanupFailsAfterIntentPublication_PreservesIntentAndReportsRecoveryRequired()
    {
        // Arrange
        using var fixture = new TestFixture();

        Guid requestedBackupId = Guid.NewGuid();
        Guid previousBackupId = Guid.NewGuid();
        var lease = new ProbeLease();

        Mock<IVaultMaintenanceCoordinator> maintenance =
            CreateMaintenanceMock(lease);

        Mock<IVaultBackupService> backup =
            CreateBackupMock(
                onBackupIdSelected: backupId => previousBackupId = backupId,
                onBackupPublished: () =>
                    File.WriteAllBytes(
                        fixture.DataPaths.DatabasePath,
                        Encoding.UTF8.GetBytes(
                            "canonical database changed during backup")));

        Mock<IVaultRestoreCandidateStager> stager =
            CreateStagerMock(
                fixture,
                requestedBackupId,
                () => previousBackupId,
                RequestedVaultIdentity,
                RequestedVaultIdentity);

        VaultRestorePreparationIntent? observedCleanupIntent = null;
        CancellationToken observedCleanupToken = default;

        fixture.CleanupCallback = (intent, token) =>
        {
            observedCleanupIntent = intent;
            observedCleanupToken = token;

            throw new IOException(
                "Simulated operation-owned cleanup failure.");
        };

        VaultRestoreOperationPreparer preparer =
            fixture.CreatePreparer(
                maintenance.Object,
                backup.Object,
                stager.Object);

        // Act
        VaultRestorePreparationRecoveryRequiredException exception =
            await Assert.ThrowsAsync<VaultRestorePreparationRecoveryRequiredException>(
                () => preparer.PrepareAsync(
                    fixture.RequestedBackupDirectory,
                    TestContext.Current.CancellationToken));

        // Assert: both underlying failures remain available internally.
        AggregateException aggregate =
            Assert.IsType<AggregateException>(
                exception.InnerException);

        Assert.Equal(2, aggregate.InnerExceptions.Count);
        Assert.IsType<InvalidDataException>(aggregate.InnerExceptions[0]);
        Assert.IsType<IOException>(aggregate.InnerExceptions[1]);

        // The durable intent remains available for startup recovery.
        Assert.NotNull(observedCleanupIntent);

        VaultRestorePreparationIntent? persistedIntent =
            await fixture.JournalStore.ReadPreparationIntentAsync(
                CancellationToken.None);

        Assert.Equal(observedCleanupIntent, persistedIntent);

        Assert.Null(
            await fixture.JournalStore.ReadAsync(
                CancellationToken.None));

        // Cleanup ran with a non-cancelled token while exclusive ownership
        // was retained; the lease is released after preparation exits.
        Assert.Equal(CancellationToken.None, observedCleanupToken);
        Assert.True(lease.IsDisposed);

        fixture.CleanupExecutorMock.Verify(
            executor => executor.ExecuteAsync(
                It.IsAny<VaultRestorePreparationIntent>(),
                CancellationToken.None),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a rollback candidate belonging to another logical
    /// vault identity is rejected before the journal is created.
    /// </summary>
    [Fact]
    public async Task PrepareAsync_WhenPreviousCandidateHasDifferentVaultIdentity_RejectsWithoutPublishingJournal()
    {
        // Arrange
        using var fixture = new TestFixture();

        Guid requestedBackupId = Guid.NewGuid();
        Guid previousBackupId = Guid.NewGuid();

        var lease = new ProbeLease();

        Mock<IVaultMaintenanceCoordinator> maintenance =
            CreateMaintenanceMock(lease);

        Mock<IVaultBackupService> backup =
            CreateBackupMock(
                onBackupIdSelected: backupId => previousBackupId = backupId);

        Mock<IVaultRestoreCandidateStager> stager =
            CreateStagerMock(
                fixture,
                requestedBackupId,
                () => previousBackupId,
                RequestedVaultIdentity,
                PreviousVaultIdentity);

        VaultRestoreOperationPreparer preparer =
            fixture.CreatePreparer(
                maintenance.Object,
                backup.Object,
                stager.Object);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => preparer.PrepareAsync(
                fixture.RequestedBackupDirectory,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.True(lease.IsDisposed);

        stager.Verify(
            service => service.StageAsync(
                It.IsAny<string>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        stager.Verify(
            service => service.TryDiscard(
                It.IsAny<VaultRestoreCandidate>()),
            Times.Never);

        fixture.CleanupExecutorMock.Verify(
            executor => executor.ExecuteAsync(
                It.IsAny<VaultRestorePreparationIntent>(),
                CancellationToken.None),
            Times.Once);

        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.DataPaths.SecurityDirectory,
                    "Coordination",
                    "VaultRestore",
                    "restore.journal")));
    }

    /// <summary>
    /// Verifies that a durable terminal journal is cleaned under exclusive
    /// ownership before a subsequent restore begins staging candidates.
    /// </summary>
    [Fact]
    public async Task PrepareAsync_WhenTerminalJournalExists_CleansItBeforeStartingNewPreparation()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal previousTerminalJournal =
            await PersistCommittedJournalAsync(fixture.JournalStore);

        Guid requestedBackupId = Guid.NewGuid();
        Guid previousBackupId = Guid.NewGuid();
        var lease = new ProbeLease();

        Mock<IVaultMaintenanceCoordinator> maintenance =
            CreateMaintenanceMock(lease);

        Mock<IVaultBackupService> backup =
            CreateBackupMock(
                onBackupIdSelected: backupId => previousBackupId = backupId);

        bool? terminalJournalPresentAtFirstStage = null;

        Mock<IVaultRestoreCandidateStager> stager =
            CreateStagerMock(
                fixture,
                requestedBackupId,
                () => previousBackupId,
                RequestedVaultIdentity,
                RequestedVaultIdentity,
                onStageStarted: (_, callNumber) =>
                {
                    if (callNumber == 1)
                    {
                        terminalJournalPresentAtFirstStage =
                            fixture.JournalStore.ReadAsync(CancellationToken.None)
                                .GetAwaiter()
                                .GetResult() is not null;
                    }
                });

        VaultRestoreOperationPreparer preparer =
            fixture.CreatePreparer(
                maintenance.Object,
                backup.Object,
                stager.Object);

        // Act
        VaultRestorePreparedOperation? preparedOperation =
            await preparer.PrepareAsync(
                fixture.RequestedBackupDirectory,
                TestContext.Current.CancellationToken);

        Assert.NotNull(preparedOperation);
        await preparedOperation.DisposeAsync();

        // Assert: the old terminal journal was gone before the first candidate
        // staging call, and the new operation has its own Prepared journal.
        Assert.False(terminalJournalPresentAtFirstStage ?? true);
        Assert.True(lease.IsDisposed);

        VaultRestoreJournal? newJournal =
            await fixture.JournalStore.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.NotNull(newJournal);
        Assert.NotEqual(previousTerminalJournal.OperationId, newJournal.OperationId);
        Assert.Equal(VaultRestoreJournalPhase.Prepared, newJournal.Phase);
    }

    /// <summary>
    /// Verifies that an existing journal prevents a new preparation from
    /// staging candidates or creating additional rollback artifacts.
    /// </summary>
    [Fact]
    public async Task PrepareAsync_WhenExistingJournalExists_RejectsBeforeStagingAndPreservesJournal()
    {
        // Arrange
        using var fixture = new TestFixture();

        Guid requestedBackupId = Guid.NewGuid();
        Guid previousBackupId = Guid.NewGuid();

        var lease = new ProbeLease();

        Mock<IVaultMaintenanceCoordinator> maintenance =
            CreateMaintenanceMock(lease);

        Mock<IVaultBackupService> backup =
            CreateBackupMock(
                onBackupIdSelected: backupId => previousBackupId = backupId);

        var stagedCandidates =
            new List<VaultRestoreCandidate>();

        Mock<IVaultRestoreCandidateStager> stager =
            CreateStagerMock(
                fixture,
                requestedBackupId,
                () => previousBackupId,
                RequestedVaultIdentity,
                RequestedVaultIdentity,
                stagedCandidates);

        string journalDirectory =
            Path.Combine(
                fixture.DataPaths.SecurityDirectory,
                "Coordination",
                "VaultRestore");

        VaultRestoreJournal existingJournal =
            VaultRestoreJournal.Create(
                operationId: Guid.NewGuid(),
                requestedBackupId: Guid.NewGuid(),
                candidateDirectoryId: Guid.NewGuid(),
                previousBackupId: Guid.NewGuid(),
                previousCandidateDirectoryId: Guid.NewGuid(),
                vaultIdentity: RequestedVaultIdentity,
                canonicalDatabaseSha256: new string('B', 64),
                requestedCandidateDatabaseSha256: new string('C', 64),
                previousCandidateDatabaseSha256: new string('D', 64),
                createdAtUtc: DateTimeOffset.UtcNow);

        await fixture.JournalStore.CreateAsync(
            existingJournal,
            TestContext.Current.CancellationToken);

        VaultRestoreOperationPreparer preparer =
            fixture.CreatePreparer(
                maintenance.Object,
                backup.Object,
                stager.Object);

        // Act
        await Assert.ThrowsAsync<IOException>(
            () => preparer.PrepareAsync(
                fixture.RequestedBackupDirectory,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.True(lease.IsDisposed);
        Assert.Empty(stagedCandidates);

        backup.Verify(
            service => service.CreateWithIdAsync(
                It.IsAny<string>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        stager.Verify(
            service => service.StageAsync(
                It.IsAny<string>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        stager.Verify(
            service => service.TryDiscard(
                It.IsAny<VaultRestoreCandidate>()),
            Times.Never);

        fixture.CleanupExecutorMock.Verify(
            executor => executor.ExecuteAsync(
                It.IsAny<VaultRestorePreparationIntent>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        Assert.False(
            File.Exists(
                Path.Combine(
                    journalDirectory,
                    "restore.preparation")));

        VaultRestoreJournal? preservedJournal =
            await fixture.JournalStore.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(existingJournal, preservedJournal);
    }

    private static Mock<IVaultMaintenanceCoordinator> CreateMaintenanceMock(
        ProbeLease lease)
    {
        var maintenance =
            new Mock<IVaultMaintenanceCoordinator>(
                MockBehavior.Strict);

        maintenance
            .Setup(coordinator => coordinator.TryAcquireExclusiveAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(lease);

        return maintenance;
    }

    private static Mock<IVaultBackupService> CreateBackupMock(
        Action<Guid>? onBackupIdSelected = null,
        Action? onBackupPublished = null)
    {
        var backup =
            new Mock<IVaultBackupService>(
                MockBehavior.Strict);

        backup
            .Setup(service => service.CreateWithIdAsync(
                It.IsAny<string>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                string destinationDirectory,
                Guid backupId,
                CancellationToken _) =>
            {
                onBackupIdSelected?.Invoke(backupId);

                string backupDirectory =
                    Path.Combine(
                        destinationDirectory,
                        $"DeskVault-Backup-{backupId:N}");

                Directory.CreateDirectory(
                    backupDirectory);

                onBackupPublished?.Invoke();

                return Task.FromResult(
                    CreateVaultBackupResult.Completed(
                        backupId,
                        backupDirectory));
            });

        return backup;
    }
    private static Mock<IVaultRestoreCandidateStager> CreateStagerMock(
        TestFixture fixture,
        Guid requestedBackupId,
        Func<Guid> previousBackupIdProvider,
        string requestedVaultIdentity,
        string previousVaultIdentity,
        List<VaultRestoreCandidate>? stagedCandidates = null,
        Action<Guid, int>? onStageStarted = null)
    {
        var stager =
            new Mock<IVaultRestoreCandidateStager>(
                MockBehavior.Strict);

        int stageCallCount = 0;

        stager
            .Setup(service => service.StageAsync(
                It.IsAny<string>(),
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                string backupDirectory,
                Guid candidateDirectoryId,
                CancellationToken _) =>
            {
                int callNumber =
                    Interlocked.Increment(
                        ref stageCallCount);

                onStageStarted?.Invoke(
                    candidateDirectoryId,
                    callNumber);

                Guid backupId =
                    callNumber == 1
                        ? requestedBackupId
                        : previousBackupIdProvider();

                string vaultIdentity =
                    callNumber == 1
                        ? requestedVaultIdentity
                        : previousVaultIdentity;

                VaultRestoreCandidate candidate =
                    fixture.CreateCandidate(
                        candidateDirectoryId,
                        backupId,
                        vaultIdentity);

                stagedCandidates?.Add(candidate);

                return Task.FromResult(candidate);
            });

        stager
            .Setup(service => service.TryDiscard(
                It.IsAny<VaultRestoreCandidate>()))
            .Returns(true);

        return stager;
    }

    private static async Task<VaultRestoreJournal> PersistCommittedJournalAsync(
        VaultRestoreJournalStore journalStore)
    {
        VaultRestoreJournal currentJournal =
            VaultRestoreJournal.Create(
                operationId: Guid.NewGuid(),
                requestedBackupId: Guid.NewGuid(),
                candidateDirectoryId: Guid.NewGuid(),
                previousBackupId: Guid.NewGuid(),
                previousCandidateDirectoryId: Guid.NewGuid(),
                vaultIdentity: RequestedVaultIdentity,
                canonicalDatabaseSha256: new string('B', 64),
                requestedCandidateDatabaseSha256: new string('C', 64),
                previousCandidateDatabaseSha256: new string('D', 64),
                createdAtUtc: DateTimeOffset.UtcNow);

        await journalStore.CreateAsync(
            currentJournal,
            CancellationToken.None);

        VaultRestoreJournalPhase[] phases =
        [
            VaultRestoreJournalPhase.PromotionStarted,
            VaultRestoreJournalPhase.DatabasePromotionStarted,
            VaultRestoreJournalPhase.DatabasePromoted,
            VaultRestoreJournalPhase.DocumentsPromotionStarted,
            VaultRestoreJournalPhase.PreviousDocumentsPreserved,
            VaultRestoreJournalPhase.DocumentsPromoted,
            VaultRestoreJournalPhase.DocumentKeyPromotionStarted,
            VaultRestoreJournalPhase.DocumentKeyPromoted,
            VaultRestoreJournalPhase.DatabaseKeyPromotionStarted,
            VaultRestoreJournalPhase.DatabaseKeyPromoted,
            VaultRestoreJournalPhase.PostPromotionVerificationStarted,
            VaultRestoreJournalPhase.PostPromotionVerified,
            VaultRestoreJournalPhase.Committed
        ];

        foreach (VaultRestoreJournalPhase phase in phases)
        {
            VaultRestoreJournal nextJournal =
                currentJournal.TransitionTo(
                    phase,
                    DateTimeOffset.UtcNow);

            currentJournal =
                await journalStore.PersistTransitionAsync(
                    currentJournal,
                    nextJournal,
                    CancellationToken.None);
        }

        return currentJournal;
    }

    private sealed class TestFixture : IDisposable
    {
        public TestFixture()
        {
            TemporaryRoot =
                Path.Combine(
                    Path.GetTempPath(),
                    nameof(VaultRestoreOperationPreparerTests),
                    Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(
                TemporaryRoot);

            string vaultRoot =
                Path.Combine(
                    TemporaryRoot,
                    "Vault");

            Directory.CreateDirectory(
                vaultRoot);

            DataPaths =
                new DeskVaultDataPaths(
                    vaultRoot);

            Directory.CreateDirectory(
                DataPaths.DocumentsDirectory);

            Directory.CreateDirectory(
                DataPaths.SecurityDirectory);

            File.WriteAllBytes(
                DataPaths.DatabasePath,
                Encoding.UTF8.GetBytes(
                    "canonical encrypted database snapshot"));

            RequestedBackupDirectory =
                Path.Combine(
                    TemporaryRoot,
                    "RequestedBackup");

            Directory.CreateDirectory(
                RequestedBackupDirectory);

            DirectoryResolver =
                new CanonicalVaultDirectoryResolver(
                    DataPaths);

            JournalStore =
                new VaultRestoreJournalStore(
                    DirectoryResolver);

            PathResolver =
                new VaultRestoreOperationPathResolver(
                    DirectoryResolver);

            TerminalCleanupExecutor =
                new VaultRestoreTerminalCleanupExecutor(
                    JournalStore,
                    PathResolver,
                    NullLogger<VaultRestoreTerminalCleanupExecutor>.Instance);

            CleanupExecutorMock =
                new Mock<IVaultRestorePreparationCleanupExecutor>(
                    MockBehavior.Strict);

            CleanupExecutorMock
                .Setup(executor => executor.ExecuteAsync(
                    It.IsAny<VaultRestorePreparationIntent>(),
                    It.IsAny<CancellationToken>()))
                .Callback((
                    VaultRestorePreparationIntent intent,
                    CancellationToken token) =>
                {
                    CleanupCallback?.Invoke(intent, token);
                })
                .Returns(Task.CompletedTask);
        }

        public string TemporaryRoot { get; }

        public DeskVaultDataPaths DataPaths { get; }

        public string RequestedBackupDirectory { get; }

        private CanonicalVaultDirectoryResolver DirectoryResolver { get; }

        public VaultRestoreJournalStore JournalStore { get; }

        private VaultRestoreOperationPathResolver PathResolver { get; }

        private VaultRestoreTerminalCleanupExecutor TerminalCleanupExecutor { get; }

        /// <summary>
        /// Gets the cleanup executor mock used to verify failure cleanup ordering.
        /// </summary>
        public Mock<IVaultRestorePreparationCleanupExecutor> CleanupExecutorMock { get; }

        /// <summary>
        /// Gets the optional callback invoked when preparation cleanup is requested.
        /// </summary>
        public Action<VaultRestorePreparationIntent, CancellationToken>? CleanupCallback { get; set; }

        public VaultRestoreOperationPreparer CreatePreparer(
            IVaultMaintenanceCoordinator maintenanceCoordinator,
            IVaultBackupService backupService,
            IVaultRestoreCandidateStager candidateStager)
        {
            return new VaultRestoreOperationPreparer(
                maintenanceCoordinator,
                backupService,
                candidateStager,
                DirectoryResolver,
                JournalStore,
                PathResolver,
                CleanupExecutorMock.Object,
                TerminalCleanupExecutor);
        }

        public VaultRestoreCandidate CreateCandidate(
            Guid candidateDirectoryId,
            Guid backupId,
            string vaultIdentity)
        {
            string candidateDirectory =
                Path.Combine(
                    DataPaths.RootDirectory,
                    ".DeskVault-Restore",
                    candidateDirectoryId.ToString("N"));

            string databaseDirectory =
                Path.Combine(
                    candidateDirectory,
                    "Database");

            Directory.CreateDirectory(
                databaseDirectory);

            byte[] databaseContents =
                Encoding.UTF8.GetBytes(
                    $"candidate database for {backupId:N}");

            string databasePath =
                Path.Combine(
                    databaseDirectory,
                    "DeskVault.db");

            File.WriteAllBytes(
                databasePath,
                databaseContents);

            string databaseSha256 =
                Convert.ToHexString(
                    SHA256.HashData(
                        databaseContents));

            var manifest =
                new VaultBackupManifest
                {
                    FormatVersion =
                        VaultBackupManifest.CurrentFormatVersion,

                    BackupId =
                        backupId,

                    VaultIdentity =
                        vaultIdentity,

                    CreatedAtUtc =
                        DateTimeOffset.UtcNow,

                    RecoveryTarget =
                        VaultBackupRecoveryTargetKind.OriginalWindowsDpapiCurrentUser,

                    KeyRecovery =
                        new VaultBackupKeyRecoveryMetadata
                        {
                            FormatVersion =
                                VaultBackupKeyRecoveryMetadata.CurrentFormatVersion,

                            ProtectionKind =
                                VaultBackupKeyProtectionKind.WindowsDpapi,

                            ProtectionScope =
                                VaultBackupKeyProtectionScope.CurrentUser
                        },

                    Components = []
                };

            return new VaultRestoreCandidate(
                candidateDirectory,
                manifest,
                databaseSha256);
        }

        public void Dispose()
        {
            if (Directory.Exists(TemporaryRoot))
            {
                Directory.Delete(
                    TemporaryRoot,
                    recursive: true);
            }
        }
    }

    private sealed class ProbeLease : IAsyncDisposable
    {
        public bool IsDisposed { get; private set; }

        public ValueTask DisposeAsync()
        {
            IsDisposed = true;

            return ValueTask.CompletedTask;
        }
    }
}
