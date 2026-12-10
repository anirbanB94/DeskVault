using DeskVault.Infrastructure.Services;
using SQLitePCL;
using System.Collections.ObjectModel;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Persistence;

/// <summary>
/// Creates encrypted, consistent snapshots of the configured
/// DeskVault SQLite database.
/// </summary>
/// <remarks>
/// The service uses the existing SQLite3MC provider and strictly
/// retrieves the existing database-encryption key.
///
/// Database contents are copied using SQLite's incremental online
/// backup API. The completed snapshot is integrity-checked and each
/// document identity and persisted plaintext-content digest are read
/// together directly from that snapshot.
///
/// The caller owns the returned document inventory. This service
/// does not capture document artifacts or publish completed backups.
/// </remarks>
public sealed class EncryptedSqliteDatabaseSnapshotService
{
    private const int BackupPagesPerStep = 128;

    private static readonly TimeSpan BackupYieldDelay =
        TimeSpan.FromMilliseconds(1);

    private static readonly TimeSpan BackupBusyRetryDelay =
        TimeSpan.FromMilliseconds(25);

    private static ReadOnlySpan<byte> PlaintextSqliteHeader =>
        "SQLite format 3\0"u8;

    private readonly DeskVaultDataPaths _dataPaths;

    private readonly IDatabaseEncryptionKeyService
        _databaseEncryptionKeyService;

    /// <summary>
    /// Initializes the encrypted database snapshot service.
    /// </summary>
    /// <param name="dataPaths">
    /// The configured DeskVault data paths.
    /// </param>
    /// <param name="databaseEncryptionKeyService">
    /// The strict database-encryption key retrieval capability.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when either dependency is null.
    /// </exception>
    public EncryptedSqliteDatabaseSnapshotService(
        DeskVaultDataPaths dataPaths,
        IDatabaseEncryptionKeyService databaseEncryptionKeyService)
    {
        ArgumentNullException.ThrowIfNull(dataPaths);
        ArgumentNullException.ThrowIfNull(databaseEncryptionKeyService);

        _dataPaths = dataPaths;
        _databaseEncryptionKeyService =
            databaseEncryptionKeyService;
    }

    /// <summary>
    /// Creates an encrypted database snapshot and reads each document
    /// identity with its persisted plaintext-content digest from that snapshot.
    /// </summary>
    /// <param name="snapshotDatabasePath">
    /// The new database file path reserved for the snapshot.
    /// Its parent directory must already exist.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to cancel snapshot creation at supported
    /// operation boundaries.
    /// </param>
    /// <returns>
    /// The document identities and their persisted SHA-256 content digests
    /// read from the completed snapshot, in deterministic database order.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// Thrown when the snapshot destination is invalid or refers
    /// to the active database.
    /// </exception>
    /// <exception cref="FileNotFoundException">
    /// Thrown when the configured source database does not exist.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the source database or completed snapshot is
    /// invalid, corrupt, or cannot be read with the retrieved key.
    /// </exception>
    /// <exception cref="IOException">
    /// Thrown when a required database or filesystem operation fails.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Thrown when cancellation prevents snapshot completion.
    /// </exception>
    public async Task<IReadOnlyList<EncryptedSqliteDocumentSnapshot>> CreateSnapshotAsync(
        string snapshotDatabasePath,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            snapshotDatabasePath);

        cancellationToken.ThrowIfCancellationRequested();

        string sourceDatabasePath =
            Path.GetFullPath(
                _dataPaths.DatabasePath);

        string destinationDatabasePath =
            Path.GetFullPath(
                snapshotDatabasePath);

        ValidateSourceDatabase(
            sourceDatabasePath);

        ValidateSnapshotDestination(
            sourceDatabasePath,
            destinationDatabasePath);

        cancellationToken.ThrowIfCancellationRequested();

        EncryptionKeyMaterial databaseKeyMaterial =
            await _databaseEncryptionKeyService.GetKeyAsync(
                cancellationToken).ConfigureAwait(false);

        byte[] databaseKey =
            databaseKeyMaterial.KeyBytes;

        byte[]? passwordBytes = null;
        bool snapshotCreated = false;

