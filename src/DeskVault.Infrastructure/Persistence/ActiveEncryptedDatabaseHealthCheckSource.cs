using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Infrastructure.Services;
using SQLitePCL;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Persistence;

/// <summary>
/// Assesses the integrity of the active canonical encrypted DeskVault
/// SQLite database without creating a snapshot or modifying vault state.
/// </summary>
/// <remarks>
/// The source uses the configured SQLite3MC provider, strict existing-key
/// retrieval, an explicitly read-only native SQLite connection, and a
/// bounded provider busy timeout.
///
/// The integrity check runs inside one deferred read transaction. The first
/// database read establishes the transaction snapshot, which is retained
/// throughout PRAGMA integrity_check.
///
/// Native SQLite work executes on a worker thread because the SQLitePCLRaw
/// operations used here are synchronous. Cancellation interrupts the native
/// connection and is propagated rather than converted into a health result.
///
/// Database access failures, unavailable key material, incomplete checks,
/// and confirmed integrity failures are represented using only the
/// controlled Application health contracts.
/// </remarks>
public sealed class ActiveEncryptedDatabaseHealthCheckSource
    : IVaultHealthCheckSource
{
    /// <summary>
    /// Maximum time SQLite may spend waiting for a busy or locked resource.
    /// </summary>
    private const int BusyTimeoutMilliseconds = 1500;

    /// <summary>
    /// The stable identity of this health evidence source.
    /// </summary>
    private static readonly VaultHealthSourceId DatabaseSourceId =
        VaultHealthSourceId.DatabaseIntegrity;

    private readonly DeskVaultDataPaths _dataPaths;

    private readonly IDatabaseEncryptionKeyService
        _databaseEncryptionKeyService;

    /// <summary>
    /// Initializes the active encrypted database health-check source.
    /// </summary>
    /// <param name="dataPaths">
    /// The configured canonical DeskVault vault paths.
    /// </param>
    /// <param name="databaseEncryptionKeyService">
    /// The strict existing database-encryption key retrieval capability.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when either dependency is null.
    /// </exception>
    public ActiveEncryptedDatabaseHealthCheckSource(
        DeskVaultDataPaths dataPaths,
        IDatabaseEncryptionKeyService databaseEncryptionKeyService)
    {
        ArgumentNullException.ThrowIfNull(dataPaths);
        ArgumentNullException.ThrowIfNull(databaseEncryptionKeyService);

        _dataPaths = dataPaths;
        _databaseEncryptionKeyService =
            databaseEncryptionKeyService;
    }

    /// <inheritdoc />
    public VaultHealthSourceId SourceId => DatabaseSourceId;

    /// <inheritdoc />
    public async Task<VaultHealthSourceResult> AssessAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Resolve the configured canonical database. A missing database
        // must never be created by a health assessment.
        string databasePath;

        try
        {
            databasePath =
                Path.GetFullPath(
                    _dataPaths.DatabasePath);

            if (!File.Exists(databasePath))
            {
                return CreateDatabaseAccessUnavailableResult();
            }

            FileAttributes databaseAttributes =
                File.GetAttributes(databasePath);

            if ((databaseAttributes &
                 (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                return CreateDatabaseAccessUnavailableResult();
            }
        }
        catch (Exception exception) when (
            IsExpectedFileAccessFailure(exception))
        {
            return CreateDatabaseAccessUnavailableResult();
        }

        cancellationToken.ThrowIfCancellationRequested();

        // Strict retrieval is deliberately separate from provisioning.
        // A missing or unusable canonical key must not trigger key creation.
        EncryptionKeyMaterial databaseKeyMaterial;

        try
        {
            databaseKeyMaterial =
                await _databaseEncryptionKeyService.GetKeyAsync(
                    cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            IsExpectedKeyRetrievalFailure(exception))
        {
            return CreateDatabaseKeyUnavailableResult();
        }

        byte[] databaseKey =
            databaseKeyMaterial.KeyBytes;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // SQLitePCLRaw exposes synchronous native database operations.
            // Keep the full integrity scan off the calling/UI thread.
            return await Task.Run(
                () => AssessDatabaseCore(
                    databasePath,
                    databaseKey,
                    cancellationToken),
                cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            // The strict retrieval service transfers ownership of this
            // buffer to the caller. Clear the exact acquired buffer.
            CryptographicOperations.ZeroMemory(
                databaseKey);
        }
    }

    /// <summary>
    /// Opens the active encrypted database read-only and evaluates its
    /// complete integrity-check result inside one read transaction.
    /// </summary>
    /// <param name="databasePath">
    /// The validated absolute path of the canonical database.
    /// </param>
    /// <param name="databaseKey">
    /// The operation-owned existing database-key buffer.
    /// </param>
    /// <param name="cancellationToken">
    /// The token used to interrupt and cancel native SQLite operations.
    /// </param>
    /// <returns>
    /// A controlled and source-specific health assessment result.
    /// </returns>
    private static VaultHealthSourceResult AssessDatabaseCore(
        string databasePath,
        byte[] databaseKey,
        CancellationToken cancellationToken)
    {
        sqlite3? database = null;
        sqlite3_stmt? integrityStatement = null;

        bool transactionStarted = false;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            // All provider users share the existing process-wide
            // initialization boundary.
            SqliteProviderBootstrap.EnsureInitialized();

            // SQLITE_OPEN_READONLY intentionally excludes READWRITE
            // and CREATE. A missing database cannot be created here.
            int openResult =
                raw.sqlite3_open_v2(
                    databasePath,
                    out database,
                    raw.SQLITE_OPEN_READONLY |
                    raw.SQLITE_OPEN_FULLMUTEX,
                    null!);

            if (openResult != raw.SQLITE_OK ||
                database is null ||
                database.IsInvalid)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ClassifySqliteFailure(
                    openResult,
                    duringIntegrityCheck: false);
            }

            sqlite3 activeDatabase = database;

            // Apply the SQLite3MC key immediately after opening the
            // encrypted database, before other database operations.
            byte[] passwordBytes =
                CreateDatabasePasswordBytes(
                    databaseKey);

            try
            {
                int keyResult =
                    raw.sqlite3_key(
                        activeDatabase,
                        passwordBytes);

                if (keyResult != raw.SQLITE_OK)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return CreateDatabaseAccessUnavailableResult();
                }
            }
            finally
            {
                CryptographicOperations.ZeroMemory(
                    passwordBytes);
            }

            cancellationToken.ThrowIfCancellationRequested();

            // Independently verify the provider accepted the read-only
            // database-open mode before executing any SQL.
            if (raw.sqlite3_db_readonly(
                    activeDatabase,
                    "main") != 1)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return CreateDatabaseAccessUnavailableResult();
            }

            // Bound contention rather than waiting indefinitely for
            // ordinary database transactions to release their locks.
            int busyTimeoutResult =
                raw.sqlite3_busy_timeout(
                    activeDatabase,
                    BusyTimeoutMilliseconds);

            if (busyTimeoutResult != raw.SQLITE_OK)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return CreateDatabaseIntegrityCheckIncompleteResult();
            }

            // Interrupt native SQLite execution if the assessment is
            // cancelled from another thread. The registration is disposed
            // before the connection is released.
            using CancellationTokenRegistration interruptRegistration =
                cancellationToken.Register(
                    static state =>
                    {
                        raw.sqlite3_interrupt(
                            (sqlite3)state!);
                    },
                    activeDatabase);

            cancellationToken.ThrowIfCancellationRequested();


            // A deferred transaction does not acquire an exclusive
            // maintenance lock. Its first database read occurs in the
            // integrity-check statement and establishes the read snapshot.
            int transactionResult =
                raw.sqlite3_exec(
                    activeDatabase,
                    "BEGIN DEFERRED TRANSACTION;");

            if (transactionResult != raw.SQLITE_OK)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ClassifySqliteFailure(
                    transactionResult,
                    duringIntegrityCheck: false);
            }

            transactionStarted = true;

            cancellationToken.ThrowIfCancellationRequested();

            int prepareResult =
                raw.sqlite3_prepare_v2(
                    activeDatabase,
                    "PRAGMA integrity_check;",
                    out integrityStatement);

            if (prepareResult != raw.SQLITE_OK ||
                integrityStatement is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return ClassifySqliteFailure(
                    prepareResult,
                    duringIntegrityCheck: true);
            }

            bool integrityResultObserved = false;
            bool integrityFailureObserved = false;

            // SQLite can return multiple diagnostic rows for one
            // integrity check. Inspect every row, but retain none of
            // the provider-generated diagnostic strings.
            while (true)
            {
                cancellationToken.ThrowIfCancellationRequested();

                int stepResult =
                    raw.sqlite3_step(
                        integrityStatement);

                if (stepResult == raw.SQLITE_DONE)
                {
                    break;
                }

                if (stepResult != raw.SQLITE_ROW)
                {
                    cancellationToken.ThrowIfCancellationRequested();

                    // Preserve an already-confirmed finding even if a
                    // subsequent part of the required check cannot finish.
                    if (integrityFailureObserved)
                    {
                        return CreateDatabaseIntegrityFailureResult(
                            VaultHealthSourceCompletion.Incomplete);
                    }

                    return ClassifySqliteFailure(
                        stepResult,
                        duringIntegrityCheck: true);
                }

                integrityResultObserved = true;

                if (raw.sqlite3_column_type(
                        integrityStatement,
                        0) != raw.SQLITE_TEXT)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    return integrityFailureObserved
                        ? CreateDatabaseIntegrityFailureResult(
                            VaultHealthSourceCompletion.Incomplete)
                        : CreateDatabaseIntegrityCheckIncompleteResult();
                }

                string integrityDetail =
                    raw.sqlite3_column_text(
                        integrityStatement,
                        0).utf8_to_string();

                // A non-"ok" provider result establishes a confirmed
                // integrity finding. Never retain or publish its text.
                if (!string.Equals(
                        integrityDetail,
                        "ok",
                        StringComparison.OrdinalIgnoreCase))
                {
                    integrityFailureObserved = true;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();

            if (!integrityResultObserved)
            {
                return CreateDatabaseIntegrityCheckIncompleteResult();
            }

            if (integrityFailureObserved)
            {
                return CreateDatabaseIntegrityFailureResult(
                    VaultHealthSourceCompletion.Completed);
            }

            return CreateSourceResult(
                VaultHealthSourceCompletion.Completed,
                finding: null);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            IsExpectedDatabaseAccessFailure(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return CreateDatabaseAccessUnavailableResult();
        }
        finally
        {
            // Finalize the outstanding read statement before rolling
            // back the read transaction and closing the native handle.
            if (integrityStatement is not null)
            {
                try
                {
                    _ = raw.sqlite3_finalize(
                        integrityStatement);
                }
                catch
                {
                    // Cleanup must not replace the established result.
                }
            }

            if (transactionStarted &&
                database is not null &&
                !database.IsInvalid)
            {
                try
                {
                    // Rollback only ends the read transaction. No
                    // authoritative database data is changed.
                    _ = raw.sqlite3_exec(
                        database,
                        "ROLLBACK;");
                }
                catch
                {
                    // Preserve the primary assessment outcome.
                }
            }

            if (database is not null &&
                !database.IsInvalid)
            {
                try
                {
                    _ = raw.sqlite3_close_v2(
                        database);
                }
                catch
                {
                    // Preserve the primary assessment outcome.
                }
            }
        }
    }

    /// <summary>
    /// Creates a temporary Base64-encoded SQLite password buffer without
    /// retaining an intermediate immutable plaintext password string.
    /// </summary>
    /// <param name="databaseKey">
    /// The existing database encryption key.
    /// </param>
    /// <returns>
    /// The UTF-8 password buffer required by SQLite3MC.
    /// </returns>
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
            Array.Clear(
                passwordCharacters,
                0,
                passwordCharacters.Length);
        }
    }

    /// <summary>
    /// Classifies a native SQLite failure without retaining provider
    /// messages or exposing database or encryption information.
    /// </summary>
    /// <param name="resultCode">
    /// The native SQLite result code.
    /// </param>
    /// <param name="duringIntegrityCheck">
    /// Whether the error occurred while preparing or executing the
    /// integrity-check statement.
    /// </param>
    /// <returns>
    /// A controlled source result matching the reliability of the evidence.
    /// </returns>
    private static VaultHealthSourceResult ClassifySqliteFailure(
        int resultCode,
        bool duringIntegrityCheck)
    {
        int primaryResultCode =
            resultCode & 0xff;

        // SQLITE_CORRUPT during the actual integrity operation is
        // confirmed corruption evidence. NOTADB is deliberately not
        // mapped here because an incorrect key can produce that result.
        if (duringIntegrityCheck &&
            primaryResultCode == raw.SQLITE_CORRUPT)
        {
            return CreateDatabaseIntegrityFailureResult(
                VaultHealthSourceCompletion.Incomplete);
        }

        return primaryResultCode switch
        {
            raw.SQLITE_NOTADB or
            raw.SQLITE_CANTOPEN or
            raw.SQLITE_PERM or
            raw.SQLITE_IOERR or
            raw.SQLITE_READONLY =>
                CreateDatabaseAccessUnavailableResult(),

            // Busy, locked, interrupted-without-requested-cancellation,
            // and other unverified provider failures are incomplete.
            _ =>
                CreateDatabaseIntegrityCheckIncompleteResult()
        };
    }

    /// <summary>
    /// Determines whether a filesystem exception represents an expected
    /// inability to establish access to the canonical database.
    /// </summary>
    /// <param name="exception">
    /// The exception raised while resolving or inspecting the database file.
    /// </param>
    /// <returns>
    /// True when the exception can be represented as unavailable evidence.
    /// </returns>
    private static bool IsExpectedFileAccessFailure(
        Exception exception)
    {
        return exception is
            IOException or
            UnauthorizedAccessException or
            ArgumentException or
            NotSupportedException or
            System.Security.SecurityException;
    }

    /// <summary>
    /// Determines whether strict key retrieval failed for an expected
    /// cryptographic, filesystem, or authorization reason.
    /// </summary>
    /// <param name="exception">
    /// The strict database-key retrieval exception.
    /// </param>
    /// <returns>
    /// True when the failure can be represented as unavailable key evidence.
    /// </returns>
    private static bool IsExpectedKeyRetrievalFailure(
        Exception exception)
    {
        return exception is
            CryptographicException or
            IOException or
            UnauthorizedAccessException;
    }

    /// <summary>
    /// Determines whether an expected provider or filesystem exception
    /// prevents reliable inspection of the active database.
    /// </summary>
    /// <param name="exception">
    /// The exception produced by the native database assessment.
    /// </param>
    /// <returns>
    /// True when the exception represents unavailable database evidence.
    /// </returns>
    private static bool IsExpectedDatabaseAccessFailure(
        Exception exception)
    {
        return exception is
            CryptographicException or
            IOException or
            UnauthorizedAccessException or
            InvalidOperationException or
            DllNotFoundException or
            BadImageFormatException;
    }

    /// <summary>
    /// Creates a result indicating that all database integrity checks
    /// completed successfully without findings.
    /// </summary>
    /// <returns>
    /// A completed source result with an empty finding collection.
    /// </returns>
    private static VaultHealthSourceResult CreateHealthyResult()
    {
        return CreateSourceResult(
            VaultHealthSourceCompletion.Completed,
            finding: null);
    }

    /// <summary>
    /// Creates a verified warning for unavailable active database evidence.
    /// </summary>
    /// <returns>
    /// An incomplete source result containing the controlled access diagnostic.
    /// </returns>
    private static VaultHealthSourceResult CreateDatabaseAccessUnavailableResult()
    {
        return CreateSourceResult(
            VaultHealthSourceCompletion.Incomplete,
            new VaultHealthFinding(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Warning,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthDiagnosticCode.DatabaseAccessUnavailable,
                VaultHealthPresentationId.DatabaseEvidenceUnavailable,
                VaultHealthGuidanceId.RetryDatabaseAssessment,
                VaultHealthRecommendedAction.ContinueWithCaution));
    }

    /// <summary>
    /// Creates a verified warning for unavailable strict database-key retrieval.
    /// </summary>
    /// <returns>
    /// An incomplete source result containing the controlled key diagnostic.
    /// </returns>
    private static VaultHealthSourceResult CreateDatabaseKeyUnavailableResult()
    {
        return CreateSourceResult(
            VaultHealthSourceCompletion.Incomplete,
            new VaultHealthFinding(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Warning,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthDiagnosticCode.DatabaseKeyUnavailable,
                VaultHealthPresentationId.DatabaseKeyUnavailable,
                VaultHealthGuidanceId.RetryDatabaseAssessment,
                VaultHealthRecommendedAction.ContinueWithCaution));
    }

    /// <summary>
    /// Creates an explicitly unverified result when the integrity check
    /// cannot complete reliably.
    /// </summary>
    /// <returns>
    /// An incomplete source result with an informational diagnostic.
    /// </returns>
    private static VaultHealthSourceResult CreateDatabaseIntegrityCheckIncompleteResult()
    {
        return CreateSourceResult(
            VaultHealthSourceCompletion.Incomplete,
            new VaultHealthFinding(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Informational,
                VaultHealthEvidenceConfidence.Unverified,
                VaultHealthDiagnosticCode.DatabaseIntegrityCheckIncomplete,
                VaultHealthPresentationId.DatabaseEvidenceUnavailable,
                VaultHealthGuidanceId.RetryDatabaseAssessment,
                VaultHealthRecommendedAction.SafeToContinue));
    }

    /// <summary>
    /// Creates a confirmed database-integrity finding with the supplied
    /// source completion status.
    /// </summary>
    /// <param name="completion">
    /// Whether the complete integrity scan finished reliably.
    /// </param>
    /// <returns>
    /// A source result containing the verified unsafe integrity finding.
    /// </returns>
    private static VaultHealthSourceResult CreateDatabaseIntegrityFailureResult(
        VaultHealthSourceCompletion completion)
    {
        return CreateSourceResult(
            completion,
            new VaultHealthFinding(
                VaultHealthSourceId.DatabaseIntegrity,
                VaultHealthFindingCategory.DatabaseIntegrity,
                VaultHealthFindingSeverity.Unsafe,
                VaultHealthEvidenceConfidence.Verified,
                VaultHealthDiagnosticCode.DatabaseIntegrityCheckFailed,
                VaultHealthPresentationId.DatabaseIntegrityFailure,
                VaultHealthGuidanceId.InvestigateDatabaseIntegrity,
                VaultHealthRecommendedAction.StopAndInvestigate));
    }

    /// <summary>
    /// Constructs an immutable source result using the supplied controlled
    /// finding and completion outcome.
    /// </summary>
    /// <param name="completion">
    /// The source completion outcome.
    /// </param>
    /// <param name="finding">
    /// The optional controlled finding.
    /// </param>
    /// <returns>
    /// The immutable result attributed to the database-integrity source.
    /// </returns>
    private static VaultHealthSourceResult CreateSourceResult(
        VaultHealthSourceCompletion completion,
        VaultHealthFinding? finding)
    {
        return finding is null
            ? new VaultHealthSourceResult(
                DatabaseSourceId,
                completion,
                [])
            : new VaultHealthSourceResult(
                DatabaseSourceId,
                completion,
                [finding]);
    }
}
