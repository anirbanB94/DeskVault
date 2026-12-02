using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies vault key recovery against real Windows DPAPI-protected
/// artifacts created under the current Windows user context.
/// </summary>
/// <remarks>
/// These tests exercise the production DPAPI CurrentUser protection boundary,
/// rather than replacing DPAPI with a mocked unprotection operation.
///
/// Both versioned and legacy protected key formats are covered. Recovery
/// must preserve the existing key identities and must not modify the
/// original canonical protected key artifacts.
/// </remarks>
public sealed class WindowsVaultKeyRecoveryServiceIntegrationTests
{
    /// <summary>
    /// Verifies that document and database key artifacts created by the
    /// existing Windows key services can be recovered under the same
    /// Windows DPAPI CurrentUser context.
    /// </summary>
    [Fact]
    public async Task Recover_WhenKeysWereProvisionedByWindowsServices_RestoresBothKeysWithoutModifyingArtifacts()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        EncryptionKeyMaterial? provisionedDocumentKey = null;
        EncryptionKeyMaterial? provisionedDatabaseKey = null;

        byte[]? documentArtifact = null;
        byte[]? databaseArtifact = null;
        byte[]? documentArtifactBeforeRecovery = null;
        byte[]? databaseArtifactBeforeRecovery = null;
        byte[]? documentArtifactAfterRecovery = null;
        byte[]? databaseArtifactAfterRecovery = null;