        try
        {
            passwordBytes =
                CreateDatabasePasswordBytes(
                    databaseKey);

            cancellationToken.ThrowIfCancellationRequested();

            // CreateNew reserves the destination without overwriting
            // an existing file or completed backup.
            try
            {
                using (var reservation = new FileStream(
                           destinationDatabasePath,
                           FileMode.CreateNew,
                           FileAccess.ReadWrite,
                           FileShare.None))
                {
                    // Set ownership before disposal so cleanup also covers
                    // a failure while closing the reservation handle.
                    snapshotCreated = true;
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                AttachSnapshotDiagnostics(
                    exception,
                    "destination.reserve");

                throw;
            }

            IReadOnlyList<EncryptedSqliteDocumentSnapshot> documentSnapshots =
                await CreateSnapshotCoreAsync(
                    sourceDatabasePath,
                    destinationDatabasePath,
                    passwordBytes,
                    cancellationToken).ConfigureAwait(false);

            VerifyEncryptedDatabaseHeader(
                destinationDatabasePath);

            return documentSnapshots;
        }
        catch
        {
            // Only remove files belonging to the destination created
            // by this operation. A pre-existing destination is preserved.
            if (snapshotCreated)
            {
                DeleteCreatedSnapshotArtifacts(
                    destinationDatabasePath);
            }

            throw;
        }
        finally
        {
            if (passwordBytes is not null)
            {
                CryptographicOperations.ZeroMemory(
                    passwordBytes);
            }

            CryptographicOperations.ZeroMemory(
                databaseKey);
        }
    }

    /// <summary>
    /// Creates a Base64-encoded database password buffer without
    /// retaining an immutable plaintext password string.
    /// </summary>
    private static byte[] CreateDatabasePasswordBytes(
        byte[] databaseKey)
    {
        int characterCount =
            checked(((databaseKey.Length + 2) / 3) * 4);

        char[] passwordCharacters =
            new char[characterCount];

        try
        {
            int charactersWritten =
                Convert.ToBase64CharArray(
                    databaseKey,
                    0,
                    databaseKey.Length,
                    passwordCharacters,
                    0);

            if (charactersWritten != characterCount)
            {
                throw new CryptographicException(
                    "The database encryption key could not be encoded.");
            }

            return Encoding.UTF8.GetBytes(
                passwordCharacters);
        }
        finally
        {
            // Clear the temporary encoded password characters.
            Array.Clear(
                passwordCharacters,
                0,
                passwordCharacters.Length);
        }
    }

    /// <summary>
    /// Validates the active database and any existing SQLite sidecars.
    /// </summary>
    private static void ValidateSourceDatabase(
        string sourceDatabasePath)
    {
        if (!File.Exists(sourceDatabasePath))
        {
            throw new FileNotFoundException(
                "The configured DeskVault database was not found.");
        }

        ValidateRegularFile(
            sourceDatabasePath,
            "The configured DeskVault database is not a supported regular file.");

        ValidateRegularFileIfPresent(
            sourceDatabasePath + "-wal");

        ValidateRegularFileIfPresent(
            sourceDatabasePath + "-shm");

        ValidateRegularFileIfPresent(
            sourceDatabasePath + "-journal");
    }

