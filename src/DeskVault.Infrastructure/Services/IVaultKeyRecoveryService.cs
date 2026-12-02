using DeskVault.Infrastructure.Backup;

namespace DeskVault.Infrastructure.Services;

/// <summary>
/// Defines the recovery-only boundary for recovering the existing
/// document-encryption and database-encryption keys from a vault backup.
/// </summary>
/// <remarks>
/// This capability is deliberately independent of normal key retrieval
/// and initial key provisioning.
///
/// Only the original Windows DPAPI CurrentUser recovery target defined
/// by ADR-0017 is supported.
///
/// Implementations must validate both protected key artifacts against
/// the supplied manifest before returning either key to the caller.
/// The caller retains ownership of the protected input buffers.
/// </remarks>
public interface IVaultKeyRecoveryService
{
    /// <summary>
    /// Recovers and validates both existing encryption keys as one unit.
    /// </summary>
    /// <param name="manifest">
    /// The validated backup descriptor containing the expected key
    /// identities, versions, component sizes and integrity digests.
    /// </param>
    /// <param name="protectedDocumentKeyArtifact">
    /// The protected document-encryption key artifact.
    /// </param>
    /// <param name="protectedDatabaseKeyArtifact">
    /// The protected database-encryption key artifact.
    /// </param>
    /// <param name="cancellationToken">
    /// Token used to cancel recovery at supported operation boundaries.
    /// </param>
    /// <returns>
    /// A disposable result owning both recovered keys.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The manifest is null.
    /// </exception>
    /// <exception cref="InvalidDataException">
    /// The manifest or supplied protected components are invalid.
    /// </exception>
    /// <exception cref="CryptographicException">
    /// Either key cannot be recovered or does not match its expected
    /// identity, purpose, version or protected artifact.
    /// </exception>
    /// <exception cref="OperationCanceledException">
    /// Recovery was cancelled.
    /// </exception>
    VaultKeyRecoveryMaterial Recover(
        VaultBackupManifest manifest,
        ReadOnlyMemory<byte> protectedDocumentKeyArtifact,
        ReadOnlyMemory<byte> protectedDatabaseKeyArtifact,
        CancellationToken cancellationToken = default);
}
