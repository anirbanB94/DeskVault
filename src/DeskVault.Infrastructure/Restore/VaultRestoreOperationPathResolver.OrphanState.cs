namespace DeskVault.Infrastructure.Restore;

public sealed partial class VaultRestoreOperationPathResolver
{
    /// <summary>
    /// Verifies that no unowned restore artifacts remain when no durable
    /// restore journal or preparation intent is authoritative.
    /// </summary>
    /// <remarks>
    /// Preparation cleanup deliberately retains the shared staging and
    /// rollback roots after deleting every operation-owned child. Empty
    /// physical roots are therefore safe; non-empty roots, reparse points,
    /// files in place of directories and unexpected metadata remain fail-closed.
    ///
    /// This method never deletes or adopts a retained filesystem entry.
    /// </remarks>
    internal void EnsureNoOrphanedRestoreArtifacts()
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
                "The canonical vault has no supported parent directory.");
        }

        string preparationIntentDirectory =
            Path.Combine(
                canonicalVaultRoot,
                "Security",
                "Coordination",
                "VaultRestore");

        string preparationIntentPath =
            Path.Combine(
                preparationIntentDirectory,
                "restore.preparation");

        // An intent without a journal must be processed by the exclusive
        // startup recovery path, never accepted as normal active admission.
        RejectExistingEntry(
            preparationIntentPath);

        // Any remaining cleanup plan, publication temporary file or unknown
        // entry is ambiguous when no preparation intent is present.
        EnsurePhysicalDirectoryIsEmptyOrMissing(
            preparationIntentDirectory);

        string restoreStagingRoot =
            CombineDirectory(
                canonicalVaultRoot,
                RestoreStagingDirectoryName);

        string rollbackBackupRoot =
            CombineDirectory(
                canonicalVaultParent,
                RollbackBackupRootDirectoryName);

        EnsurePhysicalDirectoryIsEmptyOrMissing(
            restoreStagingRoot);

        EnsurePhysicalDirectoryIsEmptyOrMissing(
            rollbackBackupRoot);
    }

    /// <summary>
    /// Allows a missing or empty physical directory while rejecting
    /// reparse points, files and every retained child entry.
    /// </summary>
    /// <param name="directoryPath">The shared restore or metadata directory to verify.</param>
    /// <exception cref="InvalidDataException">The path is not a physical empty directory.</exception>
    private static void EnsurePhysicalDirectoryIsEmptyOrMissing(
        string directoryPath)
    {
        FileAttributes attributes;

        try
        {
            attributes = File.GetAttributes(
                directoryPath);
        }
        catch (FileNotFoundException)
        {
            return;
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }

        if ((attributes & FileAttributes.Directory) == 0 ||
            (attributes & FileAttributes.ReparsePoint) != 0)
        {
            throw new InvalidDataException(
                "A restore-owned shared root is not a supported physical directory.");
        }

        if (Directory.EnumerateFileSystemEntries(directoryPath).Any())
        {
            throw new InvalidDataException(
                "Restore operation artifacts exist without an authoritative restore journal.");
        }
    }

    /// <summary>
    /// Rejects any filesystem entry at a restore-owned root when its
    /// authoritative journal is unavailable.
    /// </summary>
    private static void RejectExistingEntry(
        string directoryPath)
    {
        try
        {
            _ = File.GetAttributes(
                directoryPath);
        }
        catch (FileNotFoundException)
        {
            return;
        }
        catch (DirectoryNotFoundException)
        {
            return;
        }

        throw new InvalidDataException(
            "Restore operation artifacts exist without an authoritative restore journal.");
    }
}
