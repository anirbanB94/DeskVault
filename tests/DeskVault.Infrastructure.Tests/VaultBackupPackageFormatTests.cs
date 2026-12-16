using DeskVault.Infrastructure.Backup;
using System.Text;
using System.Text.Json;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the versioned package-format descriptor serialization and validation contract.
/// </summary>
/// <remarks>
/// These tests exercise deterministic, in-memory format logic. No external
/// dependency or filesystem boundary is involved, so mocking is not applicable.
/// Each test follows Arrange, Act and Assert to keep the contract under test explicit.
/// </remarks>
public sealed class VaultBackupPackageFormatTests
{
    /// <summary>
    /// Verifies that the current package descriptor survives a serialization round trip unchanged.
    /// </summary>
    [Fact]
    public void SerializeAndDeserialize_PreservesCurrentPackageDescriptor()
    {
        // Arrange
        VaultBackupPackageFormatDescriptor expectedDescriptor =
            VaultBackupPackageFormat.CreateCurrentDescriptor();

        // Act
        byte[] serializedDescriptor =
            VaultBackupPackageFormatSerializer.Serialize(
                expectedDescriptor);

        VaultBackupPackageFormatDescriptor actualDescriptor =
            VaultBackupPackageFormatSerializer.Deserialize(
                serializedDescriptor);

        // Assert
        Assert.Equal(
            expectedDescriptor,
            actualDescriptor);
    }

    /// <summary>
    /// Verifies that serialization uses the canonical JSON property names and current format values.
    /// </summary>
    [Fact]
    public void Serialize_UsesCanonicalPropertyNamesAndCurrentFormatValues()
    {
        // Arrange
        VaultBackupPackageFormatDescriptor descriptor =
            VaultBackupPackageFormat.CreateCurrentDescriptor();

        // Act
        byte[] serializedDescriptor =
            VaultBackupPackageFormatSerializer.Serialize(
                descriptor);

        using JsonDocument document =
            JsonDocument.Parse(
                serializedDescriptor);

        // Assert
        Assert.Equal(
            "DeskVault.VaultBackupPackage",
            document.RootElement.GetProperty("formatIdentifier").GetString());

        Assert.Equal(
            1,
            document.RootElement.GetProperty("formatVersion").GetInt32());

        Assert.Equal(
            2,
            document.RootElement.EnumerateObject().Count());
    }

    /// <summary>
    /// Verifies that the package-format descriptor uses stable canonical entry names.
    /// </summary>
    [Fact]
    public void PackageFormat_ExposesCanonicalDescriptorAndManifestEntryNames()
    {
        // Arrange
        const string expectedDescriptorEntryName = "format.json";
        const string expectedManifestEntryName = "manifest.json";

        // Act
        string actualDescriptorEntryName =
            VaultBackupPackageFormat.FormatDescriptorEntryName;

        string actualManifestEntryName =
            VaultBackupPackageFormat.ManifestEntryName;

        // Assert
        Assert.Equal(
            expectedDescriptorEntryName,
            actualDescriptorEntryName);

        Assert.Equal(
            expectedManifestEntryName,
            actualManifestEntryName);

        Assert.Equal(
            ".dvaultbackup",
            VaultBackupPackageFormat.PackageFileExtension);
    }

    /// <summary>
    /// Verifies that serialization rejects a null descriptor.
    /// </summary>
    [Fact]
    public void Serialize_WhenDescriptorIsNull_ThrowsArgumentNullException()
    {
        // Arrange
        VaultBackupPackageFormatDescriptor descriptor = null!;

        // Act
        void Act()
        {
            _ = VaultBackupPackageFormatSerializer.Serialize(descriptor);
        }

        // Assert
        Assert.Throws<ArgumentNullException>(
            Act);
    }

    /// <summary>
    /// Verifies that deserialization rejects repeated root property names rather than accepting the last value.
    /// </summary>
    [Fact]
    public void Deserialize_WhenRootPropertyIsDuplicated_ThrowsJsonException()
    {
        // Arrange
        byte[] serializedDescriptor =
            Encoding.UTF8.GetBytes(
                """
                {
                  "formatIdentifier": "DeskVault.VaultBackupPackage",
                  "formatIdentifier": "DeskVault.VaultBackupPackage",
                  "formatVersion": 1
                }
                """);

        // Act
        void Act()
        {
            _ = VaultBackupPackageFormatSerializer.Deserialize(serializedDescriptor);
        }

        // Assert
        Assert.Throws<JsonException>(
            Act);
    }

    /// <summary>
    /// Verifies that deserialization rejects JSON properties outside the descriptor schema.
    /// </summary>
    [Fact]
    public void Deserialize_WhenUnknownPropertyIsPresent_ThrowsJsonException()
    {
        // Arrange
        byte[] serializedDescriptor =
            Encoding.UTF8.GetBytes(
                """
                {
                  "formatIdentifier": "DeskVault.VaultBackupPackage",
                  "formatVersion": 1,
                  "componentInventory": []
                }
                """);

        // Act
        void Act()
        {
            _ = VaultBackupPackageFormatSerializer.Deserialize(serializedDescriptor);
        }

        // Assert
        Assert.Throws<JsonException>(
            Act);
    }

