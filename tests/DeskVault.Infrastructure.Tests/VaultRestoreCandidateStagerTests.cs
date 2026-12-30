using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using DeskVault.Tests.ProcessHosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Moq;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies that restore candidate staging validates, copies, initializes
/// and authenticates a backup without modifying the canonical vault.
/// </summary>
public sealed class VaultRestoreCandidateStagerTests :
    IClassFixture<InfrastructureVaultSeedFixture>
{
    /// <summary>
    /// Provides the lazily generated immutable production seed shared by
    /// the seed-dependent candidate-staging test cases.
    /// </summary>
    private readonly InfrastructureVaultSeedFixture _seedFixture;

    /// <summary>
    /// Initializes the candidate-stager test class with its class-scoped seed.
    /// The seed itself remains lazy until a seed-dependent test requests it.
    /// </summary>
    /// <param name="seedFixture">The class-scoped production seed fixture.</param>
    public VaultRestoreCandidateStagerTests(
        InfrastructureVaultSeedFixture seedFixture)
    {
        ArgumentNullException.ThrowIfNull(seedFixture);
        _seedFixture = seedFixture;
    }

    private const string DocumentContent =
        "DeskVault restore candidate staging verification payload. " +
        "This plaintext must remain absent from the staged candidate files.";

    private static readonly string[] ExpectedCandidateDirectories =
    [
        "Database",
    "Documents",
    "Security"
    ];

    /// <summary>
    /// Verifies that a valid encrypted backup produces a fully staged candidate,
    /// that its encrypted artifacts are preserved, and that candidate staging
    /// neither modifies the canonical database nor persists document plaintext.
    /// </summary>
    [Fact]
    public async Task StageAsync_WhenBackupIsValid_CreatesVerifiedCandidateWithoutChangingCanonicalVault()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        string backupDirectory = fixture.SeededBackupDirectory;

        byte[] canonicalDatabaseBefore =
            await File.ReadAllBytesAsync(
                fixture.DataPaths.DatabasePath,
                TestContext.Current.CancellationToken);

        byte[] serializedManifest =
            await File.ReadAllBytesAsync(
                Path.Combine(
                    backupDirectory,
                    VaultBackupStagedSetValidator.ManifestFileName),
                TestContext.Current.CancellationToken);

        VaultBackupManifest sourceManifest =
            await VaultBackupStagedSetValidator.ValidateAsync(
                backupDirectory,
                serializedManifest,
                TestContext.Current.CancellationToken);

        // Act
        VaultRestoreCandidate candidate =
            await fixture.Services
                .GetRequiredService<VaultRestoreCandidateStager>()
                .StageAsync(
                    backupDirectory,
                    TestContext.Current.CancellationToken);

        // Assert: candidate database fingerprint
        // Verify that the stager retained the fingerprint of the
        // migrated database it returned.
        Assert.Equal(
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                candidate.DatabasePath,
                TestContext.Current.CancellationToken),
            candidate.DatabaseSha256);

        // Assert: the candidate is isolated beneath the restore staging root.
        string expectedRestoreRoot =
            Path.Combine(
                fixture.DataPaths.RootDirectory,
                ".DeskVault-Restore");

        Assert.StartsWith(
            expectedRestoreRoot + Path.DirectorySeparatorChar,
            candidate.CandidateDirectory,
            StringComparison.OrdinalIgnoreCase);

        Assert.True(
            File.Exists(candidate.DatabasePath));

        Assert.True(
            Directory.Exists(candidate.DocumentsDirectory));

        Assert.True(
            Directory.Exists(candidate.SecurityDirectory));

        Assert.Equal(
            sourceManifest.BackupId,
            candidate.Manifest.BackupId);

        Assert.Equal(
            sourceManifest.VaultIdentity,
            candidate.Manifest.VaultIdentity);

        Assert.NotEqual(
            Path.GetFullPath(fixture.DataPaths.DatabasePath),
            Path.GetFullPath(candidate.DatabasePath));

        string candidateOwnershipRecordPath =
            Path.Combine(
                candidate.CandidateDirectory,
                VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName);

        Assert.False(
            File.Exists(candidateOwnershipRecordPath));

        // The candidate inventory must contain only the manifest and the
        // components declared by that manifest, with no extra entries.
        string[] expectedFiles =
            [
                VaultBackupStagedSetValidator.ManifestFileName,
                .. sourceManifest.Components.Select(
                    component => component.RelativePath)
            ];

        string[] actualFiles =
            [.. Directory.EnumerateFiles(
                    candidate.CandidateDirectory,
                    "*",
                    SearchOption.AllDirectories)
                .Select(
                    filePath => NormalizeRelativePath(
                        candidate.CandidateDirectory,
                        filePath))
                .OrderBy(
                    relativePath => relativePath,
                    StringComparer.Ordinal)];

        Assert.Equal(
            expectedFiles.OrderBy(
                relativePath => relativePath,
                StringComparer.Ordinal),
            actualFiles);

        string[] actualDirectories =
            [.. Directory.EnumerateDirectories(
                    candidate.CandidateDirectory,
                    "*",
                    SearchOption.AllDirectories)
                .Select(
                    directoryPath => NormalizeRelativePath(
                        candidate.CandidateDirectory,
                        directoryPath))
                .OrderBy(
                    relativePath => relativePath,
                    StringComparer.Ordinal)];

        Assert.Equal(
            ExpectedCandidateDirectories,
            actualDirectories);

        // Encrypted document and protected-key artifacts must be copied
        // byte-for-byte. Database bytes are expected to be initialized/migrated.
        foreach (VaultBackupComponentDescriptor component
                 in sourceManifest.Components.Where(
                     component =>
                         component.Kind != VaultBackupComponentKind.DatabaseSnapshot))
        {
            string sourcePath =
                Path.Combine(
                    backupDirectory,
                    component.RelativePath.Replace(
                        '/',
                        Path.DirectorySeparatorChar));

            string candidatePath =
                Path.Combine(
                    candidate.CandidateDirectory,
                    component.RelativePath.Replace(
                        '/',
                        Path.DirectorySeparatorChar));

            byte[] sourceBytes =
                await File.ReadAllBytesAsync(
                    sourcePath,
                    TestContext.Current.CancellationToken);

            byte[] candidateBytes =
                await File.ReadAllBytesAsync(
                    candidatePath,
                    TestContext.Current.CancellationToken);

            Assert.Equal(
                sourceBytes,
                candidateBytes);
        }

        // The SQLCipher database must not have the plaintext SQLite file header.
        byte[] candidateDatabaseBytes =
            await File.ReadAllBytesAsync(
                candidate.DatabasePath,
                TestContext.Current.CancellationToken);

        Assert.False(
            candidateDatabaseBytes.AsSpan().StartsWith("SQLite format 3"u8));

        // Document decryption and plaintext-hash comparison happen inside the
        // stager. No complete plaintext document may be present in candidate files.
        byte[] plaintextMarker =
            Encoding.UTF8.GetBytes(DocumentContent);

        foreach (string candidateFile in Directory.EnumerateFiles(
                     candidate.CandidateDirectory,
                     "*",
                     SearchOption.AllDirectories))
        {
            byte[] fileBytes =
                await File.ReadAllBytesAsync(
                    candidateFile,
                    TestContext.Current.CancellationToken);

            Assert.False(
                ContainsSequence(fileBytes, plaintextMarker),
                $"Plaintext document content was found in candidate file '{candidateFile}'.");
        }

        // Candidate initialization must not change the authoritative database.
        byte[] canonicalDatabaseAfter =
            await File.ReadAllBytesAsync(
                fixture.DataPaths.DatabasePath,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            canonicalDatabaseBefore,
            canonicalDatabaseAfter);
    }

    /// <summary>
    /// Verifies that selecting the manifest file of a legacy backup stages
    /// the complete backup through the existing directory validation path.
    /// </summary>
    [Fact]
    public async Task StageAsync_WhenLegacyManifestFileIsSelected_StagesContainingBackupDirectory()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        string backupDirectory = fixture.SeededBackupDirectory;

        string manifestPath =
            Path.Combine(
                backupDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        VaultRestoreCandidateStager stager =
            fixture.Services.GetRequiredService<VaultRestoreCandidateStager>();

        byte[] canonicalDatabaseBefore =
            await File.ReadAllBytesAsync(
                fixture.DataPaths.DatabasePath,
                cancellationToken);

        // Act
        VaultRestoreCandidate candidate =
            await stager.StageAsync(
                manifestPath,
                cancellationToken);

        try
        {
            // Assert
            Assert.True(File.Exists(candidate.DatabasePath));
            Assert.True(Directory.Exists(candidate.DocumentsDirectory));
            Assert.True(Directory.Exists(candidate.SecurityDirectory));
            Assert.True(Directory.Exists(backupDirectory));

            byte[] canonicalDatabaseAfter =
                await File.ReadAllBytesAsync(
                    fixture.DataPaths.DatabasePath,
                    cancellationToken);

            Assert.Equal(
                canonicalDatabaseBefore,
                canonicalDatabaseAfter);
        }
        finally
        {
            Assert.True(stager.TryDiscard(candidate));
        }
    }

    /// <summary>
    /// Verifies that a completed single-file package enters the existing
    /// restore candidate workflow without changing the canonical vault or
    /// invalidating the legacy directory-backed backup.
    /// </summary>
    [Fact]
    public async Task StageAsync_WhenPackageIsValid_CreatesVerifiedCandidateAndPreservesLegacyBackup()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        string backupDirectory = fixture.SeededBackupDirectory;

        string sourceManifestPath =
            Path.Combine(
                backupDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        byte[] serializedSourceManifest =
            await File.ReadAllBytesAsync(
                sourceManifestPath,
                cancellationToken);

        VaultBackupManifest sourceManifest =
            await VaultBackupStagedSetValidator.ValidateAsync(
                backupDirectory,
                serializedSourceManifest,
                cancellationToken);

        VaultBackupSet backupSet =
            await VaultBackupStagedSetValidator.ValidateSetAsync(
                backupDirectory,
                serializedSourceManifest,
                cancellationToken);

        string packagePath =
            Path.Combine(
                fixture.SourceDirectory,
                $"restore-candidate-stager-test{VaultBackupPackageFormat.PackageFileExtension}");

        _ = await VaultBackupPackageWriter.WriteAsync(
            backupSet,
            packagePath,
            cancellationToken: cancellationToken);

        byte[] canonicalDatabaseBefore =
            await File.ReadAllBytesAsync(
                fixture.DataPaths.DatabasePath,
                cancellationToken: cancellationToken);

        VaultRestoreCandidateStager stager =
            fixture.Services.GetRequiredService<VaultRestoreCandidateStager>();

        // Act
        VaultRestoreCandidate candidate =
            await stager.StageAsync(
                packagePath,
                cancellationToken: cancellationToken);

        try
        {
            // Assert: identity and candidate boundary.
            Assert.Equal(
                sourceManifest.BackupId,
                candidate.Manifest.BackupId);

            Assert.Equal(
                sourceManifest.VaultIdentity,
                candidate.Manifest.VaultIdentity);

            Assert.True(
                File.Exists(candidate.DatabasePath));

            Assert.True(
                Directory.Exists(candidate.DocumentsDirectory));

            Assert.True(
                Directory.Exists(candidate.SecurityDirectory));

            Assert.Equal(
                await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                    candidate.DatabasePath,
                    cancellationToken),
                candidate.DatabaseSha256);

            // Encrypted documents and protected-key components must remain
            // byte-for-byte identical when staged from the package.
            foreach (VaultBackupComponentDescriptor component
                     in sourceManifest.Components.Where(
                         component =>
                             component.Kind != VaultBackupComponentKind.DatabaseSnapshot))
            {
                string sourceComponentPath =
                    Path.Combine(
                        backupDirectory,
                        component.RelativePath.Replace(
                            '/',
                            Path.DirectorySeparatorChar));

                string candidateComponentPath =
                    Path.Combine(
                        candidate.CandidateDirectory,
                        component.RelativePath.Replace(
                            '/',
                            Path.DirectorySeparatorChar));

                byte[] sourceComponentBytes =
                    await File.ReadAllBytesAsync(
                        sourceComponentPath,
                        cancellationToken);

                byte[] candidateComponentBytes =
                    await File.ReadAllBytesAsync(
                        candidateComponentPath,
                        cancellationToken);

                Assert.Equal(
                    sourceComponentBytes,
                    candidateComponentBytes);
            }

            // Candidate initialization must not change the authoritative database.
            byte[] canonicalDatabaseAfter =
                await File.ReadAllBytesAsync(
                    fixture.DataPaths.DatabasePath,
                    cancellationToken);

            Assert.Equal(
                canonicalDatabaseBefore,
                canonicalDatabaseAfter);

            // Both the package and the legacy backup must remain available.
            Assert.True(
                File.Exists(packagePath));

            Assert.True(
                Directory.Exists(backupDirectory));
        }
        finally
        {
            Assert.True(
                stager.TryDiscard(candidate));
        }
    }

    /// <summary>
    /// Verifies that a package with a readable but unsupported recovery target
    /// receives the dedicated restore failure before candidate creation.
    /// </summary>
    [Fact]
    public async Task StageAsync_WhenPackageRecoveryTargetIsUnsupported_ThrowsTypedFailureBeforeCreatingCandidate()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        string backupDirectory = fixture.SeededBackupDirectory;

        string sourceManifestPath =
            Path.Combine(
                backupDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        byte[] serializedSourceManifest =
            await File.ReadAllBytesAsync(
                sourceManifestPath,
                cancellationToken);

        VaultBackupSet backupSet =
            await VaultBackupStagedSetValidator.ValidateSetAsync(
                backupDirectory,
                serializedSourceManifest,
                cancellationToken);

        string packagePath =
            Path.Combine(
                fixture.SourceDirectory,
                $"unsupported-recovery-target{VaultBackupPackageFormat.PackageFileExtension}");

        _ = await VaultBackupPackageWriter.WriteAsync(
            backupSet,
            packagePath,
            cancellationToken: cancellationToken);

        string originalManifest =
            Encoding.UTF8.GetString(serializedSourceManifest);

        const string supportedRecoveryTarget =
            "\"recoveryTarget\": \"originalWindowsDpapiCurrentUser\"";

        const string unsupportedRecoveryTarget =
            "\"recoveryTarget\": \"futureWindowsRecovery\"";

        Assert.Contains(
            supportedRecoveryTarget,
            originalManifest,
            StringComparison.Ordinal);

        string modifiedManifest =
            originalManifest.Replace(
                supportedRecoveryTarget,
                unsupportedRecoveryTarget,
                StringComparison.Ordinal);

        Assert.NotEqual(
            originalManifest,
            modifiedManifest);

        await ReplacePackageEntryAsync(
            packagePath,
            VaultBackupPackageFormat.ManifestEntryName,
            Encoding.UTF8.GetBytes(modifiedManifest),
            cancellationToken);

        string restoreStagingRoot =
            Path.Combine(
                fixture.DataPaths.RootDirectory,
                ".DeskVault-Restore");

        Assert.False(
            Directory.Exists(restoreStagingRoot));

        VaultRestoreCandidateStager stager =
            fixture.Services.GetRequiredService<VaultRestoreCandidateStager>();

        Guid candidateId = Guid.NewGuid();

        // Act
        await Assert.ThrowsAsync<UnsupportedVaultBackupRecoveryTargetException>(
            () => stager.StageAsync(
                packagePath,
                candidateId,
                cancellationToken));

        // Assert
        Assert.False(
            Directory.Exists(restoreStagingRoot));

        Assert.False(
            Directory.Exists(
                Path.Combine(
                    restoreStagingRoot,
                    candidateId.ToString("N"))));

        Assert.True(
            File.Exists(packagePath));
    }

    /// <summary>
    /// Verifies that a package component whose contents no longer match its
    /// manifest digest is rejected before a restore candidate is created.
    /// </summary>
    [Fact]
    public async Task StageAsync_WhenPackageComponentIsTampered_RejectsBeforeCreatingCandidate()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        string backupDirectory = fixture.SeededBackupDirectory;

        string sourceManifestPath =
            Path.Combine(
                backupDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        byte[] serializedSourceManifest =
            await File.ReadAllBytesAsync(
                sourceManifestPath,
                cancellationToken);

        VaultBackupManifest sourceManifest =
            await VaultBackupStagedSetValidator.ValidateAsync(
                backupDirectory,
                serializedSourceManifest,
                cancellationToken);

        VaultBackupSet backupSet =
            await VaultBackupStagedSetValidator.ValidateSetAsync(
                backupDirectory,
                serializedSourceManifest,
                cancellationToken);

        string packagePath =
            Path.Combine(
                fixture.SourceDirectory,
                $"tampered-component{VaultBackupPackageFormat.PackageFileExtension}");

        _ = await VaultBackupPackageWriter.WriteAsync(
            backupSet,
            packagePath,
            cancellationToken: cancellationToken);

        VaultBackupComponentDescriptor component =
            sourceManifest.Components.First(
                item =>
                    item.Kind != VaultBackupComponentKind.DatabaseSnapshot);

        string sourceComponentPath =
            Path.Combine(
                backupDirectory,
                component.RelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar));

        byte[] tamperedComponentBytes =
            await File.ReadAllBytesAsync(
                sourceComponentPath,
                cancellationToken);

        Assert.NotEmpty(
            tamperedComponentBytes);

        // Preserve the declared component size but invalidate its SHA-256 digest.
        tamperedComponentBytes[0] ^= 0x01;

        await ReplacePackageEntryAsync(
            packagePath,
            component.RelativePath,
            tamperedComponentBytes,
            cancellationToken);

        string restoreStagingRoot =
            Path.Combine(
                fixture.DataPaths.RootDirectory,
                ".DeskVault-Restore");

        Assert.False(
            Directory.Exists(restoreStagingRoot));

        VaultRestoreCandidateStager stager =
            fixture.Services.GetRequiredService<VaultRestoreCandidateStager>();

        Guid candidateId = Guid.NewGuid();

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => stager.StageAsync(
                packagePath,
                candidateId,
                cancellationToken));

        // Assert
        Assert.False(
            Directory.Exists(restoreStagingRoot));

        Assert.False(
            Directory.Exists(
                Path.Combine(
                    restoreStagingRoot,
                    candidateId.ToString("N"))));

        Assert.True(
            File.Exists(packagePath));
    }

    /// <summary>
    /// Verifies that a readable but unsupported recovery-target declaration
    /// receives its dedicated failure classification before candidate creation.
    /// </summary>
    [Fact]
    public async Task StageAsync_WhenRecoveryTargetIsUnsupported_ThrowsTypedFailureBeforeCreatingCandidate()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        string backupDirectory = fixture.SeededBackupDirectory;

        string manifestPath =
            Path.Combine(
                backupDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        string originalManifest =
            await File.ReadAllTextAsync(
                manifestPath,
                cancellationToken);

        const string supportedRecoveryTarget =
            "\"recoveryTarget\": \"originalWindowsDpapiCurrentUser\"";

        const string unsupportedRecoveryTarget =
            "\"recoveryTarget\": \"futureWindowsRecovery\"";

        Assert.Contains(
            supportedRecoveryTarget,
            originalManifest,
            StringComparison.Ordinal);

        string modifiedManifest =
            originalManifest.Replace(
                supportedRecoveryTarget,
                unsupportedRecoveryTarget,
                StringComparison.Ordinal);

        Assert.NotEqual(
            originalManifest,
            modifiedManifest);

        await File.WriteAllTextAsync(
            manifestPath,
            modifiedManifest,
            cancellationToken);

        string restoreStagingRoot =
            Path.Combine(
                fixture.DataPaths.RootDirectory,
                ".DeskVault-Restore");

        Assert.False(
            Directory.Exists(restoreStagingRoot));

        VaultRestoreCandidateStager stager =
            fixture.Services.GetRequiredService<VaultRestoreCandidateStager>();

        // Act
        await Assert.ThrowsAsync<UnsupportedVaultBackupRecoveryTargetException>(
            () => stager.StageAsync(
                backupDirectory,
                Guid.NewGuid(),
                cancellationToken));

        // Assert
        Assert.False(
            Directory.Exists(restoreStagingRoot));
    }

    /// <summary>
    /// Verifies that a component whose contents no longer match its manifest
    /// digest is rejected before a restore candidate directory is created.
    /// </summary>
    [Fact]
    public async Task StageAsync_WhenBackupComponentIsTampered_RejectsBeforeCreatingCandidate()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        string backupDirectory = fixture.SeededBackupDirectory;

        string documentArtifactPath =
            Assert.Single(
                Directory.EnumerateFiles(
                    Path.Combine(backupDirectory, "Documents"),
                    "*",
                    SearchOption.TopDirectoryOnly));

        byte[] tamperedArtifact =
            await File.ReadAllBytesAsync(
                documentArtifactPath,
                TestContext.Current.CancellationToken);

        Assert.NotEmpty(tamperedArtifact);

        tamperedArtifact[0] ^= 0x01;

        await File.WriteAllBytesAsync(
            documentArtifactPath,
            tamperedArtifact,
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Services
                .GetRequiredService<VaultRestoreCandidateStager>()
                .StageAsync(
                    backupDirectory,
                    TestContext.Current.CancellationToken));

        // Assert: source validation precedes creation of the shared restore root.
        Assert.False(
            Directory.Exists(
                Path.Combine(
                    fixture.DataPaths.RootDirectory,
                    ".DeskVault-Restore")));
    }

    /// <summary>
    /// Verifies that unexpected files in a backup set are rejected by the
    /// exact-inventory validator before candidate staging begins.
    /// </summary>
    [Fact]
    public async Task StageAsync_WhenBackupContainsUnexpectedFile_RejectsBeforeCreatingCandidate()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        string backupDirectory = fixture.SeededBackupDirectory;

        string unexpectedFilePath =
            Path.Combine(
                backupDirectory,
                "unexpected.txt");

        await File.WriteAllTextAsync(
            unexpectedFilePath,
            "This file is not declared by the backup manifest.",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Services
                .GetRequiredService<VaultRestoreCandidateStager>()
                .StageAsync(
                    backupDirectory,
                    TestContext.Current.CancellationToken));

        // Assert
        Assert.False(
            Directory.Exists(
                Path.Combine(
                    fixture.DataPaths.RootDirectory,
                    ".DeskVault-Restore")));
    }

    /// <summary>
    /// Verifies that a failure during recovered-key processing clears both
    /// protected-artifact buffers and removes only the candidate directory
    /// created by the failed staging operation.
    /// </summary>
    [Fact]
    public async Task StageAsync_WhenKeyRecoveryFails_ClearsProtectedBuffersAndRemovesOwnedCandidate()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        string backupDirectory = fixture.SeededBackupDirectory;

        ReadOnlyMemory<byte> observedDocumentKeyArtifact =
            ReadOnlyMemory<byte>.Empty;

        ReadOnlyMemory<byte> observedDatabaseKeyArtifact =
            ReadOnlyMemory<byte>.Empty;

        Mock<IVaultKeyRecoveryService> keyRecoveryService =
            new(MockBehavior.Strict);

        keyRecoveryService
            .Setup(service => service.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()))
            .Callback<
                VaultBackupManifest,
                ReadOnlyMemory<byte>,
                ReadOnlyMemory<byte>,
                CancellationToken>(
                (_, documentKeyArtifact, databaseKeyArtifact, _) =>
                {
                    observedDocumentKeyArtifact = documentKeyArtifact;
                    observedDatabaseKeyArtifact = databaseKeyArtifact;
                })
            .Throws(
                new CryptographicException(
                    "The test recovery service deliberately rejects the protected key artifacts."));

        VaultRestoreCandidateStager stager =
            CreateStager(
                fixture,
                keyRecoveryService.Object);

        string restoreStagingRoot =
            Path.Combine(
                fixture.DataPaths.RootDirectory,
                ".DeskVault-Restore");

        byte[] canonicalDatabaseBefore =
            await File.ReadAllBytesAsync(
                fixture.DataPaths.DatabasePath,
                TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<CryptographicException>(
            () => stager.StageAsync(
                backupDirectory,
                TestContext.Current.CancellationToken));

        // Assert: the recovery service received both buffers, and the stager
        // cleared the original arrays after the recovery call failed.
        Assert.NotEmpty(
            observedDocumentKeyArtifact.ToArray());

        Assert.NotEmpty(
            observedDatabaseKeyArtifact.ToArray());

        Assert.All(
            observedDocumentKeyArtifact.ToArray(),
            value => Assert.Equal((byte)0, value));

        Assert.All(
            observedDatabaseKeyArtifact.ToArray(),
            value => Assert.Equal((byte)0, value));

        keyRecoveryService.Verify(
            service => service.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        // The shared restore parent may remain, but the failed operation's
        // candidate directory and files must have been removed.
        Assert.False(
            Directory.Exists(restoreStagingRoot));

        byte[] canonicalDatabaseAfter =
            await File.ReadAllBytesAsync(
                fixture.DataPaths.DatabasePath,
                TestContext.Current.CancellationToken);

        Assert.Equal(
            canonicalDatabaseBefore,
            canonicalDatabaseAfter);
    }

    /// <summary>
    /// Verifies that cancellation immediately after successful key recovery
    /// disposes both recovered keys, clears the protected input buffers and
    /// removes the candidate directory created by the interrupted operation.
    /// </summary>
    [Fact]
    public async Task StageAsync_WhenCancelledAfterKeyRecovery_ClearsKeyMaterialAndRemovesOwnedCandidate()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        string backupDirectory = fixture.SeededBackupDirectory;

        using var cancellationTokenSource =
            new CancellationTokenSource();

        IVaultKeyRecoveryService actualRecoveryService =
            fixture.Services.GetRequiredService<IVaultKeyRecoveryService>();

        ReadOnlyMemory<byte> observedDocumentKeyArtifact =
            ReadOnlyMemory<byte>.Empty;

        ReadOnlyMemory<byte> observedDatabaseKeyArtifact =
            ReadOnlyMemory<byte>.Empty;

        EncryptionKeyMaterial? observedDocumentKey = null;
        EncryptionKeyMaterial? observedDatabaseKey = null;

        Mock<IVaultKeyRecoveryService> keyRecoveryService =
            new(MockBehavior.Strict);

        keyRecoveryService
            .Setup(service => service.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()))
            .Returns((
                VaultBackupManifest manifest,
                ReadOnlyMemory<byte> documentKeyArtifact,
                ReadOnlyMemory<byte> databaseKeyArtifact,
                CancellationToken cancellationToken) =>
            {
                observedDocumentKeyArtifact = documentKeyArtifact;
                observedDatabaseKeyArtifact = databaseKeyArtifact;

                VaultKeyRecoveryMaterial recoveredKeys =
                    actualRecoveryService.Recover(
                        manifest,
                        documentKeyArtifact,
                        databaseKeyArtifact,
                        cancellationToken);

                observedDocumentKey =
                    recoveredKeys.DocumentKey;

                observedDatabaseKey =
                    recoveredKeys.DatabaseKey;

                // Cause the stager's next cancellation boundary to run after
                // it owns the recovery result and before candidate DB migration.
                cancellationTokenSource.Cancel();

                return recoveredKeys;
            });

        VaultRestoreCandidateStager stager =
            CreateStager(
                fixture,
                keyRecoveryService.Object);

        string restoreStagingRoot =
            Path.Combine(
                fixture.DataPaths.RootDirectory,
                ".DeskVault-Restore");

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => stager.StageAsync(
                backupDirectory,
                cancellationTokenSource.Token));

        // Assert: successful recovery material must have been disposed by the
        // stager, and the protected source buffers must have been cleared.
        Assert.NotNull(observedDocumentKey);
        Assert.NotNull(observedDatabaseKey);

        Assert.All(
            observedDocumentKey!.KeyBytes,
            value => Assert.Equal((byte)0, value));

        Assert.All(
            observedDatabaseKey!.KeyBytes,
            value => Assert.Equal((byte)0, value));

        Assert.NotEmpty(
            observedDocumentKeyArtifact.ToArray());

        Assert.NotEmpty(
            observedDatabaseKeyArtifact.ToArray());

        Assert.All(
            observedDocumentKeyArtifact.ToArray(),
            value => Assert.Equal((byte)0, value));

        Assert.All(
            observedDatabaseKeyArtifact.ToArray(),
            value => Assert.Equal((byte)0, value));

        Assert.False(
            Directory.Exists(restoreStagingRoot));

        keyRecoveryService.Verify(
            service => service.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a backup source nested within the canonical vault is
    /// rejected instead of being treated as an independent restore source.
    /// </summary>
    [Fact]
    public async Task StageAsync_WhenBackupSourceIsInsideCanonicalVault_RejectsSource()
    {
        // Arrange
        await using var fixture =
            new RestoreCandidateStagerTestFixture();

        string nestedBackupDirectory =
            Path.Combine(
                fixture.DataPaths.RootDirectory,
                "Backups",
                "NestedBackup");

        Directory.CreateDirectory(
            nestedBackupDirectory);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Services
                .GetRequiredService<VaultRestoreCandidateStager>()
                .StageAsync(
                    nestedBackupDirectory,
                    TestContext.Current.CancellationToken));

        // Assert
        Assert.False(
            Directory.Exists(
                Path.Combine(
                    fixture.DataPaths.RootDirectory,
                    ".DeskVault-Restore")));
    }

    /// <summary>
    /// Verifies that cancellation requested before staging prevents all
    /// source inspection and candidate filesystem changes.
    /// </summary>
    [Fact]
    public async Task StageAsync_WhenAlreadyCancelled_DoesNotCreateRestoreStagingEntries()
    {
        // Arrange
        await using var fixture =
            new RestoreCandidateStagerTestFixture();

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => fixture.Services
                .GetRequiredService<VaultRestoreCandidateStager>()
                .StageAsync(
                    fixture.BackupDestinationDirectory,
                    cancellationTokenSource.Token));

        // Assert
        Assert.False(
            Directory.Exists(
                Path.Combine(
                    fixture.DataPaths.RootDirectory,
                    ".DeskVault-Restore")));
    }

    /// <summary>
    /// Verifies that a successfully transferred candidate can be discarded
    /// using its exact staging ownership and that its exclusively created
    /// empty shared parent is removed.
    /// </summary>
    [Fact]
    public async Task TryDiscard_WhenCandidateWasStaged_RemovesOwnedCandidateAndCreatedEmptyRoot()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        string backupDirectory = fixture.SeededBackupDirectory;

        VaultRestoreCandidateStager stager =
            fixture.Services.GetRequiredService<VaultRestoreCandidateStager>();

        VaultRestoreCandidate candidate =
            await stager.StageAsync(
                backupDirectory,
                TestContext.Current.CancellationToken);

        string restoreStagingRoot =
            Path.Combine(
                fixture.DataPaths.RootDirectory,
                ".DeskVault-Restore");

        Assert.True(Directory.Exists(candidate.CandidateDirectory));
        Assert.True(Directory.Exists(restoreStagingRoot));

        // Act
        bool discarded =
            stager.TryDiscard(candidate);

        // Assert
        Assert.True(discarded);
        Assert.False(Directory.Exists(candidate.CandidateDirectory));
        Assert.False(Directory.Exists(restoreStagingRoot));

        // Discarding a candidate must not alter its published source backup.
        Assert.True(Directory.Exists(backupDirectory));
        Assert.True(File.Exists(
            Path.Combine(
                backupDirectory,
                VaultBackupStagedSetValidator.ManifestFileName)));
    }

    /// <summary>
    /// Verifies that a pre-existing shared staging parent is not removed
    /// when candidate cleanup succeeds.
    /// </summary>
    [Fact]
    public async Task TryDiscard_WhenSharedRootPredatesCandidate_LeavesSharedRootInPlace()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        string restoreStagingRoot =
            Path.Combine(
                fixture.DataPaths.RootDirectory,
                ".DeskVault-Restore");

        Directory.CreateDirectory(restoreStagingRoot);

        string backupDirectory = fixture.SeededBackupDirectory;

        VaultRestoreCandidateStager stager =
            fixture.Services.GetRequiredService<VaultRestoreCandidateStager>();

        VaultRestoreCandidate candidate =
            await stager.StageAsync(
                backupDirectory,
                TestContext.Current.CancellationToken);

        // Act
        bool discarded =
            stager.TryDiscard(candidate);

        // Assert
        Assert.True(discarded);
        Assert.False(Directory.Exists(candidate.CandidateDirectory));
        Assert.True(Directory.Exists(restoreStagingRoot));
        Assert.Empty(Directory.EnumerateFileSystemEntries(restoreStagingRoot));
    }

    /// <summary>
    /// Verifies that an unexpected entry prevents complete candidate removal
    /// and is never recursively deleted by candidate cleanup.
    /// </summary>
    [Fact]
    public async Task TryDiscard_WhenCandidateContainsUnexpectedEntry_LeavesUnexpectedEntryUntouched()
    {
        // Arrange
        await using var fixture =
            await RestoreCandidateStagerTestFixture.CreateSeededAsync(
                _seedFixture,
                TestContext.Current.CancellationToken);

        string backupDirectory = fixture.SeededBackupDirectory;

        VaultRestoreCandidateStager stager =
            fixture.Services.GetRequiredService<VaultRestoreCandidateStager>();

        VaultRestoreCandidate candidate =
            await stager.StageAsync(
                backupDirectory,
                TestContext.Current.CancellationToken);

        string unexpectedFilePath =
            Path.Combine(
                candidate.CandidateDirectory,
                "unexpected-cleanup-entry.txt");

        await File.WriteAllTextAsync(
            unexpectedFilePath,
            "This entry was not created by candidate staging.",
            TestContext.Current.CancellationToken);

        // Act
        bool discarded =
            stager.TryDiscard(candidate);

        // Assert
        Assert.False(discarded);
        Assert.True(Directory.Exists(candidate.CandidateDirectory));
        Assert.True(File.Exists(unexpectedFilePath));
        Assert.Equal(
            "This entry was not created by candidate staging.",
            await File.ReadAllTextAsync(
                unexpectedFilePath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Creates a stager using the fixture's real filesystem, database and
    /// logging dependencies with the supplied recovery capability.
    /// </summary>
    private static VaultRestoreCandidateStager CreateStager(
        RestoreCandidateStagerTestFixture fixture,
        IVaultKeyRecoveryService keyRecoveryService)
    {
        ArgumentNullException.ThrowIfNull(fixture);
        ArgumentNullException.ThrowIfNull(keyRecoveryService);

        return new VaultRestoreCandidateStager(
            fixture.Services.GetRequiredService<CanonicalVaultDirectoryResolver>(),
            keyRecoveryService,
            fixture.Services.GetRequiredService<CandidateVaultDatabaseInitializer>(),
            fixture.Services.GetRequiredService<EncryptedDeskVaultDbContextFactory>(),
            fixture.Services.GetRequiredService<ILogger<DocumentEncryptionService>>(),
            fixture.Services.GetRequiredService<ILogger<VaultRestoreCandidateStager>>());
    }

    /// <summary>
    /// Normalizes a filesystem path relative to a candidate root to the
    /// forward-slash representation used by backup manifest component paths.
    /// </summary>
    private static string NormalizeRelativePath(
        string rootDirectory,
        string path)
    {
        return Path.GetRelativePath(
                rootDirectory,
                path)
            .Replace(
                Path.DirectorySeparatorChar,
                '/');
    }

    /// <summary>
    /// Determines whether a byte sequence occurs within another byte sequence.
    /// </summary>
    private static bool ContainsSequence(
        byte[] source,
        byte[] value)
    {
        if (value.Length == 0)
        {
            return true;
        }

        if (value.Length > source.Length)
        {
            return false;
        }

        for (int offset = 0;
             offset <= source.Length - value.Length;
             offset++)
        {
            if (source.AsSpan(
                    offset,
                    value.Length)
                .SequenceEqual(value))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// Replaces one entry inside an authenticated package and reseals it for restore integration tests.
    /// </summary>
    /// <param name="packagePath">The package file to update.</param>
    /// <param name="entryName">The exact archive entry name to replace.</param>
    /// <param name="replacementBytes">The replacement uncompressed entry bytes.</param>
    /// <param name="cancellationToken">The token used to cancel the replacement write.</param>
    private static async Task ReplacePackageEntryAsync(
        string packagePath,
        string entryName,
        byte[] replacementBytes,
        CancellationToken cancellationToken)
    {
        await VaultBackupPackageTestMutator.ReplaceEntryAsync(
            packagePath,
            entryName,
            replacementBytes,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Owns one independently copied canonical vault, backup directory,
    /// temporary source directory, and authenticated production service provider.
    /// </summary>
    private sealed class RestoreCandidateStagerTestFixture : IAsyncDisposable
    {
        /// <summary>
        /// Owns this test's complete filesystem lifecycle and cleanup boundary.
        /// </summary>
        private readonly TemporaryTestWorkspace _workspace;

        /// <summary>
        /// Owns the independent Application and Infrastructure services for this test.
        /// </summary>
        private readonly ServiceProvider _serviceProvider;

        /// <summary>
        /// References the immutable class seed only for post-test integrity verification.
        /// </summary>
        private readonly InfrastructureVaultSeedFixture? _seedFixture;

        /// <summary>
        /// Synchronizes the single service-provider disposal attempt.
        /// </summary>
        private readonly Lock _serviceProviderDisposalSync = new();

        /// <summary>
        /// Retains the original provider-disposal task, including a faulted result.
        /// </summary>
        private Task? _serviceProviderDisposalTask;

        /// <summary>
        /// Initializes an independent per-test filesystem and production provider.
        /// A null seed creates an empty vault for the two existing non-seed tests.
        /// A non-null seed is copied into this workspace before provider creation.
        /// </summary>
        /// <param name="workspace">The unique workspace owned by this test.</param>
        /// <param name="seedFixture">The immutable class seed, or null for independent setup.</param>
        private RestoreCandidateStagerTestFixture(
            TemporaryTestWorkspace workspace,
            InfrastructureVaultSeedFixture? seedFixture)
        {
            ArgumentNullException.ThrowIfNull(workspace);

            _workspace = workspace;
            _seedFixture = seedFixture;

            RootDirectory =
                Path.Combine(
                    _workspace.RootDirectory,
                    "Vault");

            BackupDestinationDirectory =
                Path.Combine(
                    _workspace.RootDirectory,
                    "Backups");

            SourceDirectory =
                Path.Combine(
                    _workspace.RootDirectory,
                    "Source");

            Directory.CreateDirectory(BackupDestinationDirectory);
            Directory.CreateDirectory(SourceDirectory);

            if (seedFixture is null)
            {
                // The two non-seed test cases retain their independent,
                // empty canonical-vault setup and do not initialize the class seed.
                Directory.CreateDirectory(RootDirectory);
                SeededBackupDirectory = string.Empty;
            }
            else
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(
                    seedFixture.SeedVaultDirectory);

                ArgumentException.ThrowIfNullOrWhiteSpace(
                    seedFixture.SeedBackupDirectory);

                ArgumentException.ThrowIfNullOrWhiteSpace(
                    seedFixture.BackupDirectoryName);

                EnsureNoSqliteSidecars(
                    seedFixture.SeedDatabasePath);

                // Every seed-dependent case receives an independently mutable vault.
                InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
                    seedFixture.SeedVaultDirectory,
                    RootDirectory,
                    _workspace);

                SeededBackupDirectory =
                    Path.Combine(
                        BackupDestinationDirectory,
                        seedFixture.BackupDirectoryName);

                // The backup is copied independently from the immutable source.
                InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
                    seedFixture.SeedBackupDirectory,
                    SeededBackupDirectory,
                    _workspace);
            }

            DataPaths =
                new DeskVaultDataPaths(
                    RootDirectory);

            var services =
                new ServiceCollection();

            services.AddLogging();

            IConfiguration configuration =
                new ConfigurationBuilder()
                    .Build();

            services.AddSingleton(DataPaths);

            services.AddSingleton(
                new DocumentProcessingOptions());

            services.AddApplication();

            services.AddInfrastructure(
                configuration);

            _serviceProvider =
                services.BuildServiceProvider();

            // Provider disposal and seed verification must complete before
            // the owning workspace is allowed to remove its files.
            _workspace.RegisterCleanupPrerequisite(
                DisposeServicesAndVerifySeedIntegrityAsync);

            AuthenticateSession(
                _serviceProvider.GetRequiredService<IApplicationSecuritySession>());
        }

        /// <summary>
        /// Creates the existing independent empty-vault fixture used by
        /// the two non-seed test cases.
        /// </summary>
        public RestoreCandidateStagerTestFixture()
            : this(
                TemporaryTestWorkspace.Create(
                    nameof(VaultRestoreCandidateStagerTests)),
                null)
        {
        }

        /// <summary>
        /// Creates a fresh per-test fixture by copying both immutable seed
        /// directories into a newly owned workspace.
        /// </summary>
        /// <param name="seedFixture">The lazily initialized class-level seed.</param>
        /// <param name="cancellationToken">The current test cancellation token.</param>
        /// <returns>A fixture with independent vault, backup, provider, and session state.</returns>
        public static async Task<RestoreCandidateStagerTestFixture> CreateSeededAsync(
            InfrastructureVaultSeedFixture seedFixture,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(seedFixture);
            cancellationToken.ThrowIfCancellationRequested();

            await seedFixture
                .EnsureInitializedAsync()
                .ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            TemporaryTestWorkspace workspace =
                TemporaryTestWorkspace.Create(
                    nameof(VaultRestoreCandidateStagerTests));

            try
            {
                RestoreCandidateStagerTestFixture fixture =
                    new(
                        workspace,
                        seedFixture);

                cancellationToken.ThrowIfCancellationRequested();

                return fixture;
            }
            catch
            {
                // The workspace owns partially copied content and any
                // registered provider cleanup prerequisite.
                await workspace.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        /// <summary>
        /// Gets the unique canonical vault root directory for this test.
        /// </summary>
        public string RootDirectory { get; }

        /// <summary>
        /// Gets this test's independent backup directory parent.
        /// </summary>
        public string BackupDestinationDirectory { get; }

        /// <summary>
        /// Gets this test's independent source directory for package and mutation files.
        /// </summary>
        public string SourceDirectory { get; }

        /// <summary>
        /// Gets the independent canonical vault paths configured for this provider.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the copied backup directory, or an empty string for a non-seed fixture.
        /// </summary>
        public string SeededBackupDirectory { get; }

        /// <summary>
        /// Gets the test-owned production service provider.
        /// </summary>
        public ServiceProvider Services =>
            _serviceProvider;

        /// <summary>
        /// Disposes the provider once, then verifies that the class-level immutable
        /// seed retains its complete directory inventory and original file SHA-256
        /// fingerprints before the test-owned workspace is allowed to be deleted.
        /// </summary>
        private async Task DisposeServicesAndVerifySeedIntegrityAsync()
        {
            await DisposeServicesAsync().ConfigureAwait(false);

            if (_seedFixture is null)
            {
                return;
            }

            IReadOnlyDictionary<string, string> expectedFingerprints =
                _seedFixture.ExpectedSeedFileFingerprints;

            IReadOnlyDictionary<string, string> observedFingerprints =
                await _seedFixture
                    .CaptureSeedFileFingerprintsAsync()
                    .ConfigureAwait(false);

            Assert.Equal(
                expectedFingerprints.Count,
                observedFingerprints.Count);

            foreach (KeyValuePair<string, string> expectedFingerprint
                     in expectedFingerprints)
            {
                Assert.True(
                    observedFingerprints.TryGetValue(
                        expectedFingerprint.Key,
                        out string? observedFingerprint),
                    $"The immutable seed file '{expectedFingerprint.Key}' is missing.");

                Assert.Equal(
                    expectedFingerprint.Value,
                    observedFingerprint);
            }

            // File fingerprints cannot detect added or removed empty directories.
            // Compare the full normalized directory inventory independently.
            IReadOnlyList<string> expectedDirectoryPaths =
                _seedFixture.ExpectedSeedDirectoryPaths;

            IReadOnlyList<string> observedDirectoryPaths =
                await _seedFixture
                    .CaptureSeedDirectoryInventoryAsync()
                    .ConfigureAwait(false);

            Assert.Equal(
                expectedDirectoryPaths.Count,
                observedDirectoryPaths.Count);

            Assert.Equal(
                expectedDirectoryPaths.ToArray(),
                observedDirectoryPaths.ToArray());
        }

        /// <summary>
        /// Performs the one provider-disposal attempt and shares its terminal
        /// outcome with any repeated workspace cleanup invocation.
        /// </summary>
        private Task DisposeServicesAsync()
        {
            lock (_serviceProviderDisposalSync)
            {
                _serviceProviderDisposalTask ??=
                    _serviceProvider.DisposeAsync().AsTask();

                return _serviceProviderDisposalTask;
            }
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            // TemporaryTestWorkspace runs provider disposal and seed-integrity
            // verification before deleting this test's copied vault and backup.
            await _workspace.DisposeAsync().ConfigureAwait(false);
        }

        /// <summary>
        /// Verifies that the seed database has no active SQLite sidecars
        /// before its immutable directory is copied into a test workspace.
        /// </summary>
        /// <param name="databasePath">The seed's canonical encrypted database path.</param>
        private static void EnsureNoSqliteSidecars(
            string databasePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

            string[] sidecarSuffixes =
            [
                "-wal",
                "-shm",
                "-journal"
            ];

            foreach (string suffix in sidecarSuffixes)
            {
                string sidecarPath =
                    databasePath + suffix;

                if (File.Exists(sidecarPath))
                {
                    throw new IOException(
                        $"The immutable seed database has an unexpected SQLite sidecar: {Path.GetFileName(sidecarPath)}.");
                }
            }
        }

        /// <summary>
        /// Completes a successful authentication transition for this test's
        /// independent Application security session.
        /// </summary>
        /// <param name="securitySession">The per-test application security session.</param>
        private static void AuthenticateSession(
            IApplicationSecuritySession securitySession)
        {
            ArgumentNullException.ThrowIfNull(securitySession);

            ApplicationSecuritySessionAttempt attempt =
                securitySession.BeginAuthentication();

            Assert.True(
                securitySession.TryCompleteAuthentication(
                    attempt,
                    ApplicationAuthenticationOutcome.Succeeded));
        }
    }
}
