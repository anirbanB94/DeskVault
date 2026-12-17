using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Services;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies migration lifecycle health evidence, serialization,
/// conservative ambiguity handling and preservation of migration artifacts.
/// </summary>
public sealed class MigrationLifecycleHealthCheckSourceTests
{
    /// <summary>
    /// Verifies that the source identifies the migration lifecycle
    /// as its authoritative evidence domain.
    /// </summary>
    [Fact]
    public void SourceId_ReturnsMigrationLifecycle()
    {
        // Arrange
        using var fixture = new MigrationHealthCheckTestFixture();

        MigrationLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceId sourceId = source.SourceId;

        // Assert
        Assert.Equal(
            VaultHealthSourceId.MigrationLifecycle,
            sourceId);
    }

    /// <summary>
    /// Verifies that an encrypted canonical database without residual
    /// migration artifacts completes successfully. The coordinator's
    /// lock file is not interpreted as a migration finding.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenEncryptedDatabaseHasNoMigrationArtifacts_ReturnsCompletedWithoutFindings()
    {
        // Arrange
        using var fixture = new MigrationHealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        MigrationLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthSourceId.MigrationLifecycle,
            result.SourceId);

        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            result.Completion);

        Assert.Empty(result.Findings);

        // The existing coordinator creates or opens this file to serialize
        // inspection. Its presence alone must never become a finding.
        Assert.True(
            File.Exists(fixture.InitializationLockPath));
    }

    /// <summary>
    /// Verifies that a retained backup positively identified as plaintext
    /// produces a verified unsafe finding and remains untouched.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenPlaintextMigrationBackupIsRetained_ReturnsVerifiedUnsafeFindingAndPreservesBackup()
    {
        // Arrange
        using var fixture = new MigrationHealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        byte[] plaintextBackup =
            "SQLite format 3\0"u8.ToArray();

        await File.WriteAllBytesAsync(
            fixture.MigrationBackupPath,
            plaintextBackup,
            TestContext.Current.CancellationToken);

        MigrationLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        byte[] retainedBackup =
            await File.ReadAllBytesAsync(
                fixture.MigrationBackupPath,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            result.Completion);

        VaultHealthFinding finding =
            Assert.Single(result.Findings);

        Assert.Equal(
            VaultHealthDiagnosticCode.MigrationPlaintextBackupRetained,
            finding.DiagnosticCode);

        Assert.Equal(
            VaultHealthEvidenceConfidence.Verified,
            finding.EvidenceConfidence);

        Assert.Equal(
            VaultHealthFindingSeverity.Unsafe,
            finding.Severity);

        Assert.Equal(
            VaultHealthRecommendedAction.StopAndInvestigate,
            finding.RecommendedAction);

        Assert.True(
            File.Exists(fixture.MigrationBackupPath));

        Assert.Equal(
            plaintextBackup,
            retainedBackup);
    }

    /// <summary>
    /// Verifies that a residual migration staging file is reported as
    /// ambiguous and is neither deleted nor modified.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenMigrationStagingFileRemains_ReturnsIncompleteAmbiguousFindingAndPreservesArtifact()
    {
        // Arrange
        using var fixture = new MigrationHealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        byte[] stagingBytes =
            "unclassified migration staging content"u8.ToArray();

        await File.WriteAllBytesAsync(
            fixture.MigrationPath,
            stagingBytes,
            TestContext.Current.CancellationToken);

        MigrationLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        byte[] retainedStagingBytes =
            await File.ReadAllBytesAsync(
                fixture.MigrationPath,
                TestContext.Current.CancellationToken);

        // Assert
        AssertAmbiguousMigrationEvidence(result);

        Assert.True(
            File.Exists(fixture.MigrationPath));

        Assert.Equal(
            stagingBytes,
            retainedStagingBytes);
    }

    /// <summary>
    /// Verifies that a residual backup not positively identified as
    /// plaintext is treated as ambiguous rather than as a healthy state.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenMigrationBackupIsNotVerifiedPlaintext_ReturnsIncompleteAmbiguousFinding()
    {
        // Arrange
        using var fixture = new MigrationHealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        byte[] backupBytes =
            "unclassified retained backup content"u8.ToArray();

        await File.WriteAllBytesAsync(
            fixture.MigrationBackupPath,
            backupBytes,
            TestContext.Current.CancellationToken);

        MigrationLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        byte[] retainedBackupBytes =
            await File.ReadAllBytesAsync(
                fixture.MigrationBackupPath,
                TestContext.Current.CancellationToken);

        // Assert
        AssertAmbiguousMigrationEvidence(result);

        Assert.True(
            File.Exists(fixture.MigrationBackupPath));

        Assert.Equal(
            backupBytes,
            retainedBackupBytes);
    }

    /// <summary>
    /// Verifies that a plaintext backup paired with a plaintext canonical database
    /// remains incomplete pre-promotion evidence rather than a verified post-migration residual.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenCanonicalDatabaseIsPlaintextAndPlaintextBackupRemains_ReturnsIncompleteAmbiguousFinding()
    {
        // Arrange
        using var fixture = new MigrationHealthCheckTestFixture();

        await fixture.CreatePlaintextDatabaseAsync();

        byte[] plaintextBackup =
            "SQLite format 3\0"u8.ToArray();

        await File.WriteAllBytesAsync(
            fixture.MigrationBackupPath,
            plaintextBackup,
            TestContext.Current.CancellationToken);

        MigrationLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        byte[] retainedBackup =
            await File.ReadAllBytesAsync(
                fixture.MigrationBackupPath,
                TestContext.Current.CancellationToken);

        // Assert
        AssertAmbiguousMigrationEvidence(result);

        Assert.True(
            File.Exists(fixture.DataPaths.DatabasePath));

        Assert.True(
            File.Exists(fixture.MigrationBackupPath));

        Assert.Equal(
            plaintextBackup,
            retainedBackup);
    }

    /// <summary>
    /// Verifies that a plaintext backup without a canonical database
    /// remains incomplete evidence because migration authority is unresolved.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenCanonicalDatabaseIsMissingAndPlaintextBackupRemains_ReturnsIncompleteAmbiguousFinding()
    {
        // Arrange
        using var fixture = new MigrationHealthCheckTestFixture();

        byte[] plaintextBackup =
            "SQLite format 3\0"u8.ToArray();

        await File.WriteAllBytesAsync(
            fixture.MigrationBackupPath,
            plaintextBackup,
            TestContext.Current.CancellationToken);

        MigrationLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        byte[] retainedBackup =
            await File.ReadAllBytesAsync(
                fixture.MigrationBackupPath,
                TestContext.Current.CancellationToken);

        // Assert
        AssertAmbiguousMigrationEvidence(result);

        Assert.False(
            File.Exists(fixture.DataPaths.DatabasePath));

        Assert.True(
            File.Exists(fixture.MigrationBackupPath));

        Assert.Equal(
            plaintextBackup,
            retainedBackup);
    }

    /// <summary>
    /// Verifies that an unreadable migration backup produces incomplete,
    /// unverified evidence and is neither deleted nor modified.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenMigrationBackupCannotBeRead_ReturnsIncompleteAmbiguousFindingAndPreservesBackup()
    {
        // Arrange
        using var fixture = new MigrationHealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        byte[] plaintextBackup =
            "SQLite format 3\0"u8.ToArray();

        await File.WriteAllBytesAsync(
            fixture.MigrationBackupPath,
            plaintextBackup,
            TestContext.Current.CancellationToken);

        MigrationLifecycleHealthCheckSource source =
            fixture.CreateSource();

        VaultHealthSourceResult result;

        // Act: deny the detector's independent read while allowing the
        // coordinator and exact-path metadata inspection to proceed.
        await using (var backupAccessBlocker = new FileStream(
            fixture.MigrationBackupPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.None,
            bufferSize: 1,
            options: FileOptions.Asynchronous))
        {
            result = await source.AssessAsync(
                TestContext.Current.CancellationToken);
        }

        byte[] retainedBackup =
            await File.ReadAllBytesAsync(
                fixture.MigrationBackupPath,
                TestContext.Current.CancellationToken);

        // Assert
        AssertAmbiguousMigrationEvidence(result);

        Assert.True(
            File.Exists(fixture.MigrationBackupPath));

        Assert.Equal(
            plaintextBackup,
            retainedBackup);
    }
    /// <summary>
    /// Verifies that a canonical database still identified as plaintext
    /// after initialization does not produce a healthy migration result.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenCanonicalDatabaseIsStillPlaintext_ReturnsIncompleteAmbiguousFinding()
    {
        // Arrange
        using var fixture = new MigrationHealthCheckTestFixture();

        await fixture.CreatePlaintextDatabaseAsync();

        MigrationLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        // Assert
        AssertAmbiguousMigrationEvidence(result);

        Assert.True(
            File.Exists(fixture.DataPaths.DatabasePath));
    }

    /// <summary>
    /// Verifies that a directory occupying a known migration artifact path
    /// is classified as ambiguous without traversing or changing it.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenMigrationArtifactPathIsDirectory_ReturnsIncompleteAmbiguousFinding()
    {
        // Arrange
        using var fixture = new MigrationHealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        Directory.CreateDirectory(
            fixture.MigrationBackupPath);

        MigrationLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        // Assert
        AssertAmbiguousMigrationEvidence(result);

        Assert.True(
            Directory.Exists(fixture.MigrationBackupPath));
    }

    /// <summary>
    /// Verifies that a missing canonical database produces incomplete
    /// evidence without creating a replacement database.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenCanonicalDatabaseIsMissing_ReturnsIncompleteWithoutCreatingDatabase()
    {
        // Arrange
        using var fixture = new MigrationHealthCheckTestFixture();

        MigrationLifecycleHealthCheckSource source =
            fixture.CreateSource();

        Assert.False(
            File.Exists(fixture.DataPaths.DatabasePath));

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthSourceCompletion.Incomplete,
            result.Completion);

        Assert.Empty(result.Findings);

        Assert.False(
            File.Exists(fixture.DataPaths.DatabasePath));
    }

    /// <summary>
    /// Verifies that migration inspection waits for the authoritative
    /// initialization coordinator and propagates cancellation while
    /// that coordinator is contended.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenInitializationCoordinatorIsContended_PropagatesCancellation()
    {
        // Arrange
        using var fixture = new MigrationHealthCheckTestFixture();

        await fixture.CreateEncryptedDatabaseAsync();

        MigrationLifecycleHealthCheckSource source =
            fixture.CreateSource();

        await using var initializationLock =
            new FileStream(
                fixture.InitializationLockPath,
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                options: FileOptions.Asynchronous);

        using var cancellationTokenSource =
            new CancellationTokenSource(
                TimeSpan.FromMilliseconds(250));

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => source.AssessAsync(
                cancellationTokenSource.Token));

        // Assert
        Assert.True(
            File.Exists(fixture.DataPaths.DatabasePath));

        Assert.False(
            File.Exists(fixture.MigrationPath));

        Assert.False(
            File.Exists(fixture.MigrationBackupPath));
    }

    /// <summary>
    /// Verifies the controlled metadata used for an ambiguous migration
    /// artifact finding.
    /// </summary>
    /// <param name="result">
    /// The result produced by the migration lifecycle source.
    /// </param>
    private static void AssertAmbiguousMigrationEvidence(
        VaultHealthSourceResult result)
    {
        Assert.Equal(
            VaultHealthSourceId.MigrationLifecycle,
            result.SourceId);

        Assert.Equal(
            VaultHealthSourceCompletion.Incomplete,
            result.Completion);

        VaultHealthFinding finding =
            Assert.Single(result.Findings);

        Assert.Equal(
            VaultHealthFindingCategory.MigrationLifecycle,
            finding.Category);

        Assert.Equal(
            VaultHealthDiagnosticCode.MigrationArtifactAmbiguous,
            finding.DiagnosticCode);

        Assert.Equal(
            VaultHealthEvidenceConfidence.Unverified,
            finding.EvidenceConfidence);

        Assert.Equal(
            VaultHealthFindingSeverity.Informational,
            finding.Severity);

        Assert.Equal(
            VaultHealthRecommendedAction.SafeToContinue,
            finding.RecommendedAction);
    }

    /// <summary>
    /// Provides an isolated vault directory and the production migration
    /// lifecycle services required by one focused source test.
    /// </summary>
    private sealed class MigrationHealthCheckTestFixture : IDisposable
    {
        /// <summary>
        /// Owns the isolated filesystem directory created and removed by this fixture.
        /// </summary>
        private readonly string _temporaryDirectory;

        /// <summary>
        /// Gets the configured canonical vault paths.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the exact staging path used by DatabaseInitializer.
        /// </summary>
        public string MigrationPath =>
            DataPaths.DatabasePath + ".migration";

        /// <summary>
        /// Gets the exact retained-backup path used by DatabaseInitializer.
        /// </summary>
        public string MigrationBackupPath =>
            DataPaths.DatabasePath + ".migration-backup";

        /// <summary>
        /// Gets the initialization coordinator's lock-file path.
        /// </summary>
        public string InitializationLockPath =>
            DataPaths.DatabasePath + ".initialization.lock";

        /// <summary>
        /// Initializes an isolated vault test directory.
        /// </summary>
        public MigrationHealthCheckTestFixture()
        {
            _temporaryDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    "DeskVaultTests",
                    Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(
                _temporaryDirectory);

            DataPaths =
                new DeskVaultDataPaths(
                    _temporaryDirectory);
        }

        /// <summary>
        /// Constructs the migration health source using the same
        /// Infrastructure services registered by production.
        /// </summary>
        /// <returns>
        /// A source bound to this fixture's vault paths.
        /// </returns>
        public MigrationLifecycleHealthCheckSource CreateSource()
        {
            return new MigrationLifecycleHealthCheckSource(
                DataPaths,
                new SqliteDatabaseFormatDetector(),
                new VaultInitializationCoordinator(DataPaths));
        }

        /// <summary>
        /// Creates a canonical database file whose header is not
        /// identified as plaintext SQLite by the production detector.
        /// </summary>
        public Task CreateEncryptedDatabaseAsync()
        {
            byte[] encryptedDatabaseFixture =
                [0x91, 0xA7, 0xC3, 0xD5, 0xE9, 0xF1, 0x27, 0x4B];

            return File.WriteAllBytesAsync(
                DataPaths.DatabasePath,
                encryptedDatabaseFixture,
                TestContext.Current.CancellationToken);
        }

        /// <summary>
        /// Creates a canonical database file with the standard
        /// plaintext SQLite header.
        /// </summary>
        public Task CreatePlaintextDatabaseAsync()
        {
            byte[] plaintextDatabaseFixture =
                "SQLite format 3\0"u8.ToArray();

            return File.WriteAllBytesAsync(
                DataPaths.DatabasePath,
                plaintextDatabaseFixture,
                TestContext.Current.CancellationToken);
        }

        /// <summary>
        /// Removes the isolated vault directory after the test completes.
        /// </summary>
        public void Dispose()
        {
            if (Directory.Exists(_temporaryDirectory))
            {
                Directory.Delete(
                    _temporaryDirectory,
                    recursive: true);
            }
        }
    }
}
