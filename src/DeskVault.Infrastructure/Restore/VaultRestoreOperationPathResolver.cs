using DeskVault.Infrastructure.Services;

namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Resolves deterministic filesystem paths for a durable vault restore operation.
/// </summary>
/// <remarks>
/// Operation paths are derived from the canonical vault root and the
/// non-secret identifiers persisted in the restore journal.
///
/// The journal deliberately stores identifiers rather than absolute paths.
/// This resolver reconstructs the operation-owned paths during normal
/// execution and restart recovery.
///
/// The rollback backup is stored outside the canonical vault, in a sibling
/// directory. This allows the existing backup service and candidate stager
/// to validate the previous vault without treating the backup as active
/// vault content.
///
/// The canonical Security directory is never replaced as a whole because
/// it also contains operational coordination resources, including the
/// whole-vault maintenance lease and restore journal.
/// </remarks>
public sealed partial class VaultRestoreOperationPathResolver
{
    private const string RestoreStagingDirectoryName =
        ".DeskVault-Restore";

    private const string RollbackBackupRootDirectoryName =
        ".DeskVault-Restore-Rollback";

    private const string CompletedBackupDirectoryPrefix =
        "DeskVault-Backup-";

    private const string OperationDatabaseTemporaryFileName =
        "Database.restore.tmp";

    private const string OperationDocumentKeyTemporaryFileName =
        "master-key.restore.tmp";

    private const string OperationDatabaseKeyTemporaryFileName =
        "database-key.restore.tmp";

    private const string IncomingDocumentsDirectoryName =
        "Documents.incoming";

    private const string PreviousDocumentsDirectoryName =
        "Documents.previous";

    private const string UncommittedDocumentsDirectoryName =
        "Documents.uncommitted";

    private readonly CanonicalVaultDirectoryResolver _vaultDirectoryResolver;

    /// <summary>
    /// Initializes the resolver for the configured canonical vault.
    /// </summary>
    /// <param name="vaultDirectoryResolver">
    /// Resolves the physical identity of the configured canonical vault.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The supplied directory resolver is null.
    /// </exception>
    public VaultRestoreOperationPathResolver(
        CanonicalVaultDirectoryResolver vaultDirectoryResolver)
    {
        ArgumentNullException.ThrowIfNull(
            vaultDirectoryResolver);

        _vaultDirectoryResolver =
            vaultDirectoryResolver;
    }

    /// <summary>
    /// Resolves the external rollback-backup destination directory for
    /// a newly identified restore operation.
    /// </summary>
    /// <param name="operationId">
    /// The unique restore operation identity.
    /// </param>
    /// <returns>
    /// The operation-owned backup destination outside the canonical vault.
    /// </returns>
    internal string ResolveRollbackBackupDestinationDirectory(
        Guid operationId)
    {
        if (operationId == Guid.Empty)
        {
            throw new ArgumentException(
                "A rollback backup destination requires a valid operation identity.",
                nameof(operationId));
        }

        string canonicalVaultRoot =
            NormalizeDirectoryPath(
                _vaultDirectoryResolver.Resolve());

        string? canonicalVaultParent =
            Path.GetDirectoryName(canonicalVaultRoot);

        if (string.IsNullOrWhiteSpace(canonicalVaultParent))
        {
            throw new InvalidDataException(
                "The canonical vault does not have a supported parent directory.");
        }

        string rollbackBackupRoot =
            CombineDirectory(
                canonicalVaultParent,
                RollbackBackupRootDirectoryName);

        string destinationDirectory =
            CombineDirectory(
                rollbackBackupRoot,
                operationId.ToString("N"));

        EnsureStrictlyOutside(
            rollbackBackupRoot,
            canonicalVaultRoot,
            "Rollback backup storage must be outside the canonical vault.");

        EnsureStrictlyOutside(
            destinationDirectory,
            canonicalVaultRoot,
            "The rollback backup destination must be outside the canonical vault.");

        return destinationDirectory;
    }

