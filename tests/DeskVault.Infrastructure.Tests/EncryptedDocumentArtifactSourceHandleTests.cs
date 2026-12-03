using DeskVault.Infrastructure.Backup;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the Windows sharing contract enforced by the production
/// canonical encrypted-document source handle.
/// </summary>
public sealed class EncryptedDocumentArtifactSourceHandleTests
{
    /// <summary>
    /// Proves that the production source handle prevents other handles
    /// from writing to or deleting the source file until it is disposed.
    /// </summary>
    [Fact]
    public void OpenCanonicalSourceArtifact_WhenHandleIsHeld_PreventsWriteAndDeleteUntilDisposed()
    {
        // Arrange
        string temporaryDirectory =
            CreateTemporaryDirectory();

        string sourceFilePath =
            Path.Combine(
                temporaryDirectory,
                "canonical-source.dvault");

        byte[] originalContent =
        [
            0x44,
            0x56,
            0x4C,
            0x54,
            0x03,
            0x00,
            0x00,
            0x00,
            0x10,
            0x20,
            0x30,
            0x40
        ];

        byte[] replacementContent =
        [
            0x50,
            0x60,
            0x70,
            0x80
        ];

        try
        {
            File.WriteAllBytes(
                sourceFilePath,
                originalContent);

            string movedFilePath =
                Path.Combine(
                    temporaryDirectory,
                    "moved-source.dvault");

            // Act and Assert 1:
            // Open the file using the actual production CreateFileW
            // implementation and keep that handle alive.
            using (FileStream sourceHandle =
                   EncryptedDocumentArtifactSnapshotService
                       .OpenCanonicalSourceArtifact(
                           sourceFilePath))
            {
                Assert.True(sourceHandle.CanRead);

                // A competing write handle must be rejected because
                // the production handle does not grant FILE_SHARE_WRITE.
                Assert.Throws<IOException>(
                    () =>
                    {
                        using var competingWriter =
                            new FileStream(
                                sourceFilePath,
                                FileMode.Open,
                                FileAccess.Write,
                                FileShare.ReadWrite |
                                FileShare.Delete);

                        competingWriter.WriteByte(
                            0xFF);
                    });

                // Deletion must also be rejected because the production
                // handle does not grant FILE_SHARE_DELETE.
                Assert.Throws<IOException>(
                    () => File.Delete(sourceFilePath));

                Assert.True(
                    File.Exists(sourceFilePath));

                Assert.False(
                    File.Exists(movedFilePath));

                Assert.Equal(
                    originalContent,
                    File.ReadAllBytes(sourceFilePath));
            }

            // Act 2:
            // Once the production handle is disposed, normal mutation
            // and deletion are permitted again.
            File.WriteAllBytes(
                sourceFilePath,
                replacementContent);

            File.Move(
                sourceFilePath,
                movedFilePath);

            // Assert 2
            Assert.False(
                File.Exists(sourceFilePath));

            Assert.True(
                File.Exists(movedFilePath));

            Assert.Equal(
                replacementContent,
                File.ReadAllBytes(movedFilePath));

            File.Delete(
                movedFilePath);

            Assert.False(
                File.Exists(movedFilePath));
        }
        finally
        {
            // The using scope above disposes the source handle before
            // fixture cleanup, including when an assertion fails.
            DeleteTemporaryDirectory(
                temporaryDirectory);
        }
    }

    /// <summary>
    /// Creates an isolated temporary directory for one test.
    /// </summary>
    private static string CreateTemporaryDirectory()
    {
        string directory =
            Path.Combine(
                Path.GetTempPath(),
                "DeskVaultEncryptedDocumentArtifactSourceHandleTests",
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(
            directory);

        return directory;
    }

    /// <summary>
    /// Removes the isolated test directory and its remaining contents.
    /// </summary>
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
