using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies durable, fail-closed and resumable cleanup of terminal restore operations.
/// </summary>
public sealed class VaultRestoreTerminalCleanupExecutorTests
{
    /// <summary>
    /// Verifies terminal-plan publication is durable before deletion and
    /// deletion checkpoints identify the original immutable plan entries.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenNewPlanIsPublished_ReportsPublicationAndVerifiedDeletions()
    {
        var checkpoint = new RecordingCheckpoint();
        using var fixture = new TestFixture(checkpoint);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        VaultRestoreJournal journal =
            await fixture.PersistTerminalJournalAsync(
                VaultRestoreJournalPhase.Committed,
                cancellationToken);

        VaultRestoreOperationPaths paths =
            await fixture.CreateOperationArtifactsAsync(
                journal,
                cancellationToken);

        VaultRestoreTerminalCleanupPlan? publishedPlan = null;

        checkpoint.OnReached = async (point, token) =>
        {
            if (point.Kind ==
                VaultRestoreCheckpointKind.TerminalCleanupPlanPublished)
            {
                publishedPlan =
                    await fixture.Store.ReadTerminalCleanupPlanAsync(
                        journal,
                        token);

                Assert.NotNull(publishedPlan);
                return;
            }

            if (point.Kind == VaultRestoreCheckpointKind.CleanupEntryDeleted)
            {
                VaultRestoreTerminalCleanupPlan plan =
                    publishedPlan
                    ?? throw new InvalidOperationException(
                        "A deletion checkpoint occurred before plan publication.");

                int originalIndex =
                    point.CleanupEntryIndex
                    ?? throw new InvalidOperationException(
                        "A cleanup deletion checkpoint has no original plan index.");

                Assert.InRange(
                    originalIndex,
                    0,
                    plan.Entries.Count - 1);

                VaultRestoreTerminalCleanupEntry entry =
                    plan.Entries[originalIndex];

                string rootPath = entry.Root switch
                {
                    VaultRestoreTerminalCleanupRoot.RestoreStagingRoot =>
                        paths.RestoreStagingRoot,

                    VaultRestoreTerminalCleanupRoot.RollbackBackupRoot =>
                        paths.RollbackBackupRoot,

                    _ => throw new InvalidOperationException(
                        "The terminal cleanup plan contains an unsupported root.")
                };

                string fullPath = Path.Combine(
                    rootPath,
                    entry.RelativePath.Replace(
                        '/',
                        Path.DirectorySeparatorChar));

                Assert.False(File.Exists(fullPath));
                Assert.False(Directory.Exists(fullPath));
            }
        };

        await fixture.Executor.ExecuteAsync(
            journal,
            cancellationToken);

        Assert.NotNull(publishedPlan);
        Assert.NotEmpty(checkpoint.Checkpoints);

        Assert.Equal(
            VaultRestoreCheckpointKind.TerminalCleanupPlanPublished,
            checkpoint.Checkpoints[0].Kind);

        VaultRestoreCheckpoint[] deletionCheckpoints =
            [.. checkpoint.Checkpoints.Skip(1)];

        Assert.NotEmpty(deletionCheckpoints);

        Assert.All(
            deletionCheckpoints,
            point => Assert.Equal(
                VaultRestoreCheckpointKind.CleanupEntryDeleted,
                point.Kind));

        Assert.All(
            deletionCheckpoints,
            point => Assert.NotNull(point.CleanupEntryIndex));

        int[] originalIndices =
            [.. deletionCheckpoints.Select(point => point.CleanupEntryIndex!.Value)];

        Assert.Equal(
            publishedPlan!.Entries.Count,
            originalIndices.Length);

        Assert.Equal(
            publishedPlan.Entries.Count,
            originalIndices.Distinct().Count());
    }
    /// <summary>
    /// Verifies that terminal cleanup removes operation-owned artifacts
    /// while preserving canonical vault data and the published backup.
    /// </summary>
    /// <param name="isCommitted">Indicates whether the Committed terminal phase is exercised.</param>
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_WhenJournalIsTerminal_RemovesOnlyOperationOwnedArtifacts(
        bool isCommitted)
    {
        // Arrange
        using var fixture = new TestFixture();
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        VaultRestoreJournalPhase terminalPhase =
            isCommitted
                ? VaultRestoreJournalPhase.Committed
                : VaultRestoreJournalPhase.RolledBack;

        VaultRestoreJournal journal =
            await fixture.PersistTerminalJournalAsync(
                terminalPhase,
                cancellationToken);

        VaultRestoreOperationPaths paths =
            await fixture.CreateOperationArtifactsAsync(
                journal,
                cancellationToken);

        // Act
        await fixture.Executor.ExecuteAsync(
            journal,
            cancellationToken);

        // Assert
        await fixture.AssertCleanupCompletedAsync(
            paths,
            cancellationToken);
    }

