using DeskVault.Infrastructure.Backup;
using System.Buffers.Binary;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies full-package validation, resource-bound enforcement and
/// manifest-controlled component access for versioned backup packages.
/// </summary>
/// <remarks>
/// Tests use real temporary encrypted package files because envelope
/// authentication, archive parsing, file sharing and component-integrity
/// verification are the boundaries under test. Valid packages are produced by
/// the production writer. Malformed archive tests rewrite entries through an
/// authenticated read stream and reseal the result without persisting plaintext
/// ZIP data. The reader has no injected collaborators, so mocking is not
/// applicable. Every test follows Arrange, Act and Assert.
/// </remarks>
public sealed class VaultBackupPackageReaderTests
{
    /// <summary>
    /// Verifies that a valid package is fully validated and exposes
    /// only the component content declared by its logical manifest.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenEncryptedPackageIsValid_ReturnsValidatedSessionAndComponentStreams()
    {
        // Arrange
        using var context = new TestContext();

        await context.CreatePackageAsync(
            Xunit.TestContext.Current.CancellationToken);

        // Act
        await using VaultBackupPackageReadSession session =
            await VaultBackupPackageReader.OpenAsync(
                context.PackagePath,
                Xunit.TestContext.Current.CancellationToken);

        byte[] actualDatabaseBytes;

        VaultBackupComponentDescriptor databaseComponent =
            session.Manifest.Components.Single(
                component =>
                    component.Kind ==
                    VaultBackupComponentKind.DatabaseSnapshot);

        await using (Stream databaseStream =
            session.OpenComponentStream(databaseComponent))
        {
            using var contentStream =
                new MemoryStream();

            await databaseStream.CopyToAsync(
                contentStream,
                Xunit.TestContext.Current.CancellationToken);

            actualDatabaseBytes =
                contentStream.ToArray();
        }

        // Assert
        Assert.Equal(
            context.Manifest.BackupId,
            session.BackupId);

        Assert.Equal(
            VaultBackupPackageFormat.FormatIdentifier,
            session.FormatDescriptor.FormatIdentifier);

        Assert.Equal(
            VaultBackupPackageFormat.CurrentFormatVersion,
            session.FormatDescriptor.FormatVersion);

        Assert.Equal(
            context.DatabaseBytes,
            actualDatabaseBytes);

        Assert.Equal(
            context.Manifest.Components,
            session.Manifest.Components);
    }

    /// <summary>
    /// Verifies that the production reader validates an encrypted package
    /// supplied as a seekable stream without requiring a filename extension.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenEncryptedPackageIsProvidedAsStream_ReturnsValidatedSession()
    {
        // Arrange
        using var context = new TestContext();

        CancellationToken cancellationToken =
            Xunit.TestContext.Current.CancellationToken;

        await context.CreatePackageAsync(
            cancellationToken);

        byte[] encryptedPackageBytes =
            await File.ReadAllBytesAsync(
                context.PackagePath,
                cancellationToken);

        var packageStream =
            new MemoryStream(
                encryptedPackageBytes,
                writable: false);

        // Act
        await using VaultBackupPackageReadSession session =
            await VaultBackupPackageReader.OpenAsync(
                packageStream,
                cancellationToken);

        // Assert
        Assert.Equal(
            context.Manifest.BackupId,
            session.BackupId);

        Assert.Equal(
            VaultBackupPackageFormat.FormatIdentifier,
            session.FormatDescriptor.FormatIdentifier);

        Assert.Equal(
            VaultBackupPackageFormat.CurrentFormatVersion,
            session.FormatDescriptor.FormatVersion);

        Assert.Equal(
            context.Manifest.Components,
            session.Manifest.Components);
    }
    /// <summary>
    /// Verifies that an authenticated encrypted package is fully validated,
    /// exposes its declared components and preserves manifest pre-validation.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenEncryptedEnvelopeIsValid_ReturnsValidatedSessionAndInvokesManifestPrevalidator()
    {
        // Arrange
        using var context = new TestContext();

        CancellationToken cancellationToken =
            Xunit.TestContext.Current.CancellationToken;

        await context.CreatePackageAsync(
            cancellationToken);



        byte[]? prevalidatedManifestBytes = null;
        int prevalidatorInvocationCount = 0;

        byte[] expectedManifestBytes =
            VaultBackupManifestSerializer.Serialize(
                context.Manifest);

        // Act
        await using VaultBackupPackageReadSession session =
            await VaultBackupPackageReader.OpenAsync(
                context.PackagePath,
                manifestBytes =>
                {
                    prevalidatorInvocationCount++;

                    prevalidatedManifestBytes =
                        manifestBytes.ToArray();
                },
                cancellationToken);

        VaultBackupComponentDescriptor databaseComponent =
            session.Manifest.Components.Single(
                component =>
                    component.Kind ==
                    VaultBackupComponentKind.DatabaseSnapshot);

        byte[] actualDatabaseBytes;

        await using (Stream databaseStream =
            session.OpenComponentStream(databaseComponent))
        {
            using var contentStream =
                new MemoryStream();

            await databaseStream.CopyToAsync(
                contentStream,
                cancellationToken);

            actualDatabaseBytes =
                contentStream.ToArray();
        }

        // Assert
        Assert.Equal(1, prevalidatorInvocationCount);

        Assert.NotNull(prevalidatedManifestBytes);

        Assert.Equal(
            expectedManifestBytes,
            prevalidatedManifestBytes);

        Assert.Equal(
            context.Manifest.BackupId,
            session.BackupId);

        Assert.Equal(
            context.DatabaseBytes,
            actualDatabaseBytes);
    }

