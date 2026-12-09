using DeskVault.Infrastructure.Services;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies shared/exclusive vault-maintenance ownership, cancellation,
/// failure handling, and operating-system handle release.
/// </summary>
public sealed class VaultMaintenanceCoordinatorTests
{
    private static readonly TimeSpan AcquisitionTimeout =
        TimeSpan.FromSeconds(5);

    private static readonly TimeSpan ContentionObservationDelay =
        TimeSpan.FromMilliseconds(250);

    /// <summary>
    /// Verifies that multiple shared owners can participate concurrently
    /// and prevent exclusive maintenance acquisition.
    /// </summary>
    [Fact]
    public async Task AcquireSharedAsync_WhenMultipleSharedOwnersExist_AllowsConcurrentOwnership()
    {
        // Arrange
        using var vault = new TemporaryVault();

        VaultMaintenanceCoordinator firstCoordinator =
            CreateCoordinator(vault.VaultRoot);

        VaultMaintenanceCoordinator secondCoordinator =
            CreateCoordinator(vault.VaultRoot);

        // Act
        await using IAsyncDisposable firstLease =
            await firstCoordinator.AcquireSharedAsync(
                TestContext.Current.CancellationToken);

        await using IAsyncDisposable secondLease =
            await secondCoordinator.AcquireSharedAsync(
                TestContext.Current.CancellationToken);

        IAsyncDisposable? exclusiveLease =
            await firstCoordinator.TryAcquireExclusiveAsync(
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Null(exclusiveLease);
    }

    /// <summary>
    /// Verifies that exclusive maintenance ownership prevents another
    /// exclusive owner from acquiring the same vault gate.
    /// </summary>
    [Fact]
    public async Task TryAcquireExclusiveAsync_WhenExclusiveOwnerExists_ReturnsNull()
    {
        // Arrange
        using var vault = new TemporaryVault();

        VaultMaintenanceCoordinator firstCoordinator =
            CreateCoordinator(vault.VaultRoot);

        VaultMaintenanceCoordinator secondCoordinator =
            CreateCoordinator(vault.VaultRoot);

        IAsyncDisposable firstLease =
            Assert.IsType<IAsyncDisposable>(
                await firstCoordinator.TryAcquireExclusiveAsync(
                    TestContext.Current.CancellationToken), exactMatch: false);

        try
        {
            // Act
            IAsyncDisposable? secondLease =
                await secondCoordinator.TryAcquireExclusiveAsync(
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.Null(secondLease);
        }
        finally
        {
            await firstLease.DisposeAsync();
        }
    }

    /// <summary>
    /// Verifies that shared acquisition waits while exclusive maintenance
    /// is active and succeeds after the exclusive owner releases its handle.
    /// </summary>
    [Fact]
    public async Task AcquireSharedAsync_WhenExclusiveOwnerReleasesGate_AcquiresSharedOwnership()
    {
        // Arrange
        using var vault = new TemporaryVault();

        VaultMaintenanceCoordinator exclusiveCoordinator =
            CreateCoordinator(vault.VaultRoot);

        VaultMaintenanceCoordinator sharedCoordinator =
            CreateCoordinator(vault.VaultRoot);

        IAsyncDisposable exclusiveLease =
            Assert.IsType<IAsyncDisposable>(
                await exclusiveCoordinator.TryAcquireExclusiveAsync(
                    TestContext.Current.CancellationToken), exactMatch: false);

        Task<IAsyncDisposable>? sharedAcquisition = null;
        IAsyncDisposable? acquiredSharedLease = null;

        bool sharedAcquisitionWasBlocked = false;

        try
        {
            sharedAcquisition =
                sharedCoordinator.AcquireSharedAsync(
                    TestContext.Current.CancellationToken);

            await Task.Delay(
                ContentionObservationDelay,
                TestContext.Current.CancellationToken);

            sharedAcquisitionWasBlocked =
                !sharedAcquisition.IsCompleted;

            await exclusiveLease.DisposeAsync();

            acquiredSharedLease =
                await sharedAcquisition.WaitAsync(
                    AcquisitionTimeout,
                    TestContext.Current.CancellationToken);
        }
        finally
        {
            await exclusiveLease.DisposeAsync();

            // If the assertion or wait fails after an unexpectedly early
            // acquisition, release the returned shared handle as well.
            if (acquiredSharedLease is null &&
                sharedAcquisition is { IsCompletedSuccessfully: true })
            {
                acquiredSharedLease =
                    await sharedAcquisition;
            }

            if (acquiredSharedLease is not null)
            {
                await acquiredSharedLease.DisposeAsync();
            }
        }

        // Assert after cleanup so the test cannot leave a shared owner behind.
        Assert.True(
            sharedAcquisitionWasBlocked,
            "Shared participation was granted while exclusive maintenance was active.");
    }

    /// <summary>
    /// Verifies that cancellation while waiting for shared participation
    /// does not leave a shared lease acquired.
    /// </summary>
    [Fact]
    public async Task AcquireSharedAsync_WhenWaitingIsCancelled_DoesNotGrantOwnership()
    {
        // Arrange
        using var vault = new TemporaryVault();

        VaultMaintenanceCoordinator exclusiveCoordinator =
            CreateCoordinator(vault.VaultRoot);

        VaultMaintenanceCoordinator sharedCoordinator =
            CreateCoordinator(vault.VaultRoot);

        IAsyncDisposable exclusiveLease =
            Assert.IsType<IAsyncDisposable>(
                await exclusiveCoordinator.TryAcquireExclusiveAsync(
                    TestContext.Current.CancellationToken), exactMatch: false);

        using var cancellationTokenSource =
            new CancellationTokenSource(
                ContentionObservationDelay);

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () =>
                await sharedCoordinator.AcquireSharedAsync(
                    cancellationTokenSource.Token));

        // Assert
        await exclusiveLease.DisposeAsync();

        IAsyncDisposable subsequentExclusiveLease =
            Assert.IsType<IAsyncDisposable>(
                await exclusiveCoordinator.TryAcquireExclusiveAsync(
                    TestContext.Current.CancellationToken), exactMatch: false);

        await subsequentExclusiveLease.DisposeAsync();
    }

    /// <summary>
    /// Verifies that a token cancelled before shared acquisition prevents
    /// coordination-directory creation and handle acquisition.
    /// </summary>
    [Fact]
    public async Task AcquireSharedAsync_WhenCancellationIsRequestedBeforeAcquisition_DoesNotCreateCoordinationDirectory()
    {
        // Arrange
        using var vault = new TemporaryVault();

        VaultMaintenanceCoordinator coordinator =
            CreateCoordinator(vault.VaultRoot);

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            async () =>
                await coordinator.AcquireSharedAsync(
                    cancellationTokenSource.Token));

        // Assert
        Assert.False(
            Directory.Exists(
                Path.Combine(
                    vault.VaultRoot,
                    "Security")));
    }

    /// <summary>
    /// Verifies that an unexpected filesystem state is propagated instead
    /// of being represented as ordinary coordination contention.
    /// </summary>
    [Fact]
    public async Task TryAcquireExclusiveAsync_WhenCoordinationPathIsDirectory_FailsClosed()
    {
        // Arrange
        using var vault = new TemporaryVault();

        VaultMaintenanceLeasePathResolver pathResolver =
            CreatePathResolver(vault.VaultRoot);

        string leaseFilePath =
            pathResolver.GetPath();

        Directory.CreateDirectory(
            leaseFilePath);

        VaultMaintenanceCoordinator coordinator =
            new(pathResolver);

        // Act
        UnauthorizedAccessException exception =
            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                async () =>
                    await coordinator.TryAcquireExclusiveAsync(
                        TestContext.Current.CancellationToken));

        // Assert
        Assert.NotNull(exception);
    }

    /// <summary>
    /// Verifies that a final-component symbolic link is rejected for both
    /// shared and exclusive maintenance acquisition without opening or
    /// modifying its target.
    /// </summary>
    /// <param name="exclusive">
    /// Selects exclusive acquisition when true and shared acquisition when
    /// false.
    /// </param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcquireAsync_WhenCoordinationFileIsSymbolicLink_FailsClosedWithoutTouchingTarget(
        bool exclusive)
    {
        // Arrange
        using var vault = new TemporaryVault();

        VaultMaintenanceLeasePathResolver pathResolver =
            CreatePathResolver(vault.VaultRoot);

        string leaseFilePath =
            pathResolver.GetPath();

        string targetFilePath =
            Path.Combine(
                vault.RootDirectory,
                "external-maintenance-target.txt");

        const string targetContents =
            "The maintenance target must remain untouched.";

        await File.WriteAllTextAsync(
            targetFilePath,
            targetContents,
            TestContext.Current.CancellationToken);

        try
        {
            File.CreateSymbolicLink(
                leaseFilePath,
                targetFilePath);
        }
        catch (UnauthorizedAccessException)
        {
            Assert.Skip(
                "The test environment does not permit creating file symbolic links.");
        }
        catch (IOException exception) when
            ((exception.HResult & 0xFFFF) == 1314)
        {
            Assert.Skip(
                "The test environment does not grant the symbolic-link privilege.");
        }

        VaultMaintenanceCoordinator coordinator =
            new(pathResolver);

        // Act / Assert
        if (exclusive)
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                async () =>
                    await coordinator.TryAcquireExclusiveAsync(
                        TestContext.Current.CancellationToken));
        }
        else
        {
            await Assert.ThrowsAsync<UnauthorizedAccessException>(
                async () =>
                    await coordinator.AcquireSharedAsync(
                        TestContext.Current.CancellationToken));
        }

        // Verify that neither the link nor its external target was modified.
        Assert.True(
            File.Exists(leaseFilePath));

        Assert.NotEqual(
            FileAttributes.None,
            File.GetAttributes(leaseFilePath) &
            FileAttributes.ReparsePoint);

        Assert.Equal(
            targetContents,
            await File.ReadAllTextAsync(
                targetFilePath,
                TestContext.Current.CancellationToken));
    }

    /// <summary>
    /// Verifies that disposing a lease repeatedly releases its handle only
    /// once and leaves the persistent empty coordination file in place.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhenCalledRepeatedly_ReleasesHandleAndPreservesCoordinationFile()
    {
        // Arrange
        using var vault = new TemporaryVault();

        VaultMaintenanceCoordinator firstCoordinator =
            CreateCoordinator(vault.VaultRoot);

        VaultMaintenanceCoordinator secondCoordinator =
            CreateCoordinator(vault.VaultRoot);

        VaultMaintenanceLeasePathResolver pathResolver =
            CreatePathResolver(vault.VaultRoot);

        string leaseFilePath =
            pathResolver.GetPath();

        IAsyncDisposable sharedLease =
            await firstCoordinator.AcquireSharedAsync(
                TestContext.Current.CancellationToken);

        // Act
        await sharedLease.DisposeAsync();
        await sharedLease.DisposeAsync();

        IAsyncDisposable exclusiveLease =
            Assert.IsType<IAsyncDisposable>(
                await secondCoordinator.TryAcquireExclusiveAsync(
                    TestContext.Current.CancellationToken), exactMatch: false);

        // Assert
        Assert.True(
            File.Exists(leaseFilePath));

        Assert.Equal(
            0,
            new FileInfo(leaseFilePath).Length);

        await exclusiveLease.DisposeAsync();
    }

    /// <summary>
    /// Verifies that separate vault roots can hold exclusive maintenance
    /// ownership independently.
    /// </summary>
    [Fact]
    public async Task TryAcquireExclusiveAsync_WhenVaultRootsAreDifferent_AllowsIndependentOwnership()
    {
        // Arrange
        using var firstVault = new TemporaryVault();
        using var secondVault = new TemporaryVault();

        VaultMaintenanceCoordinator firstCoordinator =
            CreateCoordinator(firstVault.VaultRoot);

        VaultMaintenanceCoordinator secondCoordinator =
            CreateCoordinator(secondVault.VaultRoot);

        // Act
        await using IAsyncDisposable firstLease =
            Assert.IsType<IAsyncDisposable>(
                await firstCoordinator.TryAcquireExclusiveAsync(
                    TestContext.Current.CancellationToken), exactMatch: false);

        await using IAsyncDisposable secondLease =
            Assert.IsType<IAsyncDisposable>(
                await secondCoordinator.TryAcquireExclusiveAsync(
                    TestContext.Current.CancellationToken), exactMatch: false);

        // Assert
        Assert.NotEqual(
            CreatePathResolver(firstVault.VaultRoot).GetPath(),
            CreatePathResolver(secondVault.VaultRoot).GetPath());
    }

    /// <summary>
    /// Creates a production maintenance coordinator for an isolated vault root.
    /// </summary>
    /// <param name="vaultRoot">
    /// The configured vault root.
    /// </param>
    /// <returns>
    /// A coordinator using the production path-resolution implementation.
    /// </returns>
    private static VaultMaintenanceCoordinator CreateCoordinator(
        string vaultRoot)
    {
        return new VaultMaintenanceCoordinator(
            CreatePathResolver(vaultRoot));
    }

    /// <summary>
    /// Creates a production maintenance path resolver for an isolated vault root.
    /// </summary>
    /// <param name="vaultRoot">
    /// The configured vault root.
    /// </param>
    /// <returns>
    /// A resolver using the production canonical-directory implementation.
    /// </returns>
    private static VaultMaintenanceLeasePathResolver CreatePathResolver(
        string vaultRoot)
    {
        var dataPaths =
            new DeskVaultDataPaths(vaultRoot);

        var directoryResolver =
            new CanonicalVaultDirectoryResolver(dataPaths);

        return new VaultMaintenanceLeasePathResolver(
            directoryResolver);
    }

    /// <summary>
    /// Owns an isolated temporary directory and vault root for one test.
    /// </summary>
    private sealed class TemporaryVault : IDisposable
    {
        /// <summary>
        /// Gets the isolated test directory.
        /// </summary>
        public string RootDirectory { get; }

        /// <summary>
        /// Gets the physical vault root used by the test.
        /// </summary>
        public string VaultRoot { get; }

        /// <summary>
        /// Creates a unique test directory and an existing vault root.
        /// </summary>
        public TemporaryVault()
        {
            RootDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    nameof(VaultMaintenanceCoordinatorTests),
                    Guid.NewGuid().ToString("N"));

            VaultRoot =
                Path.Combine(
                    RootDirectory,
                    "vault");

            Directory.CreateDirectory(
                VaultRoot);
        }

        /// <summary>
        /// Removes the temporary directory and its coordination artifacts.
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
