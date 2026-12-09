using DeskVault.Infrastructure.Services;
using System.Diagnostics;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies canonical path resolution and directory protection for
/// vault-maintenance coordination.
/// </summary>
public sealed class VaultMaintenanceLeasePathResolverTests
{
    /// <summary>
    /// Verifies that the maintenance coordination file is placed beneath
    /// the expected Security coordination directory.
    /// </summary>
    [Fact]
    public void GetPath_WhenVaultRootExists_ReturnsExpectedCoordinationPath()
    {
        // Arrange
        using var vault = new TemporaryVault();

        VaultMaintenanceLeasePathResolver resolver =
            CreateResolver(vault.VaultRoot);

        string expectedPath =
            Path.Combine(
                vault.VaultRoot,
                "Security",
                "Coordination",
                "VaultMaintenance",
                "maintenance.lock");

        // Act
        string actualPath =
            resolver.GetPath();

        // Assert
        Assert.Equal(
            expectedPath,
            actualPath);

        Assert.True(
            Directory.Exists(
                Path.GetDirectoryName(actualPath)));
    }

    /// <summary>
    /// Verifies that a directory-junction alias resolves to the same
    /// maintenance coordination file as the physical vault root.
    /// </summary>
    [Fact]
    public void GetPath_WhenVaultRootIsAccessedThroughJunction_UsesCanonicalVaultPath()
    {
        // Arrange
        using var vault = new TemporaryVault();

        string aliasPath =
            Path.Combine(
                vault.RootDirectory,
                "vault-alias");

        CreateDirectoryJunction(
            aliasPath,
            vault.VaultRoot);

        VaultMaintenanceLeasePathResolver resolver =
            CreateResolver(aliasPath);

        string expectedPath =
            Path.Combine(
                vault.VaultRoot,
                "Security",
                "Coordination",
                "VaultMaintenance",
                "maintenance.lock");

        // Act
        string actualPath =
            resolver.GetPath();

        // Assert
        Assert.Equal(
            expectedPath,
            actualPath);
    }

    /// <summary>
    /// Verifies that a redirected maintenance directory is rejected before
    /// a coordination-file path is returned.
    /// </summary>
    [Fact]
    public void GetPath_WhenMaintenanceDirectoryIsRedirected_ThrowsIOException()
    {
        // Arrange
        using var vault = new TemporaryVault();

        string coordinationDirectory =
            Path.Combine(
                vault.VaultRoot,
                "Security",
                "Coordination");

        Directory.CreateDirectory(
            coordinationDirectory);

        string maintenanceDirectory =
            Path.Combine(
                coordinationDirectory,
                "VaultMaintenance");

        string redirectedDirectory =
            Path.Combine(
                vault.RootDirectory,
                "redirected-maintenance");

        Directory.CreateDirectory(
            redirectedDirectory);

        CreateDirectoryJunction(
            maintenanceDirectory,
            redirectedDirectory);

        VaultMaintenanceLeasePathResolver resolver =
            CreateResolver(vault.VaultRoot);

        // Act
        IOException exception =
            Assert.Throws<IOException>(
                resolver.GetPath);

        // Assert
        Assert.Contains(
            "coordination directory",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that a missing configured vault root is created before the
    /// maintenance coordination path is resolved.
    /// </summary>
    [Fact]
    public void GetPath_WhenVaultRootDoesNotExist_CreatesCoordinationPathUnderCanonicalRoot()
    {
        // Arrange
        using var vault = new TemporaryVault();

        string missingVaultRoot =
            Path.Combine(
                vault.RootDirectory,
                "missing-vault");

        VaultMaintenanceLeasePathResolver resolver =
            CreateResolver(missingVaultRoot);

        Assert.False(
            Directory.Exists(missingVaultRoot));

        // Act
        string actualPath =
            resolver.GetPath();

        // Assert
        Assert.True(
            Directory.Exists(missingVaultRoot));

        string canonicalVaultRoot =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                missingVaultRoot);

        string expectedPath =
            Path.Combine(
                canonicalVaultRoot,
                "Security",
                "Coordination",
                "VaultMaintenance",
                "maintenance.lock");

        Assert.Equal(
            expectedPath,
            actualPath);

        Assert.True(
            Directory.Exists(
                Path.GetDirectoryName(actualPath)!));
    }
    /// <summary>
    /// Creates a path resolver for the supplied vault root.
    /// </summary>
    /// <param name="vaultRoot">
    /// The configured vault root.
    /// </param>
    /// <returns>
    /// A resolver using the production canonical-directory implementation.
    /// </returns>
    private static VaultMaintenanceLeasePathResolver CreateResolver(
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
    /// Creates a Windows directory junction for a path-alias test.
    /// </summary>
    /// <param name="junctionPath">
    /// The new junction path.
    /// </param>
    /// <param name="targetPath">
    /// The existing directory targeted by the junction.
    /// </param>
    private static void CreateDirectoryJunction(
        string junctionPath,
        string targetPath)
    {
        var startInfo =
            new ProcessStartInfo
            {
                FileName = "cmd.exe",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true
            };

        startInfo.ArgumentList.Add("/c");
        startInfo.ArgumentList.Add("mklink");
        startInfo.ArgumentList.Add("/J");
        startInfo.ArgumentList.Add(junctionPath);
        startInfo.ArgumentList.Add(targetPath);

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
                    nameof(VaultMaintenanceLeasePathResolverTests),
                    Guid.NewGuid().ToString("N"));

            VaultRoot =
                Path.Combine(
                    RootDirectory,
                    "vault");

            Directory.CreateDirectory(
                VaultRoot);
        }

        /// <summary>
        /// Removes the test directory and any junction created beneath it.
        /// </summary>
        public void Dispose()
        {
            string aliasPath =
                Path.Combine(
                    RootDirectory,
                    "vault-alias");

            string maintenancePath =
                Path.Combine(
                    VaultRoot,
                    "Security",
                    "Coordination",
                    "VaultMaintenance");

            if (Directory.Exists(aliasPath))
            {
                Directory.Delete(aliasPath);
            }

            if (Directory.Exists(maintenancePath) &&
                (File.GetAttributes(maintenancePath) &
                 FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(maintenancePath);
            }

            if (Directory.Exists(RootDirectory))
            {
                Directory.Delete(
                    RootDirectory,
                    recursive: true);
            }
        }
    }
}
