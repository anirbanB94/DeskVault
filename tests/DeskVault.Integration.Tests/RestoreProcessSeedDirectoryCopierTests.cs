using DeskVault.Tests.ProcessHosting;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies the safety and isolation guarantees of the immutable
/// restore-process seed directory copier.
/// </summary>
public sealed class RestoreProcessSeedDirectoryCopierTests
{
    /// <summary>
    /// Verifies that a regular nested source tree is copied into
    /// an independent destination without changing the source.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenSourceContainsRegularFiles_CopiesCompleteTree()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(RestoreProcessSeedDirectoryCopierTests));

        string sourceDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Source");

        string destinationDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Destination");

        string nestedSourceDirectory =
            Path.Combine(
                sourceDirectory,
                "Nested");

        Directory.CreateDirectory(nestedSourceDirectory);

        string rootFilePath =
            Path.Combine(
                sourceDirectory,
                "database.db");

        string nestedFilePath =
            Path.Combine(
                nestedSourceDirectory,
                "document.bin");

        await WriteTextAsync(
            rootFilePath,
            "database-seed-content");

        await WriteTextAsync(
            nestedFilePath,
            "encrypted-document-seed-content");

        // Act
        RestoreProcessSeedDirectoryCopier.CopyDirectory(
            sourceDirectory,
            destinationDirectory,
            workspace);

        // Assert
        Assert.True(Directory.Exists(destinationDirectory));

        Assert.Equal(
            "database-seed-content",
            await ReadTextAsync(
                Path.Combine(destinationDirectory, "database.db")));

        Assert.Equal(
            "encrypted-document-seed-content",
            await ReadTextAsync(
                Path.Combine(destinationDirectory, "Nested", "document.bin")));

        Assert.Equal(
            "database-seed-content",
            await ReadTextAsync(rootFilePath));

