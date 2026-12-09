using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using System.Security.Cryptography;
using System.Text.Json;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Rehydrates previously staged restore candidates after process termination.
/// </summary>
/// <remarks>
/// This partial implementation reconstructs a candidate only from its
/// deterministic journal-derived directory. It validates the persisted
/// manifest, exact post-migration filesystem inventory, protected key
/// artifacts, encrypted document contents and migrated database fingerprint.
///
/// It never creates a candidate directory, copies backup components,
/// provisions encryption keys or reruns database migrations.
/// </remarks>
public sealed partial class VaultRestoreCandidateStager
{
    /// <summary>
    /// Reopens and fully verifies a candidate retained by an interrupted
    /// restore operation.
    /// </summary>
    /// <param name="expectedCandidateDirectory">
    /// The candidate directory resolved from the durable restore journal.
    /// </param>
    /// <param name="candidateDirectoryId">
    /// The candidate-directory identity recorded in the journal.
    /// </param>
    /// <param name="expectedBackupId">
    /// The backup identity recorded in the journal.
    /// </param>
    /// <param name="expectedVaultIdentity">
    /// The logical vault identity recorded in the journal.
    /// </param>
    /// <param name="expectedDatabaseSha256">
    /// The expected post-migration database fingerprint recorded in the journal.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel validation before rollback is selected.
    /// </param>
    /// <returns>
    /// A fully revalidated candidate suitable for the existing rollback workflow.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// A required identity, path or fingerprint is invalid.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The persisted candidate does not match its journal identity or fails
    /// structural, integrity, key-recovery or document-authentication checks.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// Protected-key recovery or encrypted document authentication fails.
    /// </exception>
    /// <exception cref="IOException">
    /// A required candidate filesystem resource cannot be accessed safely.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation is requested before candidate rehydration completes.
    /// </exception>
    internal async Task<VaultRestoreCandidate> RehydrateAsync(
        string expectedCandidateDirectory,
        Guid candidateDirectoryId,
        Guid expectedBackupId,
        string expectedVaultIdentity,
        string expectedDatabaseSha256,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            expectedCandidateDirectory);

        ArgumentOutOfRangeException.ThrowIfEqual(
            candidateDirectoryId,
            Guid.Empty);

        ArgumentOutOfRangeException.ThrowIfEqual(
            expectedBackupId,
            Guid.Empty);

        if (!IsSha256(expectedVaultIdentity))
        {
            throw new ArgumentException(
                "The expected vault identity must be a valid SHA-256 digest.",
                nameof(expectedVaultIdentity));
        }

        if (!VaultRestoreDatabaseFingerprint.IsValidSha256(
                expectedDatabaseSha256))
        {
            throw new ArgumentException(
                "The expected candidate database fingerprint must be a valid SHA-256 digest.",
                nameof(expectedDatabaseSha256));
        }

        cancellationToken.ThrowIfCancellationRequested();

        string canonicalVaultRoot =
            _vaultDirectoryResolver.Resolve();

        string restoreStagingRoot =
            Path.GetFullPath(
                Path.Combine(
                    canonicalVaultRoot,
                    RestoreStagingDirectoryName));

        string journalDerivedCandidateDirectory =
            Path.GetFullPath(
                Path.Combine(
                    restoreStagingRoot,
                    candidateDirectoryId.ToString("N")));

