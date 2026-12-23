using DeskVault.Domain.Documents;

namespace DeskVault.UI.Mappers;

/// <summary>
/// Maps document-processing and KeywordSearch availability states to
/// approved, human-readable presentation labels.
/// </summary>
/// <remarks>
/// Processing execution state and knowledge availability are translated
/// independently. This mapper does not infer either state from the other,
/// document lifecycle status, or local presentation assumptions.
/// </remarks>
public static class DocumentProcessingPresentationMapper
{
    /// <summary>
    /// Maps a processing execution state to its approved UI label.
    /// </summary>
    /// <param name="state">The authoritative document-processing state.</param>
    /// <returns>The human-readable processing-state label.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the processing state has no approved UI mapping.
    /// </exception>
    public static string MapProcessingState(
        DocumentProcessingState state)
    {
        return state switch
        {
            DocumentProcessingState.NeverProcessed =>
                "Never Processed",

            DocumentProcessingState.Processing =>
                "Processing",

            DocumentProcessingState.Succeeded =>
                "Succeeded",

            DocumentProcessingState.Failed =>
                "Failed",

            DocumentProcessingState.Cancelled =>
                "Cancelled",

            _ => throw new ArgumentOutOfRangeException(
                nameof(state),
                state,
                "The processing state has no approved UI presentation.")
        };
    }

    /// <summary>
    /// Maps KeywordSearch knowledge availability to its approved UI label.
    /// </summary>
    /// <param name="state">The authoritative KeywordSearch availability state.</param>
    /// <returns>The human-readable KeywordSearch availability label.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the availability state has no approved UI mapping.
    /// </exception>
    public static string MapKeywordSearchAvailability(
        DocumentKnowledgeAvailabilityState state)
    {
        return state switch
        {
            DocumentKnowledgeAvailabilityState.Unavailable =>
                "Unavailable",

            DocumentKnowledgeAvailabilityState.Available =>
                "Available",

            DocumentKnowledgeAvailabilityState.Stale =>
                "Stale",

            DocumentKnowledgeAvailabilityState.Failed =>
                "Failed",

            _ => throw new ArgumentOutOfRangeException(
                nameof(state),
                state,
                "The KeywordSearch availability state has no approved UI presentation.")
        };
    }
}
