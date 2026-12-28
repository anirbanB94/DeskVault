using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Infrastructure;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using DeskVault.Tests.ProcessHosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Creates and owns the immutable production-generated seed used by the
/// restore-process integration scenarios.
/// </summary>
/// <remarks>
/// The seed contains an initialized encrypted vault and a production-created
/// backup. Its production service provider is disposed before the seed is
/// exposed to individual tests. Individual tests must copy the seed into
/// independently owned workspaces before performing any mutation.
/// </remarks>
public sealed class RestoreProcessSeedFixture : IAsyncLifetime
{
    /// <summary>
    /// Defines the source filename assigned to the original document included
    /// in the seed backup.
    /// </summary>
    private const string OriginalDocumentFileName =
        "process-restore-original.txt";

    /// <summary>
    /// Defines the source content imported for the original document before
    /// the seed backup is created.
    /// </summary>
    private const string OriginalDocumentContent =
        "Original document content before process-interrupted restore.";

    /// <summary>
    /// Defines the source filename assigned to the document imported after
    /// backup creation.
    /// </summary>
    private const string LaterDocumentFileName =
        "process-restore-later.txt";

    /// <summary>
    /// Defines the source content imported for the document intentionally
    /// excluded from the backup.
    /// </summary>
    private const string LaterDocumentContent =
        "Document added after the requested backup was created.";

    /// <summary>
    /// Owns the immutable encrypted seed and its production-created backup.
    /// </summary>
    private TemporaryTestWorkspace? _workspace;

    /// <summary>
    /// Owns plaintext source files used only while importing seed documents.
    /// This workspace is disposed before the immutable seed is exposed.
    /// </summary>
    private TemporaryTestWorkspace? _sourceWorkspace;

    /// <summary>
    /// Owns the production services used to create and inspect the seed.
    /// </summary>
    private ServiceProvider? _services;

    /// <summary>
    /// Tracks whether the production service provider has been disposed successfully.
    /// </summary>
    private bool _servicesDisposed;

    /// <summary>
    /// Retains the provider-disposal outcome so failed disposal is never
    /// retried as though a later no-op proved that all handles were released.
    /// </summary>
    private ServiceProviderDisposalPrerequisite? _servicesDisposalPrerequisite;

    /// <summary>
    /// Gets the production-generated encrypted vault seed directory.
    /// </summary>
    public string SeedVaultDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the production-generated backup seed directory.
    /// </summary>
    public string SeedBackupDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the plaintext import-source workspace path retained for lifecycle
    /// verification after its contents have been removed.
    /// </summary>
    internal string? SourceWorkspaceRootDirectory { get; private set; }

    /// <summary>
    /// Gets the production-generated backup identity.
    /// </summary>
    public Guid BackupId { get; private set; }

    /// <summary>
    /// Gets the original document identity included in the requested backup.
    /// </summary>
    public Guid OriginalDocumentId { get; private set; }

    /// <summary>
    /// Gets the later document identity imported after backup creation.
    /// </summary>
    public Guid LaterDocumentId { get; private set; }

    /// <summary>
    /// Gets the backup directory name used when rebasing the backup into
    /// an independent test workspace.
    /// </summary>
    public string BackupDirectoryName { get; private set; } = string.Empty;

    /// <summary>
    /// Gets a defensive copy of the expected canonical document identities.
    /// </summary>
    public Guid[] ExpectedPreviousDocumentIds =>
        [.. _expectedPreviousDocumentIds];

    /// <summary>
    /// Stores the canonical document identities captured from the production
    /// seed database in deterministic order.
    /// </summary>
    private Guid[] _expectedPreviousDocumentIds = [];

    /// <summary>
    /// Gets the non-sensitive fingerprints of the closed seed vault.
    /// </summary>
    internal CanonicalVaultFingerprintSnapshot ExpectedPreviousArtifacts
    {
        get;
        private set;
    } = null!;

