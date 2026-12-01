using DeskVault.Infrastructure.Backup;
using System.Text;
using System.Text.Json;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the key-recovery metadata defaults and JSON contract,
/// including the supported DPAPI protection mechanism and user scope.
/// </summary>
public sealed class VaultBackupKeyRecoveryMetadataTests
{
    /// <summary>
    /// Confirms that new key-recovery metadata defaults to the supported
    /// Windows DPAPI CurrentUser protection context.
    /// </summary>
    [Fact]
    public void Constructor_UsesSupportedWindowsDpapiCurrentUserDefaults()
    {
        // Arrange
        VaultBackupKeyRecoveryMetadata metadata =
            new();

        // Act
        int formatVersion =
            metadata.FormatVersion;

        VaultBackupKeyProtectionKind protectionKind =
            metadata.ProtectionKind;

        VaultBackupKeyProtectionScope protectionScope =
            metadata.ProtectionScope;

        // Assert
        Assert.Equal(
            VaultBackupKeyRecoveryMetadata.CurrentFormatVersion,
            formatVersion);

        Assert.Equal(
            VaultBackupKeyProtectionKind.WindowsDpapi,
            protectionKind);

        Assert.Equal(
            VaultBackupKeyProtectionScope.CurrentUser,
            protectionScope);
    }

    /// <summary>
    /// Confirms that serializing and deserializing a manifest preserves
    /// its key-recovery protection metadata.
    /// </summary>
    [Fact]
    public void SerializeAndDeserialize_PreservesKeyRecoveryMetadata()
    {
        // Arrange
        VaultBackupKeyRecoveryMetadata expectedMetadata =
            new()
            {
                FormatVersion =
                    VaultBackupKeyRecoveryMetadata.CurrentFormatVersion,

                ProtectionKind =
                    VaultBackupKeyProtectionKind.WindowsDpapi,

                ProtectionScope =
                    VaultBackupKeyProtectionScope.CurrentUser
            };

        VaultBackupManifest manifest =
            CreateManifest(
                expectedMetadata);

        // Act
        byte[] serializedManifest =
            VaultBackupManifestSerializer.Serialize(
                manifest);

        VaultBackupManifest actualManifest =
            VaultBackupManifestSerializer.Deserialize(
                serializedManifest);

        // Assert
        Assert.Equal(
            expectedMetadata,
            actualManifest.KeyRecovery);
    }

    /// <summary>
    /// Confirms that key-recovery metadata uses the canonical string
    /// representations for its protection mechanism and scope.
    /// </summary>
    [Fact]
    public void Serialize_UsesCanonicalStringValuesForProtectionMetadata()
    {
        // Arrange
        VaultBackupManifest manifest =
            CreateManifest(
                new VaultBackupKeyRecoveryMetadata());

        // Act
        byte[] serializedManifest =
            VaultBackupManifestSerializer.Serialize(
                manifest);

        using JsonDocument document =
            JsonDocument.Parse(
                new ReadOnlyMemory<byte>(serializedManifest));

        JsonElement keyRecovery =
            document.RootElement.GetProperty("keyRecovery");

        // Assert
        Assert.Equal(
            VaultBackupKeyRecoveryMetadata.CurrentFormatVersion,
            keyRecovery.GetProperty("formatVersion").GetInt32());

        Assert.Equal(
            "windowsDpapi",
            keyRecovery.GetProperty("protectionKind").GetString());

        Assert.Equal(
            "currentUser",
            keyRecovery.GetProperty("protectionScope").GetString());
    }

    /// <summary>
    /// Confirms that numeric values are rejected for key-protection enums.
    /// </summary>
    /// <param name="enumToken">
    /// The serialized enum token that is replaced with a numeric value.
    /// </param>
    [Theory]
    [InlineData("\"windowsDpapi\"")]
    [InlineData("\"currentUser\"")]
    public void Deserialize_RejectsNumericProtectionEnumValues(
        string enumToken)
    {
        // Arrange
        byte[] serializedManifest =
            VaultBackupManifestSerializer.Serialize(
                CreateManifest(
                    new VaultBackupKeyRecoveryMetadata()));

        // Convert the UTF-8 JSON to text only for the targeted token replacement.
        string json =
            Encoding.UTF8.GetString(
                serializedManifest);

        string invalidJson =
            json.Replace(
                enumToken,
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
    /// Confirms that unknown protection mechanism and scope names
    /// are rejected during deserialization.
    /// </summary>
    /// <param name="enumToken">
    /// The supported serialized enum token being replaced.
    /// </param>
    /// <param name="replacement">
    /// The unsupported enum token used to test strict deserialization.
    /// </param>
    [Theory]
    [InlineData("\"windowsDpapi\"", "\"unsupportedProvider\"")]
    [InlineData("\"currentUser\"", "\"unsupportedScope\"")]
    public void Deserialize_RejectsUnknownProtectionEnumValues(
        string enumToken,
        string replacement)
    {
        // Arrange
        byte[] serializedManifest =
            VaultBackupManifestSerializer.Serialize(
                CreateManifest(
                    new VaultBackupKeyRecoveryMetadata()));

        // Unknown values must not silently map to a default or alternative
        // protection context.
        string json =
            Encoding.UTF8.GetString(
                serializedManifest);

        string invalidJson =
            json.Replace(
                enumToken,
                replacement,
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
    /// Creates a minimal serializer input containing the supplied
    /// key-recovery metadata.
    /// </summary>
    /// <param name="keyRecovery">
    /// The key-recovery metadata to include in the manifest.
    /// </param>
    /// <returns>
    /// A manifest suitable for testing key-recovery serialization.
    /// </returns>
    private static VaultBackupManifest CreateManifest(
        VaultBackupKeyRecoveryMetadata keyRecovery)
    {
        // An empty component inventory is sufficient here because these
        // tests verify serialization, not manifest inventory validation.
        return new VaultBackupManifest
        {
            FormatVersion =
                VaultBackupManifest.CurrentFormatVersion,

            BackupId =
                Guid.Parse("44444444-4444-4444-4444-444444444444"),

            VaultIdentity =
                new string('A', 64),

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
                keyRecovery,

            Components =
                []
        };
    }
}