    /// <summary>
    /// Verifies that case-variant property names are not accepted as aliases for canonical JSON properties.
    /// </summary>
    [Fact]
    public void Deserialize_WhenPropertyNameUsesDifferentCase_ThrowsJsonException()
    {
        // Arrange
        byte[] serializedDescriptor =
            Encoding.UTF8.GetBytes(
                """
                {
                  "FormatIdentifier": "DeskVault.VaultBackupPackage",
                  "formatVersion": 1
                }
                """);

        // Act
        void Act()
        {
            _ = VaultBackupPackageFormatSerializer.Deserialize(serializedDescriptor);
        }

        // Assert
        Assert.Throws<JsonException>(
            Act);
    }

    /// <summary>
    /// Verifies that comments are rejected by the package descriptor JSON contract.
    /// </summary>
    [Fact]
    public void Deserialize_WhenJsonContainsComment_ThrowsJsonException()
    {
        // Arrange
        byte[] serializedDescriptor =
            Encoding.UTF8.GetBytes(
                """
                {
                  "formatIdentifier": "DeskVault.VaultBackupPackage", // not allowed
                  "formatVersion": 1
                }
                """);

        // Act
        void Act()
        {
            _ = VaultBackupPackageFormatSerializer.Deserialize(serializedDescriptor);
        }

        // Assert
        Assert.ThrowsAny<JsonException>(
            Act);
    }

    /// <summary>
    /// Verifies that trailing commas are rejected by the package descriptor JSON contract.
    /// </summary>
    [Fact]
    public void Deserialize_WhenJsonContainsTrailingComma_ThrowsJsonException()
    {
        // Arrange
        byte[] serializedDescriptor =
            Encoding.UTF8.GetBytes(
                """
                {
                  "formatIdentifier": "DeskVault.VaultBackupPackage",
                  "formatVersion": 1,
                }
                """);

        // Act
        void Act()
        {
            _ = VaultBackupPackageFormatSerializer.Deserialize(serializedDescriptor);
        }

        // Assert
        Assert.ThrowsAny<JsonException>(
            Act);
    }

    /// <summary>
    /// Verifies that non-object JSON roots are rejected.
    /// </summary>
    [Theory]
    [InlineData("null")]
    [InlineData("[]")]
    [InlineData("1")]
    [InlineData("\"descriptor\"")]
    public void Deserialize_WhenRootIsNotObject_ThrowsJsonException(
        string json)
    {
        // Arrange
        byte[] serializedDescriptor =
            Encoding.UTF8.GetBytes(json);

        // Act
        void Act()
        {
            _ = VaultBackupPackageFormatSerializer.Deserialize(serializedDescriptor);
        }

        // Assert
        Assert.Throws<JsonException>(
            Act);
    }

    /// <summary>
    /// Verifies that a descriptor with the current identifier and version passes semantic validation.
    /// </summary>
    [Fact]
    public void Validate_WhenDescriptorIsCurrent_DoesNotThrow()
    {
        // Arrange
        VaultBackupPackageFormatDescriptor descriptor =
            VaultBackupPackageFormat.CreateCurrentDescriptor();

        // Act
        Exception? validationFailure =
            Record.Exception(
                () => VaultBackupPackageFormatValidator.Validate(
                    descriptor));

        // Assert
        Assert.Null(validationFailure);
    }

    /// <summary>
    /// Verifies that identifiers not owned by DeskVault are rejected.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData("DeskVault.OtherFormat")]
    [InlineData("deskvault.vaultbackuppackage")]
    public void Validate_WhenFormatIdentifierIsNotExact_ThrowsInvalidDataException(
        string formatIdentifier)
    {
        // Arrange
        VaultBackupPackageFormatDescriptor descriptor =
            CreateValidDescriptor() with
            {
                FormatIdentifier = formatIdentifier
            };

        // Act
        void Act()
        {
            VaultBackupPackageFormatValidator.Validate(descriptor);
        }

        // Assert
        Assert.Throws<InvalidDataException>(
            Act);
    }

    /// <summary>
    /// Verifies that zero, negative and future package-format versions are rejected until explicitly supported.
    /// </summary>
    /// <param name="formatVersion">The unsupported package-container version.</param>
    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(2)]
    [InlineData(int.MaxValue)]
    public void Validate_WhenFormatVersionIsUnsupported_ThrowsInvalidDataException(
        int formatVersion)
    {
        // Arrange
        VaultBackupPackageFormatDescriptor descriptor =
            CreateValidDescriptor() with
            {
                FormatVersion = formatVersion
            };

        // Act
        void Act()
        {
            VaultBackupPackageFormatValidator.Validate(descriptor);
        }

        // Assert
        Assert.Throws<InvalidDataException>(
            Act);
    }

    /// <summary>
    /// Verifies that semantic validation rejects a null descriptor.
    /// </summary>
    [Fact]
    public void Validate_WhenDescriptorIsNull_ThrowsArgumentNullException()
    {
        // Arrange
        VaultBackupPackageFormatDescriptor descriptor = null!;

        // Act
        void Act()
        {
            VaultBackupPackageFormatValidator.Validate(descriptor);
        }

        // Assert
        Assert.Throws<ArgumentNullException>(
            Act);
    }

    /// <summary>
    /// Creates the current descriptor for use in focused format validation tests.
    /// </summary>
    /// <returns>A fresh descriptor containing the currently supported identifier and version.</returns>
    private static VaultBackupPackageFormatDescriptor CreateValidDescriptor()
    {
        return VaultBackupPackageFormat.CreateCurrentDescriptor();
    }
}
