using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Services;
using DeskVault.Tests.ProcessHosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Collections.ObjectModel;
using System.Runtime.ExceptionServices;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Creates and owns the immutable production-generated seed shared by
/// Infrastructure restore candidate and restore service test scenarios.
/// </summary>
/// <remarks>
/// Seed creation is lazy so tests that do not require a production-generated
/// vault or backup do not pay the fixture setup cost. The seed contains an
/// initialized encrypted vault and a production-created backup. A later
/// document is imported after backup creation so the canonical vault and
/// backup represent distinct points in time.
///
/// The production service provider and plaintext source workspace are
/// disposed before the seed is exposed. Individual tests must copy both
/// seed directories into independently owned workspaces before mutation.
/// </remarks>
public sealed class InfrastructureVaultSeedFixture : IAsyncLifetime
{
    /// <summary>
    /// Defines the filename used for the original document included in the backup.
    /// </summary>
    private const string OriginalDocumentFileName =
        "restore-candidate-stager-original.txt";

    /// <summary>
    /// Defines the content imported for the original document included in the backup.
    /// This is also the plaintext marker checked by candidate-staging tests.
    /// </summary>
    private const string OriginalDocumentContent =
        "DeskVault restore candidate staging verification payload. " +
        "This plaintext must remain absent from the staged candidate files.";

    /// <summary>
    /// Defines the filename used for the document imported after backup creation.
    /// </summary>
    private const string LaterDocumentFileName =
        "restore-candidate-stager-later.txt";

    /// <summary>
    /// Defines the content imported for the later document excluded from the backup.
    /// </summary>
    private const string LaterDocumentContent =
        "DeskVault canonical vault document imported after the requested backup was created.";

    /// <summary>
    /// Defines the SQLite sidecar suffixes that must be absent before the
    /// immutable canonical database is made available for copying.
    /// </summary>
    private static readonly string[] SqliteSidecarSuffixes =
    [
        "-wal",
        "-shm",
        "-journal"
    ];

    /// <summary>
    /// Synchronizes lazy initialization and fixture disposal state.
    /// </summary>
    private readonly Lock _lifecycleSync = new();

    /// <summary>
    /// Synchronizes the one and only provider-disposal attempt.
    /// </summary>
    private readonly Lock _serviceProviderDisposalSync = new();

    /// <summary>
    /// Owns the immutable encrypted vault and production-created backup.
    /// </summary>
    private TemporaryTestWorkspace? _workspace;

    /// <summary>
    /// Owns plaintext source files used only during production document imports.
    /// </summary>
    private TemporaryTestWorkspace? _sourceWorkspace;

    /// <summary>
    /// Owns the production services used to create the seed.
    /// </summary>
    private ServiceProvider? _services;

    /// <summary>
    /// Retains the single provider-disposal task, including a failed outcome.
    /// </summary>
    private Task? _serviceProviderDisposalTask;

    /// <summary>
    /// Tracks whether provider disposal completed successfully.
    /// </summary>
    private bool _servicesDisposed;

    /// <summary>
    /// Retains the shared lazy initialization task.
    /// </summary>
    private Task? _initializationTask;

    /// <summary>
    /// Prevents seed initialization from beginning after fixture disposal starts.
    /// </summary>
    private bool _disposeRequested;

    /// <summary>
    /// Stores the SHA-256 fingerprints of all files in the closed immutable seed.
    /// </summary>
    private Dictionary<string, string>? _expectedSeedFileFingerprints;

    /// <summary>
    /// Stores the normalized relative paths of every directory in the
    /// closed immutable seed, including directories that contain no files.
    /// </summary>
    private string[]? _expectedSeedDirectoryPaths;

    /// <summary>
    /// Gets the root directory owned by the immutable seed workspace.
    /// </summary>
    public string SeedWorkspaceRootDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the production-generated encrypted canonical vault seed directory.
    /// </summary>
    public string SeedVaultDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the production-generated backup seed directory.
    /// </summary>
    public string SeedBackupDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the canonical encrypted database path inside the seed vault.
    /// </summary>
    public string SeedDatabasePath { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the temporary source workspace path retained for lifecycle verification.
    /// </summary>
    public string SourceWorkspaceRootDirectory { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the backup directory name used when rebasing the backup into
    /// an independently owned test workspace.
    /// </summary>
    public string BackupDirectoryName { get; private set; } = string.Empty;

    /// <summary>
    /// Gets the production-generated backup identity.
    /// </summary>
    public Guid BackupId { get; private set; }

    /// <summary>
    /// Gets the document identity included in the production-created backup.
    /// </summary>
    public Guid OriginalDocumentId { get; private set; }

    /// <summary>
    /// Gets the document identity imported after backup creation.
    /// </summary>
    public Guid LaterDocumentId { get; private set; }

    /// <summary>
    /// Gets whether the production seed provider completed disposal.
    /// </summary>
    public bool IsSeedProviderDisposed =>
        _services is null || _servicesDisposed;

    /// <summary>
    /// Gets a defensive read-only copy of the expected seed file fingerprints.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The seed has not completed initialization.
    /// </exception>
    public IReadOnlyDictionary<string, string> ExpectedSeedFileFingerprints
    {
        get
        {
            Dictionary<string, string> fingerprints =
                _expectedSeedFileFingerprints
                ?? throw new InvalidOperationException(
                    "The immutable seed fingerprint is not available before seed initialization completes.");

            return new ReadOnlyDictionary<string, string>(
                new Dictionary<string, string>(
                    fingerprints,
                    StringComparer.Ordinal));
        }
    }

    /// <summary>
    /// Gets a defensive read-only copy of every expected directory path
    /// beneath the immutable seed workspace, including empty directories.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// The seed has not completed initialization.
    /// </exception>
    public IReadOnlyList<string> ExpectedSeedDirectoryPaths
    {
        get
        {
            string[] directoryPaths =
                _expectedSeedDirectoryPaths
                ?? throw new InvalidOperationException(
                    "The immutable seed directory inventory is not available before seed initialization completes.");

            return Array.AsReadOnly(
                (string[])directoryPaths.Clone());
        }
    }

    /// <summary>
    /// Completes xUnit fixture initialization without generating the seed.
    /// The seed is generated only when a test explicitly requests it.
    /// </summary>
    /// <returns>A completed value task.</returns>
    public ValueTask InitializeAsync()
    {
        return ValueTask.CompletedTask;
    }

    /// <summary>
    /// Ensures that the production-generated seed is created exactly once
    /// during this class-fixture lifecycle.
    /// </summary>
    /// <returns>A task that completes after the immutable seed is ready.</returns>
    /// <exception cref="ObjectDisposedException">
    /// The fixture has already begun disposal.
    /// </exception>
    public async Task EnsureInitializedAsync()
    {
        Task initializationTask;

        lock (_lifecycleSync)
        {
            ObjectDisposedException.ThrowIf(
                _disposeRequested,
                this);

            _initializationTask ??=
                InitializeSeedCoreAsync();

            initializationTask =
                _initializationTask;
        }

        await initializationTask.ConfigureAwait(false);
    }

    /// <summary>
    /// Captures the current non-sensitive SHA-256 fingerprints for every
    /// file in the immutable vault and backup seed directories.
    /// </summary>
    /// <returns>A read-only map of seed-relative file paths to SHA-256 digests.</returns>
    public async Task<IReadOnlyDictionary<string, string>>
        CaptureSeedFileFingerprintsAsync()
    {
        await EnsureInitializedAsync().ConfigureAwait(false);

        Dictionary<string, string> fingerprints =
            await CaptureFileFingerprintsAsync(
                SeedWorkspaceRootDirectory).ConfigureAwait(false);

        return new ReadOnlyDictionary<string, string>(fingerprints);
    }

    /// <summary>
    /// Captures the current relative paths of every directory beneath the
    /// immutable seed workspace, including directories that contain no files.
    /// </summary>
    /// <returns>A read-only, ordinally sorted directory-path inventory.</returns>
    public async Task<IReadOnlyList<string>>
        CaptureSeedDirectoryInventoryAsync()
    {
        await EnsureInitializedAsync().ConfigureAwait(false);

        string[] directoryPaths =
            CaptureDirectoryInventory(
                SeedWorkspaceRootDirectory);

        return Array.AsReadOnly(directoryPaths);
    }

    /// <inheritdoc />
    public async ValueTask DisposeAsync()
    {
        Task? initializationTask;

        lock (_lifecycleSync)
        {
            _disposeRequested = true;
            initializationTask = _initializationTask;
        }

        // Initialization errors are reported to the test that requested the
        // seed. Teardown still proceeds so partially created resources are released.
        if (initializationTask is not null)
        {
            try
            {
                await initializationTask.ConfigureAwait(false);
            }
            catch
            {
                // Continue with provider and workspace cleanup after failed initialization.
            }
        }

        List<Exception> cleanupExceptions = [];

        bool serviceProviderDisposed =
            _services is null || _servicesDisposed;

        try
        {
            await DisposeServicesAsync().ConfigureAwait(false);
            serviceProviderDisposed = true;
        }
        catch (Exception exception)
        {
            cleanupExceptions.Add(exception);
        }

        if (serviceProviderDisposed)
        {
            // Plaintext import inputs are independent from the encrypted seed
            // and are removed before the seed workspace is deleted.
            if (_sourceWorkspace is not null)
            {
                try
                {
                    await _sourceWorkspace.DisposeAsync().ConfigureAwait(false);
                    _sourceWorkspace = null;
                }
                catch (Exception exception)
                {
                    cleanupExceptions.Add(exception);
                }
            }

            // Attempt seed cleanup even if source cleanup failed.
            if (_workspace is not null)
            {
                try
                {
                    await _workspace.DisposeAsync().ConfigureAwait(false);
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
            // Retain both workspaces when provider disposal failed. Deleting
            // them could invalidate database or artifact files still in use.
        }

        if (cleanupExceptions.Count == 1)
        {
            ExceptionDispatchInfo.Capture(cleanupExceptions[0]).Throw();
        }

        if (cleanupExceptions.Count > 1)
        {
            throw new AggregateException(
                "One or more Infrastructure vault seed resources could not be disposed.",
                cleanupExceptions);
        }
    }

    /// <summary>
    /// Creates the encrypted vault and backup using the real production
    /// Application and Infrastructure service composition.
    /// </summary>
    /// <returns>A task representing production seed creation and closure.</returns>
    private async Task InitializeSeedCoreAsync()
    {
        _workspace =
            TemporaryTestWorkspace.Create(
                nameof(InfrastructureVaultSeedFixture));

        SeedWorkspaceRootDirectory =
            _workspace.RootDirectory;

        SeedVaultDirectory =
            Path.Combine(
                SeedWorkspaceRootDirectory,
                "Vault");

        string backupDestinationDirectory =
            Path.Combine(
                SeedWorkspaceRootDirectory,
                "Backups");

        Directory.CreateDirectory(SeedVaultDirectory);
        Directory.CreateDirectory(backupDestinationDirectory);

        DeskVaultDataPaths dataPaths =
            new(SeedVaultDirectory);

        SeedDatabasePath =
            dataPaths.DatabasePath;

        _sourceWorkspace =
            TemporaryTestWorkspace.Create(
                $"{nameof(InfrastructureVaultSeedFixture)}-Sources");

        SourceWorkspaceRootDirectory =
            _sourceWorkspace.RootDirectory;

        var services =
            new ServiceCollection();

        services.AddLogging();

        services.AddSingleton(dataPaths);

        services.AddSingleton(
            new DocumentProcessingOptions());

        services.AddApplication();

        services.AddInfrastructure(
            new ConfigurationBuilder().Build());

        _services =
            services.BuildServiceProvider(
                validateScopes: true);

        AuthenticateSession(
            _services.GetRequiredService<IApplicationSecuritySession>());

        // Initialize the encrypted canonical vault through the production initializer.
        await _services
            .GetRequiredService<DatabaseInitializer>()
            .InitializeAsync(CancellationToken.None)
            .ConfigureAwait(false);

        OriginalDocumentId =
            await ImportDocumentAsync(
                OriginalDocumentFileName,
                OriginalDocumentContent).ConfigureAwait(false);

        // Create the requested backup through the production backup service.
        CreateVaultBackupResult backupResult =
            await _services
                .GetRequiredService<IVaultBackupService>()
                .CreateAsync(
                    backupDestinationDirectory,
                    CancellationToken.None)
                .ConfigureAwait(false);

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

        // This document intentionally remains in the canonical vault but outside
        // the backup, preserving the before/after relationship used by restore tests.
        LaterDocumentId =
            await ImportDocumentAsync(
                LaterDocumentFileName,
                LaterDocumentContent).ConfigureAwait(false);

        Guid[] canonicalDocumentIds =
            await ReadCanonicalDocumentIdsAsync().ConfigureAwait(false);

        Guid[] expectedDocumentIds =
        [
            OriginalDocumentId,
            LaterDocumentId
        ];

        Assert.Equal(
            expectedDocumentIds.OrderBy(documentId => documentId),
            canonicalDocumentIds);

        // Close the generation provider before checking sidecars or exposing the seed.
        await DisposeServicesAsync().ConfigureAwait(false);

        EnsureNoSqliteSidecars(SeedDatabasePath);

        // Plaintext source files are not part of the immutable seed lifecycle.
        TemporaryTestWorkspace sourceWorkspace =
            _sourceWorkspace
            ?? throw new InvalidOperationException(
                "The seed source workspace is unavailable before cleanup.");

        await sourceWorkspace.DisposeAsync().ConfigureAwait(false);
        _sourceWorkspace = null;

        if (Directory.Exists(SourceWorkspaceRootDirectory))
        {
            throw new IOException(
                "The plaintext source workspace still exists after cleanup.");
        }

        // Hash every file only after all production handles and plaintext inputs
        // have been released. The snapshot contains digests, never file contents.
        _expectedSeedFileFingerprints =
            await CaptureFileFingerprintsAsync(
                SeedWorkspaceRootDirectory).ConfigureAwait(false);

        if (_expectedSeedFileFingerprints.Count == 0)
        {
            throw new InvalidOperationException(
                "The production-generated seed contains no files to fingerprint.");
        }

        // Record every directory only after production resources and plaintext
        // import inputs have been released, alongside the immutable file snapshot.
        _expectedSeedDirectoryPaths =
            CaptureDirectoryInventory(
                SeedWorkspaceRootDirectory);

        if (_expectedSeedDirectoryPaths.Length == 0)
        {
            throw new InvalidOperationException(
                "The production-generated seed contains no directories to inventory.");
        }
    }

    /// <summary>
    /// Imports one document using the production Application command handler.
    /// </summary>
    /// <param name="fileName">The source document filename.</param>
    /// <param name="content">The plaintext source content used for import.</param>
    /// <returns>The document identity returned by the production handler.</returns>
    private async Task<Guid> ImportDocumentAsync(
        string fileName,
        string content)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
        ArgumentNullException.ThrowIfNull(content);

        ServiceProvider services =
            GetServices();

        string sourceFilePath =
            Path.Combine(
                SourceWorkspaceRootDirectory,
                $"{Guid.NewGuid():N}-{Path.GetFileName(fileName)}");

        await File.WriteAllTextAsync(
            sourceFilePath,
            content,
            CancellationToken.None).ConfigureAwait(false);

        ImportDocumentResult result =
            await services
                .GetRequiredService<ImportDocumentHandler>()
                .HandleAsync(
                    new ImportDocumentCommand(
                        sourceFilePath,
                        Path.GetFileNameWithoutExtension(fileName)),
                    CancellationToken.None)
                .ConfigureAwait(false);

        Assert.Equal(
            ImportDocumentResultStatus.Success,
            result.Status);

        return result.DocumentId
            ?? throw new InvalidOperationException(
                "A successful production document import did not return an identity.");
    }

    /// <summary>
    /// Reads the canonical document identities through a short-lived
    /// production EF Core context that is disposed before provider shutdown.
    /// </summary>
    /// <returns>The canonical document identities in deterministic order.</returns>
    private async Task<Guid[]> ReadCanonicalDocumentIdsAsync()
    {
        IDbContextFactory<DeskVaultDbContext> contextFactory =
            GetServices()
                .GetRequiredService<IDbContextFactory<DeskVaultDbContext>>();

        await using DeskVaultDbContext context =
            await contextFactory.CreateDbContextAsync(
                CancellationToken.None).ConfigureAwait(false);

        return await context.Documents
            .AsNoTracking()
            .OrderBy(document => document.Id)
            .Select(document => document.Id)
            .ToArrayAsync(CancellationToken.None)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Captures SHA-256 digests for every file beneath a seed workspace.
    /// Relative paths are normalized to forward slashes and sorted ordinally.
    /// </summary>
    /// <param name="workspaceRoot">The root containing the seed files.</param>
    /// <returns>A deterministic path-to-digest dictionary.</returns>
    private static async Task<Dictionary<string, string>>
        CaptureFileFingerprintsAsync(
            string workspaceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);

        string normalizedRoot =
            Path.GetFullPath(workspaceRoot);

        if (!Directory.Exists(normalizedRoot))
        {
            throw new DirectoryNotFoundException(
                "The immutable seed workspace does not exist for fingerprint capture.");
        }

        SortedDictionary<string, string> fingerprints =
            new(StringComparer.Ordinal);

        string[] filePaths =
        [
            .. Directory.EnumerateFiles(
                    normalizedRoot,
                    "*",
                    SearchOption.AllDirectories)
                .OrderBy(
                    path => Path.GetRelativePath(normalizedRoot, path),
                    StringComparer.Ordinal)
        ];

        foreach (string filePath in filePaths)
        {
            string relativePath =
                Path.GetRelativePath(
                    normalizedRoot,
                    filePath)
                .Replace(
                    Path.DirectorySeparatorChar,
                    '/');

            fingerprints.Add(
                relativePath,
                await ComputeFileSha256Async(filePath).ConfigureAwait(false));
        }

        return new Dictionary<string, string>(
            fingerprints,
            StringComparer.Ordinal);
    }

    /// <summary>
    /// Captures every directory beneath a seed workspace, including empty
    /// directories, using normalized relative paths in ordinal sort order.
    /// </summary>
    /// <param name="workspaceRoot">The root containing the seed directories.</param>
    /// <returns>A deterministic array of normalized relative directory paths.</returns>
    private static string[] CaptureDirectoryInventory(
        string workspaceRoot)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workspaceRoot);

        string normalizedRoot =
            Path.GetFullPath(workspaceRoot);

        if (!Directory.Exists(normalizedRoot))
        {
            throw new DirectoryNotFoundException(
                "The immutable seed workspace does not exist for directory inventory capture.");
        }

        // Enumerating directories separately from files preserves empty
        // directories in the snapshot instead of silently omitting them.
        string[] directoryPaths =
        [
            .. Directory.EnumerateDirectories(
                    normalizedRoot,
                    "*",
                    SearchOption.AllDirectories)
                .Select(
                    path => Path.GetRelativePath(
                            normalizedRoot,
                            path)
                        .Replace(
                            Path.DirectorySeparatorChar,
                            '/'))
                .OrderBy(
                    relativePath => relativePath,
                    StringComparer.Ordinal)
        ];

        return directoryPaths;
    }

    /// <summary>
    /// Computes the SHA-256 digest of a file without retaining its contents.
    /// </summary>
    /// <param name="filePath">The file to fingerprint.</param>
    /// <returns>The uppercase hexadecimal SHA-256 digest.</returns>
    private static async Task<string> ComputeFileSha256Async(
        string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        await using FileStream stream =
            new(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous | FileOptions.SequentialScan);

        byte[] hash =
            await SHA256.HashDataAsync(
                stream,
                CancellationToken.None).ConfigureAwait(false);

        return Convert.ToHexString(hash);
    }

    /// <summary>
    /// Verifies that no SQLite write-ahead log, shared-memory, or rollback
    /// journal sidecar remains beside the closed canonical seed database.
    /// </summary>
    /// <param name="databasePath">The canonical database path.</param>
    private static void EnsureNoSqliteSidecars(
        string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        foreach (string suffix in SqliteSidecarSuffixes)
        {
            string sidecarPath =
                databasePath + suffix;

            if (File.Exists(sidecarPath))
            {
                throw new IOException(
                    $"A SQLite sidecar remained after seed provider disposal: {Path.GetFileName(sidecarPath)}.");
            }
        }
    }

    /// <summary>
    /// Authenticates the production Application security session for
    /// protected key access during seed creation.
    /// </summary>
    /// <param name="securitySession">The production application security session.</param>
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
    /// Returns the production provider while it remains owned and undisposed.
    /// </summary>
    /// <returns>The active production service provider.</returns>
    /// <exception cref="ObjectDisposedException">
    /// The provider has already completed disposal.
    /// </exception>
    private ServiceProvider GetServices()
    {
        ObjectDisposedException.ThrowIf(
            _services is null || _servicesDisposed,
            this);

        return _services!;
    }

    /// <summary>
    /// Disposes the production provider exactly once and preserves the
    /// terminal result so a failed disposal cannot be mistaken for success.
    /// </summary>
    /// <returns>A value task representing provider disposal.</returns>
    private async ValueTask DisposeServicesAsync()
    {
        ServiceProvider? services = _services;

        if (services is null || _servicesDisposed)
        {
            return;
        }

        Task disposalTask;

        lock (_serviceProviderDisposalSync)
        {
            _serviceProviderDisposalTask ??=
                services.DisposeAsync().AsTask();

            disposalTask =
                _serviceProviderDisposalTask;
        }

        await disposalTask.ConfigureAwait(false);

        _servicesDisposed = true;
    }
}
