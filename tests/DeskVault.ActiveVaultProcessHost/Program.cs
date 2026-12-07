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
    private const string ReadySignal = "READY";
    private const string ReleaseCommand = "RELEASE";

    private const int ProtocolArgumentCount = 3;

    /// <summary>
    /// Dispatches a process-host operation using the standard-stream protocol.
    /// </summary>
    /// <param name="args">Command-specific process-host arguments.</param>
    /// <returns>
    /// Zero for successful completion, two for invalid arguments,
    /// or one when the requested operation fails.
    /// </returns>
    private static async Task<int> Main(string[] args)
    {
        if (args.Length != ProtocolArgumentCount)
        {
            await WriteProtocolErrorAsync(
                "arguments",
                "InvalidArgumentCount").ConfigureAwait(false);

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

            _ => await InvalidCommandAsync().ConfigureAwait(false)
        };
    }
    /// <summary>
    /// Reports an unknown process-host command without exposing command-line data.
    /// </summary>
    private static async Task<int> InvalidCommandAsync()
    {
        await WriteProtocolErrorAsync(
            "arguments",
            "UnknownCommand").ConfigureAwait(false);

        return 2;
    }

    /// <summary>
    /// Acquires a production document-artifact lease and holds it until
    /// the parent test requests graceful release or terminates the process.
    /// </summary>
    /// <param name="args">The command, vault root, and document ID.</param>
    private static async Task<int> HoldDocumentArtifactLeaseAsync(
        string[] args)
    {

        if (!Guid.TryParseExact(
                args[2],
                "D",
                out Guid documentId) ||
            documentId == Guid.Empty)
        {
            await WriteProtocolErrorAsync(
                "hold.arguments",
                "InvalidDocumentId").ConfigureAwait(false);

            return 2;
        }

        try
        {
            string vaultRoot = Path.GetFullPath(args[1]);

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

            // The operating-system handle remains owned until the parent
            // explicitly releases this process or terminates it.
            await using IAsyncDisposable lease =
                await coordinator.AcquireAsync(
                    documentId).ConfigureAwait(false);

            bool released =
                await SignalReadyAndWaitForReleaseAsync(
                    "hold").ConfigureAwait(false);

            return released ? 0 : 1;
        }
        catch (Exception exception)
        {
            await WriteProtocolErrorAsync(
                "hold.acquire",
                exception.GetType().Name).ConfigureAwait(false);

            return 1;
        }
    }

    /// <summary>
    /// Runs the production backup workflow and pauses after the document
    /// encryption key has been retrieved during manifest creation.
    /// </summary>
    /// <param name="args">The command, vault root, and destination directory.</param>
    /// <remarks>
    /// The pause occurs after the encrypted database snapshot and all required
    /// encrypted document artifacts have been captured. It occurs before the
    /// manifest factory can finish capturing protected key components or
    /// publishing the completed backup.
    /// </remarks>
    private static async Task<int> HoldVaultBackupAtManifestCreationAsync(
        string[] args)
    {

        try
        {
            string vaultRoot = Path.GetFullPath(args[1]);
            string destinationDirectory = Path.GetFullPath(args[2]);

            var services = new ServiceCollection();

            services.AddLogging();

            services.AddSingleton(
                new DeskVaultDataPaths(vaultRoot));

            services.AddSingleton(
                new DocumentProcessingOptions());

            services.AddApplication();

            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            // Preserve the actual production registration and wrap its factory.
            // The wrapper delegates strict retrieval before introducing the test pause.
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
                        productionService);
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
                // A result without the pause means the expected manifest
                // creation boundary was not reached.
                await WriteProtocolErrorAsync(
                    "backup.create",
                    result.Status.ToString()).ConfigureAwait(false);

                return 1;
            }

            return 0;
        }
        catch (Exception exception)
        {
            await WriteProtocolErrorAsync(
                "backup.create",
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
    /// Announces readiness over stdout and accepts exactly one graceful-release
    /// command over stdin. stdout remains reserved for protocol messages.
    /// </summary>
    private static async Task<bool> SignalReadyAndWaitForReleaseAsync(
        string operationStage,
        CancellationToken cancellationToken = default)
    {
        await Console.Out.WriteLineAsync(
            ReadySignal).ConfigureAwait(false);
        await Console.Out.FlushAsync(cancellationToken).ConfigureAwait(false);

        string? command =
            await Console.In.ReadLineAsync(cancellationToken).ConfigureAwait(false);

        if (string.Equals(
                command,
                ReleaseCommand,
                StringComparison.Ordinal))
        {
            return true;
        }

        await WriteProtocolErrorAsync(
            $"{operationStage}.release",
            command is null
                ? "InputClosed"
                : "InvalidReleaseCommand").ConfigureAwait(false);

        return false;
    }

    /// <summary>
    /// Reports a bounded, non-sensitive process-host failure on stderr.
    /// Exception messages and filesystem paths are intentionally excluded.
    /// </summary>
    private static async Task WriteProtocolErrorAsync(
        string stage,
        string failureCategory)
    {
        await Console.Error.WriteLineAsync(
            $"ERROR {stage} {failureCategory}").ConfigureAwait(false);
        await Console.Error.FlushAsync().ConfigureAwait(false);
    }

    private sealed class ProcessPausingEncryptionKeyService :
        IEncryptionKeyService
    {
        private readonly IEncryptionKeyService _innerService;

        /// <summary>
        /// Initializes the process-only key retrieval decorator.
        /// </summary>
        public ProcessPausingEncryptionKeyService(
            IEncryptionKeyService innerService)
        {
            ArgumentNullException.ThrowIfNull(innerService);

            _innerService = innerService;
        }
        /// <summary>
        /// Retrieves the existing key through production, signals readiness
        /// at the manifest-creation boundary, and waits for parent release.
        /// </summary>
        public async Task<EncryptionKeyMaterial> GetKeyAsync(
            CancellationToken cancellationToken = default)
        {
            EncryptionKeyMaterial keyMaterial =
                await _innerService.GetKeyAsync(
                    cancellationToken).ConfigureAwait(false);

            try
            {
                bool released =
                    await SignalReadyAndWaitForReleaseAsync(
                        "backup.manifest",
                        cancellationToken).ConfigureAwait(false);

                if (!released)
                {
                    throw new InvalidOperationException(
                        "The process-host release protocol was not completed.");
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
