using DeskVault.Application.Documents.Chunking;

namespace DeskVault.Infrastructure.Persistence;

/// <summary>
/// Provides deterministic SQLite-compatible predicates for legacy
/// document-chunk identity backfill queries.
/// </summary>
/// <remarks>
/// The function delegates identity and content-hash calculations to
/// the authoritative Application-layer implementation. It does not
/// introduce a separate persistence or identity algorithm.
/// </remarks>
public static class SqliteDocumentChunkBackfillFunctions
{
    /// <summary>
    /// Identifies the SQLite scalar function used to determine
    /// whether a persisted document chunk requires legacy backfill.
    /// </summary>
    public const string IsLegacyChunkFunctionName =
        "dv_is_legacy_document_chunk";

    /// <summary>
    /// Determines whether a persisted chunk belongs to the historical
    /// generation-zero backfill boundary and requires transformation.
    /// </summary>
    /// <param name="processingGeneration">
    /// The persisted processing generation of the chunk.
    /// </param>
    /// <param name="persistedChunkId">
    /// The logical identity currently stored in the database.
    /// </param>
    /// <param name="documentId">
    /// The identity of the source document.
    /// </param>
    /// <param name="order">
    /// The persisted position of the chunk within its document.
    /// </param>
    /// <param name="persistedContentHash">
    /// The content hash currently stored in the database.
    /// </param>
    /// <param name="text">
    /// The canonical persisted chunk text.
    /// </param>
    /// <returns>
    /// True when the generation-zero chunk requires transformation;
    /// otherwise, false.
    /// </returns>
    /// <remarks>
    /// Logical identity is checked before content identity. An incorrect
    /// logical identity immediately establishes legacy eligibility and
    /// avoids unnecessary content-hash calculation.
    ///
    /// Content hashes are compared using ordinal, case-sensitive
    /// semantics to preserve the established backfill contract.
    /// </remarks>
    public static bool IsLegacyChunk(
        long processingGeneration,
        Guid persistedChunkId,
        Guid documentId,
        int order,
        string persistedContentHash,
        string text)
    {
        // Only historical generation-zero rows can be eligible.
        if (processingGeneration != 0L)
        {
            return false;
        }

        Guid logicalId =
            DocumentChunkIdentity.CreateLogicalId(
                documentId,
                order);

        // Preserve logical-identity-first short-circuit evaluation.
        // Content hashing is unnecessary when the logical ID is invalid.
        if (persistedChunkId != logicalId)
        {
            return true;
        }

        string contentHash =
            DocumentChunkIdentity.ComputeContentHash(
                text);

        return !string.Equals(
            persistedContentHash,
            contentHash,
            StringComparison.Ordinal);
    }
}
