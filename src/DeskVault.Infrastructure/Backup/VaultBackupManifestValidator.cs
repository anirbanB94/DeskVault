namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Validates the structural, identity, integrity-metadata and recovery
/// invariants of a vault backup manifest before it is consumed by
/// backup or restore operations.
/// </summary>
public static class VaultBackupManifestValidator
{
    private static readonly HashSet<string> ReservedWindowsFileNames =
        new(StringComparer.OrdinalIgnoreCase)
        {
            "CON",
            "PRN",
            "AUX",
            "NUL",
            "COM1",
            "COM2",
            "COM3",
            "COM4",
            "COM5",
            "COM6",
            "COM7",
            "COM8",
            "COM9",
            "LPT1",
            "LPT2",
            "LPT3",
            "LPT4",
            "LPT5",
            "LPT6",
            "LPT7",
            "LPT8",
            "LPT9"
        };

    /// <summary>
    /// Validates a manifest against the supported vault backup contract.
    /// </summary>
    /// <param name="manifest">
    /// The manifest to validate.
    /// </param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when <paramref name="manifest"/> is null.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// Thrown when the manifest violates any supported contract invariant.
    /// </exception>
    public static void Validate(
        VaultBackupManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        ValidateManifestMetadata(
            manifest);

        ValidateRecoveryMetadata(
            manifest);

        ValidateComponents(
            manifest);
    }

    /// <summary>
    /// Validates the manifest-level format, identity, timestamp and
    /// recovery-target metadata.
    /// </summary>
    /// <param name="manifest">
    /// The manifest whose metadata is being validated.
    /// </param>
    private static void ValidateManifestMetadata(
        VaultBackupManifest manifest)
    {
        EnsureValid(
            manifest.FormatVersion == VaultBackupManifest.CurrentFormatVersion,
            "The vault backup manifest format version is not supported.");

        EnsureValid(
            manifest.BackupId != Guid.Empty,
            "The backup identifier must not be empty.");

        EnsureValid(
            IsSha256(manifest.VaultIdentity),
            "The vault identity must contain exactly 64 hexadecimal characters.");

        EnsureValid(
            manifest.CreatedAtUtc != default
                && manifest.CreatedAtUtc.Offset == TimeSpan.Zero,
            "The backup creation timestamp must be a non-default UTC timestamp.");

        // The initial recovery contract is restricted to the original
        // Windows DPAPI CurrentUser security context.
        EnsureValid(
            manifest.RecoveryTarget
                == VaultBackupRecoveryTargetKind.OriginalWindowsDpapiCurrentUser,
            "The requested vault backup recovery target is not supported.");
    }

    /// <summary>
    /// Validates the key-recovery metadata and ensures that its protection
    /// mechanism and scope agree with the supported recovery target.
    /// </summary>
    /// <param name="manifest">
    /// The manifest whose key-recovery metadata is being validated.
    /// </param>
    private static void ValidateRecoveryMetadata(
        VaultBackupManifest manifest)
    {
        if (manifest.KeyRecovery is not { } keyRecovery)
        {
            throw new InvalidDataException(
                "Key-recovery metadata is required.");
        }

        EnsureValid(
            keyRecovery.FormatVersion
                == VaultBackupKeyRecoveryMetadata.CurrentFormatVersion,
            "The key-recovery metadata format version is not supported.");

        EnsureValid(
            keyRecovery.ProtectionKind
                == VaultBackupKeyProtectionKind.WindowsDpapi,
            "The key-recovery protection mechanism is not supported.");

        EnsureValid(
            keyRecovery.ProtectionScope
                == VaultBackupKeyProtectionScope.CurrentUser,
            "The key-recovery protection scope is not supported.");
    }

