using DeskVault.Tests.ProcessHosting;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the safety, ownership, and isolation guarantees of the
/// immutable Infrastructure vault seed directory copier.
/// </summary>
public sealed class InfrastructureVaultSeedDirectoryCopierTests
{
    /// <summary>
    /// Verifies that a regular nested source tree is copied completely,
    /// that the destination is independently mutable, and that the
    /// immutable source remains unchanged.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenSourceContainsRegularFiles_CopiesIndependentCompleteTree()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(InfrastructureVaultSeedDirectoryCopierTests));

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

        string sourceDatabasePath =
            Path.Combine(
                sourceDirectory,
                "database.db");

        string sourceDocumentPath =
            Path.Combine(
                nestedSourceDirectory,
                "document.bin");

        await WriteTextAsync(
            sourceDatabasePath,
            "immutable-database-seed-content");

        await WriteTextAsync(
            sourceDocumentPath,
            "immutable-encrypted-document-seed-content");

        // Act
        InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
            sourceDirectory,
            destinationDirectory,
            workspace);

        // Assert
        Assert.True(
            Directory.Exists(destinationDirectory));

        Assert.True(
            Directory.Exists(
                Path.Combine(
                    destinationDirectory,
                    "Nested")));

        string destinationDatabasePath =
            Path.Combine(
                destinationDirectory,
                "database.db");

        string destinationDocumentPath =
            Path.Combine(
                destinationDirectory,
                "Nested",
                "document.bin");

        Assert.Equal(
            "immutable-database-seed-content",
            await ReadTextAsync(destinationDatabasePath));

        Assert.Equal(
            "immutable-encrypted-document-seed-content",
            await ReadTextAsync(destinationDocumentPath));

        // Mutating the copied database must not mutate the immutable source.
        await WriteTextAsync(
            destinationDatabasePath,
            "independently-mutated-database-copy");

        await WriteTextAsync(
            destinationDocumentPath,
            "independently-mutated-document-copy");

        Assert.Equal(
            "immutable-database-seed-content",
            await ReadTextAsync(sourceDatabasePath));

        Assert.Equal(
            "immutable-encrypted-document-seed-content",
            await ReadTextAsync(sourceDocumentPath));

        Assert.Equal(
            "independently-mutated-database-copy",
            await ReadTextAsync(destinationDatabasePath));

        Assert.Equal(
            "independently-mutated-document-copy",
            await ReadTextAsync(destinationDocumentPath));
    }

    /// <summary>
    /// Verifies that a reparse-point file is rejected during complete
    /// source validation before destination content is created.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenSourceContainsReparsePointFile_RejectsSourceBeforeCopy()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(InfrastructureVaultSeedDirectoryCopierTests));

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

        // Inject the filesystem condition so the rejection is deterministic
        // and does not depend on the host filesystem allowing symlink creation.
        FileAttributes ReadAttributes(string path)
        {
            return PathsEqual(path, sourceFile)
                ? FileAttributes.ReparsePoint
                : File.GetAttributes(path);
        }

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace,
                    ReadAttributes));

        // Assert
        Assert.Contains(
            "unsupported filesystem entry",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.False(
            Directory.Exists(destinationDirectory));
    }

    /// <summary>
    /// Verifies that a reparse-point directory is rejected before
    /// its contents can be traversed or copied.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenSourceContainsReparsePointDirectory_RejectsSourceBeforeCopy()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(InfrastructureVaultSeedDirectoryCopierTests));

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

        await WriteTextAsync(
            Path.Combine(
                nestedDirectory,
                "document.bin"),
            "seed-content");

        // Inject directory and reparse-point attributes to exercise rejection
        // before recursive traversal without requiring a real filesystem link.
        FileAttributes ReadAttributes(string path)
        {
            return PathsEqual(path, nestedDirectory)
                ? FileAttributes.Directory | FileAttributes.ReparsePoint
                : File.GetAttributes(path);
        }

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace,
                    ReadAttributes));

        // Assert
        Assert.Contains(
            "unsupported filesystem entry",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.False(
            Directory.Exists(destinationDirectory));
    }

    /// <summary>
    /// Verifies that unsupported filesystem attributes are rejected
    /// before destination creation.
    /// </summary>
    /// <param name="unsupportedAttributes">
    /// The unsupported attributes injected for the source file.
    /// </param>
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
                nameof(InfrastructureVaultSeedDirectoryCopierTests));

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

        // Inject unsupported attributes so each invalid value is tested
        // consistently regardless of the host operating system.
        FileAttributes ReadAttributes(string path)
        {
            return PathsEqual(path, sourceFile)
                ? (FileAttributes)unsupportedAttributes
                : File.GetAttributes(path);
        }

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace,
                    ReadAttributes));

        // Assert
        Assert.Contains(
            "unsupported filesystem entry",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.False(
            Directory.Exists(destinationDirectory));
    }

    /// <summary>
    /// Verifies that an existing destination is never overwritten
    /// or merged with source content.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenDestinationAlreadyExists_PreservesExistingDestination()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(InfrastructureVaultSeedDirectoryCopierTests));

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
            Path.Combine(
                sourceDirectory,
                "database.db"),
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
                () => InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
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
                Path.Combine(
                    destinationDirectory,
                    "database.db")));
    }

    /// <summary>
    /// Verifies that a destination nested beneath the source is rejected
    /// before it can become part of the tree being copied.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenDestinationIsInsideSource_RejectsOverlappingPaths()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(InfrastructureVaultSeedDirectoryCopierTests));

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
            Path.Combine(
                sourceDirectory,
                "database.db"),
            "seed-content");

        // Act
        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(
                () => InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace));

        // Assert
        Assert.Contains(
            "must not overlap",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.False(
            Directory.Exists(destinationDirectory));
    }

    /// <summary>
    /// Verifies that identical source and destination paths are rejected
    /// without changing the source directory.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenSourceAndDestinationAreSame_RejectsOverlappingPaths()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(InfrastructureVaultSeedDirectoryCopierTests));

        string sourceDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Source");

        Directory.CreateDirectory(sourceDirectory);

        string sourceFile =
            Path.Combine(
                sourceDirectory,
                "database.db");

        await WriteTextAsync(
            sourceFile,
            "seed-content");

        // Act
        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(
                () => InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    sourceDirectory,
                    workspace));

        // Assert
        Assert.Contains(
            "must not overlap",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.True(Directory.Exists(sourceDirectory));

        Assert.Equal(
            "seed-content",
            await ReadTextAsync(sourceFile));
    }

    /// <summary>
    /// Verifies that a destination outside its temporary workspace
    /// is rejected before any destination content is created.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenDestinationIsOutsideWorkspace_RejectsDestination()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(InfrastructureVaultSeedDirectoryCopierTests));

        string sourceDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Source");

        string destinationDirectory =
            Path.Combine(
                Path.GetTempPath(),
                $"InfrastructureVaultSeedCopier-Outside-{Guid.NewGuid():N}");

        Directory.CreateDirectory(sourceDirectory);

        await WriteTextAsync(
            Path.Combine(
                sourceDirectory,
                "database.db"),
            "seed-content");

        // Act
        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(
                () => InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace));

        // Assert
        Assert.Contains(
            "must be a child",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.False(Directory.Exists(destinationDirectory));
    }

    /// <summary>
    /// Verifies that a destination whose parent directory does not exist
    /// is rejected instead of creating an unowned directory chain.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenDestinationParentDoesNotExist_ThrowsDirectoryNotFoundException()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(InfrastructureVaultSeedDirectoryCopierTests));

        string sourceDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Source");

        string missingParentDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "MissingParent");

        string destinationDirectory =
            Path.Combine(
                missingParentDirectory,
                "Destination");

        Directory.CreateDirectory(sourceDirectory);

        await WriteTextAsync(
            Path.Combine(
                sourceDirectory,
                "database.db"),
            "seed-content");

        // Act
        DirectoryNotFoundException exception =
            Assert.Throws<DirectoryNotFoundException>(
                () => InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace));

        // Assert
        Assert.Contains(
            "parent directory does not exist",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.False(Directory.Exists(missingParentDirectory));
        Assert.False(Directory.Exists(destinationDirectory));
    }

    /// <summary>
    /// Verifies that reparse-point path components between the destination
    /// and its owning workspace root are rejected.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenDestinationParentIsReparsePoint_RejectsOwnedPathChain()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(InfrastructureVaultSeedDirectoryCopierTests));

        string sourceDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "Source");

        string destinationParentDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "OwnedParent");

        string destinationDirectory =
            Path.Combine(
                destinationParentDirectory,
                "Destination");

        Directory.CreateDirectory(sourceDirectory);
        Directory.CreateDirectory(destinationParentDirectory);

        await WriteTextAsync(
            Path.Combine(
                sourceDirectory,
                "database.db"),
            "seed-content");

        // Simulate a reparse point in the owned destination path chain.
        // The injected reader avoids depending on platform-specific symlink support.
        FileAttributes ReadAttributes(string path)
        {
            return PathsEqual(path, destinationParentDirectory)
                ? FileAttributes.Directory | FileAttributes.ReparsePoint
                : File.GetAttributes(path);
        }

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace,
                    ReadAttributes));

        // Assert
        Assert.Contains(
            "unsupported filesystem entry",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        Assert.False(Directory.Exists(destinationDirectory));
    }

    /// <summary>
    /// Verifies that a source entry becoming unsupported after complete-tree
    /// validation prevents publication and leaves incomplete staging content
    /// within the lifecycle owner's cleanup boundary.
    /// </summary>
    [Fact]
    public async Task CopyDirectory_WhenSourceChangesAfterValidation_LeavesStagingUnderWorkspaceOwnership()
    {
        // Arrange
        await using TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(InfrastructureVaultSeedDirectoryCopierTests));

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

        FileAttributes ReadAttributes(string path)
        {
            if (!PathsEqual(path, sourceFile))
            {
                return File.GetAttributes(path);
            }

            sourceFileAttributeReadCount++;

            // The first read occurs during complete-tree validation.
            // The second read simulates an unsupported source entry before copying.
            return sourceFileAttributeReadCount == 1
                ? FileAttributes.Archive
                : FileAttributes.ReparsePoint;
        }

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => InfrastructureVaultSeedDirectoryCopier.CopyDirectory(
                    sourceDirectory,
                    destinationDirectory,
                    workspace,
                    ReadAttributes));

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

        // Incomplete staging remains under workspace ownership and is removed
        // through the same bounded cleanup lifecycle as the rest of the test.
        string workspaceRoot = workspace.RootDirectory;

        await workspace.DisposeAsync();

        Assert.False(Directory.Exists(workspaceRoot));
    }

    /// <summary>
    /// Compares two filesystem paths using the platform-appropriate
    /// path comparison after converting both to absolute paths.
    /// </summary>
    /// <param name="firstPath">The first filesystem path.</param>
    /// <param name="secondPath">The second filesystem path.</param>
    /// <returns>True when both paths identify the same normalized location.</returns>
    private static bool PathsEqual(
        string firstPath,
        string secondPath)
    {
        StringComparison comparison =
            OperatingSystem.IsWindows()
                ? StringComparison.OrdinalIgnoreCase
                : StringComparison.Ordinal;

        return string.Equals(
            Path.GetFullPath(firstPath),
            Path.GetFullPath(secondPath),
            comparison);
    }

    /// <summary>
    /// Writes test content using the current xUnit test cancellation token.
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
            TestContext.Current.CancellationToken);
    }

    /// <summary>
    /// Reads test content using the current xUnit test cancellation token.
    /// </summary>
    /// <param name="filePath">The source file path.</param>
    /// <returns>A task containing the asynchronously read text.</returns>
    private static Task<string> ReadTextAsync(
        string filePath)
    {
        return File.ReadAllTextAsync(
            filePath,
            TestContext.Current.CancellationToken);
    }
}
