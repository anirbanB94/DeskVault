using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies protected-component integrity, DPAPI recovery behavior,
/// decoded key metadata validation, cancellation and all-or-nothing
/// ownership semantics of <see cref="WindowsVaultKeyRecoveryService"/>.
/// </summary>
public sealed class WindowsVaultKeyRecoveryServiceTests
{
    /// <summary>
    /// Verifies that valid protected artifacts recover both keys with
    /// their original identities and versions.
    /// </summary>
    [Fact]
    public void Recover_WhenBothProtectedArtifactsAreValid_ReturnsBothKeys()
    {
        // Arrange
        using RecoveryScenario scenario =
            CreateScenario();

        WindowsVaultKeyRecoveryService service =
            CreateService(scenario);

        byte[] documentArtifactBeforeRecovery =
            [.. scenario.DocumentArtifact];

        byte[] databaseArtifactBeforeRecovery =
            [.. scenario.DatabaseArtifact];

        // Act
        using VaultKeyRecoveryMaterial recoveryMaterial =
            service.Recover(
                scenario.Manifest,
                scenario.DocumentArtifact,
                scenario.DatabaseArtifact,
                TestContext.Current.CancellationToken);

        byte[] recoveredDocumentKeyBytes =
            recoveryMaterial.DocumentKey.KeyBytes;

        byte[] recoveredDatabaseKeyBytes =
            recoveryMaterial.DatabaseKey.KeyBytes;

        // Assert
        Assert.Equal(
            scenario.DocumentKeyBytes,
            recoveredDocumentKeyBytes);

        Assert.Equal(
            scenario.DatabaseKeyBytes,
            recoveredDatabaseKeyBytes);

        Assert.Equal(
            scenario.DocumentKeyId,
            recoveryMaterial.DocumentKey.KeyId);

        Assert.Equal(
            scenario.DatabaseKeyId,
            recoveryMaterial.DatabaseKey.KeyId);

        Assert.Equal(
            scenario.DocumentKeyVersion,
            recoveryMaterial.DocumentKey.KeyVersion);

        Assert.Equal(
            scenario.DatabaseKeyVersion,
            recoveryMaterial.DatabaseKey.KeyVersion);

        // Recovery must not modify the caller-owned protected artifacts.
        Assert.Equal(
            documentArtifactBeforeRecovery,
            scenario.DocumentArtifact);

        Assert.Equal(
            databaseArtifactBeforeRecovery,
            scenario.DatabaseArtifact);

        // The caller owns the returned result and must clear it when finished.
        recoveryMaterial.Dispose();

        AssertBufferCleared(
            recoveredDocumentKeyBytes);

        AssertBufferCleared(
            recoveredDatabaseKeyBytes);
    }

    /// <summary>
    /// Verifies that legacy payloads retain their derived identities
    /// and version zero when recovered.
    /// </summary>
    [Fact]
    public void Recover_WhenLegacyKeyPayloadsAreUsed_PreservesVersionZero()
    {
        // Arrange
        using RecoveryScenario scenario =
            CreateScenario(
                useLegacyPayloads: true);

        WindowsVaultKeyRecoveryService service =
            CreateService(scenario);

        // Act
        using VaultKeyRecoveryMaterial recoveryMaterial =
            service.Recover(
                scenario.Manifest,
                scenario.DocumentArtifact,
                scenario.DatabaseArtifact,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            0,
            recoveryMaterial.DocumentKey.KeyVersion);

        Assert.Equal(
            0,
            recoveryMaterial.DatabaseKey.KeyVersion);

        Assert.Equal(
            scenario.DocumentKeyId,
            recoveryMaterial.DocumentKey.KeyId);

        Assert.Equal(
            scenario.DatabaseKeyId,
            recoveryMaterial.DatabaseKey.KeyId);

        Assert.Equal(
            scenario.DocumentKeyBytes,
            recoveryMaterial.DocumentKey.KeyBytes);

        Assert.Equal(
            scenario.DatabaseKeyBytes,
            recoveryMaterial.DatabaseKey.KeyBytes);
    }

