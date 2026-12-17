namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Represents the immutable outcome produced by one vault-health evidence source.
/// </summary>
/// <remarks>
/// Source completion is independent of the findings already established.
/// An incomplete source may contain verified findings which must be preserved
/// by the aggregate assessment.
/// The result contains only controlled identifiers and immutable finding values.
/// </remarks>
public sealed class VaultHealthSourceResult
{
    /// <summary>
    /// Initializes a source result with its identity, completion outcome and findings.
    /// </summary>
    /// <param name="sourceId">The stable identity of the source.</param>
    /// <param name="completion">Whether the source completed its check reliably.</param>
    /// <param name="findings">
    /// The findings established by the source, including verified findings from
    /// a source whose overall check is incomplete.
    /// </param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the source identity or completion value is undefined.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the findings collection is null.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// Thrown when the findings collection contains null entries or a finding
    /// attributed to another source.
    /// </exception>
    public VaultHealthSourceResult(
        VaultHealthSourceId sourceId,
        VaultHealthSourceCompletion completion,
        IEnumerable<VaultHealthFinding> findings)
    {
        SourceId = ValidateDefinedValue(
            sourceId,
            nameof(sourceId));

        Completion = ValidateDefinedValue(
            completion,
            nameof(completion));

        ArgumentNullException.ThrowIfNull(findings);

        VaultHealthFinding[] findingsSnapshot =
            [.. findings];

        if (findingsSnapshot.Any(static finding => finding is null))
        {
            throw new ArgumentException(
                "The findings collection cannot contain null entries.",
                nameof(findings));
        }

        if (findingsSnapshot.Any(
                finding => finding.SourceId != SourceId))
        {
            throw new ArgumentException(
                "Every finding must identify the source that produced this result.",
                nameof(findings));
        }

        Findings = Array.AsReadOnly(findingsSnapshot);
    }

    /// <summary>
    /// Gets the stable identity of the source that produced this result.
    /// </summary>
    public VaultHealthSourceId SourceId { get; }

    /// <summary>
    /// Gets whether this source completed its check reliably.
    /// </summary>
    public VaultHealthSourceCompletion Completion { get; }

    /// <summary>
    /// Gets the immutable snapshot of findings established by this source.
    /// </summary>
    public IReadOnlyList<VaultHealthFinding> Findings { get; }

    /// <summary>
    /// Ensures a contract enumeration contains a defined member.
    /// </summary>
    /// <typeparam name="TEnum">The enumeration type to validate.</typeparam>
    /// <param name="value">The enumeration value to validate.</param>
    /// <param name="parameterName">The constructor parameter name.</param>
    /// <returns>The validated enumeration value.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the supplied value is not a defined enumeration member.
    /// </exception>
    private static TEnum ValidateDefinedValue<TEnum>(
        TEnum value,
        string parameterName)
        where TEnum : struct, Enum
    {
        if (!Enum.IsDefined(value))
        {
            throw new ArgumentOutOfRangeException(
                parameterName,
                value,
                "The value must be a defined contract enumeration member.");
        }

        return value;
    }
}
