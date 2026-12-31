using System.Diagnostics;
using System.Text.Json;

namespace DeskVault.UI.Tests.Diagnostics;

/// <summary>
/// Records isolated, test-only performance measurements and emits them
/// through the owning test's output channel using a versioned JSON contract.
/// </summary>
/// <remarks>
/// Each instance represents one test execution. It owns its measurement
/// records and does not use process-wide mutable state or shared output files.
///
/// Measurements use the monotonic timestamp facilities provided by
/// <see cref="Stopwatch"/>. The recorder captures operation outcomes without
/// retaining exception messages, stack traces, document content, or paths.
///
/// The caller must invoke <see cref="Flush"/> after all tracked operations
/// have completed and before the test execution finishes.
/// </remarks>
internal sealed class UiPerformancePhaseDiagnostics
{
    /// <summary>
    /// Gets the stable prefix identifying version-one phase measurement records.
    /// </summary>
    internal const string OutputPrefix = "DESKVAULT_UI_PHASE_V1 ";

    /// <summary>
    /// Gets the schema version emitted by this recorder.
    /// </summary>
    private const int SchemaVersion = 1;

    /// <summary>
    /// Gets the outcome value used when a measured operation completes successfully.
    /// </summary>
    private const string CompletedOutcome = "Completed";

    /// <summary>
    /// Gets the outcome value used when a measured operation throws an exception.
    /// </summary>
    private const string FailedOutcome = "Failed";

    /// <summary>
    /// Gets the outcome value used when a measured operation is cancelled.
    /// </summary>
    private const string CancelledOutcome = "Cancelled";

    /// <summary>
    /// Controls access to the measurement collection and recorder lifecycle.
    /// </summary>
    private readonly Lock _syncRoot = new();

    /// <summary>
    /// Contains completed measurements belonging to this test execution.
    /// </summary>
    private readonly List<UiPerformancePhaseMeasurement> _measurements = [];

    /// <summary>
    /// Writes one complete measurement line to the owning test output channel.
    /// </summary>
    private readonly Action<string> _writeLine;

    /// <summary>
    /// Identifies the test class that owns this recorder.
    /// </summary>
    private readonly string _testClass;

    /// <summary>
    /// Identifies the test method that owns this recorder.
    /// </summary>
    private readonly string _testName;

    /// <summary>
    /// Tracks the number of operations currently being measured.
    /// </summary>
    private int _activeMeasurements;

    /// <summary>
    /// Indicates whether the buffered records have already been emitted.
    /// </summary>
    private bool _flushed;

    /// <summary>
    /// Initializes a recorder for one test execution.
    /// </summary>
    /// <param name="testClass">The fully qualified test class name.</param>
    /// <param name="testName">The test method name.</param>
    /// <param name="writeLine">The test-owned output callback.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when the test class or test name is empty or whitespace.
    /// </exception>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the output callback is null.
    /// </exception>
    internal UiPerformancePhaseDiagnostics(
        string testClass,
        string testName,
        Action<string> writeLine)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(testClass);
        ArgumentException.ThrowIfNullOrWhiteSpace(testName);
        ArgumentNullException.ThrowIfNull(writeLine);

        _testClass = testClass;
        _testName = testName;
        _writeLine = writeLine;

