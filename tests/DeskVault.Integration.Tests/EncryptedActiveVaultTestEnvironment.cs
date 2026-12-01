using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Infrastructure;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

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

    /// <summary>
    /// Gets the isolated vault root shared by all providers in this environment.
    /// </summary>
    public string RootDirectory { get; }

    /// <summary>
    /// Creates a fresh isolated vault directory.
    /// </summary>
    public EncryptedActiveVaultTestEnvironment()
    {
        RootDirectory =
            Path.Combine(
                Path.GetTempPath(),
                TestRootDirectoryName,
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(
            RootDirectory);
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
    public async Task InitializeAsync(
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
    /// Disposes every independent provider before removing the shared vault.
    /// </summary>
    public async ValueTask DisposeAsync()
    {
        try
        {
            for (int index = _serviceProviders.Count - 1;
                 index >= 0;
                 index--)
            {
                await _serviceProviders[index].DisposeAsync();
            }
        }
        finally
        {
            if (Directory.Exists(RootDirectory))
            {
                Directory.Delete(
                    RootDirectory,
                    recursive: true);
            }
        }
    }
}
