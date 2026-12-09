using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Restore;
using System.Text.Json;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies safe inventory construction for interrupted candidate staging.
/// </summary>
public sealed class VaultRestorePreparationCandidateCleanupInventoryBuilderTests
{
    [Fact]
    public async Task BuildAsync_WhenReservedCandidateDirectoriesAreMissing_ReturnsEmptyInventory()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert
        Assert.Empty(entries);
    }

    [Fact]
    public async Task BuildAsync_WhenCandidateDirectoryIsEmptyBeforeOwnershipMarkerCreation_IncludesOnlyCandidateDirectory()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            fixture.RequestedCandidateDirectory);

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert
        VaultRestorePreparationCleanupEntry entry =
            Assert.Single(entries);

        Assert.Equal(
            VaultRestorePreparationCleanupRoot.RestoreStagingRoot,
            entry.Root);

        Assert.Equal(
            fixture.Intent.RequestedCandidateDirectoryId.ToString("N"),
            entry.RelativePath);

        Assert.True(entry.IsDirectory);
    }

    [Fact]
    public async Task BuildAsync_WhenOnlyTemporaryOwnershipMarkerRemains_IncludesExactReservedEntries()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            fixture.RequestedCandidateDirectory);

        string temporaryOwnershipRecordPath =
            Path.Combine(
                fixture.RequestedCandidateDirectory,
                VaultRestoreCandidateStagingOwnershipRecord.TemporaryOwnershipFileName);

        await File.WriteAllBytesAsync(
            temporaryOwnershipRecordPath,
            [0x7B, 0x22, 0x66, 0x6F],
            TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert
        Assert.Equal(2, entries.Count);

        Assert.Contains(
            entries,
            entry =>
                entry.Root == VaultRestorePreparationCleanupRoot.RestoreStagingRoot &&
                entry.RelativePath ==
                    fixture.Intent.RequestedCandidateDirectoryId.ToString("N") &&
                entry.IsDirectory);

        Assert.Contains(
            entries,
            entry =>
                entry.Root == VaultRestorePreparationCleanupRoot.RestoreStagingRoot &&
                entry.RelativePath ==
                    $"{fixture.Intent.RequestedCandidateDirectoryId:N}/{VaultRestoreCandidateStagingOwnershipRecord.TemporaryOwnershipFileName}" &&
                !entry.IsDirectory);

        Assert.True(File.Exists(temporaryOwnershipRecordPath));
    }

    [Theory]
    [InlineData("component-directory")]
    [InlineData("final-marker")]
    [InlineData("manifest")]
    public async Task BuildAsync_WhenTemporaryOwnershipMarkerCoexistsWithOtherCandidateContent_FailsClosed(
        string additionalEntry)
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            fixture.RequestedCandidateDirectory);

        string temporaryOwnershipRecordPath =
            Path.Combine(
                fixture.RequestedCandidateDirectory,
                VaultRestoreCandidateStagingOwnershipRecord.TemporaryOwnershipFileName);

        await File.WriteAllBytesAsync(
            temporaryOwnershipRecordPath,
            [0x7B],
            TestContext.Current.CancellationToken);

        switch (additionalEntry)
        {
            case "component-directory":
                Directory.CreateDirectory(
                    Path.Combine(
                        fixture.RequestedCandidateDirectory,
                        "Database"));
                break;

            case "final-marker":
                await CandidateCleanupInventoryTestFixture.WriteCandidateOwnershipRecordAsync(
                    fixture.RequestedCandidateDirectory,
                    fixture.Intent.RequestedCandidateDirectoryId,
                    Guid.NewGuid());
                break;

            case "manifest":
                await File.WriteAllTextAsync(
                    Path.Combine(
                        fixture.RequestedCandidateDirectory,
                        VaultBackupStagedSetValidator.ManifestFileName),
                    "{",
                    TestContext.Current.CancellationToken);
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(additionalEntry));
        }

        // Act and Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        Assert.True(File.Exists(temporaryOwnershipRecordPath));
    }

    [Fact]
    public async Task BuildAsync_WhenTemporaryOwnershipMarkerExceedsSupportedSize_FailsClosed()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            fixture.RequestedCandidateDirectory);

        string temporaryOwnershipRecordPath =
            Path.Combine(
                fixture.RequestedCandidateDirectory,
                VaultRestoreCandidateStagingOwnershipRecord.TemporaryOwnershipFileName);

        await File.WriteAllBytesAsync(
            temporaryOwnershipRecordPath,
            new byte[4097],
            TestContext.Current.CancellationToken);

        // Act and Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        Assert.True(File.Exists(temporaryOwnershipRecordPath));
    }
    [Fact]
    public async Task BuildAsync_WhenOwnershipMarkerExistsBeforeComponentDirectories_IncludesOnlyPersistedEntries()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            fixture.RequestedCandidateDirectory);

        await CandidateCleanupInventoryTestFixture.WriteCandidateOwnershipRecordAsync(
            fixture.RequestedCandidateDirectory,
            fixture.Intent.RequestedCandidateDirectoryId,
            Guid.NewGuid());

        Directory.CreateDirectory(
            Path.Combine(
                fixture.RequestedCandidateDirectory,
                "Database"));

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert
        Assert.Equal(3, entries.Count);

        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    fixture.Intent.RequestedCandidateDirectoryId.ToString("N") &&
                entry.IsDirectory);

        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    $"{fixture.Intent.RequestedCandidateDirectoryId:N}/Database" &&
                entry.IsDirectory);

        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    $"{fixture.Intent.RequestedCandidateDirectoryId:N}/{VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName}" &&
                !entry.IsDirectory);
    }

    [Fact]
    public async Task BuildAsync_WhenOwnershipMarkerDoesNotMatchCandidateDirectoryIdentity_ThrowsInvalidDataException()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            fixture.RequestedCandidateDirectory);

        await CandidateCleanupInventoryTestFixture.WriteCandidateOwnershipRecordAsync(
            fixture.RequestedCandidateDirectory,
            Guid.NewGuid(),
            Guid.NewGuid());

        // Act and Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());
    }

    [Fact]
    public async Task BuildAsync_WhenPreviousCandidateMarkerDoesNotMatchReservedBackupIdentity_ThrowsInvalidDataException()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            fixture.PreviousCandidateDirectory);

        await CandidateCleanupInventoryTestFixture.WriteCandidateOwnershipRecordAsync(
            fixture.PreviousCandidateDirectory,
            fixture.Intent.PreviousCandidateDirectoryId,
            Guid.NewGuid());

        // Act and Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());
    }

    [Fact]
    public async Task BuildAsync_WhenOwnershipMarkerIsMalformed_FailsClosed()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            fixture.RequestedCandidateDirectory);

        string markerPath =
            Path.Combine(
                fixture.RequestedCandidateDirectory,
                VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName);

        await File.WriteAllTextAsync(
            markerPath,
            "{",
            TestContext.Current.CancellationToken);

        // Act and Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        Assert.True(File.Exists(markerPath));
    }

    [Fact]
    public async Task BuildAsync_WhenManifestWriteIsInterruptedBeforeComponentCopies_AllowsManifestAndOwnershipCleanup()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            fixture.RequestedCandidateDirectory);

        await CandidateCleanupInventoryTestFixture.WriteCandidateOwnershipRecordAsync(
            fixture.RequestedCandidateDirectory,
            fixture.Intent.RequestedCandidateDirectoryId,
            Guid.NewGuid());

        foreach (string name in new[] { "Database", "Documents", "Security" })
        {
            Directory.CreateDirectory(
                Path.Combine(
                    fixture.RequestedCandidateDirectory,
                    name));
        }

        string manifestPath =
            Path.Combine(
                fixture.RequestedCandidateDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        await File.WriteAllTextAsync(
            manifestPath,
            "{",
            TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert
        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    $"{fixture.Intent.RequestedCandidateDirectoryId:N}/{VaultBackupStagedSetValidator.ManifestFileName}" &&
                !entry.IsDirectory);

        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    $"{fixture.Intent.RequestedCandidateDirectoryId:N}/{VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName}" &&
                !entry.IsDirectory);

        Assert.Equal(
            6,
            entries.Count);
    }

    [Fact]
    public async Task BuildAsync_WhenInterruptedManifestHasComponentFiles_FailsClosed()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            fixture.RequestedCandidateDirectory);

        await CandidateCleanupInventoryTestFixture.WriteCandidateOwnershipRecordAsync(
            fixture.RequestedCandidateDirectory,
            fixture.Intent.RequestedCandidateDirectoryId,
            Guid.NewGuid());

        foreach (string name in new[] { "Database", "Documents", "Security" })
        {
            Directory.CreateDirectory(
                Path.Combine(
                    fixture.RequestedCandidateDirectory,
                    name));
        }

        await File.WriteAllTextAsync(
            Path.Combine(
                fixture.RequestedCandidateDirectory,
                VaultBackupStagedSetValidator.ManifestFileName),
            "{",
            TestContext.Current.CancellationToken);

        string componentPath =
            Path.Combine(
                fixture.RequestedCandidateDirectory,
                "Documents",
                "unexpected.dvault");

        await File.WriteAllTextAsync(
            componentPath,
            "partial",
            TestContext.Current.CancellationToken);

        // Act and Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        Assert.True(File.Exists(componentPath));
    }

    [Fact]
    public async Task BuildAsync_WhenOwnershipMarkerIsAbsentAndCandidateContainsOnlyEmptyComponentDirectory_FailsClosed()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            Path.Combine(
                fixture.RequestedCandidateDirectory,
                "Database"));

        // Act and Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());
    }

    [Fact]
    public async Task BuildAsync_WhenCandidateContainsUnexpectedDirectory_FailsClosed()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            fixture.RequestedCandidateDirectory);

        await CandidateCleanupInventoryTestFixture.WriteCandidateOwnershipRecordAsync(
            fixture.RequestedCandidateDirectory,
            fixture.Intent.RequestedCandidateDirectoryId,
            Guid.NewGuid());

        Directory.CreateDirectory(
            Path.Combine(
                fixture.RequestedCandidateDirectory,
                "Unexpected"));

        // Act and Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());
    }

    [Fact]
    public async Task BuildAsync_WhenSharedRestoreRootContainsOperationDirectoryAndMatchingAdditionalIdentity_LeavesItOutsideCandidateInventory()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            fixture.RequestedCandidateDirectory);

        string operationDirectory =
            Path.Combine(
                fixture.RestoreStagingRoot,
                fixture.Intent.OperationId.ToString("N"));

        Directory.CreateDirectory(operationDirectory);

        string operationWorkspaceFile =
            Path.Combine(operationDirectory, "Database.restore.tmp");

        await File.WriteAllTextAsync(
            operationWorkspaceFile,
            "terminal workspace",
            TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await VaultRestorePreparationCandidateCleanupInventoryBuilder.BuildAsync(
                fixture.Intent,
                fixture.RestoreStagingRoot,
                fixture.RequestedCandidateDirectory,
                fixture.PreviousCandidateDirectory,
                additionalAllowedDirectoryId: fixture.Intent.OperationId,
                cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        VaultRestorePreparationCleanupEntry candidateEntry =
            Assert.Single(entries);

        Assert.Equal(
            fixture.Intent.RequestedCandidateDirectoryId.ToString("N"),
            candidateEntry.RelativePath);

        Assert.True(candidateEntry.IsDirectory);
        Assert.True(File.Exists(operationWorkspaceFile));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BuildAsync_WhenAdditionalAllowedDirectoryIdIsEmptyOrDoesNotMatchOperationId_ThrowsArgumentException(
        bool useEmptyIdentity)
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Guid invalidDirectoryId =
            useEmptyIdentity
                ? Guid.Empty
                : Guid.NewGuid();

        // Act and Assert
        await Assert.ThrowsAsync<ArgumentException>(
            () =>
                VaultRestorePreparationCandidateCleanupInventoryBuilder.BuildAsync(
                    fixture.Intent,
                    fixture.RestoreStagingRoot,
                    fixture.RequestedCandidateDirectory,
                    fixture.PreviousCandidateDirectory,
                    additionalAllowedDirectoryId: invalidDirectoryId,
                    cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task BuildAsync_WhenSharedRestoreRootContainsUnreservedDirectory_FailsClosed()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        Directory.CreateDirectory(
            Path.Combine(
                fixture.RestoreStagingRoot,
                Guid.NewGuid().ToString("N")));

        // Act and Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());
    }

    /// <summary>
    /// Verifies that a marker-retired previous candidate is accepted only
    /// when its complete manifest inventory matches the reserved backup.
    /// </summary>
    [Fact]
    public async Task BuildAsync_WhenPreviousCandidateOwnershipMarkerWasRetiredAndManifestMatches_UsesManifestAsOwnershipProof()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        (string documentArtifactPath,
         string documentKeyRecoveryPath,
         string databaseKeyRecoveryPath,
         string manifestPath) =
            await CreateMarkerRetiredCandidateAsync(
                fixture.PreviousCandidateDirectory,
                fixture.Intent.PreviousBackupId,
                TestContext.Current.CancellationToken);

        // Act
        IReadOnlyList<VaultRestorePreparationCleanupEntry> entries =
            await fixture.BuildAsync();

        // Assert: the candidate directory is authorized by its complete
        // manifest inventory, without requiring the retired marker.
        Assert.Equal(9, entries.Count);

        Assert.All(
            entries,
            entry => Assert.Equal(
                VaultRestorePreparationCleanupRoot.RestoreStagingRoot,
                entry.Root));

        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    fixture.Intent.PreviousCandidateDirectoryId.ToString("N") &&
                entry.IsDirectory);

        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    $"{fixture.Intent.PreviousCandidateDirectoryId:N}/Database" &&
                entry.IsDirectory);

        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    $"{fixture.Intent.PreviousCandidateDirectoryId:N}/Documents" &&
                entry.IsDirectory);

        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    $"{fixture.Intent.PreviousCandidateDirectoryId:N}/Security" &&
                entry.IsDirectory);

        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    $"{fixture.Intent.PreviousCandidateDirectoryId:N}/{VaultBackupStagedSetValidator.ManifestFileName}" &&
                !entry.IsDirectory);

        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    $"{fixture.Intent.PreviousCandidateDirectoryId:N}/{Path.GetRelativePath(fixture.PreviousCandidateDirectory, documentArtifactPath).Replace(Path.DirectorySeparatorChar, '/')}" &&
                !entry.IsDirectory);

        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    $"{fixture.Intent.PreviousCandidateDirectoryId:N}/{Path.GetRelativePath(fixture.PreviousCandidateDirectory, documentKeyRecoveryPath).Replace(Path.DirectorySeparatorChar, '/')}" &&
                !entry.IsDirectory);

        Assert.Contains(
            entries,
            entry =>
                entry.RelativePath ==
                    $"{fixture.Intent.PreviousCandidateDirectoryId:N}/{Path.GetRelativePath(fixture.PreviousCandidateDirectory, databaseKeyRecoveryPath).Replace(Path.DirectorySeparatorChar, '/')}" &&
                !entry.IsDirectory);

        Assert.True(File.Exists(manifestPath));

        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.PreviousCandidateDirectory,
                    VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName)));
    }

    /// <summary>
    /// Verifies that a marker-retired candidate missing a manifest-declared
    /// component is rejected without deleting the remaining candidate data.
    /// </summary>
    [Fact]
    public async Task BuildAsync_WhenMarkerRetiredCandidateIsMissingDeclaredComponent_FailsClosed()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        (_, _, string databaseKeyRecoveryPath, string manifestPath) =
            await CreateMarkerRetiredCandidateAsync(
                fixture.PreviousCandidateDirectory,
                fixture.Intent.PreviousBackupId,
                TestContext.Current.CancellationToken);

        File.Delete(databaseKeyRecoveryPath);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        // Assert
        Assert.True(File.Exists(manifestPath));

        Assert.False(File.Exists(databaseKeyRecoveryPath));

        Assert.True(
            Directory.Exists(
                fixture.PreviousCandidateDirectory));
    }

    /// <summary>
    /// Verifies that a marker-retired candidate containing a file outside
    /// its validated manifest inventory is rejected and preserved.
    /// </summary>
    [Fact]
    public async Task BuildAsync_WhenMarkerRetiredCandidateContainsUnreservedFile_FailsClosed()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        (_, _, _, string manifestPath) =
            await CreateMarkerRetiredCandidateAsync(
                fixture.PreviousCandidateDirectory,
                fixture.Intent.PreviousBackupId,
                TestContext.Current.CancellationToken);

        string unexpectedFilePath =
            Path.Combine(
                fixture.PreviousCandidateDirectory,
                "Documents",
                "unreserved-component.bin");

        await File.WriteAllTextAsync(
            unexpectedFilePath,
            "This component is not declared by the manifest.",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        // Assert
        Assert.True(File.Exists(manifestPath));
        Assert.True(File.Exists(unexpectedFilePath));

        Assert.Equal(
            "This component is not declared by the manifest.",
            await File.ReadAllTextAsync(
                unexpectedFilePath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a previous candidate manifest cannot authorize cleanup
    /// when its backup identity differs from the preparation reservation.
    /// </summary>
    [Fact]
    public async Task BuildAsync_WhenPreviousCandidateManifestUsesUnreservedBackupIdentity_FailsClosed()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        (_, _, _, string manifestPath) =
            await CreateMarkerRetiredCandidateAsync(
                fixture.PreviousCandidateDirectory,
                Guid.NewGuid(),
                TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        // Assert
        Assert.True(File.Exists(manifestPath));

        Assert.True(
            Directory.Exists(
                fixture.PreviousCandidateDirectory));

        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.PreviousCandidateDirectory,
                    VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName)));
    }

    /// <summary>
    /// Verifies that malformed manifest data cannot replace the retired
    /// candidate ownership marker as cleanup authorization.
    /// </summary>
    [Fact]
    public async Task BuildAsync_WhenMarkerRetiredCandidateManifestIsMalformed_FailsClosed()
    {
        // Arrange
        using var fixture =
            new CandidateCleanupInventoryTestFixture();

        (_, _, _, string manifestPath) =
            await CreateMarkerRetiredCandidateAsync(
                fixture.PreviousCandidateDirectory,
                fixture.Intent.PreviousBackupId,
                TestContext.Current.CancellationToken);

        await File.WriteAllTextAsync(
            manifestPath,
            "{",
            TestContext.Current.CancellationToken);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.BuildAsync());

        // Assert
        Assert.True(File.Exists(manifestPath));

        Assert.True(
            Directory.Exists(
                fixture.PreviousCandidateDirectory));
    }

    /// <summary>
    /// Creates a complete marker-retired candidate using the production
    /// backup manifest contract and deterministic component bytes.
    /// </summary>
    /// <param name="candidateDirectory">
    /// The reserved candidate directory to populate.
    /// </param>
    /// <param name="backupId">
    /// The backup identity represented by the manifest.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels component and manifest writes.
    /// </param>
    /// <returns>
    /// The created document, protected-key and manifest paths.
    /// </returns>
    private static async Task<(
        string DocumentArtifactPath,
        string DocumentKeyRecoveryPath,
        string DatabaseKeyRecoveryPath,
        string ManifestPath)>
        CreateMarkerRetiredCandidateAsync(
            string candidateDirectory,
            Guid backupId,
            CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(candidateDirectory);
        ArgumentOutOfRangeException.ThrowIfEqual(backupId, Guid.Empty);

        string databaseDirectory =
            Path.Combine(candidateDirectory, "Database");

        string documentsDirectory =
            Path.Combine(candidateDirectory, "Documents");

        string securityDirectory =
            Path.Combine(candidateDirectory, "Security");

        Directory.CreateDirectory(databaseDirectory);
        Directory.CreateDirectory(documentsDirectory);
        Directory.CreateDirectory(securityDirectory);

        Guid documentId = Guid.NewGuid();
        Guid documentKeyId = Guid.NewGuid();
        Guid databaseKeyId = Guid.NewGuid();

        byte[] databaseContents =
            System.Text.Encoding.UTF8.GetBytes(
                "marker-retired candidate database");

        byte[] documentContents =
            System.Text.Encoding.UTF8.GetBytes(
                "encrypted-document-artifact-test-bytes");

        byte[] documentKeyContents =
            System.Text.Encoding.UTF8.GetBytes(
                "protected-document-key-recovery-test-bytes");

        byte[] databaseKeyContents =
            System.Text.Encoding.UTF8.GetBytes(
                "protected-database-key-recovery-test-bytes");

        string documentRelativePath =
            VaultBackupComponentPaths.GetDocumentArtifactPath(
                documentId);

        string documentKeyRelativePath =
            VaultBackupComponentPaths.DocumentEncryptionKeyRecovery;

        string databaseKeyRelativePath =
            VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery;

        string databasePath =
            Path.Combine(
                candidateDirectory,
                VaultBackupComponentPaths.DatabaseSnapshot.Replace(
                    '/',
                    Path.DirectorySeparatorChar));

        string documentPath =
            Path.Combine(
                candidateDirectory,
                documentRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar));

        string documentKeyPath =
            Path.Combine(
                candidateDirectory,
                documentKeyRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar));

        string databaseKeyPath =
            Path.Combine(
                candidateDirectory,
                databaseKeyRelativePath.Replace(
                    '/',
                    Path.DirectorySeparatorChar));

        await File.WriteAllBytesAsync(
            databasePath,
            databaseContents,
            cancellationToken);

        await File.WriteAllBytesAsync(
            documentPath,
            documentContents,
            cancellationToken);

        await File.WriteAllBytesAsync(
            documentKeyPath,
            documentKeyContents,
            cancellationToken);

        await File.WriteAllBytesAsync(
            databaseKeyPath,
            databaseKeyContents,
            cancellationToken);

        var components =
            new List<VaultBackupComponentDescriptor>
            {
                new()
                {
                    Kind = VaultBackupComponentKind.DatabaseSnapshot,
                    RelativePath = VaultBackupComponentPaths.DatabaseSnapshot,
                    SizeBytes = databaseContents.LongLength,
                    Sha256 = Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(
                            databaseContents))
                },
                new()
                {
                    Kind = VaultBackupComponentKind.DocumentArtifact,
                    RelativePath = documentRelativePath,
                    SizeBytes = documentContents.LongLength,
                    Sha256 = Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(
                            documentContents)),
                    DocumentId = documentId
                },
                new()
                {
                    Kind = VaultBackupComponentKind.DocumentEncryptionKeyRecovery,
                    RelativePath = documentKeyRelativePath,
                    SizeBytes = documentKeyContents.LongLength,
                    Sha256 = Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(
                            documentKeyContents)),
                    KeyId = documentKeyId,
                    KeyVersion = 0
                },
                new()
                {
                    Kind = VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,
                    RelativePath = databaseKeyRelativePath,
                    SizeBytes = databaseKeyContents.LongLength,
                    Sha256 = Convert.ToHexString(
                        System.Security.Cryptography.SHA256.HashData(
                            databaseKeyContents)),
                    KeyId = databaseKeyId,
                    KeyVersion = 1
                }
            };

        var manifest =
            new VaultBackupManifest
            {
                FormatVersion = VaultBackupManifest.CurrentFormatVersion,
                BackupId = backupId,
                VaultIdentity = VaultBackupIdentity.Create(
                    documentKeyId,
                    databaseKeyId),
                CreatedAtUtc = DateTimeOffset.UtcNow,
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
                Components = components.AsReadOnly()
            };

        byte[] serializedManifest =
            VaultBackupManifestSerializer.Serialize(manifest);

        string manifestPath =
            Path.Combine(
                candidateDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        try
        {
            await File.WriteAllBytesAsync(
                manifestPath,
                serializedManifest,
                cancellationToken);
        }
        finally
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(
                serializedManifest);
        }

        return (
            documentPath,
            documentKeyPath,
            databaseKeyPath,
            manifestPath);
    }
    private sealed class CandidateCleanupInventoryTestFixture : IDisposable
    {
        private readonly string _temporaryRoot;

        public CandidateCleanupInventoryTestFixture()
        {
            _temporaryRoot =
                Path.Combine(
                    Path.GetTempPath(),
                    nameof(VaultRestorePreparationCandidateCleanupInventoryBuilderTests),
                    Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(_temporaryRoot);

            RestoreStagingRoot =
                Path.Combine(
                    _temporaryRoot,
                    ".DeskVault-Restore");

            RequestedCandidateDirectoryId =
                Guid.NewGuid();

            PreviousCandidateDirectoryId =
                Guid.NewGuid();

            PreviousBackupId =
                Guid.NewGuid();

            Intent =
                VaultRestorePreparationIntent.Create(
                    Guid.NewGuid(),
                    RequestedCandidateDirectoryId,
                    PreviousCandidateDirectoryId,
                    PreviousBackupId,
                    new string('A', 64),
                    DateTimeOffset.UtcNow);

            RequestedCandidateDirectory =
                Path.Combine(
                    RestoreStagingRoot,
                    RequestedCandidateDirectoryId.ToString("N"));

            PreviousCandidateDirectory =
                Path.Combine(
                    RestoreStagingRoot,
                    PreviousCandidateDirectoryId.ToString("N"));
        }

        public string RestoreStagingRoot { get; }

        public Guid RequestedCandidateDirectoryId { get; }

        public Guid PreviousCandidateDirectoryId { get; }

        public Guid PreviousBackupId { get; }

        public string RequestedCandidateDirectory { get; }

        public string PreviousCandidateDirectory { get; }

        public VaultRestorePreparationIntent Intent { get; }

        public Task<IReadOnlyList<VaultRestorePreparationCleanupEntry>> BuildAsync()
        {
            return VaultRestorePreparationCandidateCleanupInventoryBuilder.BuildAsync(
                Intent,
                RestoreStagingRoot,
                RequestedCandidateDirectory,
                PreviousCandidateDirectory,
                cancellationToken: TestContext.Current.CancellationToken);
        }

        public static async Task WriteCandidateOwnershipRecordAsync(
            string candidateDirectory,
            Guid candidateDirectoryId,
            Guid backupId)
        {
            var record =
                VaultRestoreCandidateStagingOwnershipRecord.Create(
                    candidateDirectoryId,
                    backupId,
                    DateTimeOffset.UtcNow);

            byte[] serialized =
                JsonSerializer.SerializeToUtf8Bytes(record);

            try
            {
                await File.WriteAllBytesAsync(
                    Path.Combine(
                        candidateDirectory,
                        VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName),
                    serialized,
                    TestContext.Current.CancellationToken);
            }
            finally
            {
                Array.Clear(serialized);
            }
        }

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
