using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Documents.Commands.RecoverDocumentArtifacts;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Queries.ReconcileDocumentArtifacts;
using DeskVault.Application.Interfaces;
using DeskVault.Application.VaultBackup.Commands.CreateVaultBackup;
using DeskVault.Domain.Documents;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies that encrypted vault-backup creation remains consistent
/// with concurrent document import, removal and destructive recovery.
/// </summary>
/// <remarks>
/// Each scenario uses independent production-composed service providers
/// sharing one encrypted vault root. Test decorators observe or pause
/// operations while delegating the actual coordination, storage, backup,
/// import, removal and recovery behavior to production implementations.
/// </remarks>
public sealed class VaultBackupArtifactConcurrencyIntegrationTests
{
    private static readonly TimeSpan OperationTimeout =
        TimeSpan.FromSeconds(20);

    /// <summary>
    /// Proves that backup excludes an encrypted artifact whose import
    /// metadata has not yet been committed, while recovery waits for
    /// the import and then revalidates and preserves the artifact.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenImportAndRecoveryOverlap_ExcludesArtifactAbsentFromDatabaseSnapshot()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        string sourceDirectory =
            CreateTemporaryDirectory();

        string backupDirectory =
            CreateTemporaryDirectory();

        string sourceFilePath =
            Path.Combine(
                sourceDirectory,
                "backup-import-recovery-interleaving.txt");

        const string sourceText =
            "Backup must not include an artifact whose import metadata has not been committed.";

        var artifactStored =
            new TaskCompletionSource<StoredArtifact>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseImport =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var recoveryWaitingForLease =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        Task<ImportDocumentResult>? importTask = null;
        Task<RecoverDocumentArtifactsResult>? recoveryTask = null;
        Task<CreateVaultBackupResult>? backupTask = null;

        try
        {
            await File.WriteAllTextAsync(
                sourceFilePath,
                sourceText,
                Encoding.UTF8,
                cancellationToken);

            // Provider A pauses after the real encrypted artifact has
            // been written and closed, but before StoreAsync returns.
            ServiceProvider importProvider =
                environment.CreateServiceProvider(
                    services =>
                    {
                        services.RemoveAll<IStorageService>();

                        services.AddSingleton<IStorageService>(
                            serviceProvider =>
                                new BlockingAfterStoreStorageService(
                                    ActivatorUtilities.CreateInstance<
                                        FileSystemStorageService>(
                                            serviceProvider),
                                    artifactStored,
                                    releaseImport));
                    });

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                importProvider,
                cancellationToken);

