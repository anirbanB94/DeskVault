namespace DeskVault.Application.Vaults.Queries.AssessVaultHealth;

/// <summary>
/// Represents one immutable, controlled outcome reported by a vault startup
/// lifecycle owner.
/// </summary>
/// <remarks>
/// Startup observations are diagnostic context separate from health findings.
/// A successful migration, rollback, or cleanup observation does not prove
/// that the active vault has passed its remaining health checks.
///
/// The observation carries only a stable controlled code. It does not carry
/// operation identifiers, timestamps used as lifecycle evidence, filesystem
/// paths, journal data, exception messages, document identities, or secrets.
/// </remarks>
public sealed record VaultStartupObservation
{
    /// <summary>
    /// Initializes an observation with one supported lifecycle outcome code.
    /// </summary>
    /// <param name="code">The controlled startup outcome code.</param>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the supplied code is not a defined observation code.
    /// </exception>
    public VaultStartupObservation(VaultStartupObservationCode code)
    {
        if (!Enum.IsDefined(code))
        {
            throw new ArgumentOutOfRangeException(
                nameof(code),
                code,
                "The startup observation code must be a defined contract value.");
        }

        Code = code;
    }

    /// <summary>
    /// Gets the controlled lifecycle outcome code.
    /// </summary>
    public VaultStartupObservationCode Code { get; }
}