    /// <summary>
    /// Validates every component and enforces the required component counts,
    /// unique component identities and vault key-lineage relationship.
    /// </summary>
    /// <param name="manifest">
    /// The manifest whose component inventory is being validated.
    /// </param>
    private static void ValidateComponents(
        VaultBackupManifest manifest)
    {
        if (manifest.Components is not { } components)
        {
            throw new InvalidDataException(
                "The vault backup component inventory is required.");
        }

        EnsureValid(
            components.Count > 0,
            "The vault backup component inventory must not be empty.");

        HashSet<string> relativePaths =
            new(StringComparer.OrdinalIgnoreCase);

        HashSet<Guid> documentIds =
            [];

        int databaseSnapshotCount = 0;
        int documentKeyRecoveryCount = 0;
        int databaseKeyRecoveryCount = 0;

        Guid? documentKeyId = null;
        Guid? databaseKeyId = null;

        foreach (VaultBackupComponentDescriptor? candidate in components)
        {
            if (candidate is null)
            {
                throw new InvalidDataException(
                    "The vault backup component inventory contains a null component.");
            }

            VaultBackupComponentDescriptor component =
                candidate;

            string relativePath =
                ValidateComponentMetadata(
                    component);

            EnsureValid(
                relativePaths.Add(relativePath),
                "The vault backup component inventory contains duplicate paths.");

            switch (component.Kind)
            {
                case VaultBackupComponentKind.DatabaseSnapshot:
                    databaseSnapshotCount++;

                    ValidateDatabaseSnapshotComponent(
                        component);

                    break;

                case VaultBackupComponentKind.DocumentArtifact:
                    ValidateDocumentArtifactComponent(
                        component,
                        documentIds);

                    break;

                case VaultBackupComponentKind.DocumentEncryptionKeyRecovery:
                    documentKeyRecoveryCount++;

                    documentKeyId =
                        ValidateKeyRecoveryComponent(
                            component,
                            "document",
                            VaultBackupComponentPaths.DocumentEncryptionKeyRecovery);

                    break;

                case VaultBackupComponentKind.DatabaseEncryptionKeyRecovery:
                    databaseKeyRecoveryCount++;

                    databaseKeyId =
                        ValidateKeyRecoveryComponent(
                            component,
                            "database",
                            VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery);

                    break;

                default:
                    throw new InvalidDataException(
                        "The vault backup contains an unsupported component kind.");
            }
        }

        EnsureValid(
            databaseSnapshotCount == 1,
            "The vault backup must contain exactly one database snapshot.");

        EnsureValid(
            documentKeyRecoveryCount == 1,
            "The vault backup must contain exactly one document-key recovery component.");

        EnsureValid(
            databaseKeyRecoveryCount == 1,
            "The vault backup must contain exactly one database-key recovery component.");

        // Extract the validated nullable identities explicitly so the
        // compiler can verify that both values are available.
        Guid resolvedDocumentKeyId =
            documentKeyId
            ?? throw new InvalidDataException(
                "The document key identity is required.");

        Guid resolvedDatabaseKeyId =
            databaseKeyId
            ?? throw new InvalidDataException(
                "The database key identity is required.");

        EnsureValid(
            resolvedDocumentKeyId != resolvedDatabaseKeyId,
            "Document and database encryption keys must have distinct identities.");

        string expectedVaultIdentity =
            VaultBackupIdentity.Create(
                resolvedDocumentKeyId,
                resolvedDatabaseKeyId);

        // Key-purpose ordering is significant. Reversing the two key
        // identities must not produce an equivalent vault identity.
        EnsureValid(
            string.Equals(
                manifest.VaultIdentity,
                expectedVaultIdentity,
                StringComparison.OrdinalIgnoreCase),
            "The vault identity does not match the document and database key identities.");
    }

    /// <summary>
    /// Validates common component metadata independently of component kind
    /// and returns the validated relative path.
    /// </summary>
    /// <param name="component">
    /// The component whose common metadata is being validated.
    /// </param>
    /// <returns>
    /// The validated canonical relative path.
    /// </returns>
    private static string ValidateComponentMetadata(
        VaultBackupComponentDescriptor component)
    {
        string relativePath =
            ValidateRelativePath(
                component.RelativePath);

        EnsureValid(
            component.SizeBytes > 0,
            "Vault backup component sizes must be greater than zero.");

        EnsureValid(
            IsSha256(component.Sha256),
            "Every vault backup component must contain a valid SHA-256 digest.");

        return relativePath;
    }

    /// <summary>
    /// Validates the metadata and canonical location specific to the
    /// database snapshot component.
    /// </summary>
    /// <param name="component">
    /// The database snapshot component to validate.
    /// </param>
    private static void ValidateDatabaseSnapshotComponent(
        VaultBackupComponentDescriptor component)
    {
        EnsureValid(
            string.Equals(
                component.RelativePath,
                VaultBackupComponentPaths.DatabaseSnapshot,
                StringComparison.Ordinal),
            "The database snapshot component must use its canonical relative path.");

        EnsureValid(
            component.DocumentId is null,
            "A database snapshot component must not contain a document identity.");

        EnsureValid(
            component.KeyId is null && component.KeyVersion is null,
            "A database snapshot component must not contain key-recovery metadata.");
    }

    /// <summary>
    /// Validates a document artifact component, its canonical location,
    /// and its unique non-empty document identity.
    /// </summary>
    /// <param name="component">
    /// The document artifact component to validate.
    /// </param>
    /// <param name="documentIds">
    /// The set used to reject duplicate document identities.
    /// </param>
    private static void ValidateDocumentArtifactComponent(
        VaultBackupComponentDescriptor component,
        HashSet<Guid> documentIds)
    {
        if (component.DocumentId is not Guid documentId
            || documentId == Guid.Empty)
        {
            throw new InvalidDataException(
                "A document artifact component must contain a non-empty document identity.");
        }

        string expectedRelativePath =
            VaultBackupComponentPaths.GetDocumentArtifactPath(
                documentId);

        // The database document identity determines the canonical artifact
        // location; a supplied path must never redefine that identity.
        EnsureValid(
            string.Equals(
                component.RelativePath,
                expectedRelativePath,
                StringComparison.Ordinal),
            "A document artifact component must use the canonical path derived from its document identity.");

        EnsureValid(
            component.KeyId is null && component.KeyVersion is null,
            "A document artifact component must not contain key-recovery metadata.");

        EnsureValid(
            documentIds.Add(documentId),
            "The vault backup contains duplicate document identities.");
    }

