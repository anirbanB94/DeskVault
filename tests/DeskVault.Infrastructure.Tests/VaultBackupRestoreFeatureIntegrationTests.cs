using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Documents.Commands.ProcessDocument;
using DeskVault.Application.Documents.Queries.SearchDocuments;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Application.Workspaces.Commands.CreateWorkspace;
using DeskVault.Application.Workspaces.Queries.GetWorkspace;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies complete backup-and-restore feature behavior through the
/// production Application and Infrastructure dependency-injection composition.
/// </summary>
/// <remarks>
/// These tests intentionally use the real encrypted SQLite persistence,
/// Windows-protected key services, document processing pipeline, workspace
/// repository, backup service and restore service. Mock implementations are
/// not appropriate for this feature-level test because the objective is to
/// prove that the restored production vault remains usable across boundaries.
/// </remarks>
public sealed class VaultBackupRestoreFeatureIntegrationTests
{
    /// <summary>
    /// Verifies that restoring a previously published backup recovers
    /// document content, processed search evidence and persistent workspace
    /// membership while discarding changes made after the backup.
    /// </summary>
    [Fact]
    public async Task RestoreAsync_WhenVaultContainsProcessedDocumentAndPersistentWorkspace_RestoresCompleteUsableFeatureState()
    {
        // Arrange
        using CancellationTokenSource cancellationTokenSource =
            new();

        CancellationToken cancellationToken =
            cancellationTokenSource.Token;

        var diagnosticCapture =
            new CapturingLoggerProvider();

        await using var fixture =
            new VaultBackupRestoreFeatureTestFixture(
                loggerProvider: diagnosticCapture);

        await fixture.InitializeAsync(
            cancellationToken);

        const string originalDocumentFileName =
            "recovery-feature-original.txt";

        const string originalDocumentDisplayName =
            "Recovery Feature Original";

        const string originalDocumentContent =
            """
            The cobalt observatory preserves a detailed record of the
            luminous nebula and its measured spectral characteristics.
            This distinctive content validates restored document processing
            and full-text search evidence.
            """;

        Guid originalDocumentId =
            await fixture.ImportDocumentAsync(
                originalDocumentFileName,
                originalDocumentDisplayName,
                originalDocumentContent,
                cancellationToken);

        ProcessDocumentResult processingResult =
            await fixture.Services
                .GetRequiredService<ProcessDocumentHandler>()
                .HandleAsync(
                    new ProcessDocumentCommand(
                        originalDocumentId),
                    cancellationToken);

        Assert.Equal(
            ProcessDocumentResultStatus.Success,
            processingResult.Status);

        CreateWorkspaceResult workspaceCreationResult =
            await fixture.Services
                .GetRequiredService<CreateWorkspaceHandler>()
                .HandleAsync(
                    new CreateWorkspaceCommand(
                        "Recovery Feature Workspace",
                        "Persistent workspace captured in the recovery backup.",
                        IsPersistent: true,
                        DocumentIds: [originalDocumentId]),
                    cancellationToken);

        Assert.Equal(
            CreateWorkspaceResultStatus.Success,
            workspaceCreationResult.Status);

        Guid originalWorkspaceId =
            workspaceCreationResult.Workspace?.Id
            ?? throw new InvalidOperationException(
                "Successful persistent workspace creation did not return a workspace identity.");

        // The backup must capture the document, its successfully published
        // processing generation and the persistent workspace membership.
        string backupDirectory =
            await fixture.CreateBackupAsync(
                cancellationToken);

        // Introduce post-backup state so restoration must prove that the
        // backup, rather than the latest canonical state, becomes authoritative.
        const string laterDocumentFileName =
            "recovery-feature-later.txt";

        const string laterDocumentDisplayName =
            "Recovery Feature Later";

        const string laterDocumentContent =
            """
            The transient afterimage records a later change that must not
            remain in the restored vault.
            """;

        Guid laterDocumentId =
            await fixture.ImportDocumentAsync(
                laterDocumentFileName,
                laterDocumentDisplayName,
                laterDocumentContent,
                cancellationToken);

        // Act
        RestoreVaultResult restoreResult =
            await fixture.Services
                .GetRequiredService<RestoreVaultHandler>()
                .HandleAsync(
                    new RestoreVaultCommand(
                        backupDirectory),
                    cancellationToken);

        // Assert: the restore operation must report a fully committed result.
        Assert.True(
            restoreResult.Status ==
                RestoreVaultResultStatus.Completed,
            $"Restore did not complete. Status={restoreResult.Status}; SafeMessage={restoreResult.Message}; SafeBackupFailureMetadata={diagnosticCapture.GetSafeFailureMetadata()}");

        // The original document must be present and the post-backup document
        // must be absent from the restored canonical encrypted database.
        IDocumentRepository documentRepository =
            fixture.Services.GetRequiredService<IDocumentRepository>();

        Assert.NotNull(
            await documentRepository.GetByIdAsync(
                originalDocumentId,
                cancellationToken));

        Assert.Null(
            await documentRepository.GetByIdAsync(
                laterDocumentId,
                cancellationToken));

        // Persistent workspace state must be recovered from the backup,
        // including the membership relationship to the original document.
        GetWorkspaceResult workspaceResult =
            await fixture.Services
                .GetRequiredService<GetWorkspaceHandler>()
                .HandleAsync(
                    new GetWorkspaceQuery(
                        originalWorkspaceId),
                    cancellationToken);

        var restoredWorkspace =
            Assert.IsType<DeskVault.Domain.Workspaces.Workspace>(
                workspaceResult.Workspace);

        Assert.Equal(
            "Recovery Feature Workspace",
            restoredWorkspace.Name);

        Assert.Contains(
            restoredWorkspace.Memberships,
            membership =>
                membership.DocumentId == originalDocumentId);

        // The post-backup document must not be searchable after restoration.
        SearchDocumentsHandler searchHandler =
            fixture.Services.GetRequiredService<SearchDocumentsHandler>();

        SearchDocumentsPage laterDocumentSearch =
            await searchHandler.HandleAsync(
                new SearchDocumentsQuery(
                    "transient afterimage"),
                cancellationToken);

        Assert.DoesNotContain(
            laterDocumentSearch.Results,
            result =>
                result.DocumentId == laterDocumentId);

        // Search must still retrieve the original document from its persisted
        // processing output. This verifies more than database row restoration:
        // the restored processing generation and search index remain usable.
        SearchDocumentsPage restoredDocumentSearch =
            await searchHandler.HandleAsync(
                new SearchDocumentsQuery(
                    "cobalt observatory"),
                cancellationToken);

        Assert.Contains(
            restoredDocumentSearch.Results,
            result =>
                result.DocumentId == originalDocumentId &&
                result.MatchCount > 0);
    }

