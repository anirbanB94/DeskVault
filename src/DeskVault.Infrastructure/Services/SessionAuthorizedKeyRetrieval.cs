using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Services;

/// <summary>
/// Applies the application security-session authorization boundary to
/// protected-key retrieval and recovery operations.
/// </summary>
internal static class SessionAuthorizedKeyRetrieval
{
    private const string AccessDeniedMessage =
        "Protected vault key retrieval requires an unchanged authenticated security session.";

    /// <summary>
    /// Executes a synchronous protected operation only when the security
    /// session remains authenticated at the same revision for its duration.
    /// </summary>
    /// <typeparam name="T">
    /// The disposable protected result returned by the operation.
    /// </typeparam>
    /// <param name="securitySession">
    /// The authoritative application security session.
    /// </param>
    /// <param name="execute">
    /// The protected operation to execute after initial authorization.
    /// </param>
    /// <param name="discardResult">
    /// The cleanup operation used when the result cannot be returned.
    /// </param>
    /// <param name="cancellationToken">
    /// The cancellation token governing the operation.
    /// </param>
    /// <returns>
    /// The result when the session remains authorized and the operation
    /// has not been cancelled.
    /// </returns>
    /// <remarks>
    /// The initial snapshot prevents the operation from starting in an
    /// unauthorized state. The final snapshot check is the authorization
    /// point for returning the result.
    ///
    /// A changed revision denies the result even when the session has
    /// already returned to Authenticated. This prevents a result acquired
    /// under an earlier authenticated session from crossing a lock and
    /// re-authentication boundary.
    ///
    /// If cancellation or revalidation prevents the result from being
    /// returned, <paramref name="discardResult"/> is responsible for
    /// clearing all sensitive material owned by that result.
    /// </remarks>
    internal static T Execute<T>(
        IApplicationSecuritySession securitySession,
        Func<T> execute,
        Action<T> discardResult,
        CancellationToken cancellationToken)
        where T : class
    {
        ArgumentNullException.ThrowIfNull(securitySession);
        ArgumentNullException.ThrowIfNull(execute);
        ArgumentNullException.ThrowIfNull(discardResult);

        cancellationToken.ThrowIfCancellationRequested();

        ApplicationSecuritySessionSnapshot authorizedSnapshot =
            securitySession.CurrentSnapshot;

        if (!authorizedSnapshot.IsProtectedAccessAvailable)
        {
            throw new UnauthorizedAccessException(
                AccessDeniedMessage);
        }

        T result =
            execute();

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            ApplicationSecuritySessionSnapshot currentSnapshot =
                securitySession.CurrentSnapshot;

            if (!currentSnapshot.IsProtectedAccessAvailable ||
                currentSnapshot.Revision != authorizedSnapshot.Revision)
            {
                throw new UnauthorizedAccessException(
                    AccessDeniedMessage);
            }

            return result;
        }
        catch
        {
            // The result has already been acquired. It must be discarded
            // before propagating cancellation or an authorization failure.
            discardResult(result);

            throw;
        }
    }

    /// <summary>
    /// Retrieves key material only when the security session remains
    /// authenticated at the same revision for the duration of retrieval.
    /// </summary>
    /// <remarks>
    /// The caller owns the returned key buffer and must clear it after use.
    /// If cancellation or session revalidation prevents the material from
    /// being returned, this method clears the locally acquired buffer.
    /// The final snapshot check is the retrieval authorization point. It
    /// cannot revoke key material already returned to another operation.
    /// </remarks>
    internal static async Task<EncryptionKeyMaterial> GetKeyAsync(
        IApplicationSecuritySession securitySession,
        Func<CancellationToken, Task<EncryptionKeyMaterial>> retrieveKeyAsync,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(securitySession);
        ArgumentNullException.ThrowIfNull(retrieveKeyAsync);

        cancellationToken.ThrowIfCancellationRequested();

        ApplicationSecuritySessionSnapshot authorizedSnapshot =
            securitySession.CurrentSnapshot;

        if (!authorizedSnapshot.IsProtectedAccessAvailable)
        {
            throw new UnauthorizedAccessException(
                AccessDeniedMessage);
        }

        EncryptionKeyMaterial keyMaterial =
            await retrieveKeyAsync(cancellationToken)
                .ConfigureAwait(false);

        try
        {
            cancellationToken.ThrowIfCancellationRequested();

            ApplicationSecuritySessionSnapshot currentSnapshot =
                securitySession.CurrentSnapshot;

            if (!currentSnapshot.IsProtectedAccessAvailable ||
                currentSnapshot.Revision != authorizedSnapshot.Revision)
            {
                throw new UnauthorizedAccessException(
                    AccessDeniedMessage);
            }

            return keyMaterial;
        }
        catch
        {
            CryptographicOperations.ZeroMemory(
                keyMaterial.KeyBytes);

            throw;
        }
    }
}
