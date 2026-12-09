using DeskVault.Infrastructure.Restore;
using System.Diagnostics;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies candidate document-directory copying, preservation, cleanup,
/// and journal-compatible directory move operations.
/// </summary>
public sealed class VaultRestoreDocumentDirectoryPromoterTests
{
    /// <summary>
    /// Verifies that nested candidate documents are copied recursively
    /// while the source remains unchanged.
    /// </summary>
    [Fact]
    public async Task CopyCandidateDirectoryAsync_WhenCandidateContainsNestedFiles_CopiesTreeAndPreservesSource()
    {
        // Arrange
        using var context = new DirectoryTestFixture();

        string nestedDirectory =
            Path.Combine(
                context.CandidateDocumentsDirectory,
                "Projects");

        string nestedFile =
            Path.Combine(
                nestedDirectory,
                "document.dvlt");

        string rootFile =
            Path.Combine(
                context.CandidateDocumentsDirectory,
                "root.dvlt");

        string emptyDirectory =
            Path.Combine(
                context.CandidateDocumentsDirectory,
                "Empty");

        byte[] nestedContents =
            Encoding.UTF8.GetBytes("nested-encrypted-document");

        byte[] rootContents =
            Encoding.UTF8.GetBytes("root-encrypted-document");

        Directory.CreateDirectory(nestedDirectory);
        Directory.CreateDirectory(emptyDirectory);

        File.WriteAllBytes(nestedFile, nestedContents);
        File.WriteAllBytes(rootFile, rootContents);

        // Act
        await VaultRestoreDocumentDirectoryPromoter.CopyCandidateDirectoryAsync(
            context.CandidateDocumentsDirectory,
            context.IncomingDocumentsDirectory,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            nestedContents,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    context.IncomingDocumentsDirectory,
                    "Projects",
                    "document.dvlt"),
                TestContext.Current.CancellationToken));

        Assert.Equal(
            rootContents,
            await File.ReadAllBytesAsync(
                Path.Combine(
                    context.IncomingDocumentsDirectory,
                    "root.dvlt"),
                TestContext.Current.CancellationToken));

        Assert.True(
            Directory.Exists(
                Path.Combine(
                    context.IncomingDocumentsDirectory,
                    "Empty")));

        Assert.Equal(
            nestedContents,
            await File.ReadAllBytesAsync(
                nestedFile,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            rootContents,
            await File.ReadAllBytesAsync(
                rootFile,
                TestContext.Current.CancellationToken));

        Assert.True(
            Directory.Exists(context.CandidateDocumentsDirectory));
    }

    /// <summary>
    /// Verifies that an empty candidate document directory can be copied
    /// into an operation-owned incoming directory.
    /// </summary>
    [Fact]
    public async Task CopyCandidateDirectoryAsync_WhenCandidateIsEmpty_CreatesEmptyIncomingDirectory()
    {
        // Arrange
        using var context = new DirectoryTestFixture();

        // Act
        await VaultRestoreDocumentDirectoryPromoter.CopyCandidateDirectoryAsync(
            context.CandidateDocumentsDirectory,
            context.IncomingDocumentsDirectory,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.True(
            Directory.Exists(context.IncomingDocumentsDirectory));

        Assert.Empty(
            Directory.EnumerateFileSystemEntries(
                context.IncomingDocumentsDirectory));

        Assert.True(
            Directory.Exists(context.CandidateDocumentsDirectory));
    }

    /// <summary>
    /// Verifies that cancellation before copying creates no incoming
    /// directory and does not modify the candidate.
    /// </summary>
    [Fact]
    public async Task CopyCandidateDirectoryAsync_WhenCancellationIsRequestedBeforeCopy_LeavesCandidateUnchanged()
    {
        // Arrange
        using var context = new DirectoryTestFixture();

        string candidateFile =
            Path.Combine(
                context.CandidateDocumentsDirectory,
                "document.dvlt");

        byte[] contents =
            Encoding.UTF8.GetBytes("candidate-document-content");

        File.WriteAllBytes(
            candidateFile,
            contents);

        using var cancellationTokenSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                TestContext.Current.CancellationToken);

        cancellationTokenSource.Cancel();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => VaultRestoreDocumentDirectoryPromoter.CopyCandidateDirectoryAsync(
                context.CandidateDocumentsDirectory,
                context.IncomingDocumentsDirectory,
                cancellationTokenSource.Token));

        // Assert
        Assert.False(
            Directory.Exists(context.IncomingDocumentsDirectory));

        Assert.Equal(
            contents,
            await File.ReadAllBytesAsync(
                candidateFile,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that an existing incoming directory is rejected and
    /// its contents are never overwritten.
    /// </summary>
    [Fact]
    public async Task CopyCandidateDirectoryAsync_WhenIncomingDirectoryAlreadyExists_RejectsCopyWithoutOverwriting()
    {
        // Arrange
        using var context = new DirectoryTestFixture();

        string candidateFile =
            Path.Combine(
                context.CandidateDocumentsDirectory,
                "candidate.dvlt");

        string existingIncomingFile =
            Path.Combine(
                context.IncomingDocumentsDirectory,
                "existing.dvlt");

        byte[] candidateContents =
            Encoding.UTF8.GetBytes("candidate-content");

        byte[] existingContents =
            Encoding.UTF8.GetBytes("existing-operation-content");

        File.WriteAllBytes(candidateFile, candidateContents);

        Directory.CreateDirectory(
            context.IncomingDocumentsDirectory);

        File.WriteAllBytes(
            existingIncomingFile,
            existingContents);

        // Act
        await Assert.ThrowsAsync<IOException>(
            () => VaultRestoreDocumentDirectoryPromoter.CopyCandidateDirectoryAsync(
                context.CandidateDocumentsDirectory,
                context.IncomingDocumentsDirectory,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            candidateContents,
            await File.ReadAllBytesAsync(
                candidateFile,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            existingContents,
            await File.ReadAllBytesAsync(
                existingIncomingFile,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that a reparse point inside the candidate tree is rejected
    /// and all previously copied operation-owned entries are cleaned up.
    /// </summary>
    [Fact]
    public async Task CopyCandidateDirectoryAsync_WhenCandidateContainsReparsePoint_RejectsCopyAndCleansOwnedEntries()
    {
        // Arrange
        using var context = new DirectoryTestFixture();

        string firstCandidateFile =
            Path.Combine(
                context.CandidateDocumentsDirectory,
                "01-document.dvlt");

        string externalDirectory =
            Path.Combine(
                context.RootDirectory,
                "ExternalDocuments");

        string junctionPath =
            Path.Combine(
                context.CandidateDocumentsDirectory,
                "02-redirected");

        Directory.CreateDirectory(externalDirectory);

        File.WriteAllText(
            firstCandidateFile,
            "valid-candidate-content");

        File.WriteAllText(
            Path.Combine(externalDirectory, "external.dvlt"),
            "external-content");

        CreateDirectoryJunction(
            junctionPath,
            externalDirectory);

        try
        {
            // Act
            await Assert.ThrowsAsync<InvalidDataException>(
                () => VaultRestoreDocumentDirectoryPromoter.CopyCandidateDirectoryAsync(
                    context.CandidateDocumentsDirectory,
                    context.IncomingDocumentsDirectory,
                    TestContext.Current.CancellationToken));

            // Assert
            Assert.False(
                Directory.Exists(context.IncomingDocumentsDirectory));

            Assert.True(
                File.Exists(firstCandidateFile));

            Assert.True(
                File.Exists(
                    Path.Combine(
                        externalDirectory,
                        "external.dvlt")));
        }
        finally
        {
            // Remove the junction itself, not its external target.
            if (Directory.Exists(junctionPath))
            {
                Directory.Delete(
                    junctionPath,
                    recursive: false);
            }
        }
    }

    /// <summary>
    /// Verifies that a candidate directory accessed through a junction
    /// is rejected before the incoming directory is created.
    /// </summary>
    [Fact]
    public async Task CopyCandidateDirectoryAsync_WhenCandidateDirectoryIsJunction_RejectsCopy()
    {
        // Arrange
        using var context = new DirectoryTestFixture();

        string candidateAlias =
            Path.Combine(
                context.RootDirectory,
                "CandidateAlias");

        CreateDirectoryJunction(
            candidateAlias,
            context.CandidateDocumentsDirectory);

        try
        {
            // Act
            await Assert.ThrowsAsync<InvalidDataException>(
                () => VaultRestoreDocumentDirectoryPromoter.CopyCandidateDirectoryAsync(
                    candidateAlias,
                    context.IncomingDocumentsDirectory,
                    TestContext.Current.CancellationToken));

            // Assert
            Assert.False(
                Directory.Exists(context.IncomingDocumentsDirectory));
        }
        finally
        {
            if (Directory.Exists(candidateAlias))
            {
                Directory.Delete(
                    candidateAlias,
                    recursive: false);
            }
        }
    }

    /// <summary>
    /// Verifies that a destination parent redirected through a junction
    /// is rejected before incoming content is copied.
    /// </summary>
    [Fact]
    public async Task CopyCandidateDirectoryAsync_WhenIncomingParentIsJunction_RejectsCopy()
    {
        // Arrange
        using var context = new DirectoryTestFixture();

        string externalDirectory =
            Path.Combine(
                context.RootDirectory,
                "ExternalOperation");

        string operationAlias =
            Path.Combine(
                context.RootDirectory,
                "OperationAlias");

        Directory.CreateDirectory(externalDirectory);

        CreateDirectoryJunction(
            operationAlias,
            externalDirectory);

        string aliasedIncomingDirectory =
            Path.Combine(
                operationAlias,
                "Documents.incoming");

        try
        {
            // Act
            await Assert.ThrowsAsync<InvalidDataException>(
                () => VaultRestoreDocumentDirectoryPromoter.CopyCandidateDirectoryAsync(
                    context.CandidateDocumentsDirectory,
                    aliasedIncomingDirectory,
                    TestContext.Current.CancellationToken));

            // Assert
            Assert.Empty(
                Directory.EnumerateFileSystemEntries(
                    externalDirectory));
        }
        finally
        {
            if (Directory.Exists(operationAlias))
            {
                Directory.Delete(
                    operationAlias,
                    recursive: false);
            }
        }
    }

    /// <summary>
    /// Verifies that a directory can be moved to a new path without
    /// changing its contents.
    /// </summary>
    [Fact]
    public void MoveDirectory_WhenDestinationDoesNotExist_MovesDirectoryAndPreservesContents()
    {
        // Arrange
        using var context = new DirectoryTestFixture();

        string sourceDirectory =
            Path.Combine(
                context.RootDirectory,
                "Documents.previous");

        string destinationDirectory =
            Path.Combine(
                context.RootDirectory,
                "Documents");

        string sourceFile =
            Path.Combine(
                sourceDirectory,
                "document.dvlt");

        byte[] contents =
            Encoding.UTF8.GetBytes("previous-encrypted-document");

        Directory.CreateDirectory(sourceDirectory);

        File.WriteAllBytes(
            sourceFile,
            contents);

        // Act
        VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
            sourceDirectory,
            destinationDirectory);

        // Assert
        Assert.False(
            Directory.Exists(sourceDirectory));

        Assert.True(
            Directory.Exists(destinationDirectory));

        Assert.Equal(
            contents,
            File.ReadAllBytes(
                Path.Combine(
                    destinationDirectory,
                    "document.dvlt")));
    }

    /// <summary>
    /// Verifies that a directory move cannot overwrite an existing
    /// destination directory.
    /// </summary>
    [Fact]
    public void MoveDirectory_WhenDestinationExists_RejectsMoveAndPreservesBothDirectories()
    {
        // Arrange
        using var context = new DirectoryTestFixture();

        string sourceDirectory =
            Path.Combine(
                context.RootDirectory,
                "Documents.previous");

        string destinationDirectory =
            Path.Combine(
                context.RootDirectory,
                "Documents");

        Directory.CreateDirectory(sourceDirectory);
        Directory.CreateDirectory(destinationDirectory);

        string sourceFile =
            Path.Combine(
                sourceDirectory,
                "previous.dvlt");

        string destinationFile =
            Path.Combine(
                destinationDirectory,
                "current.dvlt");

        File.WriteAllText(sourceFile, "previous-content");
        File.WriteAllText(destinationFile, "current-content");

        // Act
        Assert.Throws<IOException>(
            () => VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                sourceDirectory,
                destinationDirectory));

        // Assert
        Assert.True(Directory.Exists(sourceDirectory));
        Assert.True(Directory.Exists(destinationDirectory));

        Assert.Equal(
            "previous-content",
            File.ReadAllText(sourceFile));

        Assert.Equal(
            "current-content",
            File.ReadAllText(destinationFile));
    }

    /// <summary>
    /// Verifies that a directory cannot be moved inside itself or
    /// into one of its descendants.
    /// </summary>
    [Fact]
    public void MoveDirectory_WhenDestinationIsNestedInsideSource_RejectsMove()
    {
        // Arrange
        using var context = new DirectoryTestFixture();

        string sourceDirectory =
            Path.Combine(
                context.RootDirectory,
                "Documents.previous");

        string nestedDestination =
            Path.Combine(
                sourceDirectory,
                "Nested");

        Directory.CreateDirectory(sourceDirectory);

        // Act
        Assert.Throws<ArgumentException>(
            () => VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                sourceDirectory,
                nestedDestination));

        // Assert
        Assert.True(Directory.Exists(sourceDirectory));
        Assert.False(Directory.Exists(nestedDestination));
    }

    /// <summary>
    /// Verifies that a source directory accessed through a junction
    /// cannot be moved.
    /// </summary>
    [Fact]
    public void MoveDirectory_WhenSourceIsJunction_RejectsMove()
    {
        // Arrange
        using var context = new DirectoryTestFixture();

        string actualSourceDirectory =
            Path.Combine(
                context.RootDirectory,
                "ActualDocuments");

        string sourceAlias =
            Path.Combine(
                context.RootDirectory,
                "DocumentsAlias");

        string destinationDirectory =
            Path.Combine(
                context.RootDirectory,
                "Documents");

        Directory.CreateDirectory(
            actualSourceDirectory);

        File.WriteAllText(
            Path.Combine(
                actualSourceDirectory,
                "document.dvlt"),
            "encrypted-content");

        CreateDirectoryJunction(
            sourceAlias,
            actualSourceDirectory);

        try
        {
            // Act
            Assert.Throws<InvalidDataException>(
                () => VaultRestoreDocumentDirectoryPromoter.MoveDirectory(
                    sourceAlias,
                    destinationDirectory));

            // Assert
            Assert.True(
                Directory.Exists(actualSourceDirectory));

            Assert.False(
                Directory.Exists(destinationDirectory));
        }
        finally
        {
            if (Directory.Exists(sourceAlias))
            {
                Directory.Delete(
                    sourceAlias,
                    recursive: false);
            }
        }
    }

    /// <summary>
    /// Creates a Windows directory junction for a filesystem-boundary test.
    /// </summary>
    private static void CreateDirectoryJunction(
        string junctionPath,
        string targetDirectoryPath)
    {
        var startInfo =
            new ProcessStartInfo
            {
                FileName =
                    Path.Combine(
                        Environment.SystemDirectory,
                        "cmd.exe"),

                Arguments =
                    $"/c mklink /J \"{junctionPath}\" \"{targetDirectoryPath}\"",

                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

        using Process process =
            Process.Start(startInfo) ??
            throw new InvalidOperationException(
                "Could not start the Windows command processor to create a directory junction.");

        if (!process.WaitForExit(
                (int)TimeSpan.FromSeconds(10).TotalMilliseconds))
        {
            process.Kill(
                entireProcessTree: true);

            process.WaitForExit();

            throw new TimeoutException(
                "Creating the directory junction did not finish within the expected time.");
        }

        string standardOutput =
            process.StandardOutput.ReadToEnd();

        string standardError =
            process.StandardError.ReadToEnd();

        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException(
                $"Creating the directory junction failed. Output: {standardOutput} Error: {standardError}");
        }
    }

    /// <summary>
    /// Owns isolated candidate and operation directories for one test.
    /// </summary>
    private sealed class DirectoryTestFixture : IDisposable
    {
        /// <summary>
        /// Gets the isolated temporary root directory.
        /// </summary>
        public string RootDirectory { get; }

        /// <summary>
        /// Gets the candidate document directory.
        /// </summary>
        public string CandidateDocumentsDirectory { get; }

        /// <summary>
        /// Gets the operation-owned incoming document directory path.
        /// </summary>
        public string IncomingDocumentsDirectory { get; }

        /// <summary>
        /// Creates the candidate and operation parent directories.
        /// </summary>
        public DirectoryTestFixture()
        {
            RootDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    "DeskVaultVaultRestoreDocumentDirectoryPromoterTests",
                    Guid.NewGuid().ToString("N"));

            CandidateDocumentsDirectory =
                Path.Combine(
                    RootDirectory,
                    "Candidate",
                    "Documents");

            IncomingDocumentsDirectory =
                Path.Combine(
                    RootDirectory,
                    "Operation",
                    "Documents.incoming");

            Directory.CreateDirectory(
                CandidateDocumentsDirectory);

            Directory.CreateDirectory(
                Path.GetDirectoryName(
                    IncomingDocumentsDirectory)!);
        }

        /// <summary>
        /// Removes the isolated test directory and its artifacts.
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
    }
}
