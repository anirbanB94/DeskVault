namespace DeskVault.Infrastructure.Services;

/// <summary>
/// Detects whether a database file begins with the standard plaintext SQLite header.
/// </summary>
public sealed class SqliteDatabaseFormatDetector :
    IDatabaseFormatDetector
{
    /// <summary>
    /// Contains the canonical SQLite header used to identify plaintext database files.
    /// </summary>
    private static readonly byte[] PlaintextSqliteHeader =
        "SQLite format 3\0"u8.ToArray();

    /// <summary>
    /// Determines whether the specified database file contains the standard plaintext SQLite header.
    /// </summary>
    /// <param name="databasePath">The path to the database file to inspect.</param>
    /// <param name="cancellationToken">A token used to cancel the asynchronous read.</param>
    /// <returns>
    /// <see langword="true"/> when the file contains the complete plaintext SQLite header;
    /// otherwise, <see langword="false"/>.
    /// </returns>
    /// <remarks>
    /// The detector reads only the header bytes and does not modify the database file.
    /// </remarks>
    public async Task<bool> IsPlaintextSqliteAsync(
        string databasePath,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        if (!File.Exists(databasePath))
        {
            return false;
        }

        byte[] header =
            new byte[PlaintextSqliteHeader.Length];

        await using var stream =
            new FileStream(
                databasePath,
                FileMode.Open,
                FileAccess.Read,
                // The canonical database may already be open by SQLite with write access.
                // Permit compatible shared access while inspecting its immutable format signature.
                FileShare.ReadWrite,
                bufferSize: PlaintextSqliteHeader.Length,
                useAsync: true);

        int bytesRead =
            await stream.ReadAsync(
                header,
                cancellationToken);

        if (bytesRead != PlaintextSqliteHeader.Length)
        {
            return false;
        }

        return header.AsSpan()
            .SequenceEqual(
                PlaintextSqliteHeader);
    }
}
