using DeskVault.Infrastructure.Backup;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies exact staged-directory inventory, manifest consistency and
/// component integrity validation for vault backups.
/// </summary>
public sealed class VaultBackupStagedSetValidatorTests
{
    /// <summary>
    /// Verifies that a complete staged set with one document artifact
    /// passes manifest and component validation.
    /// </summary>
    [Fact]
    public async Task ValidateAsync_WhenAllDeclaredComponentsArePresent_Completes()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupManifest manifest =
            context.CreateValidStagedSet(
                includeDocumentArtifact: true);

        // Act
        VaultBackupManifest validatedManifest =
            await VaultBackupStagedSetValidator.ValidateAsync(
                context.StagingDirectory,
                context.SerializedManifest,
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            manifest.BackupId,
            validatedManifest.BackupId);

        Assert.Equal(
            4,
            validatedManifest.Components.Count);
    }

    /// <summary>
    /// Verifies that complete staged-set validation returns a typed
    /// backup-set view with the canonical root and manifest paths.
    /// </summary>
    [Fact]
    public async Task ValidateSetAsync_WhenAllDeclaredComponentsArePresent_ReturnsValidatedBackupSet()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupManifest expectedManifest =
            context.CreateValidStagedSet(
                includeDocumentArtifact: true);

        // Act
        VaultBackupSet validatedBackupSet =
            await VaultBackupStagedSetValidator.ValidateSetAsync(
                context.StagingDirectory,
                context.SerializedManifest,
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(context.StagingDirectory)),
            validatedBackupSet.RootDirectoryPath);

        Assert.Equal(
            expectedManifest.BackupId,
            validatedBackupSet.BackupId);

        Assert.Equal(
            expectedManifest.Components,
            validatedBackupSet.Manifest.Components);

        Assert.Equal(
            Path.Combine(
                validatedBackupSet.RootDirectoryPath,
                VaultBackupStagedSetValidator.ManifestFileName),
            validatedBackupSet.ManifestFilePath);

        VaultBackupComponentDescriptor databaseComponent =
            validatedBackupSet.Manifest.Components.Single(
                component =>
                    component.Kind ==
                    VaultBackupComponentKind.DatabaseSnapshot);

        Assert.Equal(
            Path.Combine(
                validatedBackupSet.RootDirectoryPath,
                "Database",
                "DeskVault.db"),
            validatedBackupSet.GetComponentPath(
                databaseComponent));
    }

    /// <summary>
    /// Verifies that a backup-set view snapshots a caller-owned mutable
    /// component list instead of retaining the mutable collection.
    /// </summary>
    [Fact]
    public void VaultBackupSet_WhenSourceComponentListChanges_PreservesValidatedInventory()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupManifest manifest =
            context.CreateValidStagedSet(
                includeDocumentArtifact: true);

        List<VaultBackupComponentDescriptor> mutableComponents =
        [
            .. manifest.Components
        ];

        VaultBackupManifest mutableManifest =
            manifest with
            {
                Components = mutableComponents
            };

        // Act
        VaultBackupSet backupSet =
            new(
                context.StagingDirectory,
                mutableManifest);

        mutableComponents.Clear();

        // Assert
        Assert.Equal(
            manifest.Components.Count,
            backupSet.Manifest.Components.Count);

        Assert.Equal(
            manifest.Components[0],
            backupSet.Manifest.Components[0]);
    }

    /// <summary>
    /// Verifies that a backup-set view cannot resolve a component
    /// that is absent from its manifest inventory.
    /// </summary>
    [Fact]
    public void GetComponentPath_WhenComponentIsNotDeclared_ThrowsArgumentException()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupManifest manifest =
            context.CreateValidStagedSet(
                includeDocumentArtifact: true);

        VaultBackupSet backupSet =
            new(
                context.StagingDirectory,
                manifest);

        VaultBackupComponentDescriptor undeclaredComponent =
            manifest.Components[0] with
            {
                RelativePath = "Database/undeclared.db"
            };

        // Act
        void Act()
        {
            _ = backupSet.GetComponentPath(
                undeclaredComponent);
        }

        // Assert
        Assert.Throws<ArgumentException>(
            Act);
    }

    /// <summary>
    /// Verifies that the backup-set abstraction independently rejects
    /// a manifest containing an unsafe component path.
    /// </summary>
    [Fact]
    public void VaultBackupSet_WhenManifestContainsTraversalPath_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupManifest manifest =
            context.CreateValidStagedSet(
                includeDocumentArtifact: true);

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[0] with
            {
                RelativePath = "../outside.db"
            };

        VaultBackupComponentDescriptor[] components =
        [
            .. manifest.Components
        ];

        components[0] = invalidComponent;

        VaultBackupManifest invalidManifest =
            manifest with
            {
                Components = components
            };

        // Act
        void Act()
        {
            _ = new VaultBackupSet(
                context.StagingDirectory,
                invalidManifest);
        }

        // Assert
        Assert.Throws<InvalidDataException>(
            Act);
    }
    /// <summary>
    /// Verifies that an empty Documents directory is valid when the
    /// database snapshot contains no document identities.
    /// </summary>
    [Fact]
    public async Task ValidateAsync_WhenSnapshotContainsNoDocuments_AcceptsEmptyDocumentsDirectory()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupManifest manifest =
            context.CreateValidStagedSet(
                includeDocumentArtifact: false);

        // Act
        VaultBackupManifest validatedManifest =
            await VaultBackupStagedSetValidator.ValidateAsync(
                context.StagingDirectory,
                context.SerializedManifest,
                Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            manifest.BackupId,
            validatedManifest.BackupId);

        Assert.Equal(
            3,
            validatedManifest.Components.Count);

        Assert.Empty(
            Directory.EnumerateFileSystemEntries(
                Path.Combine(
                    context.StagingDirectory,
                    "Documents")));
    }

    /// <summary>
    /// Verifies that a missing manifest-declared component prevents the
    /// staged backup from passing validation.
    /// </summary>
    [Fact]
    public async Task ValidateAsync_WhenDeclaredComponentIsMissing_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        _ = context.CreateValidStagedSet(
            includeDocumentArtifact: true);

        File.Delete(
            Path.Combine(
                context.StagingDirectory,
                "Database",
                "DeskVault.db"));

        // Act
        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(
                () => VaultBackupStagedSetValidator.ValidateAsync(
                    context.StagingDirectory,
                    context.SerializedManifest,
                    Xunit.TestContext.Current.CancellationToken));

        // Assert
        Assert.Contains(
            "missing",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that component bytes altered after manifest creation
    /// are rejected by their SHA-256 integrity evidence.
    /// </summary>
    [Fact]
    public async Task ValidateAsync_WhenComponentContentChanges_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        _ = context.CreateValidStagedSet(
            includeDocumentArtifact: true);

        string documentArtifactPath =
            Path.Combine(
                context.StagingDirectory,
                "Documents",
                $"{context.DocumentId:N}.dvault");

        await File.WriteAllBytesAsync(
            documentArtifactPath,
            [0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08],
            Xunit.TestContext.Current.CancellationToken);

        // Act
        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(
                () => VaultBackupStagedSetValidator.ValidateAsync(
                    context.StagingDirectory,
                    context.SerializedManifest,
                    Xunit.TestContext.Current.CancellationToken));

        // Assert
        Assert.Contains(
            "SHA-256",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that an extra filesystem entry cannot be silently accepted
    /// even when every manifest-declared component is valid.
    /// </summary>
    [Fact]
    public async Task ValidateAsync_WhenUnexpectedFileExists_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        _ = context.CreateValidStagedSet(
            includeDocumentArtifact: true);

        await File.WriteAllTextAsync(
            Path.Combine(
                context.StagingDirectory,
                "Security",
                "temporary.key"),
            "unexpected",
            Xunit.TestContext.Current.CancellationToken);

        // Act
        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(
                () => VaultBackupStagedSetValidator.ValidateAsync(
                    context.StagingDirectory,
                    context.SerializedManifest,
                    Xunit.TestContext.Current.CancellationToken));

        // Assert
        Assert.Contains(
            "unexpected",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that an unexpected directory is rejected even when it
    /// contains no files.
    /// </summary>
    [Fact]
    public async Task ValidateAsync_WhenUnexpectedDirectoryExists_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        _ = context.CreateValidStagedSet(
            includeDocumentArtifact: true);

        Directory.CreateDirectory(
            Path.Combine(
                context.StagingDirectory,
                "Documents",
                "Nested"));

        // Act
        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(
                () => VaultBackupStagedSetValidator.ValidateAsync(
                    context.StagingDirectory,
                    context.SerializedManifest,
                    Xunit.TestContext.Current.CancellationToken));

        // Assert
        Assert.Contains(
            "unexpected directories",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that the on-disk manifest must match the exact serialized
    /// bytes supplied by the manifest factory.
    /// </summary>
    [Fact]
    public async Task ValidateAsync_WhenStagedManifestChanges_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        _ = context.CreateValidStagedSet(
            includeDocumentArtifact: false);

        await File.AppendAllTextAsync(
            Path.Combine(
                context.StagingDirectory,
                VaultBackupStagedSetValidator.ManifestFileName),
            " ",
            Xunit.TestContext.Current.CancellationToken);

        // Act
        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(
                () => VaultBackupStagedSetValidator.ValidateAsync(
                    context.StagingDirectory,
                    context.SerializedManifest,
                    Xunit.TestContext.Current.CancellationToken));

        // Assert
        Assert.Contains(
            "manifest",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that cancellation is observed before the staged directory
    /// is inspected.
    /// </summary>
    [Fact]
    public async Task ValidateAsync_WhenAlreadyCancelled_ThrowsOperationCanceledException()
    {
        // Arrange
        using var context = new TestContext();

        _ = context.CreateValidStagedSet(
            includeDocumentArtifact: true);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        await cancellationTokenSource.CancelAsync();

        // Act
        OperationCanceledException exception =
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => VaultBackupStagedSetValidator.ValidateAsync(
                    context.StagingDirectory,
                    context.SerializedManifest,
                    cancellationTokenSource.Token));

        // Assert
        Assert.NotNull(exception);
    }

    /// <summary>
    /// Owns an isolated staged directory and constructs a manifest whose
    /// descriptors match the synthetic component files written into it.
    /// </summary>
    private sealed class TestContext : IDisposable
    {
        private readonly Guid _documentKeyId = Guid.NewGuid();
        private readonly Guid _databaseKeyId = Guid.NewGuid();

        /// <summary>
        /// Gets the isolated test root directory.
        /// </summary>
        public string RootDirectory { get; }

        /// <summary>
        /// Gets the candidate backup directory used by the test.
        /// </summary>
        public string StagingDirectory { get; }

        /// <summary>
        /// Gets the identity of the optional test document.
        /// </summary>
        public Guid DocumentId { get; } = Guid.NewGuid();

        /// <summary>
        /// Gets the exact serialized manifest written into the staged set.
        /// </summary>
        public byte[] SerializedManifest { get; private set; } = [];

        /// <summary>
        /// Creates an isolated root for one staged-set validation test.
        /// </summary>
        public TestContext()
        {
            RootDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    "DeskVaultVaultBackupStagedSetValidatorTests",
                    Guid.NewGuid().ToString("N"));

            StagingDirectory =
                Path.Combine(
                    RootDirectory,
                    "Candidate.staging");

            Directory.CreateDirectory(
                RootDirectory);
        }

        /// <summary>
        /// Creates a valid synthetic staged set with the required database
        /// and key components and an optional document artifact.
        /// </summary>
        /// <param name="includeDocumentArtifact">
        /// True to add one document component; false to create an empty
        /// document inventory.
        /// </param>
        /// <returns>
        /// The manifest represented by the staged files.
        /// </returns>
        public VaultBackupManifest CreateValidStagedSet(
            bool includeDocumentArtifact)
        {
            Directory.CreateDirectory(
                StagingDirectory);

            Directory.CreateDirectory(
                Path.Combine(StagingDirectory, "Database"));

            Directory.CreateDirectory(
                Path.Combine(StagingDirectory, "Documents"));

            Directory.CreateDirectory(
                Path.Combine(StagingDirectory, "Security"));

            byte[] databaseBytes =
            [
                0x31, 0x72, 0x19, 0xA4,
                0xD2, 0x08, 0x55, 0xC1,
                0xE3, 0x40, 0x9B, 0x67,
                0x2D, 0x88, 0xFA, 0x13
            ];

            byte[] documentKeyArtifact =
            [
                0x20, 0x21, 0x22, 0x23,
                0x24, 0x25, 0x26, 0x27
            ];

            byte[] databaseKeyArtifact =
            [
                0x70, 0x71, 0x72, 0x73,
                0x74, 0x75, 0x76, 0x77
            ];

            var componentFiles =
                new Dictionary<string, byte[]>(
                    StringComparer.Ordinal)
                {
                    [VaultBackupComponentPaths.DatabaseSnapshot] =
                        databaseBytes,

                    [VaultBackupComponentPaths.DocumentEncryptionKeyRecovery] =
                        documentKeyArtifact,

                    [VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery] =
                        databaseKeyArtifact
                };

            var components =
                new List<VaultBackupComponentDescriptor>
                {
                    CreateComponent(
                        VaultBackupComponentKind.DatabaseSnapshot,
                        VaultBackupComponentPaths.DatabaseSnapshot,
                        databaseBytes)
                };

            if (includeDocumentArtifact)
            {
                byte[] documentBytes =
                [
                    0xD1, 0xD2, 0xD3, 0xD4,
                    0xA1, 0xA2, 0xA3, 0xA4
                ];

                string documentRelativePath =
                    VaultBackupComponentPaths.GetDocumentArtifactPath(
                        DocumentId);

                componentFiles.Add(
                    documentRelativePath,
                    documentBytes);

                components.Add(
                    CreateComponent(
                        VaultBackupComponentKind.DocumentArtifact,
                        documentRelativePath,
                        documentBytes,
                        documentId: DocumentId));
            }

            components.Add(
                CreateComponent(
                    VaultBackupComponentKind.DocumentEncryptionKeyRecovery,
                    VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,
                    documentKeyArtifact,
                    keyId: _documentKeyId,
                    keyVersion: 1));

            components.Add(
                CreateComponent(
                    VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,
                    VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery,
                    databaseKeyArtifact,
                    keyId: _databaseKeyId,
                    keyVersion: 1));

            foreach (KeyValuePair<string, byte[]> componentFile
                     in componentFiles)
            {
                string componentPath =
                    Path.Combine(
                        StagingDirectory,
                        componentFile.Key.Replace(
                            '/',
                            Path.DirectorySeparatorChar));

                File.WriteAllBytes(
                    componentPath,
                    componentFile.Value);
            }

            var manifest =
                new VaultBackupManifest
                {
                    FormatVersion =
                        VaultBackupManifest.CurrentFormatVersion,

                    BackupId =
                        Guid.NewGuid(),

                    VaultIdentity =
                        VaultBackupIdentity.Create(
                            _documentKeyId,
                            _databaseKeyId),

                    CreatedAtUtc =
                        DateTimeOffset.UtcNow,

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

            VaultBackupManifestValidator.Validate(
                manifest);

            SerializedManifest =
                VaultBackupManifestSerializer.Serialize(
                    manifest);

            File.WriteAllBytes(
                Path.Combine(
                    StagingDirectory,
                    VaultBackupStagedSetValidator.ManifestFileName),
                SerializedManifest);

            return manifest;
        }

        /// <summary>
        /// Removes the isolated test directory and all its test files.
        /// </summary>
        public void Dispose()
        {
            if (Directory.Exists(RootDirectory))
            {
                Directory.Delete(
                    RootDirectory,
                    recursive: true);
            }
        }

        /// <summary>
        /// Creates a descriptor using the exact synthetic component bytes.
        /// </summary>
        private static VaultBackupComponentDescriptor CreateComponent(
            VaultBackupComponentKind kind,
            string relativePath,
            byte[] content,
            Guid? documentId = null,
            Guid? keyId = null,
            int? keyVersion = null)
        {
            byte[] digest =
                SHA256.HashData(
                    content);

            try
            {
                return new VaultBackupComponentDescriptor
                {
                    Kind = kind,
                    RelativePath = relativePath,
                    SizeBytes = content.LongLength,
                    Sha256 = Convert.ToHexString(digest),
                    DocumentId = documentId,
                    KeyId = keyId,
                    KeyVersion = keyVersion
                };
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    digest);
            }
        }
    }
}
