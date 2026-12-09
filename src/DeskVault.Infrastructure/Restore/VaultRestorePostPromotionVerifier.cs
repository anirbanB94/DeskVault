using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Verifies that a promoted candidate is usable and matches its validated
/// database, document-artifact and protected-key recovery metadata.
/// </summary>
/// <remarks>
/// The caller must hold exclusive whole-vault maintenance ownership.
///
/// Verification never provisions or retrieves canonical encryption keys.
/// It recovers the existing key pair from the promoted protected artifacts,
/// opens the canonical database through the explicit-path context factory,
/// and clears all temporary plaintext key buffers.
///
/// The verifier does not modify the promoted database or apply migrations.
/// </remarks>
internal sealed class VaultRestorePostPromotionVerifier
{
    private const long MaximumProtectedKeyArtifactBytes =
        1024L * 1024;

    private readonly IVaultKeyRecoveryService _keyRecoveryService;
    private readonly EncryptedDeskVaultDbContextFactory _databaseContextFactory;

    /// <summary>
    /// Initializes the post-promotion verifier.
    /// </summary>
    /// <param name="keyRecoveryService">
    /// Recovers and validates the existing protected document and database keys.
    /// </param>
    /// <param name="databaseContextFactory">
    /// Opens the canonical encrypted database using an explicit path and
    /// caller-owned recovered database-key buffer.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// A required dependency is null.
    /// </exception>
    public VaultRestorePostPromotionVerifier(
        IVaultKeyRecoveryService keyRecoveryService,
        EncryptedDeskVaultDbContextFactory databaseContextFactory)
    {
        ArgumentNullException.ThrowIfNull(keyRecoveryService);
        ArgumentNullException.ThrowIfNull(databaseContextFactory);

        _keyRecoveryService = keyRecoveryService;
        _databaseContextFactory = databaseContextFactory;
    }

    /// <summary>
    /// Verifies the complete promoted vault against the requested candidate
    /// and the durable restore journal.
    /// </summary>
    /// <param name="journal">
    /// The operation journal in PostPromotionVerificationStarted.
    /// </param>
    /// <param name="requestedCandidate">
    /// The fully staged requested candidate whose components were promoted.
    /// </param>
    /// <param name="paths">
    /// The deterministic canonical and candidate paths for the operation.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel verification before the operation commits.
    /// </param>
    /// <returns>
    /// A task that completes only after all post-promotion checks succeed.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A required argument is invalid.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// A canonical component, key recovery result, database inventory or
    /// filesystem path does not match the requested candidate.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The journal is not at the post-promotion verification phase, the
    /// database cannot be opened, or schema migrations remain pending.
    /// </exception>
    /// <exception cref="IOException">
    /// A required filesystem operation fails.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Verification is cancelled.
    /// </exception>
    internal async Task VerifyAsync(
        VaultRestoreJournal journal,
        VaultRestoreCandidate requestedCandidate,
        VaultRestoreOperationPaths paths,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(journal);
        ArgumentNullException.ThrowIfNull(requestedCandidate);
        ArgumentNullException.ThrowIfNull(paths);

        cancellationToken.ThrowIfCancellationRequested();

        journal.Validate();

        if (journal.Phase !=
            VaultRestoreJournalPhase.PostPromotionVerificationStarted)
        {
            throw new InvalidOperationException(
                "Post-promotion verification requires the corresponding durable journal phase.");
        }

        ValidateCandidateIdentity(
            journal,
            requestedCandidate,
            paths);

        EnsurePhysicalDirectory(
            paths.CanonicalVaultRoot);

        EnsurePhysicalDirectory(
            paths.CanonicalDocumentsDirectory);

        EnsurePhysicalDirectory(
            paths.CanonicalSecurityDirectory);

        EnsureNoSqliteSidecars(
            paths.CanonicalDatabasePath);

        // The migrated database fingerprint is the authoritative byte-level
        // identity for the requested candidate after staging.
        string databaseFingerprintBeforeOpen =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                paths.CanonicalDatabasePath,
                cancellationToken).ConfigureAwait(false);

