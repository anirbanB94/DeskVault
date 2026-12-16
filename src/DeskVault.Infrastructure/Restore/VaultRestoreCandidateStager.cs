using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Microsoft.Win32.SafeHandles;
using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Builds and verifies an isolated candidate vault from a validated backup set.
/// </summary>
/// <remarks>
/// The stager does not replace or modify canonical vault components. It creates
/// a unique candidate beneath <c>.DeskVault-Restore</c>, copies only components
/// declared by the validated backup manifest, recovers the existing encryption
/// keys through <see cref="IVaultKeyRecoveryService"/>, initializes the
/// candidate database through <see cref="CandidateVaultDatabaseInitializer"/>,
/// and verifies every encrypted document against the plaintext hash stored
/// in that candidate database.
///
/// A returned candidate remains non-authoritative. Promotion, rollback,
/// durable journaling, maintenance exclusion and startup recovery belong
/// to the restore orchestration workflow.
/// </remarks>
public sealed partial class VaultRestoreCandidateStager
    : IVaultRestoreCandidateStager
{
    private const string RestoreStagingDirectoryName =
        ".DeskVault-Restore";

    private const int CopyBufferSize =
        81920;

    // This is an explicit resource boundary for parsing an untrusted manifest.
    // It is an implementation limit, not a value already specified by ADR-0017.
    private const long MaximumManifestBytes =
        16L * 1024 * 1024;

    // The backup manifest factory currently limits protected key artifacts
    // to 1 MiB. Keep the corresponding restore-side boundary aligned.
    private const long MaximumProtectedKeyArtifactBytes =
        1024L * 1024;

    private const uint GenericRead =
        0x80000000;

    private const uint FileShareRead =
        0x00000001;

    private const uint OpenExisting =
        3;

    private const uint FileFlagOverlapped =
        0x40000000;

    private const uint FileFlagSequentialScan =
        0x08000000;

    private const uint FileFlagOpenReparsePoint =
        0x00200000;

    private const int FileAttributeTagInfo =
        9;

    private const uint FileAttributeTagInformationSize =
        sizeof(uint) * 2;

    private readonly CanonicalVaultDirectoryResolver _vaultDirectoryResolver;
    private readonly IVaultKeyRecoveryService _keyRecoveryService;
    private readonly CandidateVaultDatabaseInitializer _candidateDatabaseInitializer;
    private readonly EncryptedDeskVaultDbContextFactory _databaseContextFactory;
    private readonly ILogger<DocumentEncryptionService> _documentEncryptionLogger;
    private readonly ILogger<VaultRestoreCandidateStager> _logger;
    private readonly IVaultRestoreCheckpoint _checkpoint;

    /// <summary>
    /// Initializes the candidate stager with the existing vault recovery,
    /// candidate database and document decryption capabilities.
    /// </summary>
    /// <param name="vaultDirectoryResolver">
    /// Resolves the physical identity of the configured canonical vault.
    /// </param>
    /// <param name="keyRecoveryService">
    /// Recovers the existing document and database encryption keys as one unit.
    /// </param>
    /// <param name="candidateDatabaseInitializer">
    /// Applies the supported database migration and lifecycle-backfill
    /// initialization sequence to an explicit candidate database.
    /// </param>
    /// <param name="databaseContextFactory">
    /// Opens an encrypted database at an explicit path using caller-owned
    /// database key material.
    /// </param>
    /// <param name="documentEncryptionLogger">
    /// Supplies safe diagnostics to the existing document decryption service.
    /// </param>
    /// <param name="logger">
    /// Writes safe candidate staging and cleanup diagnostics.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a required dependency is null.
    /// </exception>
    public VaultRestoreCandidateStager(
        CanonicalVaultDirectoryResolver vaultDirectoryResolver,
        IVaultKeyRecoveryService keyRecoveryService,
        CandidateVaultDatabaseInitializer candidateDatabaseInitializer,
        EncryptedDeskVaultDbContextFactory databaseContextFactory,
        ILogger<DocumentEncryptionService> documentEncryptionLogger,
        ILogger<VaultRestoreCandidateStager> logger)
        : this(
            vaultDirectoryResolver,
            keyRecoveryService,
            candidateDatabaseInitializer,
            databaseContextFactory,
            documentEncryptionLogger,
            logger,
            new NoOpVaultRestoreCheckpoint())
    {
    }

    /// <summary>
    /// Initializes the candidate stager with an explicit restore checkpoint.
    /// </summary>
    /// <param name="vaultDirectoryResolver">Resolves the canonical vault directory.</param>
    /// <param name="keyRecoveryService">Recovers the existing vault key material.</param>
    /// <param name="candidateDatabaseInitializer">Initializes the candidate database.</param>
    /// <param name="databaseContextFactory">Creates encrypted candidate database contexts.</param>
    /// <param name="documentEncryptionLogger">Provides document-encryption diagnostics.</param>
    /// <param name="logger">Provides candidate-staging diagnostics.</param>
    /// <param name="checkpoint">Observes deterministic restore-operation boundaries.</param>
    internal VaultRestoreCandidateStager(
        CanonicalVaultDirectoryResolver vaultDirectoryResolver,
        IVaultKeyRecoveryService keyRecoveryService,
        CandidateVaultDatabaseInitializer candidateDatabaseInitializer,
        EncryptedDeskVaultDbContextFactory databaseContextFactory,
        ILogger<DocumentEncryptionService> documentEncryptionLogger,
        ILogger<VaultRestoreCandidateStager> logger,
        IVaultRestoreCheckpoint checkpoint)
    {
        ArgumentNullException.ThrowIfNull(vaultDirectoryResolver);
        ArgumentNullException.ThrowIfNull(keyRecoveryService);
        ArgumentNullException.ThrowIfNull(candidateDatabaseInitializer);
        ArgumentNullException.ThrowIfNull(databaseContextFactory);
        ArgumentNullException.ThrowIfNull(documentEncryptionLogger);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(checkpoint);

        _vaultDirectoryResolver =
            vaultDirectoryResolver;

        _keyRecoveryService =
            keyRecoveryService;

        _candidateDatabaseInitializer =
            candidateDatabaseInitializer;

        _databaseContextFactory =
            databaseContextFactory;

        _documentEncryptionLogger =
            documentEncryptionLogger;

        _logger =
            logger;

        _checkpoint =
            checkpoint;
    }

    /// <summary>
    /// Stages a backup using a newly generated candidate-directory identity.
    /// </summary>
    public Task<VaultRestoreCandidate> StageAsync(
        string backupDirectory,
        CancellationToken cancellationToken = default)
    {
        return StageAsync(
            backupDirectory,
            Guid.NewGuid(),
            cancellationToken);
    }

    /// <summary>
    /// Removes only the exact candidate files and directories recorded by
    /// the successful staging invocation that created the supplied candidate.
    /// </summary>
    /// <param name="candidate">The candidate to discard.</param>
    /// <returns>
    /// True when the candidate and any exclusively owned empty staging parent
    /// were safely removed; otherwise false.
    /// </returns>
    public bool TryDiscard(VaultRestoreCandidate candidate)
    {
        ArgumentNullException.ThrowIfNull(candidate);

        VaultRestoreCandidateStagingOwnership? ownership =
            candidate.StagingOwnership;

        if (ownership is null)
        {
            return false;
        }

        try
        {
            string canonicalVaultRoot =
                _vaultDirectoryResolver.Resolve();

            string expectedRestoreStagingRoot =
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(
                        Path.Combine(
                            canonicalVaultRoot,
                            RestoreStagingDirectoryName)));

            string candidateDirectory =
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(candidate.CandidateDirectory));

            string? candidateParent =
                Path.GetDirectoryName(candidateDirectory);

            if (!string.Equals(
                    expectedRestoreStagingRoot,
                    ownership.RestoreStagingRoot,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(
                    candidateDirectory,
                    ownership.CandidateDirectory,
                    StringComparison.OrdinalIgnoreCase) ||
                !string.Equals(
                    candidateParent,
                    ownership.RestoreStagingRoot,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!TryDeleteOwnedCandidate(
                    ownership.CandidateDirectory,
                    ownership.RestoreStagingRoot,
                    ownership.OwnedFiles,
                    ownership.OwnedDirectories))
            {
                _logger.LogWarning(
                    "Restore candidate cleanup could not safely remove all operation-owned entries.");

                return false;
            }

            // The shared parent is removed only when this staging invocation
            // created it and no other or unexpected entries remain.
            if (ownership.RestoreStagingRootCreated &&
                !TryDeleteOwnedEmptyRestoreStagingRoot(
                    ownership.RestoreStagingRoot,
                    canonicalVaultRoot))
            {
                _logger.LogWarning(
                    "The operation-owned empty restore staging directory could not be safely removed.");

                return false;
            }

            return true;
        }
        catch
        {
            // Cleanup failure must not replace the original preparation failure.
            _logger.LogWarning(
                "Restore candidate cleanup could not safely verify its ownership boundary.");

            return false;
        }
    }

    /// <summary>
    /// Validates a backup set and stages a complete, migrated and verified
    /// candidate vault without modifying canonical vault components.
    /// </summary>
    /// <param name="backupDirectory">
    /// The path to a legacy directory-backed backup set or a .dvaultbackup package file.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel validation, copying, migration or verification.
    /// </param>
    /// <returns>
    /// A non-authoritative candidate whose database, protected keys and
    /// encrypted document artifacts have passed staging verification.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the backup directory is null, empty or whitespace.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the backup set, candidate contents, database inventory
    /// or encrypted document relationships are invalid.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// Thrown when key recovery or encrypted document authentication fails.
    /// </exception>
    /// <exception cref="IOException">
    /// Thrown when a required filesystem operation fails.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents successful staging.
    /// </exception>
    public Task<VaultRestoreCandidate> StageAsync(
        string backupDirectory,
        Guid candidateDirectoryId,
        CancellationToken cancellationToken = default)
    {
        return StageAsync(
            backupDirectory,
            candidateDirectoryId,
            cancellationToken,
            progress: null);
    }

    /// <summary>
    /// Validates a backup set and stages a complete, migrated and verified
    /// candidate vault without modifying canonical vault components, while
    /// reporting meaningful restore-stage progress.
    /// </summary>
    /// <param name="backupDirectory">
    /// The path to a legacy directory-backed backup set or a .dvaultbackup package file.
    /// </param>
    /// <param name="candidateDirectoryId">
    /// The non-empty identity used to derive the candidate directory.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel validation, copying, migration or verification.
    /// </param>
    /// <param name="progress">
    /// The optional observer receiving safe restore-stage notifications.
    /// </param>
    /// <returns>
    /// A non-authoritative candidate whose database, protected keys and
    /// encrypted document artifacts have passed staging verification.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the backup directory or candidate identity is invalid.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the backup set or candidate contents are invalid.
    /// </exception>
    /// <exception cref="UnsupportedVaultBackupRecoveryTargetException">
    /// Thrown when the backup declares an unsupported recovery target.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// Thrown when key recovery or encrypted document authentication fails.
    /// </exception>
    /// <exception cref="IOException">
    /// Thrown when a required filesystem operation fails.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents successful staging.
    /// </exception>
    public async Task<VaultRestoreCandidate> StageAsync(
        string backupDirectory,
        Guid candidateDirectoryId,
        CancellationToken cancellationToken,
        IProgress<RestoreVaultProgress>? progress)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            backupDirectory);

        if (candidateDirectoryId == Guid.Empty)
        {
            throw new ArgumentException(
                "A restore candidate requires a non-empty directory identity.",
                nameof(candidateDirectoryId));
        }

        cancellationToken.ThrowIfCancellationRequested();

        string canonicalVaultRoot =
            _vaultDirectoryResolver.Resolve();

        string? sourceBackupDirectory = null;
        VaultBackupPackageReadSession? packageReadSession = null;
        byte[] serializedManifest;
        VaultBackupManifest manifest;

        VaultOperationProgressReporter.ReportSafely(
            progress,
            new RestoreVaultProgress(
                RestoreVaultProgressStage.ValidatingBackup,
                canCancel: true),
            _logger,
            operationName: "Vault restore",
            stageName: nameof(RestoreVaultProgressStage.ValidatingBackup));

        string fullBackupPath =
            Path.GetFullPath(
                backupDirectory);

        try
        {
            FileAttributes sourceAttributes =
                File.GetAttributes(fullBackupPath);

            // The Open File dialog selects the legacy manifest itself.
            // Normalize that selection to its containing directory so the
            // existing directory validator remains the only legacy restore path.
            bool selectedLegacyManifestFile =
                (sourceAttributes & FileAttributes.Directory) == 0 &&
                string.Equals(
                    Path.GetFileName(fullBackupPath),
                    VaultBackupStagedSetValidator.ManifestFileName,
                    StringComparison.OrdinalIgnoreCase);

            if (selectedLegacyManifestFile)
            {
                if ((sourceAttributes &
                     (FileAttributes.ReparsePoint | FileAttributes.Device)) != 0)
                {
                    throw new InvalidDataException(
                        "A legacy backup manifest must be a regular physical file.");
                }

                string? selectedManifestDirectory =
                    Path.GetDirectoryName(fullBackupPath);

                if (string.IsNullOrWhiteSpace(selectedManifestDirectory))
                {
                    throw new InvalidDataException(
                        "The selected legacy backup manifest has no containing directory.");
                }

                fullBackupPath = selectedManifestDirectory;
                sourceAttributes = File.GetAttributes(fullBackupPath);
            }

            if ((sourceAttributes & FileAttributes.Directory) != 0)
            {
                // Preserve the established directory-backed compatibility path.
                sourceBackupDirectory =
                    ResolveSourceBackupDirectory(
                        fullBackupPath,
                        canonicalVaultRoot);

                string sourceManifestPath =
                    Path.Combine(
                        sourceBackupDirectory,
                        VaultBackupStagedSetValidator.ManifestFileName);

                serializedManifest =
                    await ReadBoundedFileAsync(
                        sourceManifestPath,
                        MaximumManifestBytes,
                        cancellationToken).ConfigureAwait(false);

                EnsureSupportedRecoveryTarget(
                    serializedManifest);

                // The directory validator remains responsible for the exact
                // source inventory, component digests and filesystem boundary.
                manifest =
                    await VaultBackupStagedSetValidator.ValidateAsync(
                        sourceBackupDirectory,
                        serializedManifest,
                        cancellationToken).ConfigureAwait(false);
            }
            else
            {
                // Resolve the package as a regular physical file outside the
                // canonical vault before opening the validated archive reader.
                string sourcePackagePath =
                    ResolveSourceBackupPackageFile(
                        fullBackupPath,
                        canonicalVaultRoot);

                packageReadSession =
                    await VaultBackupPackageReader.OpenAsync(
                        sourcePackagePath,
                        EnsureSupportedRecoveryTarget,
                        cancellationToken).ConfigureAwait(false);

                // The package reader has already validated the complete archive,
                // descriptor, logical manifest and every declared component.
                manifest =
                    packageReadSession.Manifest;

                // Store a canonical manifest in the isolated candidate so the
                // existing candidate validator can apply its unchanged contract.
                serializedManifest =
                    VaultBackupManifestSerializer.Serialize(
                        manifest);

                EnsureSupportedRecoveryTarget(
                    serializedManifest);
            }
        }
        catch
        {
            // A successfully opened package must not retain its file handle
            // when source preparation fails before candidate ownership begins.
            packageReadSession?.Dispose();

            throw;
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Allocate the identity before deriving the candidate directory name.
        Guid candidateId =
            candidateDirectoryId;

        string restoreStagingRoot =
            Path.Combine(
                canonicalVaultRoot,
                RestoreStagingDirectoryName);

        string candidateDirectory =
            Path.Combine(
                restoreStagingRoot,
                candidateId.ToString("N"));

        var ownedFiles =
            new List<string>();

        var ownedDirectories =
            new List<string>();

        bool candidateTransferredToCaller = false;
        bool restoreStagingRootCreated = false;

        try
        {
            restoreStagingRootCreated =
                EnsureRestoreStagingRoot(
                    restoreStagingRoot,
                    canonicalVaultRoot);

            CreateOwnedDirectory(
                candidateDirectory,
                ownedDirectories);

            VaultRestoreCandidateStagingOwnershipRecord candidateOwnershipRecord =
                await PersistCandidateStagingOwnershipRecordAsync(
                    candidateDirectory,
                    candidateId,
                    manifest.BackupId,
                    ownedFiles,
                    cancellationToken).ConfigureAwait(false);

            string databaseDirectory =
                Path.Combine(
                    candidateDirectory,
                    "Database");

            string candidateDatabasePath =
                Path.Combine(
                    databaseDirectory,
                    "DeskVault.db");

            string documentsDirectory =
                Path.Combine(
                    candidateDirectory,
                    "Documents");

            string securityDirectory =
                Path.Combine(
                    candidateDirectory,
                    "Security");

            CreateOwnedDirectory(
                databaseDirectory,
                ownedDirectories);

            CreateOwnedDirectory(
                documentsDirectory,
                ownedDirectories);

            CreateOwnedDirectory(
                securityDirectory,
                ownedDirectories);

            string candidateManifestPath =
                Path.Combine(
                    candidateDirectory,
                    VaultBackupStagedSetValidator.ManifestFileName);

            await WriteNewFileAsync(
                candidateManifestPath,
                serializedManifest,
                ownedFiles,
                cancellationToken).ConfigureAwait(false);

            // Copy only components declared by the validated manifest.
            // A directory scan never determines which files become components.
            foreach (VaultBackupComponentDescriptor component
                     in manifest.Components)
            {
                cancellationToken.ThrowIfCancellationRequested();

                string destinationComponentPath =
                    ResolveComponentPath(
                        candidateDirectory,
                        component.RelativePath);

                if (packageReadSession is null)
                {
                    string validatedBackupDirectory =
                        sourceBackupDirectory
                        ?? throw new InvalidDataException(
                            "The directory-backed restore source was not initialized.");

                    string sourceComponentPath =
                        ResolveComponentPath(
                            validatedBackupDirectory,
                            component.RelativePath);

                    await CopyComponentAsync(
                        sourceComponentPath,
                        destinationComponentPath,
                        component,
                        ownedFiles,
                        cancellationToken).ConfigureAwait(false);
                }
                else
                {
                    // The package stream is available only for manifest-declared
                    // components and remains bounded by the validated read session.
                    await using Stream sourceComponentStream =
                        packageReadSession.OpenComponentStream(
                            component);

                    await CopyComponentFromStreamAsync(
                        sourceComponentStream,
                        destinationComponentPath,
                        component,
                        ownedFiles,
                        cancellationToken).ConfigureAwait(false);
                }
            }

            // Candidate files are now independent of the package. Release its
            // retained file handle before key recovery and database initialization.
            packageReadSession?.Dispose();
            packageReadSession = null;

            cancellationToken.ThrowIfCancellationRequested();

            await RetireCandidateStagingOwnershipRecordAsync(
                candidateDirectory,
                candidateOwnershipRecord,
                ownedFiles,
                cancellationToken).ConfigureAwait(false);

            // Validate the copied candidate while its database still matches
            // the original backup snapshot digest.
            VaultBackupManifest stagedManifest =
                await VaultBackupStagedSetValidator.ValidateAsync(
                    candidateDirectory,
                    serializedManifest,
                    cancellationToken).ConfigureAwait(false);

            EnsureSameBackupIdentity(
                manifest,
                stagedManifest);

            VaultBackupComponentDescriptor documentKeyDescriptor =
                GetRequiredComponent(
                    manifest,
                    VaultBackupComponentKind.DocumentEncryptionKeyRecovery);

            VaultBackupComponentDescriptor databaseKeyDescriptor =
                GetRequiredComponent(
                    manifest,
                    VaultBackupComponentKind.DatabaseEncryptionKeyRecovery);

            string protectedDocumentKeyPath =
                ResolveComponentPath(
                    candidateDirectory,
                    documentKeyDescriptor.RelativePath);

            string protectedDatabaseKeyPath =
                ResolveComponentPath(
                    candidateDirectory,
                    databaseKeyDescriptor.RelativePath);

            // Keep both protected-artifact buffers inside one try/finally.
            // If reading the second artifact fails, the first is still cleared.
            byte[]? protectedDocumentKeyArtifact = null;
            byte[]? protectedDatabaseKeyArtifact = null;

            VaultKeyRecoveryMaterial recoveredKeys;

            try
            {
                protectedDocumentKeyArtifact =
                    await ReadProtectedKeyArtifactAsync(
                        protectedDocumentKeyPath,
                        documentKeyDescriptor,
                        cancellationToken).ConfigureAwait(false);

                protectedDatabaseKeyArtifact =
                    await ReadProtectedKeyArtifactAsync(
                        protectedDatabaseKeyPath,
                        databaseKeyDescriptor,
                        cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();

                VaultOperationProgressReporter.ReportSafely(
                    progress,
                    new RestoreVaultProgress(
                        RestoreVaultProgressStage.RecoveringKeys,
                        canCancel: true),
                    _logger,
                    operationName: "Vault restore",
                    stageName: nameof(RestoreVaultProgressStage.RecoveringKeys));

                // Recovery is the only permitted source of the existing keys.
                // No provisioning or canonical key retrieval fallback is used.
                recoveredKeys =
                    _keyRecoveryService.Recover(
                        manifest,
                        protectedDocumentKeyArtifact,
                        protectedDatabaseKeyArtifact,
                        cancellationToken);
            }
            finally
            {
                if (protectedDocumentKeyArtifact is not null)
                {
                    CryptographicOperations.ZeroMemory(
                        protectedDocumentKeyArtifact);
                }

                if (protectedDatabaseKeyArtifact is not null)
                {
                    CryptographicOperations.ZeroMemory(
                        protectedDatabaseKeyArtifact);
                }
            }

            using (recoveredKeys)
            {
                cancellationToken.ThrowIfCancellationRequested();

                // Key recovery has completed. Candidate database initialization,
                // migrated-inventory validation and encrypted-document verification follow.
                VaultOperationProgressReporter.ReportSafely(
                    progress,
                    new RestoreVaultProgress(
                        RestoreVaultProgressStage.ValidatingBackup,
                        canCancel: true),
                    _logger,
                    operationName: "Vault restore",
                    stageName: nameof(RestoreVaultProgressStage.ValidatingBackup));

                // Reuse the supported database initializer so candidate
                // restores receive the same migrations and lifecycle backfills
                // as the normal initialization path.
                await _candidateDatabaseInitializer.InitializeAsync(
                    candidateDatabasePath,
                    recoveredKeys.DatabaseKey.KeyBytes,
                    cancellationToken).ConfigureAwait(false);

                cancellationToken.ThrowIfCancellationRequested();

                // Migrations intentionally change database bytes. Validate
                // the exact inventory and all non-database components instead.
                await ValidateCandidateAfterDatabaseMigrationAsync(
                    candidateDirectory,
                    serializedManifest,
                    manifest,
                    cancellationToken).ConfigureAwait(false);

                Dictionary<Guid, string> candidateDocumentHashes =
                    await ReadCandidateDocumentHashesAsync(
                        candidateDatabasePath,
                        recoveredKeys.DatabaseKey,
                        cancellationToken).ConfigureAwait(false);

                ValidateCandidateDocumentInventory(
                    manifest,
                    candidateDocumentHashes);

                await VerifyCandidateDocumentArtifactsAsync(
                    candidateDirectory,
                    documentsDirectory,
                    manifest,
                    candidateDocumentHashes,
                    recoveredKeys.DocumentKey,
                    cancellationToken,
                    progress).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // The backup manifest describes the original database snapshot.
            // Migrations and backfills may change its bytes, so capture a separate
            // fingerprint of the fully initialized candidate database.
            string candidateDatabaseSha256 =
                await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                    candidateDatabasePath,
                    cancellationToken).ConfigureAwait(false);

            var stagingOwnership =
                new VaultRestoreCandidateStagingOwnership(
                    candidateDirectory,
                    restoreStagingRoot,
                    ownedFiles,
                    ownedDirectories,
                    restoreStagingRootCreated);

            var candidate =
                new VaultRestoreCandidate(
                    candidateDirectory,
                    manifest,
                    candidateDatabaseSha256,
                    stagingOwnership);

            // Ownership transfers to the caller, which becomes responsible
            // for cleanup or promotion during the later restore workflow.
            candidateTransferredToCaller = true;

            return candidate;
        }
        finally
        {
            // Dispose any package reader that remains open after candidate
            // preparation, including cancellation and failure paths.
            packageReadSession?.Dispose();

            if (!candidateTransferredToCaller)
            {
                if (!TryDeleteOwnedCandidate(
                        candidateDirectory,
                        restoreStagingRoot,
                        ownedFiles,
                        ownedDirectories))
                {
                    _logger.LogWarning(
                        "Restore candidate staging cleanup could not safely remove all operation-owned entries.");
                }

                // The shared parent is removed only by the invocation that
                // created it, and only after its candidate cleanup has left it empty.
                if (restoreStagingRootCreated &&
                    !TryDeleteOwnedEmptyRestoreStagingRoot(
                        restoreStagingRoot,
                        canonicalVaultRoot))
                {
                    _logger.LogWarning(
                        "The operation-owned empty restore staging directory could not be safely removed.");
                }
            }
        }
    }

    /// <summary>
    /// Detects a readable recovery-target declaration that is not supported
    /// by the current restore implementation.
    /// </summary>
    /// <param name="serializedManifest">
    /// The bounded UTF-8 manifest bytes read from the selected backup.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// Thrown when the manifest JSON itself is malformed.
    /// </exception>
    /// <exception cref="UnsupportedVaultBackupRecoveryTargetException">
    /// Thrown when a string recovery-target declaration is not supported.
    /// </exception>
    private static void EnsureSupportedRecoveryTarget(
        ReadOnlyMemory<byte> serializedManifest)
    {
        JsonDocument manifestDocument;

        try
        {
            manifestDocument =
                JsonDocument.Parse(
                    serializedManifest,
                    new JsonDocumentOptions
                    {
                        AllowTrailingCommas = false,
                        CommentHandling = JsonCommentHandling.Disallow,
                        MaxDepth = 64
                    });
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                "The vault backup manifest is invalid.",
                exception);
        }

        using (manifestDocument)
        {
            JsonElement root =
                manifestDocument.RootElement;

            // Let the strict manifest deserializer classify an invalid root,
            // missing property or invalid property type as malformed backup data.
            if (root.ValueKind != JsonValueKind.Object ||
                !root.TryGetProperty(
                    "recoveryTarget",
                    out JsonElement recoveryTarget) ||
                recoveryTarget.ValueKind != JsonValueKind.String)
            {
                return;
            }

            string supportedRecoveryTarget =
                JsonNamingPolicy.CamelCase.ConvertName(
                    nameof(
                        VaultBackupRecoveryTargetKind.OriginalWindowsDpapiCurrentUser));

            if (!string.Equals(
                    recoveryTarget.GetString(),
                    supportedRecoveryTarget,
                    StringComparison.Ordinal))
            {
                throw new UnsupportedVaultBackupRecoveryTargetException();
            }
        }
    }

    /// <summary>
    /// Resolves and validates the source backup directory as a physical,
    /// non-reparse directory outside the configured canonical vault.
    /// </summary>
    private static string ResolveSourceBackupDirectory(
        string backupDirectory,
        string canonicalVaultRoot)
    {
        string fullBackupDirectory =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(
                    backupDirectory));

        EnsurePhysicalDirectory(
            fullBackupDirectory);

        if (IsSameOrDescendant(
                fullBackupDirectory,
                canonicalVaultRoot))
        {
            throw new InvalidDataException(
                "A restore source must not be located inside the active vault.");
        }

        return fullBackupDirectory;
    }

    /// <summary>
    /// Resolves and validates a backup package as a regular physical file
    /// outside the configured canonical vault.
    /// </summary>
    /// <param name="packageFilePath">The selected package file path.</param>
    /// <param name="canonicalVaultRoot">The configured canonical vault root.</param>
    /// <returns>The normalized path of the validated package file.</returns>
    /// <exception cref="InvalidDataException">
    /// Thrown when the package is a directory, reparse point, device or
    /// resides inside the canonical vault.
    /// </exception>
    private static string ResolveSourceBackupPackageFile(
        string packageFilePath,
        string canonicalVaultRoot)
    {
        string fullPackagePath =
            Path.GetFullPath(
                packageFilePath);

        FileAttributes attributes =
            File.GetAttributes(
                fullPackagePath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0 ||
            (attributes & FileAttributes.Device) != 0)
        {
            throw new InvalidDataException(
                "A restore package must be a regular physical file.");
        }

        string? parentDirectory =
            Path.GetDirectoryName(
                fullPackagePath);

        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            throw new InvalidDataException(
                "The restore package does not have a containing directory.");
        }

        // Validate the parent as a physical directory so the package path
        // cannot enter the restore process through a redirected parent.
        EnsurePhysicalDirectory(
            parentDirectory);

        if (IsSameOrDescendant(
                fullPackagePath,
                canonicalVaultRoot))
        {
            throw new InvalidDataException(
                "A restore package must not be located inside the active vault.");
        }

        return fullPackagePath;
    }

    /// <summary>
    /// Ensures that the shared restore staging parent exists beneath the
    /// canonical vault and resolves to the same physical directory.
    /// This shared parent is not owned by an individual candidate operation.
    /// </summary>
    private static bool EnsureRestoreStagingRoot(
        string restoreStagingRoot,
        string canonicalVaultRoot)
    {
        string expectedRestoreRoot =
            Path.GetFullPath(
                Path.Combine(
                    canonicalVaultRoot,
                    RestoreStagingDirectoryName));

        if (!string.Equals(
                expectedRestoreRoot,
                Path.GetFullPath(restoreStagingRoot),
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The restore staging directory is outside the configured vault boundary.");
        }

        // CreateDirectoryW establishes ownership atomically. An already-existing
        // entry is validated below but is never treated as owned by this call.
        bool createdByThisInvocation =
            CreateDirectoryW(
                restoreStagingRoot,
                nint.Zero);

        if (!createdByThisInvocation)
        {
            int errorCode =
                Marshal.GetLastPInvokeError();

            const int ErrorFileExists = 80;
            const int ErrorAlreadyExists = 183;

            if (errorCode != ErrorFileExists &&
                errorCode != ErrorAlreadyExists)
            {
                throw new IOException(
                    "The restore staging directory could not be created safely.",
                    new Win32Exception(errorCode));
            }
        }

        EnsurePhysicalDirectory(
            restoreStagingRoot);

        return createdByThisInvocation;
    }

    /// <summary>
    /// Removes the shared restore staging parent only when this operation
    /// created it and it remains an empty physical directory at the expected path.
    /// </summary>
    /// <param name="restoreStagingRoot">
    /// The shared candidate-staging parent.
    /// </param>
    /// <param name="canonicalVaultRoot">
    /// The configured canonical vault root.
    /// </param>
    /// <returns>
    /// True when the directory was removed or was already absent; otherwise false.
    /// </returns>
    private static bool TryDeleteOwnedEmptyRestoreStagingRoot(
        string restoreStagingRoot,
        string canonicalVaultRoot)
    {
        string expectedRestoreRoot =
            Path.GetFullPath(
                Path.Combine(
                    canonicalVaultRoot,
                    RestoreStagingDirectoryName));

        string fullRestoreStagingRoot =
            Path.GetFullPath(restoreStagingRoot);

        if (!string.Equals(
                expectedRestoreRoot,
                fullRestoreStagingRoot,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        try
        {
            FileAttributes attributes =
                File.GetAttributes(fullRestoreStagingRoot);

            if ((attributes & FileAttributes.Directory) == 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            string physicalPath =
                CanonicalVaultDirectoryResolver.ResolveDirectory(
                    fullRestoreStagingRoot);

            if (!string.Equals(
                    fullRestoreStagingRoot,
                    physicalPath,
                    StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            // Never recursively delete or adopt entries that this operation
            // did not create. A concurrent or unexpected child prevents removal.
            bool isEmpty;

            using (IEnumerator<string> entries =
                   Directory.EnumerateFileSystemEntries(
                       fullRestoreStagingRoot).GetEnumerator())
            {
                isEmpty = !entries.MoveNext();
            }

            if (!isEmpty)
            {
                return false;
            }

            Directory.Delete(
                fullRestoreStagingRoot,
                recursive: false);

            return true;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch
        {
            // Cleanup must not replace the original staging failure.
            return false;
        }
    }

    /// <summary>
    /// Verifies that a directory is a regular physical directory and that
    /// resolving it does not redirect the path through a reparse point.
    /// </summary>
    private static void EnsurePhysicalDirectory(
        string directoryPath)
    {
        FileAttributes attributes =
            File.GetAttributes(directoryPath);

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore staging or source directory is not a supported physical directory.");
        }

        string fullPath =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(directoryPath));

        string physicalPath =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                fullPath);

        if (!string.Equals(
                fullPath,
                physicalPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A restore staging or source directory resolves through an unsupported path alias.");
        }
    }

    /// <summary>
    /// Resolves a manifest-relative component path beneath the supplied root
    /// and rejects any path that escapes that directory.
    /// </summary>
    private static string ResolveComponentPath(
        string rootDirectory,
        string relativePath)
    {
        string operatingSystemRelativePath =
            relativePath.Replace(
                '/',
                Path.DirectorySeparatorChar);

        string fullRoot =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(rootDirectory));

        string fullComponentPath =
            Path.GetFullPath(
                Path.Combine(
                    fullRoot,
                    operatingSystemRelativePath));

        if (!IsSameOrDescendant(
                fullComponentPath,
                fullRoot) ||
            string.Equals(
                fullComponentPath,
                fullRoot,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A backup component path escapes its containing directory.");
        }

        return fullComponentPath;
    }

    /// <summary>
    /// Determines whether a candidate path is the same as or nested beneath
    /// the specified parent directory.
    /// </summary>
    private static bool IsSameOrDescendant(
        string candidatePath,
        string parentDirectory)
    {
        string relativePath =
            Path.GetRelativePath(
                parentDirectory,
                candidatePath);

        return relativePath == "." ||
               (!Path.IsPathRooted(relativePath) &&
                relativePath != ".." &&
                !relativePath.StartsWith(
                    $"..{Path.DirectorySeparatorChar}",
                    StringComparison.Ordinal));
    }

    /// <summary>
    /// Reads a regular file into a bounded buffer.
    /// </summary>
    private static async Task<byte[]> ReadBoundedFileAsync(
        string filePath,
        long maximumBytes,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using FileStream stream =
            OpenRegularFileRead(
                filePath);

        if (stream.Length <= 0 ||
            stream.Length > maximumBytes)
        {
            throw new InvalidDataException(
                "A restore source file exceeds its supported size boundary.");
        }

        byte[] content =
            new byte[checked((int)stream.Length)];

        try
        {
            await ReadExactlyAsync(
                stream,
                content,
                cancellationToken).ConfigureAwait(false);

            if (stream.Position != stream.Length)
            {
                throw new InvalidDataException(
                    "A restore source file changed while it was being read.");
            }

            return content;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(
                content);

            throw;
        }
    }

    /// <summary>
    /// Reads a protected key artifact and verifies its exact manifest size
    /// and SHA-256 digest before it is supplied to key recovery.
    /// </summary>
    private static async Task<byte[]> ReadProtectedKeyArtifactAsync(
        string filePath,
        VaultBackupComponentDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        if (descriptor.SizeBytes <= 0 ||
            descriptor.SizeBytes > MaximumProtectedKeyArtifactBytes)
        {
            throw new InvalidDataException(
                "A protected key-recovery artifact exceeds its supported size boundary.");
        }

        byte[] content =
            await ReadBoundedFileAsync(
                filePath,
                MaximumProtectedKeyArtifactBytes,
                cancellationToken).ConfigureAwait(false);

        try
        {
            if (content.LongLength != descriptor.SizeBytes)
            {
                throw new InvalidDataException(
                    "A protected key-recovery artifact has an unexpected size.");
            }

            byte[] actualDigest =
                SHA256.HashData(content);

            try
            {
                EnsureDigestMatches(
                    actualDigest,
                    descriptor.Sha256,
                    "A protected key-recovery artifact failed integrity verification.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    actualDigest);
            }

            return content;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(
                content);

            throw;
        }
    }

    /// <summary>
    /// Copies one declared filesystem component into a new candidate file.
    /// </summary>
    /// <param name="sourcePath">The regular source component path.</param>
    /// <param name="destinationPath">The new candidate component path.</param>
    /// <param name="descriptor">The authoritative manifest component descriptor.</param>
    /// <param name="ownedFiles">The operation-owned candidate files.</param>
    /// <param name="cancellationToken">The token used to cancel copying.</param>
    private static async Task CopyComponentAsync(
        string sourcePath,
        string destinationPath,
        VaultBackupComponentDescriptor descriptor,
        List<string> ownedFiles,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using FileStream source =
            OpenRegularFileRead(
                sourcePath);

        await CopyComponentFromStreamAsync(
            source,
            destinationPath,
            descriptor,
            ownedFiles,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Copies a validated backup component stream into a new candidate file
    /// while computing and verifying its exact size and SHA-256 digest.
    /// </summary>
    /// <param name="source">The source component stream. The caller owns its lifetime.</param>
    /// <param name="destinationPath">The new candidate component path.</param>
    /// <param name="descriptor">The authoritative manifest component descriptor.</param>
    /// <param name="ownedFiles">The operation-owned candidate files.</param>
    /// <param name="cancellationToken">The token used to cancel copying.</param>
    /// <exception cref="InvalidDataException">
    /// Thrown when the source size or copied digest differs from the manifest.
    /// </exception>
    private static async Task CopyComponentFromStreamAsync(
        Stream source,
        string destinationPath,
        VaultBackupComponentDescriptor descriptor,
        List<string> ownedFiles,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(source);

        cancellationToken.ThrowIfCancellationRequested();

        if (descriptor.SizeBytes <= 0)
        {
            throw new InvalidDataException(
                "A backup component has an invalid declared size.");
        }

        if (source.CanSeek &&
            source.Length - source.Position != descriptor.SizeBytes)
        {
            throw new InvalidDataException(
                "A backup component size does not match its manifest descriptor.");
        }

        string? destinationParent =
            Path.GetDirectoryName(destinationPath);

        if (string.IsNullOrWhiteSpace(destinationParent))
        {
            throw new InvalidDataException(
                "A candidate component path has no containing directory.");
        }

        EnsurePhysicalDirectory(
            destinationParent);

        await using var destination =
            new FileStream(
                destinationPath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                CopyBufferSize,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan |
                FileOptions.WriteThrough);

        // FileMode.CreateNew establishes ownership. Record the path immediately
        // so a failed or cancelled copy can remove its partial output safely.
        ownedFiles.Add(
            destinationPath);

        using IncrementalHash hash =
            IncrementalHash.CreateHash(
                HashAlgorithmName.SHA256);

        byte[] buffer =
            new byte[CopyBufferSize];

        long copiedBytes = 0;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int bytesRead =
                    await source.ReadAsync(
                        buffer.AsMemory(),
                        cancellationToken).ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    break;
                }

                if (copiedBytes > descriptor.SizeBytes - bytesRead)
                {
                    throw new InvalidDataException(
                        "A backup component exceeds its declared size.");
                }

                hash.AppendData(
                    buffer,
                    0,
                    bytesRead);

                await destination.WriteAsync(
                    buffer.AsMemory(0, bytesRead),
                    cancellationToken).ConfigureAwait(false);

                copiedBytes += bytesRead;
            }

            if (copiedBytes != descriptor.SizeBytes ||
                (source.CanSeek && source.Position != source.Length))
            {
                throw new InvalidDataException(
                    "A backup component changed or was truncated during staging.");
            }

            byte[] actualDigest =
                hash.GetHashAndReset();

            try
            {
                EnsureDigestMatches(
                    actualDigest,
                    descriptor.Sha256,
                    "A copied backup component failed integrity verification.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    actualDigest);
            }

            await destination.FlushAsync(
                cancellationToken).ConfigureAwait(false);

            destination.Flush(
                flushToDisk: true);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                buffer);
        }
    }

    /// <summary>
    /// Writes a new file without replacing an existing filesystem entry.
    /// </summary>
    private static async Task WriteNewFileAsync(
        string filePath,
        ReadOnlyMemory<byte> content,
        List<string> ownedFiles,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string? parentDirectory =
            Path.GetDirectoryName(filePath);

        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            throw new InvalidDataException(
                "A candidate file path has no containing directory.");
        }

        EnsurePhysicalDirectory(
            parentDirectory);

        await using var stream =
            new FileStream(
                filePath,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                CopyBufferSize,
                FileOptions.Asynchronous |
                FileOptions.WriteThrough);

        ownedFiles.Add(
            filePath);

        await stream.WriteAsync(
            content,
            cancellationToken).ConfigureAwait(false);

        await stream.FlushAsync(
            cancellationToken).ConfigureAwait(false);

        stream.Flush(
            flushToDisk: true);
    }

    /// <summary>
    /// Revalidates the candidate inventory after database migration.
    /// The original database digest is deliberately excluded because supported
    /// migrations and backfills are expected to change database bytes.
    /// </summary>
    private static async Task ValidateCandidateAfterDatabaseMigrationAsync(
        string candidateDirectory,
        byte[] serializedManifest,
        VaultBackupManifest manifest,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        EnsurePhysicalDirectory(
            candidateDirectory);

        string manifestPath =
            Path.Combine(
                candidateDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        byte[] candidateManifest =
            await ReadBoundedFileAsync(
                manifestPath,
                MaximumManifestBytes,
                cancellationToken).ConfigureAwait(false);

        try
        {
            if (!candidateManifest.AsSpan().SequenceEqual(
                    serializedManifest))
            {
                throw new InvalidDataException(
                    "The candidate manifest changed during database initialization.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                candidateManifest);
        }

        var actualFiles =
            new HashSet<string>(
                StringComparer.Ordinal);

        var actualDirectories =
            new HashSet<string>(
                StringComparer.Ordinal);

        CollectCandidateEntries(
            candidateDirectory,
            string.Empty,
            actualFiles,
            actualDirectories);

        HashSet<string> expectedFiles =
        [
            VaultBackupStagedSetValidator.ManifestFileName,
            .. manifest.Components.Select(
                component => component.RelativePath)
        ];

        HashSet<string> expectedDirectories =
        [
            "Database",
            "Documents",
            "Security"
        ];

        if (!actualFiles.SetEquals(expectedFiles))
        {
            throw new InvalidDataException(
                "The candidate contains missing or unexpected files after database initialization.");
        }

        if (!actualDirectories.SetEquals(expectedDirectories))
        {
            throw new InvalidDataException(
                "The candidate contains missing, unexpected or nested directories after database initialization.");
        }

        foreach (VaultBackupComponentDescriptor component
                 in manifest.Components)
        {
            cancellationToken.ThrowIfCancellationRequested();

            if (component.Kind ==
                VaultBackupComponentKind.DatabaseSnapshot)
            {
                continue;
            }

            string componentPath =
                ResolveComponentPath(
                    candidateDirectory,
                    component.RelativePath);

            await VerifyComponentAsync(
                componentPath,
                component,
                cancellationToken).ConfigureAwait(false);
        }

        string databasePath =
            ResolveComponentPath(
                candidateDirectory,
                VaultBackupComponentPaths.DatabaseSnapshot);

        await using FileStream databaseStream =
            OpenRegularFileRead(
                databasePath);

        if (databaseStream.Length <= 0)
        {
            throw new InvalidDataException(
                "The initialized candidate database is empty.");
        }
    }

    /// <summary>
    /// Inventories the candidate directory tree without following reparse
    /// points. Relative paths use forward slashes to match manifest paths.
    /// </summary>
    private static void CollectCandidateEntries(
        string directoryPath,
        string relativeDirectoryPath,
        HashSet<string> files,
        HashSet<string> directories)
    {
        EnsurePhysicalDirectory(
            directoryPath);

        foreach (string entryPath
                 in Directory.EnumerateFileSystemEntries(directoryPath))
        {
            FileAttributes attributes =
                File.GetAttributes(entryPath);

            if ((attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The restore candidate contains an unsupported reparse point.");
            }

            string entryName =
                Path.GetFileName(entryPath) ?? string.Empty;

            if (string.IsNullOrWhiteSpace(entryName))
            {
                throw new InvalidDataException(
                    "The restore candidate contains an invalid filesystem entry.");
            }

            string relativePath =
                string.IsNullOrEmpty(relativeDirectoryPath)
                    ? entryName
                    : $"{relativeDirectoryPath}/{entryName}";

            if ((attributes & FileAttributes.Directory) != 0)
            {
                directories.Add(
                    relativePath);

                CollectCandidateEntries(
                    entryPath,
                    relativePath,
                    files,
                    directories);
            }
            else
            {
                files.Add(
                    relativePath);
            }
        }
    }

    /// <summary>
    /// Verifies the exact length and SHA-256 digest of a candidate component.
    /// </summary>
    private static async Task VerifyComponentAsync(
        string componentPath,
        VaultBackupComponentDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        await using FileStream stream =
            OpenRegularFileRead(
                componentPath);

        if (stream.Length != descriptor.SizeBytes)
        {
            throw new InvalidDataException(
                "A staged candidate component has an unexpected size.");
        }

        using IncrementalHash hash =
            IncrementalHash.CreateHash(
                HashAlgorithmName.SHA256);

        byte[] buffer =
            new byte[CopyBufferSize];

        long totalBytes = 0;

        try
        {
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int bytesRead =
                    await stream.ReadAsync(
                        buffer.AsMemory(),
                        cancellationToken).ConfigureAwait(false);

                if (bytesRead == 0)
                {
                    break;
                }

                hash.AppendData(
                    buffer,
                    0,
                    bytesRead);

                totalBytes += bytesRead;
            }

            if (totalBytes != descriptor.SizeBytes ||
                stream.Position != stream.Length)
            {
                throw new InvalidDataException(
                    "A staged candidate component changed during verification.");
            }

            byte[] actualDigest =
                hash.GetHashAndReset();

            try
            {
                EnsureDigestMatches(
                    actualDigest,
                    descriptor.Sha256,
                    "A staged candidate component failed integrity verification.");
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    actualDigest);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                buffer);
        }
    }

    /// <summary>
    /// Opens the candidate database with a temporary copy of the recovered
    /// database key and reads its document identities and plaintext hashes.
    /// </summary>
    private static async Task<Dictionary<Guid, string>> ReadCandidateDocumentHashesAsync(
        string candidateDatabasePath,
        EncryptionKeyMaterial databaseKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        byte[] databaseKeyCopy =
            [.. databaseKey.KeyBytes];

        DeskVaultDbContext dbContext;

        try
        {
            // The explicit factory overload does not take ownership of this
            // caller buffer. Clear the temporary copy after context creation.
            dbContext =
                EncryptedDeskVaultDbContextFactory.CreateDbContext(
                    candidateDatabasePath,
                    databaseKeyCopy);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseKeyCopy);
        }

        await using (dbContext)
        {
            var documents =
                await dbContext.Documents
                    .AsNoTracking()
                    .Select(document => new
                    {
                        document.Id,
                        document.Sha256Hash
                    })
                    .ToListAsync(
                        cancellationToken)
                    .ConfigureAwait(false);

            var result =
                new Dictionary<Guid, string>();

            foreach (var document in documents)
            {
                cancellationToken.ThrowIfCancellationRequested();

                if (document.Id == Guid.Empty ||
                    !IsSha256(document.Sha256Hash) ||
                    !result.TryAdd(
                        document.Id,
                        document.Sha256Hash))
                {
                    throw new InvalidDataException(
                        "The candidate database contains an invalid document identity or plaintext hash.");
                }
            }

            return result;
        }
    }

    /// <summary>
    /// Requires the database document inventory to match the document
    /// artifact identities declared by the validated backup manifest.
    /// </summary>
    private static void ValidateCandidateDocumentInventory(
        VaultBackupManifest manifest,
        Dictionary<Guid, string> candidateDocumentHashes)
    {
        HashSet<Guid> manifestDocumentIds =
            [.. manifest.Components
                .Where(component =>
                    component.Kind == VaultBackupComponentKind.DocumentArtifact)
                .Select(component =>
                    component.DocumentId
                    ?? throw new InvalidDataException(
                        "A document artifact component is missing its document identity."))];

        if (!manifestDocumentIds.SetEquals(
                candidateDocumentHashes.Keys))
        {
            throw new InvalidDataException(
                "The candidate database document identities do not match the backup document artifact inventory.");
        }
    }

    /// <summary>
    /// Authenticates every candidate document artifact with the recovered
    /// document key and compares its streamed plaintext SHA-256 digest with
    /// the corresponding candidate database value.
    /// </summary>
    private async Task VerifyCandidateDocumentArtifactsAsync(
        string candidateDirectory,
        string documentsDirectory,
        VaultBackupManifest manifest,
        Dictionary<Guid, string> candidateDocumentHashes,
        EncryptionKeyMaterial documentKey,
        CancellationToken cancellationToken,
        IProgress<RestoreVaultProgress>? progress = null)
    {
        var documentKeyService =
            new RecoveredDocumentEncryptionKeyService(
                documentKey);

        // The normal registered DocumentEncryptionService uses canonical-key
        // retrieval. This instance instead receives a fresh clone of the
        // recovered key for every decrypt operation.
        var documentEncryptionService =
            new DocumentEncryptionService(
                documentKeyService,
                _documentEncryptionLogger);

        VaultBackupComponentDescriptor[] documentComponents =
            [.. manifest.Components.Where(
                component =>
                    component.Kind == VaultBackupComponentKind.DocumentArtifact)];

        VaultOperationProgressReporter.ReportSafely(
            progress,
            new RestoreVaultProgress(
                RestoreVaultProgressStage.ValidatingBackup,
                canCancel: true,
                completedDocuments: 0,
                totalDocuments: documentComponents.Length),
            _logger,
            operationName: "Vault restore",
            stageName: "document-artifact.verify");

        int completedDocuments = 0;

        foreach (VaultBackupComponentDescriptor component in documentComponents)
        {
            cancellationToken.ThrowIfCancellationRequested();

            Guid documentId =
                component.DocumentId
                ?? throw new InvalidDataException(
                    "A document artifact component is missing its document identity.");

            if (!candidateDocumentHashes.TryGetValue(
                    documentId,
                    out string? expectedPlaintextHash))
            {
                throw new InvalidDataException(
                    "A document artifact has no matching candidate database record.");
            }

            string relativePath =
                VaultBackupComponentPaths.GetDocumentArtifactPath(
                    documentId);

            if (!string.Equals(
                    component.RelativePath,
                    relativePath,
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "A document artifact does not use its canonical document identity path.");
            }

            string artifactPath =
                ResolveComponentPath(
                    candidateDirectory,
                    relativePath);

            string? artifactParent =
                Path.GetDirectoryName(artifactPath);

            if (string.IsNullOrWhiteSpace(artifactParent) ||
                !string.Equals(
                    Path.GetFullPath(artifactParent),
                    Path.GetFullPath(documentsDirectory),
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "A document artifact resolves outside the candidate Documents directory.");
            }

            await using FileStream artifactStream =
                OpenRegularFileRead(
                    artifactPath);

            if (artifactStream.Length <= 0 ||
                artifactStream.Length != component.SizeBytes)
            {
                throw new InvalidDataException(
                    "A candidate document artifact has an unexpected size.");
            }

            using var hashingDestination =
                new HashingWriteStream();

            // Plaintext is streamed only into the hashing sink. It is never
            // materialized as a file or retained as a complete buffer.
            await documentEncryptionService.DecryptAsync(
                artifactStream,
                hashingDestination,
                documentId,
                cancellationToken,
                maximumPlaintextBytes: artifactStream.Length).ConfigureAwait(false);

            byte[] actualPlaintextHash =
                hashingDestination.GetHashAndReset();

            byte[] expectedPlaintextHashBytes;

            try
            {
                expectedPlaintextHashBytes =
                    Convert.FromHexString(
                        expectedPlaintextHash);
            }
            catch (FormatException exception)
            {
                CryptographicOperations.ZeroMemory(
                    actualPlaintextHash);

                throw new InvalidDataException(
                    "A candidate database document hash is not valid hexadecimal data.",
                    exception);
            }

            try
            {
                if (!CryptographicOperations.FixedTimeEquals(
                        actualPlaintextHash,
                        expectedPlaintextHashBytes))
                {
                    throw new InvalidDataException(
                        "A candidate encrypted document does not match its database plaintext hash.");
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    actualPlaintextHash);

                CryptographicOperations.ZeroMemory(
                    expectedPlaintextHashBytes);
            }

            // Report only after both digest buffers have been cleared and the
            // candidate database hash has been matched successfully.
            completedDocuments++;
            VaultOperationProgressReporter.ReportSafely(
                progress,
                new RestoreVaultProgress(
                    RestoreVaultProgressStage.ValidatingBackup,
                    canCancel: true,
                    completedDocuments: completedDocuments,
                    totalDocuments: documentComponents.Length),
                _logger,
                operationName: "Vault restore",
                stageName: "document-artifact.verify");
        }
    }

    /// <summary>
    /// Gets one required component of the specified kind from a validated
    /// manifest.
    /// </summary>
    private static VaultBackupComponentDescriptor GetRequiredComponent(
        VaultBackupManifest manifest,
        VaultBackupComponentKind kind)
    {
        VaultBackupComponentDescriptor[] matches =
            [.. manifest.Components.Where(component => component.Kind == kind)];

        if (matches.Length != 1)
        {
            throw new InvalidDataException(
                "The backup manifest does not contain exactly one required component.");
        }

        return matches[0];
    }

    /// <summary>
    /// Confirms that source and staged manifests identify the same backup
    /// and logical vault.
    /// </summary>
    private static void EnsureSameBackupIdentity(
        VaultBackupManifest expected,
        VaultBackupManifest actual)
    {
        if (expected.BackupId != actual.BackupId ||
            !string.Equals(
                expected.VaultIdentity,
                actual.VaultIdentity,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The staged manifest identity does not match the source backup.");
        }
    }

    /// <summary>
    /// Requires the supplied digest to match a valid SHA-256 value in the
    /// component descriptor.
    /// </summary>
    private static void EnsureDigestMatches(
        byte[] actualDigest,
        string expectedDigest,
        string failureMessage)
    {
        if (!IsSha256(expectedDigest))
        {
            throw new InvalidDataException(
                "A backup component contains an invalid SHA-256 descriptor.");
        }

        byte[] expectedDigestBytes;

        try
        {
            expectedDigestBytes =
                Convert.FromHexString(
                    expectedDigest);
        }
        catch (FormatException exception)
        {
            throw new InvalidDataException(
                "A backup component contains an invalid SHA-256 descriptor.",
                exception);
        }

        try
        {
            if (!CryptographicOperations.FixedTimeEquals(
                    actualDigest,
                    expectedDigestBytes))
            {
                throw new InvalidDataException(
                    failureMessage);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                expectedDigestBytes);
        }
    }

    /// <summary>
    /// Determines whether the supplied value is exactly a 64-character
    /// hexadecimal SHA-256 representation.
    /// </summary>
    private static bool IsSha256(
        string? value)
    {
        return value is not null &&
               value.Length == 64 &&
               value.All(Uri.IsHexDigit);
    }

    /// <summary>
    /// Reads exactly the requested number of bytes or fails when the source
    /// stream ends before the buffer is full.
    /// </summary>
    private static async Task ReadExactlyAsync(
        Stream source,
        Memory<byte> destination,
        CancellationToken cancellationToken)
    {
        int offset = 0;

        while (offset < destination.Length)
        {
            int bytesRead =
                await source.ReadAsync(
                    destination[offset..],
                    cancellationToken).ConfigureAwait(false);

            if (bytesRead == 0)
            {
                throw new EndOfStreamException(
                    "A restore source file is truncated.");
            }

            offset += bytesRead;
        }
    }

    /// <summary>
    /// Converts a fully qualified filesystem path to the Win32 extended-length
    /// form when it exceeds the traditional MAX_PATH boundary.
    /// </summary>
    /// <param name="filePath">
    /// The fully qualified filesystem path to pass to a native Windows API.
    /// </param>
    /// <returns>
    /// A normalized path with extended-length syntax when required.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the path is not valid.
    /// </exception>
    private static string GetExtendedLengthWin32Path(
        string filePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            filePath);

        string fullPath =
            Path.GetFullPath(filePath);

        const int WindowsMaxPathLength = 260;

        if (fullPath.Length < WindowsMaxPathLength ||
            fullPath.StartsWith(
                @"\\?\",
                StringComparison.OrdinalIgnoreCase))
        {
            return fullPath;
        }

        // Device namespace paths are not valid restore component paths.
        if (fullPath.StartsWith(
                @"\\.\",
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A restore component path uses an unsupported device namespace.");
        }

        // Extended UNC paths use the UNC-specific prefix.
        if (fullPath.StartsWith(
                @"\\",
                StringComparison.Ordinal))
        {
            return @"\\?\UNC\" + fullPath[2..];
        }

        // Drive-qualified paths use the standard extended-length prefix.
        return @"\\?\" + fullPath;
    }

    /// <summary>
    /// Opens an existing regular file for asynchronous read-only access
    /// without following a final-component reparse point.
    /// </summary>
    private static FileStream OpenRegularFileRead(
        string filePath)
    {
        string? parentDirectory =
            Path.GetDirectoryName(filePath);

        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            throw new InvalidDataException(
                "A restore file path has no containing directory.");
        }

        EnsurePhysicalDirectory(
            parentDirectory);

        string nativeFilePath =
            GetExtendedLengthWin32Path(
                filePath);

        SafeFileHandle handle =
            CreateFileW(
                nativeFilePath,
                GenericRead,
                FileShareRead,
                nint.Zero,
                OpenExisting,
                FileFlagOpenReparsePoint |
                FileFlagOverlapped |
                FileFlagSequentialScan,
                nint.Zero);

        if (handle.IsInvalid)
        {
            int errorCode =
                Marshal.GetLastPInvokeError();

            handle.Dispose();

            throw new IOException(
                "A restore source file could not be opened safely.",
                new Win32Exception(errorCode));
        }

        try
        {
            if (!GetFileInformationByHandleEx(
                    handle,
                    FileAttributeTagInfo,
                    out FileAttributeTagInformation fileInformation,
                    FileAttributeTagInformationSize))
            {
                int errorCode =
                    Marshal.GetLastPInvokeError();

                throw new IOException(
                    "A restore source file's filesystem attributes could not be verified.",
                    new Win32Exception(errorCode));
            }

            FileAttributes attributes =
                (FileAttributes)fileInformation.FileAttributes;

            if ((attributes & FileAttributes.Directory) != 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "A restore component is not a supported regular file.");
            }

            // The SafeFileHandle is transferred to FileStream on success.
            return new FileStream(
                handle,
                FileAccess.Read,
                CopyBufferSize,
                isAsync: true);
        }
        catch
        {
            handle.Dispose();

            throw;
        }
    }

    /// <summary>
    /// Creates a directory exclusively and records ownership only after
    /// the Windows API confirms successful creation.
    /// </summary>
    private static void CreateOwnedDirectory(
        string directoryPath,
        List<string> ownedDirectories)
    {
        string? parentDirectory =
            Path.GetDirectoryName(directoryPath);

        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            throw new InvalidDataException(
                "A restore directory has no containing directory.");
        }

        EnsurePhysicalDirectory(
            parentDirectory);

        if (!CreateDirectoryW(
                directoryPath,
                nint.Zero))
        {
            int errorCode =
                Marshal.GetLastPInvokeError();

            throw new IOException(
                "A unique restore candidate directory could not be created.",
                new Win32Exception(errorCode));
        }

        ownedDirectories.Add(
            directoryPath);
    }

    /// <summary>
    /// Deletes only explicitly recorded candidate files and empty directories.
    /// The shared restore staging parent is never deleted.
    /// </summary>
    private static bool TryDeleteOwnedCandidate(
        string candidateDirectory,
        string restoreStagingRoot,
        IReadOnlyList<string> ownedFiles,
        IReadOnlyList<string> ownedDirectories)
    {
        if (ownedDirectories.Count == 0)
        {
            return true;
        }

        if (!string.Equals(
                ownedDirectories[0],
                candidateDirectory,
                StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (!AreOwnedDirectoriesSafe(
                ownedDirectories,
                restoreStagingRoot))
        {
            return false;
        }

        bool filesDeleted =
            TryDeleteOwnedFiles(
                ownedFiles,
                ownedDirectories,
                restoreStagingRoot);

        bool directoriesDeleted =
            TryDeleteOwnedDirectories(
                ownedDirectories,
                restoreStagingRoot);

        return filesDeleted && directoriesDeleted;
    }

    /// <summary>
    /// Revalidates the shared parent and every surviving candidate directory.
    /// </summary>
    private static bool AreOwnedDirectoriesSafe(
        IReadOnlyList<string> ownedDirectories,
        string restoreStagingRoot)
    {
        if (!IsPhysicalDirectorySafe(
                restoreStagingRoot))
        {
            return false;
        }

        foreach (string directoryPath in ownedDirectories)
        {
            FileAttributes attributes;

            try
            {
                attributes =
                    File.GetAttributes(directoryPath);
            }
            catch (FileNotFoundException)
            {
                continue;
            }
            catch (DirectoryNotFoundException)
            {
                continue;
            }
            catch
            {
                return false;
            }

            if ((attributes & FileAttributes.Directory) == 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0 ||
                !IsPhysicalDirectorySafe(directoryPath))
            {
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Returns true only when the directory remains a regular physical
    /// directory at the same path.
    /// </summary>
    private static bool IsPhysicalDirectorySafe(
        string directoryPath)
    {
        try
        {
            FileAttributes attributes =
                File.GetAttributes(directoryPath);

            if ((attributes & FileAttributes.Directory) == 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            string fullPath =
                Path.TrimEndingDirectorySeparator(
                    Path.GetFullPath(directoryPath));

            string physicalPath =
                CanonicalVaultDirectoryResolver.ResolveDirectory(
                    fullPath);

            return string.Equals(
                fullPath,
                physicalPath,
                StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Deletes only the explicitly recorded regular files, revalidating
    /// their parent directories before each deletion.
    /// </summary>
    private static bool TryDeleteOwnedFiles(
        IReadOnlyList<string> ownedFiles,
        IReadOnlyList<string> ownedDirectories,
        string restoreStagingRoot)
    {
        bool succeeded = true;

        for (int index = ownedFiles.Count - 1;
             index >= 0;
             index--)
        {
            if (!AreOwnedDirectoriesSafe(
                    ownedDirectories,
                    restoreStagingRoot))
            {
                return false;
            }

            string filePath =
                ownedFiles[index];

            if (!TryDeleteOwnedFile(
                    filePath))
            {
                succeeded = false;
            }
        }

        return succeeded;
    }

    /// <summary>
    /// Deletes one explicitly owned regular file. Missing files are treated
    /// as already cleaned; directories and reparse points are never removed.
    /// </summary>
    private static bool TryDeleteOwnedFile(
        string filePath)
    {
        try
        {
            FileAttributes attributes =
                File.GetAttributes(filePath);

            if ((attributes & FileAttributes.Directory) != 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                return false;
            }

            File.Delete(
                filePath);

            return true;
        }
        catch (FileNotFoundException)
        {
            return true;
        }
        catch (DirectoryNotFoundException)
        {
            return true;
        }
        catch
        {
            return false;
        }
    }

    /// <summary>
    /// Removes only operation-owned directories, from children to parent,
    /// without recursive deletion or adoption of unknown entries.
    /// </summary>
    private static bool TryDeleteOwnedDirectories(
        IReadOnlyList<string> ownedDirectories,
        string restoreStagingRoot)
    {
        bool succeeded = true;

        for (int index = ownedDirectories.Count - 1;
             index >= 0;
             index--)
        {
            if (!AreOwnedDirectoriesSafe(
                    ownedDirectories,
                    restoreStagingRoot))
            {
                return false;
            }

            string directoryPath =
                ownedDirectories[index];

            try
            {
                Directory.Delete(
                    directoryPath,
                    recursive: false);
            }
            catch (DirectoryNotFoundException)
            {
                // Another cleanup action already removed this owned directory.
            }
            catch
            {
                // A non-empty or inaccessible directory is left untouched.
                succeeded = false;
            }
        }

        return succeeded;
    }

    /// <summary>
    /// Supplies the document decryption service with a fresh, caller-owned
    /// copy of the recovered document key for every retrieval.
    /// </summary>
    private sealed class RecoveredDocumentEncryptionKeyService
        : IEncryptionKeyService
    {
        private readonly EncryptionKeyMaterial _recoveredKey;

        /// <summary>
        /// Initializes the adapter around the operation-owned recovered key.
        /// </summary>
        public RecoveredDocumentEncryptionKeyService(
            EncryptionKeyMaterial recoveredKey)
        {
            ArgumentNullException.ThrowIfNull(
                recoveredKey);

            _recoveredKey =
                recoveredKey;
        }

        /// <inheritdoc />
        public Task<EncryptionKeyMaterial> GetKeyAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            byte[] keyCopy =
                [.. _recoveredKey.KeyBytes];

            try
            {
                // DocumentEncryptionService clears the returned key buffer.
                // A fresh copy prevents it from clearing the recovery result.
                var keyMaterial =
                    new EncryptionKeyMaterial(
                        keyCopy,
                        _recoveredKey.KeyId,
                        _recoveredKey.KeyVersion);

                return Task.FromResult(
                    keyMaterial);
            }
            catch
            {
                CryptographicOperations.ZeroMemory(
                    keyCopy);

                throw;
            }
        }
    }

    /// <summary>
    /// Opens a Windows file handle using the requested access, sharing, creation, and file attributes.
    /// </summary>
    /// <param name="fileName">
    /// The path of the file or directory to open.
    /// </param>
    /// <param name="desiredAccess">
    /// The requested access rights.
    /// </param>
    /// <param name="shareMode">
    /// The permitted sharing modes.
    /// </param>
    /// <param name="securityAttributes">
    /// The optional native security-attributes pointer.
    /// </param>
    /// <param name="creationDisposition">
    /// The requested creation or open behavior.
    /// </param>
    /// <param name="flagsAndAttributes">
    /// The file attributes and handle flags.
    /// </param>
    /// <param name="templateFile">
    /// An optional template-file handle.
    /// </param>
    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "CreateFileW",
        StringMarshalling = StringMarshalling.Utf16,
        SetLastError = true)]
    private static partial SafeFileHandle CreateFileW(
        string fileName,
        uint desiredAccess,
        uint shareMode,
        nint securityAttributes,
        uint creationDisposition,
        uint flagsAndAttributes,
        nint templateFile);

    /// <summary>
    /// Retrieves the requested metadata for an already-open Windows file handle.
    /// </summary>
    /// <param name="fileHandle">
    /// The handle identifying the file or directory.
    /// </param>
    /// <param name="fileInformationClass">
    /// The Win32 information class to retrieve.
    /// </param>
    /// <param name="fileInformation">
    /// Receives the requested file-attribute and reparse-tag information.
    /// </param>
    /// <param name="bufferSize">
    /// The size of the output structure in bytes.
    /// </param>
    /// <returns>
    /// true when the metadata query succeeds; otherwise false.
    /// </returns>
    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "GetFileInformationByHandleEx",
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetFileInformationByHandleEx(
        SafeFileHandle fileHandle,
        int fileInformationClass,
        out FileAttributeTagInformation fileInformation,
        uint bufferSize);

    /// <summary>
    /// Creates a directory using the supplied Win32 security attributes.
    /// </summary>
    /// <param name="directoryPath">
    /// The full path of the directory to create.
    /// </param>
    /// <param name="securityAttributes">
    /// The optional native security-attributes pointer.
    /// </param>
    /// <returns>
    /// true when the directory is created; otherwise false.
    /// </returns>
    [LibraryImport(
        "kernel32.dll",
        EntryPoint = "CreateDirectoryW",
        StringMarshalling = StringMarshalling.Utf16,
        SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CreateDirectoryW(
        string directoryPath,
        nint securityAttributes);

    /// <summary>
    /// Represents the Windows FILE_ATTRIBUTE_TAG_INFO structure.
    /// </summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct FileAttributeTagInformation
    {
        public uint FileAttributes;

        public uint ReparseTag;
    }
}
