namespace DeskVault.Infrastructure.Services;

/// <summary>
/// Resolves the persistent coordination-file path for whole-vault maintenance.
/// </summary>
/// <remarks>
/// The coordination file is stored below the canonical vault root in
/// Security\Coordination\VaultMaintenance. Each directory is physically
/// validated before the next directory is created so that a reparse point
/// cannot redirect maintenance coordination outside the expected vault
/// directory layout.
///
/// The persistent file is an OS-handle coordination resource. Its existence
/// does not indicate that a process currently owns the maintenance gate.
/// </remarks>
public sealed class VaultMaintenanceLeasePathResolver
{
    private const string SecurityDirectoryName =
        "Security";

    private const string CoordinationDirectoryName =
        "Coordination";

    private const string VaultMaintenanceDirectoryName =
        "VaultMaintenance";

    private const string LeaseFileName =
        "maintenance.lock";

    private readonly CanonicalVaultDirectoryResolver _directoryResolver;

    /// <summary>
    /// Initializes the resolver using the canonical vault directory resolver.
    /// </summary>
    /// <param name="directoryResolver">
    /// The resolver used to establish physical vault and child-directory
    /// identities.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// The supplied directory resolver is null.
    /// </exception>
    public VaultMaintenanceLeasePathResolver(
        CanonicalVaultDirectoryResolver directoryResolver)
    {
        ArgumentNullException.ThrowIfNull(directoryResolver);

        _directoryResolver = directoryResolver;
    }

    /// <summary>
    /// Gets the persistent coordination-file path for the configured vault.
    /// </summary>
    /// <returns>
    /// The absolute path of the vault maintenance coordination file.
    /// </returns>
    /// <exception cref="DirectoryNotFoundException">
    /// A required directory disappears during physical path resolution.
    /// </exception>
    /// <exception cref="UnauthorizedAccessException">
    /// Access to the vault or coordination directory is denied.
    /// </exception>
    /// <exception cref="IOException">
    /// A coordination directory cannot be established at its expected
    /// physical location inside the canonical vault.
    /// </exception>
    public string GetPath()
    {
        // Establish the root container before creating the maintenance
        // coordination path. A first-run vault may not exist yet.
        //
        // ResolveOrCreateRoot creates only the root directory and then
        // resolves its physical identity. Database initialization and
        // key provisioning remain behind the admission boundary.
        string canonicalVaultRoot =
            _directoryResolver.ResolveOrCreateRoot();

        string securityDirectory =
            Path.Combine(
                canonicalVaultRoot,
                SecurityDirectoryName);

        string canonicalSecurityDirectory =
            EnsureCanonicalDirectory(
                canonicalVaultRoot,
                securityDirectory);

        string coordinationDirectory =
            Path.Combine(
                canonicalSecurityDirectory,
                CoordinationDirectoryName);

        string canonicalCoordinationDirectory =
            EnsureCanonicalDirectory(
                canonicalVaultRoot,
                coordinationDirectory);

        string maintenanceDirectory =
            Path.Combine(
                canonicalCoordinationDirectory,
                VaultMaintenanceDirectoryName);

        string canonicalMaintenanceDirectory =
            EnsureCanonicalDirectory(
                canonicalVaultRoot,
                maintenanceDirectory);

        return Path.Combine(
            canonicalMaintenanceDirectory,
            LeaseFileName);
    }

    /// <summary>
    /// Creates a coordination directory when necessary and verifies that its
    /// resolved physical location matches the expected path inside the vault.
    /// </summary>
    /// <param name="canonicalVaultRoot">
    /// The resolved physical root directory of the vault.
    /// </param>
    /// <param name="directoryPath">
    /// The expected path of the coordination directory to create or validate.
    /// </param>
    /// <returns>
    /// The validated physical path of the coordination directory.
    /// </returns>
    /// <exception cref="UnauthorizedAccessException">
    /// Access to the directory is denied.
    /// </exception>
    /// <exception cref="IOException">
    /// The resolved directory differs from its expected location or is not
    /// a strict descendant of the canonical vault root.
    /// </exception>
    private static string EnsureCanonicalDirectory(
        string canonicalVaultRoot,
        string directoryPath)
    {
        // Create only this directory level. Its physical location is checked
        // before GetPath proceeds to create its child directory.
        Directory.CreateDirectory(
            directoryPath);

        string resolvedDirectory =
            CanonicalVaultDirectoryResolver.ResolveDirectory(
                directoryPath);

        string expectedDirectory =
            Path.TrimEndingDirectorySeparator(
                Path.GetFullPath(
                    directoryPath));

        if (!string.Equals(
                expectedDirectory,
                resolvedDirectory,
                StringComparison.OrdinalIgnoreCase) ||
            !IsDescendantDirectory(
                canonicalVaultRoot,
                resolvedDirectory))
        {
            throw new IOException(
                "The vault-maintenance coordination directory does not resolve to its expected location inside the canonical vault.");
        }

        return resolvedDirectory;
    }

    /// <summary>
    /// Determines whether a candidate directory is a strict descendant of
    /// the canonical vault root.
    /// </summary>
    /// <param name="canonicalVaultRoot">
    /// The physical root directory of the vault.
    /// </param>
    /// <param name="candidateDirectory">
    /// The resolved physical directory to validate.
    /// </param>
    /// <returns>
    /// <see langword="true"/> when the candidate is strictly below the vault
    /// root; otherwise, <see langword="false"/>.
    /// </returns>
    private static bool IsDescendantDirectory(
        string canonicalVaultRoot,
        string candidateDirectory)
    {
        // Use a relative-path boundary check rather than StartsWith so a
        // sibling whose name begins with the vault name is not accepted.
        string relativePath =
            Path.GetRelativePath(
                canonicalVaultRoot,
                candidateDirectory);

        return
            !Path.IsPathRooted(relativePath) &&
            !string.Equals(
                relativePath,
                ".",
                StringComparison.Ordinal) &&
            !string.Equals(
                relativePath,
                "..",
                StringComparison.Ordinal) &&
            !relativePath.StartsWith(
                $"..{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal) &&
            !relativePath.StartsWith(
                $"..{Path.AltDirectorySeparatorChar}",
                StringComparison.Ordinal);
    }
}
