namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Describes the physical container format used by a single-file DeskVault backup package.
/// </summary>
/// <remarks>
/// This descriptor identifies the archive representation only. It does not
/// duplicate the logical component inventory, backup identity, integrity
/// metadata or key-recovery relationships owned by <see cref="VaultBackupManifest"/>.
/// </remarks>
public sealed record VaultBackupPackageFormatDescriptor
{
    /// <summary>
    /// Gets or initializes the stable identifier of the package format.
    /// </summary>
    public string FormatIdentifier { get; init; } = string.Empty;

    /// <summary>
    /// Gets or initializes the version of the physical package format.
    /// </summary>
    public int FormatVersion { get; init; }
}
