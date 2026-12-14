using Microsoft.Extensions.Logging;

namespace DeskVault.Infrastructure.Services;

/// <summary>
/// Reports advisory operation progress without allowing observer failures
/// to interrupt the underlying Infrastructure operation.
/// </summary>
/// <remarks>
/// Progress notifications are informational and are not part of the
/// persistence, publication, promotion or rollback safety contracts.
/// Synchronous observer failures are therefore isolated from the operation.
/// Diagnostic logging is also best-effort and cannot replace the primary result.
/// </remarks>
internal static class VaultOperationProgressReporter
{
    /// <summary>
    /// Attempts to report a progress notification and isolates synchronous
    /// observer or diagnostic-logging failures.
    /// </summary>
    /// <typeparam name="TProgress">
    /// The type of progress notification being reported.
    /// </typeparam>
    /// <param name="progress">
    /// The optional progress observer.
    /// </param>
    /// <param name="notification">
    /// The safe notification to report.
    /// </param>
    /// <param name="logger">
    /// The optional logger used for safe observer-failure diagnostics.
    /// </param>
    /// <param name="operationName">
    /// A safe operation label that contains no filesystem or user data.
    /// </param>
    /// <param name="stageName">
    /// The safe name of the stage whose notification could not be delivered.
    /// </param>
    public static void ReportSafely<TProgress>(
        IProgress<TProgress>? progress,
        TProgress notification,
        ILogger? logger,
        string operationName,
        string stageName)
    {
        if (progress is null)
        {
            return;
        }

        try
        {
            progress.Report(notification);
        }
        catch (Exception observerException)
        {
            // Progress is advisory. A synchronous observer failure must not
            // change whether the primary backup or restore operation succeeds.
            try
            {
                logger?.LogWarning(
                    "The {OperationName} progress observer failed at stage {StageName}. FailureType: {FailureType}",
                    operationName,
                    stageName,
                    observerException.GetType().Name);
            }
            catch (Exception)
            {
                // Diagnostic logging is also ancillary and must not replace
                // the primary operation's result.
            }
        }
    }
}