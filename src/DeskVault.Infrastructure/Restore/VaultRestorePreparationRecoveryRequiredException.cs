namespace DeskVault.Infrastructure.Restore;

/// <summary>
/// Identifies a preparation failure whose operation-owned cleanup could not
/// complete while a durable preparation intent remains for startup recovery.
/// </summary>
/// <remarks>
/// The original preparation and cleanup failures are retained as an
/// aggregate inner exception for internal diagnostics. The exception message
/// does not expose filesystem paths, document content or key material.
/// </remarks>
internal sealed class VaultRestorePreparationRecoveryRequiredException
    : Exception
{
    /// <summary>
    /// Initializes the recovery-required exception with both failures.
    /// </summary>
    /// <param name="preparationException">
    /// The failure that caused restore preparation to stop.
    /// </param>
    /// <param name="cleanupException">
    /// The failure that prevented operation-owned cleanup from completing.
    /// </param>
    public VaultRestorePreparationRecoveryRequiredException(
        Exception preparationException,
        Exception cleanupException)
        : base(
            "Restore preparation could not complete operation-owned cleanup. Startup recovery is required.",
            CreateInnerException(
                preparationException,
                cleanupException))
    {
    }

    private static AggregateException CreateInnerException(
        Exception preparationException,
        Exception cleanupException)
    {
        ArgumentNullException.ThrowIfNull(preparationException);
        ArgumentNullException.ThrowIfNull(cleanupException);

        return new AggregateException(
            "Restore preparation and its operation-owned cleanup both failed.",
            preparationException,
            cleanupException);
    }
}