    /// <summary>
    /// Resolves all canonical, candidate, rollback and temporary paths
    /// belonging to the supplied restore journal.
    /// </summary>
    /// <param name="journal">
    /// The validated journal identifying the restore operation and its
    /// requested and previous candidate states.
    /// </param>
    /// <returns>
    /// The deterministic paths for the restore operation.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The supplied journal is null.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The journal is invalid, or its derived paths would overlap
    /// the canonical vault and rollback storage boundaries.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">
    /// The canonical vault root cannot be resolved.
    /// </exception>
    internal VaultRestoreOperationPaths Resolve(
        VaultRestoreJournal journal)
    {
        ArgumentNullException.ThrowIfNull(
            journal);

        journal.Validate();

        return ResolvePaths(
            journal.OperationId,
            journal.CandidateDirectoryId,
            journal.PreviousCandidateDirectoryId,
            journal.PreviousBackupId);
    }

    /// <summary>
    /// Resolves all canonical, candidate and rollback paths from the durable
    /// write-ahead preparation intent when no authoritative journal exists.
    /// </summary>
    /// <param name="intent">
    /// The validated preparation intent identifying the interrupted operation.
    /// </param>
    /// <returns>
    /// The deterministic paths for the interrupted restore operation.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The supplied intent is null.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The intent is invalid, or its derived paths would overlap
    /// the canonical vault and rollback storage boundaries.
    /// </exception>
    /// <exception cref="DirectoryNotFoundException">
    /// The canonical vault root cannot be resolved.
    /// </exception>
    internal VaultRestoreOperationPaths Resolve(
        VaultRestorePreparationIntent intent)
    {
        ArgumentNullException.ThrowIfNull(
            intent);

        intent.Validate();

        return ResolvePaths(
            intent.OperationId,
            intent.RequestedCandidateDirectoryId,
            intent.PreviousCandidateDirectoryId,
            intent.PreviousBackupId);
    }

    /// <summary>
    /// Builds the deterministic filesystem paths from validated operation
    /// and ownership identifiers shared by journal and preparation recovery.
    /// </summary>
    private VaultRestoreOperationPaths ResolvePaths(
        Guid operationId,
        Guid requestedCandidateDirectoryId,
        Guid previousCandidateDirectoryId,
        Guid previousBackupId)
    {
        string canonicalVaultRoot =
            NormalizeDirectoryPath(
                _vaultDirectoryResolver.Resolve());

        string? canonicalVaultParent =
            Path.GetDirectoryName(
                canonicalVaultRoot);

        if (string.IsNullOrWhiteSpace(canonicalVaultParent))
        {
            throw new InvalidDataException(
                "The canonical vault root does not have a supported parent directory for durable rollback storage.");
        }

        string restoreStagingRoot =
            CombineDirectory(
                canonicalVaultRoot,
                RestoreStagingDirectoryName);

        string operationDirectory =
            CombineDirectory(
                restoreStagingRoot,
                operationId.ToString("N"));

        string requestedCandidateDirectory =
            CombineDirectory(
                restoreStagingRoot,
                requestedCandidateDirectoryId.ToString("N"));

        string previousCandidateDirectory =
            CombineDirectory(
                restoreStagingRoot,
                previousCandidateDirectoryId.ToString("N"));

        string rollbackBackupRoot =
            CombineDirectory(
                canonicalVaultParent,
                RollbackBackupRootDirectoryName);

        string rollbackBackupDestinationDirectory =
            CombineDirectory(
                rollbackBackupRoot,
                operationId.ToString("N"));

        string previousBackupDirectory =
            CombineDirectory(
                rollbackBackupDestinationDirectory,
                $"{CompletedBackupDirectoryPrefix}{previousBackupId:N}");

        EnsureStrictlyOutside(
            rollbackBackupRoot,
            canonicalVaultRoot,
            "Rollback backup storage must be outside the canonical vault.");

        EnsureStrictlyOutside(
            rollbackBackupDestinationDirectory,
            canonicalVaultRoot,
            "The operation's rollback backup destination must be outside the canonical vault.");

        EnsureStrictlyOutside(
            previousBackupDirectory,
            canonicalVaultRoot,
            "The previous-state backup must be outside the canonical vault.");

        return new VaultRestoreOperationPaths(
            canonicalVaultRoot,
            restoreStagingRoot,
            operationDirectory,
            requestedCandidateDirectory,
            previousCandidateDirectory,
            rollbackBackupRoot,
            rollbackBackupDestinationDirectory,
            previousBackupDirectory,
            Path.Combine(
                canonicalVaultRoot,
                "DeskVault.db"),
            Path.Combine(
                canonicalVaultRoot,
                "Documents"),
            Path.Combine(
                canonicalVaultRoot,
                "Security"),
            Path.Combine(
                canonicalVaultRoot,
                "Security",
                "master.key"),
            Path.Combine(
                canonicalVaultRoot,
                "Security",
                "database.key"),
            Path.Combine(
                operationDirectory,
                IncomingDocumentsDirectoryName),
            Path.Combine(
                operationDirectory,
                PreviousDocumentsDirectoryName),
            Path.Combine(
                operationDirectory,
                UncommittedDocumentsDirectoryName),
            Path.Combine(
                operationDirectory,
                OperationDatabaseTemporaryFileName),
            Path.Combine(
                operationDirectory,
                OperationDocumentKeyTemporaryFileName),
            Path.Combine(
                operationDirectory,
                OperationDatabaseKeyTemporaryFileName));
    }
    /// <summary>
    /// Combines a directory path and one child directory name, returning
    /// an absolute normalized path.
    /// </summary>
    private static string CombineDirectory(
        string parentDirectory,
        string childDirectoryName)
    {
        return NormalizeDirectoryPath(
            Path.Combine(
                parentDirectory,
                childDirectoryName));
    }

