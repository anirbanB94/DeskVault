using DeskVault.Infrastructure.Backup;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies that vault backup manifests satisfy the supported structural,
/// component inventory, path-safety, key-lineage and recovery invariants.
/// </summary>
public sealed class VaultBackupManifestValidatorTests
{
    /// <summary>
    /// Confirms that a complete manifest with the supported recovery
    /// metadata and component inventory is accepted.
    /// </summary>
    [Fact]
    public void Validate_WhenManifestSatisfiesContract_DoesNotThrow()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        // Act
        Exception? exception =
            Record.Exception(
                () => VaultBackupManifestValidator.Validate(
                    manifest));

        // Assert
        Assert.Null(exception);
    }

    /// <summary>
    /// Confirms that the descriptor validator accepts an inventory with no
    /// document-artifact entries.
    /// </summary>
    /// <remarks>
    /// This test validates manifest structure only. The backup/recovery
    /// workflow compares the declared inventory with document identities
    /// in the encrypted database snapshot.
    /// </remarks>
    [Fact]
    public void Validate_WhenNoDocumentArtifactComponentsAreDeclared_AcceptsManifest()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupManifest manifestWithoutDocumentArtifacts =
            manifest with
            {
                Components = [.. manifest.Components
                    .Where(
                        component => component.Kind
                            != VaultBackupComponentKind.DocumentArtifact)]
            };

        // Act
        Exception? exception =
            Record.Exception(
                () => VaultBackupManifestValidator.Validate(
                    manifestWithoutDocumentArtifacts));

        // Assert
        // The database snapshot and both key-recovery artifacts remain mandatory.
        // The actual database-to-artifact relationship is checked by the
        // backup/recovery workflow.
        Assert.Null(exception);
    }

    /// <summary>
    /// Confirms that a legacy key version of zero is accepted as part
    /// of the vault backup key-lineage contract.
    /// </summary>
    [Fact]
    public void Validate_WhenLegacyKeyVersionIsZero_AcceptsManifest()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        // Act
        Exception? exception =
            Record.Exception(
                () => VaultBackupManifestValidator.Validate(
                    manifest));

        // Assert
        Assert.Null(exception);

        Assert.Equal(
            0,
            manifest.Components[2].KeyVersion);
    }

    /// <summary>
    /// Confirms that a null manifest is rejected as an argument error.
    /// </summary>
    [Fact]
    public void Validate_WhenManifestIsNull_ThrowsArgumentNullException()
    {
        // Arrange
        // Act
        static void act() =>
            VaultBackupManifestValidator.Validate(
                null!);

        // Assert
        Assert.Throws<ArgumentNullException>(act);
    }

    /// <summary>
    /// Confirms that unsupported manifest format versions are rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenManifestFormatVersionIsUnsupported_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest() with
            {
                FormatVersion =
                    VaultBackupManifest.CurrentFormatVersion + 1
            };

        // Act and Assert
        AssertInvalid(
            manifest);
    }

    /// <summary>
    /// Confirms that an empty backup identity is rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenBackupIdIsEmpty_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest() with
            {
                BackupId = Guid.Empty
            };

        // Act and Assert
        AssertInvalid(
            manifest);
    }

    /// <summary>
    /// Confirms that malformed vault identities are rejected.
    /// </summary>
    /// <param name="vaultIdentity">
    /// The invalid vault identity supplied to the manifest.
    /// </param>
    [Theory]
    [InlineData("")]
    [InlineData("not-a-digest")]
    [InlineData("AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA")]
    [InlineData("GGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGG")]
    public void Validate_WhenVaultIdentityIsMalformed_ThrowsInvalidDataException(
        string vaultIdentity)
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest() with
            {
                VaultIdentity = vaultIdentity
            };

        // Act and Assert
        AssertInvalid(
            manifest);
    }

    /// <summary>
    /// Confirms that a well-formed vault identity which does not match
    /// the key identities is rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenVaultIdentityDoesNotMatchKeyIdentities_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest() with
            {
                VaultIdentity = new string('F', 64)
            };

        // Act and Assert
        AssertInvalid(
            manifest);
    }

    /// <summary>
    /// Confirms that timestamps with a non-zero UTC offset are rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenCreationTimestampIsNotUtc_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest() with
            {
                CreatedAtUtc =
                    new DateTimeOffset(
                        2026,
                        12,
                        1,
                        10,
                        0,
                        0,
                        TimeSpan.FromHours(5.5))
            };

        // Act and Assert
        AssertInvalid(
            manifest);
    }

    /// <summary>
    /// Confirms that the default timestamp is rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenCreationTimestampIsDefault_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest() with
            {
                CreatedAtUtc = default
            };

        // Act and Assert
        AssertInvalid(
            manifest);
    }

    /// <summary>
    /// Confirms that recovery targets outside the supported original
    /// Windows DPAPI CurrentUser context are rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenRecoveryTargetIsUnsupported_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest() with
            {
                RecoveryTarget =
                    (VaultBackupRecoveryTargetKind)999
            };

        // Act and Assert
        AssertInvalid(
            manifest);
    }

    /// <summary>
    /// Confirms that missing key-recovery metadata is rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenKeyRecoveryMetadataIsNull_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest() with
            {
                KeyRecovery = null!
            };

        // Act and Assert
        AssertInvalid(
            manifest);
    }

    /// <summary>
    /// Confirms that unsupported key-recovery metadata versions are rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenKeyRecoveryFormatVersionIsUnsupported_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest() with
            {
                KeyRecovery =
                    new VaultBackupKeyRecoveryMetadata
                    {
                        FormatVersion =
                            VaultBackupKeyRecoveryMetadata.CurrentFormatVersion + 1
                    }
            };

        // Act and Assert
        AssertInvalid(
            manifest);
    }

    /// <summary>
    /// Confirms that unsupported key-protection mechanisms are rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenProtectionKindIsUnsupported_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest() with
            {
                KeyRecovery =
                    new VaultBackupKeyRecoveryMetadata
                    {
                        ProtectionKind =
                            (VaultBackupKeyProtectionKind)999
                    }
            };

        // Act and Assert
        AssertInvalid(
            manifest);
    }

    /// <summary>
    /// Confirms that unsupported key-protection scopes are rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenProtectionScopeIsUnsupported_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest() with
            {
                KeyRecovery =
                    new VaultBackupKeyRecoveryMetadata
                    {
                        ProtectionScope =
                            (VaultBackupKeyProtectionScope)999
                    }
            };

        // Act and Assert
        AssertInvalid(
            manifest);
    }

    /// <summary>
    /// Confirms that a null component inventory is rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenComponentInventoryIsNull_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest() with
            {
                Components = null!
            };

        // Act and Assert
        AssertInvalid(
            manifest);
    }

    /// <summary>
    /// Confirms that a component inventory containing a null entry is rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenComponentInventoryContainsNull_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor[] components =
            [.. manifest.Components];

        components[0] = null!;

        // Act
        VaultBackupManifest invalidManifest =
            manifest with
            {
                Components = components
            };

        // Assert
        AssertInvalid(
            invalidManifest);
    }

    /// <summary>
    /// Confirms that the database snapshot is mandatory.
    /// </summary>
    [Fact]
    public void Validate_WhenDatabaseSnapshotIsMissing_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupManifest invalidManifest =
            manifest with
            {
                Components = [.. manifest.Components
                    .Where(
                        component => component.Kind
                            != VaultBackupComponentKind.DatabaseSnapshot)]
            };

        // Act and Assert
        AssertInvalid(
            invalidManifest);
    }

    /// <summary>
    /// Confirms that multiple database snapshot components are rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenMultipleDatabaseSnapshotsExist_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor duplicateSnapshot =
            manifest.Components[0] with
            {
                RelativePath = VaultBackupComponentPaths.DatabaseSnapshot
            };

        VaultBackupManifest invalidManifest =
            manifest with
            {
                Components = [.. manifest.Components, duplicateSnapshot]
            };

        // Act and Assert
        AssertInvalid(
            invalidManifest);
    }

    /// <summary>
    /// Confirms that a database snapshot must use its canonical relative path.
    /// </summary>
    [Fact]
    public void Validate_WhenDatabaseSnapshotPathIsNotCanonical_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[0] with
            {
                RelativePath = "Database/alternate.db"
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                0,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that document-key recovery metadata is mandatory.
    /// </summary>
    [Fact]
    public void Validate_WhenDocumentKeyRecoveryComponentIsMissing_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupManifest invalidManifest =
            manifest with
            {
                Components = [.. manifest.Components
                    .Where(
                        component => component.Kind
                            != VaultBackupComponentKind.DocumentEncryptionKeyRecovery)]
            };

        // Act and Assert
        AssertInvalid(
            invalidManifest);
    }

    /// <summary>
    /// Confirms that database-key recovery metadata is mandatory.
    /// </summary>
    [Fact]
    public void Validate_WhenDatabaseKeyRecoveryComponentIsMissing_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupManifest invalidManifest =
            manifest with
            {
                Components = [.. manifest.Components
                    .Where(
                        component => component.Kind
                            != VaultBackupComponentKind.DatabaseEncryptionKeyRecovery)]
            };

        // Act and Assert
        AssertInvalid(
            invalidManifest);
    }

    /// <summary>
    /// Confirms that duplicate key-recovery components are rejected.
    /// </summary>
    /// <param name="componentIndex">
    /// The index of the key-recovery component to duplicate.
    /// </param>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Validate_WhenKeyRecoveryComponentIsDuplicated_ThrowsInvalidDataException(
        int componentIndex)
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor duplicate =
            manifest.Components[componentIndex] with
            {
                RelativePath = manifest.Components[componentIndex].RelativePath
            };

        VaultBackupManifest invalidManifest =
            manifest with
            {
                Components = [.. manifest.Components, duplicate]
            };

        // Act and Assert
        AssertInvalid(
            invalidManifest);
    }

    /// <summary>
    /// Confirms that unsupported component kinds are rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenComponentKindIsUnsupported_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[0] with
            {
                Kind = (VaultBackupComponentKind)999
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                0,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that component paths which are empty, rooted, traversing,
    /// non-canonical or invalid for Windows are rejected.
    /// </summary>
    /// <param name="relativePath">
    /// The unsafe or non-canonical component path.
    /// </param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("/rooted/file.db")]
    [InlineData("C:/rooted/file.db")]
    [InlineData(@"Database\file.db")]
    [InlineData("../outside.db")]
    [InlineData("Database/../outside.db")]
    [InlineData("./file.db")]
    [InlineData("Database//file.db")]
    [InlineData("Database/file.db/")]
    [InlineData("Security/master.key:stream")]
    [InlineData("Database/file?.db")]
    [InlineData("Documents/CON.txt")]
    [InlineData("Documents/file.")]
    [InlineData("Documents/file ")]
    public void Validate_WhenComponentPathIsUnsafe_ThrowsInvalidDataException(
        string? relativePath)
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[0] with
            {
                RelativePath = relativePath!
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                0,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that case-insensitive duplicate component paths are rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenComponentPathsDifferOnlyByCase_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor duplicatePathComponent =
            manifest.Components[1] with
            {
                RelativePath = manifest.Components[0].RelativePath.ToLowerInvariant()
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                1,
                duplicatePathComponent));
    }

    /// <summary>
    /// Confirms that duplicate document identities produce a duplicate
    /// canonical artifact path and are rejected from the component inventory.
    /// </summary>
    [Fact]
    public void Validate_WhenDocumentIdentityIsDuplicated_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        Guid documentId =
            manifest.Components[1].DocumentId
            ?? throw new InvalidOperationException(
                "The valid document fixture must contain a document identity.");

        // Canonical paths are derived from document IDs, so a duplicate
        // identity necessarily produces a duplicate relative path.
        VaultBackupComponentDescriptor duplicateDocument =
            manifest.Components[1] with
            {
                RelativePath =
                    VaultBackupComponentPaths.GetDocumentArtifactPath(
                        documentId)
            };

        VaultBackupManifest invalidManifest =
            manifest with
            {
                Components = [.. manifest.Components, duplicateDocument]
            };

        // Act and Assert
        AssertInvalid(
            invalidManifest);
    }

    /// <summary>
    /// Confirms that zero and negative component sizes are rejected.
    /// </summary>
    /// <param name="sizeBytes">
    /// The invalid component size to validate.
    /// </param>
    [Theory]
    [InlineData(0L)]
    [InlineData(-1L)]
    public void Validate_WhenComponentSizeIsNotPositive_ThrowsInvalidDataException(
        long sizeBytes)
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[0] with
            {
                SizeBytes = sizeBytes
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                0,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that component SHA-256 metadata must contain exactly
    /// 64 hexadecimal characters.
    /// </summary>
    /// <param name="sha256">
    /// The malformed digest supplied to the component.
    /// </param>
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ABC")]
    [InlineData("GGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGGG")]
    public void Validate_WhenComponentSha256IsMalformed_ThrowsInvalidDataException(
        string? sha256)
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[0] with
            {
                Sha256 = sha256!
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                0,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that a database snapshot cannot carry document or key identities.
    /// </summary>
    [Fact]
    public void Validate_WhenDatabaseSnapshotContainsForeignIdentityMetadata_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[0] with
            {
                DocumentId = Guid.NewGuid()
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                0,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that document artifacts require a non-empty document identity.
    /// </summary>
    [Fact]
    public void Validate_WhenDocumentArtifactIdentityIsMissing_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[1] with
            {
                DocumentId = null
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                1,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that a document artifact path must be derived from
    /// its authoritative document identity.
    /// </summary>
    [Fact]
    public void Validate_WhenDocumentArtifactPathDoesNotMatchDocumentId_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[1] with
            {
                RelativePath =
                    VaultBackupComponentPaths.GetDocumentArtifactPath(
                        Guid.NewGuid())
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                1,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that an empty document identity is rejected.
    /// </summary>
    [Fact]
    public void Validate_WhenDocumentArtifactIdentityIsEmpty_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[1] with
            {
                DocumentId = Guid.Empty
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                1,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that document artifacts cannot contain key-recovery metadata.
    /// </summary>
    [Fact]
    public void Validate_WhenDocumentArtifactContainsKeyMetadata_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[1] with
            {
                KeyId = Guid.NewGuid(),
                KeyVersion = 1
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                1,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that key-recovery components cannot contain document identities.
    /// </summary>
    /// <param name="componentIndex">
    /// The index of the key-recovery component to modify.
    /// </param>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Validate_WhenKeyRecoveryComponentContainsDocumentIdentity_ThrowsInvalidDataException(
        int componentIndex)
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[componentIndex] with
            {
                DocumentId = Guid.NewGuid()
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                componentIndex,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that document and database key-recovery components require
    /// a key identity.
    /// </summary>
    /// <param name="componentIndex">
    /// The index of the key-recovery component to modify.
    /// </param>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Validate_WhenKeyIdentityIsMissing_ThrowsInvalidDataException(
        int componentIndex)
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[componentIndex] with
            {
                KeyId = null
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                componentIndex,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that empty key identities are rejected.
    /// </summary>
    /// <param name="componentIndex">
    /// The index of the key-recovery component to modify.
    /// </param>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Validate_WhenKeyIdentityIsEmpty_ThrowsInvalidDataException(
        int componentIndex)
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[componentIndex] with
            {
                KeyId = Guid.Empty
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                componentIndex,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that missing key versions are rejected.
    /// </summary>
    /// <param name="componentIndex">
    /// The index of the key-recovery component to modify.
    /// </param>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Validate_WhenKeyVersionIsMissing_ThrowsInvalidDataException(
        int componentIndex)
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[componentIndex] with
            {
                KeyVersion = null
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                componentIndex,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that negative key versions are rejected.
    /// </summary>
    /// <param name="componentIndex">
    /// The index of the key-recovery component to modify.
    /// </param>
    [Theory]
    [InlineData(2)]
    [InlineData(3)]
    public void Validate_WhenKeyVersionIsNegative_ThrowsInvalidDataException(
        int componentIndex)
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[componentIndex] with
            {
                KeyVersion = -1
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                componentIndex,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that each key-recovery component uses the canonical location
    /// associated with its key purpose.
    /// </summary>
    /// <param name="componentIndex">
    /// The index of the key-recovery component to modify.
    /// </param>
    /// <param name="relativePath">
    /// The incorrect relative path supplied to the component.
    /// </param>
    [Theory]
    [InlineData(2, "Security/unexpected-document-key.key")]
    [InlineData(3, "Security/unexpected-database-key.key")]
    public void Validate_WhenKeyRecoveryPathDoesNotMatchPurpose_ThrowsInvalidDataException(
        int componentIndex,
        string relativePath)
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidComponent =
            manifest.Components[componentIndex] with
            {
                RelativePath = relativePath
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                componentIndex,
                invalidComponent));
    }

    /// <summary>
    /// Confirms that document and database key identities cannot be equal.
    /// </summary>
    [Fact]
    public void Validate_WhenDocumentAndDatabaseKeyIdsAreEqual_ThrowsInvalidDataException()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateValidManifest();

        VaultBackupComponentDescriptor invalidDatabaseKeyComponent =
            manifest.Components[3] with
            {
                KeyId = manifest.Components[2].KeyId
            };

        // Act and Assert
        AssertInvalid(
            WithComponent(
                manifest,
                3,
                invalidDatabaseKeyComponent));
    }

    /// <summary>
    /// Creates a complete representative manifest satisfying all current
    /// vault backup component and key-lineage requirements.
    /// </summary>
    /// <returns>
    /// A valid manifest with one database snapshot, one document artifact
    /// and both protected key-recovery artifacts.
    /// </returns>
    private static VaultBackupManifest CreateValidManifest()
    {
        Guid documentKeyId =
            Guid.Parse("11111111-1111-1111-1111-111111111111");

        Guid databaseKeyId =
            Guid.Parse("22222222-2222-2222-2222-222222222222");

        Guid documentId =
            Guid.Parse("33333333-3333-3333-3333-333333333333");

        return new VaultBackupManifest
        {
            FormatVersion =
                VaultBackupManifest.CurrentFormatVersion,

            BackupId =
                Guid.Parse("44444444-4444-4444-4444-444444444444"),

            VaultIdentity =
                VaultBackupIdentity.Create(
                    documentKeyId,
                    databaseKeyId),

            CreatedAtUtc =
                new DateTimeOffset(
                    2026,
                    12,
                    1,
                    10,
                    0,
                    0,
                    TimeSpan.Zero),

            RecoveryTarget =
                VaultBackupRecoveryTargetKind.OriginalWindowsDpapiCurrentUser,

            KeyRecovery =
                new VaultBackupKeyRecoveryMetadata
                {
                    FormatVersion =
                        VaultBackupKeyRecoveryMetadata.CurrentFormatVersion,

                    ProtectionKind =
                        VaultBackupKeyProtectionKind.WindowsDpapi,

                    ProtectionScope =
                        VaultBackupKeyProtectionScope.CurrentUser
                },

            Components =
            [
                new VaultBackupComponentDescriptor
                {
                    Kind =
                        VaultBackupComponentKind.DatabaseSnapshot,

                    RelativePath =
                        VaultBackupComponentPaths.DatabaseSnapshot,

                    SizeBytes =
                        4096,

                    Sha256 =
                        new string('A', 64)
                },

                new VaultBackupComponentDescriptor
                {
                    Kind =
                        VaultBackupComponentKind.DocumentArtifact,

                    RelativePath =
                        VaultBackupComponentPaths.GetDocumentArtifactPath(
                            documentId),

                    SizeBytes =
                        2048,

                    Sha256 =
                        new string('B', 64),

                    DocumentId =
                        documentId
                },

                new VaultBackupComponentDescriptor
                {
                    Kind =
                        VaultBackupComponentKind.DocumentEncryptionKeyRecovery,

                    RelativePath =
                        VaultBackupComponentPaths.DocumentEncryptionKeyRecovery,

                    SizeBytes =
                        58,

                    Sha256 =
                        new string('C', 64),

                    KeyId =
                        documentKeyId,

                    // Legacy protected key payloads use version zero.
                    KeyVersion =
                        0
                },

                new VaultBackupComponentDescriptor
                {
                    Kind =
                        VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,

                    RelativePath =
                        VaultBackupComponentPaths.DatabaseEncryptionKeyRecovery,

                    SizeBytes =
                        58,

                    Sha256 =
                        new string('D', 64),

                    KeyId =
                        databaseKeyId,

                    KeyVersion =
                        1
                }
            ]
        };
    }

    /// <summary>
    /// Replaces one component in a manifest while preserving the remaining
    /// component inventory for focused validation tests.
    /// </summary>
    /// <param name="manifest">
    /// The source manifest.
    /// </param>
    /// <param name="componentIndex">
    /// The zero-based component index to replace.
    /// </param>
    /// <param name="replacement">
    /// The replacement component.
    /// </param>
    /// <returns>
    /// A copy of the manifest containing the replacement component.
    /// </returns>
    private static VaultBackupManifest WithComponent(
        VaultBackupManifest manifest,
        int componentIndex,
        VaultBackupComponentDescriptor replacement)
    {
        VaultBackupComponentDescriptor[] components =
            [.. manifest.Components];

        components[componentIndex] =
            replacement;

        return manifest with
        {
            Components = components
        };
    }

    /// <summary>
    /// Asserts that the validator rejects a manifest with invalid data.
    /// </summary>
    /// <param name="manifest">
    /// The invalid manifest to validate.
    /// </param>
    private static void AssertInvalid(
        VaultBackupManifest manifest)
    {
        Assert.Throws<InvalidDataException>(
            () => VaultBackupManifestValidator.Validate(
                manifest));
    }
}
