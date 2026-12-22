using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Documents.Commands.RecoverDocumentArtifacts;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using System.Text;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies that production vault-health reconciliation participates in
/// the same per-document coordination boundary as import, removal and
/// orphan-artifact recovery operations.
/// </summary>
public sealed class VaultHealthAssessmentConcurrencyIntegrationTests
{
    /// <summary>
    /// Bounds every deterministic operation barrier and cleanup wait.
    /// </summary>
    private static readonly TimeSpan OperationTimeout =
        TimeSpan.FromSeconds(20);

    /// <summary>
    /// Verifies that health assessment waits while an import has stored
    /// its encrypted artifact but has not yet published document metadata.
    /// </summary>
    [Fact]
    public async Task AssessVaultHealth_WhenImportHasStoredArtifactButHasNotPublishedMetadata_WaitsAndRevalidatesMetadata()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        string sourceFilePath =
            Path.Combine(
                environment.RootDirectory,
                "health-import-concurrency.txt");

        await File.WriteAllTextAsync(
            sourceFilePath,
            "Vault health must not report a transient orphan during document import.",
            Encoding.UTF8,
            cancellationToken);

        var artifactStored =
            new TaskCompletionSource<StoredArtifact>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseImport =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var healthWaitingForLease =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        Task<ImportDocumentResult>? importTask = null;
        Task<VaultHealthAssessment>? healthTask = null;

        try
        {
            // Provider A retains the production import handler and coordinator.
            // Only the storage boundary is decorated to pause after the real
            // encrypted artifact write has completed.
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

            // Provider B has an independent production service graph.
            // Its decorator signals only when the real coordinator acquisition
            // remains pending because another provider owns the document lease.
            ServiceProvider healthProvider =
                CreateHealthProvider(
                    environment,
                    healthWaitingForLease);

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                healthProvider,
                cancellationToken);

            await using IAsyncDisposable importAdmission =
                await importProvider
                    .GetRequiredService<IVaultActiveUseAdmissionService>()
                    .AcquireAsync(cancellationToken);

            await using IAsyncDisposable healthAdmission =
                await healthProvider
                    .GetRequiredService<IVaultActiveUseAdmissionService>()
                    .AcquireAsync(cancellationToken);

            ImportDocumentHandler importHandler =
                importProvider.GetRequiredService<ImportDocumentHandler>();

            IDocumentRepository importRepository =
                importProvider.GetRequiredService<IDocumentRepository>();

            AssessVaultHealthHandler healthHandler =
                healthProvider.GetRequiredService<AssessVaultHealthHandler>();

            // Act 1: the real import operation obtains its document lease,
            // stores the encrypted artifact and pauses before metadata publication.
            importTask =
                importHandler.HandleAsync(
                    new ImportDocumentCommand(
                        sourceFilePath,
                        "Health Import Concurrency Test"),
                    cancellationToken);

            StoredArtifact storedArtifact =
                await artifactStored.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.True(
                File.Exists(storedArtifact.StoredFilePath));

            Assert.EndsWith(
                ".dvault",
                storedArtifact.StoredFilePath,
                StringComparison.OrdinalIgnoreCase);

            // StoreAsync has not returned to ImportDocumentHandler, so the
            // persisted document record must not exist yet.
            Assert.Null(
                await importRepository.GetByIdAsync(
                    storedArtifact.DocumentId,
                    cancellationToken));

            // Act 2: health sees the enumerated artifact and must wait for the
            // import provider's real per-document lease before revalidation.
            healthTask =
                healthHandler.HandleAsync(
                    new AssessVaultHealthQuery(),
                    cancellationToken);

