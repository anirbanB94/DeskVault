using DeskVault.Application.Interfaces;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Repositories;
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

        services.AddSingleton<IApplicationInfoService, ApplicationInfoService>();

        services.AddSingleton<IWindowsHelloPlatformApi, WindowsHelloPlatformApi>();

        services.AddSingleton<IApplicationAuthenticationProvider, WindowsHelloAuthenticationProvider>();

        // Windows workstation security notifications.
        services.AddSingleton<IWorkstationSecurityEventSource, WindowsWorkstationSecurityEventSource>();

        services.TryAddSingleton<DeskVaultDataPaths>();

        // Document-artifact cross-process coordination.
        services.AddSingleton<CanonicalVaultDirectoryResolver>();

        services.AddSingleton<DocumentArtifactLeasePathResolver>();

        services.AddSingleton<IDocumentArtifactCoordinator, DocumentArtifactCoordinator>();

        services.AddSingleton<DocumentArtifactPathResolver>();

        services.AddSingleton<EncryptedSqliteDatabaseSnapshotService>();

        services.AddSingleton<EncryptedDocumentArtifactSnapshotService>();

        services.AddSingleton<VaultBackupManifestFactory>();

        services.AddSingleton<IVaultBackupService, VaultBackupService>();

        services.AddSingleton<IDbContextFactory<DeskVaultDbContext>, EncryptedDeskVaultDbContextFactory>();

        services.AddSingleton<VaultInitializationCoordinator>();

        services.AddSingleton<DatabaseInitializer>();

        services.AddSingleton<DocumentChunkIdentityBackfill>();

        services.AddSingleton<DocumentLifecycleStateBackfill>();

        services.AddSingleton<IHashService, Sha256HashService>();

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

        services.AddSingleton<IVaultKeyRecoveryService>(
            serviceProvider =>
            {
                var innerService =
                    new WindowsVaultKeyRecoveryService(
                        serviceProvider.GetRequiredService<
                            ILogger<WindowsVaultKeyRecoveryService>>());

                // Publish only the session-authorized recovery capability.
                // The raw Windows implementation remains local to this factory
                // and is never registered as a separately resolvable service.
                return new SessionAuthorizedVaultKeyRecoveryService(
                    innerService,
                    serviceProvider.GetRequiredService<IApplicationSecuritySession>());
            });

        services.AddSingleton<IDatabaseFormatDetector, SqliteDatabaseFormatDetector>();

        services.AddSingleton<IDatabaseEncryptionMigrator, SqliteDatabaseEncryptionMigrator>();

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
