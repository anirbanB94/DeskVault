using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies durable restore journal creation, reading, phase transitions,
/// stale-write rejection, strict deserialization and cancellation behavior.
/// </summary>
public sealed class VaultRestoreJournalStoreTests
{
    private const string JournalFileName =
        "restore.journal";

    private const string PreparationIntentFileName =
        "restore.preparation";

    private static readonly string[] ExpectedJournalDirectories =
    [
        "Security",
        Path.Combine("Security", "Coordination"),
        Path.Combine("Security", "Coordination", "VaultRestore")
    ];

    /// <summary>
    /// Verifies that creating a valid initial journal publishes a readable
    /// Prepared state and leaves no temporary journal file behind.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenJournalIsValid_PublishesReadableJournal()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestoreJournal journal =
            CreateJournal();

        // Act
        await fixture.Store.CreateAsync(
            journal,
            TestContext.Current.CancellationToken);

        VaultRestoreJournal? persistedJournal =
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(persistedJournal);
        Assert.Equal(journal, persistedJournal);

        Assert.Equal(
            VaultRestoreJournalPhase.Prepared,
            persistedJournal.Phase);

        // Verify that all three database fingerprints survive persistence.
        Assert.Equal(
            journal.CanonicalDatabaseSha256,
            persistedJournal.CanonicalDatabaseSha256);

        Assert.Equal(
            journal.RequestedCandidateDatabaseSha256,
            persistedJournal.RequestedCandidateDatabaseSha256);

        Assert.Equal(
            journal.PreviousCandidateDatabaseSha256,
            persistedJournal.PreviousCandidateDatabaseSha256);

        string journalDirectory =
            fixture.JournalDirectory;

        Assert.True(
            File.Exists(
                Path.Combine(
                    journalDirectory,
                    JournalFileName)));

