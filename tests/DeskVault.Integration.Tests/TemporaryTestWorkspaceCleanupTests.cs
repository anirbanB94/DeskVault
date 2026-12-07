using DeskVault.Tests.ProcessHosting;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies bounded temporary-workspace cleanup, native Windows retry
/// classification, diagnostic reporting, and idempotent disposal.
/// </summary>
public sealed class TemporaryTestWorkspaceCleanupTests
{
    /// <summary>
    /// Verifies that a real temporary workspace and its nested contents
    /// are removed recursively.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhenWorkspaceExists_DeletesDirectoryRecursively()
    {
        // Arrange
        TemporaryTestWorkspace workspace =
            TemporaryTestWorkspace.Create(
                nameof(DisposeAsync_WhenWorkspaceExists_DeletesDirectoryRecursively));

        string nestedDirectory =
            Path.Combine(
                workspace.RootDirectory,
                "nested",
                "content");

        Directory.CreateDirectory(nestedDirectory);

        string markerPath =
            Path.Combine(
                nestedDirectory,
                "marker.txt");

        File.WriteAllText(
            markerPath,
            "temporary test content");

        // Act
        await workspace.DisposeAsync();

        // Assert
        Assert.False(
            Directory.Exists(workspace.RootDirectory));

        Assert.False(
            File.Exists(markerPath));
    }

    /// <summary>
    /// Verifies that native Windows sharing and lock violations are
    /// retried and that a later successful deletion completes cleanup.
    /// </summary>
    [Theory]
    [InlineData(32)]
    [InlineData(33)]
    public async Task DisposeAsync_WhenNativeSharingOrLockViolationOccurs_RetriesAndSucceeds(
        int nativeErrorCode)
    {
        // Arrange
        string rootDirectory =
            CreateTestDirectory();

        int deletionAttempts = 0;

        void deleteDirectory(string path)
        {
            deletionAttempts++;

            if (deletionAttempts < 3)
            {
                throw new NativeErrorIOException(
                    nativeErrorCode);
            }

            Directory.Delete(
                path,
                recursive: true);
        }

        TemporaryTestWorkspace workspace =
            CreateWorkspace(
                rootDirectory,
                deleteDirectory,
                maximumAttempts: 5);

        // Act
        await workspace.DisposeAsync();

        // Assert
        Assert.Equal(3, deletionAttempts);
        Assert.False(Directory.Exists(rootDirectory));
    }

    /// <summary>
    /// Verifies that retry exhaustion surfaces the path, native error,
    /// attempt count, elapsed duration, and failed cleanup outcome.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhenSharingViolationPersists_ReportsBoundedCleanupFailure()
    {
        // Arrange
        string rootDirectory =
            CreateTestDirectory();

        int deletionAttempts = 0;

        void deleteDirectory(string _)
        {
            deletionAttempts++;

            throw new NativeErrorIOException(
                nativeErrorCode: 32);
        }

        TemporaryTestWorkspace workspace =
            CreateWorkspace(
                rootDirectory,
                deleteDirectory,
                maximumAttempts: 3);

        // Act
        TemporaryTestWorkspaceCleanupException exception =
            await Assert.ThrowsAsync<TemporaryTestWorkspaceCleanupException>(
                () => workspace.DisposeAsync().AsTask());

        // Assert
        Assert.Equal(3, deletionAttempts);
        Assert.Equal(rootDirectory, exception.Path);
        Assert.Equal(32, exception.NativeErrorCode);
        Assert.Equal(3, exception.AttemptCount);
        Assert.True(exception.Elapsed >= TimeSpan.Zero);

        Assert.Contains(
            rootDirectory,
            exception.Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "Native error code: 32",
            exception.Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "Attempts: 3",
            exception.Message,
            StringComparison.Ordinal);

        Assert.Contains(
            "directory removal unsuccessful",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);

        // The simulated deletion failure must not remove the actual directory.
        Assert.True(Directory.Exists(rootDirectory));

        Directory.Delete(
            rootDirectory,
            recursive: true);
    }