    /// <summary>
    /// Verifies that a protected artifact whose actual byte count differs
    /// from the manifest descriptor is rejected before unprotection.
    /// </summary>
    [Fact]
    public void Recover_WhenProtectedArtifactSizeDoesNotMatchManifest_ThrowsInvalidDataException()
    {
        // Arrange
        using RecoveryScenario scenario =
            CreateScenario();

        VaultBackupManifest invalidManifest =
            WithComponent(
                scenario.Manifest,
                VaultBackupComponentKind.DocumentEncryptionKeyRecovery,
                component => component with
                {
                    SizeBytes = component.SizeBytes + 1
                });

        int unprotectCallCount = 0;

        var service =
            new WindowsVaultKeyRecoveryService(
                _ =>
                {
                    unprotectCallCount++;

                    return [];
                });

        // Act
        void act() => service.Recover(
                invalidManifest,
                scenario.DocumentArtifact,
                scenario.DatabaseArtifact,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Throws<InvalidDataException>(act);

        Assert.Equal(
            0,
            unprotectCallCount);
    }

    /// <summary>
    /// Verifies that a protected artifact whose SHA-256 digest differs
    /// from the manifest declaration is rejected before unprotection.
    /// </summary>
    [Fact]
    public void Recover_WhenProtectedArtifactDigestDoesNotMatchManifest_ThrowsInvalidDataException()
    {
        // Arrange
        using RecoveryScenario scenario =
            CreateScenario();

        VaultBackupManifest invalidManifest =
            WithComponent(
                scenario.Manifest,
                VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,
                component => component with
                {
                    Sha256 = new string('A', 64)
                });

        int unprotectCallCount = 0;

        var service =
            new WindowsVaultKeyRecoveryService(
                _ =>
                {
                    unprotectCallCount++;

                    return [];
                });

        // Act
        void act() => service.Recover(
                invalidManifest,
                scenario.DocumentArtifact,
                scenario.DatabaseArtifact,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Throws<InvalidDataException>(act);

        Assert.Equal(
            0,
            unprotectCallCount);
    }

    /// <summary>
    /// Verifies that a DPAPI unprotection failure prevents recovery and
    /// is propagated without attempting another protection mechanism.
    /// </summary>
    [Fact]
    public void Recover_WhenCurrentUserUnprotectionFails_ReportsRecoveryPrerequisiteUnavailable()
    {
        // Arrange
        using RecoveryScenario scenario =
            CreateScenario();

        int unprotectCallCount = 0;

        var service =
            new WindowsVaultKeyRecoveryService(
                _ =>
                {
                    unprotectCallCount++;

                    throw new CryptographicException(
                        "Simulated DPAPI CurrentUser failure.");
                });

        // Act
        void act() => service.Recover(
                scenario.Manifest,
                scenario.DocumentArtifact,
                scenario.DatabaseArtifact,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Throws<VaultKeyRecoveryPrerequisiteUnavailableException>(act);

        // No alternate-profile or provisioning fallback is permitted.
        Assert.Equal(
            1,
            unprotectCallCount);
    }

    /// <summary>
    /// Verifies that a protected payload with the wrong key purpose is
    /// rejected even when its manifest component digest is valid.
    /// </summary>
    [Fact]
    public void Recover_WhenDocumentPayloadHasDatabasePurpose_RejectsPayload()
    {
        // Arrange
        using RecoveryScenario scenario =
            CreateScenario();

        byte[] wrongPurposePayload =
            ProtectedEncryptionKeyPayload.Encode(
                scenario.DocumentKeyBytes,
                EncryptionKeyPurpose.Database,
                scenario.DocumentKeyId,
                scenario.DocumentKeyVersion);

        try
        {
            var service =
                new WindowsVaultKeyRecoveryService(
                    protectedArtifact =>
                    {
                        if (protectedArtifact.AsSpan().SequenceEqual(
                                scenario.DocumentArtifact))
                        {
                            return [.. wrongPurposePayload];
                        }

                        return [.. scenario.DatabasePayload];
                    });

            // Act
            void act() => service.Recover(
                    scenario.Manifest,
                    scenario.DocumentArtifact,
                    scenario.DatabaseArtifact,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Throws<CryptographicException>(act);
        }
        finally
        {
            // The fixture owns the original payload; the service clears
            // the separate copy returned by the unprotection operation.
            CryptographicOperations.ZeroMemory(
                wrongPurposePayload);
        }
    }

    /// <summary>
    /// Verifies that decoded key metadata must match the key identity
    /// and version declared by the corresponding manifest component.
    /// </summary>
    [Fact]
    public void Recover_WhenDocumentKeyVersionDiffersFromManifest_RejectsRecovery()
    {
        // Arrange
        using RecoveryScenario scenario =
            CreateScenario();

        VaultBackupManifest invalidManifest =
            WithComponent(
                scenario.Manifest,
                VaultBackupComponentKind.DocumentEncryptionKeyRecovery,
                component => component with
                {
                    KeyVersion = scenario.DocumentKeyVersion + 1
                });

        WindowsVaultKeyRecoveryService service =
            CreateService(scenario);

        // Act
        void act() => service.Recover(
                invalidManifest,
                scenario.DocumentArtifact,
                scenario.DatabaseArtifact,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Throws<CryptographicException>(act);
    }

    /// <summary>
    /// Verifies that recovery does not return a partial pair when database-key
    /// unprotection fails after the document key has already been decoded.
    /// </summary>
    [Fact]
    public void Recover_WhenDatabaseKeyUnprotectionFails_DoesNotReturnPartialRecovery()
    {
        // Arrange
        using RecoveryScenario scenario =
            CreateScenario();

        byte[]? returnedDocumentPayload = null;
        bool databaseUnprotectionAttempted = false;

        var service =
            new WindowsVaultKeyRecoveryService(
                protectedArtifact =>
                {
                    if (protectedArtifact.AsSpan().SequenceEqual(
                            scenario.DocumentArtifact))
                    {
                        returnedDocumentPayload =
                            [.. scenario.DocumentPayload];

                        return returnedDocumentPayload;
                    }

                    databaseUnprotectionAttempted = true;

                    throw new CryptographicException(
                        "Simulated database-key DPAPI failure.");
                });

        // Act
        void act() => service.Recover(
                scenario.Manifest,
                scenario.DocumentArtifact,
                scenario.DatabaseArtifact,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Throws<VaultKeyRecoveryPrerequisiteUnavailableException>(act);

        Assert.True(
            databaseUnprotectionAttempted);

        Assert.NotNull(
            returnedDocumentPayload);

        // The first plaintext payload must be cleared when recovery of
        // the second key fails.
        AssertBufferCleared(
            returnedDocumentPayload!);
    }

    /// <summary>
    /// Verifies that cancellation after document-key unprotection stops
    /// recovery before the database key is unprotected.
    /// </summary>
    [Fact]
    public void Recover_WhenCancelledAfterDocumentUnprotection_ClearsPayloadAndStops()
    {
        // Arrange
        using RecoveryScenario scenario =
            CreateScenario();

        using var cancellationTokenSource =
            new CancellationTokenSource();

        byte[]? returnedDocumentPayload = null;
        bool databaseUnprotectionAttempted = false;

        var service =
            new WindowsVaultKeyRecoveryService(
                protectedArtifact =>
                {
                    if (protectedArtifact.AsSpan().SequenceEqual(
                            scenario.DocumentArtifact))
                    {
                        returnedDocumentPayload =
                            [.. scenario.DocumentPayload];

                        cancellationTokenSource.Cancel();

                        return returnedDocumentPayload;
                    }

                    databaseUnprotectionAttempted = true;

                    return [.. scenario.DatabasePayload];
                });

        // Act
        void act() => service.Recover(
                scenario.Manifest,
                scenario.DocumentArtifact,
                scenario.DatabaseArtifact,
                cancellationTokenSource.Token);

        // Assert
        Assert.Throws<OperationCanceledException>(act);

        Assert.NotNull(
            returnedDocumentPayload);

        AssertBufferCleared(
            returnedDocumentPayload!);

        Assert.False(
            databaseUnprotectionAttempted);
    }

    /// <summary>
    /// Verifies that two different key identities cannot make an otherwise
    /// valid manifest recover the same underlying key material twice.
    /// </summary>
    [Fact]
    public void Recover_WhenBothPurposesResolveToIdenticalKeyBytes_RejectsPair()
    {
        // Arrange
        byte[] sharedKeyBytes =
            RandomNumberGenerator.GetBytes(
                EncryptionKeyMaterial.KeySizeBytes);

        using RecoveryScenario scenario =
            CreateScenario(
                documentKeyBytes: sharedKeyBytes,
                databaseKeyBytes: sharedKeyBytes);

        try
        {
            WindowsVaultKeyRecoveryService service =
                CreateService(scenario);

            // Act
            void act() => service.Recover(
                    scenario.Manifest,
                    scenario.DocumentArtifact,
                    scenario.DatabaseArtifact,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Throws<CryptographicException>(act);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                sharedKeyBytes);
        }
    }

    /// <summary>
    /// Verifies that a cancellation request made before recovery prevents
    /// protected-key unprotection.
    /// </summary>
    [Fact]
    public void Recover_WhenAlreadyCancelled_ThrowsBeforeUnprotection()
    {
        // Arrange
        using RecoveryScenario scenario =
            CreateScenario();

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        int unprotectCallCount = 0;

        var service =
            new WindowsVaultKeyRecoveryService(
                _ =>
                {
                    unprotectCallCount++;

                    return [];
                });

        // Act
        void act() => service.Recover(
                scenario.Manifest,
                scenario.DocumentArtifact,
                scenario.DatabaseArtifact,
                cancellationTokenSource.Token);

        // Assert
        Assert.Throws<OperationCanceledException>(act);

        Assert.Equal(
            0,
            unprotectCallCount);
    }

    /// <summary>
    /// Creates a recovery service whose unprotection delegate returns
    /// the fixture payload corresponding to each protected artifact.
    /// </summary>
    /// <param name="scenario">
    /// The fixture containing the protected artifacts and expected payloads.
    /// </param>
    /// <returns>
    /// A service configured for deterministic recovery tests.
    /// </returns>
    private static WindowsVaultKeyRecoveryService CreateService(
        RecoveryScenario scenario)
    {
        return new WindowsVaultKeyRecoveryService(
            protectedArtifact =>
            {
                if (protectedArtifact.AsSpan().SequenceEqual(
                        scenario.DocumentArtifact))
                {
                    return [.. scenario.DocumentPayload];
                }

                if (protectedArtifact.AsSpan().SequenceEqual(
                        scenario.DatabaseArtifact))
                {
                    return [.. scenario.DatabasePayload];
                }

                throw new CryptographicException(
                    "The supplied protected artifact is not part of the test fixture.");
            });
    }

    /// <summary>
    /// Creates a complete manifest and two corresponding protected-key
    /// fixtures with valid component sizes, digests and key lineage.
    /// </summary>
    /// <param name="useLegacyPayloads">
    /// Whether the fixture should use the original raw 32-byte key format.
    /// </param>
    /// <param name="documentKeyBytes">
    /// Optional document key bytes used by key-separation tests.
    /// </param>
    /// <param name="databaseKeyBytes">
    /// Optional database key bytes used by key-separation tests.
    /// </param>
    /// <returns>
    /// A disposable recovery fixture.
    /// </returns>
    private static RecoveryScenario CreateScenario(
        bool useLegacyPayloads = false,
        byte[]? documentKeyBytes = null,
        byte[]? databaseKeyBytes = null)
    {
        byte[] resolvedDocumentKeyBytes =
            documentKeyBytes?.ToArray()
            ?? RandomNumberGenerator.GetBytes(
                EncryptionKeyMaterial.KeySizeBytes);

        byte[] resolvedDatabaseKeyBytes =
            databaseKeyBytes?.ToArray()
            ?? RandomNumberGenerator.GetBytes(
                EncryptionKeyMaterial.KeySizeBytes);

        byte[] documentArtifact =
            [0x11, 0x12, 0x13, 0x14];

        byte[] databaseArtifact =
            [0x21, 0x22, 0x23, 0x24];

        byte[] databaseSnapshotArtifact =
            [0x31, 0x32];

        int documentKeyVersion =
            useLegacyPayloads ? 0 : 1;

        int databaseKeyVersion =
            useLegacyPayloads ? 0 : 1;

        Guid documentKeyId =
            useLegacyPayloads
                ? GetLegacyKeyId(
                    resolvedDocumentKeyBytes,
                    documentArtifact,
                    EncryptionKeyPurpose.Document)
                : Guid.NewGuid();

        Guid databaseKeyId =
            useLegacyPayloads
                ? GetLegacyKeyId(
                    resolvedDatabaseKeyBytes,
                    databaseArtifact,
                    EncryptionKeyPurpose.Database)
                : Guid.NewGuid();

        byte[] documentPayload =
            useLegacyPayloads
                ? [.. resolvedDocumentKeyBytes]
                : ProtectedEncryptionKeyPayload.Encode(
                    resolvedDocumentKeyBytes,
                    EncryptionKeyPurpose.Document,
                    documentKeyId,
                    documentKeyVersion);

        byte[] databasePayload =
            useLegacyPayloads
                ? [.. resolvedDatabaseKeyBytes]
                : ProtectedEncryptionKeyPayload.Encode(
                    resolvedDatabaseKeyBytes,
                    EncryptionKeyPurpose.Database,
                    databaseKeyId,
                    databaseKeyVersion);

        VaultBackupManifest manifest =
            new()
            {
                BackupId = Guid.NewGuid(),
                VaultIdentity = VaultBackupIdentity.Create(
                    documentKeyId,
                    databaseKeyId),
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
                    new VaultBackupComponentDescriptor
                    {
                        Kind = VaultBackupComponentKind.DatabaseSnapshot,
                        RelativePath = VaultBackupComponentPaths.DatabaseSnapshot,
                        SizeBytes = databaseSnapshotArtifact.LongLength,
                        Sha256 = ComputeSha256(databaseSnapshotArtifact)
                    },
                    new VaultBackupComponentDescriptor
                    {
                        Kind = VaultBackupComponentKind.DocumentEncryptionKeyRecovery,
                        RelativePath = VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,
                        SizeBytes = documentArtifact.LongLength,
                        Sha256 = ComputeSha256(documentArtifact),
                        KeyId = documentKeyId,
                        KeyVersion = documentKeyVersion
                    },
                    new VaultBackupComponentDescriptor
                    {
                        Kind = VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,
                        RelativePath = VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery,
                        SizeBytes = databaseArtifact.LongLength,
                        Sha256 = ComputeSha256(databaseArtifact),
                        KeyId = databaseKeyId,
                        KeyVersion = databaseKeyVersion
                    }
                ]
            };

        CryptographicOperations.ZeroMemory(
            databaseSnapshotArtifact);

        return new RecoveryScenario(
            manifest,
            documentArtifact,
            databaseArtifact,
            documentPayload,
            databasePayload,
            resolvedDocumentKeyBytes,
            resolvedDatabaseKeyBytes,
            documentKeyId,
            databaseKeyId,
            documentKeyVersion,
            databaseKeyVersion);
    }

    /// <summary>
    /// Derives the legacy key identity using the existing protected-payload
    /// codec, then clears the temporary decoded key buffer.
    /// </summary>
    /// <param name="legacyPayload">
    /// The original raw key payload.
    /// </param>
    /// <param name="protectedArtifact">
    /// The corresponding protected artifact bytes.
    /// </param>
    /// <param name="purpose">
    /// The expected key purpose.
    /// </param>
    /// <returns>
    /// The deterministic identity derived by the existing codec.
    /// </returns>
    private static Guid GetLegacyKeyId(
        byte[] legacyPayload,
        byte[] protectedArtifact,
        EncryptionKeyPurpose purpose)
    {
        EncryptionKeyMaterial decodedMaterial =
            ProtectedEncryptionKeyPayload.Decode(
                legacyPayload,
                protectedArtifact,
                purpose);

        try
        {
            return decodedMaterial.KeyId;
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                decodedMaterial.KeyBytes);
        }
    }

    /// <summary>
    /// Replaces one component descriptor while retaining the rest of
    /// the manifest inventory.
    /// </summary>
    /// <param name="manifest">
    /// The manifest to copy.
    /// </param>
    /// <param name="componentKind">
    /// The component kind to replace.
    /// </param>
    /// <param name="update">
    /// The descriptor transformation.
    /// </param>
    /// <returns>
    /// A copied manifest containing the updated descriptor.
    /// </returns>
    private static VaultBackupManifest WithComponent(
        VaultBackupManifest manifest,
        VaultBackupComponentKind componentKind,
        Func<VaultBackupComponentDescriptor, VaultBackupComponentDescriptor> update)
    {
        return manifest with
        {
            Components = [.. manifest.Components
                .Select(
                    component => component.Kind == componentKind
                        ? update(component)
                        : component)]
        };
    }

    /// <summary>
    /// Calculates the uppercase hexadecimal SHA-256 representation
    /// used by backup component descriptors.
    /// </summary>
    /// <param name="bytes">
    /// The component bytes to hash.
    /// </param>
    /// <returns>
    /// A 64-character uppercase hexadecimal digest.
    /// </returns>
    private static string ComputeSha256(
        byte[] bytes)
    {
        byte[] digest =
            SHA256.HashData(bytes);

        try
        {
            return Convert.ToHexString(digest);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                digest);
        }
    }

    /// <summary>
    /// Asserts that an owned key or plaintext buffer has been cleared.
    /// </summary>
    /// <param name="buffer">
    /// The buffer to inspect.
    /// </param>
    private static void AssertBufferCleared(
        byte[] buffer)
    {
        Assert.All(
            buffer,
            value => Assert.Equal(0, value));
    }

    /// <summary>
    /// Owns the test manifest, protected artifacts, plaintext payloads
    /// and original key buffers used by one recovery test.
    /// </summary>
    private sealed class RecoveryScenario : IDisposable
    {
        /// <summary>
        /// Initializes one recovery-test scenario with its manifest, protected artifacts, plaintext payloads,
        /// and key metadata.
        /// </summary>
        /// <param name="manifest">
        /// The backup manifest describing the test vault.
        /// </param>
        /// <param name="documentArtifact">
        /// The protected document-key artifact.
        /// </param>
        /// <param name="databaseArtifact">
        /// The protected database-key artifact.
        /// </param>
        /// <param name="documentPayload">
        /// The plaintext document-key payload used by the scenario.
        /// </param>
        /// <param name="databasePayload">
        /// The plaintext database-key payload used by the scenario.
        /// </param>
        /// <param name="documentKeyBytes">
        /// The document encryption key buffer owned by the scenario.
        /// </param>
        /// <param name="databaseKeyBytes">
        /// The database encryption key buffer owned by the scenario.
        /// </param>
        /// <param name="documentKeyId">
        /// The document encryption-key identity.
        /// </param>
        /// <param name="databaseKeyId">
        /// The database encryption-key identity.
        /// </param>
        /// <param name="documentKeyVersion">
        /// The document encryption-key version.
        /// </param>
        /// <param name="databaseKeyVersion">
        /// The database encryption-key version.
        /// </param>
        public RecoveryScenario(
            VaultBackupManifest manifest,
            byte[] documentArtifact,
            byte[] databaseArtifact,
            byte[] documentPayload,
            byte[] databasePayload,
            byte[] documentKeyBytes,
            byte[] databaseKeyBytes,
            Guid documentKeyId,
            Guid databaseKeyId,
            int documentKeyVersion,
            int databaseKeyVersion)
        {
            Manifest = manifest;
            DocumentArtifact = documentArtifact;
            DatabaseArtifact = databaseArtifact;
            DocumentPayload = documentPayload;
            DatabasePayload = databasePayload;
            DocumentKeyBytes = documentKeyBytes;
            DatabaseKeyBytes = databaseKeyBytes;
            DocumentKeyId = documentKeyId;
            DatabaseKeyId = databaseKeyId;
            DocumentKeyVersion = documentKeyVersion;
            DatabaseKeyVersion = databaseKeyVersion;
        }

        /// <summary>
        /// Gets the backup manifest used by the recovery scenario.
        /// </summary>
        public VaultBackupManifest Manifest { get; }

        /// <summary>
        /// Gets the protected document-key artifact.
        /// </summary>
        public byte[] DocumentArtifact { get; }

        /// <summary>
        /// Gets the protected database-key artifact.
        /// </summary>
        public byte[] DatabaseArtifact { get; }

        /// <summary>
        /// Gets the plaintext document-key payload owned by the scenario.
        /// </summary>
        public byte[] DocumentPayload { get; }

        /// <summary>
        /// Gets the plaintext database-key payload owned by the scenario.
        /// </summary>
        public byte[] DatabasePayload { get; }

        /// <summary>
        /// Gets the document encryption-key buffer owned by the scenario.
        /// </summary>
        public byte[] DocumentKeyBytes { get; }

        /// <summary>
        /// Gets the database encryption-key buffer owned by the scenario.
        /// </summary>
        public byte[] DatabaseKeyBytes { get; }

        /// <summary>
        /// Gets the document encryption-key identity.
        /// </summary>
        public Guid DocumentKeyId { get; }

        /// <summary>
        /// Gets the database encryption-key identity.
        /// </summary>
        public Guid DatabaseKeyId { get; }

        /// <summary>
        /// Gets the document encryption-key version.
        /// </summary>
        public int DocumentKeyVersion { get; }

        /// <summary>
        /// Gets the database encryption-key version.
        /// </summary>
        public int DatabaseKeyVersion { get; }

        /// <summary>
        /// Clears the fixture's plaintext key material and payload buffers.
        /// </summary>
        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(
                DocumentKeyBytes);

            CryptographicOperations.ZeroMemory(
                DatabaseKeyBytes);

            CryptographicOperations.ZeroMemory(
                DocumentPayload);

            CryptographicOperations.ZeroMemory(
                DatabasePayload);

            CryptographicOperations.ZeroMemory(
                DocumentArtifact);

            CryptographicOperations.ZeroMemory(
                DatabaseArtifact);
        }
    }
}