    /// <summary>
    /// Verifies that a backup contains only its declared encrypted logical
    /// components and protected key-recovery artifacts, excluding operational
    /// files and plaintext document or encryption-key material.
    /// </summary>
    [Fact]
    public async Task CreateBackup_WhenVaultContainsSensitiveContentAndOperationalArtifacts_ExcludesPlaintextAndUnrelatedFiles()
    {
        // Arrange
        await using var fixture =
            new VaultBackupRestoreFeatureTestFixture();

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await fixture.InitializeAsync(
            cancellationToken);

        const string documentFileName =
            "backup-confidentiality.txt";

        const string documentDisplayName =
            "Backup Confidentiality";

        const string plaintextDocumentContent =
            """
            CONFIDENTIAL-DESKVAULT-DOCUMENT-CONTENT-7E9C1A
            This content must remain encrypted in every persisted backup component.
            """;

        const string operationalMarker =
            "DESKVAULT-OPERATIONAL-EXCLUSION-MARKER";

        byte[]? documentKeyBytes = null;
        byte[]? databaseKeyBytes = null;
        byte[]? plaintextDocumentBytes = null;

        try
        {
            Guid documentId =
                await fixture.ImportDocumentAsync(
                    documentFileName,
                    documentDisplayName,
                    plaintextDocumentContent,
                    cancellationToken);

            // Capture copies of the actual plaintext keys through the strict,
            // session-authorized retrieval contracts. The returned key buffers
            // are cleared immediately after copying.
            EncryptionKeyMaterial documentKeyMaterial =
                await fixture.Services
                    .GetRequiredService<IEncryptionKeyService>()
                    .GetKeyAsync(
                        cancellationToken);

            try
            {
                documentKeyBytes =
                    [.. documentKeyMaterial.KeyBytes];
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    documentKeyMaterial.KeyBytes);
            }

            EncryptionKeyMaterial databaseKeyMaterial =
                await fixture.Services
                    .GetRequiredService<IDatabaseEncryptionKeyService>()
                    .GetKeyAsync(
                        cancellationToken);

            try
            {
                databaseKeyBytes =
                    [.. databaseKeyMaterial.KeyBytes];
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    databaseKeyMaterial.KeyBytes);
            }

            plaintextDocumentBytes =
                Encoding.UTF8.GetBytes(
                    plaintextDocumentContent);

            // Plant representative operational and unrelated artifacts after
            // initialization has completed. These entries are not logical
            // backup components and must not be copied into the backup payload.
            string initializationLockPath =
                fixture.VaultDirectory +
                ".initialization.lock";

            string migrationBackupPath =
                fixture.VaultDirectory +
                ".migration-backup";

            string coordinationDirectory =
                Path.Combine(
                    fixture.VaultDirectory,
                    "Security",
                    "Coordination");

            string restoreCoordinationDirectory =
                Path.Combine(
                    coordinationDirectory,
                    "VaultRestore");

            Directory.CreateDirectory(
                restoreCoordinationDirectory);

            await File.WriteAllTextAsync(
                initializationLockPath,
                operationalMarker,
                cancellationToken);

            await File.WriteAllTextAsync(
                migrationBackupPath,
                operationalMarker,
                cancellationToken);

            await File.WriteAllTextAsync(
                Path.Combine(
                    coordinationDirectory,
                    "unrelated-operation.marker"),
                operationalMarker,
                cancellationToken);

            await File.WriteAllTextAsync(
                Path.Combine(
                    restoreCoordinationDirectory,
                    "unrelated-restore.marker"),
                operationalMarker,
                cancellationToken);

            // Act
            string backupDirectory =
                await fixture.CreateBackupAsync(
                    cancellationToken);

            // Assert: the published manifest is valid and declares only
            // the expected database, document and two protected-key components.
            string manifestPath =
                Path.Combine(
                    backupDirectory,
                    VaultBackupStagedSetValidator.ManifestFileName);

            byte[] manifestBytes =
                await File.ReadAllBytesAsync(
                    manifestPath,
                    cancellationToken);

            VaultBackupManifest manifest =
                await VaultBackupStagedSetValidator.ValidateAsync(
                    backupDirectory,
                    manifestBytes,
                    cancellationToken);

            Assert.Equal(
                4,
                manifest.Components.Count);

            Assert.Contains(
                manifest.Components,
                component =>
                    component.Kind ==
                        VaultBackupComponentKind.DatabaseSnapshot);

            Assert.Contains(
                manifest.Components,
                component =>
                    component.Kind ==
                        VaultBackupComponentKind.DocumentArtifact &&
                    component.DocumentId == documentId);

            Assert.Contains(
                manifest.Components,
                component =>
                    component.Kind ==
                        VaultBackupComponentKind.DocumentEncryptionKeyRecovery);

            Assert.Contains(
                manifest.Components,
                component =>
                    component.Kind ==
                        VaultBackupComponentKind.DatabaseEncryptionKeyRecovery);

