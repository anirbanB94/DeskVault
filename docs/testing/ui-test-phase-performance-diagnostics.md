# UI Test Phase-Level Performance Diagnostics

## Purpose and ownership

This document defines the version-one measurement record emitted by the test-only UI performance phase diagnostics in Technical Task #426.

The contract is intended for consumption by Technical Task #499. Task #499 owns workflow-level extraction, validation, association with execution mode, aggregation, summaries, sanitization, and artifact publication. It must consume this contract rather than introduce a competing measurement format.

Technical Task #427 owns evidence-backed test-harness optimization after instrumentation and workflow aggregation have established a usable baseline.

This document describes measurement output only. It does not define a new production application contract or change CI workflow behavior.

## Producer

The producer is the test-only `UiPerformancePhaseDiagnostics` class:

`tests/DeskVault.UI.Tests/Diagnostics/UiPerformancePhaseDiagnostics.cs`

A recorder instance is created for a test execution with the owning test class, test method name, and a test-owned output callback. It keeps its own measurement collection and execution identifier. It does not use process-wide shared measurement state or a shared output file.

The recorder uses `Stopwatch.GetTimestamp()` and `Stopwatch.GetElapsedTime()` for elapsed-time measurement. It records an operation outcome without serializing exception details, operation arguments, return values, document content, credentials, or filesystem paths.

## Output framing

Each completed measurement is serialized as one JSON object and passed to the configured output callback as one line. The exact version-one prefix is `DESKVAULT_UI_PHASE_V1 `, including the trailing ASCII space inside the code span. A consumer must match the prefix exactly and parse the JSON text after that space.

A version-one record has this shape:

```text
DESKVAULT_UI_PHASE_V1 {"schemaVersion":1,"testExecutionId":"0123456789abcdef0123456789abcdef","measurementId":"fedcba9876543210fedcba9876543210","testClass":"DeskVault.UI.Tests.HtmlDocumentPreviewLifecycleIntegrationTests","testName":"WorkspacePresentation_RendersHtmlAndHtmUsingDedicatedInPrivateProfile","phaseName":"production.document.render","durationMilliseconds":123.456,"outcome":"Completed"}
```

The JSON object is a single top-level object. Property names use camel case. The property order shown is the serializer's current record order, but consumers must identify properties by name and must not rely on JSON property order.

Only lines beginning with the exact prefix are phase measurement records. Other test output is not part of this contract.

## Version-one record fields

The producer emits exactly these eight fields in version one:

| Property | JSON type | Contract |
| --- | --- | --- |
| `schemaVersion` | Integer | Always `1` for this version. |
| `testExecutionId` | String | GUID in `N` format, generated once by the recorder instance and shared by its records. |
| `measurementId` | String | GUID in `N` format, generated separately for each measurement. |
| `testClass` | String | Fully qualified test class name supplied when the recorder is created. |
| `testName` | String | Test method name supplied when the recorder is created. |
| `phaseName` | String | Stable, non-sensitive phase identifier supplied to the measurement call. |
| `durationMilliseconds` | Number | Elapsed monotonic duration in milliseconds, rounded to three decimal places. |
| `outcome` | String | One of `Completed`, `Failed`, or `Cancelled`. |

All eight fields are required. The version-one producer does not emit an execution-mode field, timestamp, exception payload, or arbitrary measurement-context object. Consumers should treat a different field set or unsupported schema version as a contract mismatch, not silently reinterpret it as version one.

### Identifier semantics

`testExecutionId` identifies the recorder instance that owns the measurement. All measurements emitted by that instance share the same value.

`measurementId` identifies an individual measurement. It is not a replacement for the execution identifier.

Both identifiers are generated using `Guid.ToString("N")`: 32 hexadecimal characters without braces or hyphens.

`testClass` and `testName` identify the test associated with the recorder. `phaseName` identifies the operation measured within that test.

A test execution may emit multiple measurements, and the same phase name may be measured more than once. Consumers must not assume one record per test or one record per phase.

### Phase-name grammar

Phase names are identifiers, not free-form diagnostic messages. The recorder enforces these rules:

- The first character must be a lowercase ASCII letter (`a` through `z`).
- Remaining characters may be lowercase ASCII letters, digits, dots, hyphens, or underscores.
- Uppercase characters, whitespace, path separators, colons, and other punctuation are rejected.

Equivalent regular expression:

```regex
^[a-z][a-z0-9._-]*$
```

Examples used by the instrumentation include:

- `ui.sta.host-setup`
- `ui.sta.test-body`
- `production.host.startup`
- `production.security.authenticate`
- `production.database.initialize`
- `document.html.import`
- `production.document.render`

Phase names must not contain document names, document content, vault paths, temporary directories, credentials, or other variable or sensitive values.

### Duration semantics

The recorder captures a monotonic start timestamp with `Stopwatch.GetTimestamp()` and calculates elapsed time with `Stopwatch.GetElapsedTime(startedAt)`. It rounds the resulting milliseconds to three decimal places using `MidpointRounding.AwayFromZero`.

