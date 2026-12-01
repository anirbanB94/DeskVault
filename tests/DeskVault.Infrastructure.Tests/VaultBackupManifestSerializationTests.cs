using DeskVault.Infrastructure.Backup;
using System.Text;
using System.Text.Json;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the JSON serialization contract for vault backup manifests,
/// including canonical property names, enum representations and strict
/// rejection of unsupported JSON input.
/// </summary>
public sealed class VaultBackupManifestSerializationTests
{
    /// <summary>
    /// Confirms that serializing and deserializing a manifest preserves
    /// its metadata and complete component inventory.
    /// </summary>
    [Fact]
    public void SerializeAndDeserialize_PreservesManifestContract()
    {
        // Arrange
        VaultBackupManifest expectedManifest =
            CreateManifest();

        // Act
        byte[] serializedManifest =
            VaultBackupManifestSerializer.Serialize(
                expectedManifest);

        VaultBackupManifest actualManifest =
            VaultBackupManifestSerializer.Deserialize(
                serializedManifest);

        // Assert
        Assert.Equal(
            expectedManifest.FormatVersion,
            actualManifest.FormatVersion);

        Assert.Equal(
            expectedManifest.BackupId,
            actualManifest.BackupId);

        Assert.Equal(
            expectedManifest.VaultIdentity,
            actualManifest.VaultIdentity);

        Assert.Equal(
            expectedManifest.CreatedAtUtc,
            actualManifest.CreatedAtUtc);

        Assert.Equal(
            expectedManifest.RecoveryTarget,
            actualManifest.RecoveryTarget);

        Assert.Equal(
            expectedManifest.KeyRecovery,
            actualManifest.KeyRecovery);

        Assert.Equal(
            expectedManifest.Components.Count,
            actualManifest.Components.Count);

        for (int index = 0;
             index < expectedManifest.Components.Count;
             index++)
        {
            // Component ordering is preserved because it is part of the serialized inventory.
            Assert.Equal(
                expectedManifest.Components[index],
                actualManifest.Components[index]);
        }
    }

    /// <summary>
    /// Confirms that manifest JSON uses camel-case property names
    /// and string representations for enum values.
    /// </summary>
    [Fact]
    public void Serialize_UsesCanonicalPropertyNamesAndStringEnums()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateManifest();

        // Act
        byte[] serializedManifest =
            VaultBackupManifestSerializer.Serialize(
                manifest);

        using JsonDocument document =
            JsonDocument.Parse(
                new ReadOnlyMemory<byte>(serializedManifest));

        JsonElement root =
            document.RootElement;

        JsonElement components =
            root.GetProperty("components");

        JsonElement keyRecovery =
            root.GetProperty("keyRecovery");

        // Assert
        Assert.Equal(
            VaultBackupManifest.CurrentFormatVersion,
            root.GetProperty("formatVersion").GetInt32());

        Assert.Equal(
            "originalWindowsDpapiCurrentUser",
            root.GetProperty("recoveryTarget").GetString());

        Assert.Equal(
            "databaseSnapshot",
            components[0].GetProperty("kind").GetString());

        Assert.Equal(
            "documentArtifact",
            components[1].GetProperty("kind").GetString());

        Assert.Equal(
            "documentEncryptionKeyRecovery",
            components[2].GetProperty("kind").GetString());

        Assert.Equal(
            "databaseEncryptionKeyRecovery",
            components[3].GetProperty("kind").GetString());

        Assert.Equal(
            "windowsDpapi",
            keyRecovery.GetProperty("protectionKind").GetString());

        Assert.Equal(
            "currentUser",
            keyRecovery.GetProperty("protectionScope").GetString());
    }

    /// <summary>
    /// Confirms that deserialization rejects properties that are not
    /// part of the supported manifest schema.
    /// </summary>
    [Fact]
    public void Deserialize_WhenUnknownPropertyIsPresent_ThrowsJsonException()
    {
        // Arrange
        byte[] serializedManifest =
            VaultBackupManifestSerializer.Serialize(
                CreateManifest());

        // Convert to text only for the targeted JSON property replacement.
        string json =
            Encoding.UTF8.GetString(
                serializedManifest);

        string invalidJson =
            json.Replace(
                "\"backupId\"",
                "\"unsupportedProperty\"",
                StringComparison.Ordinal);

        byte[] invalidJsonBytes =
            Encoding.UTF8.GetBytes(
                invalidJson);

        // Act
        void act() =>
            VaultBackupManifestSerializer.Deserialize(
                invalidJsonBytes);

        // Assert
        Assert.Throws<JsonException>(act);
    }

    /// <summary>
    /// Confirms that deserialization rejects numeric enum values
    /// instead of silently accepting an alternative representation.
    /// </summary>
    [Fact]
    public void Deserialize_WhenRecoveryTargetIsNumeric_ThrowsJsonException()
    {
        // Arrange
        byte[] serializedManifest =
            VaultBackupManifestSerializer.Serialize(
                CreateManifest());

        // The contract requires named enum values so that the serialized
        // recovery target remains explicit and readable.
        string json =
            Encoding.UTF8.GetString(
                serializedManifest);

        string invalidJson =
            json.Replace(
                "\"originalWindowsDpapiCurrentUser\"",
                "1",
                StringComparison.Ordinal);

        byte[] invalidJsonBytes =
            Encoding.UTF8.GetBytes(
                invalidJson);

        // Act
        void act() =>
            VaultBackupManifestSerializer.Deserialize(
                invalidJsonBytes);

        // Assert
        Assert.Throws<JsonException>(act);
    }

    /// <summary>
    /// Confirms that a JSON null document is rejected instead of
    /// producing a manifest with an invalid object state.
    /// </summary>
    [Fact]
    public void Deserialize_WhenJsonRootIsNull_ThrowsJsonException()
    {
        // Arrange
        byte[] json =
            Encoding.UTF8.GetBytes("null");

        // Act
        void act() =>
            VaultBackupManifestSerializer.Deserialize(
                json);

        // Assert
        Assert.Throws<JsonException>(act);
    }

    /// <summary>
    /// Creates a representative manifest containing the database snapshot,
    /// a document artifact and both protected key-recovery artifacts.
    /// </summary>
    private static VaultBackupManifest CreateManifest()
    {
        // Fixed identities make this fixture deterministic and ensure that
        // the vault identity corresponds to the two key-recovery components.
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
                        "Database/DeskVault.db",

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
                        $"Documents/{documentId:N}.dvault",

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
                        "Security/master.key",

                    SizeBytes =
                        58,

                    Sha256 =
                        new string('C', 64),

                    KeyId =
                        documentKeyId,

                    // Version zero represents a supported legacy key payload.
                    KeyVersion =
                        0
                },

                new VaultBackupComponentDescriptor
                {
                    Kind =
                        VaultBackupComponentKind.DatabaseEncryptionKeyRecovery,

                    RelativePath =
                        "Security/database.key",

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
}
