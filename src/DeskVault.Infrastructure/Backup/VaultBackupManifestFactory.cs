using DeskVault.Infrastructure.Services;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Creates a validated backup manifest from an encrypted database snapshot,
/// its authoritative document inventory, captured document artifacts and
/// the existing protected key-recovery components.
/// </summary>
/// <remarks>
/// Both encryption keys are obtained through their strict retrieval
/// capabilities. The exact canonical DPAPI-protected key artifacts are
/// captured separately and verified through the recovery-only boundary.
///
/// The factory does not provision, replace, re-protect, rotate or install
/// keys. It does not publish backup files or modify canonical vault state.
///
/// The returned manifest snapshot owns the protected key artifact buffers
/// and serialized manifest bytes until it is disposed by the caller.
/// </remarks>
public sealed class VaultBackupManifestFactory
{
    private const string DocumentKeyFileName = "master.key";
    private const string DatabaseKeyFileName = "database.key";

    private const long MaximumProtectedKeyArtifactBytes =
        1024 * 1024;

    private const int DatabaseHeaderSize = 16;

    private static ReadOnlySpan<byte> PlaintextSqliteHeader =>
        "SQLite format 3\0"u8;

    private readonly DeskVaultDataPaths _dataPaths;
    private readonly CanonicalVaultDirectoryResolver
        _vaultDirectoryResolver;
    private readonly IEncryptionKeyService _documentKeyService;
    private readonly IDatabaseEncryptionKeyService
        _databaseEncryptionKeyService;
    private readonly IVaultKeyRecoveryService _vaultKeyRecoveryService;

    /// <summary>
    /// Initializes the manifest factory.
    /// </summary>
    /// <param name="dataPaths">
    /// The configured paths of the active DeskVault vault.
    /// </param>
    /// <param name="vaultDirectoryResolver">
    /// Resolves the physical identity of the configured vault directory.
    /// </param>
    /// <param name="documentKeyService">
    /// The strict document-key retrieval capability.
    /// </param>
    /// <param name="databaseEncryptionKeyService">
    /// The strict database-key retrieval capability.
    /// </param>
    /// <param name="vaultKeyRecoveryService">
    /// The recovery-only service that validates both protected key artifacts
    /// as one coherent key pair.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when a required dependency is null.
    /// </exception>
    public VaultBackupManifestFactory(
        DeskVaultDataPaths dataPaths,
        CanonicalVaultDirectoryResolver vaultDirectoryResolver,
        IEncryptionKeyService documentKeyService,
        IDatabaseEncryptionKeyService databaseEncryptionKeyService,
        IVaultKeyRecoveryService vaultKeyRecoveryService)
    {
        ArgumentNullException.ThrowIfNull(dataPaths);
        ArgumentNullException.ThrowIfNull(vaultDirectoryResolver);
        ArgumentNullException.ThrowIfNull(documentKeyService);
        ArgumentNullException.ThrowIfNull(databaseEncryptionKeyService);
        ArgumentNullException.ThrowIfNull(vaultKeyRecoveryService);

        _dataPaths = dataPaths;
        _vaultDirectoryResolver = vaultDirectoryResolver;
        _documentKeyService = documentKeyService;
        _databaseEncryptionKeyService =
            databaseEncryptionKeyService;
        _vaultKeyRecoveryService = vaultKeyRecoveryService;
    }

