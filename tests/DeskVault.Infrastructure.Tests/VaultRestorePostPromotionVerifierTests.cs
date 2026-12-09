using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Moq;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies post-promotion database usability, candidate inventory integrity
/// and protected-key recovery without invoking normal key retrieval.
/// </summary>
public sealed class VaultRestorePostPromotionVerifierTests
{
    /// <summary>
    /// Verifies that a promoted encrypted database and its complete component
    /// inventory pass post-promotion verification.
    /// </summary>
    [Fact]
    public async Task VerifyAsync_WhenPromotedVaultIsValid_VerifiesDatabaseAndComponentsWithoutNormalKeyRetrieval()
    {
        // Arrange
        using var fixture = new TestFixture();

        VaultRestorePostPromotionVerifier verifier =
            fixture.CreateVerifier();

        // Act
        await verifier.VerifyAsync(
            fixture.Journal,
            fixture.RequestedCandidate,
            fixture.Paths,
            TestContext.Current.CancellationToken);

        // Assert: recovery is performed as one pair.
        fixture.KeyRecoveryService.Verify(
            service => service.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        // The verifier uses the explicit-path context factory overload.
        fixture.DatabaseKeyService.Verify(
            service => service.GetKeyAsync(
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a promoted database whose bytes differ from the
    /// journal fingerprint is rejected before key recovery.
    /// </summary>
    [Fact]
    public async Task VerifyAsync_WhenCanonicalDatabaseFingerprintDiffers_RejectsBeforeKeyRecovery()
    {
        // Arrange
        using var fixture = new TestFixture();

        byte[] unexpectedDatabase =
            Encoding.UTF8.GetBytes(
                "unexpected promoted database bytes");

        await File.WriteAllBytesAsync(
            fixture.Paths.CanonicalDatabasePath,
            unexpectedDatabase,
            TestContext.Current.CancellationToken);

        VaultRestorePostPromotionVerifier verifier =
            fixture.CreateVerifier();

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => verifier.VerifyAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.Paths,
                TestContext.Current.CancellationToken));

        // Assert: no protected key recovery occurs for an unknown database.
        fixture.KeyRecoveryService.Verify(
            service => service.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a protected-key artifact changed after promotion
    /// is rejected before the recovery service receives it.
    /// </summary>
    [Fact]
    public async Task VerifyAsync_WhenProtectedKeyArtifactDiffersFromManifest_RejectsBeforeKeyRecovery()
    {
        // Arrange
        using var fixture = new TestFixture();

        await File.WriteAllBytesAsync(
            fixture.Paths.CanonicalDocumentKeyPath,
            Encoding.UTF8.GetBytes(
                "tampered protected document key"),
            TestContext.Current.CancellationToken);

        VaultRestorePostPromotionVerifier verifier =
            fixture.CreateVerifier();

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => verifier.VerifyAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.Paths,
                TestContext.Current.CancellationToken));

        // Assert: the invalid protected key is rejected before recovery.
        fixture.KeyRecoveryService.Verify(
            service => service.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that unexpected document files are rejected rather than
    /// silently accepted as part of the restored vault.
    /// </summary>
    [Fact]
    public async Task VerifyAsync_WhenCanonicalDocumentDirectoryContainsUnexpectedFile_RejectsBeforeKeyRecovery()
    {
        // Arrange
        using var fixture = new TestFixture();

        await File.WriteAllTextAsync(
            Path.Combine(
                fixture.Paths.CanonicalDocumentsDirectory,
                "unexpected.dvault"),
            "unexpected artifact",
            TestContext.Current.CancellationToken);

        VaultRestorePostPromotionVerifier verifier =
            fixture.CreateVerifier();

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => verifier.VerifyAsync(
                fixture.Journal,
                fixture.RequestedCandidate,
                fixture.Paths,
                TestContext.Current.CancellationToken));

        // Assert: inventory validation precedes key recovery and database open.
        fixture.KeyRecoveryService.Verify(
            service => service.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Creates and owns an encrypted canonical test vault, its requested
    /// candidate manifest, recovery service and journal-derived paths.
    /// </summary>
    private sealed class TestFixture : IDisposable
    {
        private readonly string _temporaryRoot;

        private readonly Guid _operationId = Guid.NewGuid();
        private readonly Guid _requestedBackupId = Guid.NewGuid();
        private readonly Guid _previousBackupId = Guid.NewGuid();
        private readonly Guid _candidateDirectoryId = Guid.NewGuid();
        private readonly Guid _previousCandidateDirectoryId = Guid.NewGuid();

        private readonly Guid _documentKeyId = Guid.NewGuid();
        private readonly Guid _databaseKeyId = Guid.NewGuid();

        private readonly byte[] _documentKeyBytes;
        private readonly byte[] _databaseKeyBytes;

        private readonly byte[] _protectedDocumentKeyArtifact;
        private readonly byte[] _protectedDatabaseKeyArtifact;

        /// <summary>
        /// Initializes a migrated encrypted database and matching
        /// protected-key and manifest fixtures.
        /// </summary>
        public TestFixture()
        {
            SqliteProviderBootstrap.EnsureInitialized();

            _temporaryRoot =
                Path.Combine(
                    Path.GetTempPath(),
                    nameof(VaultRestorePostPromotionVerifierTests),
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
                    DataPaths.RootDirectory,
                    ".DeskVault-Restore");

            Directory.CreateDirectory(
                RestoreStagingRoot);

            _documentKeyBytes =
                RandomNumberGenerator.GetBytes(
                    EncryptionKeyMaterial.KeySizeBytes);

            _databaseKeyBytes =
                RandomNumberGenerator.GetBytes(
                    EncryptionKeyMaterial.KeySizeBytes);

            _protectedDocumentKeyArtifact =
                Encoding.UTF8.GetBytes(
                    "test protected document key artifact");

            _protectedDatabaseKeyArtifact =
                Encoding.UTF8.GetBytes(
                    "test protected database key artifact");

            DatabaseKeyService =
                new Mock<IDatabaseEncryptionKeyService>(
                    MockBehavior.Strict);

            DatabaseContextFactory =
                new EncryptedDeskVaultDbContextFactory(
                    DataPaths,
                    DatabaseKeyService.Object);

            DirectoryResolver =
                new CanonicalVaultDirectoryResolver(
                    DataPaths);

            PathResolver =
                new VaultRestoreOperationPathResolver(
                    DirectoryResolver);

            CreateEncryptedDatabaseAsync().GetAwaiter().GetResult();

            string databaseSha256 =
                ComputeSha256(
                    File.ReadAllBytes(
                        DataPaths.DatabasePath));

            File.WriteAllBytes(
                Path.Combine(
                    DataPaths.SecurityDirectory,
                    "master.key"),
                _protectedDocumentKeyArtifact);

            File.WriteAllBytes(
                Path.Combine(
                    DataPaths.SecurityDirectory,
                    "database.key"),
                _protectedDatabaseKeyArtifact);

            VaultIdentity =
                VaultBackupIdentity.Create(
                    _documentKeyId,
                    _databaseKeyId);

            Manifest =
                CreateManifest(
                    databaseSha256);

            Journal =
                CreateVerificationJournal(
                    databaseSha256);

            Paths =
                PathResolver.Resolve(Journal);

            Directory.CreateDirectory(
                Paths.RequestedCandidateDirectory);

            Directory.CreateDirectory(
                Path.Combine(
                    Paths.RequestedCandidateDirectory,
                    "Database"));

            Directory.CreateDirectory(
                Path.Combine(
                    Paths.RequestedCandidateDirectory,
                    "Documents"));

            Directory.CreateDirectory(
                Path.Combine(
                    Paths.RequestedCandidateDirectory,
                    "Security"));

            RequestedCandidate =
                new VaultRestoreCandidate(
                    Paths.RequestedCandidateDirectory,
                    Manifest,
                    databaseSha256);

            KeyRecoveryService =
                new Mock<IVaultKeyRecoveryService>(
                    MockBehavior.Strict);

            KeyRecoveryService
                .Setup(service => service.Recover(
                    It.IsAny<VaultBackupManifest>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<CancellationToken>()))
                .Returns(
                    (
                        VaultBackupManifest _,
                        ReadOnlyMemory<byte> _,
                        ReadOnlyMemory<byte> _,
                        CancellationToken _) =>
                        new VaultKeyRecoveryMaterial(
                            new EncryptionKeyMaterial(
                                [.. _documentKeyBytes],
                                _documentKeyId,
                                keyVersion: 1),
                            new EncryptionKeyMaterial(
                                [.. _databaseKeyBytes],
                                _databaseKeyId,
                                keyVersion: 1)));
        }

        /// <summary>
        /// Gets the canonical vault's data paths.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the candidate staging root.
        /// </summary>
        public string RestoreStagingRoot { get; }

        /// <summary>
        /// Gets the explicit-path encrypted database context factory.
        /// </summary>
        public EncryptedDeskVaultDbContextFactory DatabaseContextFactory { get; }

        /// <summary>
        /// Gets the strict normal database-key retrieval mock.
        /// </summary>
        public Mock<IDatabaseEncryptionKeyService> DatabaseKeyService { get; }

        /// <summary>
        /// Gets the recovery-only key service mock.
        /// </summary>
        public Mock<IVaultKeyRecoveryService> KeyRecoveryService { get; }

        /// <summary>
        /// Gets the canonical vault directory resolver.
        /// </summary>
        public CanonicalVaultDirectoryResolver DirectoryResolver { get; }

        /// <summary>
        /// Gets the restore operation path resolver.
        /// </summary>
        public VaultRestoreOperationPathResolver PathResolver { get; }

        /// <summary>
        /// Gets the requested candidate manifest.
        /// </summary>
        public VaultBackupManifest Manifest { get; }

        /// <summary>
        /// Gets the logical identity shared by the manifest and journal.
        /// </summary>
        public string VaultIdentity { get; }

        /// <summary>
        /// Gets the journal in the post-promotion verification phase.
        /// </summary>
        public VaultRestoreJournal Journal { get; }

        /// <summary>
        /// Gets the journal-derived operation paths.
        /// </summary>
        public VaultRestoreOperationPaths Paths { get; }

        /// <summary>
        /// Gets the requested candidate represented by the manifest.
        /// </summary>
        public VaultRestoreCandidate RequestedCandidate { get; }

        /// <summary>
        /// Creates a verifier with the fixture's controlled dependencies.
        /// </summary>
        /// <returns>
        /// The post-promotion verifier under test.
        /// </returns>
        public VaultRestorePostPromotionVerifier CreateVerifier()
        {
            return new VaultRestorePostPromotionVerifier(
                KeyRecoveryService.Object,
                DatabaseContextFactory);
        }

        /// <summary>
        /// Creates the current encrypted database schema using only
        /// the explicit candidate-style database key overload.
        /// </summary>
        private async Task CreateEncryptedDatabaseAsync()
        {
            await using DeskVaultDbContext dbContext =
                EncryptedDeskVaultDbContextFactory.CreateDbContext(
                    DataPaths.DatabasePath,
                    _databaseKeyBytes);

            await dbContext.Database.MigrateAsync(
                CancellationToken.None);
        }

        /// <summary>
        /// Creates a supported manifest for the encrypted database and
        /// both protected-key artifacts. The document inventory is empty.
        /// </summary>
        /// <param name="databaseSha256">
        /// The current encrypted database fingerprint.
        /// </param>
        /// <returns>
        /// The candidate manifest.
        /// </returns>
        private VaultBackupManifest CreateManifest(
            string databaseSha256)
        {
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
                            new FileInfo(DataPaths.DatabasePath).Length,

                        Sha256 =
                            databaseSha256
                    },

                    new()
                    {
                        Kind =
                            VaultBackupComponentKind.DocumentEncryptionKeyRecovery,

                        RelativePath =
                            VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,

                        SizeBytes =
                            _protectedDocumentKeyArtifact.LongLength,

                        Sha256 =
                            ComputeSha256(
                                _protectedDocumentKeyArtifact),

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
                            _protectedDatabaseKeyArtifact.LongLength,

                        Sha256 =
                            ComputeSha256(
                                _protectedDatabaseKeyArtifact),

                        KeyId =
                            _databaseKeyId,

                        KeyVersion =
                            1
                    }
                };

            return new VaultBackupManifest
            {
                FormatVersion =
                    VaultBackupManifest.CurrentFormatVersion,

                BackupId =
                    _requestedBackupId,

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
        }

        /// <summary>
        /// Creates a valid journal and advances it through the forward
        /// promotion phases to PostPromotionVerificationStarted.
        /// </summary>
        /// <param name="databaseSha256">
        /// The migrated requested candidate database fingerprint.
        /// </param>
        /// <returns>
        /// The journal at the verification phase.
        /// </returns>
        private VaultRestoreJournal CreateVerificationJournal(
            string databaseSha256)
        {
            VaultRestoreJournal journal =
                VaultRestoreJournal.Create(
                    _operationId,
                    _requestedBackupId,
                    _candidateDirectoryId,
                    _previousBackupId,
                    _previousCandidateDirectoryId,
                    VaultIdentity,
                    ComputeSha256(
                        Encoding.UTF8.GetBytes(
                            "previous canonical database")),
                    databaseSha256,
                    ComputeSha256(
                        Encoding.UTF8.GetBytes(
                            "previous migrated candidate database")),
                    DateTimeOffset.UtcNow);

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
                VaultRestoreJournalPhase.PostPromotionVerificationStarted
            ];

            foreach (VaultRestoreJournalPhase phase in phases)
            {
                DateTimeOffset updatedAtUtc =
                    DateTimeOffset.UtcNow;

                if (updatedAtUtc < journal.UpdatedAtUtc)
                {
                    updatedAtUtc =
                        journal.UpdatedAtUtc;
                }

                journal =
                    journal.TransitionTo(
                        phase,
                        updatedAtUtc);
            }

            return journal;
        }

        /// <summary>
        /// Calculates the uppercase hexadecimal SHA-256 digest of the supplied bytes.
        /// </summary>
        /// <param name="contents">
        /// The bytes to hash.
        /// </param>
        /// <returns>
        /// The uppercase hexadecimal digest.
        /// </returns>
        private static string ComputeSha256(
            byte[] contents)
        {
            return Convert.ToHexString(
                SHA256.HashData(contents));
        }

        /// <summary>
        /// Clears test-owned key buffers and removes the isolated test vault.
        /// </summary>
        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(
                _documentKeyBytes);

            CryptographicOperations.ZeroMemory(
                _databaseKeyBytes);

            CryptographicOperations.ZeroMemory(
                _protectedDocumentKeyArtifact);

            CryptographicOperations.ZeroMemory(
                _protectedDatabaseKeyArtifact);

            if (Directory.Exists(_temporaryRoot))
            {
                Directory.Delete(
                    _temporaryRoot,
                    recursive: true);
            }
        }
    }
}