`durationMilliseconds` is a duration, not a wall-clock timestamp or a performance threshold. It may serialize as an integer or decimal JSON number depending on the measured value and rounding.

The duration covers the operation supplied to the measurement helper. For example, `production.document.render` surrounds the actual production HTML renderer's `RenderAsync` invocation. Other phases can measure work inside or around that invocation.

Measurements can be nested or overlap. For example, `ui.sta.test-body` can include the durations of more specific operations executed by the test body. Consumers must not sum nested or overlapping durations and interpret the result as total test wall-clock time. Overall test and workflow elapsed time remain separate measurements.

No functional test should assert a minimum or maximum wall-clock duration based on these diagnostic values.

### Outcome semantics

The `outcome` field has exactly these version-one values:

| Value | Meaning |
| --- | --- |
| `Completed` | The measured operation returned successfully. |
| `Failed` | The measured operation threw an exception other than `OperationCanceledException`. |
| `Cancelled` | The measured operation threw `OperationCanceledException` (including derived cancellation exceptions). |

The recorder creates the measurement in the operation's `finally` path, so completed, failed, and cancelled operations retain duration and outcome information. The measurement helper rethrows the original operation exception or cancellation rather than replacing it with a diagnostic exception.

The record deliberately does not include the exception type, message, stack trace, or other exception details.

## Buffering, flush, and record ordering

Measurements are accumulated by the owning recorder and emitted when `Flush()` is called.

- Calling `Flush()` while any measurement is active throws `InvalidOperationException`; the records are not emitted by that call.
- A successful flush emits the buffered measurements through the configured output callback.
- A successful flush is idempotent; subsequent flush calls do not emit duplicate records.
- New measurements are rejected after a successful flush.

Concurrent measurements can complete in a different order from the order in which they started. Consumers must not infer execution sequence or causality from output order. Use the identifiers and test/phase fields for correlation.

The UI test harness buffers records while STA-owned work and test-owned resources are completing, then writes the lines through the owning test's output channel. Task #499 should extract prefixed lines from the output associated with each test result and retain that test-result association.

## Consumption requirements for Technical Task #499

Task #499 should:

1. Extract output associated with each UI test result and select only lines beginning with the exact `DESKVAULT_UI_PHASE_V1 ` prefix.
2. Remove the prefix and parse the remaining text as one JSON object.
3. Validate `schemaVersion` equals `1` and validate the eight required properties and their JSON types.
4. Validate both identifiers use GUID `N` format.
5. Validate `phaseName` against `^[a-z][a-z0-9._-]*$`.
6. Validate `durationMilliseconds` is a finite, non-negative JSON number.
7. Validate `outcome` is exactly `Completed`, `Failed`, or `Cancelled`.
8. Preserve the originating test result association when collecting records.
9. Associate records with the `no-coverage` or `coverage` invocation using workflow execution context.

Execution mode is deliberately not included in the version-one record. The workflow knows which test invocation produced a result and must associate the record with that mode externally. It must not infer execution mode from the test name, class, phase name, or duration.

Malformed, incomplete, or unsupported-version records are invalid diagnostic input. Detection and workflow enforcement belong to Task #499. Diagnostic extraction must not cause functional test failures to be hidden or reclassified as successful.

This contract does not authorize publishing unrestricted test output. Task #499 remains responsible for sanitization and an explicit artifact allowlist.

## Security and data minimization

The phase record is limited to the eight defined fields. Do not add or encode:

- Document plaintext or embedded document content.
- Encryption keys, key material, or credentials.
- Protected vault contents or protected filesystem contents.
- Sensitive filesystem paths, profile directories, or temporary artifact locations.
- Exception messages, stack traces, or arbitrary diagnostic payloads.
- HTML payloads, rendered content, browser script results, or measured-operation arguments and return values.

The intended diagnostic data is limited to test class and method identifiers, generated GUID identifiers, controlled phase identifiers, elapsed duration, schema version, and controlled outcome.

## Versioning

The version-one prefix and JSON `schemaVersion` identify the same contract generation:

- Prefix: `DESKVAULT_UI_PHASE_V1 `
- JSON property: `schemaVersion: 1`

A breaking change to record framing, required fields, property names, types, or semantics requires a new versioned prefix and schema version. A future consumer must reject unsupported schema versions rather than interpreting them as version one.

## Responsibility boundaries

**Technical Task #426 owns:**

- The reusable test-only timing mechanism.
- Phase instrumentation in the identified HTML/WebView2 UI test classes.
- The versioned measurement output contract documented here.

**Technical Task #499 owns:**

- Workflow-level extraction and validation.
- Association with coverage and no-coverage execution modes.
- Aggregation and performance summaries.
- Diagnostic JSON and job-summary generation.
- Sanitization and allowlisted artifact publication.
- Workflow failure enforcement and hosted baseline verification.

**Technical Task #427 owns:**

- Evidence-backed UI test-harness optimization after instrumentation and workflow aggregation have established a usable baseline.

The measurement contract is diagnostic evidence. It does not prove that measured work is unnecessary and does not authorize optimization or removal of functional test scenarios.
