namespace DeskVault.Application.Documents.Queries.ReconcileDocumentArtifacts;

/// <summary>
/// Represents the findings produced by one document-artifact reconciliation scan.
/// </summary>
/// <remarks>
/// <see cref="IsComplete"/> is false when a coordinated candidate could not
/// be assessed because its lifecycle lease or current artifact-ownership
/// evidence was unavailable. Findings already established for other documents
/// remain available to the caller.
/// </remarks>
public sealed record ReconcileDocumentArtifactsResult(
    IReadOnlyList<DocumentArtifactReconciliationResult> Findings)
{
    /// <summary>
    /// Gets whether the reconciliation scan assessed every candidate required
    /// by its selected mode.
    /// </summary>
    /// <remarks>
    /// A false value represents incomplete evidence, not a confirmed artifact
    /// inconsistency. Existing callers retain the historical complete default.
    /// </remarks>
    public bool IsComplete { get; init; } = true;
}