        EnsureFingerprintMatches(
            databaseFingerprintBeforeOpen,
            journal.RequestedCandidateDatabaseSha256,
            "The promoted database does not match the requested candidate fingerprint.");

        VaultBackupManifest manifest =
            requestedCandidate.Manifest;

        ValidateManifestStructure(manifest);

        Dictionary<string, VaultBackupComponentDescriptor> expectedDocuments =
            GetExpectedDocumentDescriptors(manifest);

        VaultBackupComponentDescriptor documentKeyDescriptor =
            GetSingleComponentDescriptor(
                manifest,
                VaultBackupComponentKind.DocumentEncryptionKeyRecovery);

        VaultBackupComponentDescriptor databaseKeyDescriptor =
            GetSingleComponentDescriptor(
                manifest,
                VaultBackupComponentKind.DatabaseEncryptionKeyRecovery);

        // Validate the complete promoted artifact inventory before recovering
        // keys or opening the canonical encrypted database.
        await EnsureDirectoryMatchesManifestAsync(
            paths.CanonicalDocumentsDirectory,
            expectedDocuments,
            cancellationToken).ConfigureAwait(false);

        byte[]? protectedDocumentKeyArtifact = null;
        byte[]? protectedDatabaseKeyArtifact = null;

        try
        {
            protectedDocumentKeyArtifact =
                await ReadProtectedKeyArtifactAsync(
                    paths.CanonicalDocumentKeyPath,
                    documentKeyDescriptor,
                    cancellationToken).ConfigureAwait(false);

            protectedDatabaseKeyArtifact =
                await ReadProtectedKeyArtifactAsync(
                    paths.CanonicalDatabaseKeyPath,
                    databaseKeyDescriptor,
                    cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            // Recovery validates both promoted key artifacts as one unit.
            // This boundary never invokes provisioning or normal key retrieval.
            using VaultKeyRecoveryMaterial recoveredKeys =
                _keyRecoveryService.Recover(
                    manifest,
                    protectedDocumentKeyArtifact,
                    protectedDatabaseKeyArtifact,
                    cancellationToken);

            ValidateRecoveredKeyIdentity(
                recoveredKeys.DocumentKey,
                documentKeyDescriptor);

            ValidateRecoveredKeyIdentity(
                recoveredKeys.DatabaseKey,
                databaseKeyDescriptor);

            await VerifyCanonicalDatabaseAsync(
                paths.CanonicalDatabasePath,
                recoveredKeys.DatabaseKey,
                expectedDocuments,
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // Protected input copies and recovered keys must not outlive
            // this verification operation.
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

        cancellationToken.ThrowIfCancellationRequested();

        // Recheck promoted files after database access. This catches a
        // component change during verification before the journal can commit.
        await EnsureDirectoryMatchesManifestAsync(
            paths.CanonicalDocumentsDirectory,
            expectedDocuments,
            cancellationToken).ConfigureAwait(false);

        await VerifyProtectedKeyDescriptorAsync(
            paths.CanonicalDocumentKeyPath,
            documentKeyDescriptor,
            cancellationToken).ConfigureAwait(false);

        await VerifyProtectedKeyDescriptorAsync(
            paths.CanonicalDatabaseKeyPath,
            databaseKeyDescriptor,
            cancellationToken).ConfigureAwait(false);

        EnsureNoSqliteSidecars(
            paths.CanonicalDatabasePath);

        string databaseFingerprintAfterOpen =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                paths.CanonicalDatabasePath,
                cancellationToken).ConfigureAwait(false);

        EnsureFingerprintMatches(
            databaseFingerprintAfterOpen,
            journal.RequestedCandidateDatabaseSha256,
            "The promoted database changed during post-promotion verification.");
    }

    /// <summary>
    /// Validates that the requested candidate and its journal-derived
    /// paths identify the same restore operation and backup.
    /// </summary>
    /// <param name="journal">
    /// The durable operation identity and requested backup identity.
    /// </param>
    /// <param name="candidate">
    /// The requested candidate being verified.
    /// </param>
    /// <param name="paths">
    /// The resolved paths for the operation.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The candidate does not match its journal identity or expected location.
    /// </exception>
    private static void ValidateCandidateIdentity(
        VaultRestoreJournal journal,
        VaultRestoreCandidate candidate,
        VaultRestoreOperationPaths paths)
    {
        if (candidate.Manifest.BackupId != journal.RequestedBackupId ||
            !string.Equals(
                candidate.Manifest.VaultIdentity,
                journal.VaultIdentity,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The requested candidate does not match the restore journal identity.");
        }

        string actualCandidateDirectory =
            NormalizeDirectoryPath(
                candidate.CandidateDirectory);

        string expectedCandidateDirectory =
            NormalizeDirectoryPath(
                paths.RequestedCandidateDirectory);

        if (!string.Equals(
                actualCandidateDirectory,
                expectedCandidateDirectory,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The requested candidate does not reside in its journal-derived directory.");
        }

        if (!VaultRestoreDatabaseFingerprint.IsValidSha256(
                candidate.DatabaseSha256) ||
            !string.Equals(
                candidate.DatabaseSha256,
                journal.RequestedCandidateDatabaseSha256,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The requested candidate database fingerprint does not match the restore journal.");
        }
    }

    /// <summary>
    /// Validates the supported backup format and required component descriptors.
    /// </summary>
    /// <param name="manifest">
    /// The requested candidate manifest.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The manifest does not describe the supported recovery target or
    /// required component inventory.
    /// </exception>
    private static void ValidateManifestStructure(
        VaultBackupManifest manifest)
    {
        if (manifest.FormatVersion !=
                VaultBackupManifest.CurrentFormatVersion ||
            manifest.RecoveryTarget !=
                VaultBackupRecoveryTargetKind.OriginalWindowsDpapiCurrentUser ||
            manifest.KeyRecovery is null ||
            manifest.KeyRecovery.FormatVersion !=
                VaultBackupKeyRecoveryMetadata.CurrentFormatVersion ||
            manifest.KeyRecovery.ProtectionKind !=
                VaultBackupKeyProtectionKind.WindowsDpapi ||
            manifest.KeyRecovery.ProtectionScope !=
                VaultBackupKeyProtectionScope.CurrentUser ||
            manifest.Components is null)
        {
            throw new InvalidDataException(
                "The requested candidate manifest does not describe the supported recovery format.");
        }

        _ = GetSingleComponentDescriptor(
            manifest,
            VaultBackupComponentKind.DatabaseSnapshot);

        _ = GetSingleComponentDescriptor(
            manifest,
            VaultBackupComponentKind.DocumentEncryptionKeyRecovery);

        _ = GetSingleComponentDescriptor(
            manifest,
            VaultBackupComponentKind.DatabaseEncryptionKeyRecovery);
    }

    /// <summary>
    /// Opens the canonical encrypted database with recovered key material
    /// and verifies connectivity, migration state and document identities.
    /// </summary>
    /// <param name="databasePath">
    /// The canonical encrypted database path.
    /// </param>
    /// <param name="databaseKey">
    /// The recovered database key whose buffer remains owned by the
    /// enclosing recovery-material instance.
    /// </param>
    /// <param name="expectedDocuments">
    /// The exact document inventory declared by the candidate manifest.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used for database connectivity and inventory queries.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The canonical database cannot be opened or has pending migrations.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The database document inventory does not match the candidate manifest.
    /// </exception>
    private static async Task VerifyCanonicalDatabaseAsync(
        string databasePath,
        EncryptionKeyMaterial databaseKey,
        IReadOnlyDictionary<string, VaultBackupComponentDescriptor> expectedDocuments,
        CancellationToken cancellationToken)
    {
        byte[] databaseKeyCopy =
            [.. databaseKey.KeyBytes];

        DeskVaultDbContext dbContext;

        try
        {
            // The explicit-path overload does not retrieve or provision
            // the canonical database key. The temporary caller-owned copy
            // is cleared immediately after context creation.
            dbContext =
                EncryptedDeskVaultDbContextFactory.CreateDbContext(
                    databasePath,
                    databaseKeyCopy);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseKeyCopy);
        }

        await using (dbContext)
        {
            bool canConnect =
                await dbContext.Database.CanConnectAsync(
                    cancellationToken).ConfigureAwait(false);

            if (!canConnect)
            {
                throw new InvalidOperationException(
                    "The promoted encrypted database could not be opened with its recovered database key.");
            }

            // Verification is read-only. A promoted candidate must already
            // contain the supported schema and must not be migrated in place.
            IEnumerable<string> pendingMigrations =
                await dbContext.Database.GetPendingMigrationsAsync(
                    cancellationToken).ConfigureAwait(false);

            if (pendingMigrations.Any())
            {
                throw new InvalidOperationException(
                    "The promoted encrypted database still has pending schema migrations.");
            }

            var documents =
                await dbContext.Documents
                    .AsNoTracking()
                    .Select(document => new DatabaseDocumentIdentity(
                        document.Id,
                        document.Sha256Hash))
                    .ToListAsync(
                        cancellationToken).ConfigureAwait(false);

            ValidateDatabaseDocumentInventory(
                documents,
                expectedDocuments);
        }
    }

    /// <summary>
    /// Represents the document identity and plaintext hash read from the
    /// promoted database during post-promotion verification.
    /// </summary>
    private sealed record DatabaseDocumentIdentity(
        Guid Id,
        string Sha256Hash);

    /// <summary>
    /// Ensures that database document identities match the exact document
    /// identities declared by the requested candidate manifest.
    /// </summary>
    /// <param name="documents">
    /// The document identities and plaintext hashes read from the database.
    /// </param>
    /// <param name="expectedDocuments">
    /// The manifest's canonical encrypted-document artifact inventory.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// An identity is invalid, duplicated, missing or unexpected.
    /// </exception>
    private static void ValidateDatabaseDocumentInventory(
        IReadOnlyCollection<DatabaseDocumentIdentity> documents,
        IReadOnlyDictionary<string, VaultBackupComponentDescriptor> expectedDocuments)
    {
        var actualDocumentIds =
            new HashSet<Guid>();

        foreach (DatabaseDocumentIdentity document in documents)
        {
            if (document.Id == Guid.Empty ||
                !VaultRestoreDatabaseFingerprint.IsValidSha256(
                    document.Sha256Hash) ||
                !actualDocumentIds.Add(document.Id))
            {
                throw new InvalidDataException(
                    "The promoted database contains an invalid or duplicate document identity.");
            }
        }

        HashSet<Guid> expectedDocumentIds =
            [.. expectedDocuments.Values.Select(
            descriptor => descriptor.DocumentId!.Value)];

        if (!actualDocumentIds.SetEquals(
                expectedDocumentIds))
        {
            throw new InvalidDataException(
                "The promoted database document identities do not match the requested candidate manifest.");
        }
    }

    /// <summary>
    /// Builds a canonical filename-to-descriptor lookup for document
    /// artifacts in the candidate manifest.
    /// </summary>
    /// <param name="manifest">
    /// The manifest containing the expected document artifacts.
    /// </param>
    /// <returns>
    /// A case-insensitive lookup keyed by canonical GUID D-format filenames.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// A document descriptor is invalid or duplicated.
    /// </exception>
    private static Dictionary<string, VaultBackupComponentDescriptor>
        GetExpectedDocumentDescriptors(
            VaultBackupManifest manifest)
    {
        var expected =
            new Dictionary<string, VaultBackupComponentDescriptor>(
                StringComparer.OrdinalIgnoreCase);

        foreach (VaultBackupComponentDescriptor? component
                 in manifest.Components)
        {
            if (component is null ||
                component.Kind != VaultBackupComponentKind.DocumentArtifact)
            {
                continue;
            }

            if (component.DocumentId is not Guid documentId ||
                documentId == Guid.Empty ||
                component.SizeBytes <= 0 ||
                !VaultRestoreDatabaseFingerprint.IsValidSha256(
                    component.Sha256))
            {
                throw new InvalidDataException(
                    "A requested document artifact descriptor is invalid.");
            }

            string expectedRelativePath =
                VaultBackupComponentPaths.GetDocumentArtifactPath(
                    documentId);

            if (!string.Equals(
                    component.RelativePath,
                    expectedRelativePath,
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "A requested document artifact descriptor uses a noncanonical relative path.");
            }

            if (!expected.TryAdd(
                    $"{documentId:D}.dvault",
                    component))
            {
                throw new InvalidDataException(
                    "The requested candidate manifest contains duplicate document identities.");
            }
        }

        // The backup set is defined by one database snapshot, two protected
        // keys and zero or more encrypted document artifacts.
        if (manifest.Components.Count != 3 + expected.Count)
        {
            throw new InvalidDataException(
                "The requested candidate manifest contains unsupported components.");
        }

        return expected;
    }

    /// <summary>
    /// Finds the unique descriptor for a required logical component.
    /// </summary>
    /// <param name="manifest">
    /// The manifest to inspect.
    /// </param>
    /// <param name="kind">
    /// The component kind to find.
    /// </param>
    /// <returns>
    /// The single matching component descriptor.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The manifest does not contain exactly one matching descriptor.
    /// </exception>
    private static VaultBackupComponentDescriptor GetSingleComponentDescriptor(
        VaultBackupManifest manifest,
        VaultBackupComponentKind kind)
    {
        VaultBackupComponentDescriptor[] matches =
            [.. manifest.Components.Where(
                component =>
                    component is not null &&
                    component.Kind == kind)];

        if (matches.Length != 1)
        {
            throw new InvalidDataException(
                $"The requested candidate manifest must contain exactly one '{kind}' component.");
        }

        return matches[0];
    }

    /// <summary>
    /// Verifies that recovered key identity and version metadata match
    /// the protected-key component descriptor.
    /// </summary>
    /// <param name="keyMaterial">
    /// The recovered encryption key.
    /// </param>
    /// <param name="descriptor">
    /// The expected protected-key descriptor.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The recovered key identity or version differs from the manifest.
    /// </exception>
    private static void ValidateRecoveredKeyIdentity(
        EncryptionKeyMaterial keyMaterial,
        VaultBackupComponentDescriptor descriptor)
    {
        if (descriptor.KeyId is not Guid expectedKeyId ||
            descriptor.KeyVersion is not int expectedKeyVersion ||
            keyMaterial.KeyId != expectedKeyId ||
            keyMaterial.KeyVersion != expectedKeyVersion)
        {
            throw new InvalidDataException(
                "A recovered key identity or version does not match its requested candidate descriptor.");
        }
    }

    /// <summary>
    /// Reads a bounded protected-key artifact and verifies its exact
    /// manifest size and SHA-256 digest.
    /// </summary>
    /// <param name="filePath">
    /// The canonical protected-key path.
    /// </param>
    /// <param name="descriptor">
    /// The expected component size and digest.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used while reading the artifact.
    /// </param>
    /// <returns>
    /// The protected artifact bytes. The caller owns the returned buffer
    /// and must clear it after recovery.
    /// </returns>
    /// <exception cref="InvalidDataException">
    /// The artifact is missing, too large, redirected or fails its descriptor.
    /// </exception>
    private static async Task<byte[]> ReadProtectedKeyArtifactAsync(
        string filePath,
        VaultBackupComponentDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        EnsureRegularFile(filePath);

        if (descriptor.SizeBytes <= 0 ||
            descriptor.SizeBytes > MaximumProtectedKeyArtifactBytes ||
            !VaultRestoreDatabaseFingerprint.IsValidSha256(
                descriptor.Sha256))
        {
            throw new InvalidDataException(
                "A protected-key descriptor is outside the supported size or digest boundary.");
        }

        string parentDirectory =
            Path.GetDirectoryName(filePath) ??
            throw new InvalidDataException(
                "A protected-key file does not have a containing directory.");

        EnsurePhysicalDirectory(parentDirectory);

        await using var stream =
            new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        if (stream.Length != descriptor.SizeBytes)
        {
            throw new InvalidDataException(
                "A protected-key artifact does not match its declared size.");
        }

        byte[] artifact =
            new byte[checked((int)stream.Length)];

        try
        {
            await stream.ReadExactlyAsync(
                artifact,
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            string actualDigest =
                Convert.ToHexString(
                    SHA256.HashData(artifact));

            if (!string.Equals(
                    actualDigest,
                    descriptor.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "A protected-key artifact failed its manifest integrity check.");
            }

            EnsureRegularFile(filePath);

            if (stream.Length != descriptor.SizeBytes)
            {
                throw new InvalidDataException(
                    "A protected-key artifact changed while it was being read.");
            }

            return artifact;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(
                artifact);

            throw;
        }
    }

    /// <summary>
    /// Verifies a protected-key file against its exact size and digest
    /// without returning or retaining its contents.
    /// </summary>
    /// <param name="filePath">
    /// The canonical protected-key path.
    /// </param>
    /// <param name="descriptor">
    /// The expected protected-key descriptor.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used while hashing the file.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The protected-key file does not match its descriptor.
    /// </exception>
    private static async Task VerifyProtectedKeyDescriptorAsync(
        string filePath,
        VaultBackupComponentDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        EnsureRegularFile(filePath);

        await using var stream =
            new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        if (descriptor.SizeBytes <= 0 ||
            stream.Length != descriptor.SizeBytes)
        {
            throw new InvalidDataException(
                "A promoted protected-key artifact does not match its declared size.");
        }

        byte[] digest =
            await SHA256.HashDataAsync(
                stream,
                cancellationToken).ConfigureAwait(false);

        try
        {
            string actualDigest =
                Convert.ToHexString(digest);

            if (!string.Equals(
                    actualDigest,
                    descriptor.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "A promoted protected-key artifact failed its manifest integrity check.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digest);
        }
    }

    /// <summary>
    /// Requires the canonical document directory to contain exactly the
    /// document artifacts declared by the candidate manifest.
    /// </summary>
    /// <param name="directoryPath">
    /// The canonical document directory.
    /// </param>
    /// <param name="expectedDocuments">
    /// The expected canonical filename-to-descriptor lookup.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used during document artifact verification.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The directory contains missing, unexpected or invalid artifacts.
    /// </exception>
    private static async Task EnsureDirectoryMatchesManifestAsync(
        string directoryPath,
        IReadOnlyDictionary<string, VaultBackupComponentDescriptor> expectedDocuments,
        CancellationToken cancellationToken)
    {
        EnsurePhysicalDirectory(directoryPath);

        var actualNames =
            new HashSet<string>(
                StringComparer.OrdinalIgnoreCase);

        foreach (string entryPath in Directory.EnumerateFileSystemEntries(
                     directoryPath))
        {
            cancellationToken.ThrowIfCancellationRequested();

            FileAttributes attributes =
                File.GetAttributes(entryPath);

            if ((attributes & FileAttributes.Directory) != 0 ||
                (attributes & FileAttributes.ReparsePoint) != 0)
            {
                throw new InvalidDataException(
                    "The promoted document directory contains an unsupported filesystem entry.");
            }

            string fileName =
                Path.GetFileName(entryPath);

            if (!expectedDocuments.TryGetValue(
                    fileName,
                    out VaultBackupComponentDescriptor? descriptor) ||
                !actualNames.Add(fileName))
            {
                throw new InvalidDataException(
                    "The promoted document directory contains an unexpected or duplicate artifact.");
            }

            await VerifyFileMatchesDescriptorAsync(
                entryPath,
                descriptor,
                cancellationToken).ConfigureAwait(false);
        }

        if (!actualNames.SetEquals(
                expectedDocuments.Keys))
        {
            throw new InvalidDataException(
                "The promoted document directory does not contain the complete requested artifact inventory.");
        }
    }

    /// <summary>
    /// Verifies a regular document artifact against its size and digest descriptor.
    /// </summary>
    /// <param name="filePath">
    /// The promoted document artifact path.
    /// </param>
    /// <param name="descriptor">
    /// The expected document component descriptor.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used while hashing the file.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The document artifact does not match its descriptor.
    /// </exception>
    private static async Task VerifyFileMatchesDescriptorAsync(
        string filePath,
        VaultBackupComponentDescriptor descriptor,
        CancellationToken cancellationToken)
    {
        EnsureRegularFile(filePath);

        await using var stream =
            new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                FileOptions.Asynchronous |
                FileOptions.SequentialScan);

        if (descriptor.SizeBytes <= 0 ||
            stream.Length != descriptor.SizeBytes ||
            !VaultRestoreDatabaseFingerprint.IsValidSha256(
                descriptor.Sha256))
        {
            throw new InvalidDataException(
                "A promoted document artifact does not match its declared size or digest format.");
        }

        byte[] digest =
            await SHA256.HashDataAsync(
                stream,
                cancellationToken).ConfigureAwait(false);

        try
        {
            string actualDigest =
                Convert.ToHexString(digest);

            if (!string.Equals(
                    actualDigest,
                    descriptor.Sha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "A promoted document artifact failed its manifest integrity check.");
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(digest);
        }
    }

    /// <summary>
    /// Requires a path to identify a non-empty regular file and rejects
    /// directories and reparse points.
    /// </summary>
    /// <param name="filePath">
    /// The file to inspect.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The path does not identify a supported regular file.
    /// </exception>
    private static void EnsureRegularFile(
        string filePath)
    {
        FileAttributes attributes =
            File.GetAttributes(filePath);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A promoted vault component is not a supported regular file.");
        }

        var fileInfo =
            new FileInfo(filePath);

        if (!fileInfo.Exists ||
            fileInfo.Length <= 0)
        {
            throw new InvalidDataException(
                "A promoted vault component is missing or empty.");
        }
    }

    /// <summary>
    /// Requires an existing directory to be physical and not redirected
    /// through a reparse point or filesystem alias.
    /// </summary>
    /// <param name="directoryPath">
    /// The directory to verify.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The path is not a supported physical directory.
    /// </exception>
    private static void EnsurePhysicalDirectory(
        string directoryPath)
    {
        FileAttributes attributes =
            File.GetAttributes(directoryPath);

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A promoted vault component directory is not a supported physical directory.");
        }

        string expectedPath =
            NormalizeDirectoryPath(directoryPath);

        string physicalPath =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                expectedPath);

        if (!string.Equals(
                expectedPath,
                physicalPath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "A promoted vault component directory resolves through an unsupported filesystem alias.");
        }
    }

    /// <summary>
    /// Rejects database verification while SQLite auxiliary files remain
    /// beside the canonical database.
    /// </summary>
    /// <param name="databasePath">
    /// The canonical encrypted database path.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// A WAL, SHM or rollback-journal sidecar exists.
    /// </exception>
    private static void EnsureNoSqliteSidecars(
        string databasePath)
    {
        string[] sidecars =
        [
            $"{databasePath}-wal",
            $"{databasePath}-shm",
            $"{databasePath}-journal"
        ];

        foreach (string sidecar in sidecars)
        {
            try
            {
                _ = File.GetAttributes(sidecar);

                throw new InvalidDataException(
                    "SQLite auxiliary files prevent post-promotion verification.");
            }
            catch (FileNotFoundException)
            {
                // The sidecar is absent.
            }
            catch (DirectoryNotFoundException)
            {
                // The sidecar is absent because its parent is unavailable.
            }
        }
    }

    /// <summary>
    /// Normalizes a directory path to an absolute path without a trailing separator.
    /// </summary>
    /// <param name="directoryPath">
    /// The directory path to normalize.
    /// </param>
    /// <returns>
    /// The full normalized directory path.
    /// </returns>
    private static string NormalizeDirectoryPath(
        string directoryPath)
    {
        return Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(directoryPath));
    }

    /// <summary>
    /// Requires the actual database fingerprint to match the expected digest.
    /// </summary>
    /// <param name="actualFingerprint">
    /// The calculated SHA-256 fingerprint.
    /// </param>
    /// <param name="expectedFingerprint">
    /// The fingerprint recorded for the candidate.
    /// </param>
    /// <param name="failureMessage">
    /// The safe failure description.
    /// </param>
    /// <exception cref="InvalidDataException">
    /// The fingerprints differ.
    /// </exception>
    private static void EnsureFingerprintMatches(
        string actualFingerprint,
        string expectedFingerprint,
        string failureMessage)
    {
        if (!string.Equals(
                actualFingerprint,
                expectedFingerprint,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                failureMessage);
        }
    }
}