            // Provider B observes the production coordinator waiting
            // for the import-owned document lease.
            ServiceProvider recoveryProvider =
                environment.CreateServiceProvider(
                    services =>
                    {
                        services.RemoveAll<IDocumentArtifactCoordinator>();

                        services.AddSingleton<IDocumentArtifactCoordinator>(
                            serviceProvider =>
                                new SignalingDocumentArtifactCoordinator(
                                    ActivatorUtilities.CreateInstance<
                                        DocumentArtifactCoordinator>(
                                            serviceProvider),
                                    recoveryWaitingForLease));
                    });

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                recoveryProvider,
                cancellationToken);

            // Provider C performs backup through the production service
            // graph and has its own production coordinator instance.
            ServiceProvider backupProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                backupProvider,
                cancellationToken);

            ImportDocumentHandler importHandler =
                importProvider.GetRequiredService<
                    ImportDocumentHandler>();

            RecoverDocumentArtifactsHandler recoveryHandler =
                recoveryProvider.GetRequiredService<
                    RecoverDocumentArtifactsHandler>();

            IVaultBackupService backupService =
                backupProvider.GetRequiredService<
                    IVaultBackupService>();

            // Act 1: import creates the encrypted artifact and then pauses.
            importTask =
                importHandler.HandleAsync(
                    new ImportDocumentCommand(
                        sourceFilePath,
                        "Backup Import Recovery Interleaving"),
                    cancellationToken);

            StoredArtifact storedArtifact =
                await artifactStored.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.True(
                File.Exists(
                    storedArtifact.StoredFilePath));

            // The artifact exists, but import has not yet returned from
            // StoreAsync and has not committed its document metadata.
            Assert.Null(
                await importProvider
                    .GetRequiredService<IDocumentRepository>()
                    .GetByIdAsync(
                        storedArtifact.DocumentId,
                        cancellationToken));

            // Act 2: recovery finds the artifact as an orphan and then
            // waits for the import-owned production document lease.
            recoveryTask =
                recoveryHandler.HandleAsync(
                    new RecoverDocumentArtifactsCommand(),
                    cancellationToken);

            Guid waitingDocumentId =
                await recoveryWaitingForLease.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                storedArtifact.DocumentId,
                waitingDocumentId);

            Assert.False(
                recoveryTask.IsCompleted);

            // Act 3: create a backup while import still owns the lease
            // and recovery is waiting for the same document.
            //
            // The completed SQLite snapshot must not contain the new
            // document row, so backup must not select this artifact.
            backupTask =
                backupService.CreateAsync(
                    backupDirectory,
                    cancellationToken);

            CreateVaultBackupResult backupResult =
                await backupTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            (string publishedBackupDirectory,
                VaultBackupManifest manifest) =
                await ReadAndValidateBackupAsync(
                    backupResult,
                    cancellationToken);

            // Assert: backup completed even though import and recovery
            // were both still waiting/holding the document coordination.
            Assert.Equal(
                3,
                manifest.Components.Count);

            Assert.DoesNotContain(
                manifest.Components,
                component =>
                    component.Kind ==
                    VaultBackupComponentKind.DocumentArtifact);

            Assert.Empty(
                Directory.EnumerateFiles(
                    Path.Combine(
                        publishedBackupDirectory,
                        "Documents"),
                    "*",
                    SearchOption.TopDirectoryOnly));

            Assert.True(
                File.Exists(
                    storedArtifact.StoredFilePath));

            Assert.False(
                importTask.IsCompleted);

            Assert.False(
                recoveryTask.IsCompleted);

            // Act 4: allow import to commit metadata. Recovery should
            // then acquire the lease and re-read the metadata.
            releaseImport.TrySetResult(true);

            ImportDocumentResult importResult =
                await importTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                ImportDocumentResultStatus.Success,
                importResult.Status);

            Assert.Equal(
                storedArtifact.DocumentId,
                importResult.DocumentId);

            RecoverDocumentArtifactsResult recoveryResult =
                await recoveryTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            // Assert: recovery invalidates its stale orphan finding
            // and preserves the artifact because metadata now exists.
            Assert.Equal(
                RecoverDocumentArtifactsResultStatus.PreservedForRecovery,
                recoveryResult.Status);

            DocumentArtifactReconciliationResult recoveryFinding =
                Assert.Single(
                    recoveryResult.Findings,
                    finding =>
                        finding.DocumentId ==
                        storedArtifact.DocumentId);

            Assert.Equal(
                DocumentArtifactReconciliationStatus.OrphanedArtifact,
                recoveryFinding.Status);

            Assert.Equal(
                DocumentArtifactReconciliationRecoveryAction.PreserveForRecovery,
                recoveryFinding.RecoveryAction);

            Assert.True(
                File.Exists(
                    storedArtifact.StoredFilePath));

            // The completed backup remains valid and still excludes
            // the document imported after its database snapshot.
            _ = await ReadAndValidateBackupAsync(
                backupResult,
                cancellationToken);
        }
        finally
        {
            // Release every deterministic barrier before observing tasks.
            releaseImport.TrySetResult(true);

            await ObserveCleanupAsync(importTask);
            await ObserveCleanupAsync(recoveryTask);
            await ObserveCleanupAsync(backupTask);

            DeleteTemporaryDirectory(sourceDirectory);
            DeleteTemporaryDirectory(backupDirectory);
        }
    }

    /// <summary>
    /// Proves that removal waits while backup owns the document lease,
    /// allowing backup to capture the artifact and publish a consistent
    /// database/artifact set before the source document is removed.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenRemovalStartsAfterBackupAcquiresDocumentLease_WaitsAndPublishesConsistentBackup()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        string sourceDirectory =
            CreateTemporaryDirectory();

        string backupDirectory =
            CreateTemporaryDirectory();

        string sourceFilePath =
            Path.Combine(
                sourceDirectory,
                "backup-removal-interleaving.txt");

        const string sourceText =
            "The backup must retain a complete encrypted copy before removal proceeds.";

        var backupLeaseAcquired =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseBackupLease =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var removalWaitingForLease =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        Task<CreateVaultBackupResult>? backupTask = null;
        Task<RemoveDocumentResult>? removalTask = null;

        try
        {
            await File.WriteAllTextAsync(
                sourceFilePath,
                sourceText,
                Encoding.UTF8,
                cancellationToken);

            // Provider A initializes the real vault and imports a document.
            ServiceProvider importProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                importProvider,
                cancellationToken);

            Document importedDocument =
                await ImportDocumentAsync(
                    importProvider,
                    sourceFilePath,
                    "Backup Removal Interleaving",
                    cancellationToken);

            Assert.True(
                File.Exists(
                    importedDocument.StoredFilePath));

            // Provider B pauses after acquiring the real production lease
            // for the imported document, before returning it to backup capture.
            ServiceProvider backupProvider =
                environment.CreateServiceProvider(
                    services =>
                    {
                        services.RemoveAll<IDocumentArtifactCoordinator>();

                        services.AddSingleton<IDocumentArtifactCoordinator>(
                            serviceProvider =>
                                new PausingAfterAcquireDocumentArtifactCoordinator(
                                    ActivatorUtilities.CreateInstance<
                                        DocumentArtifactCoordinator>(
                                            serviceProvider),
                                    importedDocument.Id,
                                    backupLeaseAcquired,
                                    releaseBackupLease));
                    });

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                backupProvider,
                cancellationToken);

            // Provider C observes removal waiting on the same production
            // document lease from its independent provider instance.
            ServiceProvider removalProvider =
                environment.CreateServiceProvider(
                    services =>
                    {
                        services.RemoveAll<IDocumentArtifactCoordinator>();

                        services.AddSingleton<IDocumentArtifactCoordinator>(
                            serviceProvider =>
                                new SignalingDocumentArtifactCoordinator(
                                    ActivatorUtilities.CreateInstance<
                                        DocumentArtifactCoordinator>(
                                            serviceProvider),
                                    removalWaitingForLease));
                    });

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                removalProvider,
                cancellationToken);

            IVaultBackupService backupService =
                backupProvider.GetRequiredService<
                    IVaultBackupService>();

            RemoveDocumentHandler removeHandler =
                removalProvider.GetRequiredService<
                    RemoveDocumentHandler>();

            // Act 1: start backup and wait until it owns the document lease.
            backupTask =
                backupService.CreateAsync(
                    backupDirectory,
                    cancellationToken);

            Guid leasedDocumentId =
                await backupLeaseAcquired.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                importedDocument.Id,
                leasedDocumentId);

            Assert.True(
                File.Exists(
                    importedDocument.StoredFilePath));

            // Act 2: removal starts through another production provider.
            removalTask =
                removeHandler.HandleAsync(
                    new RemoveDocumentCommand(
                        importedDocument.Id),
                    cancellationToken);

            Guid waitingDocumentId =
                await removalWaitingForLease.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            // Assert: the production coordinator is waiting for backup's
            // operating-system lease. Removal must not delete the artifact.
            Assert.Equal(
                importedDocument.Id,
                waitingDocumentId);

            Assert.False(
                removalTask.IsCompleted);

            Assert.True(
                File.Exists(
                    importedDocument.StoredFilePath));

            // Act 3: release backup. It copies and authenticates the staged
            // encrypted artifact while holding the production lease.
            releaseBackupLease.TrySetResult(true);

            CreateVaultBackupResult backupResult =
                await backupTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            // Removal can now acquire the lease and complete its destructive
            // source-vault operation.
            RemoveDocumentResult removalResult =
                await removalTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            // Assert: backup contains the document component that belongs
            // to its database snapshot and remains independently valid.
            Assert.Equal(
                RemoveDocumentResultStatus.Success,
                removalResult.Status);

            (string publishedBackupDirectory,
                VaultBackupManifest manifest) =
                await ReadAndValidateBackupAsync(
                    backupResult,
                    cancellationToken);

            Assert.Single(
                manifest.Components,
                component =>
                    component.Kind ==
                        VaultBackupComponentKind.DocumentArtifact &&
                    component.DocumentId ==
                        importedDocument.Id);

            string backedUpDocumentPath =
                Path.Combine(
                    publishedBackupDirectory,
                    "Documents",
                    $"{importedDocument.Id:N}.dvault");

            Assert.True(
                File.Exists(
                    backedUpDocumentPath));

            // The original document has now been removed successfully.
            Assert.False(
                File.Exists(
                    importedDocument.StoredFilePath));

            Assert.Null(
                await removalProvider
                    .GetRequiredService<IDocumentRepository>()
                    .GetByIdAsync(
                        importedDocument.Id,
                        cancellationToken));

            // Removal of the source artifact must not invalidate the
            // completed backup set.
            _ = await ReadAndValidateBackupAsync(
                backupResult,
                cancellationToken);
        }
        finally
        {
            releaseBackupLease.TrySetResult(true);

            await ObserveCleanupAsync(backupTask);
            await ObserveCleanupAsync(removalTask);

            DeleteTemporaryDirectory(sourceDirectory);
            DeleteTemporaryDirectory(backupDirectory);
        }
    }

    /// <summary>
    /// Proves that destructive recovery can hold a lease for an orphan
    /// while backup captures only the document identities present in
    /// its database snapshot.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenRecoveryDeletesAnOrphan_ExcludesOrphanFromBackupSnapshotInventory()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        string sourceDirectory =
            CreateTemporaryDirectory();

        string backupDirectory =
            CreateTemporaryDirectory();

        string trackedSourcePath =
            Path.Combine(
                sourceDirectory,
                "backup-tracked-document.txt");

        string orphanSourcePath =
            Path.Combine(
                sourceDirectory,
                "backup-orphan-document.txt");

        const string trackedContent =
            "This document is present in the database snapshot and must be backed up.";

        const string orphanContent =
            "This encrypted artifact has no database metadata and must be recovered.";

        var recoveryLeaseAcquired =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseRecoveryLease =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        Task<RecoverDocumentArtifactsResult>? recoveryTask = null;
        Task<CreateVaultBackupResult>? backupTask = null;

        try
        {
            await File.WriteAllTextAsync(
                trackedSourcePath,
                trackedContent,
                Encoding.UTF8,
                cancellationToken);

            await File.WriteAllTextAsync(
                orphanSourcePath,
                orphanContent,
                Encoding.UTF8,
                cancellationToken);

            // Initialize the encrypted vault and import one tracked document.
            ServiceProvider setupProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                setupProvider,
                cancellationToken);

            Document trackedDocument =
                await ImportDocumentAsync(
                    setupProvider,
                    trackedSourcePath,
                    "Backup Tracked Document",
                    cancellationToken);

            // Create a canonical encrypted artifact without database metadata.
            // This is the orphan that recovery is expected to delete.
            Guid orphanDocumentId =
                Guid.NewGuid();

            // Calculate the expected hash from the actual source-file bytes.
            // This includes any encoding preamble written by File.WriteAllTextAsync.
            byte[] orphanSourceBytes =
                await File.ReadAllBytesAsync(
                    orphanSourcePath,
                    cancellationToken);

            string orphanContentHash =
                Convert.ToHexString(
                    SHA256.HashData(
                        orphanSourceBytes))
                .ToLowerInvariant();

            string orphanArtifactPath =
                await setupProvider
                    .GetRequiredService<IStorageService>()
                    .StoreAsync(
                        orphanSourcePath,
                        orphanDocumentId,
                        cancellationToken,
                        expectedSha256Hash: orphanContentHash);

            Assert.True(
                File.Exists(orphanArtifactPath));

            Assert.Null(
                await setupProvider
                    .GetRequiredService<IDocumentRepository>()
                    .GetByIdAsync(
                        orphanDocumentId,
                        cancellationToken));

            // Provider B pauses recovery after it has acquired the
            // production lease for the orphan, but before destructive cleanup.
            ServiceProvider recoveryProvider =
                environment.CreateServiceProvider(
                    services =>
                    {
                        services.RemoveAll<IDocumentArtifactCoordinator>();

                        services.AddSingleton<IDocumentArtifactCoordinator>(
                            serviceProvider =>
                                new PausingAfterAcquireDocumentArtifactCoordinator(
                                    ActivatorUtilities.CreateInstance<
                                        DocumentArtifactCoordinator>(
                                            serviceProvider),
                                    orphanDocumentId,
                                    recoveryLeaseAcquired,
                                    releaseRecoveryLease));
                    });

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                recoveryProvider,
                cancellationToken);

            // Provider C performs normal production backup with its own
            // production document-artifact coordinator.
            ServiceProvider backupProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                backupProvider,
                cancellationToken);

            RecoverDocumentArtifactsHandler recoveryHandler =
                recoveryProvider.GetRequiredService<
                    RecoverDocumentArtifactsHandler>();

            IVaultBackupService backupService =
                backupProvider.GetRequiredService<
                    IVaultBackupService>();

            // Act 1: recovery finds the orphan and acquires its document lease.
            recoveryTask =
                recoveryHandler.HandleAsync(
                    new RecoverDocumentArtifactsCommand(),
                    cancellationToken);

            Guid leasedOrphanId =
                await recoveryLeaseAcquired.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                orphanDocumentId,
                leasedOrphanId);

            Assert.True(
                File.Exists(orphanArtifactPath));

            // Act 2: backup runs while recovery is holding the orphan lease.
            //
            // The SQLite snapshot contains the tracked document but not the
            // orphan, so backup must not enumerate or attempt to capture it.
            backupTask =
                backupService.CreateAsync(
                    backupDirectory,
                    cancellationToken);

            CreateVaultBackupResult backupResult =
                await backupTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            (string publishedBackupDirectory,
                VaultBackupManifest manifest) =
                await ReadAndValidateBackupAsync(
                    backupResult,
                    cancellationToken);

            // Assert: the database-snapshot document is included.
            Assert.Single(
                manifest.Components,
                component =>
                    component.Kind ==
                        VaultBackupComponentKind.DocumentArtifact &&
                    component.DocumentId ==
                        trackedDocument.Id);

            // The orphan must never be included, even though its encrypted
            // source artifact exists while backup is being created.
            Assert.DoesNotContain(
                manifest.Components,
                component =>
                    component.Kind ==
                        VaultBackupComponentKind.DocumentArtifact &&
                    component.DocumentId ==
                        orphanDocumentId);

            Assert.True(
                File.Exists(orphanArtifactPath));

            Assert.True(
                File.Exists(
                    Path.Combine(
                        publishedBackupDirectory,
                        "Documents",
                        $"{trackedDocument.Id:N}.dvault")));

            Assert.False(
                File.Exists(
                    Path.Combine(
                        publishedBackupDirectory,
                        "Documents",
                        $"{orphanDocumentId:N}.dvault")));

            // Act 3: allow recovery to continue and delete the orphan.
            releaseRecoveryLease.TrySetResult(true);

            RecoverDocumentArtifactsResult recoveryResult =
                await recoveryTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                RecoverDocumentArtifactsResultStatus.Recovered,
                recoveryResult.Status);

            DocumentArtifactReconciliationResult orphanFinding =
                Assert.Single(
                    recoveryResult.Findings,
                    finding =>
                        finding.DocumentId ==
                        orphanDocumentId);

            Assert.Equal(
                DocumentArtifactReconciliationStatus.OrphanedArtifact,
                orphanFinding.Status);

            Assert.Equal(
                DocumentArtifactReconciliationRecoveryAction.CleanupOrphanedArtifact,
                orphanFinding.RecoveryAction);

            Assert.False(
                File.Exists(orphanArtifactPath));

            // The source cleanup must not affect the already-published backup.
            _ = await ReadAndValidateBackupAsync(
                backupResult,
                cancellationToken);
        }
        finally
        {
            releaseRecoveryLease.TrySetResult(true);

            await ObserveCleanupAsync(recoveryTask);
            await ObserveCleanupAsync(backupTask);

            DeleteTemporaryDirectory(sourceDirectory);
            DeleteTemporaryDirectory(backupDirectory);
        }
    }

    /// <summary>
    /// Proves that holding the backup lease for one document does not block
    /// an unrelated import for another document, and that the later import
    /// is not added to the already-established database snapshot.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenHoldingOneDocumentLease_DoesNotBlockImportForIndependentDocument()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        string sourceDirectory =
            CreateTemporaryDirectory();

        string backupDirectory =
            CreateTemporaryDirectory();

        string trackedSourcePath =
            Path.Combine(
                sourceDirectory,
                "backup-existing-document.txt");

        string concurrentImportSourcePath =
            Path.Combine(
                sourceDirectory,
                "backup-concurrent-import.txt");

        const string trackedContent =
            "This document belongs to the database snapshot captured by backup.";

        const string concurrentImportContent =
            "This document is imported independently while backup holds another document lease.";

        var backupLeaseAcquired =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseBackupLease =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        Task<CreateVaultBackupResult>? backupTask = null;

        Task<ImportDocumentResult>? concurrentImportTask = null;

        try
        {
            await File.WriteAllTextAsync(
                trackedSourcePath,
                trackedContent,
                Encoding.UTF8,
                cancellationToken);

            await File.WriteAllTextAsync(
                concurrentImportSourcePath,
                concurrentImportContent,
                Encoding.UTF8,
                cancellationToken);

            // Initialize the encrypted vault and import the document
            // that will be represented in the backup database snapshot.
            ServiceProvider setupProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                setupProvider,
                cancellationToken);

            Document trackedDocument =
                await ImportDocumentAsync(
                    setupProvider,
                    trackedSourcePath,
                    "Existing Backup Document",
                    cancellationToken);

            Assert.True(
                File.Exists(
                    trackedDocument.StoredFilePath));

            // Provider B performs backup and pauses after acquiring
            // the real production lease for the tracked document.
            ServiceProvider backupProvider =
                environment.CreateServiceProvider(
                    services =>
                    {
                        services.RemoveAll<IDocumentArtifactCoordinator>();

                        services.AddSingleton<IDocumentArtifactCoordinator>(
                            serviceProvider =>
                                new PausingAfterAcquireDocumentArtifactCoordinator(
                                    ActivatorUtilities.CreateInstance<
                                        DocumentArtifactCoordinator>(
                                            serviceProvider),
                                    trackedDocument.Id,
                                    backupLeaseAcquired,
                                    releaseBackupLease));
                    });

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                backupProvider,
                cancellationToken);

            // Provider C performs an unrelated import through its own
            // production service graph and document-artifact coordinator.
            ServiceProvider importProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                importProvider,
                cancellationToken);

            IVaultBackupService backupService =
                backupProvider.GetRequiredService<
                    IVaultBackupService>();

            ImportDocumentHandler importHandler =
                importProvider.GetRequiredService<
                    ImportDocumentHandler>();

            // Act 1: start backup. Wait until it owns the actual production
            // document lease for the tracked document.
            backupTask =
                backupService.CreateAsync(
                    backupDirectory,
                    cancellationToken);

            Guid leasedDocumentId =
                await backupLeaseAcquired.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                trackedDocument.Id,
                leasedDocumentId);

            Assert.False(
                backupTask.IsCompleted);

            Assert.True(
                File.Exists(
                    trackedDocument.StoredFilePath));

            // Act 2: start an import for a different document ID while backup
            // still holds the first document's production lease.
            concurrentImportTask =
                importHandler.HandleAsync(
                    new ImportDocumentCommand(
                        concurrentImportSourcePath,
                        "Independent Concurrent Import"),
                    cancellationToken);

            ImportDocumentResult concurrentImportResult =
                await concurrentImportTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            // Assert: the unrelated import completes while backup remains
            // paused holding the tracked document's lease.
            Assert.Equal(
                ImportDocumentResultStatus.Success,
                concurrentImportResult.Status);

            Assert.NotNull(
                concurrentImportResult.DocumentId);

            Guid concurrentDocumentId =
                concurrentImportResult.DocumentId.Value;

            Assert.NotEqual(
                trackedDocument.Id,
                concurrentDocumentId);

            Assert.False(
                backupTask.IsCompleted);

            Document? concurrentlyImportedDocument =
                await importProvider
                    .GetRequiredService<IDocumentRepository>()
                    .GetByIdAsync(
                        concurrentDocumentId,
                        cancellationToken);

            Assert.NotNull(
                concurrentlyImportedDocument);

            Assert.True(
                File.Exists(
                    concurrentlyImportedDocument.StoredFilePath));

            // Act 3: release backup so it can finish copying and validating
            // the document represented by its previously captured database snapshot.
            releaseBackupLease.TrySetResult(true);

            CreateVaultBackupResult backupResult =
                await backupTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            (string publishedBackupDirectory,
                VaultBackupManifest manifest) =
                await ReadAndValidateBackupAsync(
                    backupResult,
                    cancellationToken);

            // Assert: the original snapshot document is included.
            Assert.Single(
                manifest.Components,
                component =>
                    component.Kind ==
                        VaultBackupComponentKind.DocumentArtifact &&
                    component.DocumentId ==
                        trackedDocument.Id);

            // The document imported after the backup snapshot must not
            // appear in the completed backup component inventory.
            Assert.DoesNotContain(
                manifest.Components,
                component =>
                    component.Kind ==
                        VaultBackupComponentKind.DocumentArtifact &&
                    component.DocumentId ==
                        concurrentDocumentId);

            Assert.True(
                File.Exists(
                    Path.Combine(
                        publishedBackupDirectory,
                        "Documents",
                        $"{trackedDocument.Id:N}.dvault")));

            Assert.False(
                File.Exists(
                    Path.Combine(
                        publishedBackupDirectory,
                        "Documents",
                        $"{concurrentDocumentId:N}.dvault")));

            // Both documents remain available in the active encrypted vault.
            Assert.True(
                File.Exists(
                    trackedDocument.StoredFilePath));

            Assert.True(
                File.Exists(
                    concurrentlyImportedDocument.StoredFilePath));

            // The completed backup remains valid after the concurrent import.
            _ = await ReadAndValidateBackupAsync(
                backupResult,
                cancellationToken);
        }
        finally
        {
            // Release backup even when an assertion or import fails.
            releaseBackupLease.TrySetResult(true);

            await ObserveCleanupAsync(backupTask);
            await ObserveCleanupAsync(concurrentImportTask);

            DeleteTemporaryDirectory(sourceDirectory);
            DeleteTemporaryDirectory(backupDirectory);
        }
    }

    /// <summary>
    /// Proves that when removal acquires a document lease after the backup
    /// database snapshot has been captured but before backup acquires that
    /// lease, backup fails without publishing an incomplete component set.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenRemovalWinsLeaseAfterBackupSnapshot_FailsWithoutPublishingIncompleteBackup()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        string sourceDirectory =
            CreateTemporaryDirectory();

        string backupDirectory =
            CreateTemporaryDirectory();

        string sourceFilePath =
            Path.Combine(
                sourceDirectory,
                "backup-removal-wins-lease.txt");

        const string sourceContent =
            "This document belongs to the captured backup database snapshot.";

        const string sentinelFileName =
            "preserve-existing-destination-file.txt";

        const string sentinelContent =
            "This unrelated destination file must remain untouched.";

        var backupWaitingBeforeLeaseAcquisition =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseBackupLeaseAcquisition =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        Task<CreateVaultBackupResult>? backupTask = null;

        Task<RemoveDocumentResult>? removalTask = null;

        try
        {
            await File.WriteAllTextAsync(
                sourceFilePath,
                sourceContent,
                Encoding.UTF8,
                cancellationToken);

            await File.WriteAllTextAsync(
                Path.Combine(
                    backupDirectory,
                    sentinelFileName),
                sentinelContent,
                cancellationToken);

            // Provider A initializes the encrypted vault and imports
            // the document that will be represented in the backup snapshot.
            ServiceProvider setupProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                setupProvider,
                cancellationToken);

            Document trackedDocument =
                await ImportDocumentAsync(
                    setupProvider,
                    sourceFilePath,
                    "Backup Removal Lease Race",
                    cancellationToken);

            Assert.True(
                File.Exists(
                    trackedDocument.StoredFilePath));

            // Provider B performs backup. Its coordinator decorator pauses
            // before delegating acquisition of the tracked document lease.
            //
            // Reaching the decorator proves that the database snapshot has
            // already been captured and the document inventory is being processed.
            ServiceProvider backupProvider =
                environment.CreateServiceProvider(
                    services =>
                    {
                        services.RemoveAll<IDocumentArtifactCoordinator>();

                        services.AddSingleton<IDocumentArtifactCoordinator>(
                            serviceProvider =>
                                new PausingBeforeAcquireDocumentArtifactCoordinator(
                                    ActivatorUtilities.CreateInstance<
                                        DocumentArtifactCoordinator>(
                                            serviceProvider),
                                    trackedDocument.Id,
                                    backupWaitingBeforeLeaseAcquisition,
                                    releaseBackupLeaseAcquisition));
                    });

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                backupProvider,
                cancellationToken);

            // Provider C performs removal through an independent production
            // service graph and its own real document-artifact coordinator.
            ServiceProvider removalProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                removalProvider,
                cancellationToken);

            IVaultBackupService backupService =
                backupProvider.GetRequiredService<
                    IVaultBackupService>();

            RemoveDocumentHandler removeHandler =
                removalProvider.GetRequiredService<
                    RemoveDocumentHandler>();

            // Act 1: start backup and wait until its database snapshot has
            // been captured and it reaches the document lease acquisition boundary.
            backupTask =
                backupService.CreateAsync(
                    backupDirectory,
                    cancellationToken);

            Guid backupDocumentId =
                await backupWaitingBeforeLeaseAcquisition.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                trackedDocument.Id,
                backupDocumentId);

            Assert.False(
                backupTask.IsCompleted);

            // The backup decorator has not delegated to the real coordinator,
            // so backup does not yet own the tracked document lease.
            Assert.True(
                File.Exists(
                    trackedDocument.StoredFilePath));

            // Act 2: removal wins the production document lease.
            removalTask =
                removeHandler.HandleAsync(
                    new RemoveDocumentCommand(
                        trackedDocument.Id),
                    cancellationToken);

            RemoveDocumentResult removalResult =
                await removalTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            // Assert: removal successfully deletes the source artifact
            // and removes the document metadata from the active vault.
            Assert.Equal(
                RemoveDocumentResultStatus.Success,
                removalResult.Status);

            Assert.False(
                File.Exists(
                    trackedDocument.StoredFilePath));

            Assert.Null(
                await removalProvider
                    .GetRequiredService<IDocumentRepository>()
                    .GetByIdAsync(
                        trackedDocument.Id,
                        cancellationToken));

            // The backup still holds its earlier immutable database snapshot.
            // That snapshot requires the artifact that removal has now deleted.
            Assert.False(
                backupTask.IsCompleted);

            // Act 3: allow backup to acquire the now-available real production
            // document lease. The required canonical artifact no longer exists.
            releaseBackupLeaseAcquisition.TrySetResult(true);

            CreateVaultBackupResult backupResult =
                await backupTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            // Assert: backup must fail closed rather than publish a database
            // snapshot whose required document artifact is missing.
            Assert.Equal(
                CreateVaultBackupResultStatus.InvalidSourceState,
                backupResult.Status);

            Assert.Null(
                backupResult.BackupId);

            Assert.Null(
                backupResult.BackupDirectoryPath);

            // No completed backup may be published for this incomplete set.
            Assert.Empty(
                Directory.EnumerateDirectories(
                    backupDirectory,
                    "DeskVault-Backup-*",
                    SearchOption.TopDirectoryOnly));

            // The operation-owned staging directory and its partial contents
            // must be cleaned after the source-state validation failure.
            Assert.Empty(
                Directory.EnumerateDirectories(
                    backupDirectory,
                    ".DeskVault-Backup-*.staging",
                    SearchOption.TopDirectoryOnly));

            // Cleanup must preserve unrelated destination content.
            Assert.Equal(
                sentinelContent,
                await File.ReadAllTextAsync(
                    Path.Combine(
                        backupDirectory,
                        sentinelFileName),
                    cancellationToken));
        }
        finally
        {
            // Never leave backup paused before production lease acquisition.
            releaseBackupLeaseAcquisition.TrySetResult(true);

            await ObserveCleanupAsync(backupTask);
            await ObserveCleanupAsync(removalTask);

            DeleteTemporaryDirectory(sourceDirectory);
            DeleteTemporaryDirectory(backupDirectory);
        }
    }

    /// <summary>
    /// Verifies that cancellation after the database snapshot and encrypted
    /// document artifact have been captured removes the complete operation-owned
    /// staging set and does not publish an incomplete backup.
    /// </summary>
    [Fact]
    public async Task CreateAsync_WhenCancelledDuringManifestCreation_CleansCapturedStagingSet()
    {
        // Arrange
        CancellationToken testCancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        string sourceDirectory =
            CreateTemporaryDirectory();

        string backupDirectory =
            CreateTemporaryDirectory();

        string sourceFilePath =
            Path.Combine(
                sourceDirectory,
                "backup-cancellation-after-capture.txt");

        const string sourceContent =
            "This document is captured before cancellation during manifest creation.";

        const string sentinelFileName =
            "preserve-existing-destination-file.txt";

        const string sentinelContent =
            "Unrelated destination content must remain unchanged.";

        using var cancellationTokenSource =
            new CancellationTokenSource();

        Task<CreateVaultBackupResult>? backupTask = null;

        bool capturedComponentsObserved = false;

        CancellingAfterSecondDocumentKeyRetrievalService?
            cancellingDocumentKeyService = null;

        try
        {
            await File.WriteAllTextAsync(
                sourceFilePath,
                sourceContent,
                Encoding.UTF8,
                testCancellationToken);

            string sentinelPath =
                Path.Combine(
                    backupDirectory,
                    sentinelFileName);

            await File.WriteAllTextAsync(
                sentinelPath,
                sentinelContent,
                testCancellationToken);

            // Provider A initializes the encrypted vault and imports
            // the document that will be included in the backup snapshot.
            ServiceProvider setupProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                setupProvider,
                testCancellationToken);

            Document trackedDocument =
                await ImportDocumentAsync(
                    setupProvider,
                    sourceFilePath,
                    "Backup Cancellation After Capture",
                    testCancellationToken);

            Assert.True(
                File.Exists(
                    trackedDocument.StoredFilePath));

            // Retain the real session-authorized document key service.
            // The backup provider delegates to it through a test wrapper.
            IEncryptionKeyService innerDocumentKeyService =
                setupProvider.GetRequiredService<
                    IEncryptionKeyService>();

            // Provider B uses its own production service graph.
            // Only document-key retrieval is decorated for deterministic
            // cancellation after the document artifact has been captured.
            ServiceProvider backupProvider =
                environment.CreateServiceProvider(
                    services =>
                    {
                        services.RemoveAll<IEncryptionKeyService>();

                        services.AddSingleton<IEncryptionKeyService>(
                            _ =>
                            {
                                cancellingDocumentKeyService =
                                    new CancellingAfterSecondDocumentKeyRetrievalService(
                                        innerDocumentKeyService,
                                        cancellationTokenSource,
                                        () =>
                                        {
                                            // The second document-key retrieval
                                            // occurs during manifest creation.
                                            // Both captured component files must
                                            // already exist at this point.
                                            string stagingDirectory =
                                                Assert.Single(
                                                    Directory.EnumerateDirectories(
                                                        backupDirectory,
                                                        ".DeskVault-Backup-*.staging",
                                                        SearchOption.TopDirectoryOnly));

                                            string stagedDatabasePath =
                                                Path.Combine(
                                                    stagingDirectory,
                                                    "Database",
                                                    "DeskVault.db");

                                            string stagedDocumentPath =
                                                Path.Combine(
                                                    stagingDirectory,
                                                    "Documents",
                                                    $"{trackedDocument.Id:N}.dvault");

                                            Assert.True(
                                                File.Exists(
                                                    stagedDatabasePath));

                                            Assert.True(
                                                File.Exists(
                                                    stagedDocumentPath));

                                            capturedComponentsObserved = true;
                                        });

                                return cancellingDocumentKeyService;
                            });
                    });

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                backupProvider,
                testCancellationToken);

            // Resolve the decorated singleton explicitly. DI singleton
            // factories are lazy and may not have run during initialization.
            IEncryptionKeyService resolvedDocumentKeyService =
                backupProvider.GetRequiredService<
                    IEncryptionKeyService>();

            cancellingDocumentKeyService =
                Assert.IsType<
                    CancellingAfterSecondDocumentKeyRetrievalService>(
                        resolvedDocumentKeyService);

            // Arm only after provider initialization and explicit resolution.
            // Initialization-time retrievals cannot affect the call count.
            cancellingDocumentKeyService.Arm();

            IVaultBackupService backupService =
                backupProvider.GetRequiredService<
                    IVaultBackupService>();

            // Act: backup captures the encrypted SQLite snapshot and document
            // artifact. Cancellation is requested during manifest creation.
            backupTask =
                backupService.CreateAsync(
                    backupDirectory,
                    cancellationTokenSource.Token);

            CreateVaultBackupResult backupResult =
                await backupTask.WaitAsync(
                    OperationTimeout,
                    testCancellationToken);

            // Assert: cancellation callback was reached only after both
            // the database and document components existed in staging.
            Assert.True(
                capturedComponentsObserved);

            Assert.Equal(
                2,
                cancellingDocumentKeyService.ArmedRetrievalCount);

            Assert.True(
                cancellationTokenSource.IsCancellationRequested);

            Assert.Equal(
                CreateVaultBackupResultStatus.Cancelled,
                backupResult.Status);

            Assert.Null(
                backupResult.BackupId);

            Assert.Null(
                backupResult.BackupDirectoryPath);

            // The complete staging directory must be removed because
            // the operation owned all of its contents.
            Assert.Empty(
                Directory.EnumerateDirectories(
                    backupDirectory,
                    ".DeskVault-Backup-*.staging",
                    SearchOption.TopDirectoryOnly));

            // No completed backup may be published after cancellation.
            Assert.Empty(
                Directory.EnumerateDirectories(
                    backupDirectory,
                    "DeskVault-Backup-*",
                    SearchOption.TopDirectoryOnly));

            // The source document remains intact in the active encrypted vault.
            Assert.True(
                File.Exists(
                    trackedDocument.StoredFilePath));

            Assert.NotNull(
                await setupProvider
                    .GetRequiredService<IDocumentRepository>()
                    .GetByIdAsync(
                        trackedDocument.Id,
                        testCancellationToken));

            // Unrelated destination content must remain unchanged.
            Assert.Equal(
                sentinelContent,
                await File.ReadAllTextAsync(
                    sentinelPath,
                    testCancellationToken));

            Assert.Single(
                Directory.EnumerateFileSystemEntries(
                    backupDirectory));
        }
        finally
        {
            // Cancellation is idempotent and prevents a parked operation
            // from being left behind if the test exits unexpectedly.
            await cancellationTokenSource.CancelAsync();

            await ObserveCleanupAsync(
                backupTask);

            DeleteTemporaryDirectory(
                sourceDirectory);

            DeleteTemporaryDirectory(
                backupDirectory);
        }
    }

    /// <summary>
    /// Imports a document through the production Application handler and
    /// returns the persisted document record.
    /// </summary>
    private static async Task<Document> ImportDocumentAsync(
        IServiceProvider serviceProvider,
        string sourceFilePath,
        string displayName,
        CancellationToken cancellationToken)
    {
        ImportDocumentResult importResult =
            await serviceProvider
                .GetRequiredService<ImportDocumentHandler>()
                .HandleAsync(
                    new ImportDocumentCommand(
                        sourceFilePath,
                        displayName),
                    cancellationToken);

        Assert.Equal(
            ImportDocumentResultStatus.Success,
            importResult.Status);

        Assert.NotNull(
            importResult.DocumentId);

        Document? document =
            await serviceProvider
                .GetRequiredService<IDocumentRepository>()
                .GetByIdAsync(
                    importResult.DocumentId.Value,
                    cancellationToken);

        return Assert.IsType<Document>(
            document);
    }

    /// <summary>
    /// Validates a completed backup through the production staged-set validator.
    /// </summary>
    private static async Task<(string BackupDirectory, VaultBackupManifest Manifest)>
        ReadAndValidateBackupAsync(
            CreateVaultBackupResult backupResult,
            CancellationToken cancellationToken)
    {
        Assert.Equal(
            CreateVaultBackupResultStatus.Completed,
            backupResult.Status);

        Assert.NotNull(
            backupResult.BackupId);

        string backupDirectory =
            Assert.IsType<string>(
                backupResult.BackupDirectoryPath);

        string manifestPath =
            Path.Combine(
                backupDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        byte[] serializedManifest =
            await File.ReadAllBytesAsync(
                manifestPath,
                cancellationToken);

        VaultBackupManifest manifest =
            await VaultBackupStagedSetValidator.ValidateAsync(
                backupDirectory,
                serializedManifest,
                cancellationToken);

        Assert.Equal(
            backupResult.BackupId,
            manifest.BackupId);

        return (
            backupDirectory,
            manifest);
    }

    /// <summary>
    /// Observes an operation during cleanup without using the possibly
    /// cancelled test token.
    /// </summary>
    private static async Task ObserveCleanupAsync(
        Task? operation)
    {
        if (operation is null)
        {
            return;
        }

        try
        {
            await operation.WaitAsync(
                OperationTimeout,
                CancellationToken.None);
        }
        catch (Exception)
        {
            // Preserve the primary test failure.
        }
    }

    /// <summary>
    /// Creates an isolated temporary directory for one test resource.
    /// </summary>
    private static string CreateTemporaryDirectory()
    {
        string directory =
            Path.Combine(
                Path.GetTempPath(),
                "DeskVaultVaultBackupArtifactConcurrencyIntegrationTests",
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(directory);

        return directory;
    }

    /// <summary>
    /// Removes an isolated temporary directory.
    /// </summary>
    private static void DeleteTemporaryDirectory(
        string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(
                directory,
                recursive: true);
        }
    }

    /// <summary>
    /// Identifies the canonical encrypted artifact produced by a real
    /// storage operation whose caller is currently paused.
    /// </summary>
    private sealed record StoredArtifact(
        Guid DocumentId,
        string StoredFilePath);

    /// <summary>
    /// Delegates to production encrypted storage and pauses only after
    /// the encrypted artifact has been successfully written and closed.
    /// </summary>
    private sealed class BlockingAfterStoreStorageService
        : IStorageService
    {
        private readonly IStorageService _inner;
        private readonly TaskCompletionSource<StoredArtifact> _artifactStored;
        private readonly TaskCompletionSource<bool> _releaseImport;

        public BlockingAfterStoreStorageService(
            IStorageService inner,
            TaskCompletionSource<StoredArtifact> artifactStored,
            TaskCompletionSource<bool> releaseImport)
        {
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentNullException.ThrowIfNull(artifactStored);
            ArgumentNullException.ThrowIfNull(releaseImport);

            _inner = inner;
            _artifactStored = artifactStored;
            _releaseImport = releaseImport;
        }

        public async Task<string> StoreAsync(
            string sourceFilePath,
            Guid documentId,
            CancellationToken cancellationToken = default,
            string? expectedSha256Hash = null)
        {
            string storedFilePath =
                await _inner.StoreAsync(
                    sourceFilePath,
                    documentId,
                    cancellationToken,
                    expectedSha256Hash).ConfigureAwait(false);

            // Signal only after the real encrypted artifact is complete.
            _artifactStored.TrySetResult(
                new StoredArtifact(
                    documentId,
                    storedFilePath));

            await _releaseImport.Task.WaitAsync(
                cancellationToken).ConfigureAwait(false);

            return storedFilePath;
        }

        public Task DeleteAsync(
            Guid documentId,
            CancellationToken cancellationToken = default)
        {
            return _inner.DeleteAsync(
                documentId,
                cancellationToken);
        }

        public bool IsOwnedArtifactPath(
            Guid documentId,
            string storedFilePath)
        {
            return _inner.IsOwnedArtifactPath(
                documentId,
                storedFilePath);
        }
    }

    /// <summary>
    /// Delegates to the production coordinator and signals when an
    /// acquisition is blocked by another production lease owner.
    /// </summary>
    private sealed class SignalingDocumentArtifactCoordinator
        : IDocumentArtifactCoordinator
    {
        private readonly IDocumentArtifactCoordinator _inner;
        private readonly TaskCompletionSource<Guid> _waitingForLease;

        public SignalingDocumentArtifactCoordinator(
            IDocumentArtifactCoordinator inner,
            TaskCompletionSource<Guid> waitingForLease)
        {
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentNullException.ThrowIfNull(waitingForLease);

            _inner = inner;
            _waitingForLease = waitingForLease;
        }

        public async Task<IAsyncDisposable> AcquireAsync(
            Guid documentId,
            CancellationToken cancellationToken = default)
        {
            Task<IAsyncDisposable> acquisition =
                _inner.AcquireAsync(
                    documentId,
                    cancellationToken);

            // An incomplete task indicates that the production coordinator
            // encountered the existing exclusive document lease.
            if (!acquisition.IsCompleted)
            {
                _waitingForLease.TrySetResult(
                    documentId);
            }

            return await acquisition.ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Pauses before delegating a targeted document lease acquisition
    /// to the production coordinator. This allows another independent
    /// provider to win the lease after the backup database snapshot exists.
    /// </summary>
    private sealed class PausingBeforeAcquireDocumentArtifactCoordinator
        : IDocumentArtifactCoordinator
    {
        private readonly IDocumentArtifactCoordinator _inner;

        private readonly Guid _targetDocumentId;

        private readonly TaskCompletionSource<Guid> _acquisitionAttempted;

        private readonly TaskCompletionSource<bool> _releaseAcquisition;

        private int _pauseState;

        public PausingBeforeAcquireDocumentArtifactCoordinator(
            IDocumentArtifactCoordinator inner,
            Guid targetDocumentId,
            TaskCompletionSource<Guid> acquisitionAttempted,
            TaskCompletionSource<bool> releaseAcquisition)
        {
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentNullException.ThrowIfNull(acquisitionAttempted);
            ArgumentNullException.ThrowIfNull(releaseAcquisition);

            if (targetDocumentId == Guid.Empty)
            {
                throw new ArgumentException(
                    "The target document identity must not be empty.",
                    nameof(targetDocumentId));
            }

            _inner = inner;
            _targetDocumentId = targetDocumentId;
            _acquisitionAttempted = acquisitionAttempted;
            _releaseAcquisition = releaseAcquisition;
        }

        public async Task<IAsyncDisposable> AcquireAsync(
            Guid documentId,
            CancellationToken cancellationToken = default)
        {
            bool shouldPause =
                documentId == _targetDocumentId &&
                Interlocked.Exchange(
                    ref _pauseState,
                    1) == 0;

            if (shouldPause)
            {
                // Signal that backup reached the lease boundary after its
                // database snapshot was already captured.
                _acquisitionAttempted.TrySetResult(
                    documentId);

                // Do not acquire the production lease until the test allows it.
                // This gives the independent removal provider the opportunity
                // to acquire the real lease and remove the source artifact.
                await _releaseAcquisition.Task.WaitAsync(
                    cancellationToken).ConfigureAwait(false);
            }

            // All actual coordination remains delegated to the production
            // DocumentArtifactCoordinator implementation.
            return await _inner.AcquireAsync(
                documentId,
                cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Acquires the real production document lease, signals the test,
    /// and retains the lease until the deterministic barrier is released.
    /// </summary>
    private sealed class PausingAfterAcquireDocumentArtifactCoordinator
        : IDocumentArtifactCoordinator
    {
        private readonly IDocumentArtifactCoordinator _inner;
        private readonly Guid _targetDocumentId;
        private readonly TaskCompletionSource<Guid> _leaseAcquired;
        private readonly TaskCompletionSource<bool> _releaseLease;

        private int _pauseState;

        public PausingAfterAcquireDocumentArtifactCoordinator(
            IDocumentArtifactCoordinator inner,
            Guid targetDocumentId,
            TaskCompletionSource<Guid> leaseAcquired,
            TaskCompletionSource<bool> releaseLease)
        {
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentNullException.ThrowIfNull(leaseAcquired);
            ArgumentNullException.ThrowIfNull(releaseLease);

            if (targetDocumentId == Guid.Empty)
            {
                throw new ArgumentException(
                    "The target document identity must not be empty.",
                    nameof(targetDocumentId));
            }

            _inner = inner;
            _targetDocumentId = targetDocumentId;
            _leaseAcquired = leaseAcquired;
            _releaseLease = releaseLease;
        }

        public async Task<IAsyncDisposable> AcquireAsync(
            Guid documentId,
            CancellationToken cancellationToken = default)
        {
            IAsyncDisposable lease =
                await _inner.AcquireAsync(
                    documentId,
                    cancellationToken).ConfigureAwait(false);

            bool shouldPause =
                documentId == _targetDocumentId &&
                Interlocked.Exchange(
                    ref _pauseState,
                    1) == 0;

            if (!shouldPause)
            {
                return lease;
            }

            _leaseAcquired.TrySetResult(
                documentId);

            try
            {
                // Keep the real OS-backed production lease alive while
                // the competing operation attempts to acquire the same ID.
                await _releaseLease.Task.WaitAsync(
                    cancellationToken).ConfigureAwait(false);

                return lease;
            }
            catch
            {
                // If the wait is cancelled or fails, do not leak the lease.
                await lease.DisposeAsync().ConfigureAwait(false);

                throw;
            }
        }
    }

    /// <summary>
    /// Delegates document-key retrieval to the real session-authorized
    /// implementation and requests cancellation after its second armed
    /// retrieval. The second retrieval occurs during backup manifest creation
    /// after the encrypted document artifact has been captured and authenticated.
    /// </summary>
    private sealed class CancellingAfterSecondDocumentKeyRetrievalService
        : IEncryptionKeyService
    {
        private readonly IEncryptionKeyService _inner;

        private readonly CancellationTokenSource _cancellationTokenSource;

        private readonly Action _beforeCancellation;

        private int _isArmed;

        private int _armedRetrievalCount;

        public int ArmedRetrievalCount =>
            Volatile.Read(
                ref _armedRetrievalCount);

        public CancellingAfterSecondDocumentKeyRetrievalService(
            IEncryptionKeyService inner,
            CancellationTokenSource cancellationTokenSource,
            Action beforeCancellation)
        {
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentNullException.ThrowIfNull(cancellationTokenSource);
            ArgumentNullException.ThrowIfNull(beforeCancellation);

            _inner = inner;
            _cancellationTokenSource = cancellationTokenSource;
            _beforeCancellation = beforeCancellation;
        }

        /// <summary>
        /// Enables deterministic retrieval counting after provider initialization.
        /// </summary>
        public void Arm()
        {
            Interlocked.Exchange(
                ref _armedRetrievalCount,
                0);

            Interlocked.Exchange(
                ref _isArmed,
                1);
        }

        public async Task<EncryptionKeyMaterial> GetKeyAsync(
            CancellationToken cancellationToken = default)
        {
            EncryptionKeyMaterial keyMaterial =
                await _inner.GetKeyAsync(
                    cancellationToken).ConfigureAwait(false);

            if (Volatile.Read(ref _isArmed) == 0)
            {
                return keyMaterial;
            }

            int retrievalCount =
                Interlocked.Increment(
                    ref _armedRetrievalCount);

            if (retrievalCount == 2)
            {
                // The first armed retrieval authenticates the staged encrypted
                // document. The second is the manifest factory's strict
                // document-key retrieval.
                _beforeCancellation();

                await _cancellationTokenSource.CancelAsync();
            }

            return keyMaterial;
        }
    }
}
