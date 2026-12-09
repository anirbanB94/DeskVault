using Microsoft.Extensions.Logging;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Writes safe vault-backup failure diagnostics to the test process output.
/// </summary>
internal sealed class VaultBackupDiagnosticLoggerProvider : ILoggerProvider
{
    private const string VaultBackupCategory =
        "DeskVault.Infrastructure.Backup.VaultBackupService";

    /// <inheritdoc />
    public ILogger CreateLogger(string categoryName)
    {
        return new VaultBackupDiagnosticLogger(categoryName);
    }

    /// <inheritdoc />
    public void Dispose()
    {
    }

    private sealed class VaultBackupDiagnosticLogger(
        string categoryName) : ILogger
    {
        private static readonly IDisposable Scope = new NullScope();

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull
        {
            return Scope;
        }

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel)
        {
            return string.Equals(
                       categoryName,
                       VaultBackupCategory,
                       StringComparison.Ordinal)
                   && logLevel >= LogLevel.Warning;
        }

        /// <inheritdoc />
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);

            if (!IsEnabled(logLevel))
            {
                return;
            }

            // Only the source-controlled safe diagnostic message is emitted.
            // Raw exception messages and filesystem paths are not forwarded.
            string diagnostic =
                $"[VaultBackupDiagnostic] {formatter(state, exception)}";

            // xUnit v3 console capture is disabled by default.
            // Route diagnostics through the current test output helper.
            ITestOutputHelper? outputHelper =
                TestContext.Current.TestOutputHelper;

            if (outputHelper is not null)
            {
                outputHelper.WriteLine(diagnostic);
            }
            else
            {
                Console.Error.WriteLine(diagnostic);
            }
        }
    }

    private sealed class NullScope : IDisposable
    {
        public void Dispose()
        {
        }
    }
}
