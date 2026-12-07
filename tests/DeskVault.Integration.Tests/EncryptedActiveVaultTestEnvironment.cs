using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Infrastructure;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Services;
using DeskVault.Tests.ProcessHosting;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Runtime.ExceptionServices;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Creates independent production-composed service providers that share
/// one isolated encrypted DeskVault data root.
/// </summary>
/// <remarks>
/// Every provider receives its own application security session,
/// Infrastructure registrations, document coordinator and database
/// context factory. The data root is deliberately shared to reproduce
/// independent application instances accessing the same vault.
/// </remarks>
internal sealed class EncryptedActiveVaultTestEnvironment : IAsyncDisposable
{
    private const string TestRootDirectoryName =
        "DeskVaultEncryptedActiveVaultIntegrationTests";

    private readonly List<ServiceProvider> _serviceProviders = [];
    private readonly TemporaryTestWorkspace _workspace;

    /// <summary>
    /// Gets the isolated vault root shared by all providers in this environment.
    /// </summary>
    public string RootDirectory { get; }

    /// <summary>
    /// Creates a fresh isolated vault directory owned by a bounded test workspace.
    /// </summary>
    public EncryptedActiveVaultTestEnvironment()
    {
        _workspace = TemporaryTestWorkspace.Create(
            TestRootDirectoryName);

        RootDirectory = _workspace.RootDirectory;
    }

    /// <summary>
    /// Builds a new production-composed provider for the shared vault.
    /// </summary>
    /// <param name="configureServices">
    /// An optional test-only service replacement applied after production
    /// Application and Infrastructure registrations.
    /// </param>
    /// <returns>
    /// An independently authenticated service provider.
    /// </returns>
    public ServiceProvider CreateServiceProvider(
        Action<IServiceCollection>? configureServices = null)
    {
        var services =
            new ServiceCollection();

        services.AddLogging();

        services.AddSingleton(
            new DeskVaultDataPaths(
                RootDirectory));

        services.AddSingleton(
            new DocumentProcessingOptions());

        services.AddApplication();

        services.AddInfrastructure(
            new ConfigurationBuilder().Build());

        // Decorators are restricted to deterministic test observation.
        // Their inner implementations remain the production services.
        configureServices?.Invoke(
            services);

        ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        try
        {
            AuthenticateSession(
                serviceProvider.GetRequiredService<
                    IApplicationSecuritySession>());

            _serviceProviders.Add(
                serviceProvider);

            return serviceProvider;
        }
        catch
        {
            serviceProvider.Dispose();

            throw;
        }
    }

    /// <summary>
    /// Initializes the shared encrypted vault through the supplied
    /// provider's production initialization service.
    /// </summary>
    /// <param name="serviceProvider">
    /// The provider whose initialization lifecycle should be exercised.
    /// </param>
    /// <param name="cancellationToken">
    /// A token used to cancel initialization.
    /// </param>
    public static async Task InitializeAsync(
        ServiceProvider serviceProvider,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(
            serviceProvider);

        DatabaseInitializer initializer =
            serviceProvider.GetRequiredService<
                DatabaseInitializer>();

        await initializer.InitializeAsync(
            cancellationToken);
    }

    /// <summary>
    /// Completes the provider's application security session before
    /// database initialization or protected document-key retrieval.
    /// </summary>
    private static void AuthenticateSession(
        IApplicationSecuritySession securitySession)
    {
        ApplicationSecuritySessionAttempt attempt =
            securitySession.BeginAuthentication();

        if (!securitySession.TryCompleteAuthentication(
                attempt,
                ApplicationAuthenticationOutcome.Succeeded))
        {
            throw new InvalidOperationException(
                "The integration-test application security session could not be authenticated.");
        }
    }

    /// <summary>
    /// Registers a process host that may access this environment's encrypted
    /// vault as a prerequisite of deleting the environment workspace.
    /// </summary>
    public void RegisterProcessHostCleanup(
        ProcessHostClient processHost)
    {
        ArgumentNullException.ThrowIfNull(processHost);

        processHost.RegisterWorkspaceCleanupPrerequisite(
            _workspace);
    }

    /// <summary>
    /// Disposes every independent provider before removing the shared vault.
    /// Both provider-disposal and workspace-cleanup failures are retained.
    /// </summary>
    public ValueTask DisposeAsync()
    {
        return new ValueTask(
            TestCleanupExecutor.ExecuteAsync(
                DisposeServiceProvidersAsync,
                () => _workspace.DisposeAsync().AsTask()));
    }

    /// <summary>
    /// Attempts asynchronous disposal of every provider in reverse creation order.
    /// </summary>
    private async Task DisposeServiceProvidersAsync()
    {
        List<Exception> disposalFailures = [];

        // Later-created application instances are disposed before earlier ones.
        for (int index = _serviceProviders.Count - 1;
             index >= 0;
             index--)
        {
            try
            {
                await _serviceProviders[index].DisposeAsync();
            }
            catch (Exception exception)
            {
                // A provider failure must not prevent remaining providers from closing.
                disposalFailures.Add(exception);
            }
        }

        _serviceProviders.Clear();

        if (disposalFailures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(
                disposalFailures[0]).Throw();
        }

        if (disposalFailures.Count > 1)
        {
            throw new AggregateException(
                "Multiple integration-test service providers failed during disposal.",
                disposalFailures);
        }
    }
}