        try
        {
            var dataPaths =
                new DeskVaultDataPaths(
                    rootDirectory);

            var documentKeyService =
                new WindowsEncryptionKeyService(
                    dataPaths,
                    NullLogger<WindowsEncryptionKeyService>.Instance);

            var databaseKeyService =
                new WindowsDatabaseEncryptionKeyService(
                    dataPaths,
                    NullLogger<WindowsDatabaseEncryptionKeyService>.Instance);

            // Provision through the existing production key services.
            // This ensures the test consumes the same protected payload
            // formats used by normal DeskVault vault initialization.
            provisionedDocumentKey =
                await documentKeyService.GetOrCreateKeyAsync(
                    TestContext.Current.CancellationToken);

            provisionedDatabaseKey =
                await databaseKeyService.GetOrCreateKeyAsync(
                    TestContext.Current.CancellationToken);

            string documentKeyPath =
                Path.Combine(
                    dataPaths.SecurityDirectory,
                    "master.key");

            string databaseKeyPath =
                Path.Combine(
                    dataPaths.SecurityDirectory,
                    "database.key");

            documentArtifact =
                await File.ReadAllBytesAsync(
                    documentKeyPath,
                    TestContext.Current.CancellationToken);

            databaseArtifact =
                await File.ReadAllBytesAsync(
                    databaseKeyPath,
                    TestContext.Current.CancellationToken);

            documentArtifactBeforeRecovery =
                [.. documentArtifact];

            databaseArtifactBeforeRecovery =
                [.. databaseArtifact];

            VaultBackupManifest manifest =
                CreateManifest(
                    provisionedDocumentKey,
                    provisionedDatabaseKey,
                    documentArtifact,
                    databaseArtifact);

            var recoveryService =
                new WindowsVaultKeyRecoveryService(
                    NullLogger<WindowsVaultKeyRecoveryService>.Instance);

            // Act
            using VaultKeyRecoveryMaterial recoveryMaterial =
                recoveryService.Recover(
                    manifest,
                    documentArtifact,
                    databaseArtifact,
                    TestContext.Current.CancellationToken);

            documentArtifactAfterRecovery =
                await File.ReadAllBytesAsync(
                    documentKeyPath,
                    TestContext.Current.CancellationToken);

            databaseArtifactAfterRecovery =
                await File.ReadAllBytesAsync(
                    databaseKeyPath,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(
                provisionedDocumentKey.KeyBytes,
                recoveryMaterial.DocumentKey.KeyBytes);

            Assert.Equal(
                provisionedDatabaseKey.KeyBytes,
                recoveryMaterial.DatabaseKey.KeyBytes);

            Assert.Equal(
                provisionedDocumentKey.KeyId,
                recoveryMaterial.DocumentKey.KeyId);

            Assert.Equal(
                provisionedDatabaseKey.KeyId,
                recoveryMaterial.DatabaseKey.KeyId);

            Assert.Equal(
                provisionedDocumentKey.KeyVersion,
                recoveryMaterial.DocumentKey.KeyVersion);

            Assert.Equal(
                provisionedDatabaseKey.KeyVersion,
                recoveryMaterial.DatabaseKey.KeyVersion);

            Assert.NotEqual(
                recoveryMaterial.DocumentKey.KeyId,
                recoveryMaterial.DatabaseKey.KeyId);

            // Recovery must not rewrite or reprotect either canonical artifact.
            Assert.Equal(
                documentArtifactBeforeRecovery,
                documentArtifactAfterRecovery);

            Assert.Equal(
                databaseArtifactBeforeRecovery,
                databaseArtifactAfterRecovery);

            // Recovery must not create additional security-directory files.
            Assert.Equal(
                new[]
                {
                    documentKeyPath,
                    databaseKeyPath
                }.OrderBy(path => path, StringComparer.OrdinalIgnoreCase),
                Directory.GetFiles(
                    dataPaths.SecurityDirectory)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
        }
        finally
        {
            if (provisionedDocumentKey is not null)
            {
                CryptographicOperations.ZeroMemory(
                    provisionedDocumentKey.KeyBytes);
            }

            if (provisionedDatabaseKey is not null)
            {
                CryptographicOperations.ZeroMemory(
                    provisionedDatabaseKey.KeyBytes);
            }

            ClearBuffer(documentArtifact);
            ClearBuffer(databaseArtifact);
            ClearBuffer(documentArtifactBeforeRecovery);
            ClearBuffer(databaseArtifactBeforeRecovery);
            ClearBuffer(documentArtifactAfterRecovery);
            ClearBuffer(databaseArtifactAfterRecovery);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that original raw-key DPAPI artifacts remain recoverable
    /// with deterministic legacy identities and key version zero.
    /// </summary>
    [Fact]
    public async Task Recover_WhenLegacyRawKeyArtifactsAreProtectedByCurrentUser_PreservesLegacyIdentityAndArtifacts()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        byte[] documentKeyBytes =
            RandomNumberGenerator.GetBytes(
                EncryptionKeyMaterial.KeySizeBytes);

        byte[] databaseKeyBytes =
            RandomNumberGenerator.GetBytes(
                EncryptionKeyMaterial.KeySizeBytes);

        byte[]? protectedDocumentKey = null;
        byte[]? protectedDatabaseKey = null;

        byte[]? documentArtifact = null;
        byte[]? databaseArtifact = null;
        byte[]? documentArtifactBeforeRecovery = null;
        byte[]? databaseArtifactBeforeRecovery = null;
        byte[]? documentArtifactAfterRecovery = null;
        byte[]? databaseArtifactAfterRecovery = null;

        EncryptionKeyMaterial? legacyDocumentMetadata = null;
        EncryptionKeyMaterial? legacyDatabaseMetadata = null;

        try
        {
            var dataPaths =
                new DeskVaultDataPaths(
                    rootDirectory);

            Directory.CreateDirectory(
                dataPaths.SecurityDirectory);

            string documentKeyPath =
                Path.Combine(
                    dataPaths.SecurityDirectory,
                    "master.key");

            string databaseKeyPath =
                Path.Combine(
                    dataPaths.SecurityDirectory,
                    "database.key");

            // Preserve the original legacy format: DPAPI protects the raw
            // 32-byte key directly, without a DVKP metadata payload.
            protectedDocumentKey =
                ProtectedData.Protect(
                    documentKeyBytes,
                    optionalEntropy: null,
                    DataProtectionScope.CurrentUser);

            protectedDatabaseKey =
                ProtectedData.Protect(
                    databaseKeyBytes,
                    optionalEntropy: null,
                    DataProtectionScope.CurrentUser);

            await File.WriteAllBytesAsync(
                documentKeyPath,
                protectedDocumentKey,
                TestContext.Current.CancellationToken);

            await File.WriteAllBytesAsync(
                databaseKeyPath,
                protectedDatabaseKey,
                TestContext.Current.CancellationToken);

            documentArtifact =
                await File.ReadAllBytesAsync(
                    documentKeyPath,
                    TestContext.Current.CancellationToken);

            databaseArtifact =
                await File.ReadAllBytesAsync(
                    databaseKeyPath,
                    TestContext.Current.CancellationToken);

            documentArtifactBeforeRecovery =
                [.. documentArtifact];

            databaseArtifactBeforeRecovery =
                [.. databaseArtifact];

            // Use the existing codec to obtain the deterministic identities
            // that strict retrieval derives from legacy protected artifacts.
            legacyDocumentMetadata =
                ProtectedEncryptionKeyPayload.Decode(
                    documentKeyBytes,
                    documentArtifact,
                    EncryptionKeyPurpose.Document);

            legacyDatabaseMetadata =
                ProtectedEncryptionKeyPayload.Decode(
                    databaseKeyBytes,
                    databaseArtifact,
                    EncryptionKeyPurpose.Database);

            Assert.Equal(
                0,
                legacyDocumentMetadata.KeyVersion);

            Assert.Equal(
                0,
                legacyDatabaseMetadata.KeyVersion);

            VaultBackupManifest manifest =
                CreateManifest(
                    legacyDocumentMetadata,
                    legacyDatabaseMetadata,
                    documentArtifact,
                    databaseArtifact);

            var recoveryService =
                new WindowsVaultKeyRecoveryService(
                    NullLogger<WindowsVaultKeyRecoveryService>.Instance);

            // Act
            using VaultKeyRecoveryMaterial recoveryMaterial =
                recoveryService.Recover(
                    manifest,
                    documentArtifact,
                    databaseArtifact,
                    TestContext.Current.CancellationToken);

            documentArtifactAfterRecovery =
                await File.ReadAllBytesAsync(
                    documentKeyPath,
                    TestContext.Current.CancellationToken);

            databaseArtifactAfterRecovery =
                await File.ReadAllBytesAsync(
                    databaseKeyPath,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Equal(
                documentKeyBytes,
                recoveryMaterial.DocumentKey.KeyBytes);

            Assert.Equal(
                databaseKeyBytes,
                recoveryMaterial.DatabaseKey.KeyBytes);

            Assert.Equal(
                legacyDocumentMetadata.KeyId,
                recoveryMaterial.DocumentKey.KeyId);

            Assert.Equal(
                legacyDatabaseMetadata.KeyId,
                recoveryMaterial.DatabaseKey.KeyId);

            Assert.Equal(
                0,
                recoveryMaterial.DocumentKey.KeyVersion);

            Assert.Equal(
                0,
                recoveryMaterial.DatabaseKey.KeyVersion);

            // Legacy recovery must not rewrite or upgrade the original
            // raw-key artifacts into the newer DVKP payload format.
            Assert.Equal(
                documentArtifactBeforeRecovery,
                documentArtifactAfterRecovery);

            Assert.Equal(
                databaseArtifactBeforeRecovery,
                databaseArtifactAfterRecovery);

            Assert.Equal(
                protectedDocumentKey,
                documentArtifactAfterRecovery);

            Assert.Equal(
                protectedDatabaseKey,
                databaseArtifactAfterRecovery);

            Assert.Equal(
                new[]
                {
                    documentKeyPath,
                    databaseKeyPath
                }.OrderBy(path => path, StringComparer.OrdinalIgnoreCase),
                Directory.GetFiles(
                    dataPaths.SecurityDirectory)
                .OrderBy(path => path, StringComparer.OrdinalIgnoreCase));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                documentKeyBytes);

            CryptographicOperations.ZeroMemory(
                databaseKeyBytes);

            if (legacyDocumentMetadata is not null)
            {
                CryptographicOperations.ZeroMemory(
                    legacyDocumentMetadata.KeyBytes);
            }

            if (legacyDatabaseMetadata is not null)
            {
                CryptographicOperations.ZeroMemory(
                    legacyDatabaseMetadata.KeyBytes);
            }

            ClearBuffer(protectedDocumentKey);
            ClearBuffer(protectedDatabaseKey);
            ClearBuffer(documentArtifact);
            ClearBuffer(databaseArtifact);
            ClearBuffer(documentArtifactBeforeRecovery);
            ClearBuffer(databaseArtifactBeforeRecovery);
            ClearBuffer(documentArtifactAfterRecovery);
            ClearBuffer(databaseArtifactAfterRecovery);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Creates a structurally valid backup manifest for the supplied
    /// document and database key materials and protected artifacts.
    /// </summary>
    /// <param name="documentKey">
    /// The document-encryption key metadata.
    /// </param>
    /// <param name="databaseKey">
    /// The database-encryption key metadata.
    /// </param>
    /// <param name="documentArtifact">
    /// The exact protected document-key artifact bytes.
    /// </param>
    /// <param name="databaseArtifact">
    /// The exact protected database-key artifact bytes.
    /// </param>
    /// <returns>
    /// A valid manifest declaring the original CurrentUser recovery target.
    /// </returns>
    private static VaultBackupManifest CreateManifest(
        EncryptionKeyMaterial documentKey,
        EncryptionKeyMaterial databaseKey,
        byte[] documentArtifact,
        byte[] databaseArtifact)
    {
        // A non-empty database snapshot descriptor is included because the
        // manifest contract requires one. These integration tests focus on
        // key recovery and do not restore or validate database snapshot bytes.
        byte[] databaseSnapshotDescriptorBytes =
            [0x44, 0x56, 0x42, 0x4B];

        try
        {
            return new VaultBackupManifest
            {
                BackupId = Guid.NewGuid(),
                VaultIdentity = VaultBackupIdentity.Create(
                    documentKey.KeyId,
                    databaseKey.KeyId),
                CreatedAtUtc = DateTimeOffset.UtcNow,
                RecoveryTarget =
                    VaultBackupRecoveryTargetKind.OriginalWindowsDpapiCurrentUser,
                KeyRecovery =
                    new VaultBackupKeyRecoveryMetadata
                    {
                        ProtectionKind =
                            VaultBackupKeyProtectionKind.WindowsDpapi,
                        ProtectionScope =
                            VaultBackupKeyProtectionScope.CurrentUser
                    },
                Components =
                [
                    CreateComponent(
                        VaultBackupComponentKind.DatabaseSnapshot,
                        VaultBackupComponentPaths.DatabaseSnapshot,
                        databaseSnapshotDescriptorBytes),

                    CreateComponent(
                        VaultBackupComponentKind.DocumentEncryptionKeyRecovery,
                        VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,
                        documentArtifact,
                        documentKey.KeyId,
                        documentKey.KeyVersion),

                    CreateComponent(
                        VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,
                        VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery,
                        databaseArtifact,
                        databaseKey.KeyId,
                        databaseKey.KeyVersion)
                ]
            };
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseSnapshotDescriptorBytes);
        }
    }

    /// <summary>
    /// Creates a component descriptor from the exact supplied component bytes.
    /// </summary>
    /// <param name="kind">
    /// The logical component kind.
    /// </param>
    /// <param name="relativePath">
    /// The canonical backup-relative path.
    /// </param>
    /// <param name="componentBytes">
    /// The exact protected component bytes.
    /// </param>
    /// <param name="keyId">
    /// The key identity for a key-recovery component, if applicable.
    /// </param>
    /// <param name="keyVersion">
    /// The key version for a key-recovery component, if applicable.
    /// </param>
    /// <returns>
    /// A descriptor containing the component size and SHA-256 digest.
    /// </returns>
    private static VaultBackupComponentDescriptor CreateComponent(
        VaultBackupComponentKind kind,
        string relativePath,
        byte[] componentBytes,
        Guid? keyId = null,
        int? keyVersion = null)
    {
        return new VaultBackupComponentDescriptor
        {
            Kind = kind,
            RelativePath = relativePath,
            SizeBytes = componentBytes.LongLength,
            Sha256 = ComputeSha256(componentBytes),
            KeyId = keyId,
            KeyVersion = keyVersion
        };
    }

    /// <summary>
    /// Computes the uppercase hexadecimal SHA-256 digest used by
    /// vault backup component descriptors.
    /// </summary>
    /// <param name="componentBytes">
    /// The exact component bytes to hash.
    /// </param>
    /// <returns>
    /// A 64-character uppercase hexadecimal digest.
    /// </returns>
    private static string ComputeSha256(
        byte[] componentBytes)
    {
        byte[] digest =
            SHA256.HashData(
                componentBytes);

        try
        {
            return Convert.ToHexString(
                digest);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                digest);
        }
    }

    /// <summary>
    /// Clears a byte buffer when it has been allocated.
    /// </summary>
    /// <param name="buffer">
    /// The buffer to clear.
    /// </param>
    private static void ClearBuffer(
        byte[]? buffer)
    {
        if (buffer is not null)
        {
            CryptographicOperations.ZeroMemory(
                buffer);
        }
    }

    /// <summary>
    /// Creates an isolated temporary directory for the integration test.
    /// </summary>
    /// <returns>
    /// The created directory path.
    /// </returns>
    private static string CreateTemporaryDirectory()
    {
        string directory =
            Path.Combine(
                Path.GetTempPath(),
                "DeskVaultTests",
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(
            directory);

        return directory;
    }

    /// <summary>
    /// Removes the isolated temporary test directory and its contents.
    /// </summary>
    /// <param name="directory">
    /// The directory to remove.
    /// </param>
    private static void DeleteTemporaryDirectory(
        string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(
                directory,
                recursive: true);
        }
    }
}