    /// <inheritdoc />
    public async ValueTask InitializeAsync()
    {
        _workspace =
            TemporaryTestWorkspace.Create(
                nameof(RestoreProcessSeedFixture));

        try
        {
            string workspaceRoot =
                _workspace.RootDirectory;

            SeedVaultDirectory =
                Path.Combine(
                    workspaceRoot,
                    "Vault");

            string backupDestinationDirectory =
                Path.Combine(
                    workspaceRoot,
                    "Backups");

            Directory.CreateDirectory(SeedVaultDirectory);
            Directory.CreateDirectory(backupDestinationDirectory);

            var dataPaths =
                new DeskVaultDataPaths(
                    SeedVaultDirectory);
            // Plaintext import inputs have a separate lifecycle from the
            // encrypted seed. Disposing this workspace removes those inputs
            // before the seed is retained for class-level reuse.
            TemporaryTestWorkspace sourceWorkspace =
                TemporaryTestWorkspace.Create(
                    $"{nameof(RestoreProcessSeedFixture)}-Sources");

            _sourceWorkspace = sourceWorkspace;

            SourceWorkspaceRootDirectory =
                sourceWorkspace.RootDirectory;

            string sourceDirectory =
                sourceWorkspace.RootDirectory;

            var services =
                new ServiceCollection();

            services.AddLogging();

            services.AddSingleton(dataPaths);

            services.AddSingleton(
                new DocumentProcessingOptions());

            services.AddApplication();

            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            ServiceProvider servicesProvider =
                services.BuildServiceProvider(
                    validateScopes: true);

            _services = servicesProvider;

            _servicesDisposalPrerequisite =
                new ServiceProviderDisposalPrerequisite(
                    servicesProvider.DisposeAsync);

            AuthenticateSession(
                servicesProvider.GetRequiredService<IApplicationSecuritySession>());

            // Initialize the seed through the production database initializer.
            await _services
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(CancellationToken.None);

            OriginalDocumentId =
                await ImportDocumentAsync(
                    sourceDirectory,
                    OriginalDocumentFileName,
                    OriginalDocumentContent);

            // Create the requested backup using the production backup service.
            CreateVaultBackupResult backupResult =
                await _services
                    .GetRequiredService<IVaultBackupService>()
                    .CreateAsync(
                        backupDestinationDirectory,
                        CancellationToken.None);

            Assert.Equal(
                CreateVaultBackupResultStatus.Completed,
                backupResult.Status);

            BackupId =
                backupResult.BackupId
                ?? throw new InvalidOperationException(
                    "The completed production backup did not return its identity.");

            SeedBackupDirectory =
                backupResult.BackupDirectoryPath
                ?? throw new InvalidOperationException(
                    "The completed production backup did not return its directory.");

            if (!Directory.Exists(SeedBackupDirectory))
            {
                throw new DirectoryNotFoundException(
                    "The production backup directory does not exist.");
            }

            BackupDirectoryName =
                Path.GetFileName(SeedBackupDirectory);

            ArgumentException.ThrowIfNullOrWhiteSpace(
                BackupDirectoryName);

            // The later document intentionally remains outside the backup.
            LaterDocumentId =
                await ImportDocumentAsync(
                    sourceDirectory,
                    LaterDocumentFileName,
                    LaterDocumentContent);

            _expectedPreviousDocumentIds =
                await ReadCanonicalDocumentIdsAsync();

            Assert.Equal(
                new[] { OriginalDocumentId, LaterDocumentId }.OrderBy(id => id),
                _expectedPreviousDocumentIds);

            // Close the seed provider before capturing the immutable snapshot.
            await DisposeServicesAsync();

            Assert.False(
                File.Exists(dataPaths.DatabasePath + "-wal"));

            Assert.False(
                File.Exists(dataPaths.DatabasePath + "-shm"));

            Assert.False(
                File.Exists(dataPaths.DatabasePath + "-journal"));

            // Source documents are no longer required after production import.
            // Do not retain their plaintext copies in the class-level seed.
            await sourceWorkspace.DisposeAsync();
            _sourceWorkspace = null;

            ExpectedPreviousArtifacts =
                await CaptureFingerprintSnapshotAsync(
                    dataPaths,
                    _expectedPreviousDocumentIds);
        }
        catch (Exception initializationException)
        {
            try
            {
                await DisposeAsync();
            }
            catch (Exception cleanupException)
            {
                throw new AggregateException(
                    "Restore-process seed initialization and cleanup both failed.",
                    initializationException,
                    cleanupException);
            }

            throw;
        }
    }

