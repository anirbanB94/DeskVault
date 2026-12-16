using DeskVault.Infrastructure.Backup;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies creation, read-back validation, no-overwrite publication and
/// failure cleanup for versioned single-file vault backup packages.
/// </summary>
/// <remarks>
/// Tests use an isolated temporary filesystem because file publication and
/// ZIP archive behavior are the responsibilities under test. The writer is
/// a static Infrastructure boundary with no injected collaborators, so
/// mocking is not applicable. Each test follows Arrange, Act and Assert.
/// </remarks>
public sealed class VaultBackupPackageWriterTests
{
    /// <summary>
    /// Verifies that a valid backup set is published with the exact
    /// manifest-declared entries and unchanged component bytes.
    /// </summary>
    [Fact]
    public async Task WriteAsync_WhenValidatedSetIsValid_PublishesExactlyDeclaredPackageEntries()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupSet backupSet =
            await context.CreateValidatedBackupSetAsync(
                Xunit.TestContext.Current.CancellationToken);

        string packagePath =
            Path.Combine(
                context.DestinationDirectory,
                $"DeskVault-{backupSet.BackupId:N}{VaultBackupPackageFormat.PackageFileExtension}");

        // Act
        long packageLength =
            await VaultBackupPackageWriter.WriteAsync(
                backupSet,
                packagePath,
                cancellationToken: Xunit.TestContext.Current.CancellationToken);

        // Assert
        Assert.True(
            File.Exists(packagePath));

        Assert.Equal(
            new FileInfo(packagePath).Length,
            packageLength);

        byte[] encryptedPackageBytes =
            await File.ReadAllBytesAsync(
                packagePath,
                Xunit.TestContext.Current.CancellationToken);

        Assert.True(
            encryptedPackageBytes.Length >=
            VaultBackupPackageEncryption.FixedHeaderLength);

        Assert.True(
            VaultBackupPackageEncryption.IsEncryptedEnvelope(
                encryptedPackageBytes.AsSpan(
                    0,
                    VaultBackupPackageEncryption.FixedHeaderLength)));

        // The physical package must not expose the ZIP control-entry names.
        string physicalPackageText =
            Encoding.UTF8.GetString(
                encryptedPackageBytes);

        Assert.False(
            physicalPackageText.Contains(
                VaultBackupPackageFormat.FormatDescriptorEntryName,
                StringComparison.Ordinal));

        Assert.False(
            physicalPackageText.Contains(
                VaultBackupPackageFormat.ManifestEntryName,
                StringComparison.Ordinal));

        await using var encryptedPackageFileStream =
            new FileStream(
                packagePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                81920,
                FileOptions.Asynchronous |
                FileOptions.RandomAccess);

        // The authenticated read stream takes ownership after successful
        // validation. The local using guard also covers initialization failure.
        await using var packageStream =
            await VaultBackupPackageEncryptionReadStream.OpenAsync(
                encryptedPackageFileStream,
                Xunit.TestContext.Current.CancellationToken);

        using var archive =
            new ZipArchive(
                packageStream,
                ZipArchiveMode.Read,
                leaveOpen: true);

        string[] expectedEntryNames =
        [
            VaultBackupPackageFormat.FormatDescriptorEntryName,
            VaultBackupPackageFormat.ManifestEntryName,
            .. backupSet.Manifest.Components.Select(
                component => component.RelativePath)
        ];

        string[] actualEntryNames =
        [
            .. archive.Entries.Select(
                entry => entry.FullName)
        ];

        Assert.Equal(
            expectedEntryNames.Length,
            actualEntryNames.Length);

        Assert.True(
            new HashSet<string>(
                expectedEntryNames,
                StringComparer.Ordinal).SetEquals(actualEntryNames));

        byte[] serializedFormatDescriptor =
            await ReadEntryBytesAsync(
                archive,
                VaultBackupPackageFormat.FormatDescriptorEntryName,
                Xunit.TestContext.Current.CancellationToken);

