using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Services;

/// <summary>
/// Indicates that the supported protected-key unprotection prerequisite
/// is unavailable in the current Windows security context.
/// </summary>
/// <remarks>
/// This exception is raised only around the protected-key unprotection
/// operation. Invalid manifests, protected-artifact integrity failures
/// and decoded-key metadata mismatches retain their existing classifications.
/// </remarks>
internal sealed class VaultKeyRecoveryPrerequisiteUnavailableException
    : CryptographicException
{
    /// <summary>
    /// Initializes the exception with a safe recovery-context message
    /// and the original unprotection failure.
    /// </summary>
    /// <param name="message">
    /// A safe description that does not expose protected key material.
    /// </param>
    /// <param name="innerException">
    /// The exception raised by the protected-key unprotection boundary.
    /// </param>
    public VaultKeyRecoveryPrerequisiteUnavailableException(
        string message,
        Exception innerException)
        : base(message, innerException)
    {
    }
}