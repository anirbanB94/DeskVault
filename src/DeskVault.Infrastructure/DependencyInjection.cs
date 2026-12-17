using DeskVault.Application.Interfaces;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Repositories;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Security.Authentication;
using DeskVault.Infrastructure.Security.Workstation;
using DeskVault.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace DeskVault.Infrastructure;

/// <summary>
/// Registers Infrastructure implementations and their application-facing
/// capabilities with the dependency injection container.
/// </summary>
/// <remarks>
/// Infrastructure registrations preserve the separation between application
/// contracts, persistence, security, backup and restore orchestration.
///
/// Restore components are registered individually so preparation, promotion,
/// post-promotion verification and rollback retain their distinct
/// responsibilities while sharing the configured vault dependencies.
/// </remarks>
public static class DependencyInjection
{
    /// <summary>
    /// Registers the Infrastructure services required by the application.
    /// </summary>
    /// <param name="services">
    /// The service collection receiving the registrations.
    /// </param>
    /// <param name="configuration">
    /// The application configuration.
    /// </param>
    /// <returns>
    /// The same service collection for further composition.
    /// </returns>
    public static IServiceCollection AddInfrastructure(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        SqliteProviderBootstrap.EnsureInitialized();

        // Application information and workstation authentication.
        services.AddSingleton<IApplicationInfoService, ApplicationInfoService>();

        services.AddSingleton<IWindowsHelloPlatformApi, WindowsHelloPlatformApi>();

        services.AddSingleton<IApplicationAuthenticationProvider, WindowsHelloAuthenticationProvider>();

        // Windows workstation security notifications.
        services.AddSingleton<IWorkstationSecurityEventSource, WindowsWorkstationSecurityEventSource>();

        services.TryAddSingleton<DeskVaultDataPaths>();

        // Active-vault database-integrity evidence.
        // The Application-facing source contract allows the health
        // orchestrator to consume this evidence alongside independent sources.
        services.AddSingleton<
            IVaultHealthCheckSource,
            ActiveEncryptedDatabaseHealthCheckSource>();

        // Migration lifecycle evidence is inspected under the existing
        // initialization coordinator without mutating residual artifacts.
        services.AddSingleton<
            IVaultHealthCheckSource,
            MigrationLifecycleHealthCheckSource>();

        // Restore lifecycle evidence uses the existing journal and operation
        // path contracts. Host-owned startup admission remains authoritative.
        services.AddSingleton<
            IVaultHealthCheckSource,
            RestoreLifecycleHealthCheckSource>();

        // Document-artifact cross-process coordination.
        services.AddSingleton<CanonicalVaultDirectoryResolver>();

        services.AddSingleton<DocumentArtifactLeasePathResolver>();

        services.AddSingleton<IDocumentArtifactCoordinator, DocumentArtifactCoordinator>();

        // Whole-vault shared/exclusive maintenance coordination.
        // Normal active-vault use acquires shared participation. Restore
        // and interrupted-restore recovery require exclusive ownership.
        services.AddSingleton<VaultMaintenanceLeasePathResolver>();

        services.AddSingleton<IVaultMaintenanceCoordinator, VaultMaintenanceCoordinator>();

        // Vault backup capture and validation.
        services.AddSingleton<DocumentArtifactPathResolver>();

        services.AddSingleton<EncryptedSqliteDatabaseSnapshotService>();

        services.AddSingleton<EncryptedDocumentArtifactSnapshotService>();

        services.AddSingleton<VaultBackupManifestFactory>();

        services.AddSingleton<VaultBackupService>();

        services.AddSingleton<IVaultBackupService>(
            serviceProvider => serviceProvider.GetRequiredService<VaultBackupService>());

        services.AddSingleton<IVaultBackupPackageService>(
            serviceProvider => serviceProvider.GetRequiredService<VaultBackupService>());

        // The concrete encrypted context factory and its application-facing
        // factory contract share one singleton instance. Restore candidate
        // operations use its explicit-path overload with recovered key material.
        services.AddSingleton<EncryptedDeskVaultDbContextFactory>();

        services.AddSingleton<IDbContextFactory<DeskVaultDbContext>>(
            serviceProvider =>
                serviceProvider.GetRequiredService<
                    EncryptedDeskVaultDbContextFactory>());

        // Canonical vault initialization.
        services.AddSingleton<VaultInitializationCoordinator>();

        services.AddSingleton<DatabaseInitializer>();

        services.AddSingleton<DocumentChunkIdentityBackfill>();

        services.AddSingleton<DocumentLifecycleStateBackfill>();

        services.AddSingleton<IHashService, Sha256HashService>();

        // Strict document-key retrieval and separate provisioning capability.
        // Normal retrieval is authorized by the current application security
        // session and does not implicitly provision a replacement key.
        services.AddSingleton<IEncryptionKeyService>(
            serviceProvider =>
            {
                var innerService =
                    new WindowsEncryptionKeyService(
                        serviceProvider.GetRequiredService<DeskVaultDataPaths>(),
                        serviceProvider.GetRequiredService<ILogger<WindowsEncryptionKeyService>>());

                return new SessionAuthorizedEncryptionKeyService(
                    innerService,
                    serviceProvider.GetRequiredService<IApplicationSecuritySession>());
            });

        services.AddSingleton<IEncryptionKeyProvisioningService, WindowsEncryptionKeyProvisioningService>();

        // Strict database-key retrieval and separate provisioning capability.
        // Candidate restore initialization and verification must use recovered
        // database keys instead of invoking normal canonical-key provisioning.
        services.AddSingleton<IDatabaseEncryptionKeyService>(
            serviceProvider =>
            {
                var innerService =
                    new WindowsDatabaseEncryptionKeyService(
                        serviceProvider.GetRequiredService<DeskVaultDataPaths>(),
                        serviceProvider.GetRequiredService<ILogger<WindowsDatabaseEncryptionKeyService>>());

                return new SessionAuthorizedDatabaseEncryptionKeyService(
                    innerService,
                    serviceProvider.GetRequiredService<IApplicationSecuritySession>());
            });

        services.AddSingleton<IDatabaseEncryptionKeyProvisioningService, WindowsDatabaseEncryptionKeyProvisioningService>();

        // Publish only the session-authorized vault key recovery capability.
        // The raw Windows implementation remains local to this factory and
        // is never registered as a separately resolvable service.
        services.AddSingleton<IVaultKeyRecoveryService>(
            serviceProvider =>
            {
                var innerService =
                    new WindowsVaultKeyRecoveryService(
                        serviceProvider.GetRequiredService<
                            ILogger<WindowsVaultKeyRecoveryService>>());

                return new SessionAuthorizedVaultKeyRecoveryService(
                    innerService,
                    serviceProvider.GetRequiredService<IApplicationSecuritySession>());
            });

        // Candidate database initialization and restore staging.
        // Candidate initialization reuses the existing migration and backfill
        // implementations without invoking canonical key provisioning.
        services.AddSingleton<IDatabaseFormatDetector, SqliteDatabaseFormatDetector>();

        services.AddSingleton<CandidateVaultDatabaseInitializer>();

        services.AddSingleton<IDatabaseEncryptionMigrator, SqliteDatabaseEncryptionMigrator>();

        services.AddSingleton<VaultRestoreCandidateStager>(
            serviceProvider =>
                new VaultRestoreCandidateStager(
                    serviceProvider.GetRequiredService<CanonicalVaultDirectoryResolver>(),
                    serviceProvider.GetRequiredService<IVaultKeyRecoveryService>(),
                    serviceProvider.GetRequiredService<CandidateVaultDatabaseInitializer>(),
                    serviceProvider.GetRequiredService<EncryptedDeskVaultDbContextFactory>(),
                    serviceProvider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<DocumentEncryptionService>>(),
                    serviceProvider.GetRequiredService<Microsoft.Extensions.Logging.ILogger<VaultRestoreCandidateStager>>(),
                    serviceProvider.GetRequiredService<IVaultRestoreCheckpoint>()));

        // Both registrations resolve to the same candidate-stager instance.
        // The operation preparer uses the application-facing staging contract.
        services.AddSingleton<IVaultRestoreCandidateStager>(
            serviceProvider =>
                serviceProvider.GetRequiredService<VaultRestoreCandidateStager>());

        // Production restore uses a no-op checkpoint. Process-host tests can
        // replace this default before Infrastructure composition to pause at
        // exact durable and physical-operation boundaries.
        services.TryAddSingleton<
            IVaultRestoreCheckpoint,
            NoOpVaultRestoreCheckpoint>();
        // Durable restore journal and deterministic operation paths.
        // The journal store is shared by preparation, promotion and rollback.
        services.AddSingleton<VaultRestoreJournalStore>(
            serviceProvider =>
                new VaultRestoreJournalStore(
                    serviceProvider.GetRequiredService<CanonicalVaultDirectoryResolver>(),
                    serviceProvider.GetRequiredService<IVaultRestoreCheckpoint>()));

        services.AddSingleton<VaultRestoreOperationPathResolver>();

        // Preparation cleanup is shared by in-process failure handling and startup recovery.
        services.AddSingleton<VaultRestorePreparationCleanupExecutor>();
        services.AddSingleton<IVaultRestorePreparationCleanupExecutor>(
            serviceProvider =>
                serviceProvider.GetRequiredService<VaultRestorePreparationCleanupExecutor>());

        // Terminal cleanup resumes only after a durable Committed or RolledBack decision.
        services.AddSingleton<VaultRestoreTerminalCleanupExecutor>();

        // Restore preparation captures and stages both the requested candidate
        // and the previous authoritative state before canonical promotion.
        services.AddSingleton<VaultRestoreOperationPreparer>();

        // Journaled authority transition components.
        // The caller retains exclusive maintenance ownership throughout
        // promotion, post-promotion verification and any required rollback.
        services.AddSingleton<VaultRestoreComponentPromotionCoordinator>();

        services.AddSingleton<VaultRestorePostPromotionVerifier>();

        services.AddSingleton<VaultRestoreRollbackCoordinator>();

        // Application-facing restore capability.
        // The orchestrator composes preparation, promotion, verification
        // and rollback, and reports success only after durable commit.
        services.AddSingleton<IVaultRestoreService, VaultRestoreService>();

        // Normal active-vault admission.
        // A process receives its shared lease only after startup has
        // inspected the restore journal and recovered any interrupted
        // nonterminal restore operation.
        services.AddSingleton<IVaultActiveUseAdmissionService, VaultRestoreStartupRecoveryCoordinator>();

        // Existing storage, encryption and repository services.
        services.AddSingleton<IStorageService, FileSystemStorageService>();

        services.AddSingleton<DocumentEncryptionService>();

        services.AddSingleton<IDocumentReader, EncryptedDocumentReader>();

        services.AddSingleton<IDocumentRepository, SqliteDocumentRepository>();

        services.AddSingleton<IWorkspaceRepository, SqliteWorkspaceRepository>();

        services.AddSingleton<IDocumentProcessingStore, SqliteDocumentProcessingStore>();

        services.AddSingleton<IDocumentSearchStore, SqliteDocumentSearchStore>();

        services.AddSingleton<IDocumentArtifactEnumerator, DocumentArtifactEnumerator>();

        return services;
    }
}
