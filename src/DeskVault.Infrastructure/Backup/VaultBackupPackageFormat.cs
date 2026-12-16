namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Defines the stable package identity and canonical metadata entry names
/// for the single-file DeskVault vault-backup representation.
/// </summary>
/// <remarks>
/// The package format version is independent of the logical backup manifest
/// version, encrypted database format, document-record format and key-payload
/// format. Changing one of those formats does not implicitly change this value.
/// </remarks>
public static class VaultBackupPackageFormat
{
    /// <summary>
    /// Gets the package identifier embedded in every supported DeskVault backup package.
    /// </summary>
    public const string FormatIdentifier =
        "DeskVault.VaultBackupPackage";

    /// <summary>
    /// Gets the latest package-container format version supported by this implementation.
    /// </summary>
    public const int CurrentFormatVersion =
        1;

    /// <summary>
    /// Gets the canonical ZIP entry name containing the package format descriptor.
    /// </summary>
    public const string FormatDescriptorEntryName =
        "format.json";

    /// <summary>
    /// Gets the canonical ZIP entry name containing the logical backup manifest.
    /// </summary>
    public const string ManifestEntryName =
        "manifest.json";

    /// <summary>
    /// Gets the file extension used for published DeskVault backup packages.
    /// </summary>
    public const string PackageFileExtension =
        ".dvaultbackup";

    /// <summary>
    /// Creates the descriptor for the package format currently emitted by DeskVault.
    /// </summary>
    /// <returns>A descriptor containing the current DeskVault package identifier and version.</returns>
    public static VaultBackupPackageFormatDescriptor CreateCurrentDescriptor()
    {
        return new VaultBackupPackageFormatDescriptor
        {
            FormatIdentifier = FormatIdentifier,
            FormatVersion = CurrentFormatVersion
        };
    }
}