    /// <summary>
    /// Verifies that the package reader rejects an encrypted envelope
    /// whose authenticated ciphertext has been modified.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenEncryptedEnvelopeIsTampered_ThrowsCryptographicException()
    {
        // Arrange
        using var context = new TestContext();

        CancellationToken cancellationToken =
            Xunit.TestContext.Current.CancellationToken;

        await context.CreatePackageAsync(
            cancellationToken);



        byte[] encryptedBytes =
            await File.ReadAllBytesAsync(
                context.PackagePath,
                cancellationToken);

        int protectedKeyLength =
            BinaryPrimitives.ReadInt32LittleEndian(
                encryptedBytes.AsSpan(16, sizeof(int)));

        int completeHeaderLength =
            checked(
                VaultBackupPackageEncryption.FixedHeaderLength +
                protectedKeyLength);

        int firstCiphertextOffset =
            checked(
                completeHeaderLength +
                sizeof(int) +
                VaultBackupPackageEncryption.NonceSizeBytes +
                VaultBackupPackageEncryption.TagSizeBytes);

        Assert.True(
            encryptedBytes.Length > firstCiphertextOffset);

        encryptedBytes[firstCiphertextOffset] ^= 0x40;

        await File.WriteAllBytesAsync(
            context.PackagePath,
            encryptedBytes,
            cancellationToken);

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    context.PackagePath,
                    cancellationToken);
        }

        // Assert
        await Assert.ThrowsAnyAsync<CryptographicException>(
            Act);
    }
    /// <summary>
    /// Verifies that a package descriptor with an unsupported version
    /// is rejected even when the archive extension is correct.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenFormatVersionIsUnsupported_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        await context.CreatePackageAsync(
            Xunit.TestContext.Current.CancellationToken);

        byte[] modifiedDescriptor =
            VaultBackupPackageFormatSerializer.Serialize(
                VaultBackupPackageFormat.CreateCurrentDescriptor() with
                {
                    FormatVersion =
                        VaultBackupPackageFormat.CurrentFormatVersion + 1
                });

        await ReplaceEntryAsync(
            context.PackagePath,
            VaultBackupPackageFormat.FormatDescriptorEntryName,
            modifiedDescriptor,
            Xunit.TestContext.Current.CancellationToken);

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    context.PackagePath,
                    Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            Act);
    }

    /// <summary>
    /// Verifies that a component whose content differs from its manifest
    /// SHA-256 digest is rejected before a read session is returned.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenComponentContentIsAltered_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        await context.CreatePackageAsync(
            Xunit.TestContext.Current.CancellationToken);

        VaultBackupComponentDescriptor component =
            context.Manifest.Components.Single(
                candidate =>
                    candidate.Kind ==
                    VaultBackupComponentKind.DatabaseSnapshot);

        byte[] alteredBytes =
        [
            .. context.DatabaseBytes
        ];

        alteredBytes[0] ^= 0xFF;

        await ReplaceEntryAsync(
            context.PackagePath,
            component.RelativePath,
            alteredBytes,
            Xunit.TestContext.Current.CancellationToken);

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    context.PackagePath,
                    Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            Act);
    }

    /// <summary>
    /// Verifies that a package missing a manifest-declared component
    /// is rejected before a read session is returned.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenManifestDeclaredComponentIsMissing_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        await context.CreatePackageAsync(
            Xunit.TestContext.Current.CancellationToken);

        VaultBackupComponentDescriptor component =
            context.Manifest.Components.Single(
                candidate =>
                    candidate.Kind ==
                    VaultBackupComponentKind.DatabaseSnapshot);

        await DeleteEntryAsync(
            context.PackagePath,
            component.RelativePath);

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    context.PackagePath,
                    Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            Act);
    }

    /// <summary>
    /// Verifies that case-insensitive duplicate entry names are rejected.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenEntryNamesCollideByCase_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        await context.CreatePackageAsync(
            Xunit.TestContext.Current.CancellationToken);

        VaultBackupComponentDescriptor component =
            context.Manifest.Components.Single(
                candidate =>
                    candidate.Kind ==
                    VaultBackupComponentKind.DatabaseSnapshot);

        await AddEntryAsync(
            context.PackagePath,
            component.RelativePath.ToUpperInvariant(),
            context.DatabaseBytes,
            Xunit.TestContext.Current.CancellationToken);

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    context.PackagePath,
                    Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            Act);
    }

    /// <summary>
    /// Verifies that archive entries not declared by the manifest are rejected.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenUnexpectedTraversalEntryExists_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        await context.CreatePackageAsync(
            Xunit.TestContext.Current.CancellationToken);

        await AddEntryAsync(
            context.PackagePath,
            "../outside.db",
            [0x01, 0x02, 0x03],
            Xunit.TestContext.Current.CancellationToken);

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    context.PackagePath,
                    Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            Act);
    }

    /// <summary>
    /// Verifies that an individual component exceeding the package reader's
    /// resource limit is rejected before its payload is consumed.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenComponentExceedsResourceLimit_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        await context.CreatePackageAsync(
            Xunit.TestContext.Current.CancellationToken);

        VaultBackupComponentDescriptor databaseComponent =
            context.Manifest.Components.Single(
                component =>
                    component.Kind ==
                    VaultBackupComponentKind.DatabaseSnapshot);

        VaultBackupComponentDescriptor oversizedComponent =
            databaseComponent with
            {
                SizeBytes =
                    VaultBackupPackageReader.MaximumComponentBytes + 1
            };

        VaultBackupComponentDescriptor[] components =
        [
            .. context.Manifest.Components
        ];

        int componentIndex =
            Array.IndexOf(
                components,
                databaseComponent);

        components[componentIndex] =
            oversizedComponent;

        VaultBackupManifest oversizedManifest =
            context.Manifest with
            {
                Components = components
            };

        VaultBackupManifestValidator.Validate(
            oversizedManifest);

        byte[] serializedOversizedManifest =
            VaultBackupManifestSerializer.Serialize(
                oversizedManifest);

        await ReplaceEntryAsync(
            context.PackagePath,
            VaultBackupPackageFormat.ManifestEntryName,
            serializedOversizedManifest,
            Xunit.TestContext.Current.CancellationToken);

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    context.PackagePath,
                    Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            Act);
    }

    /// <summary>
    /// Verifies that a truncated ZIP archive is rejected rather than
    /// returning a partially validated read session.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenArchiveIsTruncated_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        await context.CreatePackageAsync(
            Xunit.TestContext.Current.CancellationToken);

        await using (var packageStream =
            new FileStream(
                context.PackagePath,
                FileMode.Open,
                FileAccess.Write,
                FileShare.None))
        {
            packageStream.SetLength(
                packageStream.Length - 12);
        }

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    context.PackagePath,
                    Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAnyAsync<InvalidDataException>(
            Act);
    }

    /// <summary>
    /// Verifies that the package reader rejects a file whose extension
    /// does not identify the supported user-facing package representation.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenFileExtensionIsUnsupported_ThrowsArgumentException()
    {
        // Arrange
        using var context = new TestContext();

        await context.CreatePackageAsync(
            Xunit.TestContext.Current.CancellationToken);

        string unsupportedPath =
            Path.Combine(
                context.RootDirectory,
                "backup.zip");

        File.Copy(
            context.PackagePath,
            unsupportedPath);

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    unsupportedPath,
                    Xunit.TestContext.Current.CancellationToken);
        }

        // Assert
        await Assert.ThrowsAsync<ArgumentException>(
            Act);
    }

    /// <summary>
    /// Verifies that callers cannot open a component stream for a descriptor
    /// that is absent from the validated manifest inventory.
    /// </summary>
    [Fact]
    public async Task OpenComponentStream_WhenComponentIsNotDeclared_ThrowsArgumentException()
    {
        // Arrange
        using var context = new TestContext();

        await context.CreatePackageAsync(
            Xunit.TestContext.Current.CancellationToken);

        await using VaultBackupPackageReadSession session =
            await VaultBackupPackageReader.OpenAsync(
                context.PackagePath,
                Xunit.TestContext.Current.CancellationToken);

        VaultBackupComponentDescriptor declaredComponent =
            session.Manifest.Components[0];

        VaultBackupComponentDescriptor undeclaredComponent =
            declaredComponent with
            {
                RelativePath = "Database/undeclared.db"
            };

        // Act
        void Act()
        {
            _ = session.OpenComponentStream(
                undeclaredComponent);
        }

        // Assert
        Assert.Throws<ArgumentException>(
            Act);
    }

    /// <summary>
    /// Replaces one entry inside the authenticated archive and reseals the package envelope.
    /// </summary>
    /// <param name="packagePath">The package to update.</param>
    /// <param name="entryName">The exact existing entry name.</param>
    /// <param name="replacementBytes">The replacement uncompressed bytes.</param>
    /// <param name="cancellationToken">The token used to cancel the write.</param>
    /// <summary>
    /// Verifies that input without an encrypted package envelope is rejected
    /// before archive parsing.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenEncryptedEnvelopeMagicIsMissing_ThrowsInvalidDataException()
    {
        // Arrange
        CancellationToken cancellationToken =
            Xunit.TestContext.Current.CancellationToken;

        string temporaryRoot =
            Path.Combine(
                Path.GetTempPath(),
                $"{nameof(VaultBackupPackageReaderTests)}-{Guid.NewGuid():N}");

        Directory.CreateDirectory(
            temporaryRoot);

        string packagePath =
            Path.Combine(
                temporaryRoot,
                $"non-envelope{VaultBackupPackageFormat.PackageFileExtension}");

        try
        {
            // A raw ZIP-signature prefix must not be interpreted as a
            // supported DeskVault package.
            await File.WriteAllBytesAsync(
                packagePath,
                [0x50, 0x4B, 0x03, 0x04],
                cancellationToken);

            // Act
            InvalidDataException exception =
                await Assert.ThrowsAsync<InvalidDataException>(
                    () => VaultBackupPackageReader.OpenAsync(
                        packagePath,
                        cancellationToken));

            // Assert
            Assert.Contains(
                "encrypted DeskVault backup package",
                exception.Message,
                StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            if (Directory.Exists(temporaryRoot))
            {
                Directory.Delete(
                    temporaryRoot,
                    recursive: true);
            }
        }
    }
    /// <summary>
    /// Verifies that duplicate exact archive names are rejected before a read session is returned.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenExactDuplicateEntryNameExists_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();
        CancellationToken cancellationToken =
            Xunit.TestContext.Current.CancellationToken;

        await context.CreatePackageAsync(
            cancellationToken);

        VaultBackupComponentDescriptor component =
            context.Manifest.Components.Single(
                candidate =>
                    candidate.Kind == VaultBackupComponentKind.DatabaseSnapshot);

        await VaultBackupPackageTestMutator.AddDuplicateEntryAsync(
            context.PackagePath,
            component.RelativePath,
            context.DatabaseBytes,
            cancellationToken);

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    context.PackagePath,
                    cancellationToken);
        }

        // Assert
        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(Act);

        Assert.Contains(
            "duplicate",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that Windows and Unix non-regular ZIP filesystem metadata is rejected.
    /// </summary>
    [Theory]
    [InlineData((int)FileAttributes.Directory)]
    [InlineData((int)FileAttributes.ReparsePoint)]
    [InlineData((int)FileAttributes.Device)]
    [InlineData(unchecked((int)0xA0000000u))]
    public async Task OpenAsync_WhenUnsupportedFilesystemMetadataIsPresent_ThrowsInvalidDataException(
        int externalAttributes)
    {
        // Arrange
        using var context = new TestContext();
        CancellationToken cancellationToken =
            Xunit.TestContext.Current.CancellationToken;

        await context.CreatePackageAsync(
            cancellationToken);

        VaultBackupComponentDescriptor component =
            context.Manifest.Components.Single(
                candidate =>
                    candidate.Kind == VaultBackupComponentKind.DatabaseSnapshot);

        await VaultBackupPackageTestMutator.SetEntryExternalAttributesAsync(
            context.PackagePath,
            component.RelativePath,
            externalAttributes,
            cancellationToken);

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    context.PackagePath,
                    cancellationToken);
        }

        // Assert
        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(Act);

        Assert.Contains(
            "filesystem entry type",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that an archive exceeding the configured ZIP entry count is rejected.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenEntryCountExceedsMaximum_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();
        CancellationToken cancellationToken =
            Xunit.TestContext.Current.CancellationToken;

        await context.CreatePackageAsync(
            cancellationToken);

        int existingEntryCount =
            context.Manifest.Components.Count + 2;

        int additionalEntryCount =
            VaultBackupPackageReader.MaximumEntryCount -
            existingEntryCount + 1;

        await VaultBackupPackageTestMutator.AddEntriesAsync(
            context.PackagePath,
            "Overflow/entry-",
            additionalEntryCount,
            cancellationToken);

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    context.PackagePath,
                    cancellationToken);
        }

        // Assert
        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(Act);

        Assert.Contains(
            "number of entries",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that aggregate uncompressed-size arithmetic accepts the exact
    /// configured boundary but rejects an additional byte.
    /// </summary>
    [Fact]
    public void AddToUncompressedTotal_WhenAggregateExceedsMaximum_RejectsOnlyTheExcess()
    {
        // Arrange
        long maximum =
            VaultBackupPackageReader.MaximumTotalUncompressedBytes;

        // Act
        long atBoundary =
            VaultBackupPackageReader.AddToUncompressedTotal(
                maximum - 1,
                1);

        // Assert
        Assert.Equal(maximum, atBoundary);

        Assert.Throws<InvalidDataException>(
            () => VaultBackupPackageReader.AddToUncompressedTotal(
                atBoundary,
                1));
    }

    /// <summary>
    /// Verifies that a highly compressible manifest is rejected when its
    /// uncompressed-to-compressed ratio exceeds reader policy.
    /// </summary>
    [Fact]
    public async Task OpenAsync_WhenManifestCompressionRatioExceedsMaximum_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();
        CancellationToken cancellationToken =
            Xunit.TestContext.Current.CancellationToken;

        await context.CreatePackageAsync(
            cancellationToken);

        byte[] serializedManifest =
            VaultBackupManifestSerializer.Serialize(
                context.Manifest);

        const int paddingLength = 256 * 1024;

        byte[] paddedManifest =
            new byte[checked(serializedManifest.Length + paddingLength)];

        serializedManifest.CopyTo(
            paddedManifest,
            0);

        paddedManifest.AsSpan(serializedManifest.Length).Fill(0x20);

        await VaultBackupPackageTestMutator.ReplaceEntryWithCompressionAsync(
            context.PackagePath,
            VaultBackupPackageFormat.ManifestEntryName,
            paddedManifest,
            cancellationToken);

        // Act
        async Task Act()
        {
            await using VaultBackupPackageReadSession session =
                await VaultBackupPackageReader.OpenAsync(
                    context.PackagePath,
                    cancellationToken);
        }

        // Assert
        InvalidDataException exception =
            await Assert.ThrowsAsync<InvalidDataException>(Act);

        Assert.Contains(
            "decompression ratio",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    private static async Task ReplaceEntryAsync(
        string packagePath,
        string entryName,
        byte[] replacementBytes,
        CancellationToken cancellationToken)
    {
        await VaultBackupPackageTestMutator.ReplaceEntryAsync(
            packagePath,
            entryName,
            replacementBytes,
            cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Deletes one authenticated archive entry and reseals the package envelope.
    /// </summary>
    /// <param name="packagePath">The package to update.</param>
    /// <param name="entryName">The exact entry name to delete.</param>
    private static async Task DeleteEntryAsync(
        string packagePath,
        string entryName)
    {
        await VaultBackupPackageTestMutator.DeleteEntryAsync(
            packagePath,
            entryName,
            Xunit.TestContext.Current.CancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Adds an archive entry without updating its manifest, then reseals the package envelope.
    /// </summary>
    /// <param name="packagePath">The package to update.</param>
    /// <param name="entryName">The additional archive entry name.</param>
    /// <param name="content">The uncompressed bytes to add.</param>
    /// <param name="cancellationToken">The token used to cancel the write.</param>
    private static async Task AddEntryAsync(
        string packagePath,
        string entryName,
        byte[] content,
        CancellationToken cancellationToken)
    {
        await VaultBackupPackageTestMutator.AddEntryAsync(
            packagePath,
            entryName,
            content,
            cancellationToken).ConfigureAwait(false);
    }

    private sealed class TestContext : IDisposable
    {
        /// <summary>
        /// Initializes the temporary source and destination directory tree.
        /// </summary>
        public TestContext()
        {
            RootDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    $"DeskVault-PackageReader-{Guid.NewGuid():N}");

            StagingDirectory =
                Path.Combine(
                    RootDirectory,
                    "BackupSet");

            DestinationDirectory =
                Path.Combine(
                    RootDirectory,
                    "Destination");

            PackagePath =
                Path.Combine(
                    DestinationDirectory,
                    $"test{VaultBackupPackageFormat.PackageFileExtension}");

            Directory.CreateDirectory(StagingDirectory);
            Directory.CreateDirectory(DestinationDirectory);

            DatabaseBytes =
            [
                0x10, 0x21, 0x32, 0x43, 0x54, 0x65, 0x76, 0x87
            ];
        }

        /// <summary>
        /// Gets the isolated root directory owned by the test context.
        /// </summary>
        public string RootDirectory { get; }

        /// <summary>
        /// Gets the synthetic directory-backed logical backup set.
        /// </summary>
        public string StagingDirectory { get; }

        /// <summary>
        /// Gets the package destination directory.
        /// </summary>
        public string DestinationDirectory { get; }

        /// <summary>
        /// Gets the generated package path.
        /// </summary>
        public string PackagePath { get; }

        /// <summary>
        /// Gets the exact synthetic database component bytes.
        /// </summary>
        public byte[] DatabaseBytes { get; }

        /// <summary>
        /// Gets the logical manifest used to create the package.
        /// </summary>
        public VaultBackupManifest Manifest { get; private set; } = null!;

        /// <summary>
        /// Creates a valid synthetic backup directory, validates its backup set
        /// and publishes an encrypted package through the production writer.
        /// </summary>
        /// <param name="cancellationToken">The token used during file creation and validation.</param>
        public async Task CreatePackageAsync(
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
                DatabaseBytes,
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

            Manifest =
                new VaultBackupManifest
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
                            DatabaseBytes),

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
                Manifest);

            byte[] serializedManifest =
                VaultBackupManifestSerializer.Serialize(
                    Manifest);

            await File.WriteAllBytesAsync(
                Path.Combine(
                    StagingDirectory,
                    VaultBackupStagedSetValidator.ManifestFileName),
                serializedManifest,
                cancellationToken);

            VaultBackupSet backupSet =
                await VaultBackupStagedSetValidator.ValidateSetAsync(
                    StagingDirectory,
                    serializedManifest,
                    cancellationToken).ConfigureAwait(false);

            _ = await VaultBackupPackageWriter.WriteAsync(
                backupSet,
                PackagePath,
                cancellationToken: cancellationToken).ConfigureAwait(false);
        }

        /// <summary>
        /// Removes the isolated test directory and all package and source files it contains.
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
        /// Creates manifest component metadata from the exact synthetic bytes.
        /// </summary>
        /// <param name="kind">The logical component kind.</param>
        /// <param name="relativePath">The canonical manifest-relative component path.</param>
        /// <param name="content">The exact synthetic component bytes.</param>
        /// <param name="documentId">The document identity when creating a document artifact.</param>
        /// <param name="keyId">The key identity when creating a protected key artifact.</param>
        /// <param name="keyVersion">The key version when creating a protected key artifact.</param>
        /// <returns>A component descriptor containing exact byte length and SHA-256 digest.</returns>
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
