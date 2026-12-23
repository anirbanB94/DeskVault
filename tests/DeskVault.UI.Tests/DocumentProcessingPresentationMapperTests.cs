using DeskVault.Domain.Documents;
using DeskVault.UI.Mappers;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies the approved user-facing mappings for document processing
/// and KeywordSearch availability states.
/// </summary>
public sealed class DocumentProcessingPresentationMapperTests
{
    /// <summary>
    /// Verifies that every supported processing state has its approved
    /// human-readable presentation label.
    /// </summary>
    /// <param name="state">The processing state under test.</param>
    /// <param name="expectedLabel">The expected presentation label.</param>
    [Theory]
    [InlineData(DocumentProcessingState.NeverProcessed, "Never Processed")]
    [InlineData(DocumentProcessingState.Processing, "Processing")]
    [InlineData(DocumentProcessingState.Succeeded, "Succeeded")]
    [InlineData(DocumentProcessingState.Failed, "Failed")]
    [InlineData(DocumentProcessingState.Cancelled, "Cancelled")]
    public void MapProcessingState_WithSupportedState_ReturnsHumanReadableLabel(
        DocumentProcessingState state,
        string expectedLabel)
    {
        // Arrange
        DocumentProcessingState processingState = state;

        // Act
        string actualLabel =
            DocumentProcessingPresentationMapper.MapProcessingState(
                processingState);

        // Assert
        Assert.Equal(expectedLabel, actualLabel);
    }

    /// <summary>
    /// Verifies that an unsupported processing state cannot silently
    /// fall back to its internal enum identifier.
    /// </summary>
    [Fact]
    public void MapProcessingState_WithUndefinedValue_ThrowsArgumentOutOfRangeException()
    {
        // Arrange
        DocumentProcessingState undefinedState =
            (DocumentProcessingState)int.MaxValue;

        // Act
        void act() =>
            DocumentProcessingPresentationMapper.MapProcessingState(
                undefinedState);

        // Assert
        Assert.Throws<ArgumentOutOfRangeException>(act);
    }

    /// <summary>
    /// Verifies that every supported KeywordSearch availability state
    /// has its approved human-readable presentation label.
    /// </summary>
    /// <param name="state">The availability state under test.</param>
    /// <param name="expectedLabel">The expected presentation label.</param>
    [Theory]
    [InlineData(DocumentKnowledgeAvailabilityState.Unavailable, "Unavailable")]
    [InlineData(DocumentKnowledgeAvailabilityState.Available, "Available")]
    [InlineData(DocumentKnowledgeAvailabilityState.Stale, "Stale")]
    [InlineData(DocumentKnowledgeAvailabilityState.Failed, "Failed")]
    public void MapKeywordSearchAvailability_WithSupportedState_ReturnsHumanReadableLabel(
        DocumentKnowledgeAvailabilityState state,
        string expectedLabel)
    {
        // Arrange
        DocumentKnowledgeAvailabilityState availabilityState = state;

        // Act
        string actualLabel =
            DocumentProcessingPresentationMapper.MapKeywordSearchAvailability(
                availabilityState);

        // Assert
        Assert.Equal(expectedLabel, actualLabel);
    }

    /// <summary>
    /// Verifies that an unsupported KeywordSearch availability state
    /// cannot silently fall back to its internal enum identifier.
    /// </summary>
    [Fact]
    public void MapKeywordSearchAvailability_WithUndefinedValue_ThrowsArgumentOutOfRangeException()
    {
        // Arrange
        DocumentKnowledgeAvailabilityState undefinedState =
            (DocumentKnowledgeAvailabilityState)int.MaxValue;

        // Act
        void act() =>
            DocumentProcessingPresentationMapper.MapKeywordSearchAvailability(
                undefinedState);

        // Assert
        Assert.Throws<ArgumentOutOfRangeException>(act);
    }
}
