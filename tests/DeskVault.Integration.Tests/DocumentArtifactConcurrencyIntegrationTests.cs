using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Documents.Commands.RecoverDocumentArtifacts;
using DeskVault.Application.Documents.Queries.ReconcileDocumentArtifacts;
using DeskVault.Application.Interfaces;
using DeskVault.Domain.Documents;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies document-artifact concurrency through independent production
/// providers using the encrypted SQLite database and encrypted artifact path.
/// </summary>
/// <remarks>
/// The import provider initializes the shared vault.
/// The recovery provider reuses that initialized state while retaining
/// an independent coordinator and authenticated session.
/// The final verification provider is explicitly initialized to preserve fresh-provider reopening coverage.
/// </remarks>
public sealed class DocumentArtifactConcurrencyIntegrationTests
{
    private static readonly TimeSpan OperationTimeout =
        TimeSpan.FromSeconds(20);

    /// <summary>
    /// Proves that recovery waits for an import which has stored its encrypted
    /// artifact but has not yet published its database metadata.
    /// </summary>
    [Fact]
    public async Task Recovery_WhenImportHasStoredEncryptedArtifactButHasNotPublishedMetadata_WaitsAndPreservesItAcrossIndependentEncryptedVaultProviders()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        string sourceFilePath =
            Path.Combine(
                environment.RootDirectory,
                "concurrent-import-recovery.txt");

        const string sourceText =
            "Encrypted active-vault import and recovery concurrency integration test.";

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

        try
        {
            await File.WriteAllTextAsync(
                sourceFilePath,
                sourceText,
                Encoding.UTF8,
                cancellationToken);

            // Provider A uses the production encrypted storage service.
            // The wrapper pauses only after the real encrypted write completes.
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

            // Provider B has its own production coordinator instance.
            // The wrapper observes when production acquisition is actually
            // waiting; it does not reproduce the locking algorithm.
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

            ImportDocumentHandler importHandler =
                importProvider.GetRequiredService<
                    ImportDocumentHandler>();

            IDocumentRepository importRepository =
                importProvider.GetRequiredService<
                    IDocumentRepository>();

            RecoverDocumentArtifactsHandler recoveryHandler =
                recoveryProvider.GetRequiredService<
                    RecoverDocumentArtifactsHandler>();

            // Act 1: start import. The production handler acquires its lease
            // and writes the actual encrypted artifact before the decorator pauses.
            importTask =
                importHandler.HandleAsync(
                    new ImportDocumentCommand(
                        sourceFilePath,
                        "Encrypted Concurrent Import Recovery Test"),
                    cancellationToken);

            StoredArtifact storedArtifact =
                await artifactStored.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            // The actual encrypted artifact is closed and present.
            Assert.True(
                File.Exists(
                    storedArtifact.StoredFilePath));

            Assert.EndsWith(
                ".dvault",
                storedArtifact.StoredFilePath,
                StringComparison.OrdinalIgnoreCase);

            // The import handler has not received StoreAsync's return value,
            // so metadata publication must not have happened yet.
            Assert.Null(
                await importRepository.GetByIdAsync(
                    storedArtifact.DocumentId,
                    cancellationToken));

            // Act 2: recovery independently scans the shared encrypted vault.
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

            // The production coordinator returned an incomplete acquisition
            // task because the import provider still owns this document lease.
            Assert.False(
                recoveryTask.IsCompleted);

            Assert.True(
                File.Exists(
                    storedArtifact.StoredFilePath));

            // Act 3: allow StoreAsync to return so the import handler can
            // publish metadata while it still owns the production lease.
            releaseImport.TrySetResult(true);

            ImportDocumentResult importResult =
                await importTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            // Assert: import has committed the metadata successfully.
            Assert.Equal(
                ImportDocumentResultStatus.Success,
                importResult.Status);

            Assert.Equal(
                storedArtifact.DocumentId,
                importResult.DocumentId);

            Document? importedDocument =
                await importRepository.GetByIdAsync(
                    storedArtifact.DocumentId,
                    cancellationToken);

            Assert.NotNull(
                importedDocument);

            Assert.Equal(
                storedArtifact.StoredFilePath,
                importedDocument.StoredFilePath);

            Assert.True(
                File.Exists(
                    importedDocument.StoredFilePath));

            // Recovery now owns the lease and must re-read current metadata.
            // It must invalidate its earlier orphan finding and preserve the file.
            RecoverDocumentArtifactsResult recoveryResult =
                await recoveryTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                RecoverDocumentArtifactsResultStatus.PreservedForRecovery,
                recoveryResult.Status);

            DocumentArtifactReconciliationResult recoveryFinding =
                Assert.Single(
                    recoveryResult.Findings);

            Assert.Equal(
                storedArtifact.DocumentId,
                recoveryFinding.DocumentId);