        Assert.Empty(
            Directory.EnumerateFiles(
                journalDirectory,
                ".restore-journal-*.tmp",
                SearchOption.TopDirectoryOnly));
    }

    /// <summary>
    /// Verifies that a second initial journal cannot replace an existing
    /// restore operation's durable state.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenJournalAlreadyExists_RejectsWithoutReplacingExistingJournal()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestoreJournal originalJournal =
            CreateJournal();

        VaultRestoreJournal competingJournal =
            CreateJournal();

        await fixture.Store.CreateAsync(
            originalJournal,
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<IOException>(
            async () =>
                await fixture.Store.CreateAsync(
                    competingJournal,
                    TestContext.Current.CancellationToken));

        // Assert
        VaultRestoreJournal? persistedJournal =
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            originalJournal,
            persistedJournal);

        Assert.Empty(
            Directory.EnumerateFiles(
                fixture.JournalDirectory,
                ".restore-journal-*.tmp",
                SearchOption.TopDirectoryOnly));
    }

    /// <summary>
    /// Verifies that a permitted phase transition is durably persisted
    /// and returned by the next journal read.
    /// </summary>
    [Fact]
    public async Task PersistTransitionAsync_WhenTransitionIsValid_PersistsNextPhase()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestoreJournal initialJournal =
            CreateJournal();

        await fixture.Store.CreateAsync(
            initialJournal,
            TestContext.Current.CancellationToken);

        VaultRestoreJournal nextJournal =
            initialJournal.TransitionTo(
                VaultRestoreJournalPhase.PromotionStarted,
                DateTimeOffset.UtcNow);

        // Act
        VaultRestoreJournal persistedResult =
            await fixture.Store.PersistTransitionAsync(
                initialJournal,
                nextJournal,
                TestContext.Current.CancellationToken);

        VaultRestoreJournal? rereadJournal =
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            nextJournal,
            persistedResult);

        Assert.Equal(
            nextJournal,
            rereadJournal);

        Assert.Equal(
            VaultRestoreJournalPhase.PromotionStarted,
            rereadJournal!.Phase);

        Assert.True(
            rereadJournal.UpdatedAtUtc >=
            rereadJournal.CreatedAtUtc);
    }

    /// <summary>
    /// Verifies that database fingerprints cannot be changed during a
    /// durable journal phase transition.
    /// </summary>
    [Fact]
    public async Task PersistTransitionAsync_WhenDatabaseFingerprintChanges_RejectsWithoutReplacingJournal()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestoreJournal initialJournal =
            CreateJournal();

        await fixture.Store.CreateAsync(
            initialJournal,
            TestContext.Current.CancellationToken);

        VaultRestoreJournal nextJournal =
            initialJournal.TransitionTo(
                VaultRestoreJournalPhase.PromotionStarted,
                DateTimeOffset.UtcNow);

        VaultRestoreJournal tamperedNextJournal =
            nextJournal with
            {
                RequestedCandidateDatabaseSha256 =
                    new string('E', 64)
            };

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Store.PersistTransitionAsync(
                    initialJournal,
                    tamperedNextJournal,
                    TestContext.Current.CancellationToken));

        // Assert
        VaultRestoreJournal? persistedJournal =
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            initialJournal,
            persistedJournal);
    }

    /// <summary>
    /// Verifies that a transition based on stale journal state cannot
    /// overwrite a newer durable transition.
    /// </summary>
    [Fact]
    public async Task PersistTransitionAsync_WhenExpectedJournalIsStale_RejectsWithoutOverwriting()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestoreJournal initialJournal =
            CreateJournal();

        await fixture.Store.CreateAsync(
            initialJournal,
            TestContext.Current.CancellationToken);

        VaultRestoreJournal currentJournal =
            initialJournal.TransitionTo(
                VaultRestoreJournalPhase.PromotionStarted,
                DateTimeOffset.UtcNow);

        await fixture.Store.PersistTransitionAsync(
            initialJournal,
            currentJournal,
            TestContext.Current.CancellationToken);

        // Build a different valid transition from the stale original state.
        VaultRestoreJournal staleNextJournal =
            initialJournal.TransitionTo(
                VaultRestoreJournalPhase.RecoveryRequired,
                DateTimeOffset.UtcNow);

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            async () =>
                await fixture.Store.PersistTransitionAsync(
                    initialJournal,
                    staleNextJournal,
                    TestContext.Current.CancellationToken));

        // Assert
        VaultRestoreJournal? persistedJournal =
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            currentJournal,
            persistedJournal);
    }

    /// <summary>
    /// Verifies that an illegal transition is rejected by the journal
    /// state machine before any persistence operation is attempted.
    /// </summary>
    [Fact]
    public void TransitionTo_WhenPhaseTransitionIsIllegal_Throws()
    {
        // Arrange
        VaultRestoreJournal journal =
            CreateJournal();

        // Act
        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(
                () => journal.TransitionTo(
                    VaultRestoreJournalPhase.DatabasePromoted,
                    DateTimeOffset.UtcNow));

        // Assert
        Assert.Contains(
            "cannot transition",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.Equal(
            VaultRestoreJournalPhase.Prepared,
            journal.Phase);
    }

    /// <summary>
    /// Verifies that a journal containing malformed JSON is rejected
    /// rather than interpreted as an absent journal.
    /// </summary>
    [Fact]
    public async Task ReadAsync_WhenJournalContainsMalformedJson_ThrowsInvalidDataException()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        await fixture.Store.CreateAsync(
            CreateJournal(),
            TestContext.Current.CancellationToken);

        await File.WriteAllTextAsync(
            fixture.JournalPath,
            "{",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Store.ReadAsync(
                    TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that duplicate JSON property names are rejected even when
    /// the remaining journal content is not present.
    /// </summary>
    [Fact]
    public async Task ReadAsync_WhenJournalContainsDuplicateProperties_ThrowsInvalidDataException()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        await fixture.Store.CreateAsync(
            CreateJournal(),
            TestContext.Current.CancellationToken);

        const string duplicatePropertiesJson =
            """
            {
                "formatVersion": 2,
                "formatVersion": 2
            }
            """;

        await File.WriteAllTextAsync(
            fixture.JournalPath,
            duplicatePropertiesJson,
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Store.ReadAsync(
                    TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a journal with an unsupported format version is rejected.
    /// </summary>
    [Fact]
    public async Task ReadAsync_WhenJournalFormatVersionIsUnsupported_ThrowsInvalidDataException()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        await fixture.Store.CreateAsync(
            CreateJournal(),
            TestContext.Current.CancellationToken);

        string serializedJournal =
            await File.ReadAllTextAsync(
                fixture.JournalPath,
                TestContext.Current.CancellationToken);

        const string supportedVersion =
            "\"formatVersion\": 2";

        Assert.Contains(
            supportedVersion,
            serializedJournal,
            StringComparison.Ordinal);

        string unsupportedJournal =
            serializedJournal.Replace(
                supportedVersion,
                "\"formatVersion\": 999",
                StringComparison.Ordinal);

        await File.WriteAllTextAsync(
            fixture.JournalPath,
            unsupportedJournal,
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Store.ReadAsync(
                    TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that reading a vault without a restore journal returns null
    /// and does not create the restore journal directory hierarchy.
    /// </summary>
    [Fact]
    public async Task ReadAsync_WhenJournalDoesNotExist_ReturnsNullWithoutCreatingDirectories()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        // Act
        VaultRestoreJournal? journal =
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(journal);

        Assert.False(
            Directory.Exists(
                fixture.JournalDirectory));

        Assert.False(
            Directory.Exists(
                Path.Combine(
                    fixture.DataPaths.RootDirectory,
                    "Security")));
    }

    /// <summary>
    /// Verifies that cancellation before initial journal creation prevents
    /// creation of the journal directory or any journal file.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenAlreadyCancelled_DoesNotCreateJournalDirectories()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        VaultRestoreJournal journal =
            CreateJournal();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () =>
                await fixture.Store.CreateAsync(
                    journal,
                    cancellationTokenSource.Token));

        // Assert
        Assert.False(
            Directory.Exists(
                fixture.JournalDirectory));

        Assert.False(
            Directory.Exists(
                Path.Combine(
                    fixture.DataPaths.RootDirectory,
                    "Security")));
    }

    /// <summary>
    /// Verifies that cancellation before reading does not create a journal
    /// directory or change the journal store's persistent state.
    /// </summary>
    [Fact]
    public async Task ReadAsync_WhenAlreadyCancelled_DoesNotCreateJournalDirectories()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () =>
                await fixture.Store.ReadAsync(
                    cancellationTokenSource.Token));

        // Assert
        Assert.False(
            Directory.Exists(
                fixture.JournalDirectory));
    }

    /// <summary>
    /// Creates a valid initial journal with independent identities,
    /// a deterministic logical vault identity and valid database fingerprints.
    /// </summary>
    /// <summary>
    /// Verifies that a valid preparation intent is durably published before
    /// the complete Prepared journal exists.
    /// </summary>
    [Fact]
    public async Task CreatePreparationIntentAsync_WhenIntentIsValid_PublishesReadableIntent()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        // Act
        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        VaultRestorePreparationIntent? persistedIntent =
            await fixture.Store.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken);

        VaultRestoreJournal? journal =
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(intent, persistedIntent);
        Assert.Null(journal);

        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.JournalDirectory,
                    PreparationIntentFileName)));

        Assert.Empty(
            Directory.EnumerateFiles(
                fixture.JournalDirectory,
                ".restore-journal-*.tmp",
                SearchOption.TopDirectoryOnly));
    }

    /// <summary>
    /// Verifies that an existing preparation intent cannot be replaced by
    /// a competing restore operation.
    /// </summary>
    [Fact]
    public async Task CreatePreparationIntentAsync_WhenIntentAlreadyExists_RejectsWithoutReplacingExistingIntent()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent originalIntent =
            CreatePreparationIntent();

        VaultRestorePreparationIntent competingIntent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            originalIntent,
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<IOException>(
            async () =>
                await fixture.Store.CreatePreparationIntentAsync(
                    competingIntent,
                    TestContext.Current.CancellationToken));

        // Assert
        VaultRestorePreparationIntent? persistedIntent =
            await fixture.Store.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(originalIntent, persistedIntent);
    }

    /// <summary>
    /// Verifies that a previous restore journal prevents a new preparation
    /// intent from being published.
    /// </summary>
    [Fact]
    public async Task CreatePreparationIntentAsync_WhenRestoreJournalAlreadyExists_RejectsWithoutPublishingIntent()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        await fixture.Store.CreateAsync(
            CreateJournal(),
            TestContext.Current.CancellationToken);

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        // Act
        await Assert.ThrowsAsync<IOException>(
            async () =>
                await fixture.Store.CreatePreparationIntentAsync(
                    intent,
                    TestContext.Current.CancellationToken));

        // Assert
        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.JournalDirectory,
                    PreparationIntentFileName)));
    }

    /// <summary>
    /// Verifies that an intent is retired only after its matching Prepared
    /// journal has been published and verified from durable storage.
    /// </summary>
    [Fact]
    public async Task RetirePreparationIntentAsync_WhenMatchingPreparedJournalExists_RemovesIntent()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        VaultRestoreJournal journal =
            VaultRestoreJournal.Create(
                intent.OperationId,
                Guid.NewGuid(),
                intent.RequestedCandidateDirectoryId,
                Guid.NewGuid(),
                intent.PreviousCandidateDirectoryId,
                new string('A', 64),
                intent.CanonicalDatabaseSha256,
                new string('C', 64),
                new string('D', 64),
                DateTimeOffset.UtcNow);

        await fixture.Store.CreateAsync(
            journal,
            TestContext.Current.CancellationToken);

        // Act
        await fixture.Store.RetirePreparationIntentAsync(
            intent,
            journal,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(
            await fixture.Store.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken));

        Assert.True(
            File.Exists(
                fixture.JournalPath));
    }

    /// <summary>
    /// Creates a valid preparation intent with independent operation and
    /// candidate identifiers and a deterministic canonical fingerprint.
    /// </summary>
    /// <summary>
    /// Verifies that a matching intent can be retired when no journal exists
    /// and the intent is the journal directory's only entry.
    /// </summary>
    [Fact]
    public async Task RetirePreparationIntentWithoutJournalAsync_WhenIntentIsOnlyEntry_RemovesIntentAndEmptyJournalDirectory()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        string coordinationDirectory =
            Path.GetDirectoryName(fixture.JournalDirectory)!;

        // Act
        await fixture.Store.RetirePreparationIntentWithoutJournalAsync(
            intent,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.False(
            Directory.Exists(fixture.JournalDirectory));

        Assert.True(
            Directory.Exists(coordinationDirectory));

        Assert.Null(
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));

        Assert.Null(
            await fixture.Store.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that no-journal retirement rejects a mismatched intent and
    /// preserves the actually persisted intent.
    /// </summary>
    [Fact]
    public async Task RetirePreparationIntentWithoutJournalAsync_WhenIntentDoesNotMatch_PreservesPersistedIntent()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent persistedIntent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            persistedIntent,
            TestContext.Current.CancellationToken);

        VaultRestorePreparationIntent mismatchedIntent =
            persistedIntent with
            {
                CanonicalDatabaseSha256 =
                    new string('E', 64)
            };

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Store.RetirePreparationIntentWithoutJournalAsync(
                mismatchedIntent,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            persistedIntent,
            await fixture.Store.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken));

        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.JournalDirectory,
                    PreparationIntentFileName)));
    }

    /// <summary>
    /// Verifies that the no-journal retirement path refuses to run after
    /// an authoritative restore journal has been published.
    /// </summary>
    [Fact]
    public async Task RetirePreparationIntentWithoutJournalAsync_WhenJournalExists_PreservesIntentAndJournal()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        VaultRestoreJournal journal =
            VaultRestoreJournal.Create(
                intent.OperationId,
                Guid.NewGuid(),
                intent.RequestedCandidateDirectoryId,
                Guid.NewGuid(),
                intent.PreviousCandidateDirectoryId,
                new string('A', 64),
                intent.CanonicalDatabaseSha256,
                new string('C', 64),
                new string('D', 64),
                DateTimeOffset.UtcNow);

        await fixture.Store.CreateAsync(
            journal,
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Store.RetirePreparationIntentWithoutJournalAsync(
                intent,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            intent,
            await fixture.Store.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken));

        Assert.Equal(
            journal,
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that unexpected journal-directory entries prevent intent
    /// retirement and are never deleted.
    /// </summary>
    [Fact]
    public async Task RetirePreparationIntentWithoutJournalAsync_WhenUnexpectedEntryExists_PreservesAllEntries()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        string unexpectedPath =
            Path.Combine(
                fixture.JournalDirectory,
                "unexpected-state.bin");

        await File.WriteAllTextAsync(
            unexpectedPath,
            "must be preserved",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Store.RetirePreparationIntentWithoutJournalAsync(
                intent,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.True(File.Exists(unexpectedPath));

        Assert.Equal(
            "must be preserved",
            await File.ReadAllTextAsync(
                unexpectedPath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            intent,
            await fixture.Store.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that an empty journal directory left after intent retirement
    /// is treated as a clean no-journal state.
    /// </summary>
    [Fact]
    public async Task ReadAsync_WhenJournalDirectoryExistsButIsEmpty_ReturnsNull()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        Directory.CreateDirectory(
            fixture.JournalDirectory);

        // Act
        VaultRestoreJournal? journal =
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(journal);

        Assert.Null(
            await fixture.Store.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a cleanup plan is durably published and read back
    /// with all intent-bound fields and ordered entries intact.
    /// </summary>
    [Fact]
    public async Task CreatePreparationCleanupPlanAsync_WhenPlanIsValid_PublishesReadablePlan()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        VaultRestorePreparationCleanupPlan plan =
            CreatePreparationCleanupPlan(intent);

        // Act
        await fixture.Store.CreatePreparationCleanupPlanAsync(
            intent,
            plan,
            TestContext.Current.CancellationToken);

        VaultRestorePreparationCleanupPlan? persistedPlan =
            await fixture.Store.ReadPreparationCleanupPlanAsync(
                intent,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.NotNull(persistedPlan);
        Assert.Equal(plan.FormatVersion, persistedPlan.FormatVersion);
        Assert.Equal(plan.OperationId, persistedPlan.OperationId);
        Assert.Equal(plan.RequestedCandidateDirectoryId, persistedPlan.RequestedCandidateDirectoryId);
        Assert.Equal(plan.PreviousCandidateDirectoryId, persistedPlan.PreviousCandidateDirectoryId);
        Assert.Equal(plan.PreviousBackupId, persistedPlan.PreviousBackupId);
        Assert.Equal(plan.CanonicalDatabaseSha256, persistedPlan.CanonicalDatabaseSha256);
        Assert.Equal(plan.CreatedAtUtc, persistedPlan.CreatedAtUtc);
        Assert.Equal(plan.Entries, persistedPlan.Entries);

        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.JournalDirectory,
                    VaultRestorePreparationCleanupPlan.FileName)));

        Assert.Empty(
            Directory.EnumerateFiles(
                fixture.JournalDirectory,
                ".restore-journal-*.tmp",
                SearchOption.TopDirectoryOnly));

        Assert.Null(
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that publishing the same plan is idempotent and a competing
    /// plan cannot replace the durable cleanup inventory.
    /// </summary>
    [Fact]
    public async Task CreatePreparationCleanupPlanAsync_WhenPlanAlreadyExists_IsIdempotentAndRejectsDifferentPlan()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        VaultRestorePreparationCleanupPlan originalPlan =
            CreatePreparationCleanupPlan(intent);

        await fixture.Store.CreatePreparationCleanupPlanAsync(
            intent,
            originalPlan,
            TestContext.Current.CancellationToken);

        VaultRestorePreparationCleanupPlan competingPlan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                [],
                originalPlan.CreatedAtUtc.AddSeconds(1));

        // Act
        await fixture.Store.CreatePreparationCleanupPlanAsync(
            intent,
            originalPlan,
            TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Store.CreatePreparationCleanupPlanAsync(
                intent,
                competingPlan,
                TestContext.Current.CancellationToken));

        // Assert
        VaultRestorePreparationCleanupPlan? persistedPlan =
            await fixture.Store.ReadPreparationCleanupPlanAsync(
                intent,
                TestContext.Current.CancellationToken);

        Assert.NotNull(persistedPlan);
        Assert.Equal(originalPlan.CreatedAtUtc, persistedPlan.CreatedAtUtc);
    }

    /// <summary>
    /// Verifies that a publication temporary file is treated as incomplete
    /// recovery state rather than an absent cleanup plan.
    /// </summary>
    [Fact]
    public async Task ReadPreparationCleanupPlanAsync_WhenPublicationTemporaryFileExists_ThrowsInvalidDataException()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        string temporaryPath =
            Path.Combine(
                fixture.JournalDirectory,
                ".restore-journal-interrupted.tmp");

        await File.WriteAllTextAsync(
            temporaryPath,
            "incomplete",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Store.ReadPreparationCleanupPlanAsync(
                intent,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.True(File.Exists(temporaryPath));
        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.JournalDirectory,
                    PreparationIntentFileName)));
    }

    /// <summary>
    /// Verifies that malformed cleanup-plan JSON remains fail-closed
    /// and is never interpreted as an absent plan.
    /// </summary>
    [Fact]
    public async Task ReadPreparationCleanupPlanAsync_WhenPlanIsMalformed_ThrowsInvalidDataException()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        string planPath =
            Path.Combine(
                fixture.JournalDirectory,
                VaultRestorePreparationCleanupPlan.FileName);

        await File.WriteAllTextAsync(
            planPath,
            "{",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Store.ReadPreparationCleanupPlanAsync(
                intent,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.True(File.Exists(planPath));
    }

    /// <summary>
    /// Verifies that cleanup-plan retirement deletes the plan before the
    /// intent and removes only the now-empty journal directory.
    /// </summary>
    [Fact]
    public async Task RetirePreparationCleanupPlanAndIntentWithoutJournalAsync_WhenPlanMatches_RemovesPlanIntentAndEmptyDirectory()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        VaultRestorePreparationCleanupPlan plan =
            CreatePreparationCleanupPlan(intent);

        await fixture.Store.CreatePreparationCleanupPlanAsync(
            intent,
            plan,
            TestContext.Current.CancellationToken);

        string coordinationDirectory =
            Path.GetDirectoryName(fixture.JournalDirectory)!;

        string planPath =
            Path.Combine(
                fixture.JournalDirectory,
                VaultRestorePreparationCleanupPlan.FileName);

        // Act
        await fixture.Store.RetirePreparationCleanupPlanAndIntentWithoutJournalAsync(
            intent,
            plan,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.False(File.Exists(planPath));
        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.JournalDirectory,
                    PreparationIntentFileName)));

        Assert.False(
            Directory.Exists(fixture.JournalDirectory));

        Assert.True(
            Directory.Exists(coordinationDirectory));

        Assert.Null(
            await fixture.Store.ReadAsync(
                TestContext.Current.CancellationToken));

        Assert.Null(
            await fixture.Store.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a mismatched expected plan cannot retire either
    /// durable preparation metadata file.
    /// </summary>
    [Fact]
    public async Task RetirePreparationCleanupPlanAndIntentWithoutJournalAsync_WhenPlanDoesNotMatch_PreservesBothFiles()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        VaultRestorePreparationCleanupPlan persistedPlan =
            CreatePreparationCleanupPlan(intent);

        await fixture.Store.CreatePreparationCleanupPlanAsync(
            intent,
            persistedPlan,
            TestContext.Current.CancellationToken);

        VaultRestorePreparationCleanupPlan mismatchedPlan =
            VaultRestorePreparationCleanupPlan.Create(
                intent,
                [],
                persistedPlan.CreatedAtUtc.AddSeconds(1));

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Store.RetirePreparationCleanupPlanAndIntentWithoutJournalAsync(
                intent,
                mismatchedPlan,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.JournalDirectory,
                    VaultRestorePreparationCleanupPlan.FileName)));

        Assert.Equal(
            intent,
            await fixture.Store.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that the no-journal cleanup-plan path refuses to operate
    /// when an authoritative restore journal exists.
    /// </summary>
    [Fact]
    public async Task ReadPreparationCleanupPlanAsync_WhenJournalExists_ThrowsInvalidOperationException()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.Store.CreateAsync(
            CreateJournal(),
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Store.ReadPreparationCleanupPlanAsync(
                intent,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.True(File.Exists(fixture.JournalPath));
    }

    /// <summary>
    /// Verifies that an unexpected journal publication temporary file
    /// blocks even an idempotent cleanup-plan publication.
    /// </summary>
    [Fact]
    public async Task CreatePreparationCleanupPlanAsync_WhenMatchingPlanHasUnexpectedTemporarySibling_RejectsWithoutChangingPlan()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.Store.CreatePreparationIntentAsync(
            intent,
            TestContext.Current.CancellationToken);

        VaultRestorePreparationCleanupPlan plan =
            CreatePreparationCleanupPlan(intent);

        await fixture.Store.CreatePreparationCleanupPlanAsync(
            intent,
            plan,
            TestContext.Current.CancellationToken);

        string cleanupPlanPath =
            Path.Combine(
                fixture.JournalDirectory,
                VaultRestorePreparationCleanupPlan.FileName);

        // Capture the exact persisted representation before introducing
        // the unexpected sibling. This is the authoritative unchanged-state
        // assertion and does not use the guarded journal-store reader.
        byte[] originalCleanupPlanBytes =
            await File.ReadAllBytesAsync(
                cleanupPlanPath,
                TestContext.Current.CancellationToken);

        string temporaryPath =
            Path.Combine(
                fixture.JournalDirectory,
                ".restore-journal-interrupted.tmp");

        await File.WriteAllTextAsync(
            temporaryPath,
            "unexpected",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Store.CreatePreparationCleanupPlanAsync(
                intent,
                plan,
                TestContext.Current.CancellationToken));

        // Read the file directly. The public-to-this-fixture reader must
        // reject this directory state because the unexpected sibling remains.
        byte[] cleanupPlanBytesAfterRejectedCreate =
            await File.ReadAllBytesAsync(
                cleanupPlanPath,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            originalCleanupPlanBytes,
            cleanupPlanBytesAfterRejectedCreate);

        Assert.True(
            File.Exists(cleanupPlanPath));

        Assert.True(
            File.Exists(temporaryPath));

        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.JournalDirectory,
                    PreparationIntentFileName)));
    }

    private static VaultRestorePreparationCleanupPlan CreatePreparationCleanupPlan(
        VaultRestorePreparationIntent intent)
    {
        return VaultRestorePreparationCleanupPlan.Create(
            intent,
            [],
            DateTimeOffset.UtcNow);
    }

    private static VaultRestorePreparationIntent CreatePreparationIntent()
    {
        return VaultRestorePreparationIntent.Create(
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            Guid.NewGuid(),
            new string('B', 64),
            DateTimeOffset.UtcNow);
    }
    private static VaultRestoreJournal CreateJournal()
    {
        string vaultIdentity =
            Convert.ToHexString(
                SHA256.HashData(
                    "DeskVault restore journal test identity"u8));

        return VaultRestoreJournal.Create(
            operationId: Guid.NewGuid(),
            requestedBackupId: Guid.NewGuid(),
            candidateDirectoryId: Guid.NewGuid(),
            previousBackupId: Guid.NewGuid(),
            previousCandidateDirectoryId: Guid.NewGuid(),
            vaultIdentity: vaultIdentity,
            canonicalDatabaseSha256: new string('B', 64),
            requestedCandidateDatabaseSha256: new string('C', 64),
            previousCandidateDatabaseSha256: new string('D', 64),
            createdAtUtc: DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Verifies that a missing journal file inside an existing journal
    /// directory is treated as invalid recovery state rather than no journal.
    /// </summary>
    [Fact]
    public async Task ReadAsync_WhenJournalDirectoryContainsUnexpectedEntryAndJournalIsMissing_ThrowsInvalidDataException()
    {
        // Arrange
        using var fixture =
            new VaultRestoreJournalStoreTestFixture();

        Directory.CreateDirectory(
            fixture.JournalDirectory);

        string unexpectedPath =
            Path.Combine(
                fixture.JournalDirectory,
                "unexpected-state.bin");

        await File.WriteAllTextAsync(
            unexpectedPath,
            "unexpected journal-directory state",
            TestContext.Current.CancellationToken);

        // Act and Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Store.ReadAsync(
                    TestContext.Current.CancellationToken));
    }
    /// <summary>
    /// Owns the isolated vault directory, directory resolver and journal store
    /// used by one journal-store test.
    /// </summary>
    private sealed class VaultRestoreJournalStoreTestFixture : IDisposable
    {
        private readonly string _temporaryRoot;

        /// <summary>
        /// Initializes an isolated vault root and its journal store.
        /// </summary>
        public VaultRestoreJournalStoreTestFixture()
        {
            _temporaryRoot =
                Path.Combine(
                    Path.GetTempPath(),
                    nameof(VaultRestoreJournalStoreTests),
                    Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(
                _temporaryRoot);

            DataPaths =
                new DeskVaultDataPaths(
                    _temporaryRoot);

            var directoryResolver =
                new CanonicalVaultDirectoryResolver(
                    DataPaths);

            Store =
                new VaultRestoreJournalStore(
                    directoryResolver);
        }

        /// <summary>
        /// Gets the configured vault paths.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the journal store under test.
        /// </summary>
        public VaultRestoreJournalStore Store { get; }

        /// <summary>
        /// Gets the expected restore-journal directory beneath the vault.
        /// </summary>
        public string JournalDirectory =>
            Path.Combine(
                DataPaths.RootDirectory,
                "Security",
                "Coordination",
                "VaultRestore");

        /// <summary>
        /// Gets the durable restore journal path.
        /// </summary>
        public string JournalPath =>
            Path.Combine(
                JournalDirectory,
                JournalFileName);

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
