using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies journaled rollback of the previous authoritative vault and
/// reconciliation of filesystem changes interrupted before journal updates.
/// </summary>
/// <remarks>
/// The fixture preserves the production filename conventions:
/// - Staged backup candidates use GUID N-format document filenames.
/// - Canonical and operation-owned document directories use GUID D-format
///   document filenames.
/// - Manifest-relative paths retain their existing backup-relative convention.
///
/// Forward promotion in the fixture uses the production candidate-to-canonical
/// directory-copy operation so the rollback tests exercise the same filename
/// mapping as the production restore workflow.
/// </remarks>
public sealed class VaultRestoreRollbackCoordinatorTests
{
    /// <summary>
    /// Verifies that a promoted vault can be fully rolled back and that
    /// its uncommitted requested document directory remains preserved.
    /// </summary>
    [Fact]
    public async Task RollbackAsync_WhenRequestedCandidateWasPromoted_RestoresAndVerifiesPreviousVault()
    {
        // Arrange
        using var fixture =
            new RollbackTestFixture();

        await fixture.PrepareForwardPromotionAsync();

        // Both staged candidates must retain their original GUID N-format
        // artifact names. Forward promotion must not mutate either candidate.
        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.PreviousCandidate.DocumentsDirectory,
                    fixture.PreviousCandidateDocumentFileName)));

        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.RequestedCandidate.DocumentsDirectory,
                    fixture.RequestedCandidateDocumentFileName)));

        // The previous canonical directory was preserved using GUID D format.
        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.Paths.PreviousDocumentsDirectory,
                    fixture.PreviousCanonicalDocumentFileName)));

        // The requested candidate was promoted using GUID D format.
        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.Paths.CanonicalDocumentsDirectory,
                    fixture.RequestedCanonicalDocumentFileName)));

        var coordinator =
            new VaultRestoreRollbackCoordinator(
                fixture.JournalStore,
                fixture.PathResolver);

        // Act
        VaultRestoreJournal result =
            await coordinator.RollbackAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken);

        // Assert: rollback reaches its durable terminal state.
        Assert.Equal(
            VaultRestoreJournalPhase.RolledBack,
            result.Phase);

        VaultRestoreJournal persisted =
            await fixture.JournalStore.ReadAsync(
                CancellationToken.None) ??
            throw new InvalidOperationException(
                "The rollback journal was not persisted.");

        Assert.Equal(
            VaultRestoreJournalPhase.RolledBack,
            persisted.Phase);

        // Assert: the previous migrated database is authoritative.
        Assert.Equal(
            fixture.PreviousDatabaseContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken));

        // Assert: the previous document inventory is authoritative.
        Assert.True(
            Directory.Exists(
                fixture.Paths.CanonicalDocumentsDirectory));

        Assert.Equal(
            fixture.PreviousDocumentContents,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    fixture.Paths.CanonicalDocumentsDirectory,
                    fixture.PreviousCanonicalDocumentFileName),
                TestContext.Current.CancellationToken));

        // The uncommitted requested document directory remains available
        // as operation-owned recovery evidence.
        Assert.True(
            Directory.Exists(
                fixture.Paths.UncommittedDocumentsDirectory));

        Assert.Equal(
            fixture.RequestedDocumentContents,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    fixture.Paths.UncommittedDocumentsDirectory,
                    fixture.RequestedCanonicalDocumentFileName),
                TestContext.Current.CancellationToken));

        // The operation-owned directories must retain canonical GUID D names.
        // Candidate-format GUID N names must not be present in these directories.
        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.Paths.CanonicalDocumentsDirectory,
                    fixture.PreviousCandidateDocumentFileName)));

        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.Paths.UncommittedDocumentsDirectory,
                    fixture.RequestedCandidateDocumentFileName)));

        // The previous candidate directory remains untouched and retains
        // its original staged GUID N-format document artifact.
        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.PreviousCandidate.DocumentsDirectory,
                    fixture.PreviousCandidateDocumentFileName)));

        // The requested candidate directory also remains untouched.
        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.RequestedCandidate.DocumentsDirectory,
                    fixture.RequestedCandidateDocumentFileName)));

        // Assert: both previous protected keys are authoritative.
        Assert.Equal(
            fixture.PreviousDocumentKeyContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDocumentKeyPath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            fixture.PreviousDatabaseKeyContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabaseKeyPath,
                TestContext.Current.CancellationToken));

        // The previous directory has been moved back to the canonical path.
        Assert.False(
            Directory.Exists(
                fixture.Paths.PreviousDocumentsDirectory));
    }

    /// <summary>
    /// Verifies that rollback recognizes a database replacement which
    /// completed immediately before termination but whose journal completion
    /// transition was not persisted.
    /// </summary>
    [Fact]
    public async Task RollbackAsync_WhenDatabaseWasReplacedBeforeJournalUpdate_ReconcilesAndContinues()
    {
        // Arrange
        using var fixture =
            new RollbackTestFixture();

        await fixture.PrepareForwardPromotionAsync();

        fixture.Journal =
            await fixture.AdvanceAsync(
                fixture.Journal,
                VaultRestoreJournalPhase.RollbackStarted);

        fixture.Journal =
            await fixture.AdvanceAsync(
                fixture.Journal,
                VaultRestoreJournalPhase.DatabaseRollbackStarted);

        // Simulate termination immediately after the database replacement
        // and before DatabaseRolledBack is persisted.
        await File.WriteAllBytesAsync(
            fixture.Paths.CanonicalDatabasePath,
            fixture.PreviousDatabaseContents,
            TestContext.Current.CancellationToken);

        var coordinator =
            new VaultRestoreRollbackCoordinator(
                fixture.JournalStore,
                fixture.PathResolver);

        // Act
        VaultRestoreJournal result =
            await coordinator.RollbackAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken);

        // Assert: rollback resumes from the durable database phase.
        Assert.Equal(
            VaultRestoreJournalPhase.RolledBack,
            result.Phase);

        Assert.Equal(
            fixture.PreviousDatabaseContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken));

        // The previous canonical document artifact must also be restored
        // using its GUID D-format filename.
        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.Paths.CanonicalDocumentsDirectory,
                    fixture.PreviousCanonicalDocumentFileName)));

        // The requested candidate remains unchanged in its original
        // staged directory with GUID N-format naming.
        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.RequestedCandidate.DocumentsDirectory,
                    fixture.RequestedCandidateDocumentFileName)));
    }

    /// <summary>
    /// Verifies that rollback recognizes the requested document directory
    /// after it was moved but before UncommittedDocumentsPreserved was persisted.
    /// </summary>
    [Fact]
    public async Task RollbackAsync_WhenUncommittedDocumentsWereMovedBeforeJournalUpdate_ReconcilesAndContinues()
    {
        // Arrange
        using var fixture =
            new RollbackTestFixture();

        await fixture.PrepareForwardPromotionAsync();

        fixture.Journal =
            await fixture.AdvanceAsync(
                fixture.Journal,
                VaultRestoreJournalPhase.RollbackStarted);

        fixture.Journal =
            await fixture.AdvanceAsync(
                fixture.Journal,
                VaultRestoreJournalPhase.DatabaseRollbackStarted);

        await File.WriteAllBytesAsync(
            fixture.Paths.CanonicalDatabasePath,
            fixture.PreviousDatabaseContents,
            TestContext.Current.CancellationToken);

        fixture.Journal =
            await fixture.AdvanceAsync(
                fixture.Journal,
                VaultRestoreJournalPhase.DatabaseRolledBack);

        fixture.Journal =
            await fixture.AdvanceAsync(
                fixture.Journal,
                VaultRestoreJournalPhase.DocumentsRollbackStarted);

        // Simulate termination after moving the requested canonical directory
        // but before the matching journal phase is persisted.
        //
        // The directory was produced by canonical promotion, so its GUID D
        // filenames must remain unchanged during this move.
        VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
            fixture.Paths.CanonicalDocumentsDirectory,
            fixture.Paths.UncommittedDocumentsDirectory);

        var coordinator =
            new VaultRestoreRollbackCoordinator(
                fixture.JournalStore,
                fixture.PathResolver);

        // Act
        VaultRestoreJournal result =
            await coordinator.RollbackAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken);

        // Assert: rollback reconciles the completed directory move.
        Assert.Equal(
            VaultRestoreJournalPhase.RolledBack,
            result.Phase);

        // The previous document directory must become canonical using
        // the GUID D-format filename.
        Assert.Equal(
            fixture.PreviousDocumentContents,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    fixture.Paths.CanonicalDocumentsDirectory,
                    fixture.PreviousCanonicalDocumentFileName),
                TestContext.Current.CancellationToken));

        // The requested document artifact remains in the operation-owned
        // uncommitted directory using its GUID D-format filename.
        Assert.Equal(
            fixture.RequestedDocumentContents,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    fixture.Paths.UncommittedDocumentsDirectory,
                    fixture.RequestedCanonicalDocumentFileName),
                TestContext.Current.CancellationToken));

        // Neither operation-owned directory may contain the corresponding
        // candidate GUID N-format filename.
        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.Paths.CanonicalDocumentsDirectory,
                    fixture.PreviousCandidateDocumentFileName)));

        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.Paths.UncommittedDocumentsDirectory,
                    fixture.RequestedCandidateDocumentFileName)));

        // Both staged candidate directories must remain unchanged.
        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.PreviousCandidate.DocumentsDirectory,
                    fixture.PreviousCandidateDocumentFileName)));

        Assert.True(
            File.Exists(
                Path.Combine(
                    fixture.RequestedCandidate.DocumentsDirectory,
                    fixture.RequestedCandidateDocumentFileName)));
    }

    /// <summary>
    /// Verifies that rollback reconciles a previous document key that was
    /// restored immediately before process termination.
    /// </summary>
    [Fact]
    public async Task RollbackAsync_WhenDocumentKeyWasRestoredBeforeJournalUpdate_ReconcilesAndContinues()
    {
        // Arrange
        using var fixture =
            new RollbackTestFixture();

        fixture.Journal =
            await fixture.PrepareDocumentKeyRollbackAsync();

        await VaultRestoreFilePromoter.PromoteFileAsync(
            Path.Combine(
                fixture.PreviousCandidate.SecurityDirectory,
                "master.key"),
            fixture.Paths.CanonicalDocumentKeyPath,
            fixture.Paths.DocumentKeyTemporaryFilePath,
            TestContext.Current.CancellationToken);

        var coordinator =
            new VaultRestoreRollbackCoordinator(
                fixture.JournalStore,
                fixture.PathResolver);

        // Act
        VaultRestoreJournal result =
            await coordinator.RollbackAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultRestoreJournalPhase.RolledBack,
            result.Phase);

        Assert.Equal(
            fixture.PreviousDocumentKeyContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDocumentKeyPath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            fixture.PreviousDatabaseKeyContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabaseKeyPath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that rollback reconciles a previous database key that was
    /// restored immediately before process termination.
    /// </summary>
    [Fact]
    public async Task RollbackAsync_WhenDatabaseKeyWasRestoredBeforeJournalUpdate_ReconcilesAndContinues()
    {
        // Arrange
        using var fixture =
            new RollbackTestFixture();

        fixture.Journal =
            await fixture.PrepareDatabaseKeyRollbackAsync();

        await VaultRestoreFilePromoter.PromoteFileAsync(
            Path.Combine(
                fixture.PreviousCandidate.SecurityDirectory,
                "database.key"),
            fixture.Paths.CanonicalDatabaseKeyPath,
            fixture.Paths.DatabaseKeyTemporaryFilePath,
            TestContext.Current.CancellationToken);

        var coordinator =
            new VaultRestoreRollbackCoordinator(
                fixture.JournalStore,
                fixture.PathResolver);

        // Act
        VaultRestoreJournal result =
            await coordinator.RollbackAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultRestoreJournalPhase.RolledBack,
            result.Phase);

        Assert.Equal(
            fixture.PreviousDocumentKeyContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDocumentKeyPath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            fixture.PreviousDatabaseKeyContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabaseKeyPath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that an unknown canonical database state is not overwritten
    /// and the journal is moved to RecoveryRequired.
    /// </summary>
    [Fact]
    public async Task RollbackAsync_WhenCanonicalDatabaseIsUnknown_PreservesItAndMarksRecoveryRequired()
    {
        // Arrange
        using var fixture =
            new RollbackTestFixture();

        await fixture.PrepareForwardPromotionAsync();

        fixture.Journal =
            await fixture.AdvanceAsync(
                fixture.Journal,
                VaultRestoreJournalPhase.RollbackStarted);

        fixture.Journal =
            await fixture.AdvanceAsync(
                fixture.Journal,
                VaultRestoreJournalPhase.DatabaseRollbackStarted);

        byte[] unexpectedDatabaseContents =
            Encoding.UTF8.GetBytes(
                "unexpected canonical database state");

        await File.WriteAllBytesAsync(
            fixture.Paths.CanonicalDatabasePath,
            unexpectedDatabaseContents,
            TestContext.Current.CancellationToken);

        var coordinator =
            new VaultRestoreRollbackCoordinator(
                fixture.JournalStore,
                fixture.PathResolver);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => coordinator.RollbackAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.PreviousCandidate,
                TestContext.Current.CancellationToken));

        // Assert: unknown canonical data was not overwritten.
        Assert.Equal(
            unexpectedDatabaseContents,
            await File.ReadAllBytesAsync(
                fixture.Paths.CanonicalDatabasePath,
                TestContext.Current.CancellationToken));

        VaultRestoreJournal persisted =
            await fixture.JournalStore.ReadAsync(
                CancellationToken.None) ??
            throw new InvalidOperationException(
                "The rollback journal was not persisted.");

        Assert.Equal(
            VaultRestoreJournalPhase.RecoveryRequired,
            persisted.Phase);
    }

    /// <summary>
    /// Owns the isolated canonical vault, candidate directories, journal
    /// store and operation paths required by rollback tests.
    /// </summary>
    private sealed class RollbackTestFixture : IDisposable
    {
        private readonly Guid _operationId = Guid.NewGuid();
        private readonly Guid _requestedBackupId = Guid.NewGuid();
        private readonly Guid _previousBackupId = Guid.NewGuid();
        private readonly Guid _requestedCandidateId = Guid.NewGuid();
        private readonly Guid _previousCandidateId = Guid.NewGuid();

        // Both candidates represent the same logical vault key lineages.
        private readonly Guid _documentKeyId = Guid.NewGuid();
        private readonly Guid _databaseKeyId = Guid.NewGuid();

        private readonly Guid _previousDocumentId = Guid.NewGuid();
        private readonly Guid _requestedDocumentId = Guid.NewGuid();

        private readonly string _temporaryRoot;

        /// <summary>
        /// Initializes an isolated vault with a previous canonical state and
        /// two independently staged candidate states.
        /// </summary>
        public RollbackTestFixture()
        {
            _temporaryRoot =
                Path.Combine(
                    Path.GetTempPath(),
                    nameof(VaultRestoreRollbackCoordinatorTests),
                    Guid.NewGuid().ToString("N"));

            string vaultRoot =
                Path.Combine(
                    _temporaryRoot,
                    "Vault");

            Directory.CreateDirectory(vaultRoot);

            DataPaths =
                new DeskVaultDataPaths(vaultRoot);

            Directory.CreateDirectory(
                DataPaths.DocumentsDirectory);

            Directory.CreateDirectory(
                DataPaths.SecurityDirectory);

            RestoreStagingRoot =
                Path.Combine(
                    vaultRoot,
                    ".DeskVault-Restore");

            Directory.CreateDirectory(
                RestoreStagingRoot);

            DirectoryResolver =
                new CanonicalVaultDirectoryResolver(
                    DataPaths);

            PathResolver =
                new VaultRestoreOperationPathResolver(
                    DirectoryResolver);

            JournalStore =
                new VaultRestoreJournalStore(
                    DirectoryResolver);

            VaultIdentity =
                VaultBackupIdentity.Create(
                    _documentKeyId,
                    _databaseKeyId);

            CanonicalDatabaseContents =
                Encoding.UTF8.GetBytes(
                    "canonical previous database before migration");

            File.WriteAllBytes(
                DataPaths.DatabasePath,
                CanonicalDatabaseContents);

            PreviousDatabaseContents =
                Encoding.UTF8.GetBytes(
                    "previous migrated candidate database");

            RequestedDatabaseContents =
                Encoding.UTF8.GetBytes(
                    "requested migrated candidate database");

            PreviousDocumentContents =
                Encoding.UTF8.GetBytes(
                    "previous encrypted document artifact");

            RequestedDocumentContents =
                Encoding.UTF8.GetBytes(
                    "requested encrypted document artifact");

            PreviousDocumentKeyContents =
                Encoding.UTF8.GetBytes(
                    "previous protected document key artifact");

            PreviousDatabaseKeyContents =
                Encoding.UTF8.GetBytes(
                    "previous protected database key artifact");

            RequestedDocumentKeyContents =
                Encoding.UTF8.GetBytes(
                    "requested protected document key artifact");

            RequestedDatabaseKeyContents =
                Encoding.UTF8.GetBytes(
                    "requested protected database key artifact");

            PreviousCandidate =
                CreateCandidate(
                    _previousCandidateId,
                    _previousBackupId,
                    _previousDocumentId,
                    PreviousDatabaseContents,
                    PreviousDocumentContents,
                    PreviousDocumentKeyContents,
                    PreviousDatabaseKeyContents,
                    documentKeyVersion: 1,
                    databaseKeyVersion: 1);

            RequestedCandidate =
                CreateCandidate(
                    _requestedCandidateId,
                    _requestedBackupId,
                    _requestedDocumentId,
                    RequestedDatabaseContents,
                    RequestedDocumentContents,
                    RequestedDocumentKeyContents,
                    RequestedDatabaseKeyContents,
                    documentKeyVersion: 2,
                    databaseKeyVersion: 2);

            // Candidate artifacts retain the backup GUID N-format convention.
            // These names are used only inside the staged candidate directories.
            PreviousCandidateDocumentFileName =
                $"{_previousDocumentId:N}.dvault";

            RequestedCandidateDocumentFileName =
                $"{_requestedDocumentId:N}.dvault";

            // Published canonical artifacts use GUID D-format filenames.
            // The previous canonical vault starts in this published convention.
            PreviousCanonicalDocumentFileName =
                $"{_previousDocumentId:D}.dvault";

            RequestedCanonicalDocumentFileName =
                $"{_requestedDocumentId:D}.dvault";

            // The initial canonical vault represents the previous state
            // before forward promotion begins. It must use GUID D format.
            File.WriteAllBytes(
                Path.Combine(
                    DataPaths.DocumentsDirectory,
                    PreviousCanonicalDocumentFileName),
                PreviousDocumentContents);

            File.WriteAllBytes(
                Path.Combine(
                    DataPaths.SecurityDirectory,
                    "master.key"),
                PreviousDocumentKeyContents);

            File.WriteAllBytes(
                Path.Combine(
                    DataPaths.SecurityDirectory,
                    "database.key"),
                PreviousDatabaseKeyContents);

            Journal =
                VaultRestoreJournal.Create(
                    _operationId,
                    _requestedBackupId,
                    _requestedCandidateId,
                    _previousBackupId,
                    _previousCandidateId,
                    VaultIdentity,
                    ComputeSha256(CanonicalDatabaseContents),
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
        }

        /// <summary>
        /// Gets the configured isolated vault paths.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the root containing the deterministic candidate directories.
        /// </summary>
        public string RestoreStagingRoot { get; }

        /// <summary>
        /// Gets the canonical directory identity resolver.
        /// </summary>
        public CanonicalVaultDirectoryResolver DirectoryResolver { get; }

        /// <summary>
        /// Gets the operation path resolver.
        /// </summary>
        public VaultRestoreOperationPathResolver PathResolver { get; }

        /// <summary>
        /// Gets the durable journal store.
        /// </summary>
        public VaultRestoreJournalStore JournalStore { get; }

        /// <summary>
        /// Gets the resolved paths associated with the current journal.
        /// </summary>
        public VaultRestoreOperationPaths Paths { get; }

        /// <summary>
        /// Gets the requested restore candidate.
        /// </summary>
        public VaultRestoreCandidate RequestedCandidate { get; }

        /// <summary>
        /// Gets the independently captured previous-state candidate.
        /// </summary>
        public VaultRestoreCandidate PreviousCandidate { get; }

        /// <summary>
        /// Gets or sets the latest journal snapshot persisted by this fixture.
        /// </summary>
        public VaultRestoreJournal Journal { get; set; }

        /// <summary>
        /// Gets the original canonical database bytes before candidate migration.
        /// </summary>
        public byte[] CanonicalDatabaseContents { get; }

        /// <summary>
        /// Gets the previous candidate database bytes.
        /// </summary>
        public byte[] PreviousDatabaseContents { get; }

        /// <summary>
        /// Gets the requested candidate database bytes.
        /// </summary>
        public byte[] RequestedDatabaseContents { get; }

        /// <summary>
        /// Gets the previous candidate document artifact bytes.
        /// </summary>
        public byte[] PreviousDocumentContents { get; }

        /// <summary>
        /// Gets the requested candidate document artifact bytes.
        /// </summary>
        public byte[] RequestedDocumentContents { get; }

        /// <summary>
        /// Gets the previous protected document-key artifact bytes.
        /// </summary>
        public byte[] PreviousDocumentKeyContents { get; }

        /// <summary>
        /// Gets the previous protected database-key artifact bytes.
        /// </summary>
        public byte[] PreviousDatabaseKeyContents { get; }

        /// <summary>
        /// Gets the requested protected document-key artifact bytes.
        /// </summary>
        public byte[] RequestedDocumentKeyContents { get; }

        /// <summary>
        /// Gets the requested protected database-key artifact bytes.
        /// </summary>
        public byte[] RequestedDatabaseKeyContents { get; }

        /// <summary>
        /// Gets the logical vault identity shared by both candidates.
        /// </summary>
        public string VaultIdentity { get; }

        /// <summary>
        /// Gets the previous candidate document artifact filename.
        /// Staged candidates use GUID N-format filenames.
        /// </summary>
        public string PreviousCandidateDocumentFileName { get; }

        /// <summary>
        /// Gets the requested candidate document artifact filename.
        /// Staged candidates use GUID N-format filenames.
        /// </summary>
        public string RequestedCandidateDocumentFileName { get; }

        /// <summary>
        /// Gets the previous canonical document artifact filename.
        /// Published directories use GUID D-format filenames.
        /// </summary>
        public string PreviousCanonicalDocumentFileName { get; }

        /// <summary>
        /// Gets the requested canonical document artifact filename.
        /// Published directories use GUID D-format filenames.
        /// </summary>
        public string RequestedCanonicalDocumentFileName { get; }

        /// <summary>
        /// Simulates successful forward promotion through the database,
        /// document directory and both protected key components.
        /// </summary>
        /// <remarks>
        /// The fixture performs the filesystem transitions required to arrange
        /// the rollback starting state.
        ///
        /// The previous canonical document directory is moved without changing
        /// its filenames because it already uses the published GUID D convention.
        ///
        /// The requested candidate is copied through the production
        /// candidate-to-canonical filename-mapping operation. Its original
        /// GUID N-format files remain unchanged in the candidate directory,
        /// while the incoming directory receives GUID D-format filenames.
        ///
        /// The rollback coordinator itself is exercised by the individual tests.
        /// </remarks>
        public async Task PrepareForwardPromotionAsync()
        {
            Directory.CreateDirectory(
                Paths.OperationDirectory);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.PromotionStarted);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DatabasePromotionStarted);

            // Represent the completed candidate database promotion.
            await File.WriteAllBytesAsync(
                Paths.CanonicalDatabasePath,
                RequestedDatabaseContents,
                TestContext.Current.CancellationToken);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DatabasePromoted);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DocumentsPromotionStarted);

            // Preserve the previous canonical document directory.
            // Its published GUID D-format filenames remain unchanged.
            VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                Paths.CanonicalDocumentsDirectory,
                Paths.PreviousDocumentsDirectory);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.PreviousDocumentsPreserved);

            // Copy the requested staged candidate into the incoming directory.
            // The production mapping operation converts document filenames
            // from GUID N format to GUID D format without modifying the candidate.
            await VaultRestoreDocumentDirectoryPromoter.CopyCandidateDirectoryToCanonicalAsync(
                RequestedCandidate.DocumentsDirectory,
                Paths.IncomingDocumentsDirectory,
                RequestedCandidate.Manifest,
                TestContext.Current.CancellationToken);

            // The incoming directory already contains canonical GUID D names.
            // Moving the directory preserves those names.
            VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                Paths.IncomingDocumentsDirectory,
                Paths.CanonicalDocumentsDirectory);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DocumentsPromoted);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DocumentKeyPromotionStarted);

            await File.WriteAllBytesAsync(
                Paths.CanonicalDocumentKeyPath,
                RequestedDocumentKeyContents,
                TestContext.Current.CancellationToken);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DocumentKeyPromoted);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DatabaseKeyPromotionStarted);

            await File.WriteAllBytesAsync(
                Paths.CanonicalDatabaseKeyPath,
                RequestedDatabaseKeyContents,
                TestContext.Current.CancellationToken);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DatabaseKeyPromoted);
        }

        /// <summary>
        /// Prepares rollback through DocumentsRolledBack and stops immediately
        /// before restoring the previous protected document key.
        /// </summary>
        public async Task<VaultRestoreJournal> PrepareDocumentKeyRollbackAsync()
        {
            await PrepareForwardPromotionAsync();

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.RollbackStarted);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DatabaseRollbackStarted);

            await VaultRestoreFilePromoter.PromoteFileAsync(
                PreviousCandidate.DatabasePath,
                Paths.CanonicalDatabasePath,
                Paths.DatabaseTemporaryFilePath,
                TestContext.Current.CancellationToken);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DatabaseRolledBack);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DocumentsRollbackStarted);

            VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                Paths.CanonicalDocumentsDirectory,
                Paths.UncommittedDocumentsDirectory);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.UncommittedDocumentsPreserved);

            VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                Paths.PreviousDocumentsDirectory,
                Paths.CanonicalDocumentsDirectory);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DocumentsRolledBack);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DocumentKeyRollbackStarted);

            return Journal;
        }

        /// <summary>
        /// Prepares rollback through DocumentKeyRolledBack and stops immediately
        /// before restoring the previous protected database key.
        /// </summary>
        public async Task<VaultRestoreJournal> PrepareDatabaseKeyRollbackAsync()
        {
            VaultRestoreJournal current =
                await PrepareDocumentKeyRollbackAsync();

            await VaultRestoreFilePromoter.PromoteFileAsync(
                Path.Combine(
                    PreviousCandidate.SecurityDirectory,
                    "master.key"),
                Paths.CanonicalDocumentKeyPath,
                Paths.DocumentKeyTemporaryFilePath,
                TestContext.Current.CancellationToken);

            Journal =
                await AdvanceAsync(
                    current,
                    VaultRestoreJournalPhase.DocumentKeyRolledBack);

            Journal =
                await AdvanceAsync(
                    Journal,
                    VaultRestoreJournalPhase.DatabaseKeyRollbackStarted);

            return Journal;
        }

        /// <summary>
        /// Persists one permitted transition and returns its new journal snapshot.
        /// </summary>
        /// <param name="currentJournal">
        /// The current journal snapshot.
        /// </param>
        /// <param name="nextPhase">
        /// The next journal phase.
        /// </param>
        /// <returns>
        /// The persisted journal snapshot.
        /// </returns>
        public async Task<VaultRestoreJournal> AdvanceAsync(
            VaultRestoreJournal currentJournal,
            VaultRestoreJournalPhase nextPhase)
        {
            DateTimeOffset updatedAtUtc =
                DateTimeOffset.UtcNow;

            if (updatedAtUtc < currentJournal.UpdatedAtUtc)
            {
                updatedAtUtc =
                    currentJournal.UpdatedAtUtc;
            }

            VaultRestoreJournal nextJournal =
                currentJournal.TransitionTo(
                    nextPhase,
                    updatedAtUtc);

            return await JournalStore.PersistTransitionAsync(
                currentJournal,
                nextJournal,
                CancellationToken.None);
        }

        /// <summary>
        /// Creates a candidate directory and its manifest descriptors using
        /// the supplied component contents and stable key-lineage identifiers.
        /// </summary>
        /// <param name="candidateDirectoryId">
        /// The deterministic staging-directory identity.
        /// </param>
        /// <param name="backupId">
        /// The candidate backup identity.
        /// </param>
        /// <param name="documentId">
        /// The document identity represented by the candidate document artifact.
        /// </param>
        /// <param name="databaseContents">
        /// The candidate's migrated database bytes.
        /// </param>
        /// <param name="documentContents">
        /// The encrypted document artifact bytes.
        /// </param>
        /// <param name="documentKeyContents">
        /// The protected document-key artifact bytes.
        /// </param>
        /// <param name="databaseKeyContents">
        /// The protected database-key artifact bytes.
        /// </param>
        /// <param name="documentKeyVersion">
        /// The document-key version represented by the candidate.
        /// </param>
        /// <param name="databaseKeyVersion">
        /// The database-key version represented by the candidate.
        /// </param>
        /// <returns>
        /// A candidate with its migrated database fingerprint and component manifest.
        /// </returns>
        private VaultRestoreCandidate CreateCandidate(
            Guid candidateDirectoryId,
            Guid backupId,
            Guid documentId,
            byte[] databaseContents,
            byte[] documentContents,
            byte[] documentKeyContents,
            byte[] databaseKeyContents,
            int documentKeyVersion,
            int databaseKeyVersion)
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

            // Candidate document artifacts retain the backup GUID N convention.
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
                    CreateDescriptor(
                        VaultBackupComponentKind.DatabaseSnapshot,
                        VaultBackupComponentPaths.DatabaseSnapshot,
                        databaseContents),

                    CreateDescriptor(
                        VaultBackupComponentKind.DocumentArtifact,
                        VaultBackupComponentPaths.GetDocumentArtifactPath(
                            documentId),
                        documentContents,
                        documentId: documentId),

                    CreateDescriptor(
                        VaultBackupComponentKind.DocumentEncryptionKeyRecovery,
                        VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,
                        documentKeyContents,
                        keyId: _documentKeyId,
                        keyVersion: documentKeyVersion),

                    CreateDescriptor(
                        VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,
                        VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery,
                        databaseKeyContents,
                        keyId: _databaseKeyId,
                        keyVersion: databaseKeyVersion)
                };

            var manifest =
                new VaultBackupManifest
                {
                    FormatVersion =
                        VaultBackupManifest.CurrentFormatVersion,

                    BackupId =
                        backupId,

                    VaultIdentity =
                        VaultIdentity,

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

        /// <summary>
        /// Creates a component descriptor from the supplied content and
        /// optional document or key identity metadata.
        /// </summary>
        /// <param name="kind">
        /// The logical component kind.
        /// </param>
        /// <param name="relativePath">
        /// The canonical manifest-relative component path.
        /// </param>
        /// <param name="contents">
        /// The component bytes used to calculate size and digest.
        /// </param>
        /// <param name="documentId">
        /// The document identity for a document-artifact component.
        /// </param>
        /// <param name="keyId">
        /// The stable key-lineage identity for a protected-key component.
        /// </param>
        /// <param name="keyVersion">
        /// The key version for a protected-key component.
        /// </param>
        /// <returns>
        /// A component descriptor containing the supplied identities and
        /// calculated content integrity metadata.
        /// </returns>
        private static VaultBackupComponentDescriptor CreateDescriptor(
            VaultBackupComponentKind kind,
            string relativePath,
            byte[] contents,
            Guid? documentId = null,
            Guid? keyId = null,
            int? keyVersion = null)
        {
            return new VaultBackupComponentDescriptor
            {
                Kind = kind,
                RelativePath = relativePath,
                SizeBytes = contents.LongLength,
                Sha256 = ComputeSha256(contents),
                DocumentId = documentId,
                KeyId = keyId,
                KeyVersion = keyVersion
            };
        }

        /// <summary>
        /// Computes the uppercase hexadecimal SHA-256 digest of a byte array.
        /// </summary>
        /// <param name="contents">
        /// The bytes to hash.
        /// </param>
        /// <returns>
        /// The uppercase hexadecimal SHA-256 digest.
        /// </returns>
        private static string ComputeSha256(
            byte[] contents)
        {
            return Convert.ToHexString(
                SHA256.HashData(contents));
        }

        /// <summary>
        /// Removes the isolated test directory and all test-owned filesystem entries.
        /// </summary>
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
