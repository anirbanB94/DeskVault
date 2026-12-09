using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Persistence;

/// <summary>
/// Applies the supported database schema migrations and existing-vault
/// backfills to an isolated encrypted restore candidate.
/// </summary>
/// <remarks>
/// This initializer operates only on an already-staged encrypted database.
/// It uses the database key recovered for that candidate and never retrieves
/// or provisions canonical vault keys.
///
/// The existing EF Core migrations and backfill implementations remain
/// authoritative. This service deliberately does not perform plaintext
/// database migration, canonical migration-sidecar cleanup, or canonical
/// initialization coordination.
///
/// Candidate staging must be isolated by the restore workflow. This service
/// does not promote the candidate or make it authoritative.
/// </remarks>
public sealed class CandidateVaultDatabaseInitializer
{
    private readonly DeskVaultDataPaths _dataPaths;

    private readonly EncryptedDeskVaultDbContextFactory
        _dbContextFactory;

    private readonly IDatabaseFormatDetector _databaseFormatDetector;

    /// <summary>
    /// Initializes the candidate database initializer.
    /// </summary>
    /// <param name="dataPaths">
    /// The configured canonical vault paths used to prevent the candidate
    /// operation from targeting the active database.
    /// </param>
    /// <param name="dbContextFactory">
    /// The encrypted context factory capable of opening an explicit
    /// database path with caller-supplied key material.
    /// </param>
    /// <param name="databaseFormatDetector">
    /// The detector used to reject plaintext SQLite candidates.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// A supplied dependency is null.
    /// </exception>
    public CandidateVaultDatabaseInitializer(
        DeskVaultDataPaths dataPaths,
        EncryptedDeskVaultDbContextFactory dbContextFactory,
        IDatabaseFormatDetector databaseFormatDetector)
    {
        ArgumentNullException.ThrowIfNull(dataPaths);
        ArgumentNullException.ThrowIfNull(dbContextFactory);
        ArgumentNullException.ThrowIfNull(databaseFormatDetector);

        _dataPaths = dataPaths;
        _dbContextFactory = dbContextFactory;
        _databaseFormatDetector = databaseFormatDetector;
    }

    /// <summary>
    /// Applies the current EF Core migrations and existing-vault backfills
    /// to the supplied encrypted candidate database.
    /// </summary>
    /// <param name="candidateDatabasePath">
    /// The existing encrypted database file within the isolated restore
    /// candidate.
    /// </param>
    /// <param name="recoveredDatabaseKey">
    /// The database-key buffer recovered for this candidate. The caller
    /// retains ownership and remains responsible for clearing it.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel migration and backfill work at supported
    /// operation boundaries.
    /// </param>
    /// <returns>
    /// A task representing candidate database initialization.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The candidate path is missing, resolves to the canonical database,
    /// or the supplied key has an invalid size.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// The recovered database-key buffer is null.
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// The staged candidate database does not exist.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The candidate is plaintext SQLite or its database file is redirected
    /// through a reparse point.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// The recovered database key has an invalid size.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Cancellation prevents initialization from completing.
    /// </exception>
    public async Task InitializeAsync(
        string candidateDatabasePath,
        byte[] recoveredDatabaseKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            candidateDatabasePath);

        ArgumentNullException.ThrowIfNull(
            recoveredDatabaseKey);

        if (recoveredDatabaseKey.Length !=
            EncryptionKeyMaterial.KeySizeBytes)
        {
            throw new CryptographicException(
                "The recovered database key has an invalid size.");
        }

        cancellationToken.ThrowIfCancellationRequested();

        string fullCandidateDatabasePath =
            Path.GetFullPath(
                candidateDatabasePath);

        string candidateDatabaseIdentity =
            ResolvePhysicalDatabasePath(
                fullCandidateDatabasePath);

        string canonicalDatabaseIdentity =
            ResolvePhysicalDatabasePath(
                _dataPaths.DatabasePath);

        if (string.Equals(
                candidateDatabaseIdentity,
                canonicalDatabaseIdentity,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "Candidate database initialization cannot target the canonical vault database.",
                nameof(candidateDatabasePath));
        }

        if (!File.Exists(
                fullCandidateDatabasePath))
        {
            throw new FileNotFoundException(
                "The staged candidate database does not exist.",
                fullCandidateDatabasePath);
        }

        FileAttributes candidateAttributes =
            File.GetAttributes(
                fullCandidateDatabasePath);

