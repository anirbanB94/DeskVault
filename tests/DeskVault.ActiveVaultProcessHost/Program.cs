using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.VaultBackup.Commands.CreateVaultBackup;
using DeskVault.Infrastructure;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;

namespace DeskVault.ActiveVaultProcessHost;

/// <summary>
/// Runs production document-artifact coordination and vault-backup
/// operations in a separate operating-system process for integration testing.
/// </summary>
internal static class Program
{
    private const string HoldCommand = "hold";
    private const string BackupHoldCommand = "backup-hold";

    private const int ArgumentCount = 6;
    private const int SignalPollingIntervalMilliseconds = 50;

    /// <summary>
    /// Dispatches a process-host operation using its command-line arguments.
    /// </summary>
    /// <param name="args">
    /// Command-specific arguments supplied by the integration test.
    /// </param>
    /// <returns>
    /// Zero for successful completion, two for invalid arguments,
    /// or one when the requested operation fails.
    /// </returns>
    private static async Task<int> Main(string[] args)
    {
        if (args.Length != ArgumentCount)
        {
            return 2;
        }

        return args[0] switch
        {
            HoldCommand =>
                await HoldDocumentArtifactLeaseAsync(
                    args).ConfigureAwait(false),

            BackupHoldCommand =>
                await HoldVaultBackupAtManifestCreationAsync(
                    args).ConfigureAwait(false),

            _ => 2
        };
    }

    /// <summary>
    /// Acquires a production document-artifact lease and holds it until
    /// the integration test requests graceful release or terminates the process.
    /// </summary>
    /// <param name="args">
    /// Command, vault root, document ID, readiness marker,
    /// error marker, and release marker.
    /// </param>
    private static async Task<int> HoldDocumentArtifactLeaseAsync(
        string[] args)
    {
        if (!Guid.TryParseExact(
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
                    documentId).ConfigureAwait(false);

            await File.WriteAllTextAsync(
                readyFilePath,
                "ready").ConfigureAwait(false);

            while (!File.Exists(releaseFilePath))
            {
                await Task.Delay(
                    SignalPollingIntervalMilliseconds).ConfigureAwait(false);
            }

            return 0;
        }
        catch (Exception exception)
        {
            await TryWriteFailureMarkerAsync(
                errorFilePath,
                exception.GetType().Name).ConfigureAwait(false);

            return 1;
        }
    }

    /// <summary>
    /// Runs the production backup workflow and pauses after the document
    /// encryption key has been retrieved during manifest creation.
    /// </summary>
    /// <param name="args">
    /// Command, vault root, destination directory, readiness marker,
    /// error marker, and release marker.
    /// </param>
    /// <remarks>
    /// The pause occurs after the encrypted database snapshot and all
    /// required encrypted document artifacts have been captured. It occurs
    /// before the manifest factory can finish capturing protected key
    /// components or publishing the completed backup.
    /// </remarks>
    private static async Task<int> HoldVaultBackupAtManifestCreationAsync(
        string[] args)
    {
        string vaultRoot = Path.GetFullPath(args[1]);
        string destinationDirectory = Path.GetFullPath(args[2]);
        string readyFilePath = Path.GetFullPath(args[3]);
        string errorFilePath = Path.GetFullPath(args[4]);
        string releaseFilePath = Path.GetFullPath(args[5]);

        try
        {
            var services = new ServiceCollection();

            services.AddLogging();

            services.AddSingleton(
                new DeskVaultDataPaths(vaultRoot));

            services.AddSingleton(
                new DocumentProcessingOptions());

            services.AddApplication();

            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            // Preserve the actual production registration and wrap its
            // factory. The wrapper delegates strict retrieval to the
            // session-authorized service before introducing the test pause.
            ServiceDescriptor keyServiceDescriptor =
                services.LastOrDefault(
                    descriptor =>
                        descriptor.ServiceType ==
                        typeof(IEncryptionKeyService))
                ?? throw new InvalidOperationException(
                    "The production document-key retrieval registration was not found.");

            Func<IServiceProvider, object> originalKeyServiceFactory =
                keyServiceDescriptor.ImplementationFactory
                ?? throw new InvalidOperationException(
                    "The production document-key retrieval registration is not factory-backed.");

            services.Remove(keyServiceDescriptor);

            services.AddSingleton<IEncryptionKeyService>(
                serviceProvider =>
                {
                    IEncryptionKeyService productionService =
                        (IEncryptionKeyService)
                        originalKeyServiceFactory(serviceProvider);

                    return new ProcessPausingEncryptionKeyService(
                        productionService,
                        readyFilePath,
                        releaseFilePath);
                });

            await using ServiceProvider serviceProvider =
                services.BuildServiceProvider(
                    validateScopes: true);

            AuthenticateSession(
                serviceProvider.GetRequiredService<
                    IApplicationSecuritySession>());

            IVaultBackupService backupService =
                serviceProvider.GetRequiredService<
                    IVaultBackupService>();

            CreateVaultBackupResult result =
                await backupService.CreateAsync(
                    destinationDirectory).ConfigureAwait(false);

            if (result.Status != CreateVaultBackupResultStatus.Completed)
            {
                // Reaching a result without the pause means the test's
                // expected manifest-creation boundary was not reached.
                await TryWriteFailureMarkerAsync(
                    errorFilePath,
                    result.Status.ToString()).ConfigureAwait(false);

                return 1;
            }

            return 0;
        }
        catch (Exception exception)
        {
            await TryWriteFailureMarkerAsync(
                errorFilePath,
                exception.GetType().Name).ConfigureAwait(false);

            return 1;
        }
    }

