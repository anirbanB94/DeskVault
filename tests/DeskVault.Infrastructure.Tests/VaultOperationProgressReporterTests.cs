using DeskVault.Infrastructure.Services;
using Microsoft.Extensions.Logging;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies that progress reporting remains isolated from the primary
/// Infrastructure operation when an observer fails.
/// </summary>
public sealed class VaultOperationProgressReporterTests
{
    /// <summary>
    /// Verifies observer exceptions do not escape the progress-reporting boundary.
    /// </summary>
    [Fact]
    public void ReportSafely_WhenObserverThrows_DoesNotPropagateException()
    {
        // Arrange
        var progress = new ThrowingProgress<int>();

        // Act
        Exception? exception =
            Record.Exception(
                () => VaultOperationProgressReporter.ReportSafely(
                    progress,
                    notification: 42,
                    logger: null,
                    operationName: "Test operation",
                    stageName: "Test stage"));

        // Assert
        Assert.Null(exception);
    }

    /// <summary>
    /// Verifies observer failures are recorded as safe warnings without exposing
    /// the observer exception message.
    /// </summary>
    [Fact]
    public void ReportSafely_WhenObserverThrowsWithLogger_LogsSafeWarning()
    {
        // Arrange
        var progress = new ThrowingProgress<int>();
        var logger = new RecordingLogger();

        // Act
        Exception? exception =
            Record.Exception(
                () => VaultOperationProgressReporter.ReportSafely(
                    progress,
                    notification: 42,
                    logger: logger,
                    operationName: "Test operation",
                    stageName: "Test stage"));

        // Assert
        Assert.Null(exception);

        RecordedLogEntry entry =
            Assert.Single(logger.Entries);

        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("Test operation", entry.Message);
        Assert.Contains("Test stage", entry.Message);
        Assert.Contains(nameof(InvalidOperationException), entry.Message);
        Assert.DoesNotContain("Sensitive observer detail", entry.Message);
    }

    /// <summary>
    /// Represents a progress observer that throws when a notification is reported.
    /// </summary>
    /// <typeparam name="TProgress">The type of progress notification.</typeparam>
    private sealed class ThrowingProgress<TProgress> : IProgress<TProgress>
    {
        /// <inheritdoc />
        public void Report(TProgress value)
        {
            throw new InvalidOperationException("Sensitive observer detail.");
        }
    }

    /// <summary>
    /// Represents a captured logging event used by diagnostic assertions.
    /// </summary>
    /// <param name="Level">The severity of the captured event.</param>
    /// <param name="Message">The formatted diagnostic message.</param>
    private sealed record RecordedLogEntry(
        LogLevel Level,
        string Message);

    /// <summary>
    /// Captures logging events emitted during progress-reporter tests.
    /// </summary>
    private sealed class RecordingLogger : ILogger<VaultOperationProgressReporterTests>
    {
        private readonly List<RecordedLogEntry> _entries = [];

        /// <summary>
        /// Gets the captured log entries in emission order.
        /// </summary>
        public IReadOnlyList<RecordedLogEntry> Entries => _entries;

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            NoOpScope.Instance;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc />
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);

            _entries.Add(
                new RecordedLogEntry(
                    logLevel,
                    formatter(state, exception)));
        }

        /// <summary>
        /// Represents the inert logging scope returned by the recording logger.
        /// </summary>
        private sealed class NoOpScope : IDisposable
        {
            /// <summary>
            /// Gets the shared no-op scope instance.
            /// </summary>
            public static NoOpScope Instance { get; } = new();

            /// <inheritdoc />
            public void Dispose()
            {
            }
        }
    }
}