        if ((candidateAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The staged candidate database must not be a redirected filesystem entry.");
        }

        bool isPlaintextDatabase =
            await _databaseFormatDetector.IsPlaintextSqliteAsync(
                fullCandidateDatabasePath,
                cancellationToken);

        if (isPlaintextDatabase)
        {
            throw new InvalidDataException(
                "The staged candidate database must already use the supported encrypted SQLite format.");
        }

        // Keep an owned key copy for the multiple contexts used by migration,
        // backfills, and post-initialization verification. The temporary
        // factory clears this copy when the candidate operation exits.
        using var candidateContextFactory =
            new CandidateDatabaseContextFactory(
                _dbContextFactory,
                fullCandidateDatabasePath,
                recoveredDatabaseKey);

        // Reuse the existing backfill algorithms against the candidate
        // context factory rather than the canonical database factory.
        var documentChunkIdentityBackfill =
            new DocumentChunkIdentityBackfill(
                candidateContextFactory);

        var documentLifecycleStateBackfill =
            new DocumentLifecycleStateBackfill(
                candidateContextFactory);

        await using (DeskVaultDbContext migrationContext =
            await candidateContextFactory.CreateDbContextAsync(
                cancellationToken))
        {
            await migrationContext.Database.MigrateAsync(
                cancellationToken);
        }

        await documentChunkIdentityBackfill.BackfillAsync(
            cancellationToken);

        await documentLifecycleStateBackfill.BackfillAsync(
            cancellationToken);

        await using var verificationContext =
            await candidateContextFactory.CreateDbContextAsync(
                cancellationToken);

        bool canConnect =
            await verificationContext.Database.CanConnectAsync(
                cancellationToken);

        if (!canConnect)
        {
            throw new InvalidOperationException(
                "The staged candidate database could not be opened after initialization.");
        }

        IEnumerable<string> pendingMigrations =
            await verificationContext.Database.GetPendingMigrationsAsync(
                cancellationToken);

        if (pendingMigrations.Any())
        {
            throw new InvalidOperationException(
                "The staged candidate database still has pending schema migrations.");
        }
    }

    /// <summary>
    /// Resolves a database path using the physical identity of its existing
    /// parent directory where that directory is available.
    /// </summary>
    /// <param name="databasePath">
    /// The database file path to normalize.
    /// </param>
    /// <returns>
    /// The normalized database path using its resolved physical parent.
    /// </returns>
    private static string ResolvePhysicalDatabasePath(
        string databasePath)
    {
        string fullDatabasePath =
            Path.GetFullPath(databasePath);

        string parentDirectory =
            Path.GetDirectoryName(
                fullDatabasePath) ??
            throw new ArgumentException(
                "The database path does not identify a file beneath a directory.",
                nameof(databasePath));

        string physicalParentDirectory =
            Directory.Exists(parentDirectory)
                ? CanonicalVaultDirectoryResolver.ResolveDirectory(
                    parentDirectory)
                : Path.GetFullPath(parentDirectory);

        return Path.Combine(
            physicalParentDirectory,
            Path.GetFileName(fullDatabasePath));
    }

    /// <summary>
    /// Provides candidate-specific database contexts using an owned copy
    /// of the recovered database key.
    /// </summary>
    /// <remarks>
    /// The key copy is retained only for the lifetime of candidate
    /// initialization and is cleared on disposal. Context creation never
    /// invokes the canonical database-key retrieval service.
    /// </remarks>
    private sealed class CandidateDatabaseContextFactory :
        IDbContextFactory<DeskVaultDbContext>,
        IDisposable
    {
        private readonly EncryptedDeskVaultDbContextFactory _contextFactory;

        private readonly string _databasePath;

        private byte[]? _databaseKey;

        /// <summary>
        /// Initializes a candidate-specific context factory.
        /// </summary>
        /// <param name="contextFactory">
        /// The shared encrypted context factory.
        /// </param>
        /// <param name="databasePath">
        /// The staged candidate database path.
        /// </param>
        /// <param name="databaseKey">
        /// The recovered candidate database key to copy.
        /// </param>
        public CandidateDatabaseContextFactory(
            EncryptedDeskVaultDbContextFactory contextFactory,
            string databasePath,
            byte[] databaseKey)
        {
            ArgumentNullException.ThrowIfNull(contextFactory);
            ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
            ArgumentNullException.ThrowIfNull(databaseKey);

            _contextFactory = contextFactory;
            _databasePath = databasePath;
            _databaseKey = [.. databaseKey];
        }

        /// <summary>
        /// Creates a context for the staged candidate database.
        /// </summary>
        /// <returns>
        /// A context configured with the candidate database path and key.
        /// </returns>
        /// <exception cref="ObjectDisposedException">
        /// The candidate context factory has already been disposed.
        /// </exception>
        public DeskVaultDbContext CreateDbContext()
        {
            byte[] databaseKey =
                Volatile.Read(
                    ref _databaseKey) ??
                throw new ObjectDisposedException(
                    nameof(CandidateDatabaseContextFactory));

            return EncryptedDeskVaultDbContextFactory.CreateDbContext(
                _databasePath,
                databaseKey);
        }

        /// <summary>
        /// Asynchronously creates a context for the staged candidate database.
        /// </summary>
        /// <param name="cancellationToken">
        /// The token used to cancel context creation before it begins.
        /// </param>
        /// <returns>
        /// The candidate database context.
        /// </returns>
        /// <exception cref="OperationCanceledException">
        /// The supplied token has already been cancelled.
        /// </exception>
        public Task<DeskVaultDbContext> CreateDbContextAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(
                CreateDbContext());
        }

        /// <summary>
        /// Clears the owned candidate database-key copy.
        /// </summary>
        public void Dispose()
        {
            byte[]? databaseKey =
                Interlocked.Exchange(
                    ref _databaseKey,
                    null);

            if (databaseKey is not null)
            {
                CryptographicOperations.ZeroMemory(
                    databaseKey);
            }
        }
    }
}