            Assert.Equal(
                DocumentArtifactReconciliationStatus.OrphanedArtifact,
                recoveryFinding.Status);

            Assert.Equal(
                DocumentArtifactReconciliationRecoveryAction.PreserveForRecovery,
                recoveryFinding.RecoveryAction);

            Assert.True(
                File.Exists(
                    storedArtifact.StoredFilePath));

            // Verify the metadata database itself is encrypted rather than
            // ordinary SQLite using the standard plaintext database header.
            byte[] databaseHeader =
                await ReadDatabaseHeaderAsync(
                    Path.Combine(
                        environment.RootDirectory,
                        "DeskVault.db"),
                    cancellationToken);

            Assert.NotEqual(
                "SQLite format 3",
                Encoding.ASCII.GetString(
                    databaseHeader));

            // Act 4: construct a fresh production provider to verify that
            // another independent service graph can reopen the encrypted vault
            // and read the committed document and artifact.
            ServiceProvider verificationProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                verificationProvider,
                cancellationToken);

            IDocumentRepository verificationRepository =
                verificationProvider.GetRequiredService<
                    IDocumentRepository>();

            Document? reopenedDocument =
                await verificationRepository.GetByIdAsync(
                    storedArtifact.DocumentId,
                    cancellationToken);

            // Assert: the reopened encrypted database retains the document.
            Assert.NotNull(
                reopenedDocument);

            Assert.Equal(
                importedDocument.Id,
                reopenedDocument.Id);

            Assert.Equal(
                importedDocument.Sha256Hash,
                reopenedDocument.Sha256Hash);

            Assert.True(
                File.Exists(
                    reopenedDocument.StoredFilePath));

            IStorageService verificationStorage =
                verificationProvider.GetRequiredService<
                    IStorageService>();

            Assert.True(
                verificationStorage.IsOwnedArtifactPath(
                    reopenedDocument.Id,
                    reopenedDocument.StoredFilePath));

            // The production reader must decrypt and verify the persisted
            // content identity using the document key from the vault.
            IDocumentReader documentReader =
                verificationProvider.GetRequiredService<
                    IDocumentReader>();

            await documentReader.ValidateContentHashAsync(
                reopenedDocument.Id,
                reopenedDocument.Sha256Hash,
                DocumentProcessingOptions
                    .DefaultMaxDecryptedDocumentBytes,
                cancellationToken);
        }
        finally
        {
            // Never leave the import parked at the deterministic barrier.
            releaseImport.TrySetResult(true);

            // Observe operations before the environment disposes providers
            // and removes the temporary encrypted vault.
            if (importTask is not null)
            {
                try
                {
                    await AwaitCleanupAsync(importTask);
                }
                catch (Exception)
                {
                    // Preserve the primary test failure.
                }
            }

            if (recoveryTask is not null)
            {
                try
                {
                    await AwaitCleanupAsync(recoveryTask);
                }
                catch (Exception)
                {
                    // Preserve the primary test failure.
                }
            }
        }
    }

    /// <summary>
    /// Observes an asynchronous operation during cleanup, even when the
    /// test cancellation token has already been cancelled.
    /// </summary>
    private static async Task AwaitCleanupAsync(
        Task operation)
    {
        ArgumentNullException.ThrowIfNull(operation);
        await operation.WaitAsync(
            OperationTimeout,
            CancellationToken.None);
    }

    /// <summary>
    /// Reads the first fifteen database bytes to distinguish the encrypted
    /// production database from SQLite's standard plaintext file header.
    /// </summary>
    private static async Task<byte[]> ReadDatabaseHeaderAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        var header = new byte[15];

        await using var databaseStream =
            new FileStream(
                databasePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: header.Length,
                useAsync: true);

        await databaseStream.ReadExactlyAsync(
            header.AsMemory(),
            cancellationToken);

        return header;
    }

    /// <summary>
    /// Identifies the document and artifact path produced by real storage.
    /// </summary>
    private sealed record StoredArtifact(
        Guid DocumentId,
        string StoredFilePath);

    /// <summary>
    /// Pauses after the production storage service has successfully
    /// written and closed the encrypted artifact.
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
                    expectedSha256Hash);

            // Signal only after the real encrypted storage write has completed.
            _artifactStored.TrySetResult(
                new StoredArtifact(
                    documentId,
                    storedFilePath));

            await _releaseImport.Task.WaitAsync(
                cancellationToken);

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
    /// Observes a production coordinator acquisition that is waiting
    /// for an existing owner, without changing its coordination behavior.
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

            // The production async coordinator returns an incomplete task
            // when the exclusive OS file handle is currently unavailable.
            if (!acquisition.IsCompleted)
            {
                _waitingForLease.TrySetResult(
                    documentId);
            }

            return await acquisition.ConfigureAwait(false);
        }
    }
}