            // Compare the complete physical file inventory, not merely the
            // manifest descriptors. No operational or unlisted file may appear.
            string[] expectedRelativePaths =
            [
                VaultBackupStagedSetValidator.ManifestFileName,
                VaultBackupComponentPaths.DatabaseSnapshot,
                VaultBackupComponentPaths.GetDocumentArtifactPath(
                    documentId),
                VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,
                VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery
            ];

            string[] actualRelativePaths =
            [
                .. Directory.EnumerateFiles(
                        backupDirectory,
                        "*",
                        SearchOption.AllDirectories)
                    .Select(
                        filePath =>
                            Path.GetRelativePath(
                                backupDirectory,
                                filePath)
                            .Replace('\\', '/'))
                    .OrderBy(
                        relativePath => relativePath,
                        StringComparer.OrdinalIgnoreCase)
            ];

            Assert.Equal(
                expectedRelativePaths.OrderBy(
                    relativePath => relativePath,
                    StringComparer.OrdinalIgnoreCase),
                actualRelativePaths);

            // Scan every persisted backup file. The original document content
            // and raw plaintext key bytes must not be present in any component.
            foreach (string filePath in Directory.EnumerateFiles(
                         backupDirectory,
                         "*",
                         SearchOption.AllDirectories))
            {
                cancellationToken.ThrowIfCancellationRequested();

                byte[] persistedBytes =
                    await File.ReadAllBytesAsync(
                        filePath,
                        cancellationToken);

                try
                {
                    Assert.False(
                        ContainsSequence(
                            persistedBytes,
                            plaintextDocumentBytes),
                        $"Plaintext document content was found in backup component: {Path.GetRelativePath(backupDirectory, filePath)}");

                    Assert.False(
                        ContainsSequence(
                            persistedBytes,
                            documentKeyBytes),
                        $"Plaintext document-key bytes were found in backup component: {Path.GetRelativePath(backupDirectory, filePath)}");

                    Assert.False(
                        ContainsSequence(
                            persistedBytes,
                            databaseKeyBytes),
                        $"Plaintext database-key bytes were found in backup component: {Path.GetRelativePath(backupDirectory, filePath)}");
                }
                finally
                {
                    CryptographicOperations.ZeroMemory(
                        persistedBytes);
                }
            }

            // Operational marker contents must not have been copied into
            // the published backup.
            byte[] operationalMarkerBytes =
                Encoding.UTF8.GetBytes(
                    operationalMarker);

