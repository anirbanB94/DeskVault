using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Services;
using DeskVault.Shared.Extensions;
using DeskVault.Shared.Resources;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using System.Security.Cryptography;
using DiagnosticOperationCodes = DeskVault.Shared.Resources.DiagnosticOperationCodes;

namespace DeskVault.Infrastructure.Persistence;

/// <summary>
/// Initializes the canonical vault database and coordinates schema evolution,
/// document-state backfills and supported migration-artifact cleanup.
/// </summary>
/// <remarks>
/// All canonical initialization and migration work executes under the existing
/// <see cref="VaultInitializationCoordinator"/> operation boundary.
/// Startup observations are published only after supported migration lifecycle
/// work has completed successfully.
/// </remarks>
public sealed class DatabaseInitializer
{
    /// <summary>Identifies the exact temporary staging artifact derived from the canonical database path.</summary>
    private const string MigrationSuffix =
        ".migration";

    /// <summary>Identifies the exact retained pre-promotion database backup derived from the canonical database path.</summary>
    private const string MigrationBackupSuffix =
        ".migration-backup";

    /// <summary>Creates database contexts for canonical initialization and schema migration.</summary>
    private readonly IDbContextFactory<DeskVaultDbContext> _dbContextFactory;
    /// <summary>Provides the canonical configured vault database and security paths.</summary>
    private readonly DeskVaultDataPaths _dataPaths;
    /// <summary>Determines whether canonical and migration databases use plaintext SQLite format.</summary>
    private readonly IDatabaseFormatDetector _databaseFormatDetector;
    /// <summary>Provides the database-key provisioning capability already owned by initialization and migration.</summary>
    private readonly IDatabaseEncryptionKeyProvisioningService _databaseEncryptionKeyService;
    /// <summary>Provides the document-key provisioning capability required for eligible new-vault initialization.</summary>
    private readonly IEncryptionKeyProvisioningService _encryptionKeyService;
    /// <summary>Re-encrypts the isolated migration staging database before canonical promotion.</summary>
    private readonly IDatabaseEncryptionMigrator _databaseEncryptionMigrator;
    /// <summary>Applies the existing document-chunk identity backfill during initialization.</summary>
    private readonly DocumentChunkIdentityBackfill _documentChunkIdentityBackfill;
    /// <summary>Applies the existing document lifecycle-state backfill during initialization.</summary>
    private readonly DocumentLifecycleStateBackfill _documentLifecycleStateBackfill;
    /// <summary>Serializes canonical initialization and migration operations using the existing OS-held coordination boundary.</summary>
    private readonly VaultInitializationCoordinator _vaultInitializationCoordinator;
    /// <summary>Writes safe diagnostics for canonical database initialization.</summary>
    private readonly ILogger<DatabaseInitializer> _logger;

    /// <summary>
    /// Publishes controlled, non-secret outcomes from the existing migration lifecycle owner.
    /// </summary>
    private readonly IVaultStartupObservationPublisher _startupObservationPublisher;
    /// <summary>
    /// Initializes the database initializer with the existing persistence,
    /// migration, backfill, coordination and diagnostic dependencies.
    /// </summary>
    /// <param name="dbContextFactory">Creates canonical database contexts.</param>
    /// <param name="dataPaths">Provides configured canonical vault paths.</param>
    /// <param name="databaseFormatDetector">Determines the format of canonical and migration databases.</param>
    /// <param name="databaseEncryptionKeyService">Provides database-key provisioning for eligible initialization and migration.</param>
    /// <param name="encryptionKeyService">Provides document-key provisioning for eligible initialization.</param>
    /// <param name="databaseEncryptionMigrator">Re-encrypts the migration staging database.</param>
    /// <param name="documentChunkIdentityBackfill">Applies the document-chunk identity backfill.</param>
    /// <param name="documentLifecycleStateBackfill">Applies the document lifecycle-state backfill.</param>
    /// <param name="vaultInitializationCoordinator">Serializes canonical initialization and migration.</param>
    /// <param name="logger">Writes safe initialization diagnostics.</param>
    /// <param name="startupObservationPublisher">Publishes controlled process-local migration completion observations.</param>
    public DatabaseInitializer(
        IDbContextFactory<DeskVaultDbContext> dbContextFactory,
        DeskVaultDataPaths dataPaths,
        IDatabaseFormatDetector databaseFormatDetector,
        IDatabaseEncryptionKeyProvisioningService databaseEncryptionKeyService,
        IEncryptionKeyProvisioningService encryptionKeyService,
        IDatabaseEncryptionMigrator databaseEncryptionMigrator,
        DocumentChunkIdentityBackfill documentChunkIdentityBackfill,
        DocumentLifecycleStateBackfill documentLifecycleStateBackfill,
        VaultInitializationCoordinator vaultInitializationCoordinator,
        ILogger<DatabaseInitializer> logger,
        IVaultStartupObservationPublisher startupObservationPublisher)
    {
        _dbContextFactory = dbContextFactory;
        _dataPaths = dataPaths;
        _databaseFormatDetector = databaseFormatDetector;
        _databaseEncryptionKeyService = databaseEncryptionKeyService;
        _encryptionKeyService = encryptionKeyService;
        _databaseEncryptionMigrator = databaseEncryptionMigrator;
        _documentChunkIdentityBackfill = documentChunkIdentityBackfill;
        _documentLifecycleStateBackfill = documentLifecycleStateBackfill;
        _vaultInitializationCoordinator = vaultInitializationCoordinator;
        _logger = logger;

        ArgumentNullException.ThrowIfNull(startupObservationPublisher);
        _startupObservationPublisher = startupObservationPublisher;
    }

