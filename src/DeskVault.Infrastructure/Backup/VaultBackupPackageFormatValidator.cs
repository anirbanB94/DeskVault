namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Validates whether a package-format descriptor identifies a container version supported by DeskVault.
/// </summary>
/// <remarks>
/// This validation is intentionally separate from JSON deserialization.
/// A descriptor can be syntactically valid while identifying an unknown
/// package producer or a container version whose entry semantics are not known.
/// </remarks>
public static class VaultBackupPackageFormatValidator
{
    /// <summary>
    /// Validates the package identifier and physical container-format version.
    /// </summary>
    /// <param name="descriptor">The parsed package-format descriptor.</param>
    /// <exception cref="ArgumentNullException">The supplied descriptor is null.</exception>
    /// <exception cref="InvalidDataException">
    /// The identifier is not the DeskVault package identifier or the version is unsupported.
    /// </exception>
    public static void Validate(
        VaultBackupPackageFormatDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        if (!string.Equals(
                descriptor.FormatIdentifier,
                VaultBackupPackageFormat.FormatIdentifier,
                StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                "The backup package format identifier is not supported.");
        }

        if (descriptor.FormatVersion !=
            VaultBackupPackageFormat.CurrentFormatVersion)
        {
            throw new InvalidDataException(
                "The backup package format version is not supported.");
        }
    }
}