    /// <summary>
    /// Verifies that a native filesystem error outside the two recognized
    /// sharing/lock codes fails immediately without retry.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhenNativeErrorIsNotSharingOrLockViolation_DoesNotRetry()
    {
        // Arrange
        string rootDirectory =
            CreateTestDirectory();

        int deletionAttempts = 0;

        void deleteDirectory(string _)
        {
            deletionAttempts++;

            throw new NativeErrorIOException(
                nativeErrorCode: 5);
        }

        TemporaryTestWorkspace workspace =
            CreateWorkspace(
                rootDirectory,
                deleteDirectory,
                maximumAttempts: 5);

        // Act
        TemporaryTestWorkspaceCleanupException exception =
            await Assert.ThrowsAsync<TemporaryTestWorkspaceCleanupException>(
                () => workspace.DisposeAsync().AsTask());

        // Assert
        Assert.Equal(1, deletionAttempts);
        Assert.Equal(5, exception.NativeErrorCode);
        Assert.Equal(1, exception.AttemptCount);
        Assert.True(Directory.Exists(rootDirectory));

        Directory.Delete(
            rootDirectory,
            recursive: true);
    }

    /// <summary>
    /// Verifies that an IOException without a recognized native Windows
    /// code is surfaced immediately and is not treated as transient.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhenNativeErrorCodeIsUnavailable_DoesNotRetry()
    {
        // Arrange
        string rootDirectory =
            CreateTestDirectory();

        int deletionAttempts = 0;

        void deleteDirectory(string _)
        {
            deletionAttempts++;

            throw new IOException(
                "Simulated filesystem cleanup failure without a Win32 error code.");
        }

        TemporaryTestWorkspace workspace =
            CreateWorkspace(
                rootDirectory,
                deleteDirectory,
                maximumAttempts: 5);

        // Act
        TemporaryTestWorkspaceCleanupException exception =
            await Assert.ThrowsAsync<TemporaryTestWorkspaceCleanupException>(
                () => workspace.DisposeAsync().AsTask());

        // Assert
        Assert.Equal(1, deletionAttempts);
        Assert.Null(exception.NativeErrorCode);
        Assert.Equal(1, exception.AttemptCount);

        Assert.Contains(
            "Native error code: <unavailable>",
            exception.Message,
            StringComparison.Ordinal);

        Assert.True(Directory.Exists(rootDirectory));

        Directory.Delete(
            rootDirectory,
            recursive: true);
    }

    /// <summary>
    /// Verifies that repeated disposal requests share one deletion operation.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhenCalledRepeatedly_DeletesOnlyOnce()
    {
        // Arrange
        string rootDirectory =
            CreateTestDirectory();

        int deletionAttempts = 0;

        void deleteDirectory(string path)
        {
            deletionAttempts++;

            Directory.Delete(
                path,
                recursive: true);
        }

        TemporaryTestWorkspace workspace =
            CreateWorkspace(
                rootDirectory,
                deleteDirectory,
                maximumAttempts: 3);

        // Act
        await workspace.DisposeAsync();
        await workspace.DisposeAsync();

        // Assert
        Assert.Equal(1, deletionAttempts);
        Assert.False(Directory.Exists(rootDirectory));
    }

