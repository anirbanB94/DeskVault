using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Infrastructure;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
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
    private const string BackupPackageWritingHoldCommand = "backup-package-writing-hold";
    private const string BackupPackagePublicationHoldCommand = "backup-package-publication-hold";
    private const string MaintenanceHoldCommand = "maintenance-hold";
    private const string RestoreHoldCommand = "restore-hold";
    private const string RestoreCheckpointHoldCommand = "restore-checkpoint-hold";
    private const string RollbackCheckpointHoldCommand = "restore-rollback-checkpoint-hold";
    private const string StartupRecoveryHoldCommand = "startup-recovery-hold";
    private const string StartupRecoveryCheckpointHoldCommand = "startup-recovery-checkpoint-hold";
    private const string ReadySignal = "READY";
    private const string ReleaseCommand = "RELEASE";

    private const int ProtocolArgumentCount = 3;
    private const int RestoreHoldArgumentCount = 4;
    private const int RestoreCheckpointHoldArgumentCount = 7;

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
        int expectedArgumentCount =
            args.Length == 0
                ? ProtocolArgumentCount
                : args[0] switch
                {
                    RestoreHoldCommand => RestoreHoldArgumentCount,
                    RestoreCheckpointHoldCommand or RollbackCheckpointHoldCommand => RestoreCheckpointHoldArgumentCount,
                    _ => ProtocolArgumentCount
                };

        if (args.Length != expectedArgumentCount)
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

            BackupPackageWritingHoldCommand =>
                await HoldVaultBackupPackageAtCheckpointAsync(
                    args,
                    pauseAtPublicationBoundary: false).ConfigureAwait(false),

            BackupPackagePublicationHoldCommand =>
                await HoldVaultBackupPackageAtCheckpointAsync(
                    args,
                    pauseAtPublicationBoundary: true).ConfigureAwait(false),

            MaintenanceHoldCommand =>
                await HoldVaultMaintenanceLeaseAsync(
                    args).ConfigureAwait(false),

            RestoreHoldCommand =>
                await HoldVaultRestoreAtPostPromotionVerificationAsync(
                    args).ConfigureAwait(false),

            RestoreCheckpointHoldCommand =>
                await HoldVaultRestoreAtCheckpointAsync(
                    args,
                    failPostPromotionVerification: false).ConfigureAwait(false),

            RollbackCheckpointHoldCommand =>
                await HoldVaultRestoreAtCheckpointAsync(
                    args,
                    failPostPromotionVerification: true).ConfigureAwait(false),

            StartupRecoveryHoldCommand =>
                await HoldStartupRecoveryAdmissionAsync(
                    args).ConfigureAwait(false),

            StartupRecoveryCheckpointHoldCommand =>
                await HoldStartupRecoveryAtCheckpointAsync(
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
                    var productionService =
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
    /// Runs the production single-file package workflow and pauses at either
    /// the package-writing checkpoint or the final pre-publication boundary.
    /// </summary>
    /// <param name="args">The command, isolated vault root and selected package path.</param>
    /// <param name="pauseAtPublicationBoundary">
    /// True to pause after package read-back validation immediately before the final move;
    /// false to pause after the encrypted descriptor and manifest have been written.
    /// </param>
    private static async Task<int> HoldVaultBackupPackageAtCheckpointAsync(
        string[] args,
        bool pauseAtPublicationBoundary)
    {
        try
        {
            string vaultRoot = Path.GetFullPath(args[1]);
            string destinationFilePath = Path.GetFullPath(args[2]);

            var services = new ServiceCollection();

            services.AddLogging();

            services.AddSingleton(
                new DeskVaultDataPaths(vaultRoot));

            services.AddSingleton(
                new DocumentProcessingOptions());

            services.AddApplication();

            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            await using ServiceProvider serviceProvider =
                services.BuildServiceProvider(
                    validateScopes: true);

            AuthenticateSession(
                serviceProvider.GetRequiredService<
                    IApplicationSecuritySession>());

            IVaultBackupPackageService packageService =
                serviceProvider.GetRequiredService<
                    IVaultBackupPackageService>();

            var progress =
                new ProcessPausingVaultBackupPackageProgress(
                    pauseAtPublicationBoundary);

            CreateVaultBackupPackageResult result =
                await packageService.CreatePackageAsync(
                    destinationFilePath,
                    CancellationToken.None,
                    progress).ConfigureAwait(false);

            if (result.Status != CreateVaultBackupPackageResultStatus.Completed)
            {
                await WriteProtocolErrorAsync(
                    "backup.package",
                    result.Status.ToString()).ConfigureAwait(false);

                return 1;
            }

            return 0;
        }
        catch (Exception exception)
        {
            await WriteProtocolErrorAsync(
                "backup.package",
                exception.GetType().Name).ConfigureAwait(false);

            return 1;
        }
    }

    /// <summary>
    /// Acquires and holds a production shared or exclusive vault-maintenance lease.
    /// </summary>
    /// <param name="args">The command, vault root, and lease mode.</param>
    private static async Task<int> HoldVaultMaintenanceLeaseAsync(
        string[] args)
    {
        string leaseMode = args[2];

        if (leaseMode is not ("shared" or "exclusive"))
        {
            await WriteProtocolErrorAsync(
                "maintenance.arguments",
                "InvalidLeaseMode").ConfigureAwait(false);

            return 2;
        }

        try
        {
            string vaultRoot = Path.GetFullPath(args[1]);

            var services = new ServiceCollection();

            services.AddSingleton(
                new DeskVaultDataPaths(vaultRoot));

            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            await using ServiceProvider serviceProvider =
                services.BuildServiceProvider(
                    validateScopes: true);

            IVaultMaintenanceCoordinator coordinator =
                serviceProvider.GetRequiredService<
                    IVaultMaintenanceCoordinator>();

            // Readiness is emitted only after the real production lease
            // has been acquired successfully.
            await using IAsyncDisposable lease = leaseMode switch
            {
                "shared" =>
                    await coordinator.AcquireSharedAsync()
                        .ConfigureAwait(false),

                "exclusive" =>
                    await coordinator.TryAcquireExclusiveAsync()
                        .ConfigureAwait(false)
                    ?? throw new InvalidOperationException(
                        "Exclusive vault maintenance ownership was not available."),

                _ => throw new ArgumentException(
                    "The vault-maintenance lease mode is unsupported.",
                    nameof(args))
            };

            bool released =
                await SignalReadyAndWaitForReleaseAsync(
                    "maintenance.acquire").ConfigureAwait(false);

            return released ? 0 : 1;
        }
        catch (Exception exception)
        {
            await WriteProtocolErrorAsync(
                "maintenance.acquire",
                exception.GetType().Name).ConfigureAwait(false);

            return 1;
        }
    }

    /// <summary>
    /// Runs the production restore workflow and pauses when the selected
    /// typed restore checkpoint is reached.
    /// </summary>
    /// <param name="args">
    /// The command, vault root, backup directory, requested backup identity,
    /// and checkpoint kind.
    /// </param>
    /// <param name="failPostPromotionVerification">
    /// When true, injects a process-only verification failure after promotion
    /// so production rollback can be interrupted at the requested checkpoint.
    /// </param>
    private static async Task<int> HoldVaultRestoreAtCheckpointAsync(
        string[] args,
        bool failPostPromotionVerification)
    {
        if (!Guid.TryParseExact(
                args[3],
                "D",
                out Guid requestedBackupId) ||
            requestedBackupId == Guid.Empty)
        {
            await WriteProtocolErrorAsync(
                "restore.arguments",
                "InvalidBackupId").ConfigureAwait(false);

            return 2;
        }

        if (!Enum.TryParse(
                args[4],
                ignoreCase: false,
                out VaultRestoreCheckpointKind checkpointKind) ||
            !Enum.IsDefined(checkpointKind))
        {
            await WriteProtocolErrorAsync(
                "restore.arguments",
                "InvalidCheckpointKind").ConfigureAwait(false);

            return 2;
        }

        VaultRestoreJournalPhase? targetJournalPhase = null;

        if (!string.IsNullOrWhiteSpace(args[5]))
        {
            if (!Enum.TryParse(
                    args[5],
                    ignoreCase: false,
                    out VaultRestoreJournalPhase parsedJournalPhase) ||
                !Enum.IsDefined(parsedJournalPhase))
            {
                await WriteProtocolErrorAsync(
                    "restore.arguments",
                    "InvalidJournalPhase").ConfigureAwait(false);

                return 2;
            }

            targetJournalPhase = parsedJournalPhase;
        }

        VaultRestoreCheckpointKind? failCheckpointKind = null;

        if (!string.IsNullOrWhiteSpace(args[6]))
        {
            if (!Enum.TryParse(
                    args[6],
                    ignoreCase: false,
                    out VaultRestoreCheckpointKind parsedFailureCheckpoint) ||
                !Enum.IsDefined(parsedFailureCheckpoint))
            {
                await WriteProtocolErrorAsync(
                    "restore.arguments",
                    "InvalidFailureCheckpointKind").ConfigureAwait(false);

                return 2;
            }

            failCheckpointKind = parsedFailureCheckpoint;
        }

        try
        {
            string vaultRoot = Path.GetFullPath(args[1]);
            string backupDirectory = Path.GetFullPath(args[2]);

            var services = new ServiceCollection();

            services.AddLogging();

            services.AddSingleton(
                new DeskVaultDataPaths(vaultRoot));

            services.AddSingleton(
                new DocumentProcessingOptions());

            services.AddApplication();

            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            // Replace only the internal checkpoint observer. All restore,
            // maintenance, validation and key-recovery services remain
            // production registrations.
            services.RemoveAll<IVaultRestoreCheckpoint>();

            services.AddSingleton<IVaultRestoreCheckpoint>(
                new ProcessPausingVaultRestoreCheckpoint(
                    checkpointKind,
                    targetJournalPhase,
                    failCheckpointKind));

            if (failPostPromotionVerification)
            {
                // Preserve the real recovery service and decorate only the
                // process-host test registration. The second recovery of the
                // requested backup occurs during post-promotion verification.
                ServiceDescriptor recoveryServiceDescriptor =
                    services.LastOrDefault(
                        descriptor =>
                            descriptor.ServiceType ==
                            typeof(IVaultKeyRecoveryService))
                    ?? throw new InvalidOperationException(
                        "The production vault-key recovery registration was not found.");

                Func<IServiceProvider, object> originalRecoveryFactory =
                    recoveryServiceDescriptor.ImplementationFactory
                    ?? throw new InvalidOperationException(
                        "The production vault-key recovery registration is not factory-backed.");

                services.Remove(recoveryServiceDescriptor);

                services.AddSingleton<IVaultKeyRecoveryService>(
                    serviceProvider =>
                    {
                        var productionService =
                            (IVaultKeyRecoveryService)
                            originalRecoveryFactory(serviceProvider);

                        return new ProcessFailingVaultKeyRecoveryService(
                            productionService,
                            requestedBackupId);
                    });
            }

            await using ServiceProvider serviceProvider =
                services.BuildServiceProvider(
                    validateScopes: true);

            AuthenticateSession(
                serviceProvider.GetRequiredService<
                    IApplicationSecuritySession>());

            RestoreVaultResult result =
                await serviceProvider
                    .GetRequiredService<IVaultRestoreService>()
                    .RestoreAsync(
                        backupDirectory).ConfigureAwait(false);

            // Reaching the target checkpoint is mandatory for this host mode.
            await WriteProtocolErrorAsync(
                "restore.checkpoint",
                $"TargetNotReached:{result.Status}").ConfigureAwait(false);

            return 1;
        }
        catch (ProcessHostReleaseException)
        {
            // The release helper already emitted the bounded protocol error.
            return 1;
        }
        catch (Exception exception)
        {
            await WriteProtocolErrorAsync(
                "restore.checkpoint",
                exception.GetType().Name).ConfigureAwait(false);

            return 1;
        }
    }

    /// <summary>
    /// Runs the production startup admission and recovery path in a fresh
    /// operating-system process, then holds the returned shared lease.
    /// </summary>
    /// <param name="args">
    /// The command, vault root and required shared-admission mode.
    /// </param>
    private static async Task<int> HoldStartupRecoveryAdmissionAsync(
        string[] args)
    {
        if (!string.Equals(
                args[2],
                "shared",
                StringComparison.Ordinal))
        {
            await WriteProtocolErrorAsync(
                "startup.arguments",
                "InvalidAdmissionMode").ConfigureAwait(false);

            return 2;
        }

        try
        {
            string vaultRoot = Path.GetFullPath(args[1]);

            var services = new ServiceCollection();

            services.AddLogging();

            services.AddSingleton(
                new DeskVaultDataPaths(vaultRoot));

            services.AddSingleton(
                new DocumentProcessingOptions());

            services.AddApplication();

            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            await using ServiceProvider serviceProvider =
                services.BuildServiceProvider(
                    validateScopes: true);

            AuthenticateSession(
                serviceProvider.GetRequiredService<
                    IApplicationSecuritySession>());

            // AcquireAsync returns only after production startup recovery,
            // if required, has reached a safe terminal state.
            await using IAsyncDisposable sharedAdmission =
                await serviceProvider
                    .GetRequiredService<IVaultActiveUseAdmissionService>()
                    .AcquireAsync().ConfigureAwait(false);

            bool released =
                await SignalReadyAndWaitForReleaseAsync(
                    "startup.recovery.admission").ConfigureAwait(false);

            return released ? 0 : 1;
        }
        catch (Exception exception)
        {
            await WriteProtocolErrorAsync(
                "startup.recovery",
                exception.GetType().Name).ConfigureAwait(false);

            return 1;
        }
    }
    /// <summary>
    /// Runs the production restore workflow and pauses during post-promotion
    /// verification until the parent process releases it.
    /// </summary>
    /// <param name="args">
    /// The command, vault root, backup directory, and requested backup identity.
    /// </param>
    /// <summary>
    /// Runs production startup recovery in a fresh operating-system process
    /// and pauses at the requested cleanup checkpoint before normal admission.
    /// </summary>
    /// <param name="args">The command, vault root and checkpoint kind.</param>
    private static async Task<int> HoldStartupRecoveryAtCheckpointAsync(
        string[] args)
    {
        if (!Enum.TryParse(
                args[2],
                ignoreCase: false,
                out VaultRestoreCheckpointKind checkpointKind) ||
            !Enum.IsDefined(checkpointKind))
        {
            await WriteProtocolErrorAsync(
                "startup.arguments",
                "InvalidCheckpointKind").ConfigureAwait(false);

            return 2;
        }

        try
        {
            string vaultRoot = Path.GetFullPath(args[1]);

            var services = new ServiceCollection();

            services.AddLogging();

            services.AddSingleton(
                new DeskVaultDataPaths(vaultRoot));

            services.AddSingleton(
                new DocumentProcessingOptions());

            services.AddApplication();

            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            // Only the checkpoint observer is replaced. Startup recovery,
            // maintenance coordination, persistence and key services remain
            // the normal production implementations.
            services.RemoveAll<IVaultRestoreCheckpoint>();

            services.AddSingleton<IVaultRestoreCheckpoint>(
                new ProcessPausingVaultRestoreCheckpoint(
                    checkpointKind));

            await using ServiceProvider serviceProvider =
                services.BuildServiceProvider(
                    validateScopes: true);

            AuthenticateSession(
                serviceProvider.GetRequiredService<
                    IApplicationSecuritySession>());

            // The selected checkpoint is reached inside production recovery.
            // Admission is returned only after recovery completes.
            await using IAsyncDisposable sharedAdmission =
                await serviceProvider
                    .GetRequiredService<IVaultActiveUseAdmissionService>()
                    .AcquireAsync().ConfigureAwait(false);

            bool released =
                await SignalReadyAndWaitForReleaseAsync(
                    "startup.recovery.admission").ConfigureAwait(false);

            return released ? 0 : 1;
        }
        catch (Exception exception)
        {
            await WriteProtocolErrorAsync(
                "startup.recovery.checkpoint",
                exception.GetType().Name).ConfigureAwait(false);

            return 1;
        }
    }

    private static async Task<int> HoldVaultRestoreAtPostPromotionVerificationAsync(
        string[] args)
    {
        if (!Guid.TryParseExact(
                args[3],
                "D",
                out Guid requestedBackupId) ||
            requestedBackupId == Guid.Empty)
        {
            await WriteProtocolErrorAsync(
                "restore.arguments",
                "InvalidBackupId").ConfigureAwait(false);

            return 2;
        }

        try
        {
            string vaultRoot = Path.GetFullPath(args[1]);
            string backupDirectory = Path.GetFullPath(args[2]);

            var services = new ServiceCollection();

            services.AddLogging();

            services.AddSingleton(
                new DeskVaultDataPaths(vaultRoot));

            services.AddSingleton(
                new DocumentProcessingOptions());

            services.AddApplication();

            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            // Preserve the production session-authorized recovery service.
            // Only the process-boundary pause is introduced here.
            ServiceDescriptor recoveryServiceDescriptor =
                services.LastOrDefault(
                    descriptor =>
                        descriptor.ServiceType ==
                        typeof(IVaultKeyRecoveryService))
                ?? throw new InvalidOperationException(
                    "The production vault-key recovery registration was not found.");

            Func<IServiceProvider, object> originalRecoveryFactory =
                recoveryServiceDescriptor.ImplementationFactory
                ?? throw new InvalidOperationException(
                    "The production vault-key recovery registration is not factory-backed.");

            services.Remove(recoveryServiceDescriptor);

            services.AddSingleton<IVaultKeyRecoveryService>(
                serviceProvider =>
                {
                    var productionService =
                        (IVaultKeyRecoveryService)
                        originalRecoveryFactory(serviceProvider);

                    return new ProcessPausingVaultKeyRecoveryService(
                        productionService,
                        requestedBackupId);
                });

            await using ServiceProvider serviceProvider =
                services.BuildServiceProvider(
                    validateScopes: true);

            AuthenticateSession(
                serviceProvider.GetRequiredService<
                    IApplicationSecuritySession>());

            RestoreVaultResult result =
                await serviceProvider
                    .GetRequiredService<IVaultRestoreService>()
                    .RestoreAsync(
                        backupDirectory).ConfigureAwait(false);

            // A returned result means the expected process-interruption
            // boundary was not held.
            await WriteProtocolErrorAsync(
                "restore.execute",
                $"RestoreReturned:{result.Status}").ConfigureAwait(false);

            return 1;
        }
        catch (ProcessHostReleaseException)
        {
            // The release helper has already emitted the stable protocol error.
            return 1;
        }
        catch (Exception exception)
        {
            await WriteProtocolErrorAsync(
                "restore.execute",
                exception.GetType().Name).ConfigureAwait(false);

            return 1;
        }
    }

    /// <summary>
    /// Bridges the asynchronous standard-stream protocol into the synchronous
    /// production vault-key recovery callback.
    /// </summary>
    private static void SignalReadyAndWaitForRelease(
        string operationStage)
    {
        bool released =
            SignalReadyAndWaitForReleaseAsync(
                operationStage).GetAwaiter().GetResult();

        if (!released)
        {
            throw new ProcessHostReleaseException();
        }
    }

    /// <summary>
    /// Identifies a failed process-host release handshake without duplicating
    /// the stable protocol diagnostic already written to stderr.
    /// </summary>
    private sealed class ProcessHostReleaseException : Exception
    {
    }

    /// <summary>
    /// Pauses the process host exactly once when the selected typed checkpoint
    /// is reached by a production restore component.
    /// </summary>
    private sealed class ProcessPausingVaultRestoreCheckpoint :
        IVaultRestoreCheckpoint
    {
        private readonly VaultRestoreCheckpointKind _targetKind;
        private readonly VaultRestoreJournalPhase? _targetJournalPhase;
        private readonly VaultRestoreCheckpointKind? _failCheckpointKind;

        private int _hasInjectedFailure;
        private int _hasReachedTarget;

        /// <summary>
        /// Initializes the process-only checkpoint adapter.
        /// </summary>
        /// <param name="targetKind">The non-sensitive checkpoint category to hold.</param>
        /// <param name="targetJournalPhase">The exact journal phase to hold, when supplied.</param>
        /// <param name="failCheckpointKind">A physical checkpoint that must fail once before the target is reached.</param>
        public ProcessPausingVaultRestoreCheckpoint(
            VaultRestoreCheckpointKind targetKind,
            VaultRestoreJournalPhase? targetJournalPhase = null,
            VaultRestoreCheckpointKind? failCheckpointKind = null)
        {
            if (!Enum.IsDefined(targetKind))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(targetKind));
            }

            if (targetJournalPhase.HasValue &&
                !Enum.IsDefined(targetJournalPhase.Value))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(targetJournalPhase));
            }

            if (failCheckpointKind.HasValue &&
                !Enum.IsDefined(failCheckpointKind.Value))
            {
                throw new ArgumentOutOfRangeException(
                    nameof(failCheckpointKind));
            }

            _targetKind = targetKind;
            _targetJournalPhase = targetJournalPhase;
            _failCheckpointKind = failCheckpointKind;
        }

        /// <inheritdoc />
        public async ValueTask ReachAsync(
            VaultRestoreCheckpoint checkpoint,
            CancellationToken cancellationToken = default)
        {
            if (_failCheckpointKind == checkpoint.Kind &&
                Interlocked.Exchange(
                    ref _hasInjectedFailure,
                    1) == 0)
            {
                throw new InvalidOperationException(
                    "Injected process-host failure at a restore checkpoint.");
            }

            if (checkpoint.Kind != _targetKind ||
                (_targetJournalPhase.HasValue &&
                 checkpoint.JournalPhase != _targetJournalPhase.Value) ||
                Interlocked.Exchange(
                    ref _hasReachedTarget,
                    1) != 0)
            {
                return;
            }

            bool released =
                await SignalReadyAndWaitForReleaseAsync(
                    "restore.checkpoint",
                    cancellationToken).ConfigureAwait(false);

            if (!released)
            {
                throw new ProcessHostReleaseException();
            }
        }
    }
    /// <summary>
    /// Delegates key recovery to production except for the second recovery of
    /// the requested backup, which deliberately fails post-promotion verification.
    /// </summary>
    /// <remarks>
    /// This adapter is registered only by the rollback-interruption process-host
    /// command. It does not replace or modify production recovery behavior.
    /// </remarks>
    private sealed class ProcessFailingVaultKeyRecoveryService :
        IVaultKeyRecoveryService
    {
        private readonly IVaultKeyRecoveryService _innerService;
        private readonly Guid _requestedBackupId;

        private int _requestedBackupRecoveryCount;

        /// <summary>
        /// Initializes the process-only failure adapter.
        /// </summary>
        /// <param name="innerService">The production key-recovery service.</param>
        /// <param name="requestedBackupId">The backup whose post-promotion verification must fail.</param>
        public ProcessFailingVaultKeyRecoveryService(
            IVaultKeyRecoveryService innerService,
            Guid requestedBackupId)
        {
            ArgumentNullException.ThrowIfNull(innerService);

            ArgumentOutOfRangeException.ThrowIfEqual(
                requestedBackupId,
                Guid.Empty);

            _innerService = innerService;
            _requestedBackupId = requestedBackupId;
        }

        /// <inheritdoc />
        public VaultKeyRecoveryMaterial Recover(
            VaultBackupManifest manifest,
            ReadOnlyMemory<byte> protectedDocumentKeyArtifact,
            ReadOnlyMemory<byte> protectedDatabaseKeyArtifact,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(manifest);

            if (manifest.BackupId == _requestedBackupId &&
                Interlocked.Increment(
                    ref _requestedBackupRecoveryCount) == 2)
            {
                throw new InvalidOperationException(
                    "Injected process-host post-promotion verification failure.");
            }

            return _innerService.Recover(
                manifest,
                protectedDocumentKeyArtifact,
                protectedDatabaseKeyArtifact,
                cancellationToken);
        }
    }

    /// <summary>
    /// Delegates recovery to production and pauses on the second recovery
    /// of the requested backup.
    /// </summary>
    /// <remarks>
    /// The second requested-backup recovery is the post-promotion verification
    /// boundary. The restore journal has durably entered
    /// PostPromotionVerificationStarted before this callback is invoked.
    /// </remarks>
    private sealed class ProcessPausingVaultKeyRecoveryService :
        IVaultKeyRecoveryService
    {
        private readonly IVaultKeyRecoveryService _innerService;
        private readonly Guid _requestedBackupId;

        private int _requestedBackupRecoveryCount;

        public ProcessPausingVaultKeyRecoveryService(
            IVaultKeyRecoveryService innerService,
            Guid requestedBackupId)
        {
            ArgumentNullException.ThrowIfNull(innerService);

            ArgumentOutOfRangeException.ThrowIfEqual(
                requestedBackupId,
                Guid.Empty);

            _innerService = innerService;
            _requestedBackupId = requestedBackupId;
        }

        /// <inheritdoc />
        public VaultKeyRecoveryMaterial Recover(
            VaultBackupManifest manifest,
            ReadOnlyMemory<byte> protectedDocumentKeyArtifact,
            ReadOnlyMemory<byte> protectedDatabaseKeyArtifact,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(manifest);

            if (manifest.BackupId == _requestedBackupId)
            {
                int invocation =
                    Interlocked.Increment(
                        ref _requestedBackupRecoveryCount);

                if (invocation == 2)
                {
                    // READY is emitted only after the durable post-promotion
                    // verification phase has been entered by production.
                    SignalReadyAndWaitForRelease(
                        "restore.post-promotion-verification");
                }
            }

            return _innerService.Recover(
                manifest,
                protectedDocumentKeyArtifact,
                protectedDatabaseKeyArtifact,
                cancellationToken);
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

    /// <summary>
    /// Pauses package creation at one exact safe progress boundary.
    /// </summary>
    private sealed class ProcessPausingVaultBackupPackageProgress :
        IProgress<VaultBackupProgress>
    {
        private readonly bool _pauseAtPublicationBoundary;

        /// <summary>
        /// Initializes the package progress observer for the selected checkpoint.
        /// </summary>
        /// <param name="pauseAtPublicationBoundary">
        /// True to pause immediately before non-cancellable publication.
        /// </param>
        public ProcessPausingVaultBackupPackageProgress(
            bool pauseAtPublicationBoundary)
        {
            _pauseAtPublicationBoundary = pauseAtPublicationBoundary;
        }

        /// <summary>
        /// Signals readiness and blocks when the selected package checkpoint is reached.
        /// </summary>
        /// <param name="value">The production package progress notification.</param>
        public void Report(VaultBackupProgress value)
        {
            if (value.Stage != VaultBackupProgressStage.PublishingBackup)
            {
                return;
            }

            bool isPublicationBoundary = !value.CanCancel;

            if (isPublicationBoundary != _pauseAtPublicationBoundary)
            {
                return;
            }

            SignalReadyAndWaitForRelease(
                _pauseAtPublicationBoundary
                    ? "backup-package.publication"
                    : "backup-package.writing");
        }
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
