using DeskVault.Application.Documents.Chunking;
using DeskVault.Infrastructure.Persistence;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the deterministic SQLite document-chunk legacy eligibility
/// predicate before its integration into the EF Core query pipeline.
/// </summary>
/// <remarks>
/// These tests exercise the predicate directly through its CLR implementation.
/// EF Core translation and SQLite function registration are verified separately
/// by <see cref="SqliteDocumentChunkBackfillFunctionEfCoreTests"/>.
/// </remarks>
public sealed class SqliteDocumentChunkBackfillFunctionsTests
{
    /// <summary>
    /// Provides a deterministic document identity shared by the predicate tests.
    /// </summary>
    private static readonly Guid DocumentId =
        Guid.Parse(
            "aaaaaaaa-bbbb-cccc-dddd-eeeeeeeeeeee");

    /// <summary>
    /// Verifies that current processed chunks are excluded from
    /// the historical generation-zero transformation boundary.
    /// </summary>
    [Fact]
    public void IsLegacyChunk_WhenProcessingGenerationIsNonzero_ReturnsFalse()
    {
        // Arrange
        const long processingGeneration = 7L;

        // Act
        bool result =
            SqliteDocumentChunkBackfillFunctions.IsLegacyChunk(
                processingGeneration,
                Guid.Empty,
                DocumentId,
                0,
                string.Empty,
                "Current processed document chunk.");

        // Assert
        Assert.False(
            result,
            "Chunks outside generation zero must not be classified as legacy.");
    }

    /// <summary>
    /// Verifies that an incorrect logical identity is recognized
    /// even when the persisted content hash is already correct.
    /// </summary>
    [Fact]
    public void IsLegacyChunk_WhenLogicalIdentityDiffersAndContentHashIsCorrect_ReturnsTrue()
    {
        // Arrange
        const int order = 0;

        const string text =
            "Logical identity mismatch test.";

        string correctContentHash =
            DocumentChunkIdentity.ComputeContentHash(
                text);

        Guid expectedLogicalId =
            DocumentChunkIdentity.CreateLogicalId(
                DocumentId,
                order);

        Guid incorrectLogicalId =
            Guid.Empty;

        Assert.NotEqual(
            expectedLogicalId,
            incorrectLogicalId);

        // Act
        bool result =
            SqliteDocumentChunkBackfillFunctions.IsLegacyChunk(
                0L,
                incorrectLogicalId,
                DocumentId,
                order,
                correctContentHash,
                text);

        // Assert
        Assert.True(
            result,
            "An incorrect logical identity must require backfill even when the content hash is correct.");
    }

    /// <summary>
    /// Verifies that an incorrect logical identity short-circuits
    /// content-hash calculation.
    /// </summary>
    /// <remarks>
    /// Deliberately invalid content arguments ensure that the predicate
    /// returns based on the logical identity without evaluating either
    /// content argument.
    /// </remarks>
    [Fact]
    public void IsLegacyChunk_WhenLogicalIdentityDiffers_ShortCircuitsContentHashCalculation()
    {
        // Arrange
        const int order = 0;

        Guid expectedLogicalId =
            DocumentChunkIdentity.CreateLogicalId(
                DocumentId,
                order);

        Guid incorrectLogicalId =
            Guid.Empty;

        Assert.NotEqual(
            expectedLogicalId,
            incorrectLogicalId);

        // These deliberately invalid runtime values prove that the function
        // does not evaluate either content argument after an identity mismatch.
        string invalidContentHash = null!;
        string invalidText = null!;

        // Act
        bool result =
            SqliteDocumentChunkBackfillFunctions.IsLegacyChunk(
                0L,
                incorrectLogicalId,
                DocumentId,
                order,
                invalidContentHash,
                invalidText);

        // Assert
        Assert.True(
            result,
            "An incorrect logical identity must be sufficient to classify a chunk as legacy without evaluating its content.");
    }

    /// <summary>
    /// Verifies that a canonical logical identity with an incorrect
    /// content hash is independently recognized as legacy.
    /// </summary>
    [Fact]
    public void IsLegacyChunk_WhenContentHashDiffers_ReturnsTrue()
    {
        // Arrange
        const int order = 0;

        const string text =
            "Content identity mismatch test.";

        Guid logicalId =
            DocumentChunkIdentity.CreateLogicalId(
                DocumentId,
                order);

        string incorrectContentHash =
            string.Empty;

        // Act
        bool result =
            SqliteDocumentChunkBackfillFunctions.IsLegacyChunk(
                0L,
                logicalId,
                DocumentId,
                order,
                incorrectContentHash,
                text);

        // Assert
        Assert.True(
            result,
            "A canonical logical identity with an incorrect content hash must require backfill.");
    }

    /// <summary>
    /// Verifies that persisted content hashes use ordinal,
    /// case-sensitive comparison semantics.
    /// </summary>
    [Fact]
    public void IsLegacyChunk_WhenContentHashDiffersOnlyByCase_ReturnsTrue()
    {
        // Arrange
        const int order = 0;

        const string text =
            "Case-sensitive document chunk hash test.";

        string canonicalContentHash =
            DocumentChunkIdentity.ComputeContentHash(
                text);

        string uppercaseContentHash =
            canonicalContentHash.ToUpperInvariant();

        Assert.NotEqual(
            canonicalContentHash,
            uppercaseContentHash);

        Guid logicalId =
            DocumentChunkIdentity.CreateLogicalId(
                DocumentId,
                order);

        // Act
        bool result =
            SqliteDocumentChunkBackfillFunctions.IsLegacyChunk(
                0L,
                logicalId,
                DocumentId,
                order,
                uppercaseContentHash,
                text);

        // Assert
        Assert.True(
            result,
            "Content hashes that differ only by case must be treated as different values.");
    }

    /// <summary>
    /// Verifies that an already-canonical historical generation-zero
    /// chunk does not require another identity transformation.
    /// </summary>
    [Fact]
    public void IsLegacyChunk_WhenHistoricalChunkIsCanonical_ReturnsFalse()
    {
        // Arrange
        const int order = 2;

        const string text =
            "Already canonical historical document chunk.";

        Guid logicalId =
            DocumentChunkIdentity.CreateLogicalId(
                DocumentId,
                order);

        string contentHash =
            DocumentChunkIdentity.ComputeContentHash(
                text);

        // Act
        bool result =
            SqliteDocumentChunkBackfillFunctions.IsLegacyChunk(
                0L,
                logicalId,
                DocumentId,
                order,
                contentHash,
                text);

        // Assert
        Assert.False(
            result,
            "A canonical historical generation-zero chunk must not require backfill.");
    }
}