    /// <summary>
    /// Verifies that a failed cleanup attempt can be retried by a later
    /// disposal call after the transient filesystem condition clears.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhenPreviousCleanupFails_AllowsLaterRetry()
    {
        // Arrange
        string rootDirectory =
            CreateTestDirectory();

        int deletionAttempts = 0;

        void deleteDirectory(string path)
        {
            deletionAttempts++;

            if (deletionAttempts == 1)
            {
                throw new NativeErrorIOException(
                    nativeErrorCode: 32);
            }

            Directory.Delete(
                path,
                recursive: true);
        }

        TemporaryTestWorkspace workspace =
            CreateWorkspace(
                rootDirectory,
                deleteDirectory,
                maximumAttempts: 1);

        // Act
        await Assert.ThrowsAsync<TemporaryTestWorkspaceCleanupException>(
            () => workspace.DisposeAsync().AsTask());

        await workspace.DisposeAsync();

        // Assert
        Assert.Equal(2, deletionAttempts);
        Assert.False(Directory.Exists(rootDirectory));
    }
    /// <summary>
    /// Verifies that workspace deletion is blocked until every registered
    /// resource-cleanup prerequisite succeeds, and that a later disposal
    /// call retries the unresolved prerequisite.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhenCleanupPrerequisiteFails_RetriesPrerequisiteBeforeDeletingWorkspace()
    {
        // Arrange
        string rootDirectory =
            CreateTestDirectory();

        int prerequisiteAttempts = 0;
        int deletionAttempts = 0;
        bool prerequisiteCanSucceed = false;

        void deleteDirectory(string path)
        {
            deletionAttempts++;

            Directory.Delete(
                path,
                recursive: true);
        }

        TemporaryTestWorkspace workspace =
            CreateWorkspace(
                rootDirectory,
                deleteDirectory,
                maximumAttempts: 3);

        workspace.RegisterCleanupPrerequisite(
            () =>
            {
                prerequisiteAttempts++;

                return prerequisiteCanSucceed
                    ? Task.CompletedTask
                    : Task.FromException(
                        new InvalidOperationException(
                            "Simulated process shutdown has not been verified."));
            });

        // Act 1: the unresolved prerequisite must block deletion.
        AggregateException firstFailure =
            await Assert.ThrowsAsync<AggregateException>(
                () => workspace.DisposeAsync().AsTask());

        // Assert 1
        Assert.Single(firstFailure.InnerExceptions);
        Assert.Equal(1, prerequisiteAttempts);
        Assert.Equal(0, deletionAttempts);
        Assert.True(Directory.Exists(rootDirectory));

        // Act 2: simulate the process/resource becoming safe to release,
        // then retry the same workspace owner.
        prerequisiteCanSucceed = true;

        await workspace.DisposeAsync();

        // Assert 2
        Assert.Equal(2, prerequisiteAttempts);
        Assert.Equal(1, deletionAttempts);
        Assert.False(Directory.Exists(rootDirectory));
    }

    /// <summary>
    /// Creates an existing unique directory for deterministic cleanup tests.
    /// </summary>
    private static string CreateTestDirectory()
    {
        string rootDirectory =
            Path.Combine(
                Path.GetTempPath(),
                nameof(TemporaryTestWorkspaceCleanupTests),
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(rootDirectory);

        return rootDirectory;
    }

    /// <summary>
    /// Creates a workspace with a short deterministic retry policy.
    /// The injected delay avoids real waiting while preserving the retry loop.
    /// </summary>
    private static TemporaryTestWorkspace CreateWorkspace(
        string rootDirectory,
        Action<string> deleteDirectory,
        int maximumAttempts)
    {
        return new TemporaryTestWorkspace(
            rootDirectory,
            TimeSpan.FromSeconds(2),
            TimeSpan.FromMilliseconds(1),
            maximumAttempts,
            deleteDirectory,
            _ => Task.CompletedTask);
    }

    /// <summary>
    /// Simulates an IOException whose HRESULT contains HRESULT_FROM_WIN32
    /// for the supplied native Windows error code.
    /// </summary>
    private sealed class NativeErrorIOException : IOException
    {
        /// <summary>
        /// Initializes the exception with the supplied native Windows code.
        /// </summary>
        public NativeErrorIOException(int nativeErrorCode)
            : base($"Simulated native Windows error {nativeErrorCode}.")
        {
            HResult =
                unchecked((int)(0x80070000u | (uint)nativeErrorCode));
        }
    }
}
