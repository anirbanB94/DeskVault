using DeskVault.Application.Interfaces;
using DeskVault.Infrastructure.Security.Authentication;
using DeskVault.Infrastructure.Services;
using DeskVault.UI.Hosting;
using DeskVault.UI.Rendering;
using DeskVault.UI.Rendering.HtmlDocumentRendering;
using DeskVault.UI.Services.Document;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Tests.Diagnostics;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace DeskVault.UI.Tests;

/// <summary>
/// Builds and owns a real DeskVault production host with isolated data paths
/// and deterministic substitutes only at permitted external boundaries.
/// </summary>
internal sealed class ProductionSecuritySessionTestHost : IAsyncDisposable
{
    /// <summary>
    /// Identifies the isolated root directory owned by this test host.
    /// </summary>
    private readonly string _rootDirectory;

    /// <summary>
    /// Coordinates startup, shutdown, and asynchronous disposal of the host.
    /// </summary>
    private readonly DeskVaultHostLifetime _hostLifetime;

    /// <summary>
    /// Tracks whether this test host has completed disposal.
    /// </summary>
    private bool _disposed;

    /// <summary>
    /// Initializes the wrapper around the isolated production host and its test-owned resources.
    /// </summary>
    /// <param name="rootDirectory">The temporary root directory owned by this host.</param>
    /// <param name="host">The real production-composition host.</param>
    /// <param name="dataPaths">The isolated application data paths.</param>
    /// <param name="workstationEventSource">The controlled workstation security event source.</param>
    /// <param name="windowsHelloPlatformApi">The controlled Windows Hello platform boundary.</param>
    /// <param name="windowHandleProvider">The controlled Windows Hello window-handle boundary.</param>
    private ProductionSecuritySessionTestHost(
        string rootDirectory,
        IHost host,
        DeskVaultDataPaths dataPaths,
        ControlledWorkstationSecurityEventSource workstationEventSource,
        ControlledWindowsHelloPlatformApi windowsHelloPlatformApi,
        ControlledWindowsHelloWindowHandleProvider windowHandleProvider)
    {
        _rootDirectory = rootDirectory;

        Host = host;
        _hostLifetime = new DeskVaultHostLifetime(host);

        DataPaths = dataPaths;
        WorkstationEventSource = workstationEventSource;
        WindowsHelloPlatformApi = windowsHelloPlatformApi;
        WindowHandleProvider = windowHandleProvider;
    }

    /// <summary>
    /// Gets the real production-composition host.
    /// </summary>
    public IHost Host { get; }

    /// <summary>
    /// Gets the service provider created by the production host.
    /// </summary>
    public IServiceProvider Services =>
        Host.Services;

    /// <summary>
    /// Gets the isolated filesystem paths used by the test host.
    /// </summary>
    public DeskVaultDataPaths DataPaths { get; }

    /// <summary>
    /// Gets the controlled workstation security event source.
    /// </summary>
    public ControlledWorkstationSecurityEventSource WorkstationEventSource { get; }

    /// <summary>
    /// Gets the controlled Windows Hello platform API.
    /// </summary>
    public ControlledWindowsHelloPlatformApi WindowsHelloPlatformApi { get; }

    /// <summary>
    /// Gets the controlled Windows Hello window-handle provider.
    /// </summary>
    public ControlledWindowsHelloWindowHandleProvider WindowHandleProvider { get; }

