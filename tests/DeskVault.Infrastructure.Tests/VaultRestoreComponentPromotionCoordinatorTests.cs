using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies journaled component promotion and recovery from interrupted
/// database and document-directory publication boundaries.
/// </summary>
public sealed class VaultRestoreComponentPromotionCoordinatorTests
{
    /// <summary>
    /// Verifies that all requested candidate components are promoted,
    /// the previous document directory is preserved, and the candidate
    /// directories remain unchanged.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenJournalIsPrepared_PromotesAllComponentsAndPreservesPreviousDocuments()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        // Act
        VaultRestoreJournal result =
            await fixture.Coordinator.PromoteAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultRestoreJournalPhase.DatabaseKeyPromoted,
            result.Phase);

        VaultRestoreJournal? persisted =
            await fixture.JournalStore.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(result, persisted);

        Assert.Equal(
            fixture.RequestedDatabaseContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            fixture.RequestedDocumentContents,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    fixture.Paths.CanonicalDocumentsDirectory,
                    fixture.RequestedDocumentFileName),
                TestContext.Current.CancellationToken));

        Assert.Equal(
            fixture.RequestedDocumentKeyContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDocumentKeyPath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            fixture.RequestedDatabaseKeyContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabaseKeyPath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            fixture.PreviousDocumentContents,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    fixture.Paths.PreviousDocumentsDirectory,
                    fixture.PreviousDocumentFileName),
                TestContext.Current.CancellationToken));

        // Candidate directories remain independently available for
        // restart recovery and rollback.
        Assert.True(
            Directory.Exists(
                fixture.RequestedCandidate.CandidateDirectory));

        Assert.True(
            Directory.Exists(
                fixture.PreviousCandidate.CandidateDirectory));

        Assert.Equal(
            fixture.RequestedDatabaseContents,
            await File.ReadAllBytesAsync(
                fixture.RequestedCandidate.DatabasePath,
                TestContext.Current.CancellationToken));

        Assert.True(
            Directory.Exists(
                Path.Combine(
                    fixture.VaultRoot,
                    "Security",
                    "Coordination",
                    "VaultRestore")));

        Assert.False(
            File.Exists(fixture.Paths.DatabaseTemporaryFilePath));

        Assert.False(
            File.Exists(fixture.Paths.DocumentKeyTemporaryFilePath));

        Assert.False(
            File.Exists(fixture.Paths.DatabaseKeyTemporaryFilePath));
    }

    /// <summary>
    /// Verifies that the coordinator safely repeats database publication
    /// when the file replacement completed but its journal transition
    /// had not yet been persisted.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenDatabaseWasPublishedBeforeJournalTransition_ResumesIdempotently()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        VaultRestoreJournal journal =
            await fixture.AdvanceAsync(
                fixture.Journal,
                VaultRestoreJournalPhase.PromotionStarted);

        journal =
            await fixture.AdvanceAsync(
                journal,
                VaultRestoreJournalPhase.DatabasePromotionStarted);

        Directory.CreateDirectory(
            fixture.Paths.OperationDirectory);

        // Simulate process termination after the atomic replacement
        // but before DatabasePromoted was persisted.
        await VaultRestoreFilePromoter.PromoteFileAsync(
            fixture.RequestedCandidate.DatabasePath,
            fixture.Paths.CanonicalDatabasePath,
            fixture.Paths.DatabaseTemporaryFilePath,
            TestContext.Current.CancellationToken);

        // Act
        VaultRestoreJournal result =
            await fixture.Coordinator.PromoteAsync(
                journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultRestoreJournalPhase.DatabaseKeyPromoted,
            result.Phase);

        Assert.Equal(
            fixture.RequestedDatabaseContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies recovery after the original document directory was moved
    /// to its operation-owned previous-state location but the journal
    /// remained in DocumentsPromotionStarted.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenPreviousDocumentsWereMovedBeforeJournalTransition_ResumesPromotion()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        VaultRestoreJournal journal =
            await fixture.PrepareDocumentsPromotionAsync();

        await VaultRestoreDocumentDirectoryPromoter.CopyCandidateDirectoryToCanonicalAsync(
            fixture.RequestedCandidate.DocumentsDirectory,
            fixture.Paths.IncomingDocumentsDirectory,
            fixture.RequestedCandidate.Manifest,
            TestContext.Current.CancellationToken);

        // Simulate process termination after preserving the original
        // canonical directory but before persisting PreviousDocumentsPreserved.
        VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
            fixture.Paths.CanonicalDocumentsDirectory,
            fixture.Paths.PreviousDocumentsDirectory);

        // Act
        VaultRestoreJournal result =
            await fixture.Coordinator.PromoteAsync(
                journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultRestoreJournalPhase.DatabaseKeyPromoted,
            result.Phase);

        Assert.Equal(
            fixture.RequestedDocumentContents,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    fixture.Paths.CanonicalDocumentsDirectory,
                    fixture.RequestedDocumentFileName),
                TestContext.Current.CancellationToken));

        Assert.Equal(
            fixture.PreviousDocumentContents,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    fixture.Paths.PreviousDocumentsDirectory,
                    fixture.PreviousDocumentFileName),
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies recovery after both document-directory renames completed
    /// but the journal remained in DocumentsPromotionStarted.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenCandidateDocumentsWereInstalledBeforeJournalTransition_ReconcilesPersistedPhase()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        VaultRestoreJournal journal =
            await fixture.PrepareDocumentsPromotionAsync();

        await VaultRestoreDocumentDirectoryPromoter.CopyCandidateDirectoryToCanonicalAsync(
            fixture.RequestedCandidate.DocumentsDirectory,
            fixture.Paths.IncomingDocumentsDirectory,
            fixture.RequestedCandidate.Manifest,
            TestContext.Current.CancellationToken);

        VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
            fixture.Paths.CanonicalDocumentsDirectory,
            fixture.Paths.PreviousDocumentsDirectory);

        VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
            fixture.Paths.IncomingDocumentsDirectory,
            fixture.Paths.CanonicalDocumentsDirectory);

        // Simulate process termination before either document-completion
        // journal transition was written.
        Assert.Equal(
            VaultRestoreJournalPhase.DocumentsPromotionStarted,
            journal.Phase);

        // Act
        VaultRestoreJournal result =
            await fixture.Coordinator.PromoteAsync(
                journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultRestoreJournalPhase.DatabaseKeyPromoted,
            result.Phase);

        Assert.False(
            Directory.Exists(
                fixture.Paths.IncomingDocumentsDirectory));

        Assert.Equal(
            fixture.RequestedDocumentContents,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    fixture.Paths.CanonicalDocumentsDirectory,
                    fixture.RequestedDocumentFileName),
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that the coordinator resumes document-key promotion when
    /// the atomic replacement completed before its journal transition.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenDocumentKeyWasPublishedBeforeJournalTransition_ResumesIdempotently()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        VaultRestoreJournal journal =
            await fixture.PrepareDocumentKeyPromotionAsync();

        await VaultRestoreFilePromoter.PromoteFileAsync(
            Path.Combine(
                fixture.RequestedCandidate.SecurityDirectory,
                "master.key"),
            fixture.Paths.CanonicalDocumentKeyPath,
            fixture.Paths.DocumentKeyTemporaryFilePath,
            TestContext.Current.CancellationToken);

        // Act
        VaultRestoreJournal result =
            await fixture.Coordinator.PromoteAsync(
                journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultRestoreJournalPhase.DatabaseKeyPromoted,
            result.Phase);

        Assert.Equal(
            fixture.RequestedDocumentKeyContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDocumentKeyPath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            fixture.RequestedDatabaseKeyContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabaseKeyPath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that the coordinator resumes database-key promotion when
    /// the atomic replacement completed before its journal transition.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenDatabaseKeyWasPublishedBeforeJournalTransition_ResumesIdempotently()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        VaultRestoreJournal journal =
            await fixture.PrepareDatabaseKeyPromotionAsync();

        await VaultRestoreFilePromoter.PromoteFileAsync(
            Path.Combine(
                fixture.RequestedCandidate.SecurityDirectory,
                "database.key"),
            fixture.Paths.CanonicalDatabaseKeyPath,
            fixture.Paths.DatabaseKeyTemporaryFilePath,
            TestContext.Current.CancellationToken);

        // Act
        VaultRestoreJournal result =
            await fixture.Coordinator.PromoteAsync(
                journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultRestoreJournalPhase.DatabaseKeyPromoted,
            result.Phase);

        Assert.Equal(
            fixture.RequestedDocumentKeyContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDocumentKeyPath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            fixture.RequestedDatabaseKeyContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabaseKeyPath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that candidates with different logical vault identities
    /// are rejected before journal advancement or canonical modification.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenPreviousCandidateHasDifferentVaultIdentity_RejectsBeforePromotion()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        VaultRestoreCandidate incompatiblePreviousCandidate =
            new(
                fixture.PreviousCandidate.CandidateDirectory,
                fixture.PreviousCandidate.Manifest with
                {
                    VaultIdentity = new string('B', 64)
                },
                fixture.PreviousCandidate.DatabaseSha256);

        byte[] previousDatabase =
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Coordinator.PromoteAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                incompatiblePreviousCandidate,
                TestContext.Current.CancellationToken));

        // Assert
        VaultRestoreJournal? persisted =
            await fixture.JournalStore.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            VaultRestoreJournalPhase.Prepared,
            persisted?.Phase);

        Assert.Equal(
            previousDatabase,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            fixture.PreviousDocumentContents,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    fixture.Paths.CanonicalDocumentsDirectory,
                    fixture.PreviousDocumentFileName),
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a stale in-memory journal cannot be used to start
    /// component promotion.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenJournalIsStale_RejectsBeforeCanonicalModification()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        VaultRestoreJournal staleJournal =
            fixture.Journal.TransitionTo(
                VaultRestoreJournalPhase.PromotionStarted,
                DateTimeOffset.UtcNow);

        byte[] previousDatabase =
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => fixture.Coordinator.PromoteAsync(
                staleJournal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken));

        // Assert
        VaultRestoreJournal? persisted =
            await fixture.JournalStore.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            VaultRestoreJournalPhase.Prepared,
            persisted?.Phase);

        Assert.Equal(
            previousDatabase,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a requested candidate database changed after staging
    /// is rejected before the journal or canonical vault is modified.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenRequestedCandidateDatabaseChangesAfterStaging_RejectsBeforePromotion()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        byte[] tamperedContents =
            [.. fixture.RequestedDatabaseContents];

        // Keep the file size unchanged so the post-staging fingerprint,
        // rather than a size difference, detects the modification.
        tamperedContents[0] ^= 0x01;

        await File.WriteAllBytesAsync(
            fixture.RequestedCandidate.DatabasePath,
            tamperedContents,
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Coordinator.PromoteAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken));

        // Assert
        VaultRestoreJournal? persistedJournal =
            await fixture.JournalStore.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            fixture.Journal,
            persistedJournal);

        Assert.Equal(
            fixture.PreviousDatabaseContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a previous-state candidate database changed after staging
    /// is rejected before the journal or canonical vault is modified.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenPreviousCandidateDatabaseChangesAfterStaging_RejectsBeforePromotion()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        byte[] tamperedContents =
            [.. fixture.PreviousDatabaseContents];

        tamperedContents[0] ^= 0x01;

        await File.WriteAllBytesAsync(
            fixture.PreviousCandidate.DatabasePath,
            tamperedContents,
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Coordinator.PromoteAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken));

        // Assert
        VaultRestoreJournal? persistedJournal =
            await fixture.JournalStore.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            fixture.Journal,
            persistedJournal);

        Assert.Equal(
            fixture.PreviousDatabaseContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a changed canonical database is rejected before promotion.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenCanonicalDatabaseDiffersFromJournalFingerprint_RejectsBeforePromotion()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        byte[] unexpectedDatabase =
            [.. fixture.PreviousDatabaseContents];

        unexpectedDatabase[0] ^= 0x01;

        await File.WriteAllBytesAsync(
            fixture.Paths.CanonicalDatabasePath,
            unexpectedDatabase,
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Coordinator.PromoteAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken));

        // Assert
        VaultRestoreJournal? persistedJournal =
            await fixture.JournalStore.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            VaultRestoreJournalPhase.Prepared,
            persistedJournal?.Phase);

        Assert.Equal(
            unexpectedDatabase,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that changed canonical document artifacts are rejected
    /// before database promotion begins.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenCanonicalDocumentsDifferFromPreviousCandidate_RejectsBeforePromotion()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        string canonicalDocumentPath =
            Path.Combine(
                fixture.Paths.CanonicalDocumentsDirectory,
                fixture.PreviousDocumentFileName);

        byte[] unexpectedDocument =
            [.. fixture.PreviousDocumentContents];

        unexpectedDocument[0] ^= 0x01;

        await File.WriteAllBytesAsync(
            canonicalDocumentPath,
            unexpectedDocument,
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Coordinator.PromoteAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken));

        // Assert
        VaultRestoreJournal? persistedJournal =
            await fixture.JournalStore.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            VaultRestoreJournalPhase.Prepared,
            persistedJournal?.Phase);

        Assert.Equal(
            fixture.PreviousDatabaseContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            unexpectedDocument,
            await File.ReadAllBytesAsync(
                canonicalDocumentPath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a modified canonical protected key is rejected
    /// before database promotion begins.
    /// </summary>
    [Fact]
    public async Task PromoteAsync_WhenCanonicalDocumentKeyDiffersFromPreviousCandidate_RejectsBeforePromotion()
    {
        // Arrange
        using var fixture = new PromotionTestFixture();

        byte[] unexpectedDocumentKey =
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDocumentKeyPath,
                TestContext.Current.CancellationToken);

        unexpectedDocumentKey[0] ^= 0x01;

        await File.WriteAllBytesAsync(
            fixture.Paths.CanonicalDocumentKeyPath,
            unexpectedDocumentKey,
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Coordinator.PromoteAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken));

        // Assert
        VaultRestoreJournal? persistedJournal =
            await fixture.JournalStore.ReadAsync(
                TestContext.Current.CancellationToken);

        Assert.Equal(
            VaultRestoreJournalPhase.Prepared,
            persistedJournal?.Phase);

        Assert.Equal(
            fixture.PreviousDatabaseContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Provides isolated canonical, requested-candidate, previous-candidate
    /// and journal storage for one promotion test.
    /// </summary>
    private sealed class PromotionTestFixture : IDisposable
    {
        private readonly Guid _operationId = Guid.NewGuid();

        private readonly Guid _requestedBackupId = Guid.NewGuid();

        private readonly Guid _previousBackupId = Guid.NewGuid();

        private readonly Guid _requestedCandidateId = Guid.NewGuid();

        private readonly Guid _previousCandidateId = Guid.NewGuid();

        private readonly Guid _documentKeyId = Guid.NewGuid();

        private readonly Guid _databaseKeyId = Guid.NewGuid();

        private readonly Guid _requestedDocumentId = Guid.NewGuid();

        private readonly Guid _previousDocumentId = Guid.NewGuid();

        private readonly string _vaultIdentity = new('A', 64);

        public string RootDirectory { get; }

        public string VaultRoot { get; }

        public string RestoreStagingRoot { get; }

        public DeskVaultDataPaths DataPaths { get; }

        public CanonicalVaultDirectoryResolver DirectoryResolver { get; }

        public VaultRestoreOperationPathResolver PathResolver { get; }

        public VaultRestoreJournalStore JournalStore { get; }

        public VaultRestoreComponentPromotionCoordinator Coordinator { get; }

        public VaultRestoreCandidate RequestedCandidate { get; }

        public VaultRestoreCandidate PreviousCandidate { get; }

        public VaultRestoreJournal Journal { get; }

        public VaultRestoreOperationPaths Paths { get; }

        public byte[] RequestedDatabaseContents { get; }

        public byte[] PreviousDatabaseContents { get; }

        public byte[] RequestedDocumentContents { get; }

        public byte[] PreviousDocumentContents { get; }

        public byte[] RequestedDocumentKeyContents { get; }

        public byte[] RequestedDatabaseKeyContents { get; }

        public string RequestedDocumentFileName { get; }

        public string PreviousDocumentFileName { get; }

        public PromotionTestFixture()
        {
            RootDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    "DeskVaultVaultRestoreComponentPromotionTests",
                    Guid.NewGuid().ToString("N"));

            VaultRoot =
                Path.Combine(
                    RootDirectory,
                    "Vault");

            RestoreStagingRoot =
                Path.Combine(
                    VaultRoot,
                    ".DeskVault-Restore");

            Directory.CreateDirectory(VaultRoot);
            Directory.CreateDirectory(RestoreStagingRoot);

            string canonicalDocumentsDirectory =
                Path.Combine(
                    VaultRoot,
                    "Documents");

            string canonicalSecurityDirectory =
                Path.Combine(
                    VaultRoot,
                    "Security");

            Directory.CreateDirectory(canonicalDocumentsDirectory);
            Directory.CreateDirectory(canonicalSecurityDirectory);

            DataPaths =
                new DeskVaultDataPaths(VaultRoot);

            DirectoryResolver =
                new CanonicalVaultDirectoryResolver(DataPaths);

            PathResolver =
                new VaultRestoreOperationPathResolver(
                    DirectoryResolver);

            JournalStore =
                new VaultRestoreJournalStore(
                    DirectoryResolver);

            RequestedDatabaseContents =
                Encoding.UTF8.GetBytes("requested-encrypted-database");

            PreviousDatabaseContents =
                Encoding.UTF8.GetBytes("previous-encrypted-database");

            RequestedDocumentContents =
                Encoding.UTF8.GetBytes("requested-encrypted-document");

            PreviousDocumentContents =
                Encoding.UTF8.GetBytes("previous-encrypted-document");

            RequestedDocumentKeyContents =
                Encoding.UTF8.GetBytes("requested-protected-document-key");

            RequestedDatabaseKeyContents =
                Encoding.UTF8.GetBytes("requested-protected-database-key");

            byte[] previousDocumentKeyContents =
                Encoding.UTF8.GetBytes("previous-protected-document-key");

            byte[] previousDatabaseKeyContents =
                Encoding.UTF8.GetBytes("previous-protected-database-key");

            RequestedDocumentFileName =
                $"{_requestedDocumentId:D}.dvault";

            PreviousDocumentFileName =
                $"{_previousDocumentId:D}.dvault";

            RequestedCandidate =
                CreateCandidate(
                    _requestedCandidateId,
                    _requestedBackupId,
                    _requestedDocumentId,
                    RequestedDatabaseContents,
                    RequestedDocumentContents,
                    RequestedDocumentKeyContents,
                    RequestedDatabaseKeyContents);

            PreviousCandidate =
                CreateCandidate(
                    _previousCandidateId,
                    _previousBackupId,
                    _previousDocumentId,
                    PreviousDatabaseContents,
                    PreviousDocumentContents,
                    previousDocumentKeyContents,
                    previousDatabaseKeyContents);

            // The initial canonical vault represents the previous-state
            // candidate that was independently backed up and staged.
            File.WriteAllBytes(
                DataPaths.DatabasePath,
                PreviousDatabaseContents);

            File.WriteAllBytes(
                Path.Combine(canonicalDocumentsDirectory, PreviousDocumentFileName),
                PreviousDocumentContents);

            File.WriteAllBytes(
                Path.Combine(canonicalSecurityDirectory, "master.key"),
                previousDocumentKeyContents);

            File.WriteAllBytes(
                Path.Combine(canonicalSecurityDirectory, "database.key"),
                previousDatabaseKeyContents);

            Journal =
                VaultRestoreJournal.Create(
                    _operationId,
                    _requestedBackupId,
                    _requestedCandidateId,
                    _previousBackupId,
                    _previousCandidateId,
                    _vaultIdentity,
                    ComputeSha256(PreviousDatabaseContents),
                    RequestedCandidate.DatabaseSha256,
                    PreviousCandidate.DatabaseSha256,
                    DateTimeOffset.UtcNow);

            JournalStore.CreateAsync(
                    Journal,
                    CancellationToken.None)
                .GetAwaiter()
                .GetResult();

            Paths =
                PathResolver.Resolve(Journal);

            Coordinator =
                new VaultRestoreComponentPromotionCoordinator(
                    JournalStore,
                    PathResolver);
        }

        /// <summary>
        /// Advances the persisted journal by one permitted phase.
        /// </summary>
        public async Task<VaultRestoreJournal> AdvanceAsync(
            VaultRestoreJournal currentJournal,
            VaultRestoreJournalPhase nextPhase)
        {
            DateTimeOffset updatedAtUtc =
                DateTimeOffset.UtcNow;

            if (updatedAtUtc < currentJournal.UpdatedAtUtc)
            {
                updatedAtUtc = currentJournal.UpdatedAtUtc;
            }

            VaultRestoreJournal nextJournal =
                currentJournal.TransitionTo(
                    nextPhase,
                    updatedAtUtc);

            return await JournalStore.PersistTransitionAsync(
                currentJournal,
                nextJournal,
                TestContext.Current.CancellationToken);
        }

        /// <summary>
        /// Advances the database and journal to DocumentsPromotionStarted,
        /// simulating a restore that has reached the document transition.
        /// </summary>
        public async Task<VaultRestoreJournal> PrepareDocumentsPromotionAsync()
        {
            VaultRestoreJournal current =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.PromotionStarted);

            current =
                await AdvanceAsync(
                    current,
                    VaultRestoreJournalPhase.DatabasePromotionStarted);

            Directory.CreateDirectory(
                Paths.OperationDirectory);

            await VaultRestoreFilePromoter.PromoteFileAsync(
                RequestedCandidate.DatabasePath,
                Paths.CanonicalDatabasePath,
                Paths.DatabaseTemporaryFilePath,
                TestContext.Current.CancellationToken);

            current =
                await AdvanceAsync(
                    current,
                    VaultRestoreJournalPhase.DatabasePromoted);

            current =
                await AdvanceAsync(
                    current,
                    VaultRestoreJournalPhase.DocumentsPromotionStarted);

            return current;
        }

        /// <summary>
        /// Prepares the journal and canonical document directory immediately
        /// before document-key promotion begins.
        /// </summary>
        public async Task<VaultRestoreJournal> PrepareDocumentKeyPromotionAsync()
        {
            VaultRestoreJournal current =
                await PrepareDocumentsPromotionAsync();

            await VaultRestoreDocumentDirectoryPromoter.CopyCandidateDirectoryToCanonicalAsync(
                RequestedCandidate.DocumentsDirectory,
                Paths.IncomingDocumentsDirectory,
                RequestedCandidate.Manifest,
                TestContext.Current.CancellationToken);

            VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                Paths.CanonicalDocumentsDirectory,
                Paths.PreviousDocumentsDirectory);

            current =
                await AdvanceAsync(
                    current,
                    VaultRestoreJournalPhase.PreviousDocumentsPreserved);

            VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                Paths.IncomingDocumentsDirectory,
                Paths.CanonicalDocumentsDirectory);

            current =
                await AdvanceAsync(
                    current,
                    VaultRestoreJournalPhase.DocumentsPromoted);

            return await AdvanceAsync(
                current,
                VaultRestoreJournalPhase.DocumentKeyPromotionStarted);
        }

        /// <summary>
        /// Prepares the journal immediately before database-key promotion,
        /// with the requested document key already promoted.
        /// </summary>
        public async Task<VaultRestoreJournal> PrepareDatabaseKeyPromotionAsync()
        {
            VaultRestoreJournal current =
                await PrepareDocumentKeyPromotionAsync();

            await VaultRestoreFilePromoter.PromoteFileAsync(
                Path.Combine(
                    RequestedCandidate.SecurityDirectory,
                    "master.key"),
                Paths.CanonicalDocumentKeyPath,
                Paths.DocumentKeyTemporaryFilePath,
                TestContext.Current.CancellationToken);

            current =
                await AdvanceAsync(
                    current,
                    VaultRestoreJournalPhase.DocumentKeyPromoted);

            return await AdvanceAsync(
                current,
                VaultRestoreJournalPhase.DatabaseKeyPromotionStarted);
        }

        private VaultRestoreCandidate CreateCandidate(
            Guid candidateDirectoryId,
            Guid backupId,
            Guid documentId,
            byte[] databaseContents,
            byte[] documentContents,
            byte[] documentKeyContents,
            byte[] databaseKeyContents)
        {
            string candidateDirectory =
                Path.Combine(
                    RestoreStagingRoot,
                    candidateDirectoryId.ToString("N"));

            string databaseDirectory =
                Path.Combine(
                    candidateDirectory,
                    "Database");

            string documentsDirectory =
                Path.Combine(
                    candidateDirectory,
                    "Documents");

            string securityDirectory =
                Path.Combine(
                    candidateDirectory,
                    "Security");

            Directory.CreateDirectory(databaseDirectory);
            Directory.CreateDirectory(documentsDirectory);
            Directory.CreateDirectory(securityDirectory);

            string databasePath =
                Path.Combine(
                    databaseDirectory,
                    "DeskVault.db");

            string documentFileName =
                $"{documentId:N}.dvault";

            File.WriteAllBytes(
                databasePath,
                databaseContents);

            File.WriteAllBytes(
                Path.Combine(
                    documentsDirectory,
                    documentFileName),
                documentContents);

            File.WriteAllBytes(
                Path.Combine(
                    securityDirectory,
                    "master.key"),
                documentKeyContents);

            File.WriteAllBytes(
                Path.Combine(
                    securityDirectory,
                    "database.key"),
                databaseKeyContents);

            var components =
                new List<VaultBackupComponentDescriptor>
                {
                    new()
                    {
                        Kind =
                            VaultBackupComponentKind.DatabaseSnapshot,

                        RelativePath =
                            VaultBackupComponentPaths.DatabaseSnapshot,

                        SizeBytes =
                            databaseContents.LongLength,

                        Sha256 =
                            ComputeSha256(databaseContents)
                    },

                    new()
                    {
                        Kind =
                            VaultBackupComponentKind.DocumentArtifact,

                        RelativePath =
                            VaultBackupComponentPaths.GetDocumentArtifactPath(
                                documentId),

                        SizeBytes =
                            documentContents.LongLength,

                        Sha256 =
                            ComputeSha256(documentContents),

                        DocumentId =
                            documentId
                    },

                    new()
                    {
                        Kind =
                            VaultBackupComponentKind.DocumentEncryptionKeyRecovery,

                        RelativePath =
                            VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,

                        SizeBytes =
                            documentKeyContents.LongLength,

                        Sha256 =
                            ComputeSha256(documentKeyContents),

                        KeyId =
                            _documentKeyId,

                        KeyVersion =
                            1
                    },

                    new()
                    {
                        Kind =
                            VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,

                        RelativePath =
                            VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery,

                        SizeBytes =
                            databaseKeyContents.LongLength,

                        Sha256 =
                            ComputeSha256(databaseKeyContents),

                        KeyId =
                            _databaseKeyId,

                        KeyVersion =
                            1
                    }
                };

            var manifest =
                new VaultBackupManifest
                {
                    FormatVersion =
                        VaultBackupManifest.CurrentFormatVersion,

                    BackupId =
                        backupId,

                    VaultIdentity =
                        _vaultIdentity,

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

                    Components =
                        components.AsReadOnly()
                };

            return new VaultRestoreCandidate(
                candidateDirectory,
                manifest,
                ComputeSha256(databaseContents));
        }

        private static string ComputeSha256(
            byte[] contents)
        {
            return Convert.ToHexString(
                SHA256.HashData(contents));
        }

        public void Dispose()
        {
            if (Directory.Exists(RootDirectory))
            {
                Directory.Delete(
                    RootDirectory,
                    recursive: true);
            }
        }
    }
}