    /// <summary>
    /// Validates that an existing path identifies a regular file.
    /// </summary>
    private static void ValidateRegularFile(
        string path,
        string failureMessage)
    {
        FileAttributes attributes =
            File.GetAttributes(path);

        if ((attributes & FileAttributes.Directory) != 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                failureMessage);
        }
    }

    /// <summary>
    /// Validates a SQLite sidecar when it exists.
    /// </summary>
    private static void ValidateRegularFileIfPresent(
        string path)
    {
        FileAttributes? attributes =
            TryGetAttributes(path);

        if (attributes is null)
        {
            return;
        }

        if ((attributes.Value & FileAttributes.Directory) != 0 ||
            (attributes.Value & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "The configured database contains an unsupported auxiliary file.");
        }
    }

    /// <summary>
    /// Validates the destination path without modifying it.
    /// </summary>
    private static void ValidateSnapshotDestination(
        string sourceDatabasePath,
        string destinationDatabasePath)
    {
        if (string.Equals(
                sourceDatabasePath,
                destinationDatabasePath,
                StringComparison.OrdinalIgnoreCase))
        {
            throw new ArgumentException(
                "The snapshot destination must differ from the active database.",
                nameof(destinationDatabasePath));
        }

        string? destinationDirectory =
            Path.GetDirectoryName(
                destinationDatabasePath);

        if (string.IsNullOrWhiteSpace(destinationDirectory) ||
            !Directory.Exists(destinationDirectory))
        {
            throw new DirectoryNotFoundException(
                "The snapshot destination directory does not exist.");
        }

        FileAttributes directoryAttributes =
            File.GetAttributes(destinationDirectory);

        if ((directoryAttributes & FileAttributes.Directory) == 0 ||
            (directoryAttributes & FileAttributes.ReparsePoint) != 0)
        {
            throw AttachSnapshotDiagnostics(
                new IOException(
                    "The snapshot destination directory is not supported."),
                "destination.validate-directory");
        }

        EnsurePathDoesNotExist(
            destinationDatabasePath);

        EnsurePathDoesNotExist(
            destinationDatabasePath + "-wal");

        EnsurePathDoesNotExist(
            destinationDatabasePath + "-shm");

        EnsurePathDoesNotExist(
            destinationDatabasePath + "-journal");
    }

    /// <summary>
    /// Ensures that a destination path does not already exist.
    /// </summary>
    private static void EnsurePathDoesNotExist(
        string path)
    {
        if (TryGetAttributes(path) is not null)
        {
            throw AttachSnapshotDiagnostics(
                new IOException(
                    "The snapshot destination already exists."),
                "destination.already-exists");
        }
    }

    /// <summary>
    /// Returns filesystem attributes when a path exists.
    /// </summary>
    private static FileAttributes? TryGetAttributes(
        string path)
    {
        try
        {
            return File.GetAttributes(path);
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    /// <summary>
    /// Copies the active encrypted database into the destination
    /// using SQLite's incremental online backup API.
    /// </summary>
    private static async Task<IReadOnlyList<EncryptedSqliteDocumentSnapshot>> CreateSnapshotCoreAsync(
        string sourceDatabasePath,
        string destinationDatabasePath,
        byte[] passwordBytes,
        CancellationToken cancellationToken)
    {
        SqliteProviderBootstrap.EnsureInitialized();

        sqlite3? sourceDatabase = null;
        sqlite3? destinationDatabase = null;
        sqlite3_backup? backup = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            sourceDatabase =
                OpenDatabase(
                    sourceDatabasePath,
                    isSource: true);

            destinationDatabase =
                OpenDatabase(
                    destinationDatabasePath,
                    isSource: false);

            ApplyDatabaseKey(
                sourceDatabase,
                passwordBytes,
                isSource: true);

            ApplyDatabaseKey(
                destinationDatabase,
                passwordBytes,
                isSource: false);

            // sqlite3_key may defer key validation until the first
            // operation that reads database content.
            _ = ExecuteScalarInt(
                sourceDatabase,
                "PRAGMA schema_version;",
                isSource: true,
                "The active encrypted database could not be read.",
                snapshotOperation: "database.schema-query");

            cancellationToken.ThrowIfCancellationRequested();

            backup =
                raw.sqlite3_backup_init(
                    destinationDatabase,
                    "main",
                    sourceDatabase,
                    "main");

            if (backup is null || backup.IsInvalid)
            {
                backup = null;

                int resultCode =
                    raw.sqlite3_errcode(
                        destinationDatabase);

                if (resultCode == raw.SQLITE_OK)
                {
                    resultCode = raw.SQLITE_ERROR;
                }

                throw CreateSqliteException(
                    destinationDatabase,
                    resultCode,
                    isSource: false,
                    "The encrypted database snapshot could not be initialized.",
                    snapshotOperation: "backup.initialize");
            }

            await ExecuteIncrementalBackupAsync(
                backup,
                destinationDatabase,
                cancellationToken).ConfigureAwait(false);

            // sqlite3_backup_finish consumes and invalidates the
            // SQLitePCLRaw SafeHandle even when it reports an error.
            sqlite3_backup completedBackup = backup;
            backup = null;

            int finishResult =
                raw.sqlite3_backup_finish(
                    completedBackup);

            if (finishResult != raw.SQLITE_OK)
            {
                throw CreateSqliteException(
                    destinationDatabase,
                    finishResult,
                    isSource: false,
                    "The encrypted database snapshot could not be finalized.",
                    snapshotOperation: "backup.finalize");
            }

            cancellationToken.ThrowIfCancellationRequested();

            VerifyDatabaseIntegrity(
                destinationDatabase);

            IReadOnlyList<EncryptedSqliteDocumentSnapshot> documentSnapshots =
                ReadDocumentSnapshots(
                    destinationDatabase,
                    cancellationToken);

            cancellationToken.ThrowIfCancellationRequested();

            CloseDatabase(
                ref destinationDatabase);

            CloseDatabase(
                ref sourceDatabase);

            return documentSnapshots;
        }
        finally
        {
            // Finish any incomplete native backup before closing its
            // source and destination database handles.
            if (backup is not null)
            {
                try
                {
                    _ = raw.sqlite3_backup_finish(backup);
                }
                catch
                {
                    // Preserve the original operation failure.
                }
            }

            CloseDatabaseWithoutThrowing(
                ref destinationDatabase);

            CloseDatabaseWithoutThrowing(
                ref sourceDatabase);
        }
    }

    /// <summary>
    /// Copies database pages in bounded batches and observes
    /// cancellation between batches.
    /// </summary>
    private static async Task ExecuteIncrementalBackupAsync(
        sqlite3_backup backup,
        sqlite3 destinationDatabase,
        CancellationToken cancellationToken)
    {
        while (true)
        {
            cancellationToken.ThrowIfCancellationRequested();

            int resultCode =
                raw.sqlite3_backup_step(
                    backup,
                    BackupPagesPerStep);

            if (resultCode == raw.SQLITE_DONE)
            {
                return;
            }

            int primaryResultCode =
                resultCode & 0xff;

            if (primaryResultCode == raw.SQLITE_OK)
            {
                await Task.Delay(
                    BackupYieldDelay,
                    cancellationToken).ConfigureAwait(false);

                continue;
            }

            if (primaryResultCode == raw.SQLITE_BUSY ||
                primaryResultCode == raw.SQLITE_LOCKED)
            {
                await Task.Delay(
                    BackupBusyRetryDelay,
                    cancellationToken).ConfigureAwait(false);

                continue;
            }

            throw CreateSqliteException(
                destinationDatabase,
                resultCode,
                isSource: false,
                "The encrypted database snapshot failed.",
                snapshotOperation: "backup.step");
        }
    }

    /// <summary>
    /// Opens an existing database or the reserved snapshot file.
    /// </summary>
    private static sqlite3 OpenDatabase(
        string databasePath,
        bool isSource)
    {
        int resultCode =
            raw.sqlite3_open(
                databasePath,
                out sqlite3? database);

        if (resultCode == raw.SQLITE_OK &&
            database is not null &&
            !database.IsInvalid)
        {
            return database;
        }

        if (database is not null)
        {
            CloseDatabaseWithoutThrowing(
                ref database);
        }

        throw CreateSqliteException(
            null,
            resultCode,
            isSource,
            isSource
                ? "The active encrypted database could not be opened."
                : "The snapshot database could not be opened.",
                snapshotOperation: isSource
                    ? "database.open.source"
                    : "database.open.snapshot");
    }

    /// <summary>
    /// Applies the existing database encryption password to a
    /// SQLite connection.
    /// </summary>
    private static void ApplyDatabaseKey(
        sqlite3 database,
        byte[] passwordBytes,
        bool isSource)
    {
        int resultCode =
            raw.sqlite3_key(
                database,
                passwordBytes);

        if (resultCode != raw.SQLITE_OK)
        {
            throw CreateSqliteException(
                database,
                resultCode,
                isSource,
                isSource
                    ? "The active database key could not be applied."
                    : "The snapshot database key could not be applied.",
                    snapshotOperation: isSource
                        ? "database.apply-key.source"
                        : "database.apply-key.snapshot");
        }
    }

    /// <summary>
    /// Executes a single-row integer query and verifies that it
    /// completed successfully.
    /// </summary>
    private static int ExecuteScalarInt(
        sqlite3 database,
        string sql,
        bool isSource,
        string failureMessage,
        string snapshotOperation)
    {
        sqlite3_stmt? statement = null;

        try
        {
            int prepareResult =
                raw.sqlite3_prepare_v2(
                    database,
                    sql,
                    out statement);

            if (prepareResult != raw.SQLITE_OK ||
                statement is null)
            {
                throw CreateSqliteException(
                    database,
                    prepareResult,
                    isSource,
                    failureMessage,
                    snapshotOperation);
            }

            int stepResult =
                raw.sqlite3_step(statement);

            if (stepResult != raw.SQLITE_ROW)
            {
                throw CreateSqliteException(
                    database,
                    stepResult,
                    isSource,
                    failureMessage,
                    snapshotOperation);
            }

            int value =
                raw.sqlite3_column_int(
                    statement,
                    0);

            int completionResult =
                raw.sqlite3_step(statement);

            if (completionResult != raw.SQLITE_DONE)
            {
                throw CreateSqliteException(
                    database,
                    completionResult,
                    isSource,
                    failureMessage,
                    snapshotOperation);
            }

            return value;
        }
        finally
        {
            if (statement is not null)
            {
                _ = raw.sqlite3_finalize(statement);
            }
        }
    }

    /// <summary>
    /// Executes SQLite's integrity check against the completed
    /// snapshot database.
    /// </summary>
    private static void VerifyDatabaseIntegrity(
        sqlite3 database)
    {
        sqlite3_stmt? statement = null;

        try
        {
            int prepareResult =
                raw.sqlite3_prepare_v2(
                    database,
                    "PRAGMA integrity_check;",
                    out statement);

            if (prepareResult != raw.SQLITE_OK ||
                statement is null)
            {
                throw CreateSqliteException(
                    database,
                    prepareResult,
                    isSource: false,
                    "The database snapshot integrity check could not be started.",
                    snapshotOperation: "database.integrity-check");
            }

            int stepResult =
                raw.sqlite3_step(statement);

            if (stepResult != raw.SQLITE_ROW)
            {
                throw CreateSqliteException(
                    database,
                    stepResult,
                    isSource: false,
                    "The database snapshot integrity check failed.",
                    snapshotOperation: "database.integrity-check");
            }

            string integrityResult =
                raw.sqlite3_column_text(
                    statement,
                    0).utf8_to_string();

            int completionResult =
                raw.sqlite3_step(statement);

            if (!string.Equals(
                    integrityResult,
                    "ok",
                    StringComparison.OrdinalIgnoreCase) ||
                completionResult != raw.SQLITE_DONE)
            {
                throw new InvalidDataException(
                    "The database snapshot did not pass its integrity check.");
            }
        }
        finally
        {
            if (statement is not null)
            {
                _ = raw.sqlite3_finalize(statement);
            }
        }
    }

    /// <summary>
    /// Reads the authoritative document identities and persisted content
    /// hashes from the completed snapshot in deterministic order.
    /// </summary>
    private static ReadOnlyCollection<EncryptedSqliteDocumentSnapshot> ReadDocumentSnapshots(
        sqlite3 database,
        CancellationToken cancellationToken)
    {
        const string sql =
            """
            SELECT "Id", "Sha256Hash"
            FROM "Documents"
            ORDER BY "Id" COLLATE BINARY;
            """;

        var documentSnapshots =
            new List<EncryptedSqliteDocumentSnapshot>();

        sqlite3_stmt? statement = null;

        try
        {
            int prepareResult =
                raw.sqlite3_prepare_v2(
                    database,
                    sql,
                    out statement);

            if (prepareResult != raw.SQLITE_OK ||
                statement is null)
            {
                throw CreateSqliteException(
                    database,
                    prepareResult,
                    isSource: false,
                    "The document inventory could not be read from the database snapshot.",
                    snapshotOperation: "database.document-inventory");
            }

            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int stepResult =
                    raw.sqlite3_step(statement);

                if (stepResult == raw.SQLITE_DONE)
                {
                    break;
                }

                if (stepResult != raw.SQLITE_ROW)
                {
                    throw CreateSqliteException(
                        database,
                        stepResult,
                        isSource: false,
                        "The document inventory could not be read from the database snapshot.",
                        snapshotOperation: "database.document-inventory");
                }

                if (raw.sqlite3_column_type(
                        statement,
                        0) != raw.SQLITE_TEXT)
                {
                    throw new InvalidDataException(
                        "The database snapshot contains an invalid document identity.");
                }

                if (raw.sqlite3_column_type(
                        statement,
                        1) != raw.SQLITE_TEXT)
                {
                    throw new InvalidDataException(
                        "The database snapshot contains an invalid document content digest.");
                }

                string documentIdText =
                    raw.sqlite3_column_text(
                        statement,
                        0).utf8_to_string();

                if (!Guid.TryParse(
                        documentIdText,
                        out Guid documentId) ||
                    documentId == Guid.Empty)
                {
                    throw new InvalidDataException(
                        "The database snapshot contains an invalid document identity.");
                }

                string sha256Hash =
                    raw.sqlite3_column_text(
                        statement,
                        1).utf8_to_string();

                if (sha256Hash.Length != 64 ||
                    !sha256Hash.All(Uri.IsHexDigit))
                {
                    throw new InvalidDataException(
                        "The database snapshot contains an invalid document content digest.");
                }

                documentSnapshots.Add(
                    new EncryptedSqliteDocumentSnapshot(
                        documentId,
                        sha256Hash));
            }

            return documentSnapshots.AsReadOnly();
        }
        finally
        {
            if (statement is not null)
            {
                _ = raw.sqlite3_finalize(statement);
            }
        }
    }

    /// <summary>
    /// Closes a SQLite connection and reports a close failure.
    /// </summary>
    private static void CloseDatabase(
        ref sqlite3? database)
    {
        if (database is null)
        {
            return;
        }

        sqlite3 databaseToClose = database;
        database = null;

        int resultCode =
            raw.sqlite3_close_v2(
                databaseToClose);

        if (resultCode != raw.SQLITE_OK)
        {
            throw AttachSnapshotDiagnostics(
                new IOException(
                    $"A SQLite database connection could not be closed. Result code: {resultCode}."),
                "database.close",
                resultCode);
        }
    }

    /// <summary>
    /// Releases a SQLite connection without replacing an earlier failure.
    /// </summary>
    private static void CloseDatabaseWithoutThrowing(
        ref sqlite3? database)
    {
        if (database is null)
        {
            return;
        }

        sqlite3 databaseToClose = database;
        database = null;

        try
        {
            _ = raw.sqlite3_close_v2(
                databaseToClose);
        }
        catch
        {
            // Preserve the original operation result.
        }
    }

    /// <summary>
    /// Attaches controlled, non-sensitive snapshot diagnostics to an exception.
    /// </summary>
    /// <typeparam name="TException">The original exception type.</typeparam>
    /// <param name="exception">The original exception.</param>
    /// <param name="snapshotOperation">The controlled operation identifier.</param>
    /// <param name="sqliteResultCode">The complete SQLite result code, when available.</param>
    /// <returns>The original exception with diagnostic metadata attached.</returns>
    private static TException AttachSnapshotDiagnostics<TException>(
        TException exception,
        string snapshotOperation,
        int? sqliteResultCode = null)
        where TException : Exception
    {
        ArgumentNullException.ThrowIfNull(exception);
        ArgumentException.ThrowIfNullOrWhiteSpace(snapshotOperation);

        exception.Data["SnapshotOperation"] = snapshotOperation;

        if (sqliteResultCode.HasValue)
        {
            exception.Data["SqliteResultCode"] = sqliteResultCode.Value;
        }

        return exception;
    }

    /// <summary>
    /// Creates a safe exception for a failed SQLite operation.
    /// </summary>
    private static Exception CreateSqliteException(
        sqlite3? database,
        int resultCode,
        bool isSource,
        string failureMessage,
        string snapshotOperation)
    {
        _ = database;

        int primaryResultCode =
            resultCode & 0xff;

        if (isSource &&
            (primaryResultCode == raw.SQLITE_CORRUPT ||
             primaryResultCode == raw.SQLITE_NOTADB))
        {
            return AttachSnapshotDiagnostics(
                new InvalidDataException(failureMessage),
                snapshotOperation,
                resultCode);
        }

        return AttachSnapshotDiagnostics(
            new IOException(
                $"{failureMessage} SQLite result code: {resultCode}."),
            snapshotOperation,
            resultCode);
    }

    /// <summary>
    /// Verifies that the snapshot does not contain the plaintext
    /// SQLite database header.
    /// </summary>
    private static void VerifyEncryptedDatabaseHeader(
        string databasePath)
    {
        Span<byte> header = stackalloc byte[16];

        using var stream =
            new FileStream(
                databasePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);

        int bytesRead =
            stream.Read(header);

        if (bytesRead != header.Length ||
            header.SequenceEqual(PlaintextSqliteHeader))
        {
            throw new InvalidDataException(
                "The database snapshot is not in the expected encrypted format.");
        }
    }

    /// <summary>
    /// Removes the database and SQLite sidecars created by this
    /// snapshot operation.
    /// </summary>
    private static void DeleteCreatedSnapshotArtifacts(
        string databasePath)
    {
        string[] paths =
        [
            databasePath,
            databasePath + "-wal",
            databasePath + "-shm",
            databasePath + "-journal"
        ];

        foreach (string path in paths)
        {
            try
            {
                FileAttributes? attributes =
                    TryGetAttributes(path);

                if (attributes is null ||
                    (attributes.Value & FileAttributes.Directory) != 0)
                {
                    continue;
                }

                File.Delete(path);
            }
            catch
            {
                // Preserve the operation failure. The owning staging
                // operation remains responsible for final cleanup.
            }
        }
    }
}
