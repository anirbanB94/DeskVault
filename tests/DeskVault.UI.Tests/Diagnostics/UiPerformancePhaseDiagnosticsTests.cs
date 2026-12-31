using System.Text.Json;

namespace DeskVault.UI.Tests.Diagnostics;

/// <summary>
/// Verifies the versioned test-only UI performance phase diagnostic contract.
/// </summary>
public sealed class UiPerformancePhaseDiagnosticsTests
{
    /// <summary>
    /// Verifies that a completed asynchronous operation emits one valid
    /// version-one JSON record with its test and phase identity.
    /// </summary>
    [Fact]
    public async Task MeasureAsync_CompletedOperationEmitsVersionedJsonRecord()
    {
        // Arrange
        var output = new List<string>();

        var diagnostics = CreateDiagnostics(
            output,
            nameof(MeasureAsync_CompletedOperationEmitsVersionedJsonRecord));

        // Act
        await diagnostics.MeasureAsync(
            "webview2.profile.initialize",
            () => Task.CompletedTask);

        diagnostics.Flush();

        // Assert
        string line = Assert.Single(output);

        using JsonDocument document = ParseMeasurement(line);

        JsonElement root = document.RootElement;

        Assert.Equal(
            1,
            root.GetProperty("schemaVersion").GetInt32());

        Assert.Equal(
            diagnostics.TestExecutionId,
            root.GetProperty("testExecutionId").GetString());

        Assert.Equal(
            "DeskVault.UI.Tests.UiPerformancePhaseDiagnosticsTests",
            root.GetProperty("testClass").GetString());

        Assert.Equal(
            nameof(MeasureAsync_CompletedOperationEmitsVersionedJsonRecord),
            root.GetProperty("testName").GetString());

        Assert.Equal(
            "webview2.profile.initialize",
            root.GetProperty("phaseName").GetString());

        Assert.True(
            root.GetProperty("durationMilliseconds").GetDouble() >= 0);

        Assert.Equal(
            "Completed",
            root.GetProperty("outcome").GetString());

        Assert.False(
            string.IsNullOrWhiteSpace(
                root.GetProperty("measurementId").GetString()));
    }

    /// <summary>
    /// Verifies that the generic asynchronous measurement overload preserves
    /// the result returned by the measured operation.
    /// </summary>
    [Fact]
    public async Task MeasureAsync_GenericOperationPreservesOriginalResult()
    {
        // Arrange
        var output = new List<string>();

        var diagnostics = CreateDiagnostics(
            output,
            nameof(MeasureAsync_GenericOperationPreservesOriginalResult));

        // Act
        int result = await diagnostics.MeasureAsync(
            "document.import",
            () => Task.FromResult(42));

        diagnostics.Flush();

        // Assert
        Assert.Equal(42, result);

        using JsonDocument document = ParseMeasurement(
            Assert.Single(output));

        Assert.Equal(
            "Completed",
            document.RootElement.GetProperty("outcome").GetString());
    }

    /// <summary>
    /// Verifies that a failed asynchronous operation is recorded and that
    /// the original exception instance is rethrown without wrapping.
    /// </summary>
    [Fact]
    public async Task MeasureAsync_FailedOperationRecordsFailureAndRethrowsOriginalException()
    {
        // Arrange
        var output = new List<string>();

        var diagnostics = CreateDiagnostics(
            output,
            nameof(MeasureAsync_FailedOperationRecordsFailureAndRethrowsOriginalException));

        var expectedException = new InvalidOperationException(
            "Synthetic diagnostic-test failure.");

        // Act
        InvalidOperationException actualException =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => diagnostics.MeasureAsync(
                    "webview2.profile.initialize",
                    () => Task.FromException(expectedException)));

        diagnostics.Flush();

        // Assert
        Assert.Same(expectedException, actualException);

        using JsonDocument document = ParseMeasurement(
            Assert.Single(output));

