using DeskVault.Infrastructure.Services;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies plaintext SQLite database format detection behavior.
/// </summary>
public sealed class SqliteDatabaseFormatDetectorTests
{
    /// <summary>
    /// Verifies that the detector recognizes a database file with the standard plaintext SQLite header.
    /// </summary>
    [Fact]
    public async Task IsPlaintextSqliteAsync_WhenDatabaseHasPlaintextHeader_ReturnsTrue()
    {
        string rootDirectory =
            CreateTemporaryDirectory();

        try
        {
            string databasePath =
                Path.Combine(
                    rootDirectory,
                    "DeskVault.db");

            await File.WriteAllBytesAsync(databasePath, "SQLite format 3\0"u8.ToArray(), TestContext.Current.CancellationToken);

            var detector =
                new SqliteDatabaseFormatDetector();

            bool result =
                await detector.IsPlaintextSqliteAsync(databasePath, TestContext.Current.CancellationToken);

            Assert.True(result);
        }
        finally
        {
            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that an encrypted database header is not identified as plaintext SQLite.
    /// </summary>
    [Fact]
    public async Task IsPlaintextSqliteAsync_WhenDatabaseHasEncryptedHeader_ReturnsFalse()
    {
        string rootDirectory =
            CreateTemporaryDirectory();

        try
        {
            string databasePath =
                Path.Combine(
                    rootDirectory,
                    "DeskVault.db");

            byte[] encryptedHeader =
                Convert.FromHexString(
                    "9FF1BF14E94BB43B10544519F71E62E7");

            await File.WriteAllBytesAsync(databasePath, encryptedHeader, TestContext.Current.CancellationToken);

            var detector =
                new SqliteDatabaseFormatDetector();

            bool result =
                await detector.IsPlaintextSqliteAsync(databasePath, TestContext.Current.CancellationToken);

            Assert.False(result);
        }
        finally
        {
            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that the detector returns false when the database file does not exist.
    /// </summary>
    [Fact]
    public async Task IsPlaintextSqliteAsync_WhenDatabaseDoesNotExist_ReturnsFalse()
    {
        string rootDirectory =
            CreateTemporaryDirectory();

        try
        {
            string databasePath =
                Path.Combine(
                    rootDirectory,
                    "DeskVault.db");

            var detector =
                new SqliteDatabaseFormatDetector();

            bool result =
                await detector.IsPlaintextSqliteAsync(databasePath, TestContext.Current.CancellationToken);

            Assert.False(result);
        }
        finally
        {
            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that a file shorter than the SQLite header is not identified as a plaintext database.
    /// </summary>
    [Fact]
    public async Task IsPlaintextSqliteAsync_WhenFileIsTooShort_ReturnsFalse()
    {
        string rootDirectory =
            CreateTemporaryDirectory();

        try
        {
            string databasePath =
                Path.Combine(
                    rootDirectory,
                    "DeskVault.db");

            await File.WriteAllBytesAsync(databasePath, Encoding.ASCII.GetBytes(
                    "SQLite format"), TestContext.Current.CancellationToken);

            var detector =
                new SqliteDatabaseFormatDetector();

            bool result =
                await detector.IsPlaintextSqliteAsync(databasePath, TestContext.Current.CancellationToken);

            Assert.False(result);
        }
        finally
        {
            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that the plaintext SQLite signature remains detectable
    /// while another read/write file handle holds the database file open.
    /// </summary>
    [Fact]
    public async Task IsPlaintextSqliteAsync_WhenDatabaseIsOpenForReadWrite_ReturnsTrue()
    {
        // Arrange
        string rootDirectory =
            CreateTemporaryDirectory();

        try
        {
            string databasePath =
                Path.Combine(
                    rootDirectory,
                    "DeskVault.db");

            await File.WriteAllBytesAsync(
                databasePath,
                "SQLite format 3\0"u8.ToArray(),
                TestContext.Current.CancellationToken);

            await using var activeDatabaseHandle =
                new FileStream(
                    databasePath,
                    FileMode.Open,
                    FileAccess.ReadWrite,
                    FileShare.ReadWrite);

            var detector =
                new SqliteDatabaseFormatDetector();

            // Act
            bool result =
                await detector.IsPlaintextSqliteAsync(
                    databasePath,
                    TestContext.Current.CancellationToken);

            // Assert
            Assert.True(activeDatabaseHandle.CanWrite);
            Assert.True(result);
        }
        finally
        {
            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that the detector honors cancellation before reading the database header.
    /// </summary>
    [Fact]
    public async Task IsPlaintextSqliteAsync_WhenCancelled_ThrowsOperationCanceledException()
    {
        string rootDirectory =
            CreateTemporaryDirectory();

        try
        {
            string databasePath =
                Path.Combine(
                    rootDirectory,
                    "DeskVault.db");

            await File.WriteAllBytesAsync(databasePath, "SQLite format 3\0"u8.ToArray(), TestContext.Current.CancellationToken);

            var detector =
                new SqliteDatabaseFormatDetector();

            using var cancellationTokenSource =
                new CancellationTokenSource();

            cancellationTokenSource.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () =>
                    detector.IsPlaintextSqliteAsync(
                        databasePath,
                        cancellationTokenSource.Token));
        }
        finally
        {
            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Creates a unique temporary directory for an isolated detector test.
    /// </summary>
    private static string CreateTemporaryDirectory()
    {
        string directory =
            Path.Combine(
                Path.GetTempPath(),
                "DeskVaultTests",
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(
            directory);

        return directory;
    }

    /// <summary>
    /// Deletes the specified temporary directory and its contents when it exists.
    /// </summary>
    /// <param name="directory">The temporary directory to remove.</param>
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
