using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;
using System.Text.Json;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies the production-composed vault-health assessment across
/// Application orchestration, Infrastructure evidence sources and
/// the existing document-artifact reconciliation capability.
/// </summary>
public sealed class VaultHealthAssessmentIntegrationTests
{
    /// <summary>
    /// Reuses the JSON serializer configuration for durable restore-journal fixtures.
    /// </summary>
    private static readonly JsonSerializerOptions RestoreJournalSerializerOptions =
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            WriteIndented = true
        };

    /// <summary>
    /// Verifies that a newly initialized encrypted vault produces a complete
    /// healthy assessment using every registered production health source,
    /// while preserving the persisted vault files.
    /// </summary>
    [Fact]
    public async Task AssessVaultHealth_WhenProductionComposedEncryptedVaultIsHealthy_ReturnsCompleteHealthyAssessmentWithoutMutatingVault()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        ServiceProvider serviceProvider =
            environment.CreateServiceProvider();

        await EncryptedActiveVaultTestEnvironment.InitializeAsync(
            serviceProvider,
            cancellationToken);

        // Normal active-vault use owns shared admission for the complete
        // assessment, including restore-lifecycle evidence inspection.
        await using IAsyncDisposable activeUseAdmission =
            await serviceProvider
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);

        IVaultHealthCheckSource[] registeredHealthSources =
        [
            .. serviceProvider.GetServices<IVaultHealthCheckSource>()
        ];

        // The production Infrastructure composition must provide the three
        // independent evidence sources in their registered order.
        Assert.Collection(
            registeredHealthSources,
            source => Assert.IsType<ActiveEncryptedDatabaseHealthCheckSource>(
                source),
            source => Assert.IsType<MigrationLifecycleHealthCheckSource>(
                source),
            source => Assert.IsType<RestoreLifecycleHealthCheckSource>(
                source));

        DeskVaultDataPaths dataPaths =
            serviceProvider.GetRequiredService<DeskVaultDataPaths>();

        Assert.True(
            File.Exists(dataPaths.DatabasePath));

        byte[] databaseHashBefore =
            await ComputeSha256Async(
                dataPaths.DatabasePath,
                cancellationToken);

        VaultFileSnapshotEntry[] vaultFilesBefore =
            await CaptureVaultFileSnapshotAsync(
                environment.RootDirectory,
                cancellationToken);

        AssessVaultHealthHandler handler =
            serviceProvider.GetRequiredService<AssessVaultHealthHandler>();

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                cancellationToken);

        // Capture persisted state immediately after the assessment while
        // the normal shared active-use admission is still held.
        byte[] databaseHashAfter =
            await ComputeSha256Async(
                dataPaths.DatabasePath,
                cancellationToken);

        VaultFileSnapshotEntry[] vaultFilesAfter =
            await CaptureVaultFileSnapshotAsync(
                environment.RootDirectory,
                cancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthState.Healthy,
            assessment.State);

        Assert.Equal(
            VaultHealthAssessmentCompleteness.Complete,
            assessment.Completeness);

        Assert.Empty(
            assessment.Findings);

        Assert.Empty(
            assessment.IncompleteSourceIds);

        VaultHealthSourceId[] expectedSourceOrder =
        [
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceId.DocumentArtifactReconciliation,
            VaultHealthSourceId.MigrationLifecycle,
            VaultHealthSourceId.RestoreLifecycle
        ];

        Assert.Equal(
            expectedSourceOrder,
            assessment.SourceResults.Select(
                static result => result.SourceId));

        Assert.All(
            assessment.SourceResults,
            static result =>
                Assert.Equal(
                    VaultHealthSourceCompletion.Completed,
                    result.Completion));

        // The complete assessment must not modify the canonical encrypted
        // database or create, remove or update vault files.
        Assert.Equal(
            databaseHashBefore,
            databaseHashAfter);

        Assert.Equal(
            vaultFilesBefore,
            vaultFilesAfter);
    }

    /// <summary>
    /// Verifies that the production-composed health assessment preserves a
    /// confirmed encrypted-database integrity failure as a complete unsafe result.
    /// </summary>
    [Fact]
    public async Task AssessVaultHealth_WhenEncryptedDatabaseContainsUniqueIndexCorruption_ReturnsVerifiedUnsafeAssessmentWithoutMutatingVault()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        ServiceProvider serviceProvider =
            environment.CreateServiceProvider();

        await EncryptedActiveVaultTestEnvironment.InitializeAsync(
            serviceProvider,
            cancellationToken);

        await using IAsyncDisposable activeUseAdmission =
            await serviceProvider
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);

        DeskVaultDataPaths dataPaths =
            serviceProvider.GetRequiredService<DeskVaultDataPaths>();

        EncryptionKeyMaterial databaseKeyMaterial =
            await serviceProvider
                .GetRequiredService<IDatabaseEncryptionKeyService>()
                .GetKeyAsync(cancellationToken);

        try
        {
            await CreateUniqueIndexIntegrityViolationAsync(
                dataPaths.DatabasePath,
                databaseKeyMaterial.KeyBytes,
                cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseKeyMaterial.KeyBytes);
        }

        byte[] databaseHashBefore =
            await ComputeSha256Async(
                dataPaths.DatabasePath,
                cancellationToken);

        VaultFileSnapshotEntry[] vaultFilesBefore =
            await CaptureVaultFileSnapshotAsync(
                environment.RootDirectory,
                cancellationToken);

        AssessVaultHealthHandler handler =
            serviceProvider.GetRequiredService<AssessVaultHealthHandler>();

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                cancellationToken);

        byte[] databaseHashAfter =
            await ComputeSha256Async(
                dataPaths.DatabasePath,
                cancellationToken);

        VaultFileSnapshotEntry[] vaultFilesAfter =
            await CaptureVaultFileSnapshotAsync(
                environment.RootDirectory,
                cancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthState.Unsafe,
            assessment.State);

        Assert.Equal(
            VaultHealthAssessmentCompleteness.Complete,
            assessment.Completeness);

        Assert.Equal(
            VaultHealthRecommendedAction.StopAndInvestigate,
            assessment.RecommendedAction);

        Assert.Empty(
            assessment.IncompleteSourceIds);

        Assert.Equal(
            4,
            assessment.SourceResults.Count);

        VaultHealthSourceResult databaseResult =
            Assert.Single(
                assessment.SourceResults,
                static result =>
                    result.SourceId == VaultHealthSourceId.DatabaseIntegrity);

        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            databaseResult.Completion);

        VaultHealthFinding databaseFinding =
            Assert.Single(databaseResult.Findings);

        Assert.Equal(
            VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed,
            databaseFinding.DiagnosticCode);

        Assert.Equal(
            VaultHealthEvidenceConfidence.Verified,
            databaseFinding.EvidenceConfidence);

        Assert.Equal(
            VaultHealthFindingSeverity.Unsafe,
            databaseFinding.Severity);

        Assert.Single(assessment.Findings);

        Assert.All(
            assessment.SourceResults,
            static result =>
                Assert.Equal(
                    VaultHealthSourceCompletion.Completed,
                    result.Completion));

        // Health assessment must not repair, rewrite, or replace the
        // deliberately corrupted canonical database or other vault files.
        Assert.Equal(
            databaseHashBefore,
            databaseHashAfter);

        Assert.Equal(
            vaultFilesBefore,
            vaultFilesAfter);
    }

    /// <summary>
    /// Verifies that the production-composed health assessment reports a
    /// missing encrypted document artifact without repairing it or changing
    /// the persisted document metadata.
    /// </summary>
    [Fact]
    public async Task AssessVaultHealth_WhenPersistedDocumentArtifactIsMissing_ReturnsVerifiedWarningWithoutMutatingVault()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        ServiceProvider serviceProvider =
            environment.CreateServiceProvider();

        await EncryptedActiveVaultTestEnvironment.InitializeAsync(
            serviceProvider,
            cancellationToken);

        await using IAsyncDisposable activeUseAdmission =
            await serviceProvider
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);

        string sourceFilePath =
            Path.Combine(
                environment.RootDirectory,
                "pbi213-missing-artifact-source.txt");

        await File.WriteAllTextAsync(
            sourceFilePath,
            "PBI 213 production-composed missing artifact integration test.",
            cancellationToken);

        ImportDocumentResult importResult =
            await serviceProvider
                .GetRequiredService<ImportDocumentHandler>()
                .HandleAsync(
                    new ImportDocumentCommand(
                        sourceFilePath,
                        "PBI 213 Missing Artifact Integration Test"),
                    cancellationToken);

        Assert.Equal(
            ImportDocumentResultStatus.Success,
            importResult.Status);

        Assert.NotNull(
            importResult.DocumentId);

        Guid documentId =
            importResult.DocumentId.Value;

        IDocumentRepository documentRepository =
            serviceProvider.GetRequiredService<IDocumentRepository>();

        var documentBeforeAssessment =
            await documentRepository.GetByIdAsync(
                documentId,
                cancellationToken);

        Assert.NotNull(
            documentBeforeAssessment);

        string artifactPath =
            Path.GetFullPath(
                documentBeforeAssessment.StoredFilePath);

        Assert.True(
            File.Exists(artifactPath));

        // Simulate an externally missing artifact before the assessment.
        // No repair or removal handler is invoked.
        File.Delete(artifactPath);

        Assert.False(
            File.Exists(artifactPath));

        DeskVaultDataPaths dataPaths =
            serviceProvider.GetRequiredService<DeskVaultDataPaths>();

        byte[] databaseHashBefore =
            await ComputeSha256Async(
                dataPaths.DatabasePath,
                cancellationToken);

        VaultFileSnapshotEntry[] vaultFilesBefore =
            await CaptureVaultFileSnapshotAsync(
                environment.RootDirectory,
                cancellationToken);

        AssessVaultHealthHandler handler =
            serviceProvider.GetRequiredService<AssessVaultHealthHandler>();

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                cancellationToken);

        byte[] databaseHashAfter =
            await ComputeSha256Async(
                dataPaths.DatabasePath,
                cancellationToken);

        VaultFileSnapshotEntry[] vaultFilesAfter =
            await CaptureVaultFileSnapshotAsync(
                environment.RootDirectory,
                cancellationToken);

        var documentAfterAssessment =
            await documentRepository.GetByIdAsync(
                documentId,
                cancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthState.Warning,
            assessment.State);

        Assert.Equal(
            VaultHealthAssessmentCompleteness.Complete,
            assessment.Completeness);

        Assert.Equal(
            VaultHealthRecommendedAction.ContinueWithCaution,
            assessment.RecommendedAction);

        Assert.Empty(
            assessment.IncompleteSourceIds);

        Assert.Equal(
            4,
            assessment.SourceResults.Count);

        VaultHealthSourceResult reconciliationResult =
            Assert.Single(
                assessment.SourceResults,
                static result =>
                    result.SourceId ==
                        VaultHealthSourceId.DocumentArtifactReconciliation);

        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            reconciliationResult.Completion);

        VaultHealthFinding missingArtifactFinding =
            Assert.Single(reconciliationResult.Findings);

        Assert.Equal(
            VaultHealthDiagnosticCode.DocumentArtifactMissing,
            missingArtifactFinding.DiagnosticCode);

        Assert.Equal(
            VaultHealthEvidenceConfidence.Verified,
            missingArtifactFinding.EvidenceConfidence);

        Assert.Equal(
            VaultHealthFindingSeverity.Warning,
            missingArtifactFinding.Severity);

        Assert.Single(assessment.Findings);

        Assert.All(
            assessment.SourceResults,
            static result =>
                Assert.Equal(
                    VaultHealthSourceCompletion.Completed,
                    result.Completion));

        // The finding must not trigger automatic repair or metadata deletion.
        Assert.False(
            File.Exists(artifactPath));

        Assert.NotNull(
            documentAfterAssessment);

        Assert.Equal(
            documentBeforeAssessment.Id,
            documentAfterAssessment.Id);

        Assert.Equal(
            documentBeforeAssessment.Sha256Hash,
            documentAfterAssessment.Sha256Hash);

        Assert.Equal(
            documentBeforeAssessment.StoredFilePath,
            documentAfterAssessment.StoredFilePath);

        Assert.Equal(
            documentBeforeAssessment.DisplayName,
            documentAfterAssessment.DisplayName);

        Assert.Equal(
            databaseHashBefore,
            databaseHashAfter);

        Assert.Equal(
            vaultFilesBefore,
            vaultFilesAfter);
    }

    /// <summary>
    /// Verifies that a retained migration staging artifact is detected by
    /// the production migration source and produces an incomplete,
    /// indeterminate aggregate without changing persisted vault files.
    /// </summary>
    [Fact]
    public async Task AssessVaultHealth_WhenMigrationStagingArtifactRemains_ReturnsIncompleteIndeterminateAssessmentWithoutMutatingVault()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        ServiceProvider serviceProvider =
            environment.CreateServiceProvider();

        await EncryptedActiveVaultTestEnvironment.InitializeAsync(
            serviceProvider,
            cancellationToken);

        await using IAsyncDisposable activeUseAdmission =
            await serviceProvider
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);

        DeskVaultDataPaths dataPaths =
            serviceProvider.GetRequiredService<DeskVaultDataPaths>();

        string migrationPath =
            dataPaths.DatabasePath + ".migration";

        byte[] migrationStagingBytes =
            "unclassified migration staging content for PBI 213"u8.ToArray();

        await File.WriteAllBytesAsync(
            migrationPath,
            migrationStagingBytes,
            cancellationToken);

        byte[] databaseHashBefore =
            await ComputeSha256Async(
                dataPaths.DatabasePath,
                cancellationToken);

        VaultFileSnapshotEntry[] vaultFilesBefore =
            await CaptureVaultFileSnapshotAsync(
                environment.RootDirectory,
                cancellationToken);

        AssessVaultHealthHandler handler =
            serviceProvider.GetRequiredService<AssessVaultHealthHandler>();

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                cancellationToken);

        byte[] databaseHashAfter =
            await ComputeSha256Async(
                dataPaths.DatabasePath,
                cancellationToken);

        VaultFileSnapshotEntry[] vaultFilesAfter =
            await CaptureVaultFileSnapshotAsync(
                environment.RootDirectory,
                cancellationToken);

        byte[] retainedMigrationBytes =
            await File.ReadAllBytesAsync(
                migrationPath,
                cancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthState.Indeterminate,
            assessment.State);

        Assert.Equal(
            VaultHealthAssessmentCompleteness.Incomplete,
            assessment.Completeness);

        Assert.Equal(
            VaultHealthRecommendedAction.ContinueWithCaution,
            assessment.RecommendedAction);

        Assert.Equal(
            VaultHealthSourceId.MigrationLifecycle,
            Assert.Single(assessment.IncompleteSourceIds));

        Assert.Equal(
            4,
            assessment.SourceResults.Count);

        VaultHealthSourceResult migrationResult =
            Assert.Single(
                assessment.SourceResults,
                static result =>
                    result.SourceId == VaultHealthSourceId.MigrationLifecycle);

        Assert.Equal(
            VaultHealthSourceCompletion.Incomplete,
            migrationResult.Completion);

        VaultHealthFinding migrationFinding =
            Assert.Single(migrationResult.Findings);

        Assert.Equal(
            VaultHealthDiagnosticCode.MigrationArtifactAmbiguous,
            migrationFinding.DiagnosticCode);

        Assert.Equal(
            VaultHealthEvidenceConfidence.Unverified,
            migrationFinding.EvidenceConfidence);

        Assert.Equal(
            VaultHealthFindingSeverity.Informational,
            migrationFinding.Severity);

        Assert.Equal(
            VaultHealthRecommendedAction.SafeToContinue,
            migrationFinding.RecommendedAction);

        Assert.Single(assessment.Findings);

        Assert.All(
            assessment.SourceResults.Where(
                static result =>
                    result.SourceId != VaultHealthSourceId.MigrationLifecycle),
            static result =>
                Assert.Equal(
                    VaultHealthSourceCompletion.Completed,
                    result.Completion));

        // The assessment must retain the residual artifact and must not
        // rewrite the canonical database or any other vault file.
        Assert.True(
            File.Exists(migrationPath));

        Assert.Equal(
            migrationStagingBytes,
            retainedMigrationBytes);

        Assert.Equal(
            databaseHashBefore,
            databaseHashAfter);

        Assert.Equal(
            vaultFilesBefore,
            vaultFilesAfter);
    }

    /// <summary>
    /// Verifies that a valid restore journal remaining after normal shared
    /// active-use admission is detected by the production restore source.
    /// The assessment must preserve the journal and all other vault files.
    /// </summary>
    [Fact]
    public async Task AssessVaultHealth_WhenRestoreJournalRemainsAfterSharedAdmission_ReturnsVerifiedUnsafeAssessmentWithoutMutatingVault()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        ServiceProvider serviceProvider =
            environment.CreateServiceProvider();

        await EncryptedActiveVaultTestEnvironment.InitializeAsync(
            serviceProvider,
            cancellationToken);

        await using IAsyncDisposable activeUseAdmission =
            await serviceProvider
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);

        string restoreJournalDirectory =
            Path.Combine(
                environment.RootDirectory,
                "Security",
                "Coordination",
                "VaultRestore");

        Directory.CreateDirectory(
            restoreJournalDirectory);

        string restoreJournalPath =
            Path.Combine(
                restoreJournalDirectory,
                "restore.journal");

        string vaultIdentity =
            Convert.ToHexString(
                SHA256.HashData(
                    "DeskVault PBI 213 restore integration identity"u8));

        VaultRestoreJournal journal =
            VaultRestoreJournal.Create(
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



        byte[] originalJournalBytes =
            JsonSerializer.SerializeToUtf8Bytes(
                journal,
                RestoreJournalSerializerOptions);

        await File.WriteAllBytesAsync(
            restoreJournalPath,
            originalJournalBytes,
            cancellationToken);

        DeskVaultDataPaths dataPaths =
            serviceProvider.GetRequiredService<DeskVaultDataPaths>();

        byte[] databaseHashBefore =
            await ComputeSha256Async(
                dataPaths.DatabasePath,
                cancellationToken);

        VaultFileSnapshotEntry[] vaultFilesBefore =
            await CaptureVaultFileSnapshotAsync(
                environment.RootDirectory,
                cancellationToken);

        AssessVaultHealthHandler handler =
            serviceProvider.GetRequiredService<AssessVaultHealthHandler>();

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                cancellationToken);

        byte[] databaseHashAfter =
            await ComputeSha256Async(
                dataPaths.DatabasePath,
                cancellationToken);

        VaultFileSnapshotEntry[] vaultFilesAfter =
            await CaptureVaultFileSnapshotAsync(
                environment.RootDirectory,
                cancellationToken);

        byte[] retainedJournalBytes =
            await File.ReadAllBytesAsync(
                restoreJournalPath,
                cancellationToken);

        // Assert
        Assert.Equal(
            VaultHealthState.Unsafe,
            assessment.State);

        Assert.Equal(
            VaultHealthAssessmentCompleteness.Complete,
            assessment.Completeness);

        Assert.Equal(
            VaultHealthRecommendedAction.StopAndInvestigate,
            assessment.RecommendedAction);

        Assert.Empty(
            assessment.IncompleteSourceIds);

        Assert.Equal(
            4,
            assessment.SourceResults.Count);

        VaultHealthSourceResult restoreResult =
            Assert.Single(
                assessment.SourceResults,
                static result =>
                    result.SourceId == VaultHealthSourceId.RestoreLifecycle);

        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            restoreResult.Completion);

        VaultHealthFinding restoreFinding =
            Assert.Single(restoreResult.Findings);

        Assert.Equal(
            VaultHealthDiagnosticCode.RestoreLifecycleStateUnexpected,
            restoreFinding.DiagnosticCode);

        Assert.Equal(
            VaultHealthEvidenceConfidence.Verified,
            restoreFinding.EvidenceConfidence);

        Assert.Equal(
            VaultHealthFindingSeverity.Unsafe,
            restoreFinding.Severity);

        Assert.Equal(
            VaultHealthRecommendedAction.StopAndInvestigate,
            restoreFinding.RecommendedAction);

        Assert.Single(assessment.Findings);

        Assert.All(
            assessment.SourceResults,
            static result =>
                Assert.Equal(
                    VaultHealthSourceCompletion.Completed,
                    result.Completion));

        // A retained journal is evidence only. The assessment must not
        // recover, retire, replace or otherwise mutate it.
        Assert.True(
            File.Exists(restoreJournalPath));

        Assert.Equal(
            originalJournalBytes,
            retainedJournalBytes);

        Assert.Equal(
            databaseHashBefore,
            databaseHashAfter);

        Assert.Equal(
            vaultFilesBefore,
            vaultFilesAfter);
    }
    /// <summary>
    /// Verifies that a verified missing-document-artifact warning remains
    /// visible when the independent migration source cannot complete its
    /// assessment. The aggregate severity and completeness remain separate.
    /// </summary>
    [Fact]
    public async Task AssessVaultHealth_WhenMigrationEvidenceIsIncompleteAndDocumentArtifactIsMissing_PreservesVerifiedWarningAndReportsIncompleteAssessment()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        ServiceProvider serviceProvider =
            environment.CreateServiceProvider();

        await EncryptedActiveVaultTestEnvironment.InitializeAsync(
            serviceProvider,
            cancellationToken);

        await using IAsyncDisposable activeUseAdmission =
            await serviceProvider
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);

        string sourceFilePath =
            Path.Combine(
                environment.RootDirectory,
                "pbi213-incomplete-migration-missing-artifact-source.txt");

        await File.WriteAllTextAsync(
            sourceFilePath,
            "PBI 213 verified missing artifact with incomplete migration evidence.",
            cancellationToken);

        ImportDocumentResult importResult =
            await serviceProvider
                .GetRequiredService<ImportDocumentHandler>()
                .HandleAsync(
                    new ImportDocumentCommand(
                        sourceFilePath,
                        "PBI 213 Incomplete Migration and Missing Artifact"),
                    cancellationToken);

        Assert.Equal(
            ImportDocumentResultStatus.Success,
            importResult.Status);

        Assert.NotNull(
            importResult.DocumentId);

        Guid documentId =
            importResult.DocumentId.Value;

        IDocumentRepository documentRepository =
            serviceProvider.GetRequiredService<IDocumentRepository>();

        var documentBeforeAssessment =
            await documentRepository.GetByIdAsync(
                documentId,
                cancellationToken);

        Assert.NotNull(
            documentBeforeAssessment);

        string artifactPath =
            Path.GetFullPath(
                documentBeforeAssessment.StoredFilePath);

        Assert.True(
            File.Exists(artifactPath));

        // Inject two independent conditions before the health assessment:
        // 1. The document metadata remains, but its stored artifact is missing.
        // 2. The migration staging artifact is present but cannot be classified.
        File.Delete(artifactPath);

        Assert.False(
            File.Exists(artifactPath));

        DeskVaultDataPaths dataPaths =
            serviceProvider.GetRequiredService<DeskVaultDataPaths>();

        string migrationPath =
            dataPaths.DatabasePath + ".migration";

        byte[] migrationStagingBytes =
            "unclassified migration staging content alongside a verified warning"u8.ToArray();

        await File.WriteAllBytesAsync(
            migrationPath,
            migrationStagingBytes,
            cancellationToken);

        byte[] databaseHashBefore =
            await ComputeSha256Async(
                dataPaths.DatabasePath,
                cancellationToken);

        VaultFileSnapshotEntry[] vaultFilesBefore =
            await CaptureVaultFileSnapshotAsync(
                environment.RootDirectory,
                cancellationToken);

        AssessVaultHealthHandler handler =
            serviceProvider.GetRequiredService<AssessVaultHealthHandler>();

        // Act
        VaultHealthAssessment assessment =
            await handler.HandleAsync(
                new AssessVaultHealthQuery(),
                cancellationToken);

        byte[] databaseHashAfter =
            await ComputeSha256Async(
                dataPaths.DatabasePath,
                cancellationToken);

        VaultFileSnapshotEntry[] vaultFilesAfter =
            await CaptureVaultFileSnapshotAsync(
                environment.RootDirectory,
                cancellationToken);

        var documentAfterAssessment =
            await documentRepository.GetByIdAsync(
                documentId,
                cancellationToken);

        byte[] retainedMigrationBytes =
            await File.ReadAllBytesAsync(
                migrationPath,
                cancellationToken);

        // Assert aggregate severity and completeness independently.
        Assert.Equal(
            VaultHealthState.Warning,
            assessment.State);

        Assert.Equal(
            VaultHealthAssessmentCompleteness.Incomplete,
            assessment.Completeness);

        Assert.Equal(
            VaultHealthRecommendedAction.ContinueWithCaution,
            assessment.RecommendedAction);

        Assert.Equal(
            VaultHealthSourceId.MigrationLifecycle,
            Assert.Single(assessment.IncompleteSourceIds));

        Assert.Equal(
            4,
            assessment.SourceResults.Count);

        // The document reconciliation finding remains independently verified.
        VaultHealthSourceResult reconciliationResult =
            Assert.Single(
                assessment.SourceResults,
                static result =>
                    result.SourceId ==
                        VaultHealthSourceId.DocumentArtifactReconciliation);

        Assert.Equal(
            VaultHealthSourceCompletion.Completed,
            reconciliationResult.Completion);

        VaultHealthFinding missingArtifactFinding =
            Assert.Single(reconciliationResult.Findings);

        Assert.Equal(
            VaultHealthDiagnosticCode.DocumentArtifactMissing,
            missingArtifactFinding.DiagnosticCode);

        Assert.Equal(
            VaultHealthEvidenceConfidence.Verified,
            missingArtifactFinding.EvidenceConfidence);

        Assert.Equal(
            VaultHealthFindingSeverity.Warning,
            missingArtifactFinding.Severity);

        Assert.Equal(
            VaultHealthRecommendedAction.ContinueWithCaution,
            missingArtifactFinding.RecommendedAction);

        // Migration uncertainty remains visible and independently incomplete.
        VaultHealthSourceResult migrationResult =
            Assert.Single(
                assessment.SourceResults,
                static result =>
                    result.SourceId == VaultHealthSourceId.MigrationLifecycle);

        Assert.Equal(
            VaultHealthSourceCompletion.Incomplete,
            migrationResult.Completion);

        VaultHealthFinding migrationFinding =
            Assert.Single(migrationResult.Findings);

        Assert.Equal(
            VaultHealthDiagnosticCode.MigrationArtifactAmbiguous,
            migrationFinding.DiagnosticCode);

        Assert.Equal(
            VaultHealthEvidenceConfidence.Unverified,
            migrationFinding.EvidenceConfidence);

        Assert.Equal(
            VaultHealthFindingSeverity.Informational,
            migrationFinding.Severity);

        // Neither independent finding may disappear from the aggregate.
        Assert.Equal(
            2,
            assessment.Findings.Count);

        Assert.Contains(
            assessment.Findings,
            finding =>
                finding.DiagnosticCode ==
                    VaultHealthDiagnosticCode.DocumentArtifactMissing &&
                finding.EvidenceConfidence ==
                    VaultHealthEvidenceConfidence.Verified &&
                finding.Severity ==
                    VaultHealthFindingSeverity.Warning);

        Assert.Contains(
            assessment.Findings,
            finding =>
                finding.DiagnosticCode ==
                    VaultHealthDiagnosticCode.MigrationArtifactAmbiguous &&
                finding.EvidenceConfidence ==
                    VaultHealthEvidenceConfidence.Unverified);

        Assert.All(
            assessment.SourceResults.Where(
                static result =>
                    result.SourceId != VaultHealthSourceId.MigrationLifecycle),
            static result =>
                Assert.Equal(
                    VaultHealthSourceCompletion.Completed,
                    result.Completion));

        // The assessment must not repair the missing artifact, delete its
        // metadata, or alter the ambiguous migration artifact.
        Assert.False(
            File.Exists(artifactPath));

        Assert.NotNull(
            documentAfterAssessment);

        Assert.Equal(
            documentBeforeAssessment.Id,
            documentAfterAssessment.Id);

        Assert.Equal(
            documentBeforeAssessment.Sha256Hash,
            documentAfterAssessment.Sha256Hash);

        Assert.Equal(
            documentBeforeAssessment.StoredFilePath,
            documentAfterAssessment.StoredFilePath);

        Assert.Equal(
            documentBeforeAssessment.DisplayName,
            documentAfterAssessment.DisplayName);

        Assert.True(
            File.Exists(migrationPath));

        Assert.Equal(
            migrationStagingBytes,
            retainedMigrationBytes);

        Assert.Equal(
            databaseHashBefore,
            databaseHashAfter);

        Assert.Equal(
            vaultFilesBefore,
            vaultFilesAfter);
    }
    /// <summary>
    /// Computes a SHA-256 digest of a persisted vault file without
    /// changing its contents.
    /// </summary>
    /// <param name="filePath">
    /// The absolute path of the file to hash.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels the asynchronous file read.
    /// </param>
    /// <returns>The SHA-256 digest of the file contents.</returns>
    private static async Task<byte[]> ComputeSha256Async(
        string filePath,
        CancellationToken cancellationToken)
    {
        await using var stream =
            new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite | FileShare.Delete,
                bufferSize: 81920,
                options: FileOptions.Asynchronous |
                         FileOptions.SequentialScan);

        return await SHA256.HashDataAsync(
            stream,
            cancellationToken);
    }

    /// <summary>
    /// Introduces a controlled duplicate entry beneath a unique-index schema
    /// declaration and verifies that SQLite reports the integrity violation.
    /// </summary>
    /// <param name="databasePath">The canonical encrypted database path.</param>
    /// <param name="databaseKeyBytes">The caller-owned database-key buffer.</param>
    /// <param name="cancellationToken">Cancels database preparation.</param>
    private static async Task CreateUniqueIndexIntegrityViolationAsync(
        string databasePath,
        byte[] databaseKeyBytes,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(databaseKeyBytes);

        var connectionStringBuilder =
            new SqliteConnectionStringBuilder
            {
                DataSource = databasePath,
                Password = Convert.ToBase64String(databaseKeyBytes),
                Pooling = false
            };

        await using (var connection =
                     new SqliteConnection(
                         connectionStringBuilder.ToString()))
        {
            await connection.OpenAsync(
                cancellationToken);

            await ExecuteSqliteNonQueryAsync(
                connection,
                """
                CREATE TABLE Pbi213HealthIntegrityFixture (
                    Id INTEGER PRIMARY KEY,
                    Value TEXT NOT NULL
                );
                """,
                cancellationToken);

            await ExecuteSqliteNonQueryAsync(
                connection,
                """
                CREATE INDEX IX_Pbi213HealthIntegrityFixture_Value
                ON Pbi213HealthIntegrityFixture (Value);
                """,
                cancellationToken);

            await ExecuteSqliteNonQueryAsync(
                connection,
                """
                INSERT INTO Pbi213HealthIntegrityFixture (Value)
                VALUES ('duplicate'), ('duplicate');
                """,
                cancellationToken);

            await ExecuteSqliteNonQueryAsync(
                connection,
                "PRAGMA writable_schema = ON;",
                cancellationToken);

            try
            {
                int updatedSchemaRows =
                    await ExecuteSqliteNonQueryAsync(
                        connection,
                        """
                        UPDATE sqlite_schema
                        SET sql =
                            'CREATE UNIQUE INDEX IX_Pbi213HealthIntegrityFixture_Value ON Pbi213HealthIntegrityFixture (Value)'
                        WHERE type = 'index'
                          AND name = 'IX_Pbi213HealthIntegrityFixture_Value';
                        """,
                        cancellationToken);

                Assert.Equal(
                    1,
                    updatedSchemaRows);
            }
            finally
            {
                await ExecuteSqliteNonQueryAsync(
                    connection,
                    "PRAGMA writable_schema = OFF;",
                    CancellationToken.None);
            }
        }

        // Use a new non-pooled connection so SQLite reads the changed schema.
        await using var verificationConnection =
            new SqliteConnection(
                connectionStringBuilder.ToString());

        await verificationConnection.OpenAsync(
            cancellationToken);

        await using SqliteCommand integrityCommand =
            verificationConnection.CreateCommand();

        integrityCommand.CommandText =
            "PRAGMA integrity_check;";

        await using SqliteDataReader reader =
            await integrityCommand.ExecuteReaderAsync(
                cancellationToken);

        var integrityResults = new List<string>();

        while (await reader.ReadAsync(cancellationToken))
        {
            integrityResults.Add(
                reader.GetString(0));
        }

        Assert.Contains(
            integrityResults,
            static result =>
                result.Contains(
                    "non-unique entry in index",
                    StringComparison.OrdinalIgnoreCase));
    }

    /// <summary>
    /// Executes a non-query SQL statement using the supplied encrypted
    /// SQLite connection.
    /// </summary>
    /// <param name="connection">The already-open encrypted connection.</param>
    /// <param name="commandText">The SQL statement to execute.</param>
    /// <param name="cancellationToken">Cancels command execution.</param>
    /// <returns>The number of rows affected by the statement.</returns>
    private static async Task<int> ExecuteSqliteNonQueryAsync(
        SqliteConnection connection,
        string commandText,
        CancellationToken cancellationToken)
    {
        await using SqliteCommand command =
            connection.CreateCommand();

        command.CommandText = commandText;

        return await command.ExecuteNonQueryAsync(
            cancellationToken);
    }

    /// <summary>
    /// Captures the relative paths, lengths, last-write timestamps and
    /// SHA-256 content hashes of every file beneath the isolated vault root.
    /// </summary>
    /// <param name="rootDirectory">
    /// The isolated encrypted-vault root directory.
    /// </param>
    /// <param name="cancellationToken">
    /// Cancels enumeration and asynchronous file hashing.
    /// </param>
    /// <returns>
    /// A deterministic content-aware snapshot suitable for before-and-after comparison.
    /// </returns>
    private static async Task<VaultFileSnapshotEntry[]> CaptureVaultFileSnapshotAsync(
        string rootDirectory,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(rootDirectory);

        cancellationToken.ThrowIfCancellationRequested();

        var entries = new List<VaultFileSnapshotEntry>();

        IEnumerable<string> filePaths =
            Directory
                .EnumerateFiles(
                    rootDirectory,
                    "*",
                    SearchOption.AllDirectories)
                .OrderBy(
                    filePath => Path.GetRelativePath(
                        rootDirectory,
                        filePath),
                    StringComparer.OrdinalIgnoreCase);

        foreach (string filePath in filePaths)
        {
            cancellationToken.ThrowIfCancellationRequested();

            await using var stream =
                new FileStream(
                    filePath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite | FileShare.Delete,
                    bufferSize: 81920,
                    options: FileOptions.Asynchronous |
                             FileOptions.SequentialScan);

            byte[] contentHash =
                await SHA256.HashDataAsync(
                    stream,
                    cancellationToken);

            var fileInfo =
                new FileInfo(filePath);

            fileInfo.Refresh();

            entries.Add(
                new VaultFileSnapshotEntry(
                    Path.GetRelativePath(
                        rootDirectory,
                        filePath),
                    fileInfo.Length,
                    fileInfo.LastWriteTimeUtc,
                    Convert.ToHexString(contentHash)));
        }

        return [.. entries];
    }

    /// <summary>
    /// Represents the persisted metadata and content digest captured for one vault file.
    /// </summary>
    /// <param name="RelativePath">The path relative to the vault root.</param>
    /// <param name="Length">The file length in bytes.</param>
    /// <param name="LastWriteTimeUtc">The last-write timestamp in UTC.</param>
    /// <param name="ContentSha256">The uppercase hexadecimal SHA-256 content digest.</param>
    private sealed record VaultFileSnapshotEntry(
        string RelativePath,
        long Length,
        DateTime LastWriteTimeUtc,
        string ContentSha256);
}
