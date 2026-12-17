using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Infrastructure.Services;
using System.Security;

namespace DeskVault.Infrastructure.Persistence;

/// <summary>
/// Assesses residual evidence owned by the database migration and
/// initialization lifecycle.
/// </summary>
/// <remarks>
/// Inspection is serialized through the same initialization coordinator
/// used by <see cref="DatabaseInitializer"/>. The source uses the existing
/// database-format detector and the exact migration artifact suffixes
/// recognized by the initialization owner.
///
/// The source is read-only. It does not repair, delete, move, adopt or
/// otherwise mutate migration artifacts. It also does not inspect the
/// initialization lock file or infer ownership from its filesystem presence.
/// </remarks>
public sealed class MigrationLifecycleHealthCheckSource
    : IVaultHealthCheckSource
{
    /// <summary>
    /// The staging suffix used by the authoritative database initializer.
    /// </summary>
    private const string MigrationSuffix = ".migration";

    /// <summary>
    /// The retained-backup suffix used by the authoritative database initializer.
    /// </summary>
    private const string MigrationBackupSuffix = ".migration-backup";

    /// <summary>
    /// The stable identity of this health evidence source.
    /// </summary>
    private const VaultHealthSourceId MigrationSourceId =
        VaultHealthSourceId.MigrationLifecycle;

    /// <summary>
    /// Supplies the canonical database path from the configured vault root.
    /// </summary>
    private readonly DeskVaultDataPaths _dataPaths;

    /// <summary>
    /// Reuses the database-format authority used by normal initialization and migration.
    /// </summary>
    private readonly IDatabaseFormatDetector _databaseFormatDetector;

    /// <summary>
    /// Serializes inspection with normal database initialization and migration.
    /// </summary>
    private readonly VaultInitializationCoordinator _initializationCoordinator;

    /// <summary>
    /// Initializes the migration lifecycle health evidence source.
    /// </summary>
    /// <param name="dataPaths">
    /// The configured canonical vault data paths.
    /// </param>
    /// <param name="databaseFormatDetector">
    /// The existing database-format detector used by database initialization.
    /// </param>
    /// <param name="initializationCoordinator">
    /// The authoritative serialization boundary for database initialization.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when any required dependency is null.
    /// </exception>
    public MigrationLifecycleHealthCheckSource(
        DeskVaultDataPaths dataPaths,
        IDatabaseFormatDetector databaseFormatDetector,
        VaultInitializationCoordinator initializationCoordinator)
    {
        ArgumentNullException.ThrowIfNull(dataPaths);
        ArgumentNullException.ThrowIfNull(databaseFormatDetector);
        ArgumentNullException.ThrowIfNull(initializationCoordinator);

        _dataPaths = dataPaths;
        _databaseFormatDetector = databaseFormatDetector;
        _initializationCoordinator = initializationCoordinator;
    }

    /// <inheritdoc />
    public VaultHealthSourceId SourceId => MigrationSourceId;

    /// <inheritdoc />
    public async Task<VaultHealthSourceResult> AssessAsync(
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        try
        {
            VaultHealthSourceResult? sourceResult = null;

            // Migration evidence must be inspected under the same
            // serialization boundary as the authoritative initializer.
            await _initializationCoordinator.ExecuteAsync(
                async initializationToken =>
                {
                    sourceResult =
                        await AssessWithinInitializationBoundaryAsync(
                            initializationToken).ConfigureAwait(false);
                },
                cancellationToken).ConfigureAwait(false);

            // The coordinator invokes the supplied operation before it
            // completes. Keep a conservative fallback for contract safety.
            return sourceResult ??
                CreateIncompleteResultWithAmbiguousEvidence();
        }
        catch (OperationCanceledException)
        {
            // Cancellation is an operation outcome, not health evidence.
            throw;
        }
        catch (Exception exception) when (
            IsExpectedArtifactAccessFailure(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Lock access, path resolution or filesystem access could not
            // establish reliable lifecycle evidence.
            return CreateIncompleteResultWithAmbiguousEvidence();
        }
    }

    /// <summary>
    /// Inspects the canonical database and its two known migration artifacts
    /// while the initialization coordinator is held.
    /// </summary>
    /// <param name="cancellationToken">
    /// The cancellation token owned by the initialization operation.
    /// </param>
    /// <returns>
    /// A controlled result describing verified and incomplete migration evidence.
    /// </returns>
    private async Task<VaultHealthSourceResult>
        AssessWithinInitializationBoundaryAsync(
            CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        // Normalize the canonical path first. The suffixes are derived
        // exclusively from the exact paths used by DatabaseInitializer.
        string databasePath =
            Path.GetFullPath(_dataPaths.DatabasePath);

        string migrationPath =
            databasePath + MigrationSuffix;

        string migrationBackupPath =
            databasePath + MigrationBackupSuffix;

        ArtifactFileState databaseState =
            GetArtifactFileState(databasePath);

        ArtifactFileState migrationState =
            GetArtifactFileState(migrationPath);

        ArtifactFileState migrationBackupState =
            GetArtifactFileState(migrationBackupPath);

        bool incomplete = false;
        bool ambiguousEvidence = false;
        bool canonicalDatabaseIsNonPlaintext = false;

        var findings = new List<VaultHealthFinding>();

        // A missing canonical database does not prove a migration failure.
        // It does, however, prevent this source from completing its required
        // lifecycle assessment.
        if (databaseState == ArtifactFileState.Missing)
        {
            incomplete = true;
        }
        else if (databaseState == ArtifactFileState.Ambiguous)
        {
            incomplete = true;
            ambiguousEvidence = true;
        }
        else
        {
            bool? canonicalDatabaseIsPlaintext =
                await TryDetectPlaintextSqliteAsync(
                    databasePath,
                    cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            // DatabaseInitializer treats a false detector result as the
            // non-plaintext branch. A true result after initialization, or
            // unavailable format evidence, cannot establish a completed
            // encrypted migration lifecycle.
            if (canonicalDatabaseIsPlaintext is null ||
                canonicalDatabaseIsPlaintext.Value)
            {
                incomplete = true;
                ambiguousEvidence = true;
            }
            else
            {
                // This is the non-plaintext branch used by DatabaseInitializer.
                // Only this canonical state can establish a post-promotion backup residual.
                canonicalDatabaseIsNonPlaintext = true;
            }
        }

        // DatabaseInitializer removes the staging artifact when its
        // canonical database follows the non-plaintext initialization path.
        // A residual staging artifact therefore cannot be adopted or
        // interpreted by this observer.
        if (migrationState != ArtifactFileState.Missing)
        {
            incomplete = true;
            ambiguousEvidence = true;
        }

        if (migrationBackupState == ArtifactFileState.Ambiguous)
        {
            incomplete = true;
            ambiguousEvidence = true;
        }
        else if (migrationBackupState == ArtifactFileState.RegularFile)
        {
            bool? backupIsPlaintext =
                await TryDetectPlaintextSqliteAsync(
                    migrationBackupPath,
                    cancellationToken).ConfigureAwait(false);

            cancellationToken.ThrowIfCancellationRequested();

            if (backupIsPlaintext == true &&
                canonicalDatabaseIsNonPlaintext)
            {
                // The canonical database has reached the non-plaintext branch
                // used by DatabaseInitializer. A retained plaintext backup is
                // now a verified post-promotion residual. Preserve the artifact.
                findings.Add(
                    CreateRetainedPlaintextBackupFinding());
            }
            else
            {
                // A plaintext backup paired with a missing, plaintext or
                // unverified canonical database may still be a pre-promotion
                // recovery artifact owned by DatabaseInitializer. Do not
                // classify it as a verified post-migration residual.
                incomplete = true;
                ambiguousEvidence = true;
            }
        }

        if (ambiguousEvidence)
        {
            findings.Add(
                CreateAmbiguousArtifactFinding());
        }

        cancellationToken.ThrowIfCancellationRequested();

        return new VaultHealthSourceResult(
            MigrationSourceId,
            incomplete
                ? VaultHealthSourceCompletion.Incomplete
                : VaultHealthSourceCompletion.Completed,
            findings);
    }

    /// <summary>
    /// Determines whether one known path identifies a regular file,
    /// is absent, or cannot safely be interpreted as a regular file.
    /// </summary>
    /// <param name="path">
    /// The exact canonical database or migration artifact path.
    /// </param>
    /// <returns>
    /// The controlled filesystem state without exposing the path.
    /// </returns>
    private static ArtifactFileState GetArtifactFileState(
        string path)
    {
        try
        {
            FileAttributes attributes =
                File.GetAttributes(path);

            if ((attributes &
                 (FileAttributes.Directory | FileAttributes.ReparsePoint)) != 0)
            {
                return ArtifactFileState.Ambiguous;
            }

            return ArtifactFileState.RegularFile;
        }
        catch (FileNotFoundException)
        {
            return ArtifactFileState.Missing;
        }
        catch (DirectoryNotFoundException)
        {
            return ArtifactFileState.Missing;
        }
        catch (Exception exception) when (
            IsExpectedArtifactAccessFailure(exception))
        {
            return ArtifactFileState.Ambiguous;
        }
    }

    /// <summary>
    /// Uses the established database-format detector and converts expected
    /// access failures into unavailable evidence.
    /// </summary>
    /// <param name="databasePath">
    /// A previously validated regular-file path.
    /// </param>
    /// <param name="cancellationToken">
    /// The assessment cancellation token.
    /// </param>
    /// <returns>
    /// True or false when the detector completes, or null when its evidence
    /// is unavailable or ambiguous.
    /// </returns>
    private async Task<bool?> TryDetectPlaintextSqliteAsync(
        string databasePath,
        CancellationToken cancellationToken)
    {
        try
        {
            return await _databaseFormatDetector.IsPlaintextSqliteAsync(
                databasePath,
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception) when (
            IsExpectedArtifactAccessFailure(exception))
        {
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
    }

    /// <summary>
    /// Creates the verified unsafe finding for a retained plaintext
    /// migration backup.
    /// </summary>
    /// <returns>
    /// A controlled finding requiring the user to stop and investigate.
    /// </returns>
    private static VaultHealthFinding
        CreateRetainedPlaintextBackupFinding()
    {
        return new VaultHealthFinding(
            MigrationSourceId,
            VaultHealthFindingCategory.MigrationLifecycle,
            VaultHealthFindingSeverity.Unsafe,
            VaultHealthEvidenceConfidence.Verified,
            VaultHealthDiagnosticCode.MigrationPlaintextBackupRetained,
            VaultHealthPresentationId.ResidualPlaintextMigrationBackup,
            VaultHealthGuidanceId.InvestigateMigrationState,
            VaultHealthRecommendedAction.StopAndInvestigate);
    }

    /// <summary>
    /// Creates the unverified finding for migration evidence that cannot
    /// be interpreted reliably.
    /// </summary>
    /// <returns>
    /// An informational finding that does not assert corruption.
    /// </returns>
    private static VaultHealthFinding
        CreateAmbiguousArtifactFinding()
    {
        return new VaultHealthFinding(
            MigrationSourceId,
            VaultHealthFindingCategory.MigrationLifecycle,
            VaultHealthFindingSeverity.Informational,
            VaultHealthEvidenceConfidence.Unverified,
            VaultHealthDiagnosticCode.MigrationArtifactAmbiguous,
            VaultHealthPresentationId.AmbiguousMigrationArtifact,
            VaultHealthGuidanceId.InvestigateMigrationState,
            VaultHealthRecommendedAction.SafeToContinue);
    }

    /// <summary>
    /// Creates an incomplete result when the source cannot establish
    /// reliable migration artifact evidence.
    /// </summary>
    /// <returns>
    /// An incomplete result with controlled, unverified diagnostic metadata.
    /// </returns>
    private static VaultHealthSourceResult
        CreateIncompleteResultWithAmbiguousEvidence()
    {
        return new VaultHealthSourceResult(
            MigrationSourceId,
            VaultHealthSourceCompletion.Incomplete,
            [CreateAmbiguousArtifactFinding()]);
    }

    /// <summary>
    /// Determines whether an exception represents an expected path,
    /// filesystem or access failure during migration evidence inspection.
    /// </summary>
    /// <param name="exception">
    /// The exception raised by path or file access.
    /// </param>
    /// <returns>
    /// True when the failure should be represented as incomplete evidence.
    /// </returns>
    private static bool IsExpectedArtifactAccessFailure(
        Exception exception)
    {
        return exception is
            IOException or
            UnauthorizedAccessException or
            ArgumentException or
            NotSupportedException or
            SecurityException;
    }

    /// <summary>
    /// Describes the safely established state of one known migration path.
    /// </summary>
    private enum ArtifactFileState
    {
        /// <summary>
        /// The exact path does not identify an existing file.
        /// </summary>
        Missing = 0,

        /// <summary>
        /// The exact path identifies a regular file.
        /// </summary>
        RegularFile = 1,

        /// <summary>
        /// The path is not a regular file or cannot be inspected reliably.
        /// </summary>
        Ambiguous = 2
    }
}