    /// <summary>
    /// Completes an authenticated application-session transition so
    /// production session-authorized key retrieval can be exercised.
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
                "The process-host application security session could not be authenticated.");
        }
    }

    /// <summary>
    /// Writes a bounded failure marker without exposing exception messages
    /// or sensitive operation details.
    /// </summary>
    private static async Task TryWriteFailureMarkerAsync(
        string errorFilePath,
        string failureCategory)
    {
        try
        {
            await File.WriteAllTextAsync(
                errorFilePath,
                failureCategory).ConfigureAwait(false);
        }
        catch (IOException)
        {
            // Preserve the original process-host failure.
        }
        catch (UnauthorizedAccessException)
        {
            // Preserve the original process-host failure.
        }
    }

    /// <summary>
    /// Delegates strict key retrieval to production and pauses after the
    /// real key material has been returned to the backup manifest factory.
    /// </summary>
    private sealed class ProcessPausingEncryptionKeyService :
        IEncryptionKeyService
    {
        private readonly IEncryptionKeyService _innerService;
        private readonly string _readyFilePath;
        private readonly string _releaseFilePath;

        /// <summary>
        /// Initializes the process-only key retrieval decorator.
        /// </summary>
        public ProcessPausingEncryptionKeyService(
            IEncryptionKeyService innerService,
            string readyFilePath,
            string releaseFilePath)
        {
            ArgumentNullException.ThrowIfNull(innerService);
            ArgumentException.ThrowIfNullOrWhiteSpace(readyFilePath);
            ArgumentException.ThrowIfNullOrWhiteSpace(releaseFilePath);

            _innerService = innerService;
            _readyFilePath = readyFilePath;
            _releaseFilePath = releaseFilePath;
        }

        /// <summary>
        /// Retrieves the existing key through the production service,
        /// signals the parent process, and waits for the release marker.
        /// </summary>
        public async Task<EncryptionKeyMaterial> GetKeyAsync(
            CancellationToken cancellationToken = default)
        {
            EncryptionKeyMaterial keyMaterial =
                await _innerService.GetKeyAsync(
                    cancellationToken).ConfigureAwait(false);

            try
            {
                // The signal is written only after real strict retrieval
                // succeeds. At this point backup capture has reached manifest
                // creation but has not yet completed key-component publication.
                await File.WriteAllTextAsync(
                    _readyFilePath,
                    "ready",
                    cancellationToken).ConfigureAwait(false);

                while (!File.Exists(_releaseFilePath))
                {
                    await Task.Delay(
                        SignalPollingIntervalMilliseconds,
                        cancellationToken).ConfigureAwait(false);
                }

                return keyMaterial;
            }
            catch
            {
                // Ownership has not transferred to the manifest factory
                // until this method returns successfully.
                CryptographicOperations.ZeroMemory(
                    keyMaterial.KeyBytes);

                throw;
            }
        }
    }
}