    /// <summary>
    /// Imports a document using the production Application command handler.
    /// </summary>
    /// <param name="sourceDirectory">The temporary source directory.</param>
    /// <param name="fileName">The document filename.</param>
    /// <param name="content">The test document content.</param>
    /// <returns>The document identity returned by the production handler.</returns>
    private async Task<Guid> ImportDocumentAsync(
        string sourceDirectory,
        string fileName,
        string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(content);

        ServiceProvider services =
            GetServices();

        string sourceFilePath =
            Path.Combine(
                sourceDirectory,
                $"{Guid.NewGuid():N}-{Path.GetFileName(fileName)}");

        await File.WriteAllTextAsync(
            sourceFilePath,
            content,
            CancellationToken.None);

        ImportDocumentResult result =
            await services
                .GetRequiredService<ImportDocumentHandler>()
                .HandleAsync(
                    new ImportDocumentCommand(
                        sourceFilePath,
                        Path.GetFileNameWithoutExtension(fileName)),
                    CancellationToken.None);

        Assert.Equal(
            ImportDocumentResultStatus.Success,
            result.Status);

        return result.DocumentId
            ?? throw new InvalidOperationException(
                "A successful production document import did not return an identity.");
    }

    /// <summary>
    /// Reads the canonical document inventory from the production database.
    /// </summary>
    /// <returns>The document identities in deterministic order.</returns>
    private async Task<Guid[]> ReadCanonicalDocumentIdsAsync()
    {
        IDbContextFactory<DeskVaultDbContext> contextFactory =
            GetServices().GetRequiredService<IDbContextFactory<DeskVaultDbContext>>();

        await using DeskVaultDbContext context =
            await contextFactory.CreateDbContextAsync(
                CancellationToken.None);

        return await context.Documents
            .AsNoTracking()
            .OrderBy(document => document.Id)
            .Select(document => document.Id)
            .ToArrayAsync(CancellationToken.None);
    }

    /// <summary>
    /// Captures the database, protected-key, and encrypted document hashes
    /// after the production provider has been disposed.
    /// </summary>
    /// <param name="dataPaths">The canonical paths of the seed vault.</param>
    /// <param name="documentIds">The expected canonical document identities.</param>
    /// <returns>A snapshot containing hashes, not protected contents.</returns>
    private static async Task<CanonicalVaultFingerprintSnapshot>
        CaptureFingerprintSnapshotAsync(
            DeskVaultDataPaths dataPaths,
            IReadOnlyCollection<Guid> documentIds)
    {
        string databaseSha256 =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                dataPaths.DatabasePath,
                CancellationToken.None);

        string documentKeySha256 =
            await ComputeFileSha256Async(
                Path.Combine(
                    dataPaths.SecurityDirectory,
                    "master.key"));

        string databaseKeySha256 =
            await ComputeFileSha256Async(
                Path.Combine(
                    dataPaths.SecurityDirectory,
                    "database.key"));

        var documentArtifactFingerprints =
            new Dictionary<Guid, string>();

        foreach (Guid documentId in documentIds)
        {
            string artifactPath =
                Path.Combine(
                    dataPaths.DocumentsDirectory,
                    $"{documentId:D}.dvault");

            documentArtifactFingerprints.Add(
                documentId,
                await ComputeFileSha256Async(artifactPath));
        }

        return new CanonicalVaultFingerprintSnapshot(
            databaseSha256,
            documentKeySha256,
            databaseKeySha256,
            documentArtifactFingerprints);
    }

    /// <summary>
    /// Computes a SHA-256 fingerprint for a file without retaining its contents.
    /// </summary>
    /// <param name="path">The file to fingerprint.</param>
    /// <returns>The lowercase hexadecimal SHA-256 digest.</returns>
    private static async Task<string> ComputeFileSha256Async(
        string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        await using FileStream stream =
            new(
                path,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

        byte[] hash =
            await SHA256.HashDataAsync(
                stream,
                CancellationToken.None);

        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// Authenticates the production Application security session for protected
    /// key access during seed creation.
    /// </summary>
    /// <param name="securitySession">The production security session.</param>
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

    /// <summary>
    /// Returns the production service provider while it remains owned by
    /// this fixture.
    /// </summary>
    /// <returns>The active production service provider.</returns>
    private ServiceProvider GetServices()
    {
        ObjectDisposedException.ThrowIf(
            _services is null || _servicesDisposed,
            this);

        return _services!;
    }

    /// <summary>
    /// Disposes the seed provider exactly once.
    /// </summary>
    /// <returns>A value task representing completion of provider disposal.</returns>
    private async ValueTask DisposeServicesAsync()
    {
        if (_services is null || _servicesDisposed)
        {
            return;
        }

        ServiceProviderDisposalPrerequisite disposalPrerequisite =
            _servicesDisposalPrerequisite
            ?? throw new InvalidOperationException(
                "The seed service provider has no registered disposal prerequisite.");

        await disposalPrerequisite.DisposeAsync();

        _servicesDisposed = true;
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        List<Exception> cleanupExceptions = [];

        // Workspace deletion is safe only after provider disposal is confirmed.
        bool serviceProviderDisposed =
            _services is null || _servicesDisposed;

        try
        {
            await DisposeServicesAsync();
            serviceProviderDisposed = true;
        }
        catch (Exception exception)
        {
            cleanupExceptions.Add(exception);
        }

        if (serviceProviderDisposed)
        {
            // The provider has released its database, key, and artifact handles.
            // Attempt plaintext-source cleanup independently.
            if (_sourceWorkspace is not null)
            {
                try
                {
                    await _sourceWorkspace.DisposeAsync();
                    _sourceWorkspace = null;
                }
                catch (Exception exception)
                {
                    cleanupExceptions.Add(exception);
                }
            }

            // Attempt encrypted-seed cleanup even if source cleanup failed.
            if (_workspace is not null)
            {
                try
                {
                    await _workspace.DisposeAsync();
                    _workspace = null;
                }
                catch (Exception exception)
                {
                    cleanupExceptions.Add(exception);
                }
            }
        }
        else
        {
            // Retain both workspaces when provider disposal failed.
            // Deleting them could invalidate files still owned by active handles.
        }

        if (cleanupExceptions.Count == 1)
        {
            ExceptionDispatchInfo.Capture(cleanupExceptions[0]).Throw();
        }

        if (cleanupExceptions.Count > 1)
        {
            throw new AggregateException(
                "One or more restore-process seed resources could not be disposed.",
                cleanupExceptions);
        }
    }
}

/// <summary>
/// Stores non-sensitive SHA-256 identities for the previous canonical vault.
/// </summary>
/// <param name="DatabaseSha256">The canonical database digest.</param>
/// <param name="DocumentEncryptionKeySha256">The protected document-key file digest.</param>
/// <param name="DatabaseEncryptionKeySha256">The protected database-key file digest.</param>
/// <param name="DocumentArtifactSha256ById">Encrypted document artifact digests keyed by identity.</param>
internal sealed record CanonicalVaultFingerprintSnapshot(
    string DatabaseSha256,
    string DocumentEncryptionKeySha256,
    string DatabaseEncryptionKeySha256,
    IReadOnlyDictionary<Guid, string> DocumentArtifactSha256ById);

/// <summary>
/// Owns a single service-provider disposal attempt and preserves its terminal outcome.
/// </summary>
/// <remarks>
/// Microsoft.Extensions.DependencyInjection service-provider disposal can complete
/// with an exception after the provider has entered its disposed state. Re-invoking
/// disposal is therefore not proof that every owned resource was released.
/// This guard shares the original completion task across all callers so a failed
/// disposal cannot be mistaken for success on a later no-op invocation.
/// </remarks>
internal sealed class ServiceProviderDisposalPrerequisite
{
    /// <summary>
    /// Synchronizes access to the shared disposal completion task.
    /// </summary>
    private readonly object _sync = new();

    /// <summary>
    /// Owns the underlying service-provider disposal operation.
    /// </summary>
    private readonly Func<ValueTask> _disposeAsync;

    /// <summary>
    /// Retains the one and only disposal attempt, including a faulted outcome.
    /// </summary>
    private Task? _disposalTask;

    /// <summary>
    /// Initializes the at-most-once service-provider disposal owner.
    /// </summary>
    /// <param name="disposeAsync">The underlying service-provider disposal operation.</param>
    public ServiceProviderDisposalPrerequisite(
        Func<ValueTask> disposeAsync)
    {
        ArgumentNullException.ThrowIfNull(disposeAsync);

        _disposeAsync = disposeAsync;
    }

    /// <summary>
    /// Starts provider disposal once and shares the same completion with every caller.
    /// A failed attempt remains failed and is never repeated.
    /// </summary>
    /// <returns>The shared provider-disposal completion task.</returns>
    public Task DisposeAsync()
    {
        lock (_sync)
        {
            _disposalTask ??= DisposeProviderAsync();

            return _disposalTask;
        }
    }

    /// <summary>
    /// Executes the provider-disposal delegate and captures its terminal result.
    /// </summary>
    /// <returns>A task representing the single underlying disposal attempt.</returns>
    private async Task DisposeProviderAsync()
    {
        await _disposeAsync().ConfigureAwait(false);
    }
}
