using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies capture of canonical encrypted document artifacts using
/// the production document-artifact coordination implementation.
/// </summary>
public sealed class EncryptedDocumentArtifactSnapshotServiceTests
{
    private const int DocumentHeaderSize = sizeof(uint) * 2;

    /// <summary>
    /// Verifies that only the requested canonical document artifacts
    /// are captured in deterministic order with correct integrity metadata.
    /// </summary>
    [Fact]
    public async Task CaptureAsync_WhenRequiredArtifactsExist_CopiesOnlySnapshotDocumentsInDeterministicOrder()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        Guid firstDocumentId =
            Guid.Parse("00000000-0000-0000-0000-000000000001");

        Guid secondDocumentId =
            Guid.Parse("00000000-0000-0000-0000-000000000002");

        Guid unrelatedDocumentId =
            Guid.Parse("00000000-0000-0000-0000-000000000003");

        byte[] firstSourceBytes =
            await fixture.CreateEncryptedArtifactAsync(
                firstDocumentId);

        byte[] secondSourceBytes =
            await fixture.CreateEncryptedArtifactAsync(
                secondDocumentId);

        byte[] unrelatedSourceBytes =
            await fixture.CreateEncryptedArtifactAsync(
                unrelatedDocumentId);

        var service =
            fixture.CreateService();

        EncryptedSqliteDocumentSnapshot[] requestedDocumentSnapshots =
        [
            fixture.GetSnapshotDocument(secondDocumentId),
            fixture.GetSnapshotDocument(firstDocumentId)
        ];

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        // Act
        IReadOnlyList<EncryptedDocumentArtifactSnapshot> snapshots =
            await service.CaptureAsync(
                requestedDocumentSnapshots,
                fixture.DestinationDirectory,
                progress: null,
                cancellationToken: cancellationToken);

        // Assert
        Assert.Equal(
            2,
            snapshots.Count);

        Assert.Collection(
            snapshots,
            first =>
            {
                Assert.Equal(
                    firstDocumentId,
                    first.DocumentId);

                Assert.Equal(
                    $"Documents/{firstDocumentId:N}.dvault",
                    first.RelativePath);

                Assert.Equal(
                    firstSourceBytes.LongLength,
                    first.Length);

                Assert.Equal(
                    Convert.ToHexString(
                        SHA256.HashData(firstSourceBytes)),
                    first.Sha256Hash);
            },
            second =>
            {
                Assert.Equal(
                    secondDocumentId,
                    second.DocumentId);

                Assert.Equal(
                    $"Documents/{secondDocumentId:N}.dvault",
                    second.RelativePath);

                Assert.Equal(
                    secondSourceBytes.LongLength,
                    second.Length);

                Assert.Equal(
                    Convert.ToHexString(
                        SHA256.HashData(secondSourceBytes)),
                    second.Sha256Hash);
            });

        string firstDestinationPath =
            Path.Combine(
                fixture.DestinationDirectory,
                $"{firstDocumentId:N}.dvault");

        string secondDestinationPath =
            Path.Combine(
                fixture.DestinationDirectory,
                $"{secondDocumentId:N}.dvault");

        Assert.Equal(
            firstSourceBytes,
            await File.ReadAllBytesAsync(
                firstDestinationPath,
                cancellationToken));

        Assert.Equal(
            secondSourceBytes,
            await File.ReadAllBytesAsync(
                secondDestinationPath,
                cancellationToken));

        Assert.False(
            File.Exists(
                Path.Combine(
                    fixture.DestinationDirectory,
                    $"{unrelatedDocumentId:N}.dvault")));

        Assert.Equal(
            2,
            Directory.GetFiles(
                fixture.DestinationDirectory).Length);

