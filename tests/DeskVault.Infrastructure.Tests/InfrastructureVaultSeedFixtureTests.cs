using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies lazy initialization, production seed generation, provider
/// disposal, SQLite closure, plaintext-source cleanup, and seed integrity.
/// </summary>
public sealed class InfrastructureVaultSeedFixtureTests
{
    /// <summary>
    /// Verifies that xUnit fixture initialization does not generate
    /// an encrypted vault or production backup before a test requests them.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenFixtureIsCreated_RemainsLazyUntilSeedIsRequested()
    {
        // Arrange
        await using var fixture =
            new InfrastructureVaultSeedFixture();

        // Act
        await fixture.InitializeAsync();

        // Assert
        Assert.Equal(
            string.Empty,
            fixture.SeedWorkspaceRootDirectory);

        Assert.Equal(
            string.Empty,
            fixture.SeedVaultDirectory);

        Assert.Equal(
            string.Empty,
            fixture.SeedBackupDirectory);

        Assert.Equal(
            string.Empty,
            fixture.SeedDatabasePath);

        Assert.Equal(
            string.Empty,
            fixture.SourceWorkspaceRootDirectory);

        Assert.Throws<InvalidOperationException>(
            () =>
            {
                _ = fixture.ExpectedSeedFileFingerprints;
            });

        Assert.Throws<InvalidOperationException>(
            () =>
            {
                _ = fixture.ExpectedSeedDirectoryPaths;
            });

        // The fixture has not created a provider or workspace to dispose.
        Assert.True(fixture.IsSeedProviderDisposed);
    }

