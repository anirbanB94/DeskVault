using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using System.Text.Json;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies durable, exact-entry cleanup execution for interrupted restore preparation.
/// </summary>
public sealed class VaultRestorePreparationCleanupExecutorTests
{
    /// <summary>
    /// Verifies that a newly published cleanup plan is observable before deletion
    /// and that deletion checkpoints retain original immutable plan indices.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenNewPlanIsPublished_ReportsPublicationAndVerifiedDeletions()
    {
        var checkpoint = new RecordingCheckpoint();
        using var fixture = new TestFixture(checkpoint);

        await fixture.PersistIntentAsync();

        Directory.CreateDirectory(fixture.Paths.RestoreStagingRoot);
        Directory.CreateDirectory(fixture.Paths.RequestedCandidateDirectory);
        Directory.CreateDirectory(fixture.Paths.PreviousCandidateDirectory);
        Directory.CreateDirectory(fixture.Paths.RollbackBackupDestinationDirectory);

        VaultRestorePreparationCleanupPlan? publishedPlan = null;

        checkpoint.OnReached = async (point, token) =>
        {
            if (point.Kind ==
                VaultRestoreCheckpointKind.PreparationCleanupPlanPublished)
            {
                publishedPlan =
                    await fixture.JournalStore.ReadPreparationCleanupPlanAsync(
                        fixture.Intent,
                        token);

                Assert.NotNull(publishedPlan);
                return;
            }

            if (point.Kind == VaultRestoreCheckpointKind.CleanupEntryDeleted)
            {
                VaultRestorePreparationCleanupPlan plan =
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

                VaultRestorePreparationCleanupEntry entry =
                    plan.Entries[originalIndex];

                string rootPath = entry.Root switch
                {
                    VaultRestorePreparationCleanupRoot.RestoreStagingRoot =>
                        fixture.Paths.RestoreStagingRoot,

                    VaultRestorePreparationCleanupRoot.RollbackBackupRoot =>
                        fixture.Paths.RollbackBackupRoot,

                    _ => throw new InvalidOperationException(
                        "The cleanup plan contains an unsupported root.")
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
            fixture.Intent,
            TestContext.Current.CancellationToken);

        Assert.NotNull(publishedPlan);
        Assert.NotEmpty(checkpoint.Checkpoints);

        Assert.Equal(
            VaultRestoreCheckpointKind.PreparationCleanupPlanPublished,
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
    /// Verifies that empty reserved candidate and rollback directories are removed
    /// and the matching cleanup plan and preparation intent are retired.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenReservedDirectoriesAreEmpty_RemovesThemAndRetiresIntent()
    {
        // Arrange
        using var fixture = new TestFixture();
        await fixture.PersistIntentAsync();

        Directory.CreateDirectory(fixture.Paths.RestoreStagingRoot);
        Directory.CreateDirectory(fixture.Paths.RequestedCandidateDirectory);
        Directory.CreateDirectory(fixture.Paths.PreviousCandidateDirectory);
        Directory.CreateDirectory(fixture.Paths.RollbackBackupDestinationDirectory);

        // Act
        await fixture.Executor.ExecuteAsync(
            fixture.Intent,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.False(Directory.Exists(fixture.Paths.RequestedCandidateDirectory));
        Assert.False(Directory.Exists(fixture.Paths.PreviousCandidateDirectory));
        Assert.False(Directory.Exists(fixture.Paths.RollbackBackupDestinationDirectory));

        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Paths.RestoreStagingRoot));
        Assert.Empty(Directory.EnumerateFileSystemEntries(fixture.Paths.RollbackBackupRoot));

        Assert.Null(
            await fixture.JournalStore.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken));

        Assert.Null(
            await fixture.JournalStore.ReadPreparationCleanupPlanAsync(
                fixture.Intent,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that the cleanup plan remains durable when deletion is blocked
    /// and that a subsequent execution resumes from that persisted plan.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenFileDeletionIsBlocked_PreservesPlanAndResumesAfterLockIsReleased()
    {
        // Arrange
        using var fixture = new TestFixture();
        await fixture.PersistIntentAsync();

        string databasePath =
            await fixture.CreateRollbackStagingWithDatabaseFileAsync();

        using (var lockedFile = new FileStream(
                   databasePath,
                   FileMode.Open,
                   FileAccess.Read,
                   FileShare.None))
        {
            // Act
            await Assert.ThrowsAsync<IOException>(
                () => fixture.Executor.ExecuteAsync(
                    fixture.Intent,
                    TestContext.Current.CancellationToken));

            // Assert: the durable plan must exist before deletion is attempted.
            VaultRestorePreparationCleanupPlan? persistedPlan =
                await fixture.JournalStore.ReadPreparationCleanupPlanAsync(
                    fixture.Intent,
                    TestContext.Current.CancellationToken);

            Assert.NotNull(persistedPlan);
            persistedPlan.Validate(fixture.Intent);

            Assert.Contains(
                persistedPlan.Entries,
                entry => entry.RelativePath.EndsWith(
                    "/Database/DeskVault.db",
                    StringComparison.Ordinal));

            Assert.True(File.Exists(databasePath));

            Assert.NotNull(
                await fixture.JournalStore.ReadPreparationIntentAsync(
                    TestContext.Current.CancellationToken));
        }

        // Act: retry with the same durable plan after the file is available.
        await fixture.Executor.ExecuteAsync(
            fixture.Intent,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.False(Directory.Exists(fixture.Paths.RollbackBackupDestinationDirectory));

        Assert.Null(
            await fixture.JournalStore.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken));

        Assert.Null(
            await fixture.JournalStore.ReadPreparationCleanupPlanAsync(
                fixture.Intent,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that an unplanned file added after plan publication blocks
    /// cleanup before any listed entry is deleted.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenUnexpectedEntryAppearsAfterPlanPublication_FailsBeforeDeletingListedEntries()
    {
        // Arrange
        using var fixture = new TestFixture();
        await fixture.PersistIntentAsync();

        string databasePath =
            await fixture.CreateRollbackStagingWithDatabaseFileAsync();

        await fixture.CreateAndPersistCleanupPlanAsync();

        string unexpectedPath = Path.Combine(
            Path.GetDirectoryName(databasePath)!,
            "unexpected.bin");

        await File.WriteAllTextAsync(
            unexpectedPath,
            "not included in the persisted cleanup plan",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Executor.ExecuteAsync(
                fixture.Intent,
                TestContext.Current.CancellationToken));

        // Assert: preflight must reject the entire tree before deletion begins.
        Assert.True(File.Exists(databasePath));
        Assert.True(File.Exists(unexpectedPath));

        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.Paths.RollbackBackupDestinationDirectory,
                    $".DeskVault-Backup-{fixture.Intent.PreviousBackupId:N}.staging",
                    VaultBackupStagingOwnershipRecord.OwnershipFileName)));

        Assert.NotNull(
            await fixture.JournalStore.ReadPreparationCleanupPlanAsync(
                fixture.Intent,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a missing entry from an already persisted plan is treated
    /// as an earlier completed deletion and the remaining cleanup can resume.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenAPlannedFileWasAlreadyRemoved_ResumesRemainingEntries()
    {
        // Arrange
        using var fixture = new TestFixture();
        await fixture.PersistIntentAsync();

        string databasePath =
            await fixture.CreateRollbackStagingWithDatabaseFileAsync();

        await fixture.CreateAndPersistCleanupPlanAsync();

        // Simulate process termination after this planned file was deleted.
        File.Delete(databasePath);

        // Act
        await fixture.Executor.ExecuteAsync(
            fixture.Intent,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.False(Directory.Exists(fixture.Paths.RollbackBackupDestinationDirectory));

        Assert.Null(
            await fixture.JournalStore.ReadPreparationIntentAsync(
                TestContext.Current.CancellationToken));

        Assert.Null(
            await fixture.JournalStore.ReadPreparationCleanupPlanAsync(
                fixture.Intent,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Owns an isolated canonical vault, durable preparation intent,
    /// path resolver, journal store and cleanup executor for one test.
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
        private static readonly JsonSerializerOptions OwnershipRecordSerializerOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        private readonly string _temporaryRoot;

        /// <summary>
        /// Creates the isolated canonical vault and its restore infrastructure.
        /// </summary>
        public TestFixture(IVaultRestoreCheckpoint? checkpoint = null)
        {
            _temporaryRoot = Path.Combine(
                Path.GetTempPath(),
                nameof(VaultRestorePreparationCleanupExecutorTests),
                Guid.NewGuid().ToString("N"));

            string vaultRoot = Path.Combine(
                _temporaryRoot,
                "Vault");

            Directory.CreateDirectory(vaultRoot);

            DataPaths = new DeskVaultDataPaths(vaultRoot);

            Directory.CreateDirectory(DataPaths.DocumentsDirectory);
            Directory.CreateDirectory(DataPaths.SecurityDirectory);

            DirectoryResolver =
                new CanonicalVaultDirectoryResolver(DataPaths);

            PathResolver =
                new VaultRestoreOperationPathResolver(DirectoryResolver);

            JournalStore =
                new VaultRestoreJournalStore(DirectoryResolver);

            Guid operationId = Guid.NewGuid();
            Guid requestedCandidateId = Guid.NewGuid();
            Guid previousCandidateId = Guid.NewGuid();
            Guid previousBackupId = Guid.NewGuid();

            Intent = VaultRestorePreparationIntent.Create(
                operationId,
                requestedCandidateId,
                previousCandidateId,
                previousBackupId,
                new string('A', 64),
                DateTimeOffset.UtcNow);

            Paths = PathResolver.Resolve(Intent);

            Executor =
                new VaultRestorePreparationCleanupExecutor(
                    JournalStore,
                    PathResolver,
                    checkpoint ?? new NoOpVaultRestoreCheckpoint());
        }

        /// <summary>Gets the configured canonical vault paths.</summary>
        private DeskVaultDataPaths DataPaths { get; }

        /// <summary>Gets the canonical directory resolver shared by restore components.</summary>
        private CanonicalVaultDirectoryResolver DirectoryResolver { get; }

        /// <summary>Gets the operation path resolver.</summary>
        private VaultRestoreOperationPathResolver PathResolver { get; }

        /// <summary>Gets the durable restore journal and preparation metadata store.</summary>
        public VaultRestoreJournalStore JournalStore { get; }

        /// <summary>Gets the preparation intent used by this test.</summary>
        public VaultRestorePreparationIntent Intent { get; }

        /// <summary>Gets the operation paths reconstructed from the test intent.</summary>
        public VaultRestoreOperationPaths Paths { get; }

        /// <summary>Gets the cleanup executor under test.</summary>
        public VaultRestorePreparationCleanupExecutor Executor { get; }

        /// <summary>Publishes the durable preparation intent before test artifacts are created.</summary>
        /// <returns>A task representing durable intent publication.</returns>
        public Task PersistIntentAsync()
        {
            return JournalStore.CreatePreparationIntentAsync(
                Intent,
                TestContext.Current.CancellationToken);
        }

        /// <summary>
        /// Creates a partial, ownership-marked rollback backup with one database snapshot file.
        /// </summary>
        /// <returns>The absolute path to the database snapshot file.</returns>
        public async Task<string> CreateRollbackStagingWithDatabaseFileAsync()
        {
            Directory.CreateDirectory(
                Paths.RollbackBackupDestinationDirectory);

            string stagingDirectory = Path.Combine(
                Paths.RollbackBackupDestinationDirectory,
                $".DeskVault-Backup-{Intent.PreviousBackupId:N}.staging");

            Directory.CreateDirectory(stagingDirectory);

            string databaseRelativePath =
                VaultBackupComponentPaths.DatabaseSnapshot;

            string databasePath = Path.Combine(
                stagingDirectory,
                databaseRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar));

            string? databaseDirectory =
                Path.GetDirectoryName(databasePath);

            if (string.IsNullOrWhiteSpace(databaseDirectory))
            {
                throw new InvalidOperationException(
                    "The rollback database snapshot path has no parent directory.");
            }

            Directory.CreateDirectory(databaseDirectory);

            VaultBackupStagingOwnershipRecord ownershipRecord =
                VaultBackupStagingOwnershipRecord.Create(
                    Intent.PreviousBackupId,
                    DateTimeOffset.UtcNow);

            byte[] serializedOwnershipRecord =
                JsonSerializer.SerializeToUtf8Bytes(
                    ownershipRecord,
                    OwnershipRecordSerializerOptions);

            try
            {
                await File.WriteAllBytesAsync(
                    Path.Combine(
                        stagingDirectory,
                        VaultBackupStagingOwnershipRecord.OwnershipFileName),
                    serializedOwnershipRecord,
                    TestContext.Current.CancellationToken);
            }
            finally
            {
                Array.Clear(serializedOwnershipRecord);
            }

            await File.WriteAllTextAsync(
                databasePath,
                "rollback database snapshot",
                TestContext.Current.CancellationToken);

            return databasePath;
        }

        /// <summary>
        /// Builds and persists the same candidate and rollback inventories used by the executor.
        /// </summary>
        /// <returns>The validated cleanup plan stored for the operation.</returns>
        public async Task<VaultRestorePreparationCleanupPlan> CreateAndPersistCleanupPlanAsync()
        {
            IReadOnlyList<VaultRestorePreparationCleanupEntry> candidateEntries =
                await VaultRestorePreparationCandidateCleanupInventoryBuilder.BuildAsync(
                    Intent,
                    Paths.RestoreStagingRoot,
                    Paths.RequestedCandidateDirectory,
                    Paths.PreviousCandidateDirectory,
                    cancellationToken: TestContext.Current.CancellationToken);

            IReadOnlyList<VaultRestorePreparationCleanupEntry> rollbackEntries =
                await VaultRestorePreparationRollbackBackupCleanupInventoryBuilder.BuildAsync(
                    Intent,
                    Paths.RollbackBackupRoot,
                    Paths.RollbackBackupDestinationDirectory,
                    TestContext.Current.CancellationToken);

            var entries = new List<VaultRestorePreparationCleanupEntry>(
                candidateEntries.Count + rollbackEntries.Count);

            entries.AddRange(candidateEntries);
            entries.AddRange(rollbackEntries);

            VaultRestorePreparationCleanupPlan plan =
                VaultRestorePreparationCleanupPlan.Create(
                    Intent,
                    entries,
                    DateTimeOffset.UtcNow);

            await JournalStore.CreatePreparationCleanupPlanAsync(
                Intent,
                plan,
                TestContext.Current.CancellationToken);

            return plan;
        }

        /// <summary>Removes the isolated temporary root after each test.</summary>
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