        string suppliedCandidateDirectory =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(
                    expectedCandidateDirectory));

        if (!string.Equals(
                suppliedCandidateDirectory,
                journalDerivedCandidateDirectory,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The persisted candidate directory does not match its journal identity.");
        }

        // Unlike the normal staging path, recovery must never create a
        // missing directory and must never adopt an unexpected filesystem entry.
        EnsurePhysicalDirectory(
            restoreStagingRoot);

        EnsurePhysicalDirectory(
            journalDerivedCandidateDirectory);

        string manifestPath =
            Path.Combine(
                journalDerivedCandidateDirectory,
                VaultBackupStagedSetValidator.ManifestFileName);

        byte[] serializedManifest =
            await ReadBoundedFileAsync(
                manifestPath,
                MaximumManifestBytes,
                cancellationToken).ConfigureAwait(false);

        try
        {
            VaultBackupManifest manifest;

            try
            {
                // The backup manifest serializer rejects unsupported schema
                // shapes and unknown properties. Duplicate JSON properties
                // are additionally rejected below.
                EnsureNoDuplicateJsonProperties(
                    serializedManifest);

                manifest =
                    VaultBackupManifestSerializer.Deserialize(
                        serializedManifest);

                VaultBackupManifestValidator.Validate(
                    manifest);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    "The persisted restore candidate manifest is invalid.",
                    exception);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // The journal is authoritative for the expected logical identities.
            if (manifest.BackupId != expectedBackupId ||
                !string.Equals(
                    manifest.VaultIdentity,
                    expectedVaultIdentity,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "The persisted candidate manifest does not match its journal identities.");
            }

            // Reuse the same post-migration validation used during initial
            // staging. The original database snapshot digest must not be
            // applied to a database that has already been migrated.
            await ValidateCandidateAfterDatabaseMigrationAsync(
                journalDerivedCandidateDirectory,
                serializedManifest,
                manifest,
                cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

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
                    journalDerivedCandidateDirectory,
                    documentKeyDescriptor.RelativePath);

            string protectedDatabaseKeyPath =
                ResolveComponentPath(
                    journalDerivedCandidateDirectory,
                    databaseKeyDescriptor.RelativePath);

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

                // Only the original protected artifacts may establish the
                // encryption keys. No key provisioning or canonical-key
                // retrieval fallback is permitted during recovery.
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

                Dictionary<Guid, string> candidateDocumentHashes =
                    await ReadCandidateDocumentHashesAsync(
                        Path.Combine(
                            journalDerivedCandidateDirectory,
                            "Database",
                            "DeskVault.db"),
                        recoveredKeys.DatabaseKey,
                        cancellationToken).ConfigureAwait(false);

                ValidateCandidateDocumentInventory(
                    manifest,
                    candidateDocumentHashes);

                await VerifyCandidateDocumentArtifactsAsync(
                    journalDerivedCandidateDirectory,
                    Path.Combine(
                        journalDerivedCandidateDirectory,
                        "Documents"),
                    manifest,
                    candidateDocumentHashes,
                    recoveredKeys.DocumentKey,
                    cancellationToken).ConfigureAwait(false);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // This fingerprint is independent of the original database
            // component digest because migrations and backfills have already run.
            string actualDatabaseSha256 =
                await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                    Path.Combine(
                        journalDerivedCandidateDirectory,
                        "Database",
                        "DeskVault.db"),
                    cancellationToken).ConfigureAwait(false);

            if (!string.Equals(
                    actualDatabaseSha256,
                    expectedDatabaseSha256,
                    StringComparison.OrdinalIgnoreCase))
            {
                throw new InvalidDataException(
                    "The persisted candidate database does not match its journal fingerprint.");
            }

            cancellationToken.ThrowIfCancellationRequested();

            return new VaultRestoreCandidate(
                journalDerivedCandidateDirectory,
                manifest,
                actualDatabaseSha256);
        }
        finally
        {
            // The serialized manifest is not secret, but it is an owned
            // parsing buffer and is cleared consistently with the other
            // temporary candidate buffers.
            CryptographicOperations.ZeroMemory(
                serializedManifest);
        }
    }

    /// <summary>
    /// Rejects duplicate JSON properties recursively.
    /// System.Text.Json's normal deserialization does not reject every
    /// duplicate-property representation.
    /// </summary>
    private static void EnsureNoDuplicateJsonProperties(
        ReadOnlyMemory<byte> serializedJson)
    {
        using JsonDocument document =
            JsonDocument.Parse(
                serializedJson,
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow,
                    MaxDepth = 64
                });

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new InvalidDataException(
                "The persisted candidate manifest root must be a JSON object.");
        }

        ValidateJsonElement(
            document.RootElement);
    }

    /// <summary>
    /// Recursively validates object property uniqueness throughout a JSON tree.
    /// </summary>
    private static void ValidateJsonElement(
        JsonElement element)
    {
        switch (element.ValueKind)
        {
            case JsonValueKind.Object:
                {
                    var propertyNames =
                        new HashSet<string>(
                            StringComparer.Ordinal);

                    foreach (JsonProperty property in element.EnumerateObject())
                    {
                        if (!propertyNames.Add(property.Name))
                        {
                            throw new InvalidDataException(
                                "The persisted candidate manifest contains a duplicate JSON property.");
                        }

                        ValidateJsonElement(
                            property.Value);
                    }

                    break;
                }

            case JsonValueKind.Array:
                {
                    foreach (JsonElement item in element.EnumerateArray())
                    {
                        ValidateJsonElement(
                            item);
                    }

                    break;
                }
        }
    }
}
