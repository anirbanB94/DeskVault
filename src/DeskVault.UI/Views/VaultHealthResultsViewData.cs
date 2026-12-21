using DeskVault.Application.Vaults.Queries.AssessVaultHealth;

namespace DeskVault.UI.Views;

/// <summary>
/// Represents the immutable, presentation-safe content of a completed
/// vault-health assessment.
/// </summary>
/// <remarks>
/// The data contains only fixed UI descriptions and a diagnostic summary
/// created from controlled Application contract values. It never carries
/// raw exception details, provider output, paths, document identities,
/// database details, credentials or protected key material.
/// </remarks>
public sealed class VaultHealthResultsViewData
{
    /// <summary>
    /// Initializes the results data with safe content prepared by the
    /// health presentation mapper.
    /// </summary>
    /// <param name="state">The aggregate health state.</param>
    /// <param name="completeness">The independent assessment completeness.</param>
    /// <param name="stateHeading">The controlled overall health-state heading.</param>
    /// <param name="stateDescription">The safe description of the aggregate health state.</param>
    /// <param name="completenessDescription">The independent assessment-completeness description.</param>
    /// <param name="recommendedActionDescription">The aggregate controlled user recommendation.</param>
    /// <param name="detailsText">The safe findings, incomplete-source and startup-observation details.</param>
    /// <param name="diagnosticSummary">The controlled summary offered by the Copy action.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when a required presentation value is null, empty or whitespace.
    /// </exception>
    internal VaultHealthResultsViewData(
        VaultHealthState state,
        VaultHealthAssessmentCompleteness completeness,
        string stateHeading,
        string stateDescription,
        string completenessDescription,
        string recommendedActionDescription,
        string detailsText,
        string diagnosticSummary)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stateHeading);
        ArgumentException.ThrowIfNullOrWhiteSpace(stateDescription);
        ArgumentException.ThrowIfNullOrWhiteSpace(completenessDescription);
        ArgumentException.ThrowIfNullOrWhiteSpace(recommendedActionDescription);
        ArgumentException.ThrowIfNullOrWhiteSpace(detailsText);
        ArgumentException.ThrowIfNullOrWhiteSpace(diagnosticSummary);

        State = state;
        Completeness = completeness;
        StateHeading = stateHeading;
        StateDescription = stateDescription;
        CompletenessDescription = completenessDescription;
        RecommendedActionDescription = recommendedActionDescription;
        DetailsText = detailsText;
        DiagnosticSummary = diagnosticSummary;
    }

    /// <summary>
    /// Gets the aggregate health state used for semantic presentation.
    /// </summary>
    public VaultHealthState State { get; }

    /// <summary>
    /// Gets the independently calculated assessment completeness.
    /// </summary>
    public VaultHealthAssessmentCompleteness Completeness { get; }

    /// <summary>
    /// Gets the heading representing the aggregate health state.
    /// </summary>
    public string StateHeading { get; }

    /// <summary>
    /// Gets the safe description of the aggregate health state.
    /// </summary>
    public string StateDescription { get; }

    /// <summary>
    /// Gets the independent assessment-completeness description.
    /// </summary>
    public string CompletenessDescription { get; }

    /// <summary>
    /// Gets the aggregate controlled recommendation for continued vault use.
    /// </summary>
    public string RecommendedActionDescription { get; }

    /// <summary>
    /// Gets supplementary findings and lifecycle details without repeating
    /// the state, completeness or recommendation summary.
    /// </summary>
    public string DetailsText { get; }

    /// <summary>
    /// Gets the complete controlled diagnostic summary offered by the Copy action.
    /// </summary>
    public string DiagnosticSummary { get; }
}