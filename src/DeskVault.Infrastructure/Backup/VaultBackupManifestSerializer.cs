using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Serializes and deserializes versioned vault backup manifests.
/// </summary>
/// <remarks>
/// Serialization uses explicit camel-case property names and string enum
/// values. Unknown properties, numeric enum representations, comments and
/// trailing commas are rejected.
///
/// JSON deserialization establishes syntactic and schema-shape validity only.
/// Callers must invoke VaultBackupManifestValidator before trusting a
/// deserialized manifest.
/// </remarks>
public static class VaultBackupManifestSerializer
{
    private static readonly JsonSerializerOptions SerializerOptions =
        CreateSerializerOptions();

    /// <summary>
    /// Serializes a manifest into its UTF-8 JSON representation.
    /// </summary>
    /// <param name="manifest">
    /// The manifest to serialize.
    /// </param>
    /// <returns>
    /// The serialized UTF-8 JSON bytes.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The supplied manifest is null.
    /// </exception>
    public static byte[] Serialize(
        VaultBackupManifest manifest)
    {
        ArgumentNullException.ThrowIfNull(manifest);

        return JsonSerializer.SerializeToUtf8Bytes(
            manifest,
            SerializerOptions);
    }

    /// <summary>
    /// Deserializes a UTF-8 JSON manifest.
    /// </summary>
    /// <param name="utf8Json">
    /// The serialized manifest bytes.
    /// </param>
    /// <returns>
    /// The deserialized manifest.
    /// </returns>
    /// <exception cref="JsonException">
    /// The JSON is invalid, null, or contains an unsupported schema shape.
    /// </exception>
    public static VaultBackupManifest Deserialize(
        ReadOnlySpan<byte> utf8Json)
    {
        VaultBackupManifest? manifest =
            JsonSerializer.Deserialize<VaultBackupManifest>(
                utf8Json,
                SerializerOptions);

        return manifest ??
            throw new JsonException(
                "The vault backup manifest cannot be null.");
    }

    /// <summary>
    /// Creates the strict serialization configuration used by the manifest.
    /// </summary>
    /// <returns>
    /// The configured JSON serializer options.
    /// </returns>
    private static JsonSerializerOptions CreateSerializerOptions()
    {
        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            WriteIndented = true,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };

        options.Converters.Add(
            new JsonStringEnumConverter(
                JsonNamingPolicy.CamelCase,
                allowIntegerValues: false));

        return options;
    }
}
