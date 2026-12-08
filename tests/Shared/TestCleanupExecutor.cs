using System.Runtime.ExceptionServices;

namespace DeskVault.Tests.ProcessHosting;

/// <summary>
/// Executes a test operation and its cleanup while retaining failures
/// from both phases instead of allowing cleanup to mask the primary failure.
/// </summary>
internal static class TestCleanupExecutor
{
    /// <summary>
    /// Executes the functional operation and always attempts cleanup.
    /// When both phases fail, the original operation exception is the first
    /// inner exception and the cleanup exception is the second.
    /// </summary>
    /// <param name="operation">The functional test operation.</param>
    /// <param name="cleanup">The cleanup operation that must be attempted.</param>
    public static async Task ExecuteAsync(
        Func<Task> operation,
        Func<Task> cleanup)
    {
        ArgumentNullException.ThrowIfNull(operation);
        ArgumentNullException.ThrowIfNull(cleanup);

        Exception? operationFailure = null;
        Exception? cleanupFailure = null;

        try
        {
            await operation().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            operationFailure = exception;
        }

        // Cleanup is attempted even when the functional operation failed.
        try
        {
            await cleanup().ConfigureAwait(false);
        }
        catch (Exception exception)
        {
            cleanupFailure = exception;
        }

        if (operationFailure is not null &&
            cleanupFailure is not null)
        {
            throw new AggregateException(
                "The test operation and its cleanup both failed. " +
                "The original functional failure is listed first.",
                operationFailure,
                cleanupFailure);
        }

        if (operationFailure is not null)
        {
            ExceptionDispatchInfo.Capture(
                operationFailure).Throw();
        }

        if (cleanupFailure is not null)
        {
            ExceptionDispatchInfo.Capture(
                cleanupFailure).Throw();
        }
    }

    /// <summary>
    /// Attempts every cleanup action in the supplied order and retains failures
    /// from all actions instead of allowing an earlier failure to skip later cleanup.
    /// </summary>
    /// <param name="cleanupActions">The cleanup operations in required execution order.</param>
    public static async Task ExecuteCleanupActionsAsync(
        params Func<Task>[] cleanupActions)
    {
        ArgumentNullException.ThrowIfNull(cleanupActions);

        for (int index = 0; index < cleanupActions.Length; index++)
        {
            ArgumentNullException.ThrowIfNull(cleanupActions[index]);
        }

        List<Exception> cleanupFailures = [];

        foreach (Func<Task> cleanupAction in cleanupActions)
        {

            try
            {
                await cleanupAction().ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // A failed cleanup action must not prevent the remaining actions.
                cleanupFailures.Add(exception);
            }
        }

        if (cleanupFailures.Count == 1)
        {
            ExceptionDispatchInfo.Capture(
                cleanupFailures[0]).Throw();
        }

        if (cleanupFailures.Count > 1)
        {
            throw new AggregateException(
                "Multiple test cleanup operations failed.",
                cleanupFailures);
        }
    }
}