        TestExecutionId = Guid.NewGuid().ToString("N");
    }

    /// <summary>
    /// Gets the identifier shared by every measurement from this test execution.
    /// </summary>
    internal string TestExecutionId { get; }

    /// <summary>
    /// Measures a synchronous operation and returns its original result.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="phaseName">A stable, non-sensitive phase identifier.</param>
    /// <param name="operation">The operation to measure.</param>
    /// <returns>The result returned by <paramref name="operation"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the operation is null.
    /// </exception>
    /// <remarks>
    /// Exceptions are recorded as outcomes and rethrown without wrapping.
    /// </remarks>
    internal TResult Measure<TResult>(
        string phaseName,
        Func<TResult> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        BeginMeasurement(phaseName);

        long startedAt = Stopwatch.GetTimestamp();
        string outcome = CompletedOutcome;

        try
        {
            return operation();
        }
        catch (OperationCanceledException)
        {
            outcome = CancelledOutcome;
            throw;
        }
        catch
        {
            outcome = FailedOutcome;
            throw;
        }
        finally
        {
            CompleteMeasurement(
                phaseName,
                startedAt,
                outcome);
        }
    }

    /// <summary>
    /// Measures a synchronous operation that does not return a value.
    /// </summary>
    /// <param name="phaseName">A stable, non-sensitive phase identifier.</param>
    /// <param name="operation">The operation to measure.</param>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the operation is null.
    /// </exception>
    /// <remarks>
    /// Exceptions are recorded as outcomes and rethrown without wrapping.
    /// </remarks>
    internal void Measure(
        string phaseName,
        Action operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        Measure(
            phaseName,
            () =>
            {
                operation();
                return true;
            });
    }

    /// <summary>
    /// Measures an asynchronous operation and returns its original result.
    /// </summary>
    /// <typeparam name="TResult">The operation result type.</typeparam>
    /// <param name="phaseName">A stable, non-sensitive phase identifier.</param>
    /// <param name="operation">The asynchronous operation to measure.</param>
    /// <returns>The result returned by <paramref name="operation"/>.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the operation is null.
    /// </exception>
    /// <remarks>
    /// Exceptions are recorded as outcomes and rethrown without wrapping.
    /// </remarks>
    internal async Task<TResult> MeasureAsync<TResult>(
        string phaseName,
        Func<Task<TResult>> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        BeginMeasurement(phaseName);

        long startedAt = Stopwatch.GetTimestamp();
        string outcome = CompletedOutcome;

        try
        {
            return await operation();
        }
        catch (OperationCanceledException)
        {
            outcome = CancelledOutcome;
            throw;
        }
        catch
        {
            outcome = FailedOutcome;
            throw;
        }
        finally
        {
            CompleteMeasurement(
                phaseName,
                startedAt,
                outcome);
        }
    }

    /// <summary>
    /// Measures an asynchronous operation that does not return a value.
    /// </summary>
    /// <param name="phaseName">A stable, non-sensitive phase identifier.</param>
    /// <param name="operation">The asynchronous operation to measure.</param>
    /// <returns>A task representing the measured operation.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the operation is null.
    /// </exception>
    /// <remarks>
    /// Exceptions are recorded as outcomes and rethrown without wrapping.
    /// </remarks>
    internal async Task MeasureAsync(
        string phaseName,
        Func<Task> operation)
    {
        ArgumentNullException.ThrowIfNull(operation);

        await MeasureAsync(
            phaseName,
            async () =>
            {
                await operation();
                return true;
            });
    }

    /// <summary>
    /// Emits every completed measurement through the configured test output.
    /// </summary>
    /// <exception cref="InvalidOperationException">
    /// Thrown when a measurement is still running.
    /// </exception>
    /// <remarks>
    /// Flush is idempotent. New measurements cannot be started after the
    /// recorder has been flushed. Call this only after all measured operations
    /// have completed so that no record is lost.
    /// </remarks>
    internal void Flush()
    {
        UiPerformancePhaseMeasurement[] completedMeasurements;

        lock (_syncRoot)
        {
            if (_flushed)
            {
                return;
            }

            if (_activeMeasurements != 0)
            {
                throw new InvalidOperationException(
                    "Cannot flush phase diagnostics while measurements are active.");
            }

            _flushed = true;
            completedMeasurements = [.. _measurements];
        }

        var serializerOptions = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase
        };

        foreach (UiPerformancePhaseMeasurement measurement in completedMeasurements)
        {
            string json = JsonSerializer.Serialize(
                measurement,
                serializerOptions);

            _writeLine(OutputPrefix + json);
        }
    }

    /// <summary>
    /// Registers the start of a measurement and validates its phase identifier.
    /// </summary>
    /// <param name="phaseName">The phase identifier to validate.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when the identifier is not a stable lowercase phase name.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// Thrown when the recorder has already been flushed.
    /// </exception>
    private void BeginMeasurement(string phaseName)
    {
        ValidatePhaseName(phaseName);

        lock (_syncRoot)
        {
            if (_flushed)
            {
                throw new InvalidOperationException(
                    "A flushed phase diagnostics recorder cannot accept new measurements.");
            }

            _activeMeasurements++;
        }
    }

    /// <summary>
    /// Completes a measurement and buffers its structured record.
    /// </summary>
    /// <param name="phaseName">The measured phase identifier.</param>
    /// <param name="startedAt">The monotonic timestamp captured at operation start.</param>
    /// <param name="outcome">The controlled operation outcome.</param>
    private void CompleteMeasurement(
        string phaseName,
        long startedAt,
        string outcome)
    {
        double elapsedMilliseconds =
            Math.Round(
                Stopwatch.GetElapsedTime(startedAt).TotalMilliseconds,
                3,
                MidpointRounding.AwayFromZero);

        var measurement = new UiPerformancePhaseMeasurement(
            SchemaVersion,
            TestExecutionId,
            Guid.NewGuid().ToString("N"),
            _testClass,
            _testName,
            phaseName,
            elapsedMilliseconds,
            outcome);

        lock (_syncRoot)
        {
            _measurements.Add(measurement);
            _activeMeasurements--;
        }
    }

    /// <summary>
    /// Validates that a phase name is a stable identifier rather than
    /// free-form diagnostic content.
    /// </summary>
    /// <param name="phaseName">The phase identifier to validate.</param>
    /// <exception cref="ArgumentException">
    /// Thrown when the identifier is empty or contains unsupported characters.
    /// </exception>
    private static void ValidatePhaseName(string phaseName)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(phaseName);

        if (!IsLowercaseAsciiLetter(phaseName[0]))
        {
            throw new ArgumentException(
                "A phase name must begin with a lowercase ASCII letter.",
                nameof(phaseName));
        }

        foreach (char character in phaseName)
        {
            bool isValid =
                IsLowercaseAsciiLetter(character)
                || character is >= '0' and <= '9'
                || character is '.'
                || character is '-'
                || character is '_';

            if (!isValid)
            {
                throw new ArgumentException(
                    "A phase name may contain only lowercase ASCII letters, digits, dots, hyphens, and underscores.",
                    nameof(phaseName));
            }
        }
    }

    /// <summary>
    /// Determines whether a character is a lowercase ASCII letter.
    /// </summary>
    /// <param name="character">The character to inspect.</param>
    /// <returns>
    /// <see langword="true"/> when the character is between a and z.
    /// </returns>
    private static bool IsLowercaseAsciiLetter(char character)
    {
        return character is >= 'a' and <= 'z';
    }

    /// <summary>
    /// Represents one completed phase measurement in the versioned output contract.
    /// </summary>
    /// <param name="SchemaVersion">The measurement schema version.</param>
    /// <param name="TestExecutionId">The owning test-execution identifier.</param>
    /// <param name="MeasurementId">The unique measurement identifier.</param>
    /// <param name="TestClass">The fully qualified test class name.</param>
    /// <param name="TestName">The test method name.</param>
    /// <param name="PhaseName">The stable phase identifier.</param>
    /// <param name="DurationMilliseconds">The elapsed monotonic duration in milliseconds.</param>
    /// <param name="Outcome">The controlled operation outcome.</param>
    private sealed record UiPerformancePhaseMeasurement(
        int SchemaVersion,
        string TestExecutionId,
        string MeasurementId,
        string TestClass,
        string TestName,
        string PhaseName,
        double DurationMilliseconds,
        string Outcome);
}