        Assert.Equal(
            "Failed",
            document.RootElement.GetProperty("outcome").GetString());
    }

    /// <summary>
    /// Verifies that cancellation is distinguished from an ordinary failure
    /// while preserving the original cancellation behavior.
    /// </summary>
    [Fact]
    public async Task MeasureAsync_CancelledOperationRecordsCancelledOutcome()
    {
        // Arrange
        var output = new List<string>();

        var diagnostics = CreateDiagnostics(
            output,
            nameof(MeasureAsync_CancelledOperationRecordsCancelledOutcome));

        using var cancellationSource = new CancellationTokenSource();
        cancellationSource.Cancel();

        // Act
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => diagnostics.MeasureAsync(
                "document.render",
                () => Task.FromCanceled(cancellationSource.Token)));

        diagnostics.Flush();

        // Assert
        using JsonDocument document = ParseMeasurement(
            Assert.Single(output));

        Assert.Equal(
            "Cancelled",
            document.RootElement.GetProperty("outcome").GetString());
    }

    /// <summary>
    /// Verifies that the synchronous measurement overload records a completed
    /// operation and preserves its return value.
    /// </summary>
    [Fact]
    public void Measure_SynchronousOperationRecordsCompletionAndPreservesResult()
    {
        // Arrange
        var output = new List<string>();

        var diagnostics = CreateDiagnostics(
            output,
            nameof(Measure_SynchronousOperationRecordsCompletionAndPreservesResult));

        // Act
        string result = diagnostics.Measure(
            "html.document.readiness",
            () => "ready");

        diagnostics.Flush();

        // Assert
        Assert.Equal("ready", result);

        using JsonDocument document = ParseMeasurement(
            Assert.Single(output));

        Assert.Equal(
            "Completed",
            document.RootElement.GetProperty("outcome").GetString());
    }

    /// <summary>
    /// Verifies that the synchronous measurement overload records an exception
    /// and rethrows the same exception instance.
    /// </summary>
    [Fact]
    public void Measure_FailedOperationRecordsFailureAndRethrowsOriginalException()
    {
        // Arrange
        var output = new List<string>();

        var diagnostics = CreateDiagnostics(
            output,
            nameof(Measure_FailedOperationRecordsFailureAndRethrowsOriginalException));

        var expectedException = new InvalidOperationException(
            "Synthetic synchronous failure.");

        // Act
        InvalidOperationException actualException =
            Assert.Throws<InvalidOperationException>(
                () => diagnostics.Measure(
                    "html.profile.cleanup",
                    () => throw expectedException));

        diagnostics.Flush();

        // Assert
        Assert.Same(expectedException, actualException);

        using JsonDocument document = ParseMeasurement(
            Assert.Single(output));

        Assert.Equal(
            "Failed",
            document.RootElement.GetProperty("outcome").GetString());
    }

    /// <summary>
    /// Verifies that flushing while a measurement is still running is rejected
    /// and that the completed measurement can subsequently be emitted.
    /// </summary>
    [Fact]
    public async Task Flush_WhileMeasurementIsActiveRejectsPrematureEmission()
    {
        // Arrange
        var output = new List<string>();

        var diagnostics = CreateDiagnostics(
            output,
            nameof(Flush_WhileMeasurementIsActiveRejectsPrematureEmission));

        var operationStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseOperation = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        Task measurementTask = diagnostics.MeasureAsync(
            "webview2.profile.initialize",
            async () =>
            {
                operationStarted.TrySetResult();
                await releaseOperation.Task;
            });

        await operationStarted.Task;

        // Act and assert: an active measurement must not be discarded.
        Assert.Throws<InvalidOperationException>(
            diagnostics.Flush);

        Assert.Empty(output);

        releaseOperation.TrySetResult();

        await measurementTask;

        diagnostics.Flush();

        // Assert: the record is emitted after the operation completes.
        Assert.Single(output);
    }

    /// <summary>
    /// Verifies that concurrent measurements receive independent identifiers
    /// and produce separate valid records without lost or malformed output.
    /// </summary>
    [Fact]
    public async Task MeasureAsync_ConcurrentOperationsProduceIndependentRecords()
    {
        // Arrange
        const int measurementCount = 24;

        var output = new List<string>();

        var diagnostics = CreateDiagnostics(
            output,
            nameof(MeasureAsync_ConcurrentOperationsProduceIndependentRecords));

        // Act
        Task[] operations = [.. Enumerable
            .Range(0, measurementCount)
            .Select(index =>
                diagnostics.MeasureAsync(
                    $"phase.concurrent-{index}",
                    async () => await Task.Yield()))];

        await Task.WhenAll(operations);

        diagnostics.Flush();

        // Assert
        Assert.Equal(measurementCount, output.Count);

        var measurementIds = new HashSet<string>(
            StringComparer.Ordinal);

        var phaseNames = new HashSet<string>(
            StringComparer.Ordinal);

        foreach (string line in output)
        {
            using JsonDocument document = ParseMeasurement(line);

            JsonElement root = document.RootElement;

            Assert.Equal(
                diagnostics.TestExecutionId,
                root.GetProperty("testExecutionId").GetString());

            string measurementId =
                Assert.IsType<string>(
                    root.GetProperty("measurementId").GetString());

            string phaseName =
                Assert.IsType<string>(
                    root.GetProperty("phaseName").GetString());

            Assert.True(measurementIds.Add(measurementId));
            Assert.True(phaseNames.Add(phaseName));
        }

        Assert.Equal(measurementCount, measurementIds.Count);
        Assert.Equal(measurementCount, phaseNames.Count);
    }

    /// <summary>
    /// Verifies that concurrent recorder instances retain independent
    /// execution identities, measurement identities, and output records.
    /// </summary>
    [Fact]
    public async Task MeasureAsync_ConcurrentRecorderInstancesKeepTheirRecordsIsolated()
    {
        // Arrange
        var firstOutput = new List<string>();
        var secondOutput = new List<string>();

        string testName =
            nameof(MeasureAsync_ConcurrentRecorderInstancesKeepTheirRecordsIsolated);

        var firstDiagnostics = CreateDiagnostics(
            firstOutput,
            testName);

        var secondDiagnostics = CreateDiagnostics(
            secondOutput,
            testName);

        var bothOperationsStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        int startedOperationCount = 0;

        // Act: both independent recorders must have active measurements
        // before either measured operation is allowed to complete.
        Task firstMeasurement = firstDiagnostics.MeasureAsync(
            "phase.concurrent.first-recorder",
            async () =>
            {
                if (Interlocked.Increment(ref startedOperationCount) == 2)
                {
                    bothOperationsStarted.TrySetResult();
                }

                await bothOperationsStarted.Task;
            });

        Task secondMeasurement = secondDiagnostics.MeasureAsync(
            "phase.concurrent.second-recorder",
            async () =>
            {
                if (Interlocked.Increment(ref startedOperationCount) == 2)
                {
                    bothOperationsStarted.TrySetResult();
                }

                await bothOperationsStarted.Task;
            });

        await Task.WhenAll(
            firstMeasurement,
            secondMeasurement);

        firstDiagnostics.Flush();
        secondDiagnostics.Flush();

        // Assert: each output sink contains exactly its own record.
        string firstLine = Assert.Single(firstOutput);
        string secondLine = Assert.Single(secondOutput);

        using JsonDocument firstDocument = ParseMeasurement(firstLine);
        using JsonDocument secondDocument = ParseMeasurement(secondLine);

        JsonElement firstRoot = firstDocument.RootElement;
        JsonElement secondRoot = secondDocument.RootElement;

        Assert.NotEqual(
            firstDiagnostics.TestExecutionId,
            secondDiagnostics.TestExecutionId);

        Assert.Equal(
            firstDiagnostics.TestExecutionId,
            firstRoot.GetProperty("testExecutionId").GetString());

        Assert.Equal(
            secondDiagnostics.TestExecutionId,
            secondRoot.GetProperty("testExecutionId").GetString());

        Assert.Equal(
            testName,
            firstRoot.GetProperty("testName").GetString());

        Assert.Equal(
            testName,
            secondRoot.GetProperty("testName").GetString());

        Assert.Equal(
            "phase.concurrent.first-recorder",
            firstRoot.GetProperty("phaseName").GetString());

        Assert.Equal(
            "phase.concurrent.second-recorder",
            secondRoot.GetProperty("phaseName").GetString());

        Assert.NotEqual(
            firstRoot.GetProperty("measurementId").GetString(),
            secondRoot.GetProperty("measurementId").GetString());

        Assert.Equal(
            "Completed",
            firstRoot.GetProperty("outcome").GetString());

        Assert.Equal(
            "Completed",
            secondRoot.GetProperty("outcome").GetString());
    }
    /// <summary>
    /// Verifies that a phase name rejects whitespace and free-form content
    /// before the measured operation starts.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("WebView2.Profile")]
    [InlineData("phase with spaces")]
    [InlineData("phase/path")]
    [InlineData("phase:detail")]
    public void Measure_InvalidPhaseNameIsRejected(
        string phaseName)
    {
        // Arrange
        var output = new List<string>();

        var diagnostics = CreateDiagnostics(
            output,
            nameof(Measure_InvalidPhaseNameIsRejected));

        bool operationExecuted = false;

        // Act
        Assert.Throws<ArgumentException>(
            () => diagnostics.Measure(
                phaseName,
                () => operationExecuted = true));

        // Assert
        Assert.False(operationExecuted);
        Assert.Empty(output);
    }

    /// <summary>
    /// Verifies that flushing is idempotent and prevents later measurements.
    /// </summary>
    [Fact]
    public void Flush_IsIdempotentAndRejectsNewMeasurements()
    {
        // Arrange
        var output = new List<string>();

        var diagnostics = CreateDiagnostics(
            output,
            nameof(Flush_IsIdempotentAndRejectsNewMeasurements));

        diagnostics.Measure(
            "html.profile.cleanup",
            () => { });

        // Act
        diagnostics.Flush();
        diagnostics.Flush();

        // Assert
        Assert.Single(output);

        Assert.Throws<InvalidOperationException>(
            () => diagnostics.Measure(
                "html.profile.cleanup.retry",
                () => { }));

        Assert.Single(output);
    }

    /// <summary>
    /// Creates a recorder with a test-owned in-memory output sink.
    /// </summary>
    /// <param name="output">The collection receiving emitted records.</param>
    /// <param name="testName">The owning test method name.</param>
    /// <returns>A recorder isolated to the requested test identity.</returns>
    private static UiPerformancePhaseDiagnostics CreateDiagnostics(
        List<string> output,
        string testName)
    {
        return new UiPerformancePhaseDiagnostics(
            "DeskVault.UI.Tests.UiPerformancePhaseDiagnosticsTests",
            testName,
            output.Add);
    }

    /// <summary>
    /// Verifies the output prefix and parses the JSON payload of one record.
    /// </summary>
    /// <param name="line">The complete diagnostic output line.</param>
    /// <returns>The parsed JSON document.</returns>
    private static JsonDocument ParseMeasurement(
        string line)
    {
        Assert.StartsWith(
            UiPerformancePhaseDiagnostics.OutputPrefix,
            line,
            StringComparison.Ordinal);

        string json = line[
            UiPerformancePhaseDiagnostics.OutputPrefix.Length..];

        return JsonDocument.Parse(json);
    }
}