            Guid waitingDocumentId =
                await healthWaitingForLease.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                storedArtifact.DocumentId,
                waitingDocumentId);

            Assert.False(
                healthTask.IsCompleted);

            Assert.True(
                File.Exists(storedArtifact.StoredFilePath));

            // Act 3: allow the actual import operation to publish metadata
            // and release its lease.
            releaseImport.TrySetResult(true);

            ImportDocumentResult importResult =
                await importTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            // Assert: the import has committed the metadata and preserved
            // the encrypted artifact.
            Assert.Equal(
                ImportDocumentResultStatus.Success,
                importResult.Status);

            Assert.Equal(
                storedArtifact.DocumentId,
                importResult.DocumentId);

            var importedDocument =
                await importRepository.GetByIdAsync(
                    storedArtifact.DocumentId,
                    cancellationToken);

            Assert.NotNull(importedDocument);

            Assert.Equal(
                storedArtifact.StoredFilePath,
                importedDocument.StoredFilePath);

            Assert.True(
                File.Exists(importedDocument.StoredFilePath));

            // Health acquires the released lease, re-reads current metadata
            // and must discard the stale orphan candidate.
            VaultHealthAssessment assessment =
                await healthTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            AssertHealthyCompleteAssessment(
                assessment);

        }
        finally
        {
            // Release every deterministic barrier before observing operations.
            releaseImport.TrySetResult(true);

            await ObserveCleanupAsync(importTask);
            await ObserveCleanupAsync(healthTask);
        }
    }

    /// <summary>
    /// Verifies that health assessment waits for a real removal operation
    /// paused after entering artifact deletion but before metadata deletion.
    /// </summary>
    [Fact]
    public async Task AssessVaultHealth_WhenRemovalHasStartedArtifactDeletion_WaitsAndRevalidatesMetadata()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        string sourceFilePath =
            Path.Combine(
                environment.RootDirectory,
                "health-removal-concurrency.txt");

        await File.WriteAllTextAsync(
            sourceFilePath,
            "Vault health must not report a missing artifact during document removal.",
            Encoding.UTF8,
            cancellationToken);

        var deleteStarted =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseDelete =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var healthWaitingForLease =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        Task<RemoveDocumentResult>? removeTask = null;
        Task<VaultHealthAssessment>? healthTask = null;

        try
        {
            // A separate provider seeds a real encrypted document.
            ServiceProvider seedProvider =
                environment.CreateServiceProvider();

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                seedProvider,
                cancellationToken);

            // The removal provider uses the production removal handler,
            // storage and coordinator. Its storage decorator pauses immediately
            // before forwarding the actual artifact deletion.
            ServiceProvider removalProvider =
                environment.CreateServiceProvider(
                    services =>
                    {
                        services.RemoveAll<IStorageService>();

                        services.AddSingleton<IStorageService>(
                            serviceProvider =>
                                new BlockingBeforeDeleteStorageService(
                                    ActivatorUtilities.CreateInstance<
                                        FileSystemStorageService>(
                                            serviceProvider),
                                    deleteStarted,
                                    releaseDelete));
                    });

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                removalProvider,
                cancellationToken);

            ServiceProvider healthProvider =
                CreateHealthProvider(
                    environment,
                    healthWaitingForLease);

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                healthProvider,
                cancellationToken);

            await using IAsyncDisposable seedAdmission =
                await seedProvider
                    .GetRequiredService<IVaultActiveUseAdmissionService>()
                    .AcquireAsync(cancellationToken);

            await using IAsyncDisposable removalAdmission =
                await removalProvider
                    .GetRequiredService<IVaultActiveUseAdmissionService>()
                    .AcquireAsync(cancellationToken);

            await using IAsyncDisposable healthAdmission =
                await healthProvider
                    .GetRequiredService<IVaultActiveUseAdmissionService>()
                    .AcquireAsync(cancellationToken);

            ImportDocumentHandler importHandler =
                seedProvider.GetRequiredService<ImportDocumentHandler>();

            var importResult =
                await importHandler.HandleAsync(
                    new ImportDocumentCommand(
                        sourceFilePath,
                        "Health Removal Concurrency Test"),
                    cancellationToken);

            Assert.Equal(
                ImportDocumentResultStatus.Success,
                importResult.Status);

            Assert.NotNull(importResult.DocumentId);

            Guid documentId =
                importResult.DocumentId.Value;

            IDocumentRepository removalRepository =
                removalProvider.GetRequiredService<IDocumentRepository>();

            var documentBeforeRemoval =
                await removalRepository.GetByIdAsync(
                    documentId,
                    cancellationToken);

            Assert.NotNull(documentBeforeRemoval);

            string artifactPath =
                documentBeforeRemoval.StoredFilePath;

            Assert.True(
                File.Exists(artifactPath));

            RemoveDocumentHandler removeHandler =
                removalProvider.GetRequiredService<RemoveDocumentHandler>();

            AssessVaultHealthHandler healthHandler =
                healthProvider.GetRequiredService<AssessVaultHealthHandler>();

            // Act 1: removal owns the real document lease, reads metadata and
            // enters DeleteAsync. The decorator pauses before the real delete.
            removeTask =
                removeHandler.HandleAsync(
                    new RemoveDocumentCommand(documentId),
                    cancellationToken);

            Guid deletingDocumentId =
                await deleteStarted.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                documentId,
                deletingDocumentId);

            Assert.True(
                File.Exists(artifactPath));

            Assert.NotNull(
                await removalRepository.GetByIdAsync(
                    documentId,
                    cancellationToken));

            // Act 2: health discovers the persisted metadata, then waits
            // for the removal operation's document lease.
            healthTask =
                healthHandler.HandleAsync(
                    new AssessVaultHealthQuery(),
                    cancellationToken);

            Guid waitingDocumentId =
                await healthWaitingForLease.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                documentId,
                waitingDocumentId);

            Assert.False(
                healthTask.IsCompleted);

            // Act 3: allow production removal to delete the encrypted artifact,
            // clean workspace memberships and remove persisted document metadata.
            releaseDelete.TrySetResult(true);

            RemoveDocumentResult removeResult =
                await removeTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                RemoveDocumentResultStatus.Success,
                removeResult.Status);

            Assert.False(
                File.Exists(artifactPath));

            Assert.Null(
                await removalRepository.GetByIdAsync(
                    documentId,
                    cancellationToken));

            // Health now acquires the released lease and must discard the
            // stale metadata candidate rather than reporting a missing artifact.
            VaultHealthAssessment assessment =
                await healthTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            AssertHealthyCompleteAssessment(
                assessment);

        }
        finally
        {
            releaseDelete.TrySetResult(true);

            await ObserveCleanupAsync(removeTask);
            await ObserveCleanupAsync(healthTask);
        }
    }

    /// <summary>
    /// Verifies that health assessment waits for real orphan recovery
    /// while the recovery operation owns its document lease and has
    /// identified an artifact for deletion.
    /// </summary>
    [Fact]
    public async Task AssessVaultHealth_WhenOrphanRecoveryHoldsLeaseBeforeDeletion_WaitsAndDiscardsStaleArtifactCandidate()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var environment =
            new EncryptedActiveVaultTestEnvironment();

        string sourceFilePath =
            Path.Combine(
                environment.RootDirectory,
                "health-recovery-concurrency.txt");

        await File.WriteAllTextAsync(
            sourceFilePath,
            "Vault health must not report an orphan after coordinated recovery deletes it.",
            Encoding.UTF8,
            cancellationToken);

        Guid orphanDocumentId =
            Guid.NewGuid();

        var deleteStarted =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseDelete =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var healthWaitingForLease =
            new TaskCompletionSource<Guid>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        Task<RecoverDocumentArtifactsResult>? recoveryTask = null;
        Task<VaultHealthAssessment>? healthTask = null;

        try
        {
            // The recovery provider retains the real recovery handler,
            // reconciliation handler, encrypted storage and coordinator.
            // Only the storage deletion boundary is paused.
            ServiceProvider recoveryProvider =
                environment.CreateServiceProvider(
                    services =>
                    {
                        services.RemoveAll<IStorageService>();

                        services.AddSingleton<IStorageService>(
                            serviceProvider =>
                                new BlockingBeforeDeleteStorageService(
                                    ActivatorUtilities.CreateInstance<
                                        FileSystemStorageService>(
                                            serviceProvider),
                                    deleteStarted,
                                    releaseDelete));
                    });

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                recoveryProvider,
                cancellationToken);

            ServiceProvider healthProvider =
                CreateHealthProvider(
                    environment,
                    healthWaitingForLease);

            await EncryptedActiveVaultTestEnvironment.InitializeAsync(
                healthProvider,
                cancellationToken);

            await using IAsyncDisposable recoveryAdmission =
                await recoveryProvider
                    .GetRequiredService<IVaultActiveUseAdmissionService>()
                    .AcquireAsync(cancellationToken);

            await using IAsyncDisposable healthAdmission =
                await healthProvider
                    .GetRequiredService<IVaultActiveUseAdmissionService>()
                    .AcquireAsync(cancellationToken);

            IStorageService recoveryStorage =
                recoveryProvider.GetRequiredService<IStorageService>();

            // Create a real encrypted artifact without publishing document
            // metadata, establishing an actual orphan candidate for recovery.
            string orphanArtifactPath =
                await recoveryStorage.StoreAsync(
                    sourceFilePath,
                    orphanDocumentId,
                    cancellationToken);

            Assert.True(
                File.Exists(orphanArtifactPath));

            IDocumentRepository recoveryRepository =
                recoveryProvider.GetRequiredService<IDocumentRepository>();

            Assert.Null(
                await recoveryRepository.GetByIdAsync(
                    orphanDocumentId,
                    cancellationToken));

            RecoverDocumentArtifactsHandler recoveryHandler =
                recoveryProvider.GetRequiredService<
                    RecoverDocumentArtifactsHandler>();

            AssessVaultHealthHandler healthHandler =
                healthProvider.GetRequiredService<AssessVaultHealthHandler>();

            // Act 1: production recovery discovers the orphan, acquires the
            // real document lease, revalidates ownership and enters DeleteAsync.
            // The decorator pauses before forwarding the physical deletion.
            recoveryTask =
                recoveryHandler.HandleAsync(
                    new RecoverDocumentArtifactsCommand(),
                    cancellationToken);

            Guid recoveringDocumentId =
                await deleteStarted.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                orphanDocumentId,
                recoveringDocumentId);

            Assert.True(
                File.Exists(orphanArtifactPath));

            // Act 2: health discovers the same still-existing orphan and
            // must wait for recovery's existing per-document lease.
            healthTask =
                healthHandler.HandleAsync(
                    new AssessVaultHealthQuery(),
                    cancellationToken);

            Guid waitingDocumentId =
                await healthWaitingForLease.Task.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                orphanDocumentId,
                waitingDocumentId);

            Assert.False(
                healthTask.IsCompleted);

            // Act 3: allow production recovery to delete the artifact and
            // release the lease. Health must revalidate that the candidate
            // no longer exists before deciding whether to report it.
            releaseDelete.TrySetResult(true);

            RecoverDocumentArtifactsResult recoveryResult =
                await recoveryTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            Assert.Equal(
                RecoverDocumentArtifactsResultStatus.Recovered,
                recoveryResult.Status);

            var recoveredFinding =
                Assert.Single(recoveryResult.Findings);

            Assert.Equal(
                orphanDocumentId,
                recoveredFinding.DocumentId);

            Assert.False(
                File.Exists(orphanArtifactPath));

            VaultHealthAssessment assessment =
                await healthTask.WaitAsync(
                    OperationTimeout,
                    cancellationToken);

            AssertHealthyCompleteAssessment(
                assessment);

        }
        finally
        {
            releaseDelete.TrySetResult(true);

            await ObserveCleanupAsync(recoveryTask);
            await ObserveCleanupAsync(healthTask);
        }
    }

    /// <summary>
    /// Creates a production-composed health provider whose coordinator
    /// decorator observes genuine pending acquisitions without implementing
    /// or replacing the document-artifact locking behaviour.
    /// </summary>
    /// <param name="environment">The isolated encrypted-vault environment.</param>
    /// <param name="waitingForLease">Signals the document ID whose lease is pending.</param>
    /// <returns>An independently authenticated production-composed provider.</returns>
    private static ServiceProvider CreateHealthProvider(
        EncryptedActiveVaultTestEnvironment environment,
        TaskCompletionSource<Guid> waitingForLease)
    {
        ArgumentNullException.ThrowIfNull(environment);
        ArgumentNullException.ThrowIfNull(waitingForLease);

        return environment.CreateServiceProvider(
            services =>
            {
                services.RemoveAll<IDocumentArtifactCoordinator>();

                services.AddSingleton<IDocumentArtifactCoordinator>(
                    serviceProvider =>
                        new SignalingDocumentArtifactCoordinator(
                            ActivatorUtilities.CreateInstance<
                                DocumentArtifactCoordinator>(
                                    serviceProvider),
                            waitingForLease));
            });
    }

    /// <summary>
    /// Verifies the healthy, complete outcome expected after every
    /// concurrent document lifecycle operation has reached its terminal state.
    /// </summary>
    /// <param name="assessment">The production health assessment.</param>
    private static void AssertHealthyCompleteAssessment(
        VaultHealthAssessment assessment)
    {
        string sourceDiagnostics = string.Join(
            Environment.NewLine,
            assessment.SourceResults.Select(
                static sourceResult =>
                    string.Concat(
                        sourceResult.SourceId,
                        ": ",
                        sourceResult.Completion,
                        "; findingCodes=[",
                        string.Join(
                            ", ",
                            sourceResult.Findings.Select(
                                static finding => finding.DiagnosticCode)),
                        "]")));

        string findingDiagnostics = string.Join(
            ", ",
            assessment.Findings.Select(
                static finding =>
                    string.Concat(
                        finding.SourceId,
                        "/",
                        finding.DiagnosticCode,
                        "/",
                        finding.EvidenceConfidence,
                        "/",
                        finding.Severity)));

        string assessmentDiagnostics = string.Concat(
            "Actual state: ",
            assessment.State,
            "; completeness: ",
            assessment.Completeness,
            Environment.NewLine,
            "Incomplete source IDs: ",
            string.Join(", ", assessment.IncompleteSourceIds),
            Environment.NewLine,
            "Findings: ",
            findingDiagnostics,
            Environment.NewLine,
            "Source results:",
            Environment.NewLine,
            sourceDiagnostics);

        Assert.True(
            assessment.State == VaultHealthState.Healthy,
            assessmentDiagnostics);

        Assert.Equal(
            VaultHealthAssessmentCompleteness.Complete,
            assessment.Completeness);

        Assert.Empty(
            assessment.Findings);

        Assert.Empty(
            assessment.IncompleteSourceIds);

        Assert.All(
            assessment.SourceResults,
            static sourceResult =>
                Assert.Equal(
                    VaultHealthSourceCompletion.Completed,
                    sourceResult.Completion));
    }

    /// <summary>
    /// Observes an asynchronous operation during cleanup without reusing
    /// a test cancellation token that may already have been cancelled.
    /// </summary>
    /// <param name="operation">The operation to observe, when it was started.</param>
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
            // Cleanup must retain the primary assertion or operation failure.
        }
    }

    /// <summary>
    /// Identifies the document and artifact path produced by real encrypted storage.
    /// </summary>
    private sealed record StoredArtifact(
        Guid DocumentId,
        string StoredFilePath);

    /// <summary>
    /// Pauses after the production encrypted storage service has completed
    /// the artifact write but before the import handler can publish metadata.
    /// </summary>
    private sealed class BlockingAfterStoreStorageService : IStorageService
    {
        private readonly IStorageService _inner;
        private readonly TaskCompletionSource<StoredArtifact> _artifactStored;
        private readonly TaskCompletionSource<bool> _releaseImport;

        /// <summary>
        /// Initializes the storage observer around the production implementation.
        /// </summary>
        /// <param name="inner">The real encrypted storage service.</param>
        /// <param name="artifactStored">Signals the completed encrypted write.</param>
        /// <param name="releaseImport">Releases the import operation after the barrier.</param>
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

        /// <inheritdoc />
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

            _artifactStored.TrySetResult(
                new StoredArtifact(
                    documentId,
                    storedFilePath));

            await _releaseImport.Task.WaitAsync(
                cancellationToken);

            return storedFilePath;
        }

        /// <inheritdoc />
        public Task DeleteAsync(
            Guid documentId,
            CancellationToken cancellationToken = default)
        {
            return _inner.DeleteAsync(
                documentId,
                cancellationToken);
        }

        /// <inheritdoc />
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
    /// Pauses immediately before forwarding artifact deletion to the
    /// production storage service while the caller retains its document lease.
    /// </summary>
    private sealed class BlockingBeforeDeleteStorageService : IStorageService
    {
        private readonly IStorageService _inner;
        private readonly TaskCompletionSource<Guid> _deleteStarted;
        private readonly TaskCompletionSource<bool> _releaseDelete;

        /// <summary>
        /// Initializes the deletion observer around the production implementation.
        /// </summary>
        /// <param name="inner">The real encrypted storage service.</param>
        /// <param name="deleteStarted">Signals entry into the delete boundary.</param>
        /// <param name="releaseDelete">Releases the call to the real delete operation.</param>
        public BlockingBeforeDeleteStorageService(
            IStorageService inner,
            TaskCompletionSource<Guid> deleteStarted,
            TaskCompletionSource<bool> releaseDelete)
        {
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentNullException.ThrowIfNull(deleteStarted);
            ArgumentNullException.ThrowIfNull(releaseDelete);

            _inner = inner;
            _deleteStarted = deleteStarted;
            _releaseDelete = releaseDelete;
        }

        /// <inheritdoc />
        public Task<string> StoreAsync(
            string sourceFilePath,
            Guid documentId,
            CancellationToken cancellationToken = default,
            string? expectedSha256Hash = null)
        {
            return _inner.StoreAsync(
                sourceFilePath,
                documentId,
                cancellationToken,
                expectedSha256Hash);
        }

        /// <inheritdoc />
        public async Task DeleteAsync(
            Guid documentId,
            CancellationToken cancellationToken = default)
        {
            _deleteStarted.TrySetResult(documentId);

            await _releaseDelete.Task.WaitAsync(
                cancellationToken);

            await _inner.DeleteAsync(
                documentId,
                cancellationToken);
        }

        /// <inheritdoc />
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
    /// Observes a production coordinator acquisition that is pending
    /// behind another operation's exclusive operating-system file handle.
    /// </summary>
    private sealed class SignalingDocumentArtifactCoordinator
        : IDocumentArtifactCoordinator
    {
        private readonly IDocumentArtifactCoordinator _inner;
        private readonly TaskCompletionSource<Guid> _waitingForLease;

        /// <summary>
        /// Initializes the observer around the production coordinator.
        /// </summary>
        /// <param name="inner">The real document-artifact coordinator.</param>
        /// <param name="waitingForLease">Signals a pending acquisition.</param>
        public SignalingDocumentArtifactCoordinator(
            IDocumentArtifactCoordinator inner,
            TaskCompletionSource<Guid> waitingForLease)
        {
            ArgumentNullException.ThrowIfNull(inner);
            ArgumentNullException.ThrowIfNull(waitingForLease);

            _inner = inner;
            _waitingForLease = waitingForLease;
        }

        /// <inheritdoc />
        public async Task<IAsyncDisposable> AcquireAsync(
            Guid documentId,
            CancellationToken cancellationToken = default)
        {
            Task<IAsyncDisposable> acquisition =
                _inner.AcquireAsync(
                    documentId,
                    cancellationToken);

            // The production async coordinator returns an incomplete task
            // while another provider owns the exclusive file handle.
            if (!acquisition.IsCompleted)
            {
                _waitingForLease.TrySetResult(
                    documentId);
            }

            return await acquisition.ConfigureAwait(false);
        }
    }
}
