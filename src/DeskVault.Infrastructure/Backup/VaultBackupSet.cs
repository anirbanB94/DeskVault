namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Represents an immutable, manifest-backed view of a validated vault backup set.
/// </summary>
/// <remarks>
/// The set is created only after the staged-set validator has verified the
/// complete directory inventory and every declared component.
///
/// The manifest remains the sole authority for the component inventory.
/// This type does not scan the directory to discover components and does not
/// own the directory lifecycle. The operation that created the staging
/// directory retains responsibility for cleanup and publication.
/// </remarks>
internal sealed class VaultBackupSet
{
    /// <summary>
    /// Initializes a backup-set view from a validated directory and manifest.
    /// </summary>
    /// <param name="rootDirectoryPath">
    /// The absolute or relative path of the validated backup-set root.
    /// </param>
    /// <param name="manifest">
    /// The validated logical backup manifest containing the authoritative component inventory.
    /// </param>
    /// <exception cref="ArgumentException">
    /// Thrown when the root directory path is null, empty or whitespace.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the manifest is null.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the manifest does not satisfy the supported backup manifest contract.
    /// </exception>
    internal VaultBackupSet(
        string rootDirectoryPath,
        VaultBackupManifest manifest)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            rootDirectoryPath);

        ArgumentNullException.ThrowIfNull(
            manifest);

        // Snapshot the component inventory so a caller-owned mutable list
        // cannot change the set that a package writer is about to consume.
        VaultBackupManifest manifestSnapshot =
            manifest.Components is null
                ? manifest
                : manifest with
                {
                    Components = Array.AsReadOnly(
                        manifest.Components.ToArray())
                };

        VaultBackupManifestValidator.Validate(
            manifestSnapshot);

        RootDirectoryPath =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(
                    rootDirectoryPath));

        Manifest =
            manifestSnapshot;
    }

    /// <summary>
    /// Gets the normalized absolute path of the validated backup-set root.
    /// </summary>
    public string RootDirectoryPath { get; }

    /// <summary>
    /// Gets the canonical path of the logical backup manifest within the set.
    /// </summary>
    public string ManifestFilePath =>
        Path.Combine(
            RootDirectoryPath,
            VaultBackupStagedSetValidator.ManifestFileName);

    /// <summary>
    /// Gets the immutable logical manifest and its authoritative component inventory.
    /// </summary>
    public VaultBackupManifest Manifest { get; }

    /// <summary>
    /// Gets the identity assigned to this backup set by its logical manifest.
    /// </summary>
    public Guid BackupId =>
        Manifest.BackupId;

    /// <summary>
    /// Resolves the physical path of a component declared by the validated manifest.
    /// </summary>
    /// <param name="component">
    /// The exact component descriptor declared by this set's manifest.
    /// </param>
    /// <returns>
    /// The normalized absolute path of the declared component beneath the set root.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the component is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the component is not part of this set's manifest inventory.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the resolved path would escape the backup-set root.
    /// </exception>
    public string GetComponentPath(
        VaultBackupComponentDescriptor component)
    {
        ArgumentNullException.ThrowIfNull(
            component);

        // A caller cannot use this abstraction to address an undeclared file.
        if (!Manifest.Components.Contains(component))
        {
            throw new ArgumentException(
                "The requested component is not declared by this backup set.",
                nameof(component));
        }

        string platformRelativePath =
            component.RelativePath.Replace(
                '/',
                Path.DirectorySeparatorChar);

        string componentPath =
            Path.GetFullPath(
                Path.Combine(
                    RootDirectoryPath,
                    platformRelativePath));

        string relativePathFromRoot =
            Path.GetRelativePath(
                RootDirectoryPath,
                componentPath);

        if (Path.IsPathRooted(relativePathFromRoot) ||
            IsParentTraversal(relativePathFromRoot))
        {
            throw new InvalidDataException(
                "The backup component resolves outside the backup-set root.");
        }

        return componentPath;
    }

    /// <summary>
    /// Determines whether a normalized relative path represents its parent
    /// directory or a descendant of its parent directory.
    /// </summary>
    /// <param name="relativePath">The path relative to the validated set root.</param>
    /// <returns>
    /// True when the path would escape the root; otherwise false.
    /// </returns>
    private static bool IsParentTraversal(
        string relativePath)
    {
        return string.Equals(
                   relativePath,
                   "..",
                   StringComparison.Ordinal)
               || relativePath.StartsWith(
                   $"..{Path.DirectorySeparatorChar}",
                   StringComparison.Ordinal)
               || relativePath.StartsWith(
                   $"..{Path.AltDirectorySeparatorChar}",
                   StringComparison.Ordinal);
    }
}