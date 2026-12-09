using DeskVault.Infrastructure.Restore;
using System.Diagnostics;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies atomic file promotion, candidate preservation, temporary-file
/// lifecycle and filesystem boundary validation for vault restore.
/// </summary>
public sealed class VaultRestoreFilePromoterTests
{
    /// <summary>
    /// Verifies that an existing canonical file is replaced with the
    /// candidate contents while the candidate remains unchanged.
    /// </summary>
    [Fact]
    public async Task PromoteFileAsync_WhenCanonicalFileExists_ReplacesItAndPreservesCandidate()
    {
        // Arrange
        using var context = new FileSystemTestContext();

        byte[] candidateContents =
            Encoding.UTF8.GetBytes("validated-candidate-content");

        byte[] previousContents =
            Encoding.UTF8.GetBytes("previous-canonical-content");

        File.WriteAllBytes(
            context.CandidateFilePath,
            candidateContents);

        File.WriteAllBytes(
            context.CanonicalFilePath,
            previousContents);

        // Act
        await VaultRestoreFilePromoter.PromoteFileAsync(
            context.CandidateFilePath,
            context.CanonicalFilePath,
            context.TemporaryFilePath,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            candidateContents,
            await File.ReadAllBytesAsync(
                context.CanonicalFilePath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            candidateContents,
            await File.ReadAllBytesAsync(
                context.CandidateFilePath,
                TestContext.Current.CancellationToken));

        Assert.False(
            File.Exists(context.TemporaryFilePath));
    }

    /// <summary>
    /// Verifies that promotion creates the canonical file when it does
    /// not already exist.
    /// </summary>
    [Fact]
    public async Task PromoteFileAsync_WhenCanonicalFileDoesNotExist_CreatesIt()
    {
        // Arrange
        using var context = new FileSystemTestContext();

        byte[] candidateContents =
            Encoding.UTF8.GetBytes("new-canonical-component");

        File.WriteAllBytes(
            context.CandidateFilePath,
            candidateContents);

        // Act
        await VaultRestoreFilePromoter.PromoteFileAsync(
            context.CandidateFilePath,
            context.CanonicalFilePath,
            context.TemporaryFilePath,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.True(
            File.Exists(context.CanonicalFilePath));

        Assert.Equal(
            candidateContents,
            await File.ReadAllBytesAsync(
                context.CanonicalFilePath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            candidateContents,
            await File.ReadAllBytesAsync(
                context.CandidateFilePath,
                TestContext.Current.CancellationToken));

        Assert.False(
            File.Exists(context.TemporaryFilePath));
    }

    /// <summary>
    /// Verifies that a regular stale temporary file from an interrupted
    /// operation is replaced before a new promotion attempt.
    /// </summary>
    [Fact]
    public async Task PromoteFileAsync_WhenStaleTemporaryFileExists_ReplacesStaleFileAndPublishesCandidate()
    {
        // Arrange
        using var context = new FileSystemTestContext();

        byte[] candidateContents =
            Encoding.UTF8.GetBytes("candidate-content");

        File.WriteAllBytes(
            context.CandidateFilePath,
            candidateContents);

        File.WriteAllText(
            context.TemporaryFilePath,
            "stale-incomplete-content");

        // Act
        await VaultRestoreFilePromoter.PromoteFileAsync(
            context.CandidateFilePath,
            context.CanonicalFilePath,
            context.TemporaryFilePath,
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            candidateContents,
            await File.ReadAllBytesAsync(
                context.CanonicalFilePath,
                TestContext.Current.CancellationToken));

        Assert.False(
            File.Exists(context.TemporaryFilePath));
    }

    /// <summary>
    /// Verifies that cancellation before promotion leaves the canonical
    /// component and candidate unchanged.
    /// </summary>
    [Fact]
    public async Task PromoteFileAsync_WhenCancellationIsRequestedBeforePromotion_LeavesFilesUnchanged()
    {
        // Arrange
        using var context = new FileSystemTestContext();

        byte[] candidateContents =
            Encoding.UTF8.GetBytes("candidate-content");

        byte[] previousContents =
            Encoding.UTF8.GetBytes("previous-canonical-content");

        File.WriteAllBytes(
            context.CandidateFilePath,
            candidateContents);

        File.WriteAllBytes(
            context.CanonicalFilePath,
            previousContents);

        using var cancellationTokenSource =
            CancellationTokenSource.CreateLinkedTokenSource(
                TestContext.Current.CancellationToken);

        cancellationTokenSource.Cancel();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => VaultRestoreFilePromoter.PromoteFileAsync(
                context.CandidateFilePath,
                context.CanonicalFilePath,
                context.TemporaryFilePath,
                cancellationTokenSource.Token));

        // Assert
        Assert.Equal(
            candidateContents,
            await File.ReadAllBytesAsync(
                context.CandidateFilePath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            previousContents,
            await File.ReadAllBytesAsync(
                context.CanonicalFilePath,
                TestContext.Current.CancellationToken));

        Assert.False(
            File.Exists(context.TemporaryFilePath));
    }

    /// <summary>
    /// Verifies that an empty candidate component is rejected without
    /// replacing the canonical component.
    /// </summary>
    [Fact]
    public async Task PromoteFileAsync_WhenCandidateIsEmpty_RejectsPromotionAndPreservesCanonicalFile()
    {
        // Arrange
        using var context = new FileSystemTestContext();

        byte[] previousContents =
            Encoding.UTF8.GetBytes("previous-canonical-content");

        File.WriteAllBytes(
            context.CandidateFilePath,
            []);

        File.WriteAllBytes(
            context.CanonicalFilePath,
            previousContents);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => VaultRestoreFilePromoter.PromoteFileAsync(
                context.CandidateFilePath,
                context.CanonicalFilePath,
                context.TemporaryFilePath,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.Empty(
            await File.ReadAllBytesAsync(
                context.CandidateFilePath,
                TestContext.Current.CancellationToken));

        Assert.Equal(
            previousContents,
            await File.ReadAllBytesAsync(
                context.CanonicalFilePath,
                TestContext.Current.CancellationToken));

        Assert.False(
            File.Exists(context.TemporaryFilePath));
    }

    /// <summary>
    /// Verifies that a directory cannot be accepted as a canonical
    /// file destination.
    /// </summary>
    [Fact]
    public async Task PromoteFileAsync_WhenCanonicalDestinationIsDirectory_RejectsPromotion()
    {
        // Arrange
        using var context = new FileSystemTestContext();

        byte[] candidateContents =
            Encoding.UTF8.GetBytes("candidate-content");

        File.WriteAllBytes(
            context.CandidateFilePath,
            candidateContents);

        Directory.CreateDirectory(
            context.CanonicalFilePath);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => VaultRestoreFilePromoter.PromoteFileAsync(
                context.CandidateFilePath,
                context.CanonicalFilePath,
                context.TemporaryFilePath,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.True(
            Directory.Exists(context.CanonicalFilePath));

        Assert.Equal(
            candidateContents,
            await File.ReadAllBytesAsync(
                context.CandidateFilePath,
                TestContext.Current.CancellationToken));

        Assert.False(
            File.Exists(context.TemporaryFilePath));
    }

    /// <summary>
    /// Verifies that candidate and canonical paths cannot identify
    /// the same filesystem entry.
    /// </summary>
    [Fact]
    public async Task PromoteFileAsync_WhenCandidateAndCanonicalPathsAreIdentical_RejectsPromotion()
    {
        // Arrange
        using var context = new FileSystemTestContext();

        File.WriteAllText(
            context.CandidateFilePath,
            "candidate-content");

        // Act
        await Assert.ThrowsAsync<ArgumentException>(
            () => VaultRestoreFilePromoter.PromoteFileAsync(
                context.CandidateFilePath,
                context.CandidateFilePath,
                context.TemporaryFilePath,
                TestContext.Current.CancellationToken));

        // Assert
        Assert.Equal(
            "candidate-content",
            await File.ReadAllTextAsync(
                context.CandidateFilePath,
                TestContext.Current.CancellationToken));

        Assert.False(
            File.Exists(context.TemporaryFilePath));
    }

    /// <summary>
    /// Verifies that a candidate accessed through a directory junction
    /// is rejected before any canonical component is replaced.
    /// </summary>
    [Fact]
    public async Task PromoteFileAsync_WhenCandidateParentIsDirectoryJunction_RejectsPromotion()
    {
        // Arrange
        using var context = new FileSystemTestContext();

        string externalCandidateDirectory =
            Path.Combine(
                context.RootDirectory,
                "ExternalCandidate");

        string candidateAliasDirectory =
            Path.Combine(
                context.RootDirectory,
                "CandidateAlias");

        Directory.CreateDirectory(
            externalCandidateDirectory);

        string externalCandidateFile =
            Path.Combine(
                externalCandidateDirectory,
                "candidate.bin");

        byte[] candidateContents =
            Encoding.UTF8.GetBytes("candidate-content");

        byte[] previousContents =
            Encoding.UTF8.GetBytes("previous-canonical-content");

        File.WriteAllBytes(
            externalCandidateFile,
            candidateContents);

        File.WriteAllBytes(
            context.CanonicalFilePath,
            previousContents);

        CreateDirectoryJunction(
            candidateAliasDirectory,
            externalCandidateDirectory);

        string aliasedCandidatePath =
            Path.Combine(
                candidateAliasDirectory,
                "candidate.bin");

        try
        {
            // Act
            await Assert.ThrowsAsync<InvalidDataException>(
                () => VaultRestoreFilePromoter.PromoteFileAsync(
                    aliasedCandidatePath,
                    context.CanonicalFilePath,
                    context.TemporaryFilePath,
                    TestContext.Current.CancellationToken));

            // Assert
            Assert.Equal(
                candidateContents,
                await File.ReadAllBytesAsync(
                    externalCandidateFile,
                    TestContext.Current.CancellationToken));

            Assert.Equal(
                previousContents,
                await File.ReadAllBytesAsync(
                    context.CanonicalFilePath,
                    TestContext.Current.CancellationToken));

            Assert.False(
                File.Exists(context.TemporaryFilePath));
        }
        finally
        {
            // Remove the junction itself, not its external target.
            if (Directory.Exists(candidateAliasDirectory))
            {
                Directory.Delete(
                    candidateAliasDirectory,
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
    /// Owns isolated candidate, canonical and operation directories
    /// for one promotion test.
    /// </summary>
    private sealed class FileSystemTestContext : IDisposable
    {
        /// <summary>
        /// Gets the isolated test root.
        /// </summary>
        public string RootDirectory { get; }

        /// <summary>
        /// Gets the candidate component directory.
        /// </summary>
        public string CandidateDirectory { get; }

        /// <summary>
        /// Gets the canonical component directory.
        /// </summary>
        public string CanonicalDirectory { get; }

        /// <summary>
        /// Gets the restore operation workspace.
        /// </summary>
        public string OperationDirectory { get; }

        /// <summary>
        /// Gets the candidate file path.
        /// </summary>
        public string CandidateFilePath { get; }

        /// <summary>
        /// Gets the canonical file destination.
        /// </summary>
        public string CanonicalFilePath { get; }

        /// <summary>
        /// Gets the operation-owned temporary file path.
        /// </summary>
        public string TemporaryFilePath { get; }

        /// <summary>
        /// Creates all directories required by one promotion test.
        /// </summary>
        public FileSystemTestContext()
        {
            RootDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    "DeskVaultVaultRestoreFilePromoterTests",
                    Guid.NewGuid().ToString("N"));

            CandidateDirectory =
                Path.Combine(
                    RootDirectory,
                    "Candidate");

            CanonicalDirectory =
                Path.Combine(
                    RootDirectory,
                    "Canonical");

            OperationDirectory =
                Path.Combine(
                    RootDirectory,
                    "Operation");

            Directory.CreateDirectory(
                CandidateDirectory);

            Directory.CreateDirectory(
                CanonicalDirectory);

            Directory.CreateDirectory(
                OperationDirectory);

            CandidateFilePath =
                Path.Combine(
                    CandidateDirectory,
                    "candidate.bin");

            CanonicalFilePath =
                Path.Combine(
                    CanonicalDirectory,
                    "component.bin");

            TemporaryFilePath =
                Path.Combine(
                    OperationDirectory,
                    "component.restore.tmp");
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