    /// <summary>
    /// Creates the real production composition with isolated data paths and
    /// deterministic substitutes at explicitly permitted external boundaries.
    /// </summary>
    /// <param name="timeProvider">An optional test-controlled time provider.</param>
    /// <param name="configurationOverrides">Optional application configuration overrides.</param>
    /// <param name="temporaryDocumentArtifactStore">An optional test-owned temporary artifact store.</param>
    /// <param name="externalDocumentLauncher">An optional test-controlled external document launcher.</param>
    /// <param name="htmlPreviewProfileSessionFactory">An optional test-owned WebView2 profile-session factory.</param>
    /// <param name="uiPerformancePhaseDiagnostics">
    /// An optional recorder used to measure the actual production HTML renderer call.
    /// When supplied, only the renderer resolver is decorated; production renderer
    /// registrations and selection behavior are retained.
    /// </param>
    /// <returns>The isolated production-composition test host.</returns>
    public static ProductionSecuritySessionTestHost Create(
        TimeProvider? timeProvider = null,
        IReadOnlyDictionary<string, string?>? configurationOverrides = null,
        TemporaryDocumentArtifactStore? temporaryDocumentArtifactStore = null,
        IExternalDocumentLauncher? externalDocumentLauncher = null,
        IHtmlDocumentWebView2ProfileSessionFactory? htmlPreviewProfileSessionFactory = null,
        UiPerformancePhaseDiagnostics? uiPerformancePhaseDiagnostics = null)
    {
        string rootDirectory = Path.Combine(
            Path.GetTempPath(),
            "DeskVaultTests",
            Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(rootDirectory);

        try
        {
            File.WriteAllText(
                Path.Combine(rootDirectory, "appsettings.json"),
                "{}");

            var dataPaths = new DeskVaultDataPaths(
                Path.Combine(rootDirectory, "vault"));

            var workstationEventSource =
                new ControlledWorkstationSecurityEventSource();

            var windowsHelloPlatformApi =
                new ControlledWindowsHelloPlatformApi();

            var windowHandleProvider =
                new ControlledWindowsHelloWindowHandleProvider();

            IHost host = HostConfigurator.BuildForTesting(
                rootDirectory,
                services =>
                {
                    // Replace only nondeterministic operating-system
                    // boundaries. Application, Infrastructure and UI
                    // production registrations remain in place.
                    services.RemoveAll<IWorkstationSecurityEventSource>();

                    services.AddSingleton<IWorkstationSecurityEventSource>(
                        workstationEventSource);

                    services.RemoveAll<IWindowsHelloPlatformApi>();

                    services.AddSingleton<IWindowsHelloPlatformApi>(
                        windowsHelloPlatformApi);

                    services.RemoveAll<IWindowsHelloWindowHandleProvider>();

                    services.AddSingleton<IWindowsHelloWindowHandleProvider>(
                        windowHandleProvider);

                    services.RemoveAll<DeskVaultDataPaths>();

                    services.AddSingleton(dataPaths);

                    if (temporaryDocumentArtifactStore is not null)
                    {
                        services.RemoveAll<TemporaryDocumentArtifactStore>();

                        services.AddSingleton(
                            temporaryDocumentArtifactStore);
                    }

                    if (externalDocumentLauncher is not null)
                    {
                        services.RemoveAll<IExternalDocumentLauncher>();

                        services.AddSingleton(
                            externalDocumentLauncher);
                    }

                    if (htmlPreviewProfileSessionFactory is not null)
                    {
                        services.RemoveAll<IHtmlDocumentWebView2ProfileSessionFactory>();

                        services.AddSingleton(
                            htmlPreviewProfileSessionFactory);
                    }

                    if (uiPerformancePhaseDiagnostics is not null)
                    {
                        // Preserve the registered production renderer instances
                        // and selection order. The test-only resolver decorates
                        // only the actual HTML renderer's RenderAsync call.
                        services.RemoveAll<IDocumentContentRendererResolver>();

                        services.AddTransient<IDocumentContentRendererResolver>(
                            provider =>
                                new MeasuredDocumentContentRendererResolver(
                                    provider.GetServices<IDocumentContentRenderer>(),
                                    uiPerformancePhaseDiagnostics));
                    }

                    if (timeProvider is not null)
                    {
                        services.RemoveAll<TimeProvider>();
                        services.AddSingleton(timeProvider);
                    }
                },
                configurationOverrides);

            return new ProductionSecuritySessionTestHost(
                rootDirectory,
                host,
                dataPaths,
                workstationEventSource,
                windowsHelloPlatformApi,
                windowHandleProvider);
        }
        catch
        {
            if (Directory.Exists(rootDirectory))
            {
                Directory.Delete(
                    rootDirectory,
                    recursive: true);
            }

            throw;
        }
    }

    /// <summary>
    /// Starts the production host through its lifecycle coordinator.
    /// </summary>
    /// <param name="cancellationToken">The token used to cancel startup.</param>
    /// <returns>A task representing host startup.</returns>
    /// <exception cref="ObjectDisposedException">The test host has already been disposed.</exception>
    public Task StartAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);

        return _hostLifetime.StartAsync(
            cancellationToken);
    }

    /// <summary>
    /// Stops the production host through its lifecycle coordinator.
    /// </summary>
    /// <param name="cancellationToken">The token used to cancel shutdown.</param>
    /// <returns>A task representing host shutdown.</returns>
    /// <exception cref="ObjectDisposedException">The test host has already been disposed.</exception>
    public Task StopAsync(
        CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(
            _disposed,
            this);

        return _hostLifetime.StopAsync(
            cancellationToken);
    }

    /// <summary>
    /// Disposes the production host and removes its isolated temporary root directory.
    /// </summary>
    /// <returns>A value task representing asynchronous disposal and cleanup.</returns>
    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }

        _disposed = true;

        try
        {
            await _hostLifetime.DisposeAsync();
        }
        finally
        {
            if (Directory.Exists(_rootDirectory))
            {
                Directory.Delete(
                    _rootDirectory,
                    recursive: true);
            }
        }
    }
}
