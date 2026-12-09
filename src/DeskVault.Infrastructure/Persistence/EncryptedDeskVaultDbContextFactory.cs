using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Persistence;

/// <summary>
/// Creates Entity Framework database contexts for the encrypted DeskVault
/// SQLite database.
/// </summary>
/// <remarks>
/// Normal context creation uses strict retrieval of the existing canonical
/// database-encryption key. It never provisions or replaces key material.
///
/// An explicit-path overload supports isolated restore-candidate databases
/// using database-key material already recovered by the restore workflow.
/// </remarks>
public sealed class EncryptedDeskVaultDbContextFactory :
    IDbContextFactory<DeskVaultDbContext>
{
    private const string DataSourcePrefix =
        "Data Source=";

    private const string PasswordPrefix =
        ";Password=";

    private const string PoolingSuffix =
        ";Pooling=False";

    private readonly DeskVaultDataPaths _dataPaths;

    private readonly IDatabaseEncryptionKeyService
        _databaseEncryptionKeyService;

    /// <summary>
    /// Initializes the encrypted database context factory.
    /// </summary>
    /// <param name="dataPaths">
    /// The configured DeskVault database paths.
    /// </param>
    /// <param name="databaseEncryptionKeyService">
    /// The strict database-encryption key retrieval capability used when
    /// opening the canonical database.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// A supplied dependency is null.
    /// </exception>
    public EncryptedDeskVaultDbContextFactory(
        DeskVaultDataPaths dataPaths,
        IDatabaseEncryptionKeyService databaseEncryptionKeyService)
    {
        ArgumentNullException.ThrowIfNull(dataPaths);
        ArgumentNullException.ThrowIfNull(databaseEncryptionKeyService);

        _dataPaths = dataPaths;
        _databaseEncryptionKeyService = databaseEncryptionKeyService;
    }

    /// <summary>
    /// Creates a context for the configured canonical encrypted database.
    /// </summary>
    /// <returns>
    /// A context configured to access the canonical encrypted database.
    /// </returns>
    /// <exception cref="UnauthorizedAccessException">
    /// The strict database-key retrieval capability denies access.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Database-key retrieval fails or the context cannot be configured.
    /// </exception>
    /// <remarks>
    /// The retrieved database-key buffer is owned by this method and is
    /// cleared after the context has been configured, including when
    /// context creation fails.
    /// </remarks>
    public DeskVaultDbContext CreateDbContext()
    {
        EncryptionKeyMaterial databaseKeyMaterial =
            _databaseEncryptionKeyService
                .GetKeyAsync()
                .GetAwaiter()
                .GetResult();

        byte[] databaseKey =
            databaseKeyMaterial.KeyBytes;

        try
        {
            return CreateDbContext(databaseKey);
        }
        finally
        {
            // The connection has its own encoded password representation.
            // Clear the retrieved key buffer after configuring the context.
            CryptographicOperations.ZeroMemory(
                databaseKey);
        }
    }

    /// <summary>
    /// Asynchronously creates a context for the configured canonical
    /// encrypted database.
    /// </summary>
    /// <param name="cancellationToken">
    /// The token used to cancel database-key retrieval before context creation.
    /// </param>
    /// <returns>
    /// A task containing the context configured for the canonical
    /// encrypted database.
    /// </returns>
    /// <exception cref="OperationCanceledException">
    /// Database-key retrieval or context creation is cancelled.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// The strict database-key retrieval capability denies access.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Database-key retrieval fails or the context cannot be configured.
    /// </exception>
    /// <remarks>
    /// The retrieved database-key buffer is owned by this method and is
    /// cleared after the context has been configured, including when
    /// context creation fails.
    /// </remarks>
    public async Task<DeskVaultDbContext> CreateDbContextAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        EncryptionKeyMaterial databaseKeyMaterial =
            await _databaseEncryptionKeyService.GetKeyAsync(
                cancellationToken);

        byte[] databaseKey =
            databaseKeyMaterial.KeyBytes;

        try
        {
            return CreateDbContext(databaseKey);
        }
        finally
        {
            // Keep key-buffer cleanup consistent with synchronous creation.
            CryptographicOperations.ZeroMemory(
                databaseKey);
        }
    }

    /// <summary>
    /// Creates a context for an explicitly supplied encrypted database
    /// using database-key material already available to the caller.
    /// </summary>
    /// <param name="databasePath">
    /// The path of the existing encrypted database to open.
    /// </param>
    /// <param name="databaseKey">
    /// The database-encryption key used by the supplied database.
    /// The caller retains ownership of this buffer.
    /// </param>
    /// <returns>
    /// A context configured for the explicitly supplied encrypted database.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The database path is missing or the supplied key has an invalid size.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The supplied database-key buffer is null.
    /// </exception>
    /// <remarks>
    /// This overload does not retrieve, provision, replace, or rotate
    /// canonical key material. It does not clear the supplied key buffer.
    /// The caller remains responsible for clearing that buffer after its
    /// complete operation.
    ///
    /// The method configures a context but does not perform database
    /// initialization, schema migration, candidate validation, or promotion.
    /// Those responsibilities remain with their respective Infrastructure
    /// workflows.
    /// </remarks>
    public static DeskVaultDbContext CreateDbContext(
        string databasePath,
        byte[] databaseKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            databasePath);

        ArgumentNullException.ThrowIfNull(
            databaseKey);

        if (databaseKey.Length != EncryptionKeyMaterial.KeySizeBytes)
        {
            throw new ArgumentException(
                "The supplied database encryption key has an invalid size.",
                nameof(databaseKey));
        }

        string fullDatabasePath =
            Path.GetFullPath(databasePath);

        var optionsBuilder =
            new DbContextOptionsBuilder<DeskVaultDbContext>();

        optionsBuilder.UseSqlite(
            CreateConnectionString(
                databaseKey,
                fullDatabasePath));

        return new DeskVaultDbContext(
            optionsBuilder.Options);
    }

    /// <summary>
    /// Creates a context for the configured canonical database using
    /// the supplied database-key buffer.
    /// </summary>
    /// <param name="databaseKey">
    /// The canonical database-encryption key buffer.
    /// </param>
    /// <returns>
    /// A context configured for the canonical encrypted database.
    /// </returns>
    private DeskVaultDbContext CreateDbContext(
        byte[] databaseKey)
    {
        return CreateDbContext(
            _dataPaths.DatabasePath,
            databaseKey);
    }

    /// <summary>
    /// Builds the SQLite connection string using the supplied database key.
    /// </summary>
    /// <param name="databaseKey">
    /// The database-encryption key used to construct the SQLite password.
    /// </param>
    /// <param name="databasePath">
    /// The absolute database file path.
    /// </param>
    /// <returns>
    /// The SQLite connection string configured for the encrypted database.
    /// </returns>
    /// <remarks>
    /// The key is Base64-encoded directly into the destination string buffer
    /// to avoid creating an additional intermediate Base64 string.
    /// Connection pooling remains disabled so database connections do not
    /// retain pooled state beyond the context lifecycle.
    /// </remarks>
    private static string CreateConnectionString(
        byte[] databaseKey,
        string databasePath)
    {
        int encodedPasswordLength =
            checked(((databaseKey.Length + 2) / 3) * 4);

        int connectionStringLength =
            checked(
                DataSourcePrefix.Length +
                databasePath.Length +
                PasswordPrefix.Length +
                encodedPasswordLength +
                PoolingSuffix.Length);

        return string.Create(
            connectionStringLength,
            (
                DatabaseKey: databaseKey,
                DatabasePath: databasePath,
                EncodedPasswordLength: encodedPasswordLength
            ),
            static (destination, state) =>
            {
                int offset = 0;

                DataSourcePrefix.AsSpan().CopyTo(
                    destination[offset..]);

                offset += DataSourcePrefix.Length;

                state.DatabasePath.AsSpan().CopyTo(
                    destination[offset..]);

                offset += state.DatabasePath.Length;

                PasswordPrefix.AsSpan().CopyTo(
                    destination[offset..]);

                offset += PasswordPrefix.Length;

                // Encode directly into the connection-string destination
                // rather than allocating another password string.
                bool encoded = Convert.TryToBase64Chars(
                    state.DatabaseKey,
                    destination.Slice(
                        offset,
                        state.EncodedPasswordLength),
                    out int charactersWritten);

                if (!encoded ||
                    charactersWritten != state.EncodedPasswordLength)
                {
                    throw new InvalidOperationException(
                        "Could not encode the database encryption key.");
                }

                offset += charactersWritten;

                PoolingSuffix.AsSpan().CopyTo(
                    destination[offset..]);
            });
    }
}