        Assert.NotEmpty(unrelatedSourceBytes);
    }

    /// <summary>
    /// Verifies that a missing required artifact fails capture and
    /// removes earlier destination files created by the same operation.
    /// </summary>
    [Fact]
    public async Task CaptureAsync_WhenRequiredArtifactIsMissing_RemovesPreviouslyCapturedArtifacts()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        Guid availableDocumentId =
            Guid.Parse("00000000-0000-0000-0000-000000000001");

        Guid missingDocumentId =
            Guid.Parse("00000000-0000-0000-0000-000000000002");

        await fixture.CreateEncryptedArtifactAsync(
            availableDocumentId);

        var service =
            fixture.CreateService();

        // The available identity sorts before the missing identity.
        EncryptedSqliteDocumentSnapshot[] requestedDocumentSnapshots =
        [
            fixture.GetSnapshotDocument(missingDocumentId),
            fixture.GetSnapshotDocument(availableDocumentId)
        ];

        // Act
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => service.CaptureAsync(
                requestedDocumentSnapshots,
                fixture.DestinationDirectory,
                progress: null,
                cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        Assert.Empty(
            Directory.GetFiles(
                fixture.DestinationDirectory));
    }

    /// <summary>
    /// Verifies that duplicate document identities are rejected before
    /// any artifact is captured.
    /// </summary>
    [Fact]
    public async Task CaptureAsync_WhenInventoryContainsDuplicateIds_RejectsInventory()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        Guid documentId =
            Guid.NewGuid();

        await fixture.CreateEncryptedArtifactAsync(
            documentId);

        var service =
            fixture.CreateService();

        // Act
        await Assert.ThrowsAsync<ArgumentException>(
            () => service.CaptureAsync(
                [
                    fixture.GetSnapshotDocument(documentId),
                    fixture.GetSnapshotDocument(documentId)
                ],
                fixture.DestinationDirectory,
                progress: null,
                cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        Assert.Empty(
            Directory.GetFiles(
                fixture.DestinationDirectory));
    }

    /// <summary>
    /// Verifies that an empty document identity is rejected before
    /// any artifact is captured.
    /// </summary>
    [Fact]
    public async Task CaptureAsync_WhenInventoryContainsEmptyId_RejectsInventory()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        var service =
            fixture.CreateService();

        // Act
        await Assert.ThrowsAsync<ArgumentException>(
            () => service.CaptureAsync(
                [
                    new EncryptedSqliteDocumentSnapshot(
                        Guid.Empty,
                        new string('A', 64))
                ],
                fixture.DestinationDirectory,
                progress: null,
                cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        Assert.Empty(
            Directory.GetFiles(
                fixture.DestinationDirectory));
    }

    /// <summary>
    /// Verifies that a pre-existing destination component is preserved
    /// and is not removed by failed capture cleanup.
    /// </summary>
    [Fact]
    public async Task CaptureAsync_WhenDestinationComponentAlreadyExists_PreservesExistingFile()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        Guid documentId =
            Guid.NewGuid();

        await fixture.CreateEncryptedArtifactAsync(
            documentId);

        string destinationPath =
            Path.Combine(
                fixture.DestinationDirectory,
                $"{documentId:N}.dvault");

        byte[] existingContents =
        [
            0x44,
            0x65,
            0x73,
            0x6B,
            0x56,
            0x61,
            0x75,
            0x6C,
            0x74
        ];

        await File.WriteAllBytesAsync(
            destinationPath,
            existingContents,
            TestContext.Current.CancellationToken);

        var service =
            fixture.CreateService();

        // Act
        await Assert.ThrowsAsync<IOException>(
            () => service.CaptureAsync(
                [fixture.GetSnapshotDocument(documentId)],
                fixture.DestinationDirectory,
                progress: null,
                cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            existingContents,
            await File.ReadAllBytesAsync(
                destinationPath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that cancellation before capture prevents artifact
    /// copying and coordination acquisition.
    /// </summary>
    [Fact]
    public async Task CaptureAsync_WhenAlreadyCancelled_DoesNotCaptureArtifacts()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        Guid documentId =
            Guid.NewGuid();

        await fixture.CreateEncryptedArtifactAsync(
            documentId);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        var service =
            fixture.CreateService();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => service.CaptureAsync(
                [fixture.GetSnapshotDocument(documentId)],
                fixture.DestinationDirectory,
                progress: null,
                cancellationToken: cancellationTokenSource.Token));

        // Assert
        Assert.Empty(
            Directory.GetFiles(
                fixture.DestinationDirectory));
    }

    /// <summary>
    /// Verifies that an artifact with an unsupported encrypted-document
    /// header is rejected and its partial destination is removed.
    /// </summary>
    [Fact]
    public async Task CaptureAsync_WhenArtifactHeaderIsInvalid_RejectsArtifactAndCleansDestination()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        Guid documentId =
            Guid.NewGuid();

        string sourcePath =
            fixture.ArtifactPathResolver.GetPath(
                documentId);

        await File.WriteAllBytesAsync(
            sourcePath,
            Encoding.UTF8.GetBytes(
                "NotAValidEncryptedDocument"),
            TestContext.Current.CancellationToken);

        var service =
            fixture.CreateService();

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.CaptureAsync(
                [fixture.GetSnapshotDocument(documentId)],
                fixture.DestinationDirectory,
                progress: null,
                cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        Assert.Empty(
            Directory.GetFiles(
                fixture.DestinationDirectory));
    }

    /// <summary>
    /// Verifies that a valid encrypted document is rejected when its
    /// decrypted content does not match the hash from the database snapshot.
    /// </summary>
    [Fact]
    public async Task CaptureAsync_WhenPlaintextDoesNotMatchSnapshotHash_RejectsArtifactAndCleansDestination()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        Guid documentId =
            Guid.NewGuid();

        await fixture.CreateEncryptedArtifactAsync(
            documentId);

        EncryptedSqliteDocumentSnapshot validSnapshot =
            fixture.GetSnapshotDocument(documentId);

        char replacementFirstCharacter =
            validSnapshot.Sha256Hash[0] == '0'
                ? '1'
                : '0';

        string incorrectHash =
            replacementFirstCharacter +
            validSnapshot.Sha256Hash[1..];

        EncryptedSqliteDocumentSnapshot incorrectSnapshot =
            validSnapshot with
            {
                Sha256Hash = incorrectHash
            };

        var service =
            fixture.CreateService();

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.CaptureAsync(
                [incorrectSnapshot],
                fixture.DestinationDirectory,
                progress: null,
                cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        Assert.Empty(
            Directory.GetFiles(
                fixture.DestinationDirectory));
    }

    /// <summary>
    /// Verifies that ciphertext modified after encryption is rejected
    /// even when the encrypted-document header remains valid.
    /// </summary>
    [Fact]
    public async Task CaptureAsync_WhenCiphertextAuthenticationFails_RejectsArtifactAndCleansDestination()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        Guid documentId =
            Guid.NewGuid();

        await fixture.CreateEncryptedArtifactAsync(
            documentId);

        string sourcePath =
            fixture.ArtifactPathResolver.GetPath(
                documentId);

        byte[] corruptedArtifact =
            await File.ReadAllBytesAsync(
                sourcePath,
                TestContext.Current.CancellationToken);

        try
        {
            // Change the final byte of the version-three authenticated
            // completion record while preserving the format header.
            corruptedArtifact[^1] ^= 0x01;

            await File.WriteAllBytesAsync(
                sourcePath,
                corruptedArtifact,
                TestContext.Current.CancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                corruptedArtifact);
        }

        var service =
            fixture.CreateService();

        // Act
        await Assert.ThrowsAnyAsync<CryptographicException>(
            () => service.CaptureAsync(
                [fixture.GetSnapshotDocument(documentId)],
                fixture.DestinationDirectory,
                progress: null,
                cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        Assert.Empty(
            Directory.GetFiles(
                fixture.DestinationDirectory));
    }

    /// <summary>
    /// Verifies that a maliciously oversized record length is rejected
    /// by the finite source-derived plaintext limit.
    /// </summary>
    [Fact]
    public async Task CaptureAsync_WhenDeclaredPlaintextExceedsEncryptedArtifactLength_RejectsArtifactAndCleansDestination()
    {
        // Arrange
        using var fixture =
            new SnapshotTestFixture();

        Guid documentId =
            Guid.NewGuid();

        await fixture.CreateEncryptedArtifactAsync(
            documentId);

        string sourcePath =
            fixture.ArtifactPathResolver.GetPath(
                documentId);

        byte[] malformedArtifact =
            await File.ReadAllBytesAsync(
                sourcePath,
                TestContext.Current.CancellationToken);

        try
        {
            int oversizedDeclaredLength =
                checked(malformedArtifact.Length + 1);

            // The first record length follows the fixed 8-byte
            // encrypted-document header.
            BinaryPrimitives.WriteInt32LittleEndian(
                malformedArtifact.AsSpan(
                    DocumentHeaderSize,
                    sizeof(int)),
                oversizedDeclaredLength);

            await File.WriteAllBytesAsync(
                sourcePath,
                malformedArtifact,
                TestContext.Current.CancellationToken);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                malformedArtifact);
        }

        var service =
            fixture.CreateService();

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => service.CaptureAsync(
                [fixture.GetSnapshotDocument(documentId)],
                fixture.DestinationDirectory,
                progress: null,
                cancellationToken: TestContext.Current.CancellationToken));

        // Assert
        Assert.Empty(
            Directory.GetFiles(
                fixture.DestinationDirectory));
    }

    /// <summary>
    /// Provides an isolated vault, destination directory, encrypted
    /// artifact writer and production coordination implementation.
    /// </summary>
    private sealed class SnapshotTestFixture : IDisposable
    {
        private readonly string _temporaryDirectory;

        private readonly byte[] _documentEncryptionKey;

        private readonly Guid _documentEncryptionKeyId;

        private readonly Dictionary<Guid, string> _documentContentHashes = [];

        private readonly CanonicalVaultDirectoryResolver
            _vaultDirectoryResolver;

        private readonly DocumentArtifactCoordinator
            _artifactCoordinator;

        private readonly DocumentEncryptionService
            _documentEncryptionService;

        /// <summary>
        /// Gets the configured test-vault paths.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the canonical document artifact path resolver.
        /// </summary>
        public DocumentArtifactPathResolver ArtifactPathResolver { get; }

        /// <summary>
        /// Gets the existing destination directory used by capture tests.
        /// </summary>
        public string DestinationDirectory { get; }

        /// <summary>
    /// Initializes an isolated vault, document-artifact directory, and production snapshot-service
    /// dependencies for one test.
    /// </summary>
    public SnapshotTestFixture()
        {
            _temporaryDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    "DeskVaultTests",
                    Guid.NewGuid().ToString("N"));

            string vaultDirectory =
                Path.Combine(
                    _temporaryDirectory,
                    "Vault");

            DestinationDirectory =
                Path.Combine(
                    _temporaryDirectory,
                    "BackupDocuments");

            Directory.CreateDirectory(
                vaultDirectory);

            Directory.CreateDirectory(
                Path.Combine(
                    vaultDirectory,
                    "Documents"));

            Directory.CreateDirectory(
                DestinationDirectory);

            DataPaths =
                new DeskVaultDataPaths(
                    vaultDirectory);

            ArtifactPathResolver =
                new DocumentArtifactPathResolver(
                    DataPaths);

            _vaultDirectoryResolver =
                new CanonicalVaultDirectoryResolver(
                    DataPaths);

            var leasePathResolver =
                new DocumentArtifactLeasePathResolver(
                    _vaultDirectoryResolver);

            _artifactCoordinator =
                new DocumentArtifactCoordinator(
                    leasePathResolver);

            _documentEncryptionKey =
                RandomNumberGenerator.GetBytes(
                    EncryptionKeyMaterial.KeySizeBytes);

            _documentEncryptionKeyId =
                Guid.NewGuid();

            var keyServiceMock =
                new Mock<IEncryptionKeyService>(
                    MockBehavior.Strict);

            keyServiceMock
                .Setup(service => service.GetKeyAsync(
                    It.IsAny<CancellationToken>()))
                .Returns(() =>
                    Task.FromResult(
                        new EncryptionKeyMaterial(
                            [.. _documentEncryptionKey],
                            _documentEncryptionKeyId,
                            keyVersion: 1)));

            _documentEncryptionService =
                new DocumentEncryptionService(
                    keyServiceMock.Object,
                    NullLogger<DocumentEncryptionService>.Instance);
        }

        /// <summary>
        /// Creates the snapshot service with the production path
        /// resolution and document-artifact coordinator implementations.
        /// </summary>
        public EncryptedDocumentArtifactSnapshotService CreateService()
        {
            return new EncryptedDocumentArtifactSnapshotService(
                ArtifactPathResolver,
                _vaultDirectoryResolver,
                _artifactCoordinator,
                _documentEncryptionService,
                NullLogger<EncryptedDocumentArtifactSnapshotService>.Instance);
        }

        /// <summary>
        /// Gets the document snapshot descriptor corresponding to the
        /// canonical plaintext bytes used to create the encrypted artifact.
        /// </summary>
        public EncryptedSqliteDocumentSnapshot GetSnapshotDocument(
            Guid documentId)
        {
            string sha256Hash =
                _documentContentHashes.TryGetValue(
                    documentId,
                    out string? storedHash)
                    ? storedHash
                    : new string('A', 64);

            return new EncryptedSqliteDocumentSnapshot(
                documentId,
                sha256Hash);
        }

        /// <summary>
        /// Writes a genuine version-three encrypted document artifact
        /// and returns the encrypted bytes for copy verification.
        /// </summary>
        public async Task<byte[]> CreateEncryptedArtifactAsync(
            Guid documentId)
        {
            string artifactPath =
                ArtifactPathResolver.GetPath(
                    documentId);

            byte[] plaintext =
                Encoding.UTF8.GetBytes(
                    $"DeskVault encrypted artifact test content for {documentId:D}.");

            _documentContentHashes[documentId] =
                Convert.ToHexString(
                    SHA256.HashData(plaintext));

            try
            {
                await using var sourceStream =
                    new MemoryStream(
                        plaintext,
                        writable: false);

                await using (var destinationStream =
                             new FileStream(
                                 artifactPath,
                                 FileMode.CreateNew,
                                 FileAccess.Write,
                                 FileShare.None,
                                 bufferSize: 81920,
                                 useAsync: true))
                {
                    await _documentEncryptionService.EncryptAsync(
                        sourceStream,
                        destinationStream,
                        documentId,
                        TestContext.Current.CancellationToken);

                    await destinationStream.FlushAsync(
                        TestContext.Current.CancellationToken);

                    destinationStream.Flush(
                        flushToDisk: true);
                }

                return await File.ReadAllBytesAsync(
                    artifactPath,
                    TestContext.Current.CancellationToken);
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    plaintext);
            }
        }

        /// <summary>
        /// Clears fixture-owned key material and removes the isolated
        /// vault and destination directory.
        /// </summary>
        public void Dispose()
        {
            CryptographicOperations.ZeroMemory(
                _documentEncryptionKey);

            if (Directory.Exists(_temporaryDirectory))
            {
                Directory.Delete(
                    _temporaryDirectory,
                    recursive: true);
            }
        }
    }
}