    /// <summary>
    /// Validates a protected key-recovery component, its canonical location,
    /// and its non-empty key identity.
    /// </summary>
    /// <param name="component">
    /// The protected key-recovery component to validate.
    /// </param>
    /// <param name="keyPurpose">
    /// The key purpose used to produce a meaningful validation error.
    /// </param>
    /// <param name="expectedRelativePath">
    /// The canonical relative path required for this key purpose.
    /// </param>
    /// <returns>
    /// The validated key identity.
    /// </returns>
    private static Guid ValidateKeyRecoveryComponent(
        VaultBackupComponentDescriptor component,
        string keyPurpose,
        string expectedRelativePath)
    {
        EnsureValid(
            string.Equals(
                component.RelativePath,
                expectedRelativePath,
                StringComparison.Ordinal),
            $"The {keyPurpose} key-recovery component must use its canonical relative path.");

        EnsureValid(
            component.DocumentId is null,
            $"The {keyPurpose} key-recovery component must not contain a document identity.");

        if (component.KeyId is not Guid keyId || keyId == Guid.Empty)
        {
            throw new InvalidDataException(
                $"The {keyPurpose} key-recovery component must contain a non-empty key identity.");
        }

        if (component.KeyVersion is not int keyVersion || keyVersion < 0)
        {
            throw new InvalidDataException(
                $"The {keyPurpose} key-recovery component must contain a non-negative key version.");
        }

        // Version zero is intentionally accepted for legacy protected key payloads.
        return keyId;
    }

    /// <summary>
    /// Validates that a component path is a safe canonical relative path
    /// suitable for the Windows vault backup format.
    /// </summary>
    /// <param name="relativePath">
    /// The component path to validate.
    /// </param>
    /// <returns>
    /// The validated relative path.
    /// </returns>
    private static string ValidateRelativePath(
        string? relativePath)
    {
        if (string.IsNullOrWhiteSpace(relativePath))
        {
            throw new InvalidDataException(
                "Vault backup component paths must not be empty.");
        }

        // Assign only after the null and whitespace check so all subsequent
        // path operations use a known non-null value.
        string path =
            relativePath;

        EnsureValid(
            !path.StartsWith('/'),
            "Vault backup component paths must be relative.");

        EnsureValid(
            !path.Contains('\\'),
            "Vault backup component paths must use forward-slash separators.");

        // A colon can introduce a drive-qualified path or an NTFS
        // alternate data stream, neither of which is valid in the manifest.
        EnsureValid(
            !path.Contains(':'),
            "Vault backup component paths must not contain drive or alternate-data-stream syntax.");

        string[] segments =
            path.Split('/');

        foreach (string segment in segments)
        {
            EnsureValid(
                segment.Length > 0 && segment is not "." and not "..",
                "Vault backup component paths must not contain empty or traversal segments.");

            EnsureValid(
                !segment.EndsWith(' ') && !segment.EndsWith('.'),
                "Vault backup component path segments must not end with a space or period.");

            foreach (char character in segment)
            {
                EnsureValid(
                    !char.IsControl(character)
                        && character is not '<'
                        and not '>'
                        and not '"'
                        and not '|'
                        and not '?'
                        and not '*',
                    "Vault backup component paths contain an invalid Windows file-name character.");
            }

            string deviceName =
                segment.Split('.')[0].TrimEnd(' ', '.');

            EnsureValid(
                !ReservedWindowsFileNames.Contains(deviceName),
                "Vault backup component paths must not use reserved Windows device names.");
        }

        return path;
    }

    /// <summary>
    /// Determines whether a value contains exactly 64 hexadecimal characters,
    /// which is the textual representation of a SHA-256 digest.
    /// </summary>
    /// <param name="value">
    /// The digest or identity value to inspect.
    /// </param>
    /// <returns>
    /// True when the value is a 64-character hexadecimal string; otherwise false.
    /// </returns>
    private static bool IsSha256(
        string? value)
    {
        return value is not null
            && value.Length == 64
            && value.All(Uri.IsHexDigit);
    }

    /// <summary>
    /// Throws an invalid-data exception when a manifest invariant is not met.
    /// </summary>
    /// <param name="condition">
    /// The condition that must be true.
    /// </param>
    /// <param name="message">
    /// The validation failure message.
    /// </param>
    private static void EnsureValid(
        bool condition,
        string message)
    {
        if (!condition)
        {
            throw new InvalidDataException(
                message);
        }
    }
}
