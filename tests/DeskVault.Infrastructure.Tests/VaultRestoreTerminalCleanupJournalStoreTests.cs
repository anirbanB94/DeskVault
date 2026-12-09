using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies durable publication, strict reading and crash-safe retirement
/// of terminal restore cleanup plans.
/// </summary>
public sealed class VaultRestoreTerminalCleanupJournalStoreTests
{
    private const string TerminalCleanupPlanFileName =
        "restore.terminal.cleanup";

    /// <summary>
    /// Verifies that a terminal cleanup plan is durably published and
    /// can be read back against its exact Committed journal.
    /// </summary>
    [Fact]
    public async Task CreateTerminalCleanupPlanAsync_WhenCommittedJournalExists_PublishesReadablePlan()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal journal =
            await PersistTerminalJournalAsync(
                fixture.Store,
                VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal);

        // Act
        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            TestContext.Current.CancellationToken);

        VaultRestoreTerminalCleanupPlan? persistedPlan =
            await fixture.Store.ReadTerminalCleanupPlanAsync(
                journal,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(persistedPlan);
        AssertEquivalentPlan(plan, persistedPlan);

        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.JournalDirectory,
                    TerminalCleanupPlanFileName)));

        Assert.Equal(
            journal,
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));

        Assert.Empty(
            Directory.EnumerateFiles(
                fixture.JournalDirectory,
                ".restore-journal-*.tmp",
                SearchOption.TopDirectoryOnly));
    }

    /// <summary>
    /// Verifies that RolledBack is also an accepted terminal phase.
    /// </summary>
    [Fact]
    public async Task CreateTerminalCleanupPlanAsync_WhenRolledBackJournalExists_PublishesReadablePlan()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal journal =
            await PersistTerminalJournalAsync(
                fixture.Store,
                VaultRestoreJournalPhase.RolledBack);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal);

        // Act
        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            TestContext.Current.CancellationToken);

        VaultRestoreTerminalCleanupPlan? persistedPlan =
            await fixture.Store.ReadTerminalCleanupPlanAsync(
                journal,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(persistedPlan);
        Assert.Equal(VaultRestoreJournalPhase.RolledBack, persistedPlan.Phase);
        AssertEquivalentPlan(plan, persistedPlan);
    }

    /// <summary>
    /// Verifies that publishing the exact same plan twice is idempotent.
    /// </summary>
    [Fact]
    public async Task CreateTerminalCleanupPlanAsync_WhenSamePlanAlreadyExists_IsIdempotent()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal journal =
            await PersistTerminalJournalAsync(
                fixture.Store,
                VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal);

        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            TestContext.Current.CancellationToken);

        // Act
        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            TestContext.Current.CancellationToken);

        // Assert
        AssertEquivalentPlan(
            plan,
            await fixture.Store.ReadTerminalCleanupPlanAsync(
                journal,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a plan cannot be published against a stale terminal
    /// snapshot after the durable journal has advanced to another phase.
    /// </summary>
    [Fact]
    public async Task CreateTerminalCleanupPlanAsync_WhenExpectedJournalIsStale_RejectsWithoutPublishingPlan()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal persistedJournal =
            await PersistTerminalJournalAsync(
                fixture.Store,
                VaultRestoreJournalPhase.Committed);

        VaultRestoreJournal staleJournal =
            persistedJournal with
            {
                Phase = VaultRestoreJournalPhase.RolledBack
            };

        VaultRestoreTerminalCleanupPlan stalePlan =
            CreatePlan(staleJournal);

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () =>
                await fixture.Store.CreateTerminalCleanupPlanAsync(
                    staleJournal,
                    stalePlan,
                    TestContext.Current.CancellationToken));

        // Assert
        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.JournalDirectory,
                    TerminalCleanupPlanFileName)));

        Assert.Equal(
            persistedJournal,
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a missing plan is a resumable state while the terminal
    /// journal remains present and authoritative.
    /// </summary>
    [Fact]
    public async Task ReadTerminalCleanupPlanAsync_WhenPlanIsMissing_ReturnsNullAndPreservesJournal()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal journal =
            await PersistTerminalJournalAsync(
                fixture.Store,
                VaultRestoreJournalPhase.Committed);

        // Act
        VaultRestoreTerminalCleanupPlan? plan =
            await fixture.Store.ReadTerminalCleanupPlanAsync(
                journal,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(plan);

        Assert.Equal(
            journal,
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that duplicate JSON property names in the plan are rejected.
    /// </summary>
    [Fact]
    public async Task ReadTerminalCleanupPlanAsync_WhenPlanContainsDuplicateProperties_ThrowsInvalidDataException()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal journal =
            await PersistTerminalJournalAsync(
                fixture.Store,
                VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal);

        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            TestContext.Current.CancellationToken);

        string planPath =
            Path.Combine(
                fixture.JournalDirectory,
                TerminalCleanupPlanFileName);

        await File.WriteAllTextAsync(
            planPath,
            """
            {
                "formatVersion": 1,
                "formatVersion": 1
            }
            """,
            TestContext.Current.CancellationToken);

        // Act and assert
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Store.ReadTerminalCleanupPlanAsync(
                    journal,
                    TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that an unexpected sibling blocks terminal plan reading
    /// without changing the journal or cleanup plan.
    /// </summary>
    [Fact]
    public async Task ReadTerminalCleanupPlanAsync_WhenUnexpectedSiblingExists_ThrowsAndPreservesMetadata()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal journal =
            await PersistTerminalJournalAsync(
                fixture.Store,
                VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal);

        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            TestContext.Current.CancellationToken);

        string unexpectedPath =
            Path.Combine(
                fixture.JournalDirectory,
                "unexpected-state.bin");

        await File.WriteAllTextAsync(
            unexpectedPath,
            "unexpected",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Store.ReadTerminalCleanupPlanAsync(
                    journal,
                    TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            journal,
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));

        Assert.True(File.Exists(
            Path.Combine(
                fixture.JournalDirectory,
                TerminalCleanupPlanFileName)));

        Assert.True(File.Exists(unexpectedPath));
    }

    /// <summary>
    /// Verifies that successful retirement removes the plan first, then
    /// the journal, and finally the now-empty journal directory.
    /// </summary>
    [Fact]
    public async Task RetireTerminalCleanupPlanAndJournalAsync_WhenPlanMatches_RemovesPlanAndJournalDirectory()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal journal =
            await PersistTerminalJournalAsync(
                fixture.Store,
                VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal);

        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            TestContext.Current.CancellationToken);

        // Act
        await fixture.Store.RetireTerminalCleanupPlanAndJournalAsync(
            journal,
            plan,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.False(Directory.Exists(fixture.JournalDirectory));

        Assert.Null(
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that an interrupted preparation-intent retirement can be
    /// completed safely during terminal metadata retirement.
    /// </summary>
    [Fact]
    public async Task RetireTerminalCleanupPlanAndJournalAsync_WhenMatchingPreparationIntentRemains_RetiresIntentBeforeJournal()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal initialJournal =
            CreateJournal();

        VaultRestorePreparationIntent intent =
            VaultRestorePreparationIntent.Create(
                initialJournal.OperationId,
                initialJournal.CandidateDirectoryId,
                initialJournal.PreviousCandidateDirectoryId,
                initialJournal.PreviousBackupId,
                initialJournal.CanonicalDatabaseSha256,
                initialJournal.CreatedAtUtc);

        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        await fixture.Store.CreateAsync(
            initialJournal,
            TestContext.Current.CancellationToken);

        VaultRestoreJournal journal =
            await AdvanceJournalToTerminalAsync(
                fixture.Store,
                initialJournal,
                VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal);

        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            TestContext.Current.CancellationToken);

        string intentPath =
            Path.Combine(
                fixture.JournalDirectory,
                "restore.preparation");

        Assert.True(File.Exists(intentPath));

        // Act
        await fixture.Store.RetireTerminalCleanupPlanAndJournalAsync(
            journal,
            plan,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.False(File.Exists(intentPath));
        Assert.False(Directory.Exists(fixture.JournalDirectory));
        Assert.Null(
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that an unexpected entry prevents metadata retirement
    /// and leaves the terminal journal and plan available for recovery.
    /// </summary>
    [Fact]
    public async Task RetireTerminalCleanupPlanAndJournalAsync_WhenUnexpectedSiblingExists_PreservesJournalAndPlan()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal journal =
            await PersistTerminalJournalAsync(
                fixture.Store,
                VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal);

        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            TestContext.Current.CancellationToken);

        string unexpectedPath =
            Path.Combine(
                fixture.JournalDirectory,
                "unexpected-state.bin");

        await File.WriteAllTextAsync(
            unexpectedPath,
            "unexpected",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Store.RetireTerminalCleanupPlanAndJournalAsync(
                    journal,
                    plan,
                    TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            journal,
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));

        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.JournalDirectory,
                    TerminalCleanupPlanFileName)));

        Assert.True(File.Exists(unexpectedPath));
    }

    /// <summary>
    /// Verifies that a different expected plan cannot retire the persisted
    /// terminal cleanup authorization.
    /// </summary>
    [Fact]
    public async Task RetireTerminalCleanupPlanAndJournalAsync_WhenExpectedPlanDiffers_PreservesJournalAndPlan()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal journal =
            await PersistTerminalJournalAsync(
                fixture.Store,
                VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupPlan persistedPlan =
            CreatePlan(journal);

        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            persistedPlan,
            TestContext.Current.CancellationToken);

        VaultRestoreTerminalCleanupPlan differentPlan =
            VaultRestoreTerminalCleanupPlan.Create(
                journal,
                [],
                persistedPlan.CreatedAtUtc.AddSeconds(1));

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () =>
                await fixture.Store.RetireTerminalCleanupPlanAndJournalAsync(
                    journal,
                    differentPlan,
                    TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            journal,
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));

        AssertEquivalentPlan(
            persistedPlan,
            await fixture.Store.ReadTerminalCleanupPlanAsync(
                journal,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that an already-cancelled create request publishes no plan
    /// and leaves the terminal journal unchanged.
    /// </summary>
    [Fact]
    public async Task CreateTerminalCleanupPlanAsync_WhenAlreadyCancelled_DoesNotPublishPlan()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestoreJournal journal =
            await PersistTerminalJournalAsync(
                fixture.Store,
                VaultRestoreJournalPhase.Committed);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () =>
                await fixture.Store.CreateTerminalCleanupPlanAsync(
                    journal,
                    plan,
                    cancellationTokenSource.Token));

        // Assert
        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.JournalDirectory,
                    TerminalCleanupPlanFileName)));

        Assert.Equal(
            journal,
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Creates a valid terminal cleanup plan with an empty inventory.
    /// </summary>
    /// <summary>
    /// Verifies every scalar property and inventory entry of a persisted
    /// terminal cleanup plan without relying on collection reference equality.
    /// </summary>
    /// <param name="expected">The expected terminal cleanup plan.</param>
    /// <param name="actual">The plan reconstructed from durable storage.</param>
    private static void AssertEquivalentPlan(
        VaultRestoreTerminalCleanupPlan expected,
        VaultRestoreTerminalCleanupPlan? actual)
    {
        VaultRestoreTerminalCleanupPlan actualPlan =
            Assert.IsType<VaultRestoreTerminalCleanupPlan>(actual);

        Assert.Equal(expected.FormatVersion, actualPlan.FormatVersion);
        Assert.Equal(expected.OperationId, actualPlan.OperationId);
        Assert.Equal(expected.RequestedBackupId, actualPlan.RequestedBackupId);
        Assert.Equal(expected.CandidateDirectoryId, actualPlan.CandidateDirectoryId);
        Assert.Equal(expected.PreviousBackupId, actualPlan.PreviousBackupId);
        Assert.Equal(expected.PreviousCandidateDirectoryId, actualPlan.PreviousCandidateDirectoryId);

        Assert.Equal(expected.VaultIdentity, actualPlan.VaultIdentity);
        Assert.Equal(expected.CanonicalDatabaseSha256, actualPlan.CanonicalDatabaseSha256);
        Assert.Equal(expected.RequestedCandidateDatabaseSha256, actualPlan.RequestedCandidateDatabaseSha256);
        Assert.Equal(expected.PreviousCandidateDatabaseSha256, actualPlan.PreviousCandidateDatabaseSha256);

        Assert.Equal(expected.Phase, actualPlan.Phase);
        Assert.Equal(expected.JournalCreatedAtUtc, actualPlan.JournalCreatedAtUtc);
        Assert.Equal(expected.JournalUpdatedAtUtc, actualPlan.JournalUpdatedAtUtc);
        Assert.Equal(expected.CreatedAtUtc, actualPlan.CreatedAtUtc);

        Assert.True(
            expected.Entries.SequenceEqual(actualPlan.Entries),
            "Persisted terminal cleanup inventory entries differ from the expected entries.");
    }
    private static VaultRestoreTerminalCleanupPlan CreatePlan(
        VaultRestoreJournal journal)
    {
        return VaultRestoreTerminalCleanupPlan.Create(
            journal,
            [],
            DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Persists a complete restore journal through the normal state machine
    /// until the requested terminal phase is reached.
    /// </summary>
    private static async Task<VaultRestoreJournal> PersistTerminalJournalAsync(
        VaultRestoreJournalStore store,
        VaultRestoreJournalPhase terminalPhase)
    {
        VaultRestoreJournal journal =
            CreateJournal();

        await store.CreateAsync(
            journal,
            TestContext.Current.CancellationToken);

        return await AdvanceJournalToTerminalAsync(
            store,
            journal,
            terminalPhase);
    }

    /// <summary>
    /// Advances the supplied Prepared journal through its normal durable
    /// transitions to Committed or RolledBack.
    /// </summary>
    private static async Task<VaultRestoreJournal> AdvanceJournalToTerminalAsync(
        VaultRestoreJournalStore store,
        VaultRestoreJournal initialJournal,
        VaultRestoreJournalPhase terminalPhase)
    {
        VaultRestoreJournalPhase[] phases =
            terminalPhase switch
            {
                VaultRestoreJournalPhase.Committed =>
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
                ],

                VaultRestoreJournalPhase.RolledBack =>
                [
                    VaultRestoreJournalPhase.RollbackStarted,
                    VaultRestoreJournalPhase.DatabaseRollbackStarted,
                    VaultRestoreJournalPhase.DatabaseRolledBack,
                    VaultRestoreJournalPhase.DocumentsRollbackStarted,
                    VaultRestoreJournalPhase.DocumentsRolledBack,
                    VaultRestoreJournalPhase.DocumentKeyRollbackStarted,
                    VaultRestoreJournalPhase.DocumentKeyRolledBack,
                    VaultRestoreJournalPhase.DatabaseKeyRollbackStarted,
                    VaultRestoreJournalPhase.DatabaseKeyRolledBack,
                    VaultRestoreJournalPhase.RollbackVerificationStarted,
                    VaultRestoreJournalPhase.RollbackVerified,
                    VaultRestoreJournalPhase.RolledBack
                ],

                _ => throw new ArgumentOutOfRangeException(
                    nameof(terminalPhase),
                    terminalPhase,
                    "Only Committed and RolledBack are supported test terminal phases.")
            };

        VaultRestoreJournal currentJournal =
            initialJournal;

        foreach (VaultRestoreJournalPhase phase in phases)
        {
            VaultRestoreJournal nextJournal =
                currentJournal.TransitionTo(
                    phase,
                    DateTimeOffset.UtcNow);

            currentJournal =
                await store.PersistTransitionAsync(
                    currentJournal,
                    nextJournal,
                    TestContext.Current.CancellationToken);
        }

        return currentJournal;
    }

    /// <summary>
    /// Creates a valid initial journal with independent operation identities
    /// and database fingerprints.
    /// </summary>
    private static VaultRestoreJournal CreateJournal()
    {
        return VaultRestoreJournal.Create(
            operationId: Guid.NewGuid(),
            requestedBackupId: Guid.NewGuid(),
            candidateDirectoryId: Guid.NewGuid(),
            previousBackupId: Guid.NewGuid(),
            previousCandidateDirectoryId: Guid.NewGuid(),
            vaultIdentity: new string('A', 64),
            canonicalDatabaseSha256: new string('B', 64),
            requestedCandidateDatabaseSha256: new string('C', 64),
            previousCandidateDatabaseSha256: new string('D', 64),
            createdAtUtc: DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Owns the isolated vault directory, directory resolver and journal store
    /// used by one terminal cleanup journal-store test.
    /// </summary>
    private sealed class TestFixture : IDisposable
    {
        private readonly string _temporaryRoot;

        /// <summary>
        /// Initializes an isolated vault root and journal store.
        /// </summary>
        public TestFixture()
        {
            _temporaryRoot =
                Path.Combine(
                    Path.GetTempPath(),
                    nameof(VaultRestoreTerminalCleanupJournalStoreTests),
                    Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(_temporaryRoot);

            DataPaths =
                new DeskVaultDataPaths(_temporaryRoot);

            var directoryResolver =
                new CanonicalVaultDirectoryResolver(DataPaths);

            Store =
                new VaultRestoreJournalStore(directoryResolver);
        }

        /// <summary>
        /// Gets the isolated DeskVault data paths.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the journal store under test.
        /// </summary>
        public VaultRestoreJournalStore Store { get; }

        /// <summary>
        /// Gets the expected restore-journal directory.
        /// </summary>
        public string JournalDirectory =>
            Path.Combine(
                DataPaths.RootDirectory,
                "Security",
                "Coordination",
                "VaultRestore");

        /// <inheritdoc />
        public void Dispose()
        {
            if (Directory.Exists(_temporaryRoot))
            {
                Directory.Delete(
                    _temporaryRoot,
                    recursive: true);
            }
        }
    }
}
