# Process-Sensitive Windows Test Isolation

## Purpose

This document records the targeted test-execution isolation strategy for
Windows tests that start, coordinate, or clean up operating-system processes.

The strategy is intended to improve repeatability of process-sensitive tests
without globally disabling test parallelization, reducing test coverage,
adding automatic retries, or changing production behavior.

## Observed CI Failure Evidence

The post-merge Test workflow run on `main`, commit
`24a3d255eb4e9836d1bad3ba1e38bd162a91b91e`, was recorded as run
`47991233281` (workflow run #563).

Three attempts of that same workflow run were observed:

- Attempt 1 failed in
  `BoundedProcessRunnerTests.Run_WhenExecutionTimesOut_TerminatesDescendantProcessTree`.
  The child process identifier was not reported and captured output was empty.
- Attempt 2 failed in the same descendant-process test and in
  `WindowsEncryptionKeyServiceTests.GetOrCreateKeyAsync_WhenCalledConcurrently_PersistsOneAuthoritativeKey`.
  The latter reported an I/O failure because `master.key` was being used by
  another process.
- Attempt 3 again failed in the descendant-process test because the child
  process identifier was not reported.

The ARM64 validation job passed in the observed attempts. The failing Test job
did not complete the coverage report, summary, and artifact publication path.

These were repeated attempts of one workflow run, not three independent
workflow executions.

## Local Baseline and Diagnostic Evidence

Before introducing collection-level isolation, the four targeted process and
cross-process cases were each executed 20 times locally:

- `AcquireAsync_WhenOwningProcessTerminates_ReleasesOperatingSystemLease`:
  20/20 passed.
- `CreateAsync_WhenProcessTerminatesDuringManifestCreation_LeavesOnlyIncompleteStagingAndPreservesEarlierBackup`:
  20/20 passed.
- `Run_WhenExecutionTimesOut_TerminatesDescendantProcessTree`:
  20/20 passed.
- `GetOrCreateKeyAsync_WhenCalledConcurrently_PersistsOneAuthoritativeKey`:
  20/20 passed.

A separate diagnostic executed both data rows of
`WindowsWorkstationSecurityEventSourceTests.Reconciliation_WhenPrimaryWtsSessionNotificationIsSuppressed_LocksAuthenticatedSessionForPersistentState`
for 20 consecutive rounds. All 40 case executions passed.

An earlier full local solution run using project-level sequential scheduling
reported one workstation-notification shutdown timeout. The corresponding
Infrastructure test project passed in its subsequent complete project run.
That timing-sensitive observation is retained as diagnostic evidence; it is
not treated as a process-host failure or as proof of a production defect.

## Isolation Strategy

### Solution project scheduling

The Test workflow invokes the solution test command with
`-maxcpucount:1`:

`dotnet test .\DeskVault.slnx -maxcpucount:1 --no-restore --collect:"XPlat Code Coverage"`

This limits MSBuild project-level parallel execution for the solution test
invocation. It does not globally disable xUnit's collection-level parallel
execution within a test assembly.

### Selective xUnit collection isolation

A shared collection definition is linked into the Infrastructure and
Integration test projects:

`tests/Shared/ProcessSensitiveTestCollectionDefinition.cs`

The collection uses `DisableParallelization = true`. The process-sensitive
collection therefore does not execute alongside other xUnit collections in
the same test assembly. Test classes outside this collection retain the
existing xUnit parallel execution behavior.

The collection is applied only to these six classes:

Infrastructure.Tests:

- `BoundedProcessRunnerTests`
- `CanonicalVaultDirectoryResolverTests`
- `DocumentArtifactLeasePathResolverTests`
- `DocumentArtifactCoordinatorTests`

Integration.Tests:

- `ActiveVaultProcessIntegrationTests`
- `ProcessHostLifecycleTests`

Diagnostic-only tests and unrelated test classes are not included merely
because their names mention process hosting or operating-system behavior.

### Explicit non-goals

This strategy does not:

- Disable parallelization globally.
- Add automatic retries or suppress intermittent failures.
- Reduce the test suite or remove test scenarios.
- Change production process, vault, encryption, or cleanup behavior.
- Replace the separate native ARM64 validation job.

## Post-Change Local Validation

After applying the collection definition and attributes, the following
validation completed successfully:

| Validation | Result |
| --- | ---: |
| Focused Infrastructure process-sensitive tests | 25/25 passed |
| Focused Integration process-sensitive tests | 10/10 passed |
| Complete Infrastructure.Tests project | 724/724 passed |
| Complete Integration.Tests project | 152/152 passed |
| Complete solution test suite | 2,553/2,553 passed |
| Solution test failures | 0 |
| Solution test skipped | 0 |

The full solution command also generated Cobertura coverage XML for:

- DeskVault.Application.Tests
- DeskVault.Infrastructure.Tests
- DeskVault.Integration.Tests
- DeskVault.Shared.Tests
- DeskVault.UI.Tests

The build succeeded.

These results establish local validation for the current changes. They do
not establish that the CI failure is permanently eliminated or replace the
required independent GitHub Actions validation.

### Post-Isolation Repeatability Results

After applying the selective collection isolation, the four baseline scenarios
were each executed 20 consecutive times. Every invocation ran exactly one
test case and passed with zero failures and zero skips.

| Scenario | Consecutive executions | Cases passed |
| --- | ---: | ---: |
| Document-artifact lease release after owning-process termination | 20/20 | 20 |
| Backup manifest creation interrupted by process termination | 20/20 | 20 |
| Descendant process-tree termination after timeout | 20/20 | 20 |
| Concurrent encryption-key creation persists one authoritative key | 20/20 | 20 |
| **Total** | **80/80** | **80** |

The descendant-process termination and concurrent encryption-key scenarios,
which had failed in the observed CI run, both passed all 20 post-isolation
executions locally.

The detailed per-execution logs and CSV/text summary were retained locally
under `%TEMP%\DeskVault-PBI-440-Step7-PostIsolation-Retry1-20261208`.

These repeated local executions supplement the complete local solution
validation. They do not replace the requirement for three consecutive,
distinct successful GitHub Actions Test workflow executions.

## Failure Diagnostics

When a process-sensitive test fails, classify the evidence before changing
code or broadening isolation:

1. **Functional failure:** an assertion or expected application result is
   incorrect after the relevant process has started and completed.
2. **Process startup or readiness failure:** the child process does not start,
   does not become ready within its bounded deadline, or fails to report
   expected startup data such as its process identifier.
3. **Operating-system resource contention:** an explicit sharing violation,
   lock acquisition failure, or resource ownership conflict is reported.
4. **Termination or cleanup failure:** process-tree termination, lease
   release, or bounded shutdown does not complete within its deadline.
5. **Test-environment or infrastructure failure:** the runner, operating
   system, test host, or CI environment fails independently of the asserted
   application behavior.

Preserve the complete test name, exception, captured process output, timeout
or deadline, test project, workflow run and attempt, and relevant cleanup
diagnostics. Do not classify a failure as fixed solely because a later
isolated execution passes.



## CI Acceptance and Coverage Preservation

The local results are preliminary evidence. Completion requires:

- Three consecutive successful, distinct full Test workflow executions after
  the isolation changes are committed.
- Successful completion of the full solution tests in each execution.
- Successful coverage report and summary generation.
- Successful coverage artifact publication.
- Successful native ARM64 validation.
- No automatic retry mechanism that hides a failed test execution.

A rerun attempt of an existing workflow run is not a distinct workflow
execution for the three-run acceptance criterion.

The CI workflow must continue to run the full solution test suite and retain
its coverage reporting, summary, artifact upload, and separate ARM64
validation behavior.



## Architectural Impact

The changes are limited to test-execution configuration and test-class
grouping. They do not alter runtime application behavior or production
concurrency contracts. The ADR impact assessment is recorded in the
ADR Impact Review section below.

## ADR Impact Review

### ADR-0016: Active-Vault Concurrency Contract

**Decision: No amendment required.**

This work changes only test execution scheduling and xUnit collection
membership. It does not change canonical vault identity, document-artifact
lease ownership or lifetime, workspace optimistic concurrency, or the
shared/exclusive whole-vault maintenance gate.

The targeted collection is a test-runner isolation boundary, not a new
production concurrency mechanism. The accepted concurrency contract remains
unchanged.

### ADR-0017: Vault Backup and Restore Contract

**Decision: No amendment required.**

This work does not change backup capture, component consistency, protected-key
recovery, isolated restore staging, promotion, rollback, or interrupted-restore
recovery behavior.

The existing backup and restore validation scenarios remain applicable.
The complete solution test suite passed after the test-execution changes, and
no test scenarios were removed or skipped.

### Overall ADR Decision

Both ADRs remain accepted and unchanged. No production architecture decision,
contract, or responsibility boundary is introduced or revised by this work.
The changes are limited to test infrastructure reliability.
