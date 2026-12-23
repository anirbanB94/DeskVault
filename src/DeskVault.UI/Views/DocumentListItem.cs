namespace DeskVault.UI.Views;

/// <summary>
/// Represents the safe document metadata and independently mapped state
/// labels displayed in the MainForm document list.
/// </summary>
/// <param name="Id">The unique document identifier.</param>
/// <param name="FileName">The imported document filename.</param>
/// <param name="Type">The human-readable document type.</param>
/// <param name="Imported">The document import timestamp.</param>
/// <param name="ProcessingState">The approved processing-state display label.</param>
public sealed record DocumentListItem(
    Guid Id,
    string FileName,
    string Type,
    DateTimeOffset Imported,
    string ProcessingState)
{
    /// <summary>
    /// Gets the approved KeywordSearch availability display label.
    /// </summary>
    /// <remarks>
    /// This value is supplied independently from the processing-state label.
    /// The presenter populates it from the authoritative Application query result.
    /// </remarks>
    public string KeywordSearchAvailability { get; init; } =
        string.Empty;
}