        VaultBackupPackageFormatDescriptor formatDescriptor =
            VaultBackupPackageFormatSerializer.Deserialize(
                serializedFormatDescriptor);

        VaultBackupPackageFormatValidator.Validate(
            formatDescriptor);

        Assert.Equal(
            VaultBackupPackageFormat.FormatIdentifier,
            formatDescriptor.FormatIdentifier);

        Assert.Equal(
            VaultBackupPackageFormat.CurrentFormatVersion,
            formatDescriptor.FormatVersion);

        byte[] serializedManifest =
            await ReadEntryBytesAsync(
                archive,
                VaultBackupPackageFormat.ManifestEntryName,
                Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            context.SerializedManifest,
            serializedManifest);

        foreach (VaultBackupComponentDescriptor component
                 in backupSet.Manifest.Components)
        {
            byte[] expectedComponentBytes =
                await File.ReadAllBytesAsync(
                    backupSet.GetComponentPath(component),
                    Xunit.TestContext.Current.CancellationToken);

            byte[] actualComponentBytes =
                await ReadEntryBytesAsync(
                    archive,
                    component.RelativePath,
                    Xunit.TestContext.Current.CancellationToken);

            Assert.Equal(
                expectedComponentBytes,
                actualComponentBytes);
        }
    }

    /// <summary>
    /// Verifies that an existing destination package is never overwritten.
    /// </summary>
    [Fact]
    public async Task WriteAsync_WhenDestinationAlreadyExists_PreservesExistingFile()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupSet backupSet =
            await context.CreateValidatedBackupSetAsync(
                Xunit.TestContext.Current.CancellationToken);

        string packagePath =
            Path.Combine(
                context.DestinationDirectory,
                $"existing{VaultBackupPackageFormat.PackageFileExtension}");

        byte[] existingContent =
        [
            0x44, 0x65, 0x73, 0x6B, 0x56, 0x61, 0x75, 0x6C, 0x74
        ];

        await File.WriteAllBytesAsync(
            packagePath,
            existingContent,
            Xunit.TestContext.Current.CancellationToken);

        // Act
        async Task Act()
        {
            _ = await VaultBackupPackageWriter.WriteAsync(
                backupSet,
                packagePath,
                cancellationToken: Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<IOException>(
            Act);

        byte[] preservedContent =
            await File.ReadAllBytesAsync(
                packagePath,
                cancellationToken: Xunit.TestContext.Current.CancellationToken);

        Assert.Equal(
            existingContent,
            preservedContent);

        Assert.Empty(
            Directory.EnumerateFiles(
                context.DestinationDirectory,
                "*.tmp"));
    }

    /// <summary>
    /// Verifies that a component changed after staged-set validation
    /// prevents package publication and removes the temporary archive.
    /// </summary>
    [Fact]
    public async Task WriteAsync_WhenComponentChangesAfterValidation_RejectsPackageAndCleansTemporaryFile()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupSet backupSet =
            await context.CreateValidatedBackupSetAsync(
                Xunit.TestContext.Current.CancellationToken);

        VaultBackupComponentDescriptor component =
            backupSet.Manifest.Components.Single(
                candidate =>
                    candidate.Kind ==
                    VaultBackupComponentKind.DatabaseSnapshot);

        string componentPath =
            backupSet.GetComponentPath(
                component);

        byte[] alteredComponentBytes =
            await File.ReadAllBytesAsync(
                componentPath,
                Xunit.TestContext.Current.CancellationToken);

        // Preserve the length so the digest check is the failing invariant.
        alteredComponentBytes[0] ^= 0xFF;

        await File.WriteAllBytesAsync(
            componentPath,
            alteredComponentBytes,
            Xunit.TestContext.Current.CancellationToken);

        string packagePath =
            Path.Combine(
                context.DestinationDirectory,
                $"tampered{VaultBackupPackageFormat.PackageFileExtension}");

        // Act
        async Task Act()
        {
            _ = await VaultBackupPackageWriter.WriteAsync(
                backupSet,
                packagePath,
                cancellationToken: Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            Act);

        Assert.False(
            File.Exists(packagePath));

        Assert.Empty(
            Directory.EnumerateFiles(
                context.DestinationDirectory,
                "*.tmp"));
    }

    /// <summary>
    /// Verifies that a manifest changed after staged-set validation
    /// prevents package creation.
    /// </summary>
    [Fact]
    public async Task WriteAsync_WhenManifestChangesAfterValidation_RejectsPackage()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupSet backupSet =
            await context.CreateValidatedBackupSetAsync(
                Xunit.TestContext.Current.CancellationToken);

        byte[] alteredManifest =
        [
            .. context.SerializedManifest,
            0x20
        ];

        await File.WriteAllBytesAsync(
            backupSet.ManifestFilePath,
            alteredManifest,
            Xunit.TestContext.Current.CancellationToken);

        string packagePath =
            Path.Combine(
                context.DestinationDirectory,
                $"altered-manifest{VaultBackupPackageFormat.PackageFileExtension}");

        // Act
        async Task Act()
        {
            _ = await VaultBackupPackageWriter.WriteAsync(
                backupSet,
                packagePath,
                cancellationToken: Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            Act);

        Assert.False(
            File.Exists(packagePath));

        Assert.Empty(
            Directory.EnumerateFiles(
                context.DestinationDirectory,
                "*.tmp"));
    }

    /// <summary>
    /// Verifies that an undeclared source entry introduced after validation
    /// prevents publication of a package with an incomplete inventory.
    /// </summary>
    [Fact]
    public async Task WriteAsync_WhenUndeclaredSourceEntryAppearsAfterValidation_RejectsPackage()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupSet backupSet =
            await context.CreateValidatedBackupSetAsync(
                Xunit.TestContext.Current.CancellationToken);

        string unexpectedFilePath =
            Path.Combine(
                backupSet.RootDirectoryPath,
                "unexpected.tmp");

        await File.WriteAllTextAsync(
            unexpectedFilePath,
            "unexpected",
            Xunit.TestContext.Current.CancellationToken);

        string packagePath =
            Path.Combine(
                context.DestinationDirectory,
                $"unexpected-entry{VaultBackupPackageFormat.PackageFileExtension}");

        // Act
        async Task Act()
        {
            _ = await VaultBackupPackageWriter.WriteAsync(
                backupSet,
                packagePath,
                cancellationToken: Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            Act);

        Assert.False(
            File.Exists(packagePath));

        Assert.Empty(
            Directory.EnumerateFiles(
                context.DestinationDirectory,
                "*.tmp"));
    }

    /// <summary>
    /// Verifies that a pre-cancelled operation creates neither a package
    /// nor an operation-owned temporary file.
    /// </summary>
    [Fact]
    public async Task WriteAsync_WhenCancellationIsRequestedBeforeStart_CreatesNoFiles()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupSet backupSet =
            await context.CreateValidatedBackupSetAsync(
                Xunit.TestContext.Current.CancellationToken);

        string packagePath =
            Path.Combine(
                context.DestinationDirectory,
                $"cancelled{VaultBackupPackageFormat.PackageFileExtension}");

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        // Act
        async Task Act()
        {
            _ = await VaultBackupPackageWriter.WriteAsync(
                backupSet,
                packagePath,
                cancellationToken: cancellationTokenSource.Token);
        }

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            Act);

        Assert.False(
            File.Exists(packagePath));

        Assert.Empty(
            Directory.EnumerateFiles(
                context.DestinationDirectory));
    }

    /// <summary>
    /// Verifies that the writer rejects destinations that do not use
    /// the supported DeskVault package extension.
    /// </summary>
    [Fact]
    public async Task WriteAsync_WhenDestinationExtensionIsUnsupported_ThrowsArgumentException()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupSet backupSet =
            await context.CreateValidatedBackupSetAsync(
                Xunit.TestContext.Current.CancellationToken);

        string packagePath =
            Path.Combine(
                context.DestinationDirectory,
                "backup.zip");

        // Act
        async Task Act()
        {
            _ = await VaultBackupPackageWriter.WriteAsync(
                backupSet,
                packagePath,
                cancellationToken: Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<ArgumentException>(
            Act);

        Assert.Empty(
            Directory.EnumerateFiles(
                context.DestinationDirectory));
    }

    /// <summary>
    /// Verifies cancellation inside production-reader component integrity
    /// validation removes the temporary package and preserves an earlier package.
    /// </summary>
    [Fact]
    public async Task WriteAsync_WhenCancelledDuringProductionReaderReadBackValidation_CleansTemporaryPackageAndPreservesEarlierPackage()
    {
        // Arrange
        using var context = new TestContext();

        CancellationToken testCancellationToken =
            Xunit.TestContext.Current.CancellationToken;

        VaultBackupSet backupSet =
            await context.CreateValidatedBackupSetAsync(
                testCancellationToken);

        string existingPackagePath =
            Path.Combine(
                context.DestinationDirectory,
                $"earlier-completed{VaultBackupPackageFormat.PackageFileExtension}");

        string cancelledPackagePath =
            Path.Combine(
                context.DestinationDirectory,
                $"cancelled-read-back{VaultBackupPackageFormat.PackageFileExtension}");

        // Establish an independently readable completed package before
        // attempting the package whose read-back validation will be cancelled.
        _ = await VaultBackupPackageWriter.WriteAsync(
            backupSet,
            existingPackagePath,
            cancellationToken: testCancellationToken);

        byte[] originalPackageBytes =
            await File.ReadAllBytesAsync(
                existingPackagePath,
                testCancellationToken);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        int componentValidationNotifications = 0;

        // Act
        async Task Act()
        {
            _ = await VaultBackupPackageWriter.WriteAsync(
                backupSet,
                cancelledPackagePath,
                packageReadBackValidationComponentStarted: () =>
                {
                    componentValidationNotifications++;

                    // The production reader has opened a manifest-declared
                    // component stream and is about to read it for digest validation.
                    cancellationTokenSource.Cancel();
                },
                cancellationToken: cancellationTokenSource.Token);
        }

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(Act);

        Assert.Equal(
            1,
            componentValidationNotifications);

        Assert.False(
            File.Exists(cancelledPackagePath));

        Assert.Empty(
            Directory.EnumerateFiles(
                context.DestinationDirectory,
                ".*.tmp",
                SearchOption.TopDirectoryOnly));

        Assert.Equal(
            existingPackagePath,
            Assert.Single(
                Directory.EnumerateFiles(
                    context.DestinationDirectory,
                    "*.dvaultbackup",
                    SearchOption.TopDirectoryOnly)),
            ignoreCase: true);

        Assert.Equal(
            originalPackageBytes,
            await File.ReadAllBytesAsync(
                existingPackagePath,
                testCancellationToken));

        // Reopen the earlier package independently after the failed attempt.
        await using VaultBackupPackageReadSession existingReadSession =
            await VaultBackupPackageReader.OpenAsync(
                existingPackagePath,
                testCancellationToken);

        Assert.Equal(
            backupSet.BackupId,
            existingReadSession.BackupId);
    }

    /// <summary>
    /// Verifies cancellation after encrypted metadata is written removes
    /// the unpublished temporary package.
    /// </summary>
    [Fact]
    public async Task WriteAsync_WhenCancelledAfterPackageMetadataIsWritten_CleansTemporaryPackage()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupSet backupSet =
            await context.CreateValidatedBackupSetAsync(
                Xunit.TestContext.Current.CancellationToken);

        string packagePath =
            Path.Combine(
                context.DestinationDirectory,
                $"cancelled-during-write{VaultBackupPackageFormat.PackageFileExtension}");

        using var cancellationTokenSource =
            new CancellationTokenSource();

        int packageWritingNotifications = 0;

        // Act
        async Task Act()
        {
            _ = await VaultBackupPackageWriter.WriteAsync(
                backupSet,
                packagePath,
                packageWritingStarted: () =>
                {
                    packageWritingNotifications++;
                    cancellationTokenSource.Cancel();
                },
                cancellationToken: cancellationTokenSource.Token);
        }

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(Act);

        Assert.Equal(1, packageWritingNotifications);
        Assert.False(File.Exists(packagePath));
        Assert.Empty(Directory.EnumerateFiles(context.DestinationDirectory));
    }

    /// <summary>
    /// Verifies that a production-reader rejection during package read-back
    /// prevents publication and preserves an earlier completed package.
    /// </summary>
    [Fact]
    public async Task WriteAsync_WhenProductionReaderRejectsReadBackPackage_DoesNotPublishAndPreservesEarlierPackage()
    {
        // Arrange
        using var context = new TestContext();

        CancellationToken cancellationToken =
            Xunit.TestContext.Current.CancellationToken;

        VaultBackupSet backupSet =
            await context.CreateValidatedBackupSetAsync(
                cancellationToken);

        string existingPackagePath =
            Path.Combine(
                context.DestinationDirectory,
                $"earlier-completed{VaultBackupPackageFormat.PackageFileExtension}");

        string rejectedPackagePath =
            Path.Combine(
                context.DestinationDirectory,
                $"rejected-by-read-back{VaultBackupPackageFormat.PackageFileExtension}");

        _ = await VaultBackupPackageWriter.WriteAsync(
            backupSet,
            existingPackagePath,
            cancellationToken: cancellationToken);

        byte[] existingPackageBytes =
            await File.ReadAllBytesAsync(
                existingPackagePath,
                cancellationToken);

        int readBackValidationNotifications = 0;

        // Act
        async Task Act()
        {
            _ = await VaultBackupPackageWriter.WriteAsync(
                backupSet,
                rejectedPackagePath,
                packageReadBackValidationComponentStarted: () =>
                {
                    readBackValidationNotifications++;

                    throw new InvalidDataException(
                        "Synthetic production-reader component-validation rejection.");
                },
                cancellationToken: cancellationToken);
        }

        InvalidDataException validationException =
            await Assert.ThrowsAsync<InvalidDataException>(
                Act);

        // Assert
        Assert.Contains(
            "production-reader",
            validationException.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.Equal(
            1,
            readBackValidationNotifications);

        Assert.False(
            File.Exists(rejectedPackagePath));

        Assert.Empty(
            Directory.EnumerateFiles(
                context.DestinationDirectory,
                ".*.tmp",
                SearchOption.TopDirectoryOnly));

        string onlyPublishedPackage =
            Assert.Single(
                Directory.EnumerateFiles(
                    context.DestinationDirectory,
                    $"*{VaultBackupPackageFormat.PackageFileExtension}",
                    SearchOption.TopDirectoryOnly));

        Assert.Equal(
            existingPackagePath,
            onlyPublishedPackage);

        Assert.Equal(
            existingPackageBytes,
            await File.ReadAllBytesAsync(
                existingPackagePath,
                cancellationToken));

        await using VaultBackupPackageReadSession existingPackageSession =
            await VaultBackupPackageReader.OpenAsync(
                existingPackagePath,
                cancellationToken);

        Assert.Equal(
            backupSet.BackupId,
            existingPackageSession.BackupId);
    }

    /// <summary>
    /// Verifies a destination created at the publication boundary is not
    /// overwritten and the operation-owned temporary package is removed.
    /// </summary>
    [Fact]
    public async Task WriteAsync_WhenDestinationAppearsAtPublicationBoundary_PreservesCompetingFileAndCleansTemporaryPackage()
    {
        // Arrange
        using var context = new TestContext();

        VaultBackupSet backupSet =
            await context.CreateValidatedBackupSetAsync(
                Xunit.TestContext.Current.CancellationToken);

        string packagePath =
            Path.Combine(
                context.DestinationDirectory,
                $"publication-race{VaultBackupPackageFormat.PackageFileExtension}");

        byte[] competingFileContent =
        [
            0x43, 0x6F, 0x6D, 0x70, 0x65, 0x74, 0x69, 0x6E, 0x67
        ];

        // Act
        async Task Act()
        {
            _ = await VaultBackupPackageWriter.WriteAsync(
                backupSet,
                packagePath,
                publicationBoundaryStarting: () =>
                    File.WriteAllBytes(packagePath, competingFileContent),
                cancellationToken: Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<IOException>(Act);

        Assert.Equal(
            competingFileContent,
            await File.ReadAllBytesAsync(
                packagePath,
                Xunit.TestContext.Current.CancellationToken));

        Assert.Empty(
            Directory.EnumerateFiles(
                context.DestinationDirectory,
                "*.tmp"));
    }

    /// <summary>
    /// Reads the exact uncompressed contents of one ZIP entry for assertions.
    /// </summary>
    /// <param name="archive">The archive containing the entry.</param>
    /// <param name="entryName">The exact entry name to read.</param>
    /// <param name="cancellationToken">The token used to cancel the read.</param>
    /// <returns>The complete uncompressed entry bytes.</returns>
    private static async Task<byte[]> ReadEntryBytesAsync(
        ZipArchive archive,
        string entryName,
        CancellationToken cancellationToken)
    {
        ZipArchiveEntry entry =
            archive.GetEntry(entryName)
            ?? throw new InvalidDataException(
                "The expected package entry was not found.");

        await using Stream entryStream =
            entry.Open();

        using var contentStream =
            new MemoryStream();

        await entryStream.CopyToAsync(
            contentStream,
            cancellationToken).ConfigureAwait(false);

        return contentStream.ToArray();
    }

    /// <summary>
    /// Provides an isolated temporary directory tree containing a valid
    /// synthetic backup set and a package destination directory.
    /// </summary>
    private sealed class TestContext : IDisposable
    {
        /// <summary>
        /// Initializes the isolated directory tree used by a package-writer test.
        /// </summary>
        public TestContext()
        {
            RootDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    $"DeskVault-PackageWriter-{Guid.NewGuid():N}");

            StagingDirectory =
                Path.Combine(
                    RootDirectory,
                    "BackupSet");

            DestinationDirectory =
                Path.Combine(
                    RootDirectory,
                    "Destination");

            Directory.CreateDirectory(
                StagingDirectory);

            Directory.CreateDirectory(
                DestinationDirectory);
        }

        /// <summary>
        /// Gets the root directory owned by this test context.
        /// </summary>
        public string RootDirectory { get; }

        /// <summary>
        /// Gets the synthetic backup-set directory.
        /// </summary>
        public string StagingDirectory { get; }

        /// <summary>
        /// Gets the package destination directory.
        /// </summary>
        public string DestinationDirectory { get; }

        /// <summary>
        /// Gets the exact manifest bytes written into the synthetic backup set.
        /// </summary>
        public byte[] SerializedManifest { get; private set; } = [];

        /// <summary>
        /// Creates a complete synthetic directory backup, validates it through
        /// the production staged-set validator, and returns its typed backup-set view.
        /// </summary>
        /// <param name="cancellationToken">The token used during staged-set validation.</param>
        /// <returns>The validated synthetic backup set.</returns>
        public async Task<VaultBackupSet> CreateValidatedBackupSetAsync(
            CancellationToken cancellationToken)
        {
            string databaseDirectory =
                Path.Combine(
                    StagingDirectory,
                    "Database");

            string documentsDirectory =
                Path.Combine(
                    StagingDirectory,
                    "Documents");

            string securityDirectory =
                Path.Combine(
                    StagingDirectory,
                    "Security");

            Directory.CreateDirectory(databaseDirectory);
            Directory.CreateDirectory(documentsDirectory);
            Directory.CreateDirectory(securityDirectory);

            byte[] databaseBytes =
            [
                0x10, 0x21, 0x32, 0x43, 0x54, 0x65, 0x76, 0x87
            ];

            byte[] documentBytes =
            [
                0x11, 0x22, 0x33, 0x44, 0x55, 0x66
            ];

            byte[] documentKeyBytes =
            [
                0x71, 0x72, 0x73, 0x74
            ];

            byte[] databaseKeyBytes =
            [
                0x81, 0x82, 0x83, 0x84
            ];

            Guid documentKeyId =
                Guid.NewGuid();

            Guid databaseKeyId =
                Guid.NewGuid();

            Guid documentId =
                Guid.NewGuid();

            await File.WriteAllBytesAsync(
                Path.Combine(
                    databaseDirectory,
                    "DeskVault.db"),
                databaseBytes,
                cancellationToken);

            await File.WriteAllBytesAsync(
                Path.Combine(
                    documentsDirectory,
                    $"{documentId:N}.dvault"),
                documentBytes,
                cancellationToken);

            await File.WriteAllBytesAsync(
                Path.Combine(
                    securityDirectory,
                    "master.key"),
                documentKeyBytes,
                cancellationToken);

            await File.WriteAllBytesAsync(
                Path.Combine(
                    securityDirectory,
                    "database.key"),
                databaseKeyBytes,
                cancellationToken);

            VaultBackupManifest manifest =
                new()
                {
                    FormatVersion =
                        VaultBackupManifest.CurrentFormatVersion,

                    BackupId =
                        Guid.NewGuid(),

                    VaultIdentity =
                        VaultBackupIdentity.Create(
                            documentKeyId,
                            databaseKeyId),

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
                    [
                        CreateComponent(
                            VaultBackupComponentKind.DatabaseSnapshot,
                            VaultBackupComponentPaths.DatabaseSnapshot,
                            databaseBytes),

                        CreateComponent(
                            VaultBackupComponentKind.DocumentArtifact,
                            VaultBackupComponentPaths.GetDocumentArtifactPath(documentId),
                            documentBytes,
                            documentId: documentId),

                        CreateComponent(
                            VaultBackupComponentKind.DocumentEncryptionKeyRecovery,
                            VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,
                            documentKeyBytes,
                            keyId: documentKeyId,
                            keyVersion: 0),

                        CreateComponent(
                            VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,
                            VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery,
                            databaseKeyBytes,
                            keyId: databaseKeyId,
                            keyVersion: 1)
                    ]
                };

            VaultBackupManifestValidator.Validate(
                manifest);

            SerializedManifest =
                VaultBackupManifestSerializer.Serialize(
                    manifest);

            await File.WriteAllBytesAsync(
                Path.Combine(
                    StagingDirectory,
                    VaultBackupStagedSetValidator.ManifestFileName),
                SerializedManifest,
                cancellationToken);

            return await VaultBackupStagedSetValidator.ValidateSetAsync(
                StagingDirectory,
                SerializedManifest,
                cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Removes the isolated test directory and every file created beneath it.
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
        /// Creates component metadata from the exact synthetic bytes written to disk.
        /// </summary>
        /// <param name="kind">The logical component kind.</param>
        /// <param name="relativePath">The canonical manifest-relative component path.</param>
        /// <param name="content">The exact synthetic component bytes.</param>
        /// <param name="documentId">The document identity for document artifacts, when applicable.</param>
        /// <param name="keyId">The key-lineage identity for protected key artifacts, when applicable.</param>
        /// <param name="keyVersion">The key version for protected key artifacts, when applicable.</param>
        /// <returns>A component descriptor containing byte length and SHA-256 digest.</returns>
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
