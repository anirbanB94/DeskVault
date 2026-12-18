using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Repositories;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Security.Authentication;
using DeskVault.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Moq;
using System.Reflection;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the Infrastructure dependency injection composition,
/// including service implementations, lifetimes, security-session
/// authorization and separation of protected-key capabilities.
/// </summary>
public sealed class InfrastructureDependencyInjectionTests
{
    /// <summary>
    /// Verifies that the document-processing pipeline contracts
    /// are registered and resolvable through Infrastructure composition.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersDocumentProcessingPipeline()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        IDocumentRepository documentRepository =
            serviceProvider.GetRequiredService<IDocumentRepository>();

        IDocumentProcessingStore documentProcessingStore =
            serviceProvider.GetRequiredService<IDocumentProcessingStore>();

        IDocumentReader documentReader =
            serviceProvider.GetRequiredService<IDocumentReader>();

        // Assert
        Assert.NotNull(documentRepository);
        Assert.NotNull(documentProcessingStore);
        Assert.NotNull(documentReader);
    }

    /// <summary>
    /// Verifies that the active encrypted database integrity source is
    /// registered through the Application health-source port as a singleton.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersActiveDatabaseIntegrityHealthSourceAsSingleton()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        IVaultHealthCheckSource[] firstSources =
            [.. serviceProvider.GetServices<IVaultHealthCheckSource>()];

        IVaultHealthCheckSource[] secondSources =
            [.. serviceProvider.GetServices<IVaultHealthCheckSource>()];

        IVaultHealthCheckSource firstDatabaseSource =
            Assert.Single(
                firstSources,
                source => source.SourceId ==
                    VaultHealthSourceId.DatabaseIntegrity);

        IVaultHealthCheckSource secondDatabaseSource =
            Assert.Single(
                secondSources,
                source => source.SourceId ==
                    VaultHealthSourceId.DatabaseIntegrity);

        // Assert
        Assert.IsType<ActiveEncryptedDatabaseHealthCheckSource>(
            firstDatabaseSource);

        Assert.Same(
            firstDatabaseSource,
            secondDatabaseSource);

        Assert.Equal(
            VaultHealthSourceId.DatabaseIntegrity,
            firstDatabaseSource.SourceId);
    }

    /// <summary>
    /// Verifies that the migration lifecycle health source is registered
    /// through the Application health-source contract as a singleton.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersMigrationLifecycleHealthSourceAsSingleton()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        IVaultHealthCheckSource[] firstSources =
            [.. serviceProvider.GetServices<IVaultHealthCheckSource>()];

        IVaultHealthCheckSource[] secondSources =
            [.. serviceProvider.GetServices<IVaultHealthCheckSource>()];

        IVaultHealthCheckSource firstMigrationSource =
            Assert.Single(
                firstSources,
                source => source.SourceId ==
                    VaultHealthSourceId.MigrationLifecycle);

        IVaultHealthCheckSource secondMigrationSource =
            Assert.Single(
                secondSources,
                source => source.SourceId ==
                    VaultHealthSourceId.MigrationLifecycle);

        // Assert
        Assert.IsType<MigrationLifecycleHealthCheckSource>(
            firstMigrationSource);

        Assert.Same(
            firstMigrationSource,
            secondMigrationSource);

        Assert.Equal(
            VaultHealthSourceId.MigrationLifecycle,
            firstMigrationSource.SourceId);
    }

    /// <summary>
    /// Verifies that the restore lifecycle health source is registered
    /// through the Application health-source contract as a singleton.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersRestoreLifecycleHealthSourceAsSingleton()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        IVaultHealthCheckSource[] firstSources =
            [.. serviceProvider.GetServices<IVaultHealthCheckSource>()];

        IVaultHealthCheckSource[] secondSources =
            [.. serviceProvider.GetServices<IVaultHealthCheckSource>()];

        IVaultHealthCheckSource firstRestoreSource =
            Assert.Single(
                firstSources,
                source => source.SourceId ==
                    VaultHealthSourceId.RestoreLifecycle);

        IVaultHealthCheckSource secondRestoreSource =
            Assert.Single(
                secondSources,
                source => source.SourceId ==
                    VaultHealthSourceId.RestoreLifecycle);

        // Assert
        Assert.IsType<RestoreLifecycleHealthCheckSource>(
            firstRestoreSource);

        Assert.Same(
            firstRestoreSource,
            secondRestoreSource);

        Assert.Equal(
            VaultHealthSourceId.RestoreLifecycle,
            firstRestoreSource.SourceId);
    }

    /// <summary>
    /// Verifies production composition resolves the Application health
    /// orchestrator with the three Infrastructure-owned health sources.
    /// </summary>
    [Fact]
    public void AddInfrastructure_ResolvesVaultHealthAssessmentHandlerWithAllRequiredSources()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        AssessVaultHealthHandler firstHandler =
            serviceProvider.GetRequiredService<AssessVaultHealthHandler>();

        AssessVaultHealthHandler secondHandler =
            serviceProvider.GetRequiredService<AssessVaultHealthHandler>();

        IVaultHealthCheckSource[] healthSources =
            [.. serviceProvider.GetServices<IVaultHealthCheckSource>()];

        // Assert
        Assert.Same(firstHandler, secondHandler);

        VaultHealthSourceId[] expectedRegisteredSourceIds =
        [
            VaultHealthSourceId.DatabaseIntegrity,
            VaultHealthSourceId.MigrationLifecycle,
            VaultHealthSourceId.RestoreLifecycle
        ];

        Assert.Equal(
            expectedRegisteredSourceIds,
            healthSources
                .Select(static source => source.SourceId)
                .OrderBy(static sourceId => (int)sourceId));
    }

    /// <summary>
    /// Verifies that the document-artifact coordination contract resolves
    /// to the Infrastructure implementation and its dependencies are
    /// registered as shared singleton services.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersDocumentArtifactCoordinatorAsSingleton()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        IDocumentArtifactCoordinator firstCoordinator =
            serviceProvider.GetRequiredService<IDocumentArtifactCoordinator>();

        IDocumentArtifactCoordinator secondCoordinator =
            serviceProvider.GetRequiredService<IDocumentArtifactCoordinator>();

        CanonicalVaultDirectoryResolver firstDirectoryResolver =
            serviceProvider.GetRequiredService<CanonicalVaultDirectoryResolver>();

        CanonicalVaultDirectoryResolver secondDirectoryResolver =
            serviceProvider.GetRequiredService<CanonicalVaultDirectoryResolver>();

        DocumentArtifactLeasePathResolver firstLeasePathResolver =
            serviceProvider.GetRequiredService<DocumentArtifactLeasePathResolver>();

        DocumentArtifactLeasePathResolver secondLeasePathResolver =
            serviceProvider.GetRequiredService<DocumentArtifactLeasePathResolver>();

        // Assert
        Assert.IsType<DocumentArtifactCoordinator>(
            firstCoordinator);

        Assert.Same(
            firstCoordinator,
            secondCoordinator);

        Assert.Same(
            firstDirectoryResolver,
            secondDirectoryResolver);

        Assert.Same(
            firstLeasePathResolver,
            secondLeasePathResolver);
    }

    /// <summary>
    /// Verifies that the encrypted database snapshot service,
    /// document-artifact snapshot service and manifest factory are
    /// registered as singletons, while the directory and package backup
    /// contracts resolve to the same application-facing service instance.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersVaultBackupServicesAsSingletons()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        EncryptedSqliteDatabaseSnapshotService firstDatabaseSnapshotService =
            serviceProvider.GetRequiredService<EncryptedSqliteDatabaseSnapshotService>();

        EncryptedSqliteDatabaseSnapshotService secondDatabaseSnapshotService =
            serviceProvider.GetRequiredService<EncryptedSqliteDatabaseSnapshotService>();

        EncryptedDocumentArtifactSnapshotService firstDocumentSnapshotService =
            serviceProvider.GetRequiredService<EncryptedDocumentArtifactSnapshotService>();

        EncryptedDocumentArtifactSnapshotService secondDocumentSnapshotService =
            serviceProvider.GetRequiredService<EncryptedDocumentArtifactSnapshotService>();

        VaultBackupManifestFactory firstManifestFactory =
            serviceProvider.GetRequiredService<VaultBackupManifestFactory>();

        VaultBackupManifestFactory secondManifestFactory =
            serviceProvider.GetRequiredService<VaultBackupManifestFactory>();

        IVaultBackupService firstBackupService =
            serviceProvider.GetRequiredService<IVaultBackupService>();

        IVaultBackupService secondBackupService =
            serviceProvider.GetRequiredService<IVaultBackupService>();

        IVaultBackupPackageService firstPackageService =
            serviceProvider.GetRequiredService<IVaultBackupPackageService>();

        IVaultBackupPackageService secondPackageService =
            serviceProvider.GetRequiredService<IVaultBackupPackageService>();

        // Assert
        Assert.Same(
            firstDatabaseSnapshotService,
            secondDatabaseSnapshotService);

        Assert.Same(
            firstDocumentSnapshotService,
            secondDocumentSnapshotService);

        Assert.Same(
            firstManifestFactory,
            secondManifestFactory);

        Assert.IsType<VaultBackupService>(
            firstBackupService);

        Assert.Same(
            firstBackupService,
            secondBackupService);

        Assert.IsType<VaultBackupService>(
            firstPackageService);

        Assert.Same(
            firstBackupService,
            firstPackageService);

        Assert.Same(
            firstPackageService,
            secondPackageService);
    }

    /// <summary>
    /// Verifies that the expected concrete Infrastructure implementations
    /// are exposed through their application-facing document contracts.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersExpectedConcreteImplementations()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        IDocumentRepository documentRepository =
            serviceProvider.GetRequiredService<IDocumentRepository>();

        IDocumentProcessingStore documentProcessingStore =
            serviceProvider.GetRequiredService<IDocumentProcessingStore>();

        IDocumentReader documentReader =
            serviceProvider.GetRequiredService<IDocumentReader>();

        // Assert
        Assert.IsType<SqliteDocumentRepository>(
            documentRepository);

        Assert.IsType<SqliteDocumentProcessingStore>(
            documentProcessingStore);

        Assert.IsType<EncryptedDocumentReader>(
            documentReader);
    }

    /// <summary>
    /// Verifies that database-encryption key retrieval is exposed through
    /// the session-authorized adapter and uses the shared application
    /// security-session singleton.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersSessionAuthorizedDatabaseKeyRetrieval()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        IDatabaseEncryptionKeyService retrievalService =
            serviceProvider.GetRequiredService<IDatabaseEncryptionKeyService>();

        IDatabaseEncryptionKeyService secondRetrievalService =
            serviceProvider.GetRequiredService<IDatabaseEncryptionKeyService>();

        IApplicationSecuritySession firstSecuritySession =
            serviceProvider.GetRequiredService<IApplicationSecuritySession>();

        IApplicationSecuritySession secondSecuritySession =
            serviceProvider.GetRequiredService<IApplicationSecuritySession>();

        // Assert
        Assert.IsType<SessionAuthorizedDatabaseEncryptionKeyService>(
            retrievalService);

        Assert.Same(
            retrievalService,
            secondRetrievalService);

        Assert.Same(
            firstSecuritySession,
            secondSecuritySession);
    }

    /// <summary>
    /// Verifies that document-key retrieval is session-authorized while
    /// document-key provisioning remains a separate capability.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersSessionAuthorizedMasterKeyRetrievalAndIsolatedProvisioning()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        IEncryptionKeyService retrievalService =
            serviceProvider.GetRequiredService<IEncryptionKeyService>();

        IEncryptionKeyProvisioningService provisioningService =
            serviceProvider.GetRequiredService<IEncryptionKeyProvisioningService>();

        IEncryptionKeyService secondRetrievalService =
            serviceProvider.GetRequiredService<IEncryptionKeyService>();

        IEncryptionKeyProvisioningService secondProvisioningService =
            serviceProvider.GetRequiredService<IEncryptionKeyProvisioningService>();

        // Assert
        Assert.IsType<SessionAuthorizedEncryptionKeyService>(
            retrievalService);

        Assert.IsType<WindowsEncryptionKeyProvisioningService>(
            provisioningService);

        Assert.NotSame(
            retrievalService,
            provisioningService);

        // Provisioning must not implicitly grant strict retrieval access.
        Assert.False(
            provisioningService is IEncryptionKeyService);

        Assert.Same(
            retrievalService,
            secondRetrievalService);

        Assert.Same(
            provisioningService,
            secondProvisioningService);
    }

    /// <summary>
    /// Verifies that database-key retrieval and provisioning are registered
    /// as isolated capabilities with their expected implementations.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersDatabaseRetrievalAndProvisioningAsIsolatedCapabilities()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        IDatabaseEncryptionKeyService retrievalService =
            serviceProvider.GetRequiredService<IDatabaseEncryptionKeyService>();

        IDatabaseEncryptionKeyProvisioningService provisioningService =
            serviceProvider.GetRequiredService<IDatabaseEncryptionKeyProvisioningService>();

        IDatabaseEncryptionKeyService secondRetrievalService =
            serviceProvider.GetRequiredService<IDatabaseEncryptionKeyService>();

        IDatabaseEncryptionKeyProvisioningService secondProvisioningService =
            serviceProvider.GetRequiredService<IDatabaseEncryptionKeyProvisioningService>();

        // Assert
        Assert.IsType<SessionAuthorizedDatabaseEncryptionKeyService>(
            retrievalService);

        Assert.IsType<WindowsDatabaseEncryptionKeyProvisioningService>(
            provisioningService);

        Assert.NotSame(
            retrievalService,
            provisioningService);

        // Database-key provisioning must not expose the retrieval interface.
        Assert.False(
            provisioningService is IDatabaseEncryptionKeyService);

        Assert.Same(
            retrievalService,
            secondRetrievalService);

        Assert.Same(
            provisioningService,
            secondProvisioningService);
    }

    /// <summary>
    /// Verifies that the raw Windows document and database key services
    /// are not independently resolvable from the production container.
    /// </summary>
    [Fact]
    public void AddInfrastructure_DoesNotRegisterRawWindowsKeyServices()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act / Assert
        Assert.Throws<InvalidOperationException>(
            () => serviceProvider.GetRequiredService<WindowsEncryptionKeyService>());

        Assert.Throws<InvalidOperationException>(
            () => serviceProvider.GetRequiredService<WindowsDatabaseEncryptionKeyService>());
    }

    /// <summary>
    /// Verifies that vault-key recovery resolves through the
    /// session-authorized adapter and is registered as a singleton.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersSessionAuthorizedVaultKeyRecoveryAsSingleton()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        IVaultKeyRecoveryService firstRecoveryService =
            serviceProvider.GetRequiredService<IVaultKeyRecoveryService>();

        IVaultKeyRecoveryService secondRecoveryService =
            serviceProvider.GetRequiredService<IVaultKeyRecoveryService>();

        IApplicationSecuritySession firstSecuritySession =
            serviceProvider.GetRequiredService<IApplicationSecuritySession>();

        IApplicationSecuritySession secondSecuritySession =
            serviceProvider.GetRequiredService<IApplicationSecuritySession>();

        // Assert
        Assert.IsType<SessionAuthorizedVaultKeyRecoveryService>(
            firstRecoveryService);

        Assert.Same(
            firstRecoveryService,
            secondRecoveryService);

        Assert.Same(
            firstSecuritySession,
            secondSecuritySession);

        // Recovery must not imply either key-provisioning capability.
        Assert.False(
            firstRecoveryService is IEncryptionKeyProvisioningService);

        Assert.False(
            firstRecoveryService is IDatabaseEncryptionKeyProvisioningService);
    }

    /// <summary>
    /// Verifies that the raw Windows vault-key recovery implementation
    /// cannot be resolved directly from the production dependency
    /// injection container.
    /// </summary>
    [Fact]
    public void AddInfrastructure_DoesNotRegisterRawWindowsVaultKeyRecoveryService()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act / Assert
        Assert.Throws<InvalidOperationException>(
            () => serviceProvider.GetRequiredService<WindowsVaultKeyRecoveryService>());

        // The application-facing, session-authorized contract remains available.
        Assert.NotNull(
            serviceProvider.GetRequiredService<IVaultKeyRecoveryService>());
    }

    /// <summary>
    /// Verifies that candidate database initialization and restore candidate
    /// staging are registered as singletons, and that the concrete encrypted
    /// context factory is shared with the standard factory contract.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersCandidateRestoreStagingServicesAsSingletons()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        CandidateVaultDatabaseInitializer firstInitializer =
            serviceProvider.GetRequiredService<CandidateVaultDatabaseInitializer>();

        CandidateVaultDatabaseInitializer secondInitializer =
            serviceProvider.GetRequiredService<CandidateVaultDatabaseInitializer>();

        EncryptedDeskVaultDbContextFactory concreteFactory =
            serviceProvider.GetRequiredService<EncryptedDeskVaultDbContextFactory>();

        IDbContextFactory<DeskVaultDbContext> contextFactory =
            serviceProvider.GetRequiredService<IDbContextFactory<DeskVaultDbContext>>();

        VaultRestoreCandidateStager firstStager =
            serviceProvider.GetRequiredService<VaultRestoreCandidateStager>();

        VaultRestoreCandidateStager secondStager =
            serviceProvider.GetRequiredService<VaultRestoreCandidateStager>();

        VaultRestoreJournalStore firstJournalStore =
        serviceProvider.GetRequiredService<VaultRestoreJournalStore>();

        VaultRestoreJournalStore secondJournalStore =
            serviceProvider.GetRequiredService<VaultRestoreJournalStore>();

        // Assert
        Assert.Same(
            firstInitializer,
            secondInitializer);

        Assert.Same(
            concreteFactory,
            contextFactory);

        Assert.Same(
            firstStager,
            secondStager);

        Assert.Same(
            firstJournalStore,
            secondJournalStore);
    }

    /// <summary>
    /// Verifies that document-key and database-key retrieval are denied
    /// for every application security-session state that does not grant
    /// protected vault access.
    /// </summary>
    /// <param name="state">
    /// The non-authorized application security-session state to test.
    /// </param>
    [Theory]
    [InlineData(ApplicationSecuritySessionState.Unauthenticated)]
    [InlineData(ApplicationSecuritySessionState.Authenticating)]
    [InlineData(ApplicationSecuritySessionState.Locked)]
    [InlineData(ApplicationSecuritySessionState.Unavailable)]
    public async Task AddInfrastructure_DeniesDocumentAndDatabaseKeyRetrievalForEveryNonAuthorizedState(
        ApplicationSecuritySessionState state)
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        IApplicationSecuritySession securitySession =
            serviceProvider.GetRequiredService<IApplicationSecuritySession>();

        SetSessionState(
            securitySession,
            state);

        Assert.Equal(
            state,
            securitySession.CurrentSnapshot.State);

        // Act / Assert
        await AssertBothKeyRetrievalInterfacesDeniedAsync(
            serviceProvider);
    }

    /// <summary>
    /// Verifies that failed, cancelled or unavailable authentication
    /// outcomes do not grant document-key or database-key retrieval
    /// after initial authentication or an attempted unlock.
    /// </summary>
    /// <param name="beginFromLockedState">
    /// Whether authentication starts after the session has been locked.
    /// </param>
    /// <param name="outcome">
    /// The authentication outcome being applied.
    /// </param>
    /// <param name="expectedState">
    /// The session state expected after the outcome is applied.
    /// </param>
    [Theory]
    [InlineData(
        false,
        ApplicationAuthenticationOutcome.Failed,
        ApplicationSecuritySessionState.Unauthenticated)]
    [InlineData(
        false,
        ApplicationAuthenticationOutcome.Cancelled,
        ApplicationSecuritySessionState.Unauthenticated)]
    [InlineData(
        false,
        ApplicationAuthenticationOutcome.Unavailable,
        ApplicationSecuritySessionState.Unavailable)]
    [InlineData(
        true,
        ApplicationAuthenticationOutcome.Failed,
        ApplicationSecuritySessionState.Locked)]
    [InlineData(
        true,
        ApplicationAuthenticationOutcome.Cancelled,
        ApplicationSecuritySessionState.Locked)]
    [InlineData(
        true,
        ApplicationAuthenticationOutcome.Unavailable,
        ApplicationSecuritySessionState.Unavailable)]
    /// <summary>
    /// Verifies that document and database key retrieval remain denied when
    /// authentication or unlock does not complete successfully.
    /// </summary>
    /// <param name="beginFromLockedState">Whether the scenario begins from a previously locked session.</param>
    /// <param name="outcome">The authentication outcome applied to the session.</param>
    /// <param name="expectedState">The expected security-session state after the outcome is processed.</param>
    public async Task AddInfrastructure_DeniesDocumentAndDatabaseKeyRetrievalAfterUnsuccessfulAuthenticationOrUnlock(
        bool beginFromLockedState,
        ApplicationAuthenticationOutcome outcome,
        ApplicationSecuritySessionState expectedState)
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        IApplicationSecuritySession securitySession =
            serviceProvider.GetRequiredService<IApplicationSecuritySession>();

        if (beginFromLockedState)
        {
            CompleteSuccessfulAuthentication(
                securitySession);

            securitySession.Lock();
        }

        ApplicationSecuritySessionAttempt attempt =
            securitySession.BeginAuthentication();

        // Act
        bool accepted =
            securitySession.TryCompleteAuthentication(
                attempt,
                outcome);

        // Assert
        Assert.True(accepted);

        Assert.Equal(
            expectedState,
            securitySession.CurrentSnapshot.State);

        await AssertBothKeyRetrievalInterfacesDeniedAsync(
            serviceProvider);
    }

    /// <summary>
    /// Verifies that the document-key and database-key contracts expose
    /// retrieval and provisioning as distinct interfaces with their
    /// intended public operations.
    /// </summary>
    [Fact]
    public void KeyContracts_ExposeRetrievalAndProvisioningAsSeparateCapabilities()
    {
        // Arrange
        MethodInfo documentKeyRetrievalMethod =
            Assert.Single(
                typeof(IEncryptionKeyService).GetMethods());

        MethodInfo databaseKeyRetrievalMethod =
            Assert.Single(
                typeof(IDatabaseEncryptionKeyService).GetMethods());

        MethodInfo documentKeyProvisioningMethod =
            Assert.Single(
                typeof(IEncryptionKeyProvisioningService).GetMethods());

        MethodInfo databaseKeyProvisioningMethod =
            Assert.Single(
                typeof(IDatabaseEncryptionKeyProvisioningService).GetMethods());

        // Assert
        Assert.Equal(
            nameof(IEncryptionKeyService.GetKeyAsync),
            documentKeyRetrievalMethod.Name);

        Assert.Equal(
            nameof(IDatabaseEncryptionKeyService.GetKeyAsync),
            databaseKeyRetrievalMethod.Name);

        Assert.Equal(
            nameof(IEncryptionKeyProvisioningService.GetOrCreateKeyAsync),
            documentKeyProvisioningMethod.Name);

        Assert.Equal(
            nameof(IDatabaseEncryptionKeyProvisioningService.GetOrCreateKeyAsync),
            databaseKeyProvisioningMethod.Name);

        // Provisioning interfaces must not inherit retrieval capabilities.
        Assert.Empty(
            typeof(IEncryptionKeyProvisioningService).GetInterfaces());

        Assert.Empty(
            typeof(IDatabaseEncryptionKeyProvisioningService).GetInterfaces());
    }

    /// <summary>
    /// Verifies that the Windows Hello authentication provider and its
    /// platform API are registered as shared singleton services.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersWindowsHelloAuthenticationProviderAndPlatformApiAsSingletons()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        IApplicationAuthenticationProvider firstProvider =
            serviceProvider.GetRequiredService<IApplicationAuthenticationProvider>();

        IApplicationAuthenticationProvider secondProvider =
            serviceProvider.GetRequiredService<IApplicationAuthenticationProvider>();

        IWindowsHelloPlatformApi firstPlatformApi =
            serviceProvider.GetRequiredService<IWindowsHelloPlatformApi>();

        IWindowsHelloPlatformApi secondPlatformApi =
            serviceProvider.GetRequiredService<IWindowsHelloPlatformApi>();

        // Assert
        Assert.IsType<WindowsHelloAuthenticationProvider>(
            firstProvider);

        Assert.Same(
            firstProvider,
            secondProvider);

        Assert.IsType<WindowsHelloPlatformApi>(
            firstPlatformApi);

        Assert.Same(
            firstPlatformApi,
            secondPlatformApi);
    }

    /// <summary>
    /// Moves the supplied application security session into the requested
    /// state using its public lifecycle operations.
    /// </summary>
    /// <param name="securitySession">
    /// The authoritative application security session to transition.
    /// </param>
    /// <param name="state">
    /// The target state to establish.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The requested state is not supported by this test helper.
    /// </exception>
    private static void SetSessionState(
        IApplicationSecuritySession securitySession,
        ApplicationSecuritySessionState state)
    {
        switch (state)
        {
            case ApplicationSecuritySessionState.Unauthenticated:
                return;

            case ApplicationSecuritySessionState.Authenticating:
                _ = securitySession.BeginAuthentication();
                return;

            case ApplicationSecuritySessionState.Authenticated:
                CompleteSuccessfulAuthentication(
                    securitySession);
                return;

            case ApplicationSecuritySessionState.Locked:
                CompleteSuccessfulAuthentication(
                    securitySession);

                securitySession.Lock();
                return;

            case ApplicationSecuritySessionState.Unavailable:
                securitySession.MarkUnavailable();
                return;

            default:
                throw new ArgumentOutOfRangeException(
                    nameof(state),
                    state,
                    "Unsupported application security-session state.");
        }
    }

    /// <summary>
    /// Completes an authentication attempt successfully and verifies
    /// that the authoritative session accepts the outcome.
    /// </summary>
    /// <param name="securitySession">
    /// The application security session to authenticate.
    /// </param>
    private static void CompleteSuccessfulAuthentication(
        IApplicationSecuritySession securitySession)
    {
        ApplicationSecuritySessionAttempt attempt =
            securitySession.BeginAuthentication();

        Assert.True(
            securitySession.TryCompleteAuthentication(
                attempt,
                ApplicationAuthenticationOutcome.Succeeded));
    }

    /// <summary>
    /// Verifies that both strict encryption-key retrieval capabilities
    /// reject access when the application security session is not
    /// authenticated.
    /// </summary>
    /// <param name="serviceProvider">
    /// The provider resolving the session-authorized retrieval services.
    /// </param>
    private static async Task AssertBothKeyRetrievalInterfacesDeniedAsync(
        IServiceProvider serviceProvider)
    {
        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => serviceProvider
                .GetRequiredService<IEncryptionKeyService>()
                .GetKeyAsync(TestContext.Current.CancellationToken));

        await Assert.ThrowsAsync<UnauthorizedAccessException>(
            () => serviceProvider
                .GetRequiredService<IDatabaseEncryptionKeyService>()
                .GetKeyAsync(TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that production composition registers one inert restore
    /// checkpoint instance without requiring test-specific configuration.
    /// </summary>
    [Fact]
    public void AddInfrastructure_RegistersDefaultVaultRestoreCheckpointAsSingleton()
    {
        // Arrange
        using ServiceProvider serviceProvider =
            CreateServiceProvider();

        // Act
        DeskVault.Infrastructure.Restore.IVaultRestoreCheckpoint firstCheckpoint =
            serviceProvider.GetRequiredService<
                DeskVault.Infrastructure.Restore.IVaultRestoreCheckpoint>();

        DeskVault.Infrastructure.Restore.IVaultRestoreCheckpoint secondCheckpoint =
            serviceProvider.GetRequiredService<
                DeskVault.Infrastructure.Restore.IVaultRestoreCheckpoint>();

        // Assert
        Assert.IsType<
            DeskVault.Infrastructure.Restore.NoOpVaultRestoreCheckpoint>(
                firstCheckpoint);

        Assert.Same(firstCheckpoint, secondCheckpoint);
    }

    /// <summary>
    /// Builds the same Application and Infrastructure registrations
    /// used by the production composition root.
    /// </summary>
    /// <returns>
    /// A service provider containing the configured production registrations.
    /// </returns>
    private static ServiceProvider CreateServiceProvider()
    {
        var services =
            new ServiceCollection();

        services.AddSingleton<IWindowsHelloWindowHandleProvider>(
            Mock.Of<IWindowsHelloWindowHandleProvider>());

        IConfiguration configuration =
            new ConfigurationBuilder()
                .Build();

        services.AddSingleton(new DocumentProcessingOptions());

        services.AddLogging();

        services.AddApplication();

        services.AddInfrastructure(
            configuration);

        return services.BuildServiceProvider();
    }
}