    /// <summary>
    /// Creates and validates a manifest for one captured database and
    /// document-artifact state.
    /// </summary>
    /// <param name="backupId">
    /// The unique identity assigned to this backup operation.
    /// </param>
    /// <param name="createdAtUtc">
    /// The UTC creation timestamp assigned to this backup operation.
    /// </param>
    /// <param name="snapshotDatabasePath">
    /// The path of the completed encrypted database snapshot.
    /// </param>
    /// <param name="snapshotDocumentIds">
    /// The document identities read from that database snapshot.
    /// </param>
    /// <param name="documentArtifacts">
    /// The verified encrypted document artifact metadata produced from
    /// the exact database-snapshot inventory.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel database measurement, strict key retrieval,
    /// protected artifact capture and key-pair verification.
    /// </param>
    /// <returns>
    /// An owned snapshot containing the validated manifest, serialized
    /// manifest bytes and original protected key artifacts.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the backup identity, timestamp or database path is invalid.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the document inventory, database snapshot, canonical
    /// security directory, protected key artifacts or manifest is invalid.
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// Thrown when the database snapshot or a required protected key artifact
    /// does not exist.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// Thrown when strict key retrieval or protected-key recovery fails.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents successful manifest creation.
    /// </exception>
    public async Task<VaultBackupManifestSnapshot> CreateAsync(
        Guid backupId,
        DateTimeOffset createdAtUtc,
        string snapshotDatabasePath,
        IReadOnlyCollection<Guid> snapshotDocumentIds,
        IReadOnlyCollection<EncryptedDocumentArtifactSnapshot> documentArtifacts,
        CancellationToken cancellationToken = default)
    {
        ValidateRequest(
            backupId,
            createdAtUtc,
            snapshotDatabasePath,
            snapshotDocumentIds,
            documentArtifacts);

        cancellationToken.ThrowIfCancellationRequested();

        EncryptedDocumentArtifactSnapshot[] orderedDocumentArtifacts =
            ValidateAndOrderDocumentArtifacts(
                snapshotDocumentIds,
                documentArtifacts);

        // The database descriptor is derived from the actual completed
        // snapshot file, not from the active database or a caller-supplied hash.
        (long databaseSize, string databaseSha256) =
            await MeasureDatabaseSnapshotAsync(
                snapshotDatabasePath,
                cancellationToken).ConfigureAwait(false);

        EncryptionKeyMaterial? documentKey = null;
        EncryptionKeyMaterial? databaseKey = null;

        byte[]? protectedDocumentKeyArtifact = null;
        byte[]? protectedDatabaseKeyArtifact = null;
        byte[]? serializedManifest = null;

        bool ownershipTransferred = false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Production composition supplies session-authorized strict
            // retrieval adapters. Neither capability provisions a replacement.
            documentKey =
                await _documentKeyService.GetKeyAsync(
                    cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            databaseKey =
                await _databaseEncryptionKeyService.GetKeyAsync(
                    cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            string canonicalSecurityDirectory =
                ResolveCanonicalSecurityDirectory();

            // Read the existing protected artifacts without transforming
            // or re-protecting them. Their bytes are the backup components.
            protectedDocumentKeyArtifact =
                await ReadProtectedKeyArtifactAsync(
                    canonicalSecurityDirectory,
                    DocumentKeyFileName,
                    cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            protectedDatabaseKeyArtifact =
                await ReadProtectedKeyArtifactAsync(
                    canonicalSecurityDirectory,
                    DatabaseKeyFileName,
                    cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            VaultBackupManifest manifest =
                CreateManifest(
                    backupId,
                    createdAtUtc,
                    databaseSize,
                    databaseSha256,
                    orderedDocumentArtifacts,
                    documentKey,
                    databaseKey,
                    protectedDocumentKeyArtifact,
                    protectedDatabaseKeyArtifact);

            // Validate the complete descriptor before using it as the
            // authority for protected-key recovery.
            VaultBackupManifestValidator.Validate(
                manifest);

            cancellationToken.ThrowIfCancellationRequested();

            VerifyRecoveredKeyPair(
                manifest,
                protectedDocumentKeyArtifact,
                protectedDatabaseKeyArtifact,
                documentKey,
                databaseKey,
                cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            serializedManifest =
                VaultBackupManifestSerializer.Serialize(
                    manifest);

            var snapshot =
                new VaultBackupManifestSnapshot(
                    manifest,
                    protectedDocumentKeyArtifact,
                    protectedDatabaseKeyArtifact,
                    serializedManifest);

            // Ownership of these three buffers has transferred to the
            // returned disposable snapshot.
            ownershipTransferred = true;

            return snapshot;
        }
        finally
        {
            // Strict retrieval returns caller-owned plaintext key buffers.
            // They must be cleared regardless of success, failure or cancellation.
            if (documentKey is not null)
            {
                CryptographicOperations.ZeroMemory(
                    documentKey.KeyBytes);
            }

            if (databaseKey is not null)
            {
                CryptographicOperations.ZeroMemory(
                    databaseKey.KeyBytes);
            }

            if (!ownershipTransferred)
            {
                ClearBuffer(
                    protectedDocumentKeyArtifact);

                ClearBuffer(
                    protectedDatabaseKeyArtifact);

                ClearBuffer(
                    serializedManifest);
            }
        }
    }

    /// <summary>
    /// Validates request-level metadata and required collection arguments.
    /// </summary>
    private static void ValidateRequest(
        Guid backupId,
        DateTimeOffset createdAtUtc,
        string snapshotDatabasePath,
        IReadOnlyCollection<Guid> snapshotDocumentIds,
        IReadOnlyCollection<EncryptedDocumentArtifactSnapshot> documentArtifacts)
    {
        if (backupId == Guid.Empty)
        {
            throw new ArgumentException(
                "The backup identity must not be empty.",
                nameof(backupId));
        }

        if (createdAtUtc == default ||
            createdAtUtc.Offset != TimeSpan.Zero)
        {
            throw new ArgumentException(
                "The backup creation timestamp must be a non-default UTC timestamp.",
                nameof(createdAtUtc));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(
            snapshotDatabasePath);

        ArgumentNullException.ThrowIfNull(
            snapshotDocumentIds);

        ArgumentNullException.ThrowIfNull(
            documentArtifacts);
    }

    /// <summary>
    /// Ensures that the supplied document-artifact metadata represents
    /// exactly the document IDs contained in the database snapshot.
    /// </summary>
    private static EncryptedDocumentArtifactSnapshot[]
        ValidateAndOrderDocumentArtifacts(
            IReadOnlyCollection<Guid> snapshotDocumentIds,
            IReadOnlyCollection<EncryptedDocumentArtifactSnapshot> documentArtifacts)
    {
        Guid[] snapshotIds =
            [.. snapshotDocumentIds];

        if (snapshotIds.Any(
                documentId => documentId == Guid.Empty))
        {
            throw new InvalidDataException(
                "The database snapshot inventory contains an empty document identity.");
        }

        if (snapshotIds.Distinct().Count() != snapshotIds.Length)
        {
            throw new InvalidDataException(
                "The database snapshot inventory contains duplicate document identities.");
        }

        EncryptedDocumentArtifactSnapshot[] artifacts =
            [.. documentArtifacts];

        var artifactIds =
            new HashSet<Guid>();

        foreach (EncryptedDocumentArtifactSnapshot? artifact in artifacts)
        {
            if (artifact is null)
            {
                throw new InvalidDataException(
                    "The captured document artifact inventory contains a null component.");
            }

            if (artifact.DocumentId == Guid.Empty ||
                artifact.Length <= 0 ||
                !IsSha256(artifact.Sha256Hash))
            {
                throw new InvalidDataException(
                    "The captured document artifact metadata is invalid.");
            }

            if (!string.Equals(
                    artifact.RelativePath,
                    VaultBackupComponentPaths.GetDocumentArtifactPath(
                        artifact.DocumentId),
                    StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    "A captured document artifact does not use its canonical backup component path.");
            }

            if (!artifactIds.Add(
                    artifact.DocumentId))
            {
                throw new InvalidDataException(
                    "The captured document artifact inventory contains duplicate identities.");
            }
        }

        HashSet<Guid> snapshotIdSet =
            [.. snapshotIds];

        if (!snapshotIdSet.SetEquals(artifactIds))
        {
            throw new InvalidDataException(
                "The captured document artifacts do not exactly match the database snapshot inventory.");
        }

        return [.. artifacts.OrderBy(artifact => artifact.DocumentId.ToString("N"), StringComparer.Ordinal)];
    }

    /// <summary>
    /// Measures the completed database snapshot and computes the digest
    /// of its exact encrypted on-disk bytes.
    /// </summary>
    private static async Task<(long Size, string Sha256)>
        MeasureDatabaseSnapshotAsync(
            string snapshotDatabasePath,
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string fullSnapshotPath =
            Path.GetFullPath(
                snapshotDatabasePath);

        FileAttributes fileAttributes =
            File.GetAttributes(
                fullSnapshotPath);

        if ((fileAttributes & FileAttributes.Directory) != 0 ||
            (fileAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The database snapshot is not a supported regular file.");
        }

        string? parentDirectory =
            Path.GetDirectoryName(
                fullSnapshotPath);

        if (string.IsNullOrWhiteSpace(parentDirectory))
        {
            throw new InvalidDataException(
                "The database snapshot directory could not be resolved.");
        }

        FileAttributes directoryAttributes =
            File.GetAttributes(
                parentDirectory);

        if ((directoryAttributes & FileAttributes.Directory) == 0 ||
            (directoryAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The database snapshot directory is not supported.");
        }

        long originalLength =
            new FileInfo(fullSnapshotPath).Length;

        DateTime originalLastWriteTimeUtc =
            File.GetLastWriteTimeUtc(
                fullSnapshotPath);

        if (originalLength < DatabaseHeaderSize)
        {
            throw new InvalidDataException(
                "The encrypted database snapshot is truncated.");
        }

        byte[]? digest = null;

        try
        {
            await using var stream =
                new FileStream(
                    fullSnapshotPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 81920,
                    FileOptions.Asynchronous |
                    FileOptions.SequentialScan);

            if (stream.Length != originalLength)
            {
                throw new InvalidDataException(
                    "The database snapshot changed before it could be measured.");
            }

            byte[] header =
                new byte[DatabaseHeaderSize];

            await ReadExactlyAsync(
                stream,
                header,
                cancellationToken).ConfigureAwait(false);

            if (header.AsSpan().SequenceEqual(
                    PlaintextSqliteHeader))
            {
                throw new InvalidDataException(
                    "The database snapshot contains the plaintext SQLite header.");
            }

            // Hash the entire database snapshot, including its encrypted
            // header, rather than hashing only the bytes after the header.
            stream.Position = 0;

            digest =
                await SHA256.HashDataAsync(
                    stream,
                    cancellationToken).ConfigureAwait(false);

            FileAttributes currentAttributes =
                File.GetAttributes(
                    fullSnapshotPath);

            long currentLength =
                new FileInfo(fullSnapshotPath).Length;

            DateTime currentLastWriteTimeUtc =
                File.GetLastWriteTimeUtc(
                    fullSnapshotPath);

            if ((currentAttributes & FileAttributes.Directory) != 0 ||
                (currentAttributes & FileAttributes.ReparsePoint) != 0 ||
                stream.Length != originalLength ||
                currentLength != originalLength ||
                currentLastWriteTimeUtc != originalLastWriteTimeUtc)
            {
                throw new InvalidDataException(
                    "The database snapshot changed while its integrity metadata was being calculated.");
            }

            return (
                originalLength,
                Convert.ToHexString(digest));
        }
        finally
        {
            ClearBuffer(digest);
        }
    }

    /// <summary>
    /// Reads a canonical protected key artifact without modifying its bytes.
    /// </summary>
    private static async Task<byte[]> ReadProtectedKeyArtifactAsync(
        string canonicalSecurityDirectory,
        string keyFileName,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        string keyPath =
            Path.Combine(
                canonicalSecurityDirectory,
                keyFileName);

        FileAttributes originalAttributes =
            File.GetAttributes(keyPath);

        if ((originalAttributes & FileAttributes.Directory) != 0 ||
            (originalAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A canonical protected key artifact is not a supported regular file.");
        }

        long originalLength =
            new FileInfo(keyPath).Length;

        DateTime originalCreationTimeUtc =
            File.GetCreationTimeUtc(keyPath);

        DateTime originalLastWriteTimeUtc =
            File.GetLastWriteTimeUtc(keyPath);

        if (originalLength <= 0 ||
            originalLength > MaximumProtectedKeyArtifactBytes)
        {
            throw new InvalidDataException(
                "A canonical protected key artifact has an unsupported size.");
        }

        byte[] protectedArtifact =
            new byte[checked((int)originalLength)];

        bool completed = false;

        try
        {
            await using var stream =
                new FileStream(
                    keyPath,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.Read,
                    bufferSize: 81920,
                    FileOptions.Asynchronous |
                    FileOptions.SequentialScan);

            if (stream.Length != originalLength)
            {
                throw new InvalidDataException(
                    "A protected key artifact changed before it could be captured.");
            }

            await ReadExactlyAsync(
                stream,
                protectedArtifact,
                cancellationToken).ConfigureAwait(false);

            if (stream.Position != originalLength ||
                stream.Length != originalLength)
            {
                throw new InvalidDataException(
                    "A protected key artifact changed while it was being captured.");
            }

            // Recheck the canonical path while the read handle is still open.
            // FileShare.Read prevents a cooperating writer or deleter from
            // replacing the opened file during this capture.
            FileAttributes currentAttributes =
                File.GetAttributes(keyPath);

            long currentLength =
                new FileInfo(keyPath).Length;

            DateTime currentCreationTimeUtc =
                File.GetCreationTimeUtc(keyPath);

            DateTime currentLastWriteTimeUtc =
                File.GetLastWriteTimeUtc(keyPath);

            if ((currentAttributes & FileAttributes.Directory) != 0 ||
                (currentAttributes & FileAttributes.ReparsePoint) != 0 ||
                currentLength != originalLength ||
                currentCreationTimeUtc != originalCreationTimeUtc ||
                currentLastWriteTimeUtc != originalLastWriteTimeUtc)
            {
                throw new InvalidDataException(
                    "A protected key artifact changed while it was being captured.");
            }

            completed = true;

            return protectedArtifact;
        }
        finally
        {
            if (!completed)
            {
                ClearBuffer(protectedArtifact);
            }
        }
    }

    /// <summary>
    /// Resolves the canonical Security directory and rejects directory
    /// reparse-point redirection.
    /// </summary>
    private string ResolveCanonicalSecurityDirectory()
    {
        string configuredSecurityDirectory =
            Path.GetFullPath(
                _dataPaths.SecurityDirectory);

        FileAttributes securityAttributes =
            File.GetAttributes(
                configuredSecurityDirectory);

        if ((securityAttributes & FileAttributes.Directory) == 0 ||
            (securityAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The canonical vault Security directory is not supported.");
        }

        string canonicalVaultRoot =
            _vaultDirectoryResolver.Resolve();

        string expectedSecurityDirectory =
            Path.GetFullPath(
                Path.Combine(
                    canonicalVaultRoot,
                    "Security"));

        string resolvedSecurityDirectory =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                configuredSecurityDirectory);

        if (!string.Equals(
                expectedSecurityDirectory,
                resolvedSecurityDirectory,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new InvalidDataException(
                "The configured Security directory does not resolve to the canonical vault Security directory.");
        }

        return resolvedSecurityDirectory;
    }

    /// <summary>
    /// Builds the complete manifest using metadata from the actual database
    /// snapshot, document artifacts and strict key retrieval results.
    /// </summary>
    private static VaultBackupManifest CreateManifest(
        Guid backupId,
        DateTimeOffset createdAtUtc,
        long databaseSize,
        string databaseSha256,
        EncryptedDocumentArtifactSnapshot[] documentArtifacts,
        EncryptionKeyMaterial documentKey,
        EncryptionKeyMaterial databaseKey,
        byte[] protectedDocumentKeyArtifact,
        byte[] protectedDatabaseKeyArtifact)
    {
        var components =
            new List<VaultBackupComponentDescriptor>(
                documentArtifacts.Length + 3)
            {
                new()
                {
                    Kind = VaultBackupComponentKind.DatabaseSnapshot,
                    RelativePath =
                        VaultBackupComponentPaths.DatabaseSnapshot,
                    SizeBytes = databaseSize,
                    Sha256 = databaseSha256
                }
            };

        foreach (EncryptedDocumentArtifactSnapshot artifact
                 in documentArtifacts)
        {
            components.Add(
                new VaultBackupComponentDescriptor
                {
                    Kind = VaultBackupComponentKind.DocumentArtifact,
                    RelativePath = artifact.RelativePath,
                    SizeBytes = artifact.Length,
                    Sha256 = artifact.Sha256Hash,
                    DocumentId = artifact.DocumentId
                });
        }

        components.Add(
            CreateKeyRecoveryComponent(
                VaultBackupComponentKind.DocumentEncryptionKeyRecovery,
                VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,
                protectedDocumentKeyArtifact,
                documentKey));

        components.Add(
            CreateKeyRecoveryComponent(
                VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,
                VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery,
                protectedDatabaseKeyArtifact,
                databaseKey));

        return new VaultBackupManifest
        {
            FormatVersion =
                VaultBackupManifest.CurrentFormatVersion,

            BackupId =
                backupId,

            VaultIdentity =
                VaultBackupIdentity.Create(
                    documentKey.KeyId,
                    databaseKey.KeyId),

            CreatedAtUtc =
                createdAtUtc,

            RecoveryTarget =
                VaultBackupRecoveryTargetKind.OriginalWindowsDpapiCurrentUser,

            KeyRecovery =
                new VaultBackupKeyRecoveryMetadata
                {
                    FormatVersion =
                        VaultBackupKeyRecoveryMetadata.CurrentFormatVersion,

                    ProtectionKind =
                        VaultBackupKeyProtectionKind.WindowsDpapi,

                    ProtectionScope =
                        VaultBackupKeyProtectionScope.CurrentUser
                },

            Components =
                components.AsReadOnly()
        };
    }

    /// <summary>
    /// Creates a protected-key component descriptor using the exact
    /// protected bytes and the metadata returned by strict retrieval.
    /// </summary>
    private static VaultBackupComponentDescriptor CreateKeyRecoveryComponent(
        VaultBackupComponentKind componentKind,
        string relativePath,
        byte[] protectedArtifact,
        EncryptionKeyMaterial keyMaterial)
    {
        return new VaultBackupComponentDescriptor
        {
            Kind = componentKind,
            RelativePath = relativePath,
            SizeBytes = protectedArtifact.LongLength,
            Sha256 = ComputeSha256(protectedArtifact),
            KeyId = keyMaterial.KeyId,
            KeyVersion = keyMaterial.KeyVersion
        };
    }

    /// <summary>
    /// Uses the recovery-only boundary to prove that the exact protected
    /// components recover to the same document and database keys that
    /// strict retrieval returned.
    /// </summary>
    private void VerifyRecoveredKeyPair(
        VaultBackupManifest manifest,
        byte[] protectedDocumentKeyArtifact,
        byte[] protectedDatabaseKeyArtifact,
        EncryptionKeyMaterial expectedDocumentKey,
        EncryptionKeyMaterial expectedDatabaseKey,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        using VaultKeyRecoveryMaterial recoveredMaterial =
            _vaultKeyRecoveryService.Recover(
                manifest,
                protectedDocumentKeyArtifact,
                protectedDatabaseKeyArtifact,
                cancellationToken);

        ValidateRecoveredKeyMatches(
            expectedDocumentKey,
            recoveredMaterial.DocumentKey,
            "document");

        ValidateRecoveredKeyMatches(
            expectedDatabaseKey,
            recoveredMaterial.DatabaseKey,
            "database");

        cancellationToken.ThrowIfCancellationRequested();
    }

    /// <summary>
    /// Compares the recovered key identity, version and key bytes with
    /// the material returned by strict retrieval.
    /// </summary>
    private static void ValidateRecoveredKeyMatches(
        EncryptionKeyMaterial expectedKey,
        EncryptionKeyMaterial recoveredKey,
        string keyPurpose)
    {
        if (expectedKey.KeyId != recoveredKey.KeyId ||
            expectedKey.KeyVersion != recoveredKey.KeyVersion ||
            !CryptographicOperations.FixedTimeEquals(
                expectedKey.KeyBytes,
                recoveredKey.KeyBytes))
        {
            throw new CryptographicException(
                $"The protected {keyPurpose} key artifact does not recover to the key returned by strict retrieval.");
        }
    }

    /// <summary>
    /// Reads a fixed-size header or buffer completely, observing cancellation.
    /// </summary>
    private static async Task ReadExactlyAsync(
        Stream source,
        Memory<byte> destination,
        CancellationToken cancellationToken)
    {
        int totalBytesRead = 0;

        while (totalBytesRead < destination.Length)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int bytesRead =
                await source.ReadAsync(
                    destination[totalBytesRead..],
                    cancellationToken).ConfigureAwait(false);

            if (bytesRead == 0)
            {
                throw new EndOfStreamException(
                    "A required backup component is truncated.");
            }

            totalBytesRead += bytesRead;
        }
    }

    /// <summary>
    /// Computes the uppercase hexadecimal SHA-256 digest of a component
    /// and clears the temporary digest buffer.
    /// </summary>
    private static string ComputeSha256(
        byte[] componentBytes)
    {
        byte[] digest =
            SHA256.HashData(
                componentBytes);

        try
        {
            return Convert.ToHexString(digest);
        }
        finally
        {
            ClearBuffer(digest);
        }
    }

    /// <summary>
    /// Determines whether a value is a 64-character hexadecimal SHA-256 digest.
    /// </summary>
    private static bool IsSha256(
        string? value)
    {
        return value is not null &&
               value.Length == 64 &&
               value.All(char.IsAsciiHexDigit);
    }

    /// <summary>
    /// Clears a byte buffer when present.
    /// </summary>
    private static void ClearBuffer(
        byte[]? buffer)
    {
        if (buffer is not null)
        {
            CryptographicOperations.ZeroMemory(
                buffer);
        }
    }
}
