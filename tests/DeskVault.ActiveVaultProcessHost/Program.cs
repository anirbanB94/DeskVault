using DeskVault.Application.Interfaces;
using DeskVault.Infrastructure;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace DeskVault.ActiveVaultProcessHost;

/// <summary>
/// Runs the production document-artifact coordinator in a separate
/// operating-system process for integration testing.
/// </summary>
internal static class Program
{
    private const string HoldCommand = "hold";
    private const int ArgumentCount = 6;
    private const int SignalPollingIntervalMilliseconds = 50;

    /// <summary>
    /// Acquires a production document-artifact lease and holds it until
    /// the integration test requests graceful release or terminates the process.
    /// </summary>
    /// <param name="args">
    /// Command, vault root, document ID, readiness marker,
    /// error marker, and release marker.
    /// </param>
    /// <returns>
    /// Zero when the lease is released normally, two for invalid arguments,
    /// or one when an operation fails.
    /// </returns>
    private static async Task<int> Main(string[] args)
    {
        if (args.Length != ArgumentCount ||
            !string.Equals(
                args[0],
                HoldCommand,
                StringComparison.Ordinal) ||
            !Guid.TryParseExact(
                args[2],
                "D",
                out Guid documentId) ||
            documentId == Guid.Empty)
        {
            return 2;
        }

        string vaultRoot = Path.GetFullPath(args[1]);
        string readyFilePath = Path.GetFullPath(args[3]);
        string errorFilePath = Path.GetFullPath(args[4]);
        string releaseFilePath = Path.GetFullPath(args[5]);

        try
        {
            var services = new ServiceCollection();

            // Override the optional default root before production
            // Infrastructure registration uses TryAddSingleton.
            services.AddSingleton(
                new DeskVaultDataPaths(vaultRoot));

            // Resolve the same coordinator registration used by DeskVault.
            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            await using ServiceProvider serviceProvider =
                services.BuildServiceProvider(
                    validateScopes: true);

            IDocumentArtifactCoordinator coordinator =
                serviceProvider.GetRequiredService<
                    IDocumentArtifactCoordinator>();

            // The lease remains alive until this process exits or the
            // parent test explicitly requests normal release.
            await using IAsyncDisposable lease =
                await coordinator.AcquireAsync(
                    documentId);

            // The marker is written only after production acquisition succeeds.
            await File.WriteAllTextAsync(
                readyFilePath,
                "ready");

            while (!File.Exists(releaseFilePath))
            {
                await Task.Delay(
                    SignalPollingIntervalMilliseconds);
            }

            return 0;
        }
        catch (Exception exception)
        {
            // Record only the failure type, never paths, exception messages,
            // document content, or sensitive information.
            try
            {
                await File.WriteAllTextAsync(
                    errorFilePath,
                    exception.GetType().Name);
            }
            catch (IOException)
            {
                // Preserve the original process failure.
            }
            catch (UnauthorizedAccessException)
            {
                // Preserve the original process failure.
            }

            return 1;
        }
    }
}