    /// <summary>
    /// Verifies that concurrent initialization requests share one
    /// production-generated encrypted vault and backup, and that the
    /// closed seed remains unchanged after its artifacts are inspected.
    /// </summary>
    [Fact]
    public async Task EnsureInitializedAsync_WhenConcurrentCallersRequestSeed_CreatesOneClosedProductionSeed()
    {
        // Arrange
        await using var fixture =
            new InfrastructureVaultSeedFixture();

        await fixture.InitializeAsync();

        Task[] initializationRequests =
        [
            fixture.EnsureInitializedAsync(),
            fixture.EnsureInitializedAsync(),
            fixture.EnsureInitializedAsync(),
            fixture.EnsureInitializedAsync()
        ];

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        // Act
        await Task.WhenAll(initializationRequests);

        // Assert: repeated and concurrent requests share one seed identity.
        Assert.True(fixture.IsSeedProviderDisposed);

        Assert.NotEqual(
            Guid.Empty,
            fixture.BackupId);

        Assert.NotEqual(
            Guid.Empty,
            fixture.OriginalDocumentId);

        Assert.NotEqual(
            Guid.Empty,
            fixture.LaterDocumentId);

        Assert.NotEqual(
            fixture.OriginalDocumentId,
            fixture.LaterDocumentId);

        Assert.True(
            Directory.Exists(fixture.SeedWorkspaceRootDirectory));

        Assert.True(
            Directory.Exists(fixture.SeedVaultDirectory));

        Assert.True(
            Directory.Exists(fixture.SeedBackupDirectory));

        Assert.Equal(
            fixture.BackupDirectoryName,
            Path.GetFileName(fixture.SeedBackupDirectory));

        Assert.False(
            string.IsNullOrWhiteSpace(fixture.BackupDirectoryName));

        // The production source workspace is distinct from the encrypted seed
        // and must be removed before the seed becomes available for reuse.
        Assert.False(
            string.IsNullOrWhiteSpace(fixture.SourceWorkspaceRootDirectory));

        Assert.False(
            Directory.Exists(fixture.SourceWorkspaceRootDirectory));

        DeskVaultDataPaths dataPaths =
            new(fixture.SeedVaultDirectory);

        Assert.Equal(
            fixture.SeedDatabasePath,
            dataPaths.DatabasePath);

        Assert.True(
            File.Exists(dataPaths.DatabasePath));

        string documentKeyPath =
            Path.Combine(
                dataPaths.SecurityDirectory,
                "master.key");

        string databaseKeyPath =
            Path.Combine(
                dataPaths.SecurityDirectory,
                "database.key");

        Assert.True(File.Exists(documentKeyPath));
        Assert.True(File.Exists(databaseKeyPath));

        string originalDocumentArtifactPath =
            Path.Combine(
                dataPaths.DocumentsDirectory,
                $"{fixture.OriginalDocumentId:D}.dvault");

        string laterDocumentArtifactPath =
            Path.Combine(
                dataPaths.DocumentsDirectory,
                $"{fixture.LaterDocumentId:D}.dvault");

        Assert.True(File.Exists(originalDocumentArtifactPath));
        Assert.True(File.Exists(laterDocumentArtifactPath));

        // The generation provider must be closed before the seed is reused.
        string[] sqliteSidecarSuffixes =
        [
            "-wal",
            "-shm",
            "-journal"
        ];

        foreach (string suffix in sqliteSidecarSuffixes)
        {
            Assert.False(
                File.Exists(dataPaths.DatabasePath + suffix));
        }

        // Validate the complete production-created backup against its own
        // serialized manifest and verify its before/after document inventory.
        string manifestPath =
            Path.Combine(
                fixture.SeedBackupDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        Assert.True(File.Exists(manifestPath));

        byte[] serializedManifest =
            await File.ReadAllBytesAsync(
                manifestPath,
                cancellationToken);

        VaultBackupManifest manifest =
            await VaultBackupStagedSetValidator.ValidateAsync(
                fixture.SeedBackupDirectory,
                serializedManifest,
                cancellationToken);

        Assert.Equal(
            fixture.BackupId,
            manifest.BackupId);

        VaultBackupComponentDescriptor originalDocumentComponent =
            Assert.Single(
                manifest.Components,
                component =>
                    component.Kind == VaultBackupComponentKind.DocumentArtifact &&
                    component.DocumentId == fixture.OriginalDocumentId);

        Assert.NotNull(originalDocumentComponent);

        Assert.DoesNotContain(
            manifest.Components,
            component =>
                component.Kind == VaultBackupComponentKind.DocumentArtifact &&
                component.DocumentId == fixture.LaterDocumentId);

        // The canonical vault contains both documents, while the backup
        // intentionally contains only the document imported before backup creation.
        Assert.Equal(
            2,
            Directory.EnumerateFiles(
                    dataPaths.DocumentsDirectory,
                    "*.dvault",
                    SearchOption.TopDirectoryOnly)
                .Count());

        Assert.Single(
            manifest.Components,
            component =>
                component.Kind == VaultBackupComponentKind.DocumentArtifact);

        // Capture and compare non-sensitive SHA-256 fingerprints after all
        // read-only manifest and filesystem inspection has completed.
        IReadOnlyDictionary<string, string> expectedFingerprints =
            fixture.ExpectedSeedFileFingerprints;

        Assert.NotEmpty(expectedFingerprints);

        string relativeDatabasePath =
            Path.GetRelativePath(
                    fixture.SeedWorkspaceRootDirectory,
                    dataPaths.DatabasePath)
                .Replace(
                    Path.DirectorySeparatorChar,
                    '/');

        Assert.Contains(
            relativeDatabasePath,
            expectedFingerprints.Keys);

        IReadOnlyDictionary<string, string> observedFingerprints =
            await fixture.CaptureSeedFileFingerprintsAsync();

        Assert.Equal(
            expectedFingerprints.Count,
            observedFingerprints.Count);

        Assert.Equal(
            expectedFingerprints.OrderBy(
                entry => entry.Key,
                StringComparer.Ordinal),
            observedFingerprints.OrderBy(
                entry => entry.Key,
                StringComparer.Ordinal));

        // A further initialization request must return the same published seed.
        string originalSeedVaultDirectory =
            fixture.SeedVaultDirectory;

        string originalSeedBackupDirectory =
            fixture.SeedBackupDirectory;

        Guid originalBackupId =
            fixture.BackupId;

        await fixture.EnsureInitializedAsync();

        Assert.Equal(
            originalSeedVaultDirectory,
            fixture.SeedVaultDirectory);

        Assert.Equal(
            originalSeedBackupDirectory,
            fixture.SeedBackupDirectory);

        Assert.Equal(
            originalBackupId,
            fixture.BackupId);

        Assert.True(fixture.IsSeedProviderDisposed);
    }
    /// <summary>
    /// Verifies that the initialized directory inventory is normalized,
    /// ordinally sorted, and exposed as independent read-only snapshots.
    /// </summary>
    [Fact]
    public async Task ExpectedSeedDirectoryPaths_WhenSeedIsInitialized_ReturnsDefensiveReadOnlySnapshot()
    {
        // Arrange
        await using var fixture =
            new InfrastructureVaultSeedFixture();

        await fixture.EnsureInitializedAsync();

        // Act
        IReadOnlyList<string> expectedDirectoryPaths =
            fixture.ExpectedSeedDirectoryPaths;

        IReadOnlyList<string> secondDirectorySnapshot =
            fixture.ExpectedSeedDirectoryPaths;

        // Assert: each property access returns a separate defensive snapshot.
        Assert.NotEmpty(expectedDirectoryPaths);
        Assert.NotSame(
            expectedDirectoryPaths,
            secondDirectorySnapshot);

        Assert.Equal(
            expectedDirectoryPaths.ToArray(),
            secondDirectorySnapshot.ToArray());

        // Directory paths must be deterministic and independent of the
        // host-specific path separator.
        string[] ordinallySortedPaths =
            [.. expectedDirectoryPaths
                .OrderBy(
                    path => path,
                    StringComparer.Ordinal)];

        Assert.Equal(
            ordinallySortedPaths,
            expectedDirectoryPaths.ToArray());

        Assert.All(
            expectedDirectoryPaths,
            path =>
            {
                Assert.False(Path.IsPathRooted(path));
                Assert.False(path.Contains('\\'));
                Assert.False(string.IsNullOrWhiteSpace(path));
            });

        // The read-only contract must prevent callers from changing the
        // fixture's expected inventory through an IList<T> view.
        IList<string> readOnlyDirectoryPaths =
            Assert.IsType<IList<string>>(
                expectedDirectoryPaths,
                exactMatch: false);

        Assert.Throws<NotSupportedException>(
            () => readOnlyDirectoryPaths.Add(
                "InjectedDirectory"));

        Assert.Equal(
            secondDirectorySnapshot.ToArray(),
            fixture.ExpectedSeedDirectoryPaths.ToArray());
    }

    /// <summary>
    /// Verifies that adding and removing empty nested directories changes
    /// the captured inventory without changing any seed file fingerprint.
    /// </summary>
    [Fact]
    public async Task CaptureSeedDirectoryInventoryAsync_WhenEmptyDirectoriesChange_DetectsTheCompleteDirectoryChange()
    {
        // Arrange
        await using var fixture =
            new InfrastructureVaultSeedFixture();

        await fixture.EnsureInitializedAsync();

        IReadOnlyList<string> expectedDirectoryPaths =
            fixture.ExpectedSeedDirectoryPaths;

        IReadOnlyDictionary<string, string> expectedFileFingerprints =
            fixture.ExpectedSeedFileFingerprints;

        string probeRoot =
            Path.Combine(
                fixture.SeedWorkspaceRootDirectory,
                "DirectoryInventoryProbe");

        string nestedDirectory =
            Path.Combine(
                probeRoot,
                "Nested");

        string emptyDirectory =
            Path.Combine(
                nestedDirectory,
                "Empty");

        try
        {
            // Act: create a directory tree containing an empty leaf.
            Directory.CreateDirectory(emptyDirectory);

            IReadOnlyList<string> directoriesAfterAddition =
                await fixture.CaptureSeedDirectoryInventoryAsync();

            // Assert: every directory is captured, including empty leaves.
            Assert.Contains(
                "DirectoryInventoryProbe",
                directoriesAfterAddition);

            Assert.Contains(
                "DirectoryInventoryProbe/Nested",
                directoriesAfterAddition);

            Assert.Contains(
                "DirectoryInventoryProbe/Nested/Empty",
                directoriesAfterAddition);

            Assert.NotEqual(
                [.. expectedDirectoryPaths],
                directoriesAfterAddition.ToArray());

            // Adding directories alone must not change the file snapshot.
            IReadOnlyDictionary<string, string> fingerprintsAfterAddition =
                await fixture.CaptureSeedFileFingerprintsAsync();

            Assert.Equal(
                expectedFileFingerprints.OrderBy(
                    entry => entry.Key,
                    StringComparer.Ordinal),
                fingerprintsAfterAddition.OrderBy(
                    entry => entry.Key,
                    StringComparer.Ordinal));

            // Remove only the empty leaf and verify that the inventory
            // detects its removal while preserving its parent directory.
            Directory.Delete(emptyDirectory);

            IReadOnlyList<string> directoriesAfterLeafRemoval =
                await fixture.CaptureSeedDirectoryInventoryAsync();

            Assert.DoesNotContain(
                "DirectoryInventoryProbe/Nested/Empty",
                directoriesAfterLeafRemoval);

            Assert.Contains(
                "DirectoryInventoryProbe/Nested",
                directoriesAfterLeafRemoval);

            Assert.NotEqual(
                [.. expectedDirectoryPaths],
                directoriesAfterLeafRemoval.ToArray());

            // Remove the remaining test-only directories. Their cleanup
            // must restore the exact original directory inventory.
            Directory.Delete(nestedDirectory);
            Directory.Delete(probeRoot);
        }
        finally
        {
            // Ensure the fixture can always dispose its workspace cleanly,
            // even when an assertion fails partway through the mutation.
            if (Directory.Exists(probeRoot))
            {
                Directory.Delete(
                    probeRoot,
                    recursive: true);
            }
        }

        // Assert: after all test-only directories are removed, both
        // inventory and file fingerprints must match the original snapshots.
        IReadOnlyList<string> restoredDirectoryPaths =
            await fixture.CaptureSeedDirectoryInventoryAsync();

        Assert.Equal(
            expectedDirectoryPaths.ToArray(),
            restoredDirectoryPaths.ToArray());

        IReadOnlyDictionary<string, string> restoredFileFingerprints =
            await fixture.CaptureSeedFileFingerprintsAsync();

        Assert.Equal(
            expectedFileFingerprints.OrderBy(
                entry => entry.Key,
                StringComparer.Ordinal),
            restoredFileFingerprints.OrderBy(
                entry => entry.Key,
                StringComparer.Ordinal));
    }
}