    /// <summary>
    /// Normalizes a directory path to an absolute path without a trailing
    /// directory separator.
    /// </summary>
    private static string NormalizeDirectoryPath(
        string directoryPath)
    {
        return Path.TrimEndingDirectorySeparator(
            Path.GetFullPath(
                directoryPath));
    }

    /// <summary>
    /// Rejects a path that resolves to the canonical vault or a descendant
    /// of the canonical vault.
    /// </summary>
    private static void EnsureStrictlyOutside(
        string candidatePath,
        string canonicalVaultRoot,
        string failureMessage)
    {
        if (IsSameOrDescendant(
                candidatePath,
                canonicalVaultRoot))
        {
            throw new InvalidDataException(
                failureMessage);
        }
    }

    /// <summary>
    /// Determines whether a candidate path is equal to or nested beneath
    /// the specified parent directory.
    /// </summary>
    private static bool IsSameOrDescendant(
        string candidatePath,
        string parentDirectory)
    {
        string relativePath =
            Path.GetRelativePath(
                parentDirectory,
                candidatePath);

        return string.Equals(
                   relativePath,
                   ".",
                   StringComparison.Ordinal) ||
               (!Path.IsPathRooted(relativePath) &&
                !string.Equals(
                    relativePath,
                    "..",
                    StringComparison.Ordinal) &&
                !relativePath.StartsWith(
                    $"..{Path.DirectorySeparatorChar}",
                    StringComparison.Ordinal) &&
                !relativePath.StartsWith(
                    $"..{Path.AltDirectorySeparatorChar}",
                    StringComparison.Ordinal));
    }
}

/// <summary>
/// Contains the deterministic filesystem paths associated with one
/// durable vault restore operation.
/// </summary>
/// <remarks>
/// This object contains derived paths only. It is not persisted.
/// Paths are reconstructed from the authoritative journal or the
/// durable write-ahead preparation intent.
///
/// The candidate directories remain independent of the operation workspace.
/// Temporary promotion files and document-directory transition paths
/// are owned by the operation workspace.
/// </remarks>
public sealed record VaultRestoreOperationPaths(
    string CanonicalVaultRoot,
    string RestoreStagingRoot,
    string OperationDirectory,
    string RequestedCandidateDirectory,
    string PreviousCandidateDirectory,
    string RollbackBackupRoot,
    string RollbackBackupDestinationDirectory,
    string PreviousBackupDirectory,
    string CanonicalDatabasePath,
    string CanonicalDocumentsDirectory,
    string CanonicalSecurityDirectory,
    string CanonicalDocumentKeyPath,
    string CanonicalDatabaseKeyPath,
    string IncomingDocumentsDirectory,
    string PreviousDocumentsDirectory,
    string UncommittedDocumentsDirectory,
    string DatabaseTemporaryFilePath,
    string DocumentKeyTemporaryFilePath,
    string DatabaseKeyTemporaryFilePath);
