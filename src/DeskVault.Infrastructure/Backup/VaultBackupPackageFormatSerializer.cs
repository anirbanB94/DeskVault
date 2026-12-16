using System.Text.Json;
using System.Text.Json.Serialization;

namespace DeskVault.Infrastructure.Backup;

/// <summary>
/// Serializes and deserializes the package-format descriptor using a strict UTF-8 JSON contract.
/// </summary>
/// <remarks>
/// The package descriptor contains only the package identifier and container
/// format version. The logical backup manifest remains the authority for the
/// protected component inventory and its integrity relationships.
///
/// Deserialization rejects duplicate root properties, unknown properties,
/// comments, trailing commas and case-variant property names. Semantic support
/// for the identifier and version is enforced separately by
/// <see cref="VaultBackupPackageFormatValidator"/>.
/// </remarks>
public static class VaultBackupPackageFormatSerializer
{
    /// <summary>
    /// Stores the strict JSON configuration shared by package-descriptor serialization operations.
    /// </summary>
    private static readonly JsonSerializerOptions SerializerOptions =
        CreateSerializerOptions();

    /// <summary>
    /// Serializes a package-format descriptor into its UTF-8 JSON representation.
    /// </summary>
    /// <param name="descriptor">The package-format descriptor to serialize.</param>
    /// <returns>The serialized descriptor bytes.</returns>
    /// <exception cref="ArgumentNullException">The supplied descriptor is null.</exception>
    public static byte[] Serialize(
        VaultBackupPackageFormatDescriptor descriptor)
    {
        ArgumentNullException.ThrowIfNull(descriptor);

        return JsonSerializer.SerializeToUtf8Bytes(
            descriptor,
            SerializerOptions);
    }

    /// <summary>
    /// Deserializes a package-format descriptor from UTF-8 JSON bytes.
    /// </summary>
    /// <param name="utf8Json">The descriptor JSON bytes read from the package.</param>
    /// <returns>The deserialized package-format descriptor.</returns>
    /// <exception cref="JsonException">
    /// The input is invalid JSON, contains duplicate or unsupported properties,
    /// or does not represent a package-format descriptor.
    /// </exception>
    public static VaultBackupPackageFormatDescriptor Deserialize(
        ReadOnlySpan<byte> utf8Json)
    {
        // System.Text.Json otherwise accepts duplicate properties and keeps the
        // last value. Reject ambiguity before the object is materialized.
        EnsureUniqueRootProperties(
            utf8Json);

        VaultBackupPackageFormatDescriptor? descriptor =
            JsonSerializer.Deserialize<VaultBackupPackageFormatDescriptor>(
                utf8Json,
                SerializerOptions);

        return descriptor ??
            throw new JsonException(
                "The package-format descriptor cannot be null.");
    }

    /// <summary>
    /// Rejects duplicate property names at the descriptor's root JSON object.
    /// </summary>
    /// <param name="utf8Json">The descriptor JSON bytes to inspect.</param>
    /// <exception cref="JsonException">
    /// The JSON root is not an object or contains a repeated root property name.
    /// </exception>
    private static void EnsureUniqueRootProperties(
        ReadOnlySpan<byte> utf8Json)
    {
        using JsonDocument document =
            JsonDocument.Parse(
                utf8Json.ToArray(),
                new JsonDocumentOptions
                {
                    AllowTrailingCommas = false,
                    CommentHandling = JsonCommentHandling.Disallow
                });

        if (document.RootElement.ValueKind != JsonValueKind.Object)
        {
            throw new JsonException(
                "The package-format descriptor must be a JSON object.");
        }

        HashSet<string> propertyNames =
            new(StringComparer.Ordinal);

        foreach (JsonProperty property in document.RootElement.EnumerateObject())
        {
            // Property-name comparison is ordinal because descriptor JSON uses
            // exact camel-case names and does not permit case-insensitive aliases.
            if (!propertyNames.Add(property.Name))
            {
                throw new JsonException(
                    "The package-format descriptor contains a duplicate property.");
            }
        }
    }

    /// <summary>
    /// Creates serializer options that enforce the canonical package-descriptor JSON representation.
    /// </summary>
    /// <returns>The strict JSON serializer configuration.</returns>
    private static JsonSerializerOptions CreateSerializerOptions()
    {
        return new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = false,
            WriteIndented = true,
            AllowTrailingCommas = false,
            ReadCommentHandling = JsonCommentHandling.Disallow,
            UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow
        };
    }
}