        Assert.Equal(
            "encrypted-document-seed-content",
            await ReadTextAsync(nestedFilePath));
    }

    /// <summary>
    /// Verifies that reparse-point files are rejected during source
    /// validation before any destination content is created.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenSourceContainsReparsePointFile_RejectsSourceBeforeCopy()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(RestoreProcessSeedDirectoryCopierTests));

        string sourceDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Source");

        string destinationDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Destination");

        Directory.CreateDirectory(sourceDirectory);

        string sourceFile =
            Path.Combine(
                sourceDirectory,
                "database.db");

        await WriteTextAsync(
            sourceFile,
            "seed-content");

        // Inject synthetic filesystem attributes so rejection tests remain deterministic across platforms.
        FileAttributes attributeReader(string path) => string.Equals(
                Path.GetFullPath(path),
                Path.GetFullPath(sourceFile),
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal)
                ? FileAttributes.ReparsePoint
                : File.GetAttributes(path);

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => RestoreProcessSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace,
                    attributeReader));

        // Assert
        Assert.Contains(
            "unsupported filesystem entry",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.False(Directory.Exists(destinationDirectory));
    }

    /// <summary>
    /// Verifies that reparse-point directories are rejected during
    /// source validation before their contents are traversed.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenSourceContainsReparsePointDirectory_RejectsSourceBeforeCopy()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(RestoreProcessSeedDirectoryCopierTests));

        string sourceDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Source");

        string nestedDirectory =
            Path.Combine(
                sourceDirectory,
                "Nested");

        string destinationDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Destination");

        Directory.CreateDirectory(nestedDirectory);

        string nestedFile =
            Path.Combine(
                nestedDirectory,
                "document.bin");

        await WriteTextAsync(
            nestedFile,
            "seed-content");

        // Inject synthetic filesystem attributes so rejection tests remain deterministic across platforms.
        FileAttributes attributeReader(string path) => string.Equals(
                Path.GetFullPath(path),
                Path.GetFullPath(nestedDirectory),
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal)
                ? FileAttributes.Directory | FileAttributes.ReparsePoint
                : File.GetAttributes(path);

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => RestoreProcessSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace,
                    attributeReader));

        // Assert
        Assert.Contains(
            "unsupported filesystem entry",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.False(Directory.Exists(destinationDirectory));
    }

    /// <summary>
    /// Verifies that device, offline, and unsupported filesystem metadata
    /// are rejected before the copy begins.
    /// </summary>
    /// <param name="unsupportedAttributes">The unsupported filesystem attributes injected for this test case.</param>
    [Theory]
    [InlineData((int)FileAttributes.Device)]
    [InlineData((int)FileAttributes.Offline)]
    [InlineData(unchecked((int)0xA0000000u))]
    public async Task CopyDirectory_WhenSourceContainsUnsupportedFileAttributes_RejectsSource(
        int unsupportedAttributes)
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(RestoreProcessSeedDirectoryCopierTests));

        string sourceDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Source");

        string destinationDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Destination");

        Directory.CreateDirectory(sourceDirectory);

        string sourceFile =
            Path.Combine(
                sourceDirectory,
                "database.db");

        await WriteTextAsync(
            sourceFile,
            "seed-content");

        // Inject synthetic filesystem attributes so rejection tests remain deterministic across platforms.
        FileAttributes attributeReader(string path) => string.Equals(
                Path.GetFullPath(path),
                Path.GetFullPath(sourceFile),
                OperatingSystem.IsWindows()
                    ? StringComparison.OrdinalIgnoreCase
                    : StringComparison.Ordinal)
                ? (FileAttributes)unsupportedAttributes
                : File.GetAttributes(path);

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => RestoreProcessSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace,
                    attributeReader));

        // Assert
        Assert.Contains(
            "unsupported filesystem entry",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.False(Directory.Exists(destinationDirectory));
    }

    /// <summary>
    /// Verifies that an existing destination is never overwritten.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenDestinationAlreadyExists_ThrowsWithoutChangingDestination()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(RestoreProcessSeedDirectoryCopierTests));

        string sourceDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Source");

        string destinationDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Destination");

        Directory.CreateDirectory(sourceDirectory);
        Directory.CreateDirectory(destinationDirectory);

        await WriteTextAsync(
            Path.Combine(sourceDirectory, "database.db"),
            "source-content");

        string existingDestinationFile =
            Path.Combine(
                destinationDirectory,
                "existing.txt");

        await WriteTextAsync(
            existingDestinationFile,
            "preserve-existing-content");

        // Act
        IOException exception =
            Assert.Throws<IOException>(
                () => RestoreProcessSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace));

        // Assert
        Assert.Contains(
            "already exists",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.Equal(
            "preserve-existing-content",
            await ReadTextAsync(existingDestinationFile));

        Assert.False(
            File.Exists(
                Path.Combine(destinationDirectory, "database.db")));
    }

    /// <summary>
    /// Verifies that copying into a descendant of the source is rejected
    /// before the destination can become part of the source tree.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenDestinationIsInsideSource_RejectsOverlappingPaths()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(RestoreProcessSeedDirectoryCopierTests));

        string sourceDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Source");

        string destinationDirectory =
            Path.Combine(
                sourceDirectory,
                "CopiedSeed");

        Directory.CreateDirectory(sourceDirectory);

        await WriteTextAsync(
            Path.Combine(sourceDirectory, "database.db"),
            "seed-content");

        // Act
        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(
                () => RestoreProcessSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace));

        // Assert
        Assert.Contains(
            "must not overlap",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.False(Directory.Exists(destinationDirectory));
    }

    /// <summary>
    /// Verifies that identical source and destination paths are rejected.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenSourceAndDestinationAreSame_RejectsOverlappingPaths()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(RestoreProcessSeedDirectoryCopierTests));

        string sourceDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Source");

        Directory.CreateDirectory(sourceDirectory);

        // Act
        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(
                () => RestoreProcessSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    sourceDirectory,
                    workspace));

        // Assert
        Assert.Contains(
            "must not overlap",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.True(Directory.Exists(sourceDirectory));
    }



    /// <summary>
    /// Verifies that a source-tree change detected during copying does not
    /// publish a partial destination and leaves staging cleanup to its owner.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenSourceChangesAfterValidation_LeavesStagingUnderWorkspaceOwnership()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(RestoreProcessSeedDirectoryCopierTests));

        string sourceDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Source");

        string destinationDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Destination");

        Directory.CreateDirectory(sourceDirectory);

        string sourceFile =
            Path.Combine(
                sourceDirectory,
                "database.db");

        await WriteTextAsync(
            sourceFile,
            "seed-content");

        int sourceFileAttributeReadCount = 0;

        FileAttributes attributeReader(string path)
        {
            if (!string.Equals(
                    Path.GetFullPath(path),
                    Path.GetFullPath(sourceFile),
                    OperatingSystem.IsWindows()
                        ? StringComparison.OrdinalIgnoreCase
                        : StringComparison.Ordinal))
            {
                return File.GetAttributes(path);
            }

            sourceFileAttributeReadCount++;

            // The first read occurs during complete-tree validation.
            // The second read simulates the source becoming unsupported
            // before the file is copied into the staging directory.
            return sourceFileAttributeReadCount == 1
                ? FileAttributes.Archive
                : FileAttributes.ReparsePoint;
        }

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => RestoreProcessSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace,
                    attributeReader));

        // Assert
        Assert.Contains(
            "unsupported filesystem entry",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.False(Directory.Exists(destinationDirectory));

        string[] stagingDirectories =
            Directory.GetDirectories(
                workspace.RootDirectory,
                ".Destination-*.staging",
                SearchOption.TopDirectoryOnly);

        Assert.Single(stagingDirectories);

        string workspaceRoot = workspace.RootDirectory;

        await workspace.DisposeAsync();

        Assert.False(Directory.Exists(workspaceRoot));
    }
    /// <summary>
    /// Writes text to a test file using the current xUnit test cancellation token.
    /// </summary>
    /// <param name="filePath">The destination file path.</param>
    /// <param name="contents">The text to write.</param>
    /// <returns>A task representing the asynchronous write operation.</returns>
    private static Task WriteTextAsync(
        string filePath,
        string contents)
    {
        return File.WriteAllTextAsync(
            filePath,
            contents,
            Xunit.TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Reads text from a test file using the current xUnit test cancellation token.
    /// </summary>
    /// <param name="filePath">The source file path.</param>
    /// <returns>A task containing the asynchronously read text.</returns>
    private static Task<string> ReadTextAsync(
        string filePath)
    {
        return File.ReadAllTextAsync(
            filePath,
            Xunit.TestContext.Current.CancellationToken);
    }
}