            try
            {
                foreach (string filePath in Directory.EnumerateFiles(
                             backupDirectory,
                             "*",
                             SearchOption.AllDirectories))
                {
                    byte[] persistedBytes =
                        await File.ReadAllBytesAsync(
                            filePath,
                            cancellationToken);

                    try
                    {
                        Assert.False(
                            ContainsSequence(
                                persistedBytes,
                                operationalMarkerBytes),
                            $"An operational artifact was copied into the backup: {Path.GetRelativePath(backupDirectory, filePath)}");
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(
                            persistedBytes);
                    }
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    operationalMarkerBytes);
            }
        }
        finally
        {
            // Clear test-owned copies of sensitive buffers regardless of
            // whether backup creation or any confidentiality assertion fails.
            if (documentKeyBytes is not null)
            {
                CryptographicOperations.ZeroMemory(
                    documentKeyBytes);
            }

            if (databaseKeyBytes is not null)
            {
                CryptographicOperations.ZeroMemory(
                    databaseKeyBytes);
            }

            if (plaintextDocumentBytes is not null)
            {
                CryptographicOperations.ZeroMemory(
                    plaintextDocumentBytes);
            }
        }
    }

    /// <summary>
    /// Verifies that restore candidate staging, operation-owned temporary
    /// artifacts and the durably published Prepared journal do not disclose
    /// plaintext document content or raw encryption-key material.
    /// </summary>
    [Fact]
    public async Task RestoreAsync_WhenPreparedJournalIsPublished_StagingAndJournalContainNoPlaintextOrRawKeys()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        var checkpoint =
            new BlockingVaultRestoreCheckpoint();

        var diagnosticCapture =
            new CapturingLoggerProvider();

        await using var fixture =
            new VaultBackupRestoreFeatureTestFixture(
                checkpoint,
                diagnosticCapture);

        await fixture.InitializeAsync(
            cancellationToken);

        const string documentFileName =
            "restore-staging-confidentiality.txt";

        const string documentDisplayName =
            "Restore Staging Confidentiality";

        const string plaintextDocumentContent =
            """
            CONFIDENTIAL-RESTORE-STAGING-CONTENT-4A82D7
            This marker must never appear in staged or journal artifacts.
            """;

        byte[]? plaintextDocumentBytes = null;
        byte[]? documentKeyBytes = null;
        byte[]? databaseKeyBytes = null;

        try
        {
            await fixture.ImportDocumentAsync(
                documentFileName,
                documentDisplayName,
                plaintextDocumentContent,
                cancellationToken);

            string backupDirectory =
                await fixture.CreateBackupAsync(
                    cancellationToken);

            EncryptionKeyMaterial documentKeyMaterial =
                await fixture.Services
                    .GetRequiredService<IEncryptionKeyService>()
                    .GetKeyAsync(
                        cancellationToken);

            try
            {
                documentKeyBytes =
                    [.. documentKeyMaterial.KeyBytes];
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    documentKeyMaterial.KeyBytes);
            }

            EncryptionKeyMaterial databaseKeyMaterial =
                await fixture.Services
                    .GetRequiredService<IDatabaseEncryptionKeyService>()
                    .GetKeyAsync(
                        cancellationToken);

            try
            {
                databaseKeyBytes =
                    [.. databaseKeyMaterial.KeyBytes];
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    databaseKeyMaterial.KeyBytes);
            }

            plaintextDocumentBytes =
                Encoding.UTF8.GetBytes(
                    plaintextDocumentContent);

            // Introduce post-backup state so the restore must execute rather
            // than merely validate an already-current vault.
            await fixture.ImportDocumentAsync(
                "restore-staging-later.txt",
                "Restore Staging Later",
                "Post-backup state that must be discarded.",
                cancellationToken);

            // Act
            Task<RestoreVaultResult> restoreTask =
                fixture.Services
                    .GetRequiredService<RestoreVaultHandler>()
                    .HandleAsync(
                        new RestoreVaultCommand(
                            backupDirectory),
                        CancellationToken.None);

            RestoreVaultResult restoreResult;

            try
            {
                // The checkpoint is reached only after the Prepared journal
                // has been durably published by the production journal store.
                Task checkpointTask =
                    checkpoint.WaitForPreparedAsync(
                        cancellationToken);

                Task completedTask =
                    await Task.WhenAny(
                        checkpointTask,
                        restoreTask);

                // Surface an early restore result instead of masking it
                // behind the checkpoint wait timeout.
                if (completedTask == restoreTask)
                {
                    RestoreVaultResult earlyResult =
                        await restoreTask;

                    Assert.Fail(
                        $"Restore completed before the Prepared checkpoint. Status={earlyResult.Status}; SafeMessage={earlyResult.Message}; SafeBackupFailureMetadata={diagnosticCapture.GetSafeFailureMetadata()}");
                }

                await checkpointTask;

                Assert.False(
                    restoreTask.IsCompleted,
                    "Restore must remain paused at the Prepared checkpoint.");

                VaultRestoreJournal journal =
                    await fixture.Services
                        .GetRequiredService<VaultRestoreJournalStore>()
                        .ReadAsync(
                            CancellationToken.None)
                    ?? throw new InvalidOperationException(
                        "The Prepared restore journal was not available at its publication checkpoint.");

                Assert.Equal(
                    VaultRestoreJournalPhase.Prepared,
                    journal.Phase);

                VaultRestoreOperationPaths paths =
                    fixture.Services
                        .GetRequiredService<VaultRestoreOperationPathResolver>()
                        .Resolve(journal);

                // Both independently validated candidates must exist before the
                // Prepared phase is published. The operation workspace is deliberately
                // deferred until promotion begins.
                Assert.True(
                    Directory.Exists(paths.RequestedCandidateDirectory));

                Assert.True(
                    Directory.Exists(paths.PreviousCandidateDirectory));

                Assert.False(
                    Directory.Exists(paths.OperationDirectory),
                    "The promotion operation workspace must not be created during preparation.");

                Assert.True(
                    Directory.Exists(paths.RollbackBackupRoot));

                string journalPath =
                    Path.Combine(
                        paths.CanonicalSecurityDirectory,
                        "Coordination",
                        "VaultRestore",
                        "restore.journal");

                Assert.True(
                    File.Exists(journalPath));

                // Scan all candidate and operation-owned files, the external
                // rollback backup and the authoritative journal. This includes
                // any temporary files created inside the operation workspace.
                string[] inspectedFiles =
                [
                    .. Directory.EnumerateFiles(
                            paths.RestoreStagingRoot,
                            "*",
                            SearchOption.AllDirectories),

                    .. Directory.EnumerateFiles(
                            paths.RollbackBackupRoot,
                            "*",
                            SearchOption.AllDirectories),

                    journalPath
                ];

                foreach (string filePath in inspectedFiles.Distinct(
                             StringComparer.OrdinalIgnoreCase))
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    byte[] persistedBytes =
                        await File.ReadAllBytesAsync(
                            filePath,
                            cancellationToken);

                    try
                    {
                        string relativePath =
                            Path.GetRelativePath(
                                paths.CanonicalVaultRoot,
                                filePath);

                        Assert.False(
                            ContainsSequence(
                                persistedBytes,
                                plaintextDocumentBytes),
                            $"Plaintext document content was found in a restore artifact: {relativePath}");

                        Assert.False(
                            ContainsSequence(
                                persistedBytes,
                                documentKeyBytes),
                            $"Raw document encryption-key bytes were found in a restore artifact: {relativePath}");

                        Assert.False(
                            ContainsSequence(
                                persistedBytes,
                                databaseKeyBytes),
                            $"Raw database encryption-key bytes were found in a restore artifact: {relativePath}");
                    }
                    finally
                    {
                        CryptographicOperations.ZeroMemory(
                            persistedBytes);
                    }
                }
            }
            finally
            {
                // Always release the production restore operation, even when
                // an inspection assertion fails, and await its completion
                // before the fixture disposes its filesystem and services.
                checkpoint.Release();

                restoreResult =
                    await restoreTask;
            }

            // The confidentiality inspection must not interfere with normal
            // restore execution or prevent the durable commit and cleanup path.
            Assert.Equal(
                RestoreVaultResultStatus.Completed,
                restoreResult.Status);
        }
        finally
        {
            // Clear all test-owned copies of sensitive buffers.
            if (plaintextDocumentBytes is not null)
            {
                CryptographicOperations.ZeroMemory(
                    plaintextDocumentBytes);
            }

            if (documentKeyBytes is not null)
            {
                CryptographicOperations.ZeroMemory(
                    documentKeyBytes);
            }

            if (databaseKeyBytes is not null)
            {
                CryptographicOperations.ZeroMemory(
                    databaseKeyBytes);
            }
        }
    }

    /// <summary>
    /// Verifies that production backup and restore diagnostics do not disclose
    /// plaintext document content or plaintext document/database key material.
    /// </summary>
    [Fact]
    public async Task BackupAndRestore_WhenProcessingSensitiveVaultContent_EmitNoPlaintextOrRawKeysInDiagnostics()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        var diagnosticCapture =
            new CapturingLoggerProvider();

        await using var fixture =
            new VaultBackupRestoreFeatureTestFixture(
                loggerProvider: diagnosticCapture);

        await fixture.InitializeAsync(
            cancellationToken);

        const string documentFileName =
            "diagnostic-confidentiality.txt";

        const string documentDisplayName =
            "Diagnostic Confidentiality";

        const string plaintextDocumentContent =
            """
            CONFIDENTIAL-DIAGNOSTIC-CONTENT-91D6A3
            This unique content must never be emitted by backup or restore diagnostics.
            """;

        byte[]? documentKeyBytes = null;
        byte[]? databaseKeyBytes = null;

        try
        {
            await fixture.ImportDocumentAsync(
                documentFileName,
                documentDisplayName,
                plaintextDocumentContent,
                cancellationToken);

            EncryptionKeyMaterial documentKeyMaterial =
                await fixture.Services
                    .GetRequiredService<IEncryptionKeyService>()
                    .GetKeyAsync(
                        cancellationToken);

            try
            {
                documentKeyBytes =
                    [.. documentKeyMaterial.KeyBytes];
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    documentKeyMaterial.KeyBytes);
            }

            EncryptionKeyMaterial databaseKeyMaterial =
                await fixture.Services
                    .GetRequiredService<IDatabaseEncryptionKeyService>()
                    .GetKeyAsync(
                        cancellationToken);

            try
            {
                databaseKeyBytes =
                    [.. databaseKeyMaterial.KeyBytes];
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    databaseKeyMaterial.KeyBytes);
            }

            // Act: exercise both production diagnostic paths against the
            // same isolated vault and its actual protected key material.
            string backupDirectory =
                await fixture.CreateBackupAsync(
                    cancellationToken);

            await fixture.ImportDocumentAsync(
                "diagnostic-later-state.txt",
                "Diagnostic Later State",
                "Post-backup content used to require a real restore operation.",
                cancellationToken);

            RestoreVaultResult restoreResult =
                await fixture.Services
                    .GetRequiredService<RestoreVaultHandler>()
                    .HandleAsync(
                        new RestoreVaultCommand(
                            backupDirectory),
                        cancellationToken);

            // Assert
            Assert.True(
                restoreResult.Status ==
                    RestoreVaultResultStatus.Completed,
                $"Restore did not complete. Status={restoreResult.Status}; SafeMessage={restoreResult.Message}; SafeBackupFailureMetadata={diagnosticCapture.GetSafeFailureMetadata()}");

            string capturedDiagnostics =
                diagnosticCapture.GetCapturedText();

            Assert.DoesNotContain(
                plaintextDocumentContent,
                capturedDiagnostics,
                StringComparison.Ordinal);

            Assert.DoesNotContain(
                Convert.ToBase64String(documentKeyBytes),
                capturedDiagnostics,
                StringComparison.Ordinal);

            Assert.DoesNotContain(
                Convert.ToHexString(documentKeyBytes),
                capturedDiagnostics,
                StringComparison.Ordinal);

            Assert.DoesNotContain(
                Convert.ToBase64String(databaseKeyBytes),
                capturedDiagnostics,
                StringComparison.Ordinal);

            Assert.DoesNotContain(
                Convert.ToHexString(databaseKeyBytes),
                capturedDiagnostics,
                StringComparison.Ordinal);
        }
        finally
        {
            // Clear the test-owned copies even when backup, restore or an
            // assertion fails. The service-returned buffers were cleared above.
            if (documentKeyBytes is not null)
            {
                CryptographicOperations.ZeroMemory(
                    documentKeyBytes);
            }

            if (databaseKeyBytes is not null)
            {
                CryptographicOperations.ZeroMemory(
                    databaseKeyBytes);
            }
        }
    }

    /// <summary>
    /// Verifies that a failed production backup emits only controlled
    /// diagnostics when a snapshot-referenced encrypted artifact is missing.
    /// </summary>
    [Fact]
    public async Task CreateBackup_WhenRequiredArtifactIsMissing_EmitsNoSensitivePathOrContentInDiagnostics()
    {
        // Arrange
        using var diagnosticCapture =
            new CapturingLoggerProvider();

        await using var fixture =
            new VaultBackupRestoreFeatureTestFixture(
                loggerProvider: diagnosticCapture);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await fixture.InitializeAsync(
            cancellationToken);

        const string documentFileName =
            "backup-failure-diagnostic.txt";

        const string documentDisplayName =
            "Backup Failure Diagnostic";

        const string confidentialDocumentContent =
            "CONFIDENTIAL-BACKUP-FAILURE-CONTENT-8B31F4";

        Guid documentId =
            await fixture.ImportDocumentAsync(
                documentFileName,
                documentDisplayName,
                confidentialDocumentContent,
                cancellationToken);

        // Resolve the canonical artifact through the production path resolver.
        string canonicalArtifactPath =
            fixture.Services
                .GetRequiredService<DocumentArtifactPathResolver>()
                .GetPath(documentId);

        Assert.True(
            File.Exists(canonicalArtifactPath));

        // Preserve database metadata while removing its required artifact.
        // The production backup path must reject this incomplete source state.
        File.Delete(canonicalArtifactPath);

        Assert.False(
            File.Exists(canonicalArtifactPath));

        // Act
        CreateVaultBackupResult backupResult =
            await fixture.Services
                .GetRequiredService<IVaultBackupService>()
                .CreateAsync(
                    fixture.BackupDestinationDirectory,
                    cancellationToken);

        // Assert
        Assert.Equal(
            CreateVaultBackupResultStatus.InvalidSourceState,
            backupResult.Status);

        Assert.Null(
            backupResult.BackupId);

        Assert.Null(
            backupResult.BackupDirectoryPath);

        string capturedDiagnostics =
            diagnosticCapture.GetCapturedText();

        Assert.False(
            string.IsNullOrWhiteSpace(capturedDiagnostics),
            "The production backup failure should emit its controlled diagnostic.");

        Assert.DoesNotContain(
            confidentialDocumentContent,
            capturedDiagnostics,
            StringComparison.Ordinal);

        Assert.DoesNotContain(
            canonicalArtifactPath,
            capturedDiagnostics,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Captures rendered messages, structured logging values, scopes and
    /// exception details emitted by the production logging pipeline.
    /// </summary>
    /// <remarks>
    /// Capturing structured values and exception details prevents the
    /// confidentiality test from passing merely because a formatter omitted
    /// sensitive values from its rendered message.
    /// </remarks>
    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        private readonly ConcurrentQueue<string> _entries = new();

        private readonly LoggerExternalScopeProvider _scopeProvider =
            new();

        /// <summary>
        /// Creates a logger associated with the requested production category.
        /// </summary>
        /// <param name="categoryName">
        /// The logger category assigned by dependency injection.
        /// </param>
        /// <returns>
        /// A logger that records all enabled diagnostic events.
        /// </returns>
        public ILogger CreateLogger(
            string categoryName)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(
                categoryName);

            return new CapturingLogger(
                categoryName,
                _entries,
                _scopeProvider);
        }

        /// <summary>
        /// Returns the captured diagnostic stream as one searchable string.
        /// </summary>
        /// <returns>
        /// All captured categories, messages, structured values, scopes
        /// and exception details.
        /// </returns>
        public string GetCapturedText()
        {
            return string.Join(
                Environment.NewLine,
                _entries);
        }

        /// <summary>
        /// Extracts only explicitly allowlisted, non-sensitive failure metadata.
        /// </summary>
        /// <returns>
        /// Safe operation-stage, snapshot-operation and numeric SQLite failure metadata,
        /// when available.
        /// </returns>
        public string GetSafeFailureMetadata()
        {
            string[] allowedFields =
            [
                "BackupStage",
                "FailureType",
                "FailureCategory",
                "FailureHResult",
                "NativeErrorCode",
                "SnapshotOperation",
                "SqliteResultCode"
            ];

            var safeMetadata =
                new SortedSet<string>(
                    StringComparer.Ordinal);

            foreach (string entry in _entries)
            {
                foreach (string segment in entry.Split('|'))
                {
                    foreach (string field in allowedFields)
                    {
                        string prefix = $"{field}=";

                        if (!segment.StartsWith(
                                prefix,
                                StringComparison.Ordinal))
                        {
                            continue;
                        }

                        string value =
                            segment[prefix.Length..].Trim();

                        int separatorIndex =
                            value.IndexOfAny(
                                [' ', '\t', '\r', '\n']);

                        if (separatorIndex >= 0)
                        {
                            value = value[..separatorIndex];
                        }

                        value = value.TrimEnd('.');

                        if (!string.IsNullOrWhiteSpace(value) &&
                            !string.Equals(
                                value,
                                "null",
                                StringComparison.OrdinalIgnoreCase))
                        {
                            safeMetadata.Add(
                                $"{field}={value}");
                        }
                    }
                }
            }

            return string.Join(
                ", ",
                safeMetadata);
        }

        /// <summary>
        /// Releases provider resources.
        /// </summary>
        /// <remarks>
        /// The provider owns no external resources. The method exists to
        /// satisfy the logging-provider lifecycle contract.
        /// </remarks>
        public void Dispose()
        {
        }

        /// <summary>
        /// Records diagnostic events for one logger category.
        /// </summary>
        private sealed class CapturingLogger : ILogger
        {
            private readonly string _categoryName;
            private readonly ConcurrentQueue<string> _entries;
            private readonly LoggerExternalScopeProvider _scopeProvider;

            /// <summary>
            /// Initializes the logger with its shared capture destination.
            /// </summary>
            /// <param name="categoryName">
            /// The production logger category.
            /// </param>
            /// <param name="entries">
            /// The thread-safe diagnostic event destination.
            /// </param>
            /// <param name="scopeProvider">
            /// The provider used to capture active logging scopes.
            /// </param>
            public CapturingLogger(
                string categoryName,
                ConcurrentQueue<string> entries,
                LoggerExternalScopeProvider scopeProvider)
            {
                ArgumentException.ThrowIfNullOrWhiteSpace(
                    categoryName);

                ArgumentNullException.ThrowIfNull(entries);
                ArgumentNullException.ThrowIfNull(scopeProvider);

                _categoryName = categoryName;
                _entries = entries;
                _scopeProvider = scopeProvider;
            }

            /// <summary>
            /// Enables all levels so the test observes the complete diagnostic
            /// stream rather than only the default production threshold.
            /// </summary>
            /// <param name="logLevel">
            /// The requested logging level.
            /// </param>
            /// <returns>
            /// <see langword="true"/> unless logging is disabled.
            /// </returns>
            public bool IsEnabled(
                LogLevel logLevel)
            {
                return logLevel != LogLevel.None;
            }

            /// <summary>
            /// Pushes a scope into the shared logging scope provider.
            /// </summary>
            /// <typeparam name="TState">
            /// The scope state type.
            /// </typeparam>
            /// <param name="state">
            /// The scope state supplied by the production caller.
            /// </param>
            /// <returns>
            /// A disposable scope handle.
            /// </returns>
            public IDisposable? BeginScope<TState>(
                TState state)
                where TState : notnull
            {
                return _scopeProvider.Push(
                    state);
            }

            /// <summary>
            /// Captures the rendered message, structured state, active scopes
            /// and complete exception representation for a diagnostic event.
            /// </summary>
            /// <typeparam name="TState">
            /// The structured logging state type.
            /// </typeparam>
            /// <param name="logLevel">
            /// The diagnostic severity.
            /// </param>
            /// <param name="eventId">
            /// The production diagnostic event identity.
            /// </param>
            /// <param name="state">
            /// The structured logging state.
            /// </param>
            /// <param name="exception">
            /// The exception supplied to the logger, when present.
            /// </param>
            /// <param name="formatter">
            /// The production message formatter.
            /// </param>
            public void Log<TState>(
                LogLevel logLevel,
                EventId eventId,
                TState state,
                Exception? exception,
                Func<TState, Exception?, string> formatter)
            {
                if (!IsEnabled(logLevel))
                {
                    return;
                }

                ArgumentNullException.ThrowIfNull(formatter);

                var diagnostic = new StringBuilder();

                diagnostic
                    .Append(_categoryName)
                    .Append('|')
                    .Append(logLevel)
                    .Append('|')
                    .Append(eventId.Id)
                    .Append('|')
                    .Append(formatter(
                        state,
                        exception));

                // Capture structured values independently of the formatter.
                if (state is IEnumerable<KeyValuePair<string, object?>>
                    structuredState)
                {
                    foreach (KeyValuePair<string, object?> item
                             in structuredState)
                    {
                        diagnostic
                            .Append('|')
                            .Append(item.Key)
                            .Append('=')
                            .Append(item.Value);
                    }
                }

                // Exception.ToString includes the exception message and stack.
                if (exception is not null)
                {
                    diagnostic
                        .Append('|')
                        .Append(exception);
                }

                // Scopes can carry structured diagnostic metadata too.
                _scopeProvider.ForEachScope(
                    static (scope, builder) =>
                        builder.Append('|').Append(scope),
                    diagnostic);

                _entries.Enqueue(
                    diagnostic.ToString());
            }
        }
    }

    /// <summary>
    /// Determines whether a byte sequence occurs within another byte sequence.
    /// </summary>
    /// <param name="source">
    /// The persisted bytes to inspect.
    /// </param>
    /// <param name="value">
    /// The sensitive or excluded byte sequence being searched for.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the complete value occurs in the source.
    /// </returns>
    private static bool ContainsSequence(
        byte[] source,
        byte[] value)
    {
        ArgumentNullException.ThrowIfNull(source);
        ArgumentNullException.ThrowIfNull(value);

        return value.Length > 0 &&
               source.AsSpan().IndexOf(value) >= 0;
    }

    /// <summary>
    /// Blocks the production restore operation immediately after its initial
    /// Prepared journal has been durably published.
    /// </summary>
    /// <remarks>
    /// The checkpoint exposes only the non-sensitive journal phase and uses
    /// asynchronous continuations so the restore operation does not execute
    /// test assertions inline on its own continuation.
    /// </remarks>
    private sealed class BlockingVaultRestoreCheckpoint
        : IVaultRestoreCheckpoint
    {
        private readonly TaskCompletionSource<VaultRestoreCheckpoint>
            _preparedPublished =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

        private readonly TaskCompletionSource
            _release =
                new(TaskCreationOptions.RunContinuationsAsynchronously);

        private int _preparedCheckpointObserved;

        /// <summary>
        /// Waits for the production journal store to publish the Prepared phase.
        /// </summary>
        /// <param name="cancellationToken">
        /// The test cancellation token.
        /// </param>
        /// <returns>
        /// The non-sensitive checkpoint describing the durable Prepared phase.
        /// </returns>
        public Task<VaultRestoreCheckpoint> WaitForPreparedAsync(
            CancellationToken cancellationToken)
        {
            return _preparedPublished.Task.WaitAsync(
                TimeSpan.FromSeconds(30),
                cancellationToken);
        }

        /// <summary>
        /// Releases the restore operation after the test has inspected
        /// its prepared filesystem state.
        /// </summary>
        public void Release()
        {
            _release.TrySetResult();
        }

        /// <summary>
        /// Observes the Prepared journal publication and blocks the first
        /// matching callback until the test explicitly releases it.
        /// </summary>
        /// <param name="checkpoint">
        /// The non-sensitive production restore boundary.
        /// </param>
        /// <param name="cancellationToken">
        /// The checkpoint cancellation token.
        /// </param>
        /// <returns>
        /// A value task that completes after the test releases the checkpoint.
        /// </returns>
        public async ValueTask ReachAsync(
            VaultRestoreCheckpoint checkpoint,
            CancellationToken cancellationToken = default)
        {
            if (checkpoint.Kind !=
                    VaultRestoreCheckpointKind.JournalPhasePublished ||
                checkpoint.JournalPhase !=
                    VaultRestoreJournalPhase.Prepared ||
                Interlocked.Exchange(
                    ref _preparedCheckpointObserved,
                    1) != 0)
            {
                return;
            }

            _preparedPublished.TrySetResult(
                checkpoint);

            await _release.Task.WaitAsync(
                cancellationToken).ConfigureAwait(false);
        }
    }
}

/// <summary>
/// Owns the isolated filesystem, authenticated production service provider
/// and lifecycle of one feature-level backup-and-restore integration test.
/// </summary>
/// <remarks>
/// The fixture uses the same production composition pattern as the existing
/// backup and restore integration tests. Each instance receives a unique
/// vault root and backup destination so test state cannot leak between runs.
/// </remarks>
internal sealed class VaultBackupRestoreFeatureTestFixture : IAsyncDisposable
{
    private readonly string _temporaryRoot;
    private readonly ServiceProvider _serviceProvider;

    /// <summary>
    /// Initializes isolated directories and builds the authenticated
    /// production Application and Infrastructure service composition.
    /// </summary>
    /// <param name="restoreCheckpoint">
    /// An optional deterministic restore checkpoint used by integration tests.
    /// When omitted, production Infrastructure uses its normal no-op checkpoint.
    /// </param>
    /// <param name="loggerProvider">
    /// An optional diagnostic provider used to capture production log output.
    /// When omitted, the fixture uses the standard logging providers.
    /// </param>
    public VaultBackupRestoreFeatureTestFixture(
        IVaultRestoreCheckpoint? restoreCheckpoint = null,
        ILoggerProvider? loggerProvider = null)
    {
        // Restore preparation creates a sibling rollback backup beneath
        // this root. Keep the fixture path short enough for SQLite's
        // database journal sidecar on Windows hosted runners.
        _temporaryRoot =
            Path.Combine(
                Path.GetTempPath(),
                "DV",
                Guid.NewGuid().ToString("N"));

        VaultDirectory =
            Path.Combine(
                _temporaryRoot,
                "Vault");

        BackupDestinationDirectory =
            Path.Combine(
                _temporaryRoot,
                "Backups");

        SourceDirectory =
            Path.Combine(
                _temporaryRoot,
                "Source");

        Directory.CreateDirectory(VaultDirectory);
        Directory.CreateDirectory(BackupDestinationDirectory);
        Directory.CreateDirectory(SourceDirectory);

        var services =
            new ServiceCollection();

        services.AddLogging(
            loggingBuilder =>
            {
                loggingBuilder.SetMinimumLevel(
                    LogLevel.Trace);

                if (loggerProvider is not null)
                {
                    loggingBuilder.AddProvider(
                        loggerProvider);
                }
            });

        IConfiguration configuration =
            new ConfigurationBuilder()
                .Build();

        services.AddSingleton(
            new DeskVaultDataPaths(
                VaultDirectory));

        services.AddSingleton(
            new DocumentProcessingOptions());

        // Use the actual application handlers and Infrastructure services.
        // No backup, restore, encryption or persistence dependency is mocked.
        services.AddApplication();

        // Register the test observer before Infrastructure so its TryAdd
        // registration preserves this deterministic checkpoint implementation.
        if (restoreCheckpoint is not null)
        {
            services.AddSingleton<IVaultRestoreCheckpoint>(
                restoreCheckpoint);
        }

        services.AddInfrastructure(
            configuration);

        _serviceProvider =
            services.BuildServiceProvider();

        AuthenticateSession(
            _serviceProvider.GetRequiredService<
                IApplicationSecuritySession>());
    }

