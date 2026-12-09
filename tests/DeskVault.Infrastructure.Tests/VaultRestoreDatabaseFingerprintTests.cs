using DeskVault.Infrastructure.Restore;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies stable fingerprinting and filesystem boundary validation
/// for encrypted DeskVault database files.
/// </summary>
public sealed class VaultRestoreDatabaseFingerprintTests
{
    /// <summary>
    /// Verifies that a regular database file produces its expected SHA-256
    /// fingerprint.
    /// </summary>
    [Fact]
    public async Task ComputeSha256Async_WhenDatabaseIsValid_ReturnsExpectedFingerprint()
    {
        // Arrange
        using var fixture = new FingerprintTestFixture();

        byte[] contents =
        [
            0x44, 0x56, 0x4C, 0x54,
            0x10, 0x20, 0x30, 0x40,
            0x50, 0x60, 0x70, 0x80
        ];

        await File.WriteAllBytesAsync(
            fixture.DatabasePath,
            contents,
            TestContext.Current.CancellationToken);

        string expectedFingerprint =
            Convert.ToHexString(
                SHA256.HashData(contents));

        // Act
        string actualFingerprint =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                fixture.DatabasePath,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            expectedFingerprint,
            actualFingerprint);

        Assert.True(
            VaultRestoreDatabaseFingerprint.IsValidSha256(
                actualFingerprint));
    }

    /// <summary>
    /// Verifies that a missing database cannot be fingerprinted.
    /// </summary>
    [Fact]
    public async Task ComputeSha256Async_WhenDatabaseIsMissing_ThrowsFileNotFoundException()
    {
        // Arrange
        using var fixture = new FingerprintTestFixture();

        // Act
        Task operation =
            VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                fixture.DatabasePath,
                TestContext.Current.CancellationToken);

        // Assert
        await Assert.ThrowsAsync<FileNotFoundException>(
            () => operation);
    }

    /// <summary>
    /// Verifies that an empty database file is rejected.
    /// </summary>
    [Fact]
    public async Task ComputeSha256Async_WhenDatabaseIsEmpty_ThrowsInvalidDataException()
    {
        // Arrange
        using var fixture = new FingerprintTestFixture();

        await File.WriteAllBytesAsync(
            fixture.DatabasePath,
            [],
            TestContext.Current.CancellationToken);

        // Act
        Task operation =
            VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                fixture.DatabasePath,
                TestContext.Current.CancellationToken);

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => operation);
    }

    /// <summary>
    /// Verifies that a directory cannot be used as a database file.
    /// </summary>
    [Fact]
    public async Task ComputeSha256Async_WhenPathIsDirectory_ThrowsInvalidDataException()
    {
        // Arrange
        using var fixture = new FingerprintTestFixture();

        string directoryPath =
            Path.Combine(
                fixture.RootDirectory,
                "DatabaseDirectory");

        Directory.CreateDirectory(
            directoryPath);

        // Act
        Task operation =
            VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                directoryPath,
                TestContext.Current.CancellationToken);

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => operation);
    }

    /// <summary>
    /// Verifies that each SQLite sidecar prevents database fingerprinting.
    /// </summary>
    [Theory]
    [InlineData("-wal")]
    [InlineData("-shm")]
    [InlineData("-journal")]
    public async Task ComputeSha256Async_WhenSqliteSidecarExists_ThrowsInvalidDataException(
        string sidecarSuffix)
    {
        // Arrange
        using var fixture = new FingerprintTestFixture();

        await File.WriteAllBytesAsync(
            fixture.DatabasePath,
            [0x01, 0x02, 0x03, 0x04],
            TestContext.Current.CancellationToken);

        await File.WriteAllBytesAsync(
            fixture.DatabasePath + sidecarSuffix,
            [0x10, 0x20],
            TestContext.Current.CancellationToken);

        // Act
        Task operation =
            VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                fixture.DatabasePath,
                TestContext.Current.CancellationToken);

        // Assert
        await Assert.ThrowsAsync<InvalidDataException>(
            () => operation);
    }

    /// <summary>
    /// Verifies that a pre-cancelled operation does not begin fingerprinting.
    /// </summary>
    [Fact]
    public async Task ComputeSha256Async_WhenCancellationIsRequested_ThrowsOperationCanceledException()
    {
        // Arrange
        using var fixture = new FingerprintTestFixture();

        await File.WriteAllBytesAsync(
            fixture.DatabasePath,
            [0x01, 0x02, 0x03, 0x04],
            TestContext.Current.CancellationToken);

        using var cancellationSource =
            new CancellationTokenSource();

        await cancellationSource.CancelAsync();

        // Act
        Task operation =
            VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                fixture.DatabasePath,
                cancellationSource.Token);

        // Assert
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => operation);
    }

    /// <summary>
    /// Verifies that malformed SHA-256 fingerprint strings are rejected.
    /// </summary>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ABC")]
    [InlineData("not-a-digest")]
    [InlineData("GGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGG")]
    public void IsValidSha256_WhenFingerprintIsInvalid_ReturnsFalse(
        string? fingerprint)
    {
        // Act
        bool result =
            VaultRestoreDatabaseFingerprint.IsValidSha256(
                fingerprint);

        // Assert
        Assert.False(result);
    }

    /// <summary>
    /// Verifies that a valid hexadecimal SHA-256 representation is accepted.
    /// </summary>
    [Fact]
    public void IsValidSha256_WhenFingerprintIsValid_ReturnsTrue()
    {
        // Arrange
        string fingerprint =
            new('A', 64);

        // Act
        bool result =
            VaultRestoreDatabaseFingerprint.IsValidSha256(
                fingerprint);

        // Assert
        Assert.True(result);
    }

    private sealed class FingerprintTestFixture : IDisposable
    {
        public FingerprintTestFixture()
        {
            RootDirectory =
                Directory.CreateTempSubdirectory(
                    "DeskVault-Restore-Fingerprint-").FullName;

            DatabasePath =
                Path.Combine(
                    RootDirectory,
                    "DeskVault.db");
        }

        public string RootDirectory { get; }

        public string DatabasePath { get; }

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
