using DeskVault.Tests.ProcessHosting;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies that functional test failures and cleanup failures are both
/// retained and surfaced with deterministic exception ordering.
/// </summary>
public sealed class TestCleanupExecutorTests
{
    /// <summary>
    /// Verifies that a failed operation and failed cleanup are both preserved,
    /// with the primary operation failure listed first.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenOperationAndCleanupBothFail_PreservesBothFailuresInOrder()
    {
        // Arrange
        var operationFailure =
            new InvalidOperationException(
                "Simulated functional test failure.");

        var cleanupFailure =
            new TemporaryTestWorkspaceCleanupException(
                @"C:\Temp\DeskVault-Test",
                nativeErrorCode: 32,
                attemptCount: 3,
                elapsed: TimeSpan.FromMilliseconds(300),
                innerException: new IOException(
                    "Simulated persistent sharing violation."));

        bool cleanupWasExecuted = false;

        // Act
        AggregateException exception =
            await Assert.ThrowsAsync<AggregateException>(
                () => TestCleanupExecutor.ExecuteAsync(
                    () => Task.FromException(operationFailure),
                    () =>
                    {
                        cleanupWasExecuted = true;

                        return Task.FromException(cleanupFailure);
                    }));

        // Assert
        Assert.True(cleanupWasExecuted);

        Assert.Collection(
            exception.InnerExceptions,
            first => Assert.Same(operationFailure, first),
            second => Assert.Same(cleanupFailure, second));

        Assert.Contains(
            "original functional failure is listed first",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that a primary operation failure retains its original
    /// exception type and instance when cleanup succeeds.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenOnlyOperationFails_RethrowsOriginalFailure()
    {
        // Arrange
        var operationFailure =
            new InvalidOperationException(
                "Simulated functional test failure.");

        bool cleanupWasExecuted = false;

        // Act
        InvalidOperationException exception =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => TestCleanupExecutor.ExecuteAsync(
                    () => Task.FromException(operationFailure),
                    () =>
                    {
                        cleanupWasExecuted = true;

                        return Task.CompletedTask;
                    }));

        // Assert
        Assert.True(cleanupWasExecuted);
        Assert.Same(operationFailure, exception);
    }

    /// <summary>
    /// Verifies that a cleanup failure is surfaced when the functional
    /// operation succeeds.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenOnlyCleanupFails_ThrowsCleanupFailure()
    {
        // Arrange
        var cleanupFailure =
            new TemporaryTestWorkspaceCleanupException(
                @"C:\Temp\DeskVault-Test",
                nativeErrorCode: 5,
                attemptCount: 1,
                elapsed: TimeSpan.FromMilliseconds(2),
                innerException: new IOException(
                    "Simulated access denied."));

        bool operationWasExecuted = false;

        // Act
        TemporaryTestWorkspaceCleanupException exception =
            await Assert.ThrowsAsync<TemporaryTestWorkspaceCleanupException>(
                () => TestCleanupExecutor.ExecuteAsync(
                    () =>
                    {
                        operationWasExecuted = true;

                        return Task.CompletedTask;
                    },
                    () => Task.FromException(cleanupFailure)));

        // Assert
        Assert.True(operationWasExecuted);
        Assert.Same(cleanupFailure, exception);
    }

    /// <summary>
    /// Verifies that successful operation and cleanup both complete
    /// without producing an exception.
    /// </summary>
    [Fact]
    public async Task ExecuteAsync_WhenOperationAndCleanupSucceed_CompletesBothPhases()
    {
        // Arrange
        bool operationWasExecuted = false;
        bool cleanupWasExecuted = false;

        // Act
        await TestCleanupExecutor.ExecuteAsync(
            () =>
            {
                operationWasExecuted = true;

                return Task.CompletedTask;
            },
            () =>
            {
                cleanupWasExecuted = true;

                return Task.CompletedTask;
            });

        // Assert
        Assert.True(operationWasExecuted);
        Assert.True(cleanupWasExecuted);
    }

    /// <summary>
    /// Verifies that every cleanup action runs in order and a single failure
    /// is rethrown as the original exception instance.
    /// </summary>
    [Fact]
    public async Task ExecuteCleanupActionsAsync_WhenOneActionFails_ContinuesAndRethrowsOriginalFailure()
    {
        // Arrange
        List<string> executionOrder = [];

        var cleanupFailure =
            new InvalidOperationException("Second cleanup action failed.");

        // Act
        InvalidOperationException exception =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => TestCleanupExecutor.ExecuteCleanupActionsAsync(
                    () =>
                    {
                        executionOrder.Add("first");
                        return Task.CompletedTask;
                    },
                    () =>
                    {
                        executionOrder.Add("second");
                        return Task.FromException(cleanupFailure);
                    },
                    () =>
                    {
                        executionOrder.Add("third");
                        return Task.CompletedTask;
                    }));

        // Assert
        Assert.Same(cleanupFailure, exception);

        Assert.Equal(
            ["first", "second", "third"],
            executionOrder);
    }

    /// <summary>
    /// Verifies that multiple cleanup failures are retained in execution order
    /// and do not prevent subsequent cleanup actions.
    /// </summary>
    [Fact]
    public async Task ExecuteCleanupActionsAsync_WhenMultipleActionsFail_RetainsFailuresInOrder()
    {
        // Arrange
        List<string> executionOrder = [];

        var firstFailure =
            new IOException("First cleanup action failed.");

        var secondFailure =
            new InvalidOperationException("Second cleanup action failed.");

        // Act
        AggregateException exception =
            await Assert.ThrowsAsync<AggregateException>(
                () => TestCleanupExecutor.ExecuteCleanupActionsAsync(
                    () =>
                    {
                        executionOrder.Add("first");
                        return Task.FromException(firstFailure);
                    },
                    () =>
                    {
                        executionOrder.Add("second");
                        return Task.CompletedTask;
                    },
                    () =>
                    {
                        executionOrder.Add("third");
                        return Task.FromException(secondFailure);
                    }));

        // Assert
        Assert.Equal(
            ["first", "second", "third"],
            executionOrder);

        Assert.Collection(
            exception.InnerExceptions,
            first => Assert.Same(firstFailure, first),
            second => Assert.Same(secondFailure, second));
    }
    /// <summary>
    /// Verifies that all cleanup delegates are validated before
    /// any cleanup action starts executing.
    /// </summary>
    [Fact]
    public async Task ExecuteCleanupActionsAsync_WhenAnActionIsNull_RejectsBeforeExecutingAnyAction()
    {
        // Arrange
        int executionCount = 0;

        Func<Task> firstAction = () =>
        {
            executionCount++;
            return Task.CompletedTask;
        };

        Func<Task>[] cleanupActions =
        [
            firstAction,
            null!
        ];

        // Act
        await Assert.ThrowsAsync<ArgumentNullException>(
            () => TestCleanupExecutor.ExecuteCleanupActionsAsync(cleanupActions));

        // Assert
        Assert.Equal(0, executionCount);
    }
}