    /// <summary>
    /// Gets the isolated canonical vault directory.
    /// </summary>
    public string VaultDirectory { get; }

    /// <summary>
    /// Gets the directory where completed encrypted backups are published.
    /// </summary>
    public string BackupDestinationDirectory { get; }

    /// <summary>
    /// Gets the directory containing source documents used by the test.
    /// </summary>
    public string SourceDirectory { get; }

    /// <summary>
    /// Gets the production-composed service provider owned by this fixture.
    /// </summary>
    public ServiceProvider Services =>
        _serviceProvider;

    /// <summary>
    /// Initializes the canonical encrypted database and its required
    /// protected key material through the production initializer.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token used to cancel vault initialization.
    /// </param>
    public async Task InitializeAsync(
        CancellationToken cancellationToken)
    {
        await _serviceProvider
            .GetRequiredService<DatabaseInitializer>()
            .InitializeAsync(
                cancellationToken);
    }

    /// <summary>
    /// Imports a source document through the registered Application handler.
    /// </summary>
    /// <param name="fileName">
    /// The source filename.
    /// </param>
    /// <param name="displayName">
    /// The display name assigned to the imported document.
    /// </param>
    /// <param name="content">
    /// The plaintext source content written outside the canonical vault.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel source creation and import.
    /// </param>
    /// <returns>
    /// The canonical identity assigned to the imported document.
    /// </returns>
    public async Task<Guid> ImportDocumentAsync(
        string fileName,
        string displayName,
        string content,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentException.ThrowIfNullOrWhiteSpace(displayName);
        ArgumentNullException.ThrowIfNull(content);

        string sourceFilePath =
            Path.Combine(
                SourceDirectory,
                $"{Guid.NewGuid():N}-{Path.GetFileName(fileName)}");

        await File.WriteAllTextAsync(
            sourceFilePath,
            content,
            cancellationToken);

        ImportDocumentResult importResult =
            await _serviceProvider
                .GetRequiredService<ImportDocumentHandler>()
                .HandleAsync(
                    new ImportDocumentCommand(
                        sourceFilePath,
                        displayName),
                    cancellationToken);

        Assert.Equal(
            ImportDocumentResultStatus.Success,
            importResult.Status);

        return importResult.DocumentId
            ?? throw new InvalidOperationException(
                "Successful document import did not return a document identity.");
    }

    /// <summary>
    /// Creates and publishes a complete encrypted backup through the
    /// production Application-facing backup contract.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token used to cancel backup creation.
    /// </param>
    /// <returns>
    /// The absolute path of the published backup directory.
    /// </returns>
    public async Task<string> CreateBackupAsync(
        CancellationToken cancellationToken)
    {
        CreateVaultBackupResult backupResult =
            await _serviceProvider
                .GetRequiredService<IVaultBackupService>()
                .CreateAsync(
                    BackupDestinationDirectory,
                    cancellationToken);

        Assert.Equal(
            CreateVaultBackupResultStatus.Completed,
            backupResult.Status);

        string backupDirectory =
            backupResult.BackupDirectoryPath
            ?? throw new InvalidOperationException(
                "A completed backup did not return its published directory.");

        Assert.True(
            Directory.Exists(backupDirectory));

        return backupDirectory;
    }

    /// <summary>
    /// Disposes the production service provider before deleting the isolated
    /// vault, backup and source-document filesystem.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        await _serviceProvider.DisposeAsync();

        if (Directory.Exists(_temporaryRoot))
        {
            // All production services and database contexts must be disposed
            // before recursive cleanup to avoid deleting files still in use.
            Directory.Delete(
                _temporaryRoot,
                recursive: true);
        }
    }

    /// <summary>
    /// Completes a successful authentication transition for the isolated
    /// application security session required by protected key retrieval.
    /// </summary>
    /// <param name="securitySession">
    /// The application security session to authenticate.
    /// </param>
    private static void AuthenticateSession(
        IApplicationSecuritySession securitySession)
    {
        ApplicationSecuritySessionAttempt attempt =
            securitySession.BeginAuthentication();

        Assert.True(
            securitySession.TryCompleteAuthentication(
                attempt,
                ApplicationAuthenticationOutcome.Succeeded));
    }
}