    /// <summary>
    /// Verifies that cleanup resumes from the immutable persisted plan
    /// when earlier deletions were completed before a process interruption.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenPersistedPlanHasAlreadyMissingEntries_ResumesAndCompletesCleanup()
    {
        // Arrange
        using var fixture = new TestFixture();
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        VaultRestoreJournal journal =
            await fixture.PersistTerminalJournalAsync(
                VaultRestoreJournalPhase.Committed,
                cancellationToken);

        VaultRestoreOperationPaths paths =
            await fixture.CreateOperationArtifactsAsync(
                journal,
                cancellationToken);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal, paths);

        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            cancellationToken);

        // Model a process stopping after its durable plan was published and
        // some authorized entries had already been removed.
        Directory.Delete(
            paths.RequestedCandidateDirectory,
            recursive: false);


        File.Delete(paths.DocumentKeyTemporaryFilePath);

        // Act
        await fixture.Executor.ExecuteAsync(
            journal,
            cancellationToken);

        // Assert
        await fixture.AssertCleanupCompletedAsync(
            paths,
            cancellationToken);
    }

    /// <summary>
    /// Verifies that an unreserved operation-workspace entry prevents
    /// cleanup-plan publication and leaves all existing artifacts untouched.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenOperationWorkspaceContainsUnreservedEntry_FailsBeforePublishingPlanOrDeletingEntries()
    {
        // Arrange
        using var fixture = new TestFixture();
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        VaultRestoreJournal journal =
            await fixture.PersistTerminalJournalAsync(
                VaultRestoreJournalPhase.Committed,
                cancellationToken);

        VaultRestoreOperationPaths paths =
            await fixture.CreateOperationArtifactsAsync(
                journal,
                cancellationToken);

        string unexpectedPath =
            Path.Combine(
                paths.OperationDirectory,
                "unreserved-operation-data.bin");

        await File.WriteAllTextAsync(
            unexpectedPath,
            "must remain untouched",
            cancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Executor.ExecuteAsync(
                    journal,
                    cancellationToken));

        // Assert
        await fixture.AssertArtifactsRemainAsync(
            journal,
            paths,
            cancellationToken);

        Assert.Null(
            await fixture.Store.ReadTerminalCleanupPlanAsync(
                journal,
                cancellationToken));

        Assert.True(File.Exists(unexpectedPath));
    }

    /// <summary>
    /// Verifies that a document without a validated candidate manifest
    /// cannot be adopted into the terminal cleanup authorization.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenIncomingWorkspaceContainsDocumentWithoutCandidateManifest_FailsBeforePublishingPlanOrDeletingEntries()
    {
        // Arrange
        using var fixture = new TestFixture();
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        VaultRestoreJournal journal =
            await fixture.PersistTerminalJournalAsync(
                VaultRestoreJournalPhase.Committed,
                cancellationToken);

        VaultRestoreOperationPaths paths =
            await fixture.CreateOperationArtifactsAsync(
                journal,
                cancellationToken);

        string undeclaredDocumentPath =
            Path.Combine(
                paths.IncomingDocumentsDirectory,
                $"{Guid.NewGuid():D}.dvault");

        await File.WriteAllTextAsync(
            undeclaredDocumentPath,
            "unmanifested document",
            cancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Executor.ExecuteAsync(
                    journal,
                    cancellationToken));

        // Assert
        await fixture.AssertArtifactsRemainAsync(
            journal,
            paths,
            cancellationToken);

        Assert.Null(
            await fixture.Store.ReadTerminalCleanupPlanAsync(
                journal,
                cancellationToken));

        Assert.True(File.Exists(undeclaredDocumentPath));
    }

    /// <summary>
    /// Verifies that nested entries in a document workspace are rejected
    /// rather than adopted into the terminal cleanup authorization.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenDocumentWorkspaceContainsNestedEntry_FailsBeforePublishingPlanOrDeletingEntries()
    {
        // Arrange
        using var fixture = new TestFixture();
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        VaultRestoreJournal journal =
            await fixture.PersistTerminalJournalAsync(
                VaultRestoreJournalPhase.Committed,
                cancellationToken);

        VaultRestoreOperationPaths paths =
            await fixture.CreateOperationArtifactsAsync(
                journal,
                cancellationToken);

        string unexpectedDirectory =
            Path.Combine(
                paths.IncomingDocumentsDirectory,
                "archive");

        Directory.CreateDirectory(unexpectedDirectory);

        string unexpectedPath =
            Path.Combine(
                unexpectedDirectory,
                "unexpected.dvault");

        await File.WriteAllTextAsync(
            unexpectedPath,
            "must not be adopted for cleanup",
            cancellationToken);

        // Act and Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Executor.ExecuteAsync(
                journal,
                cancellationToken));

        // Assert
        await fixture.AssertArtifactsRemainAsync(
            journal,
            paths,
            cancellationToken);

        Assert.Null(
            await fixture.Store.ReadTerminalCleanupPlanAsync(
                journal,
                cancellationToken));

        Assert.True(Directory.Exists(unexpectedDirectory));
        Assert.True(File.Exists(unexpectedPath));
    }

    /// <summary>
    /// Verifies that filesystem entries added after plan publication are
    /// rejected without deleting authorized or unrecognized entries.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenFilesystemChangesAfterPlanPublication_PreservesPlanJournalAndAllEntries()
    {
        // Arrange
        using var fixture = new TestFixture();
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        VaultRestoreJournal journal =
            await fixture.PersistTerminalJournalAsync(
                VaultRestoreJournalPhase.Committed,
                cancellationToken);

        VaultRestoreOperationPaths paths =
            await fixture.CreateOperationArtifactsAsync(
                journal,
                cancellationToken);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal, paths);

        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            cancellationToken);

        string unexpectedPath =
            Path.Combine(
                paths.OperationDirectory,
                "added-after-plan.bin");

        await File.WriteAllTextAsync(
            unexpectedPath,
            "not authorized by the persisted plan",
            cancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Executor.ExecuteAsync(
                    journal,
                    cancellationToken));

        // Assert
        await fixture.AssertArtifactsRemainAsync(
            journal,
            paths,
            cancellationToken);

        VaultRestoreTerminalCleanupPlan? persistedPlan =
            await fixture.Store.ReadTerminalCleanupPlanAsync(
                journal,
                cancellationToken);

        Assert.NotNull(persistedPlan);
        Assert.Equal(plan.Entries, persistedPlan.Entries);
        Assert.True(File.Exists(unexpectedPath));
    }

    /// <summary>
    /// Verifies that replacing a planned file with same-length different content
    /// is rejected before cleanup deletes any authorized artifacts.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenPlannedFileContentChangesAfterPlanPublication_PreservesPlanJournalAndAllEntries()
    {
        // Arrange
        using var fixture = new TestFixture();
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        VaultRestoreJournal journal =
            await fixture.PersistTerminalJournalAsync(
                VaultRestoreJournalPhase.Committed,
                cancellationToken);

        VaultRestoreOperationPaths paths =
            await fixture.CreateOperationArtifactsAsync(
                journal,
                cancellationToken);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal, paths);

        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            cancellationToken);

        const string replacementContent = "TEMPORARY-DATABASE";

        long originalLength =
            new FileInfo(paths.DatabaseTemporaryFilePath).Length;

        await File.WriteAllTextAsync(
            paths.DatabaseTemporaryFilePath,
            replacementContent,
            cancellationToken);

        Assert.Equal(
            originalLength,
            new FileInfo(paths.DatabaseTemporaryFilePath).Length);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Executor.ExecuteAsync(
                    journal,
                    cancellationToken));

        // Assert
        await fixture.AssertArtifactsRemainAsync(
            journal,
            paths,
            cancellationToken);

        Assert.Equal(
            replacementContent,
            await File.ReadAllTextAsync(
                paths.DatabaseTemporaryFilePath,
                cancellationToken));

        VaultRestoreTerminalCleanupPlan? persistedPlan =
            await fixture.Store.ReadTerminalCleanupPlanAsync(
                journal,
                cancellationToken);

        Assert.NotNull(persistedPlan);
        Assert.Equal(plan.Entries, persistedPlan.Entries);
    }

    /// <summary>
    /// Verifies that replacing a planned regular file with a directory is rejected
    /// without deleting the remaining operation-owned artifacts.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenPlannedFileIsReplacedByDirectoryAfterPlanPublication_PreservesPlanJournalAndEntries()
    {
        // Arrange
        using var fixture = new TestFixture();
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        VaultRestoreJournal journal =
            await fixture.PersistTerminalJournalAsync(
                VaultRestoreJournalPhase.Committed,
                cancellationToken);

        VaultRestoreOperationPaths paths =
            await fixture.CreateOperationArtifactsAsync(
                journal,
                cancellationToken);

        VaultRestoreTerminalCleanupPlan plan =
            CreatePlan(journal, paths);

        await fixture.Store.CreateTerminalCleanupPlanAsync(
            journal,
            plan,
            cancellationToken);

        File.Delete(paths.DatabaseTemporaryFilePath);
        Directory.CreateDirectory(paths.DatabaseTemporaryFilePath);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            async () =>
                await fixture.Executor.ExecuteAsync(
                    journal,
                    cancellationToken));

        // Assert
        Assert.Equal(
            journal,
            await fixture.Store.ReadAsync(cancellationToken));

        Assert.True(Directory.Exists(paths.RequestedCandidateDirectory));
        Assert.True(Directory.Exists(paths.PreviousCandidateDirectory));
        Assert.True(Directory.Exists(paths.OperationDirectory));
        Assert.True(Directory.Exists(paths.RollbackBackupDestinationDirectory));

        Assert.True(Directory.Exists(paths.IncomingDocumentsDirectory));
        Assert.True(Directory.Exists(paths.PreviousDocumentsDirectory));
        Assert.True(Directory.Exists(paths.UncommittedDocumentsDirectory));

        Assert.True(Directory.Exists(paths.DatabaseTemporaryFilePath));
        Assert.False(File.Exists(paths.DatabaseTemporaryFilePath));
        Assert.Empty(
            Directory.EnumerateFileSystemEntries(
                paths.DatabaseTemporaryFilePath));

        Assert.True(File.Exists(paths.DocumentKeyTemporaryFilePath));
        Assert.True(File.Exists(paths.DatabaseKeyTemporaryFilePath));

        VaultRestoreTerminalCleanupPlan? persistedPlan =
            await fixture.Store.ReadTerminalCleanupPlanAsync(
                journal,
                cancellationToken);

        Assert.NotNull(persistedPlan);
        Assert.Equal(plan.Entries, persistedPlan.Entries);
    }
    /// <summary>
    /// Creates the exact operation-owned inventory used by the executor tests.
    /// </summary>
    /// <param name="journal">The terminal journal authorizing the cleanup operation.</param>
    /// <param name="paths">The resolved paths containing the fixture artifacts.</param>
    /// <returns>A validated cleanup plan covering candidate, workspace and rollback entries.</returns>
    private static VaultRestoreTerminalCleanupPlan CreatePlan(
        VaultRestoreJournal journal,
        VaultRestoreOperationPaths paths)
    {
        string operationId =
            journal.OperationId.ToString("N");

        VaultRestoreTerminalCleanupEntry[] entries =
        [
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                journal.CandidateDirectoryId.ToString("N"),
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                journal.PreviousCandidateDirectoryId.ToString("N"),
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                operationId,
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{operationId}/Documents.incoming",
                true),
            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{operationId}/Documents.previous",
                true),

            new(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{operationId}/Documents.uncommitted",
                true),
            CreateFileEntryWithFingerprint(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{operationId}/Database.restore.tmp",
                paths.DatabaseTemporaryFilePath),
            CreateFileEntryWithFingerprint(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{operationId}/master-key.restore.tmp",
                paths.DocumentKeyTemporaryFilePath),
            CreateFileEntryWithFingerprint(
                VaultRestoreTerminalCleanupRoot.RestoreStagingRoot,
                $"{operationId}/database-key.restore.tmp",
                paths.DatabaseKeyTemporaryFilePath),
            new(
                VaultRestoreTerminalCleanupRoot.RollbackBackupRoot,
                operationId,
                true)
        ];

        return VaultRestoreTerminalCleanupPlan.Create(
            journal,
            entries,
            DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Creates a regular-file cleanup entry using the actual file size and SHA-256 digest.
    /// </summary>
    /// <param name="root">The authorized cleanup root.</param>
    /// <param name="relativePath">The path relative to the authorized root.</param>
    /// <param name="fullPath">The existing fixture file to fingerprint.</param>
    /// <returns>A regular-file cleanup entry with its captured fingerprint.</returns>
    private static VaultRestoreTerminalCleanupEntry CreateFileEntryWithFingerprint(
        VaultRestoreTerminalCleanupRoot root,
        string relativePath,
        string fullPath)
    {
        using var stream =
            new FileStream(
                fullPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.SequentialScan);

        long sizeBytes = stream.Length;

        byte[] digest =
            System.Security.Cryptography.SHA256.HashData(stream);

        if (stream.Length != sizeBytes)
        {
            throw new InvalidDataException(
                "A terminal cleanup test fixture file changed length while its fingerprint was being captured.");
        }

        return new VaultRestoreTerminalCleanupEntry(
            root,
            relativePath,
            false,
            sizeBytes,
            Convert.ToHexString(digest));
    }

    /// <summary>
    /// Creates and owns an isolated vault filesystem and its durable restore metadata
    /// for one terminal cleanup executor test.
    /// </summary>
    private sealed class RecordingCheckpoint : IVaultRestoreCheckpoint
    {
        public List<VaultRestoreCheckpoint> Checkpoints { get; } = [];

        public Func<
            VaultRestoreCheckpoint,
            CancellationToken,
            ValueTask>? OnReached { get; set; }

        public async ValueTask ReachAsync(
            VaultRestoreCheckpoint checkpoint,
            CancellationToken cancellationToken = default)
        {
            Checkpoints.Add(checkpoint);

            if (OnReached is not null)
            {
                await OnReached(
                    checkpoint,
                    cancellationToken).ConfigureAwait(false);
            }
        }
    }
    private sealed class TestFixture : IDisposable
    {
        /// <summary>Identifies the canonical database content that cleanup must preserve.</summary>
        private const string CanonicalDatabaseContent =
            "canonical-database-content";

        /// <summary>Identifies the canonical document content that cleanup must preserve.</summary>
        private const string CanonicalDocumentContent =
            "canonical-document-content";

        /// <summary>Identifies the canonical document-key content that cleanup must preserve.</summary>
        private const string CanonicalMasterKeyContent =
            "canonical-master-key-content";

        /// <summary>Identifies the canonical database-key content that cleanup must preserve.</summary>
        private const string CanonicalDatabaseKeyContent =
            "canonical-database-key-content";

        /// <summary>Identifies the published external backup content that cleanup must preserve.</summary>
        private const string PublishedBackupContent =
            "published-backup-content";

        /// <summary>
        /// Stores the isolated filesystem root removed when the fixture is disposed.
        /// </summary>
        private readonly string _temporaryRoot;
        /// <summary>
        /// Resolves operation-owned paths beneath the isolated canonical vault.
        /// </summary>
        private readonly VaultRestoreOperationPathResolver _pathResolver;

        /// <summary>Initializes the isolated vault, path resolver, journal store and executor.</summary>
        public TestFixture(IVaultRestoreCheckpoint? checkpoint = null)
        {
            _temporaryRoot = Path.Combine(
                Path.GetTempPath(),
                nameof(VaultRestoreTerminalCleanupExecutorTests),
                Guid.NewGuid().ToString("N"));

            VaultRoot = Path.Combine(_temporaryRoot, "Vault");
            Directory.CreateDirectory(VaultRoot);

            DataPaths = new DeskVaultDataPaths(VaultRoot);

            var directoryResolver =
                new CanonicalVaultDirectoryResolver(DataPaths);

            Store = new VaultRestoreJournalStore(directoryResolver);
            _pathResolver =
                new VaultRestoreOperationPathResolver(directoryResolver);

            Executor = new VaultRestoreTerminalCleanupExecutor(
                Store,
                _pathResolver,
                NullLogger<VaultRestoreTerminalCleanupExecutor>.Instance,
                checkpoint ?? new NoOpVaultRestoreCheckpoint());

            PublishedBackupPath = Path.Combine(
                _temporaryRoot,
                "PublishedBackups",
                "published-backup.dvault");
        }

        /// <summary>Gets the isolated canonical vault root.</summary>
        public string VaultRoot { get; }

        /// <summary>Gets the configured data paths for the isolated test vault.</summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>Gets the durable restore journal store used by the fixture.</summary>
        public VaultRestoreJournalStore Store { get; }

        /// <summary>Gets the terminal cleanup executor under test.</summary>
        public VaultRestoreTerminalCleanupExecutor Executor { get; }

        /// <summary>Gets the published backup path outside the canonical vault and cleanup roots.</summary>
        public string PublishedBackupPath { get; }

        /// <summary>
        /// Persists a valid restore journal through its supported state transitions
        /// until the requested terminal phase is durable.
        /// </summary>
        /// <param name="terminalPhase">The required terminal journal phase.</param>
        /// <param name="cancellationToken">Cancels journal creation and transitions.</param>
        /// <returns>The durably persisted Committed or RolledBack journal.</returns>
        public async Task<VaultRestoreJournal> PersistTerminalJournalAsync(
            VaultRestoreJournalPhase terminalPhase,
            CancellationToken cancellationToken)
        {
            VaultRestoreJournal initialJournal =
                VaultRestoreJournal.Create(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    new string('A', 64),
                    new string('B', 64),
                    new string('C', 64),
                    new string('D', 64),
                    DateTimeOffset.UtcNow);

            await Store.CreateAsync(
                initialJournal,
                cancellationToken);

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
                        "Only Committed and RolledBack are supported terminal phases.")
                };

            VaultRestoreJournal currentJournal = initialJournal;

            foreach (VaultRestoreJournalPhase phase in phases)
            {
                VaultRestoreJournal nextJournal =
                    currentJournal.TransitionTo(
                        phase,
                        DateTimeOffset.UtcNow);

                currentJournal =
                    await Store.PersistTransitionAsync(
                        currentJournal,
                        nextJournal,
                        cancellationToken);
            }

            return currentJournal;
        }

        /// <summary>
        /// Creates representative candidate, operation-workspace, rollback,
        /// canonical-vault and published-backup filesystem entries.
        /// </summary>
        /// <param name="journal">The journal whose reserved identities determine the operation paths.</param>
        /// <param name="cancellationToken">Cancels the asynchronous test-file writes.</param>
        /// <returns>The resolved paths populated by the fixture.</returns>
        public async Task<VaultRestoreOperationPaths> CreateOperationArtifactsAsync(
            VaultRestoreJournal journal,
            CancellationToken cancellationToken)
        {
            VaultRestoreOperationPaths paths =
                _pathResolver.Resolve(journal);

            Directory.CreateDirectory(paths.RestoreStagingRoot);
            Directory.CreateDirectory(paths.RequestedCandidateDirectory);
            Directory.CreateDirectory(paths.PreviousCandidateDirectory);

            Directory.CreateDirectory(paths.IncomingDocumentsDirectory);
            Directory.CreateDirectory(paths.PreviousDocumentsDirectory);
            Directory.CreateDirectory(paths.UncommittedDocumentsDirectory);


            await File.WriteAllTextAsync(
                paths.DatabaseTemporaryFilePath,
                "temporary-database",
                cancellationToken);

            await File.WriteAllTextAsync(
                paths.DocumentKeyTemporaryFilePath,
                "temporary-document-key",
                cancellationToken);

            await File.WriteAllTextAsync(
                paths.DatabaseKeyTemporaryFilePath,
                "temporary-database-key",
                cancellationToken);

            Directory.CreateDirectory(paths.RollbackBackupDestinationDirectory);

            Directory.CreateDirectory(paths.CanonicalDocumentsDirectory);
            Directory.CreateDirectory(paths.CanonicalSecurityDirectory);

            await File.WriteAllTextAsync(
                paths.CanonicalDatabasePath,
                CanonicalDatabaseContent,
                cancellationToken);

            await File.WriteAllTextAsync(
                Path.Combine(
                    paths.CanonicalDocumentsDirectory,
                    "canonical-document.dvault"),
                CanonicalDocumentContent,
                cancellationToken);

            await File.WriteAllTextAsync(
                paths.CanonicalDocumentKeyPath,
                CanonicalMasterKeyContent,
                cancellationToken);

            await File.WriteAllTextAsync(
                paths.CanonicalDatabaseKeyPath,
                CanonicalDatabaseKeyContent,
                cancellationToken);

            Directory.CreateDirectory(
                Path.GetDirectoryName(PublishedBackupPath)!);

            await File.WriteAllTextAsync(
                PublishedBackupPath,
                PublishedBackupContent,
                cancellationToken);

            return paths;
        }

        /// <summary>
        /// Verifies that operation-owned artifacts and terminal metadata have
        /// been retired while canonical vault data and the published backup remain intact.
        /// </summary>
        /// <param name="paths">The resolved paths belonging to the terminal operation.</param>
        /// <param name="cancellationToken">Cancels the asynchronous preservation checks.</param>
        /// <returns>A task representing the cleanup and preservation assertions.</returns>
        public async Task AssertCleanupCompletedAsync(
            VaultRestoreOperationPaths paths,
            CancellationToken cancellationToken)
        {
            Assert.False(Directory.Exists(paths.RequestedCandidateDirectory));
            Assert.False(Directory.Exists(paths.PreviousCandidateDirectory));
            Assert.False(Directory.Exists(paths.OperationDirectory));
            Assert.False(Directory.Exists(paths.RollbackBackupDestinationDirectory));

            Assert.True(Directory.Exists(paths.RestoreStagingRoot));
            Assert.Empty(
                Directory.EnumerateFileSystemEntries(paths.RestoreStagingRoot));

            Assert.True(Directory.Exists(paths.RollbackBackupRoot));
            Assert.Empty(
                Directory.EnumerateFileSystemEntries(paths.RollbackBackupRoot));

            Assert.Equal(
                CanonicalDatabaseContent,
                await File.ReadAllTextAsync(
                    paths.CanonicalDatabasePath,
                    cancellationToken));

            Assert.Equal(
                CanonicalDocumentContent,
                await File.ReadAllTextAsync(
                    Path.Combine(
                        paths.CanonicalDocumentsDirectory,
                        "canonical-document.dvault"),
                    cancellationToken));

            Assert.Equal(
                CanonicalMasterKeyContent,
                await File.ReadAllTextAsync(
                    paths.CanonicalDocumentKeyPath,
                    cancellationToken));

            Assert.Equal(
                CanonicalDatabaseKeyContent,
                await File.ReadAllTextAsync(
                    paths.CanonicalDatabaseKeyPath,
                    cancellationToken));

            Assert.True(Directory.Exists(paths.CanonicalSecurityDirectory));

            Assert.Equal(
                PublishedBackupContent,
                await File.ReadAllTextAsync(
                    PublishedBackupPath,
                    cancellationToken));

            Assert.Null(
                await Store.ReadAsync(cancellationToken));

            string journalDirectory = Path.Combine(
                paths.CanonicalSecurityDirectory,
                "Coordination",
                "VaultRestore");

            Assert.False(Directory.Exists(journalDirectory));
        }

        /// <summary>
        /// Verifies that a rejected cleanup attempt preserves its journal
        /// and the operation-owned artifacts that were present before execution.
        /// </summary>
        /// <param name="journal">The expected authoritative terminal journal.</param>
        /// <param name="paths">The resolved paths belonging to the terminal operation.</param>
        /// <param name="cancellationToken">Cancels the asynchronous preservation checks.</param>
        /// <returns>A task representing the artifact-preservation assertions.</returns>
        public async Task AssertArtifactsRemainAsync(
            VaultRestoreJournal journal,
            VaultRestoreOperationPaths paths,
            CancellationToken cancellationToken)
        {
            Assert.Equal(
                journal,
                await Store.ReadAsync(cancellationToken));

            Assert.True(Directory.Exists(paths.RequestedCandidateDirectory));
            Assert.True(Directory.Exists(paths.PreviousCandidateDirectory));
            Assert.True(Directory.Exists(paths.OperationDirectory));
            Assert.True(Directory.Exists(paths.RollbackBackupDestinationDirectory));

            Assert.True(File.Exists(paths.DatabaseTemporaryFilePath));
            Assert.True(File.Exists(paths.DocumentKeyTemporaryFilePath));
            Assert.True(File.Exists(paths.DatabaseKeyTemporaryFilePath));


        }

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
