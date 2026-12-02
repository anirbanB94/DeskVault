using DeskVault.Application.Interfaces;
using DeskVault.Infrastructure.Backup;

namespace DeskVault.Infrastructure.Services;

/// <summary>
/// Enforces the application security-session boundary before returning
/// recovered document and database encryption keys.
/// </summary>
/// <remarks>
/// Recovery is permitted only for an authenticated session whose revision
/// remains unchanged throughout the operation.
///
/// If the session becomes unauthorized, changes revision, or cancellation
/// is observed after the inner recovery operation returns, the complete
/// recovery result is disposed and both key buffers are cleared.
/// </remarks>
internal sealed class SessionAuthorizedVaultKeyRecoveryService
    : IVaultKeyRecoveryService
{
    private readonly IVaultKeyRecoveryService _innerService;
    private readonly IApplicationSecuritySession _securitySession;

    /// <summary>
    /// Creates a session-authorized recovery adapter.
    /// </summary>
    /// <param name="innerService">
    /// The underlying recovery-only implementation.
    /// </param>
    /// <param name="securitySession">
    /// The authoritative application security session.
    /// </param>
    public SessionAuthorizedVaultKeyRecoveryService(
        IVaultKeyRecoveryService innerService,
        IApplicationSecuritySession securitySession)
    {
        ArgumentNullException.ThrowIfNull(innerService);
        ArgumentNullException.ThrowIfNull(securitySession);

        _innerService = innerService;
        _securitySession = securitySession;
    }

    /// <inheritdoc />
    public VaultKeyRecoveryMaterial Recover(
        VaultBackupManifest manifest,
        ReadOnlyMemory<byte> protectedDocumentKeyArtifact,
        ReadOnlyMemory<byte> protectedDatabaseKeyArtifact,
        CancellationToken cancellationToken = default)
    {
        return SessionAuthorizedKeyRetrieval.Execute(
            _securitySession,
            () => _innerService.Recover(
                manifest,
                protectedDocumentKeyArtifact,
                protectedDatabaseKeyArtifact,
                cancellationToken),
            recoveryMaterial => recoveryMaterial.Dispose(),
            cancellationToken);
    }
}