    /// <summary>
    /// Initializes the canonical database under the existing cross-process
    /// initialization coordinator.
    /// </summary>
    /// <param name="cancellationToken">Cancels initialization before its owner-controlled operation completes.</param>
    /// <returns>A task representing canonical database initialization.</returns>
    public async Task InitializeAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _logger.LogInformation(
            LogMessages.DatabaseInitializationStarted);

        try
        {
            await _vaultInitializationCoordinator.ExecuteAsync(
                InitializeCoreAsync,
                cancellationToken);

            _logger.LogInformation(
                LogMessages.DatabaseInitializationCompleted);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DatabaseInitializationFailure,
                LogMessages.DatabaseInitializationFailed,
                ex);

            throw;
        }
    }

    /// <summary>
    /// Performs database creation, migration, schema evolution, backfills
    /// and final migration-artifact cleanup while initialization ownership is held.
    /// </summary>
    /// <param name="cancellationToken">Cancels the owner-controlled initialization operation.</param>
    private async Task InitializeCoreAsync(
        CancellationToken cancellationToken)
    {
        (bool migrationBackupExists, bool migrationLifecycleWorkObserved) =
            await PrepareDatabaseMigrationAsync(
                cancellationToken);

        if (!File.Exists(
                _dataPaths.DatabasePath))
        {
            if (HasStoredDocumentArtifacts())
            {
                throw new InvalidOperationException(
                    "The canonical database is missing while document artifacts exist. Initial key provisioning is not permitted because existing vault state may depend on the missing database or encryption key.");
            }

            EncryptionKeyMaterial documentKeyMaterial =
                await _encryptionKeyService.GetOrCreateKeyAsync(
                    cancellationToken);

            CryptographicOperations.ZeroMemory(
                documentKeyMaterial.KeyBytes);

            EncryptionKeyMaterial databaseKeyMaterial =
                await _databaseEncryptionKeyService.GetOrCreateKeyAsync(
                    cancellationToken);

            CryptographicOperations.ZeroMemory(
                databaseKeyMaterial.KeyBytes);
        }

        await using var dbContext =
            await _dbContextFactory.CreateDbContextAsync(
                cancellationToken);

        await dbContext.Database.MigrateAsync(
            cancellationToken);

        await _documentChunkIdentityBackfill.BackfillAsync(
            cancellationToken);

        await _documentLifecycleStateBackfill.BackfillAsync(
            cancellationToken);

        string documentKeyPath =
            Path.Combine(
                _dataPaths.SecurityDirectory,
                "master.key");

        if (!File.Exists(documentKeyPath) &&
            !await dbContext.Documents.AnyAsync(
                cancellationToken) &&
            !HasStoredDocumentArtifacts())
        {
            EncryptionKeyMaterial documentKeyMaterial =
                await _encryptionKeyService.GetOrCreateKeyAsync(
                    cancellationToken);

            CryptographicOperations.ZeroMemory(
                documentKeyMaterial.KeyBytes);
        }

        // Preserve the original cleanup condition: only a backup established
        // by migration preparation authorizes this existing cleanup operation.
        if (migrationBackupExists)
        {
            CleanupMigrationBackup();
        }

        // Publish only after database migration, schema migrations, backfills
        // and any originally authorized backup cleanup have all succeeded.
        // This is diagnostic context, not a health finding or authorization.
        if (migrationLifecycleWorkObserved)
        {
            PublishObservation(
                VaultStartupObservationCode.MigrationCompleted);
        }
    }

    /// <summary>
    /// Publishes a controlled startup outcome without allowing diagnostic
    /// publication failures to change successful database initialization.
    /// </summary>
    /// <param name="code">The non-secret startup outcome to publish.</param>
    private void PublishObservation(
        VaultStartupObservationCode code)
    {
        try
        {
            _startupObservationPublisher.Publish(
                new VaultStartupObservation(code));
        }
        catch (Exception exception)
        {
            // Observation delivery is diagnostic-only. Do not expose the
            // exception message or allow publication failure to alter the
            // completed initialization and migration-cleanup outcome.
            _logger.LogWarning(
                "A vault startup observation could not be published. ObservationCode: {ObservationCode}; FailureType: {FailureType}",
                code,
                exception.GetType().Name);
        }
    }

    /// <summary>
    /// Prepares canonical plaintext migration or resolves known residual
    /// migration staging/backup artifacts using the existing format detector.
    /// </summary>
    /// <param name="cancellationToken">Cancels format detection and migration preparation.</param>
    /// <returns>
    /// A tuple containing the original backup-cleanup authorization and
    /// whether migration lifecycle work was observed. The values are separate
    /// so staging-only recovery does not broaden backup cleanup behavior.
    /// </returns>
    private async Task<(bool MigrationBackupExists, bool LifecycleWorkObserved)> PrepareDatabaseMigrationAsync(
        CancellationToken cancellationToken)
    {
        string databasePath =
            _dataPaths.DatabasePath;

        string migrationPath =
            databasePath +
            MigrationSuffix;

        string migrationBackupPath =
            databasePath +
            MigrationBackupSuffix;

        bool databaseExists =
            File.Exists(databasePath);

        bool migrationExists =
            File.Exists(migrationPath);

        bool migrationBackupExists =
            File.Exists(migrationBackupPath);

        if (!databaseExists)
        {
            if (migrationExists ||
                migrationBackupExists)
            {
                throw new InvalidOperationException(
                    "The canonical database is missing while migration recovery artifacts exist. Database initialization cannot safely determine which database is authoritative.");
            }

            return (MigrationBackupExists: false, LifecycleWorkObserved: false);
        }

        bool isPlaintextDatabase =
            await _databaseFormatDetector.IsPlaintextSqliteAsync(
                databasePath,
                cancellationToken);

        if (!isPlaintextDatabase)
        {
            if (migrationExists)
            {
                File.Delete(
                    migrationPath);
            }

            // The staging artifact is deleted by the existing initializer.
            // A backup remains independently authorized for the original
            // post-backfill cleanup path.
            return (
                MigrationBackupExists: migrationBackupExists,
                LifecycleWorkObserved: migrationExists || migrationBackupExists);
        }

        if (migrationBackupExists)
        {
            bool backupIsPlaintext =
                await _databaseFormatDetector.IsPlaintextSqliteAsync(
                    migrationBackupPath,
                    cancellationToken);

            if (!backupIsPlaintext)
            {
                throw new InvalidOperationException(
                    "A migration backup exists while the canonical database is plaintext, but the backup is not a plaintext SQLite database.");
            }

            File.Delete(
                migrationBackupPath);
        }

        if (migrationExists)
        {
            File.Delete(
                migrationPath);
        }

        _logger.LogInformation(
            LogMessages.DatabasePlaintextMigrationStarted);

        cancellationToken.ThrowIfCancellationRequested();

        File.Copy(
            databasePath,
            migrationPath,
            overwrite: false);

        cancellationToken.ThrowIfCancellationRequested();

        EncryptionKeyMaterial databaseKeyMaterial =
            await _databaseEncryptionKeyService.GetOrCreateKeyAsync(
                cancellationToken);

        try
        {
            await _databaseEncryptionMigrator.MigrateAsync(
                migrationPath,
                databaseKeyMaterial.KeyBytes,
                cancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseKeyMaterial.KeyBytes);
        }

        cancellationToken.ThrowIfCancellationRequested();

        bool migrationIsEncrypted =
            !await _databaseFormatDetector.IsPlaintextSqliteAsync(
                migrationPath,
                cancellationToken);

        if (!migrationIsEncrypted)
        {
            throw new InvalidOperationException(
                "Database encryption migration did not produce an encrypted database.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        File.Replace(
            migrationPath,
            databasePath,
            migrationBackupPath,
            ignoreMetadataErrors: false);

        cancellationToken.ThrowIfCancellationRequested();

        bool databaseIsEncrypted =
            !await _databaseFormatDetector.IsPlaintextSqliteAsync(
                databasePath,
                cancellationToken);

        if (!databaseIsEncrypted)
        {
            throw new InvalidOperationException(
                "Database encryption migration promotion did not produce an encrypted database.");
        }

        _logger.LogInformation(
            LogMessages.DatabasePlaintextMigrationCompleted);

        return (MigrationBackupExists: true, LifecycleWorkObserved: true);
    }

    /// <summary>
    /// Determines whether managed document artifacts exist without a canonical database.
    /// </summary>
    /// <returns>True when at least one stored document artifact exists.</returns>
    private bool HasStoredDocumentArtifacts()
    {
        string documentsDirectory =
            _dataPaths.DocumentsDirectory;

        return
            Directory.Exists(documentsDirectory) &&
            Directory.EnumerateFiles(
                documentsDirectory,
                "*",
                SearchOption.AllDirectories)
            .Any();
    }

    /// <summary>
    /// Removes only the known migration backup when the original initialization
    /// lifecycle has established that backup as eligible for cleanup.
    /// </summary>
    private void CleanupMigrationBackup()
    {
        string migrationBackupPath =
            _dataPaths.DatabasePath +
            MigrationBackupSuffix;

        if (!File.Exists(
                migrationBackupPath))
        {
            return;
        }

        File.Delete(
            migrationBackupPath);
    }
}
