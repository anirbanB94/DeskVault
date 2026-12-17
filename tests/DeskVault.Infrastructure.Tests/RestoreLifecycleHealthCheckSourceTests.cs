using DeskVault.Application;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Security.Authentication;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Security.Cryptography;
using System.Text.Json;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies restore lifecycle health evidence against the production
/// journal, path-resolver and active-use admission implementations.
/// </summary>
/// <remarks>
/// The fixture acquires the real host-owned shared admission lease before
/// invoking the health source. Contradictory durable files are injected
/// directly only in the tests that exercise fail-closed post-admission
/// observations; production restore writers continue to use their existing
/// maintenance and journal contracts.
/// </remarks>
public sealed class RestoreLifecycleHealthCheckSourceTests
{
    /// <summary>
    /// Reuses the JSON serializer configuration for durable restore metadata fixtures.
    /// </summary>
    private static readonly JsonSerializerOptions SerializerOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true
    };
    /// <summary>
    /// Verifies that the source identifies the restore lifecycle
    /// as its authoritative evidence domain.
    /// </summary>
    [Fact]
    public async Task SourceId_ReturnsRestoreLifecycle()
    {
        // Arrange
        await using var fixture = new RestoreHealthCheckTestFixture();

        RestoreLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceId sourceId = source.SourceId;

        // Assert
        Assert.Equal(
            VaultHealthSourceId.RestoreLifecycle,
            sourceId);
    }

    /// <summary>
    /// Verifies that an empty restore state completes successfully after
    /// the production startup-admission service returns its shared lease.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenRestoreLifecycleIsClean_ReturnsCompletedWithoutFindingsAndRetainsSharedAdmission()
    {
        // Arrange
        await using var fixture =
            new RestoreHealthCheckTestFixture();

        await using IAsyncDisposable sharedAdmission =
            await fixture.AcquireNormalAdmissionAsync(
                TestContext.Current.CancellationToken);

        RestoreLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthSourceId.RestoreLifecycle,
            result.SourceId);

        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            result.Completion);

        Assert.Empty(result.Findings);

        await fixture.AssertSharedAdmissionRemainsHeldAsync(
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that a valid restore journal appearing after successful
    /// admission is reported as an unsafe contradiction without modifying
    /// the durable journal.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenValidJournalRemainsAfterAdmission_ReturnsVerifiedUnsafeFindingWithoutMutation()
    {
        // Arrange
        await using var fixture =
            new RestoreHealthCheckTestFixture();

        await using IAsyncDisposable sharedAdmission =
            await fixture.AcquireNormalAdmissionAsync(
                TestContext.Current.CancellationToken);

        VaultRestoreJournal journal =
            CreateJournal();

        await fixture.WriteJournalEvidenceAsync(
            journal,
            TestContext.Current.CancellationToken);

        byte[] originalJournalBytes =
            await File.ReadAllBytesAsync(
                fixture.JournalPath,
                TestContext.Current.CancellationToken);

        RestoreLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        byte[] resultingJournalBytes =
            await File.ReadAllBytesAsync(
                fixture.JournalPath,
                TestContext.Current.CancellationToken);

        // Assert
        AssertUnexpectedRestoreState(result);

        Assert.Equal(
            originalJournalBytes,
            resultingJournalBytes);

        await fixture.AssertSharedAdmissionRemainsHeldAsync(
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that a valid preparation intent remaining after successful
    /// admission is reported as an unsafe contradiction without retiring
    /// or modifying the intent.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenValidPreparationIntentRemainsAfterAdmission_ReturnsVerifiedUnsafeFindingWithoutMutation()
    {
        // Arrange
        await using var fixture =
            new RestoreHealthCheckTestFixture();

        await using IAsyncDisposable sharedAdmission =
            await fixture.AcquireNormalAdmissionAsync(
                TestContext.Current.CancellationToken);

        VaultRestorePreparationIntent intent =
            CreatePreparationIntent();

        await fixture.WritePreparationIntentEvidenceAsync(
            intent,
            TestContext.Current.CancellationToken);

        byte[] originalIntentBytes =
            await File.ReadAllBytesAsync(
                fixture.PreparationIntentPath,
                TestContext.Current.CancellationToken);

        RestoreLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        byte[] resultingIntentBytes =
            await File.ReadAllBytesAsync(
                fixture.PreparationIntentPath,
                TestContext.Current.CancellationToken);

        // Assert
        AssertUnexpectedRestoreState(result);

        Assert.Equal(
            originalIntentBytes,
            resultingIntentBytes);

        await fixture.AssertSharedAdmissionRemainsHeldAsync(
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that an unowned artifact in a restore staging root is
    /// classified through the existing no-orphan rule without being
    /// deleted, adopted or changed.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenUnownedRestoreArtifactRemains_ReturnsVerifiedUnsafeFindingWithoutMutation()
    {
        // Arrange
        await using var fixture =
            new RestoreHealthCheckTestFixture();

        await using IAsyncDisposable sharedAdmission =
            await fixture.AcquireNormalAdmissionAsync(
                TestContext.Current.CancellationToken);

        byte[] orphanContent =
            "unowned restore artifact fixture"u8.ToArray();

        await fixture.WriteUnownedRestoreArtifactAsync(
            orphanContent,
            TestContext.Current.CancellationToken);

        string orphanPath =
            fixture.UnownedRestoreArtifactPath;

        byte[] originalArtifactBytes =
            await File.ReadAllBytesAsync(
                orphanPath,
                TestContext.Current.CancellationToken);

        RestoreLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result =
            await source.AssessAsync(
                TestContext.Current.CancellationToken);

        byte[] resultingArtifactBytes =
            await File.ReadAllBytesAsync(
                orphanPath,
                TestContext.Current.CancellationToken);

        // Assert
        AssertUnexpectedRestoreState(result);

        Assert.True(
            File.Exists(orphanPath));

        Assert.Equal(
            originalArtifactBytes,
            resultingArtifactBytes);

        await fixture.AssertSharedAdmissionRemainsHeldAsync(
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that an inaccessible journal produces incomplete,
    /// unverified evidence rather than a confirmed unsafe finding.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenJournalCannotBeRead_ReturnsIncompleteEvidenceUnavailableAndPreservesSharedAdmission()
    {
        // Arrange
        await using var fixture =
            new RestoreHealthCheckTestFixture();

        await using IAsyncDisposable sharedAdmission =
            await fixture.AcquireNormalAdmissionAsync(
                TestContext.Current.CancellationToken);

        VaultRestoreJournal journal =
            CreateJournal();

        await fixture.WriteJournalEvidenceAsync(
            journal,
            TestContext.Current.CancellationToken);

        byte[] originalJournalBytes =
            await File.ReadAllBytesAsync(
                fixture.JournalPath,
                TestContext.Current.CancellationToken);

        RestoreLifecycleHealthCheckSource source =
            fixture.CreateSource();

        // Act
        VaultHealthSourceResult result;

        await using (var journalAccessBlocker =
            new FileStream(
                fixture.JournalPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.None))
        {
            result = await source.AssessAsync(
                TestContext.Current.CancellationToken);
        }

        // The exclusive file handle is released before the preservation assertions.
        // Assert
        AssertEvidenceUnavailable(result);

        Assert.True(
            File.Exists(fixture.JournalPath));

        Assert.Equal(
            originalJournalBytes,
            await File.ReadAllBytesAsync(
                fixture.JournalPath,
                TestContext.Current.CancellationToken));

        await fixture.AssertSharedAdmissionRemainsHeldAsync(
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that a valid preparation intent remains a verified
    /// contradiction when the journal is unreadable, while the source
    /// correctly marks the overall evidence incomplete.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenJournalCannotBeReadButValidPreparationIntentRemains_PreservesVerifiedFindingAndReportsIncomplete()
    {
        // Arrange
        await using var fixture =
            new RestoreHealthCheckTestFixture();

        await using IAsyncDisposable sharedAdmission =
            await fixture.AcquireNormalAdmissionAsync(
                TestContext.Current.CancellationToken);

        VaultRestoreJournal journal =
            CreateJournal();

        VaultRestorePreparationIntent preparationIntent =
            CreatePreparationIntent();

        await fixture.WriteJournalEvidenceAsync(
            journal,
            TestContext.Current.CancellationToken);

        await fixture.WritePreparationIntentEvidenceAsync(
            preparationIntent,
            TestContext.Current.CancellationToken);

        byte[] originalJournalBytes =
            await File.ReadAllBytesAsync(
                fixture.JournalPath,
                TestContext.Current.CancellationToken);

        byte[] originalIntentBytes =
            await File.ReadAllBytesAsync(
                fixture.PreparationIntentPath,
                TestContext.Current.CancellationToken);

        RestoreLifecycleHealthCheckSource source =
            fixture.CreateSource();

        VaultHealthSourceResult result;

        // Act: block journal reads while leaving the preparation intent readable.
        using (var journalAccessBlocker = new FileStream(
            fixture.JournalPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.None))
        {
            result = await source.AssessAsync(
                TestContext.Current.CancellationToken);
        }

        // Assert: the valid intent is retained as verified evidence, but the
        // unreadable journal prevents the source from claiming full completion.
        Assert.Equal(
            VaultHealthSourceId.RestoreLifecycle,
            result.SourceId);

        Assert.Equal(
            VaultHealthSourceCompletion.Incomplete,
            result.Completion);

        Assert.Collection(
            result.Findings,
            unexpectedFinding =>
            {
                Assert.Equal(
                    VaultHealthDiagnosticCode.RestoreLifecycleStateUnexpected,
                    unexpectedFinding.DiagnosticCode);

                Assert.Equal(
                    VaultHealthEvidenceConfidence.Verified,
                    unexpectedFinding.EvidenceConfidence);

                Assert.Equal(
                    VaultHealthFindingSeverity.Unsafe,
                    unexpectedFinding.Severity);

                Assert.Equal(
                    VaultHealthRecommendedAction.StopAndInvestigate,
                    unexpectedFinding.RecommendedAction);
            },
            unavailableFinding =>
            {
                Assert.Equal(
                    VaultHealthDiagnosticCode.RestoreLifecycleEvidenceUnavailable,
                    unavailableFinding.DiagnosticCode);

                Assert.Equal(
                    VaultHealthEvidenceConfidence.Unverified,
                    unavailableFinding.EvidenceConfidence);
            });

        // Neither durable restore artifact may be changed by assessment.
        Assert.Equal(
            originalJournalBytes,
            await File.ReadAllBytesAsync(
                fixture.JournalPath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            originalIntentBytes,
            await File.ReadAllBytesAsync(
                fixture.PreparationIntentPath,
                TestContext.Current.CancellationToken));

        await fixture.AssertSharedAdmissionRemainsHeldAsync(
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies that cancellation is propagated and never converted
    /// into an incomplete health result.
    /// </summary>
    [Fact]
    public async Task AssessAsync_WhenAlreadyCancelled_PropagatesCancellation()
    {
        // Arrange
        await using var fixture =
            new RestoreHealthCheckTestFixture();

        await using IAsyncDisposable sharedAdmission =
            await fixture.AcquireNormalAdmissionAsync(
                TestContext.Current.CancellationToken);

        RestoreLifecycleHealthCheckSource source =
            fixture.CreateSource();

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => source.AssessAsync(
                cancellationTokenSource.Token));

        // Assert
        await fixture.AssertSharedAdmissionRemainsHeldAsync(
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Verifies the complete controlled metadata for a verified
    /// unexpected restore lifecycle state.
    /// </summary>
    /// <param name="result">
    /// The restore lifecycle source result under test.
    /// </param>
    private static void AssertUnexpectedRestoreState(
        VaultHealthSourceResult result)
    {
        Assert.Equal(
            VaultHealthSourceId.RestoreLifecycle,
            result.SourceId);

        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            result.Completion);

        VaultHealthFinding finding =
            Assert.Single(result.Findings);

        Assert.Equal(
            VaultHealthFindingCategory.RestoreLifecycle,
            finding.Category);

        Assert.Equal(
            VaultHealthDiagnosticCode.RestoreLifecycleStateUnexpected,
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
    }

    /// <summary>
    /// Verifies the controlled metadata used when restore evidence
    /// cannot be read reliably.
    /// </summary>
    /// <param name="result">
    /// The incomplete restore lifecycle source result.
    /// </param>
    private static void AssertEvidenceUnavailable(
        VaultHealthSourceResult result)
    {
        Assert.Equal(
            VaultHealthSourceId.RestoreLifecycle,
            result.SourceId);

        Assert.Equal(
            VaultHealthSourceCompletion.Incomplete,
            result.Completion);

        VaultHealthFinding finding =
            Assert.Single(result.Findings);

        Assert.Equal(
            VaultHealthFindingCategory.RestoreLifecycle,
            finding.Category);

        Assert.Equal(
            VaultHealthDiagnosticCode.RestoreLifecycleEvidenceUnavailable,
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
    /// Creates a valid journal fixture with unique identifiers and valid
    /// non-secret database fingerprints.
    /// </summary>
    /// <returns>A validated Prepared-phase journal.</returns>
    private static VaultRestoreJournal CreateJournal()
    {
        string vaultIdentity =
            Convert.ToHexString(
                SHA256.HashData(
                    "DeskVault restore health test identity"u8));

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
    /// Creates a valid write-ahead preparation intent with unique identifiers
    /// and a valid canonical database fingerprint.
    /// </summary>
    /// <returns>A validated preparation intent.</returns>
    private static VaultRestorePreparationIntent CreatePreparationIntent()
    {
        return VaultRestorePreparationIntent.Create(
            operationId: Guid.NewGuid(),
            requestedCandidateDirectoryId: Guid.NewGuid(),
            previousCandidateDirectoryId: Guid.NewGuid(),
            previousBackupId: Guid.NewGuid(),
            canonicalDatabaseSha256: new string('A', 64),
            createdAtUtc: DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Owns a production-composed service provider and isolated vault root
    /// for restore lifecycle health-source tests.
    /// </summary>
    private sealed class RestoreHealthCheckTestFixture : IAsyncDisposable
    {
        /// <summary>
        /// Owns the isolated filesystem root for this fixture.
        /// </summary>
        private readonly string _temporaryRoot;

        /// <summary>
        /// Provides the production-composed restore services used by the fixture.
        /// </summary>
        private readonly ServiceProvider _serviceProvider;

        /// <summary>
        /// Gets the configured vault paths.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the durable restore-journal directory.
        /// </summary>
        public string JournalDirectory =>
            Path.Combine(
                DataPaths.RootDirectory,
                "Security",
                "Coordination",
                "VaultRestore");

        /// <summary>
        /// Gets the exact durable restore-journal file path.
        /// </summary>
        public string JournalPath =>
            Path.Combine(
                JournalDirectory,
                "restore.journal");

        /// <summary>
        /// Gets the exact durable preparation-intent file path.
        /// </summary>
        public string PreparationIntentPath =>
            Path.Combine(
                JournalDirectory,
                "restore.preparation");

        /// <summary>
        /// Gets the known restore staging root.
        /// </summary>
        public string RestoreStagingRoot =>
            Path.Combine(
                DataPaths.RootDirectory,
                ".DeskVault-Restore");

        /// <summary>
        /// Gets the deliberately unowned artifact path used by one test.
        /// </summary>
        public string UnownedRestoreArtifactPath =>
            Path.Combine(
                RestoreStagingRoot,
                "unowned-test-artifact.bin");

        /// <summary>
        /// Initializes the isolated root and production Infrastructure services.
        /// </summary>
        public RestoreHealthCheckTestFixture()
        {
            _temporaryRoot =
                Path.Combine(
                    Path.GetTempPath(),
                    nameof(RestoreLifecycleHealthCheckSourceTests),
                    Guid.NewGuid().ToString("N"));

            Directory.CreateDirectory(
                _temporaryRoot);

            DataPaths =
                new DeskVaultDataPaths(
                    _temporaryRoot);

            var services =
                new ServiceCollection();

            services.AddSingleton<IWindowsHelloWindowHandleProvider>(
                Mock.Of<IWindowsHelloWindowHandleProvider>());

            services.AddLogging();

            services.AddSingleton(DataPaths);

            services.AddApplication();

            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            _serviceProvider =
                services.BuildServiceProvider();
        }

        /// <summary>
        /// Acquires normal host-owned shared active-use admission using
        /// the production startup recovery coordinator.
        /// </summary>
        /// <param name="cancellationToken">
        /// The token used by startup admission.
        /// </param>
        /// <returns>The caller-owned shared admission lease.</returns>
        public Task<IAsyncDisposable> AcquireNormalAdmissionAsync(
            CancellationToken cancellationToken)
        {
            return _serviceProvider
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);
        }

        /// <summary>
        /// Constructs the health source with the same journal store and
        /// operation path resolver used by production restore orchestration.
        /// </summary>
        /// <returns>The restore lifecycle health evidence source.</returns>
        public RestoreLifecycleHealthCheckSource CreateSource()
        {
            return new RestoreLifecycleHealthCheckSource(
                _serviceProvider.GetRequiredService<VaultRestoreJournalStore>(),
                _serviceProvider.GetRequiredService<VaultRestoreOperationPathResolver>());
        }

        /// <summary>
        /// Injects one valid durable journal after shared admission has
        /// been obtained. This is test-only fault injection and bypasses
        /// production journal writers to simulate contradictory post-admission
        /// evidence without violating their exclusive-maintenance contract.
        /// </summary>
        /// <param name="journal">The valid journal to serialize.</param>
        /// <param name="cancellationToken">The file-write cancellation token.</param>
        public async Task WriteJournalEvidenceAsync(
            VaultRestoreJournal journal,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(journal);

            Directory.CreateDirectory(
                JournalDirectory);

            byte[] serializedJournal =
                JsonSerializer.SerializeToUtf8Bytes(
                    journal,
                    SerializerOptions);

            try
            {
                await File.WriteAllBytesAsync(
                    JournalPath,
                    serializedJournal,
                    cancellationToken);
            }
            finally
            {
                Array.Clear(serializedJournal);
            }
        }

        /// <summary>
        /// Injects one valid durable preparation intent after shared
        /// admission has been obtained. This is test-only fault injection.
        /// </summary>
        /// <param name="intent">The valid preparation intent to serialize.</param>
        /// <param name="cancellationToken">The file-write cancellation token.</param>
        public async Task WritePreparationIntentEvidenceAsync(
            VaultRestorePreparationIntent intent,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(intent);

            Directory.CreateDirectory(
                JournalDirectory);

            byte[] serializedIntent =
                JsonSerializer.SerializeToUtf8Bytes(
                    intent,
                    SerializerOptions);

            try
            {
                await File.WriteAllBytesAsync(
                    PreparationIntentPath,
                    serializedIntent,
                    cancellationToken);
            }
            finally
            {
                Array.Clear(serializedIntent);
            }
        }

        /// <summary>
        /// Injects a non-authoritative file beneath the known restore
        /// staging root after successful admission.
        /// </summary>
        /// <param name="content">The deliberately unowned fixture bytes.</param>
        /// <param name="cancellationToken">The file-write cancellation token.</param>
        public async Task WriteUnownedRestoreArtifactAsync(
            byte[] content,
            CancellationToken cancellationToken)
        {
            ArgumentNullException.ThrowIfNull(content);

            Directory.CreateDirectory(
                RestoreStagingRoot);

            await File.WriteAllBytesAsync(
                UnownedRestoreArtifactPath,
                content,
                cancellationToken);
        }

        /// <summary>
        /// Verifies that the caller's shared lease remains held after the
        /// source assessment by attempting a non-blocking exclusive acquisition.
        /// </summary>
        /// <param name="cancellationToken">
        /// The token used by the exclusive-acquisition probe.
        /// </param>
        public async Task AssertSharedAdmissionRemainsHeldAsync(
            CancellationToken cancellationToken)
        {
            IAsyncDisposable? exclusiveLease =
                await _serviceProvider
                    .GetRequiredService<IVaultMaintenanceCoordinator>()
                    .TryAcquireExclusiveAsync(cancellationToken);

            try
            {
                Assert.Null(exclusiveLease);
            }
            finally
            {
                if (exclusiveLease is not null)
                {
                    await exclusiveLease.DisposeAsync();
                }
            }
        }

        /// <summary>
        /// Disposes the production service provider before removing
        /// the isolated vault root.
        /// </summary>
        public async ValueTask DisposeAsync()
        {
            await _serviceProvider.DisposeAsync();

            if (Directory.Exists(_temporaryRoot))
            {
                Directory.Delete(
                    _temporaryRoot,
                    recursive: true);
            }
        }
    }
}
