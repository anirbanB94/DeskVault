# ADR-0018: Vault Health Assessment and Startup Observation Contract

## Status

Accepted

## Context

DeskVault has several established subsystems that protect and maintain different
parts of the active vault:

- encrypted SQLite persistence and database initialization;
- document metadata and canonical encrypted document-artifact consistency;
- existing-vault migration and initialization coordination;
- whole-vault restore, interrupted-restore recovery, and active-use admission; and
- application authentication and protected-session lifecycle.

Each subsystem remains authoritative for its own data, lifecycle transitions,
coordination, and failure handling. Their operational evidence has not
previously been represented through one stable Application-facing contract
that can support a consolidated, read-only vault-health assessment.

The health capability must not create a second reconciliation engine, database
integrity implementation, migration coordinator, restore-recovery mechanism,
or authentication state machine. It must consume evidence through explicit
Application boundaries and preserve the responsibilities of the existing
owners.

A health assessment also needs to distinguish three independent concepts:

- **Health state:** what the available evidence establishes about the vault.
- **Assessment completeness:** whether every required health source completed
  reliably.
- **Evidence confidence:** whether an individual finding is supported by
  verified evidence or remains unverified/ambiguous.

Collapsing those concepts would either hide a confirmed warning/unsafe finding
when another source is incomplete, or incorrectly represent an incomplete or
ambiguous assessment as verified healthy or confirmed corruption.

Existing startup owners may also complete an interrupted migration, restore
rollback, or cleanup before normal vault use is admitted. Such an outcome can
provide useful context to a later on-demand assessment, but it is not itself a
health finding and does not prove that the vault passes the remaining health
checks. Startup outcomes must be communicated without adding persisted health
history, a general-purpose event framework, or an alternate lifecycle state
machine.

## Decision

DeskVault defines a shared Application-owned vault-health contract and a
separate bounded process-local startup-observation contract.

The contracts are placed in the Application layer. Health assessment
vocabulary and aggregate types belong to the `Vaults.Queries.AssessVaultHealth`
vertical slice. Application-facing source and startup-observation ports belong
to `Application.Interfaces`. Infrastructure owns concrete access to database,
filesystem, initialization, and restore evidence. Presentation remains outside
the Application layer.

The assessment is read-only. It reports what existing owners establish; it does
not authorize or perform reconciliation, migration, repair, rollback, restore,
cleanup, key provisioning, or active-vault admission.

### Application and Ownership Boundaries

The Application contract defines:

- controlled overall health states;
- assessment completeness, independent of health state;
- evidence confidence;
- finding severity and affected-area category;
- stable source, diagnostic, presentation, and guidance identifiers;
- an immutable finding and source-result representation;
- the Application-facing `IVaultHealthCheckSource` port;
- an immutable aggregate assessment and deterministic pure aggregation;
- the separate startup-observation value and publisher/reader ports; and
- the immutable `VaultHealthProgress` / `VaultHealthProgressStage` contract
  used to publish actual assessment-stage and cancellation-capability metadata.

The currently required health sources are:

1. database integrity;
2. document/artifact consistency;
3. migration lifecycle; and
4. restore lifecycle.

The source identifier and controlled diagnostic vocabularies are stable
Application contract values. They are not arbitrary source-provided strings.

The Application source port reports a source identity and returns a controlled
source result. A source result identifies whether that source completed and
contains only findings associated with that source. It does not expose raw
exception/provider messages, filesystem paths, document identities, protected
data, credentials, or key material.

The pure `VaultHealthAssessmentAggregator` combines already-produced source
results. It does not invoke sources or own orchestration. The consolidated
Application use case that coordinates sources belongs to the Application
vertical slice. The existing document/artifact reconciliation capability
remains the only owner of reconciliation semantics; the health orchestrator
consumes its results using its explicitly coordinated assessment mode.
Database integrity and migration/restore evidence remain with their
respective Infrastructure source implementations and existing lifecycle
owners.

### Application Health Orchestration

`AssessVaultHealthHandler` is the Application use case that coordinates the
required health evidence. It invokes the database-integrity, migration-lifecycle,
and restore-lifecycle `IVaultHealthCheckSource` implementations and consumes
document/artifact evidence from the existing
`ReconcileDocumentArtifactsHandler`. Source execution is sequential and uses a
deterministic order; it does not launch concurrent full-database or filesystem
scans. The handler retains confirmed findings from sources that complete even
when another required source is incomplete or unavailable. An expected
operational source failure is represented as incomplete evidence, while
cancellation propagates as cancellation and no completed partial assessment is
returned. Unexpected programming or source-contract failures are not silently
reclassified as operational health findings.

The use case requires an authenticated `IApplicationSecuritySession`
snapshot before starting the assessment. It captures that snapshot's revision
and verifies immediately before returning that protected access remains
available and the revision is unchanged. A lock, unavailable state, or any
intervening session revision change prevents publication of the assessment as
current. This is an application-use-case authorization check; the application
security session remains the authority for session state and revision.

The normal active-vault admission boundary remains owned by the host's
`DeskVaultStartupCoordinator`. The health use case relies on the host-owned
shared active-use admission already being held for the active-vault lifetime.
It neither acquires nor releases shared admission, does not acquire the
exclusive whole-vault maintenance gate, and does not replace startup recovery
or restore admission checks. The assessment is a coordinated diagnostic
observation, not an atomic transaction spanning the database and filesystem.

### Health Progress Contract and Publication Semantics

The Application health query slice defines an immutable, UI-neutral progress
contract through `VaultHealthProgress` and `VaultHealthProgressStage`. A
notification contains only the controlled stage identifier and the
cancellation capability for that stage. It does not contain presentation text,
percentages, duration estimates, document counts, findings, diagnostic detail,
provider output, paths, document identities, credentials, or protected data.

The supported stages follow the same deterministic order as the actual health
orchestration:

1. `DatabaseIntegrity`, immediately before the registered database-integrity
   source is invoked;
2. `DocumentArtifactReconciliation`, immediately before the existing
   coordinated reconciliation handler is invoked;
3. `MigrationLifecycle`, immediately before the registered migration-lifecycle
   source is invoked, when that source is registered;
4. `RestoreLifecycle`, immediately before the registered restore-lifecycle
   source is invoked, when that source is registered; and
5. `FinalizingAssessment`, after all invoked sources have returned and the
   process-local startup observations have been collected, immediately before
   synchronous aggregate assessment.

The document/artifact reconciliation handler is a required Application
collaborator and its stage is reported whenever that handler is invoked. The
database-integrity, migration-lifecycle, and restore-lifecycle stages are
reported only when their corresponding optional source is registered and will
actually be invoked. An absent optional source is not represented by a
fabricated running notification. Its missing result remains subject to the
existing aggregation completeness rules and cannot be interpreted as a pass.

The first four source-stage notifications report `CanCancel = true`, matching
the cancellation-aware source operation boundary. The finalization notification
reports `CanCancel = false`: aggregate calculation is synchronous and is not a
user-cancellable source operation. This presentation capability does not weaken
security invalidation. Cancellation requested by session revocation, disposal,
or quiescence remains authoritative and is checked at the operation boundary
before an assessment can be returned; the captured security-session revision
must still be current before publication.

Progress is observational metadata, not an input to assessment authority. A
progress observer failure must not change source invocation, source-failure
classification, aggregation, findings, completeness, or session authorization.
The handler isolates observer failures and continues the assessment. Cancellation
of the assessment itself remains cancellation and is never converted into a
successful or partial result because progress was reported.

Presentation owns the mapping of controlled stage identifiers to safe user-
facing text, UI-thread dispatch, visible stage retention, and progress-dialog
layout. A stage notification indicates that the corresponding operation is
starting; it does not establish that the check passed. A later stage or the
finalization stage may be used by presentation to retire the preceding
execution row. A check that did not start must remain distinguishable from an
executed check, and its actual outcome is obtained only from the aggregate
assessment and its source results. Presentation may synchronize a stage
transition with application of that state to the UI, but it must keep the WinForms
message loop responsive. The Application contract defines no fixed display
interval, percentage, ETA, or visual animation policy.

### Coordinated Document/Artifact Health Assessment

The health use case invokes the authoritative #102
`ReconcileDocumentArtifactsHandler` with its explicit coordinated-assessment
option enabled. `ReconcileDocumentArtifactsQuery.UseDocumentArtifactCoordination`
defaults to `false`, preserving the established behavior of existing
reconciliation and recovery callers that do not opt in. The health-specific
mode reuses the existing `IDocumentArtifactCoordinator`; it does not add a
second scanner, a second coordination mechanism, or a repair path.

For each persisted document, the reconciler acquires that document's existing
lease before validating its expected encrypted artifact. After acquisition,
it re-reads the authoritative document metadata rather than relying on a page
that may have become stale while waiting. It then validates the current
canonical artifact ownership and existence and, when present, validates the
artifact's content identity while the lease is held. The lease is released
before the next document is assessed, so no more than one document lease is
held by the scan at a time.

For an enumerated artifact with a parseable document ID, the reconciler
acquires that document's lease and revalidates current metadata, canonical
path ownership, and artifact existence before retaining an orphan finding.
If the document appeared, became associated, or the artifact disappeared while
the scan waited for the lease, the stale orphan candidate is discarded. An
artifact that cannot be associated with a usable document ID cannot use the
per-document lease; it is retained only as an unverified/unassociated
observation. That observation is not authority to delete, repair, or otherwise
change the artifact.

The coordinated mode holds no vault-wide lock and does not hold a document
lease for the entire enumeration. An expected coordination or access failure
marks the reconciliation result incomplete while preserving findings already
established for other documents. Cancellation remains cancellation. Existing
callers that use the default, non-coordinated query retain their previous
behavior.

The Application dependency-injection composition registers
`AssessVaultHealthHandler`, the existing reconciliation handler, and the
process-local observation buffer, exposing the same buffer singleton through
its publisher and reader ports. It does not register Infrastructure source
implementations or presentation services. Infrastructure composition
registers the database-integrity, migration-lifecycle, and restore-lifecycle
source implementations behind `IVaultHealthCheckSource`.

### Active Encrypted Database Integrity Source

The database-integrity source assesses the active canonical encrypted database
itself. It uses the configured SQLite3MC provider and strict existing-key
retrieval through `IDatabaseEncryptionKeyService.GetKeyAsync()`. It does not
create a database, provision or replace key material, use a plaintext fallback,
create a backup snapshot, or invoke database initialization or migration.

The source opens the canonical database through an explicitly read-only SQLite
connection and verifies that the provider reports the main database as
read-only before executing SQL. It applies the existing database key to that
connection and performs the full `PRAGMA integrity_check` within one deferred
read transaction. The first database read establishes the SQLite read snapshot
used for the complete integrity scan; the result therefore does not combine
rows observed across different committed database states.

The read transaction relies on ordinary SQLite concurrency and lock semantics.
It does not acquire the exclusive whole-vault maintenance gate or introduce a
new vault-wide coordination mechanism. Provider busy/lock waiting is bounded.
When the integrity check cannot complete reliably because of contention,
provider failure, or unavailable evidence, the source reports an incomplete
result rather than a healthy result or unverified corruption. Cancellation
interrupts the native SQLite operation and propagates as cancellation; it is
not converted into a health finding or source-completion result.

Provider integrity details are evaluated only to determine whether the result
is healthy or establishes a confirmed integrity finding. Raw provider strings
are discarded and never enter the Application health result or ordinary logs.
A confirmed integrity finding remains retained if a later part of the scan
cannot complete, while the source completion remains `Incomplete`. Transient
key and provider-password buffers are cleared by the operation that owns them.

### Health State and Completeness

The overall health state is one of:

- `Healthy`;
- `Warning`;
- `Unsafe`; or
- `Indeterminate`.

Assessment completeness is represented separately as `Complete` or
`Incomplete`.

The aggregator applies the following deterministic state precedence:

1. If at least one verified unsafe finding exists, the overall state is
   `Unsafe`.
2. Otherwise, if at least one verified warning finding exists, the overall
   state is `Warning`.
3. Otherwise, if a required source is missing/incomplete or a retained finding
   has unverified evidence, the overall state is `Indeterminate`.
4. Otherwise, the overall state is `Healthy`.

Completeness is `Incomplete` whenever one or more required sources are missing
or report an incomplete result. Otherwise, it is `Complete`.

Health state and completeness are therefore not interchangeable. A verified
warning or unsafe finding remains in the assessment when another source is
incomplete. An incomplete source cannot downgrade a verified unsafe finding to
`Indeterminate`, hide a verified warning, or produce a verified healthy result.

All findings from accepted source results are retained. Source results and
findings are returned in deterministic order so that equivalent input evidence
produces a stable aggregate representation regardless of input enumeration
order.

### Evidence Confidence and Recommended Action

Evidence confidence is represented explicitly as `Verified` or `Unverified`.
An unverified finding is retained as evidence that requires attention, but it
does not establish confirmed unsafe corruption. When no verified warning or
unsafe finding takes precedence, an unverified finding makes the overall state
`Indeterminate`.

Recommended action is an explicit controlled contract value:

- `SafeToContinue`;
- `ContinueWithCaution`; or
- `StopAndInvestigate`.

The aggregate recommendation is the most restrictive explicit recommendation
among retained findings. In addition, an incomplete required source or an
unverified finding establishes a minimum recommendation of
`ContinueWithCaution`. The aggregate does not derive user guidance from
presentation text or arbitrary severity descriptions.

The finding contract validates the relationship between evidence confidence,
severity, and recommended action before a finding can be constructed:

- A `Verified` finding with `Unsafe` severity must recommend
  `StopAndInvestigate`.
- A `Verified` finding with `Warning` severity must recommend at least
  `ContinueWithCaution`; `StopAndInvestigate` remains valid when the source
  determines that stronger guidance is appropriate.
- A `Verified` informational finding retains its explicit controlled action.
- An `Unverified` finding is not forced to `StopAndInvestigate` solely because
  its severity is `Unsafe`. Its evidence remains unconfirmed, and aggregation
  independently raises the overall recommendation to at least
  `ContinueWithCaution`.

These constraints prevent verified unsafe or warning findings from carrying
contradictory permissive guidance without treating ambiguous evidence as
confirmed corruption.

### Safe Diagnostics and Presentation Identifiers

A finding carries only controlled enum values for its source, category,
severity, evidence confidence, diagnostic code, presentation identifier,
guidance identifier, and recommended action.

The Application contract deliberately does not carry arbitrary display text or
untrusted provider data. The presentation layer maps the controlled
presentation and guidance identifiers to known-safe user-facing descriptions
and instructions. A non-sensitive diagnostic summary can therefore be
constructed from the controlled result values and stable identifiers without
serializing internal object graphs or copying exception/provider text.

The health result, findings, and source results are immutable after
construction. Collection properties expose read-only snapshots rather than
mutable source-owned collections.

Each diagnostic code has one explicit controlled metadata mapping to its
authoritative source, affected category, evidence confidence, presentation
identifier, and guidance identifier. The `VaultHealthFinding` construction
boundary rejects a finding when any of those values disagrees with the
mapping. This keeps a diagnostic from being presented with an unrelated
source area, description, or instruction. Adding or changing a diagnostic
therefore requires updating the mapping and its contract tests together.

### Source Failure and Cancellation

A source that cannot establish reliable evidence reports an incomplete source
result where the failure is an expected operational condition that the source
contract permits it to represent. A required source that supplies no result is
also treated as incomplete by aggregation. Neither condition can produce a
verified healthy assessment.

Cancellation is not a health finding and is not an incomplete-source result.
A source must propagate cancellation as cancellation. The Application
orchestrator must propagate cancellation and must not publish a completed
partial assessment as though the required assessment completed.

### Process-Local Startup Observations

Startup observations are a separate diagnostic context, not a type of health
finding. They use an immutable `VaultStartupObservation` containing only a
controlled `VaultStartupObservationCode`.

The supported outcome vocabulary covers:

- database migration completion;
- interrupted restore rollback completion;
- restore preparation cleanup completion;
- restore terminal cleanup completion; and
- startup recovery being blocked.

An observation reports an outcome from its existing lifecycle owner. It does
not carry operation identifiers, paths, timestamps used as lifecycle proof,
journal payloads, exception messages, document identifiers, credentials, or
protected key material. A successful migration, rollback, or cleanup
observation does not prove that the vault has passed the separate on-demand
health checks.

The publisher and reader are narrow Application interfaces. The concrete
`VaultStartupObservationBuffer` is process-local, thread-safe, and bounded to
32 observations. Publication order is retained. When the capacity is reached,
the oldest observation is evicted so that the most recent outcomes remain
available. A read returns a defensive, read-only snapshot and does not drain or
acknowledge the buffer.

The buffer is not persisted history, a general-purpose event bus, a timer or
background-monitoring service, or an alternate migration/restore lifecycle
state machine. Publishing or reading an observation cannot authorize,
resume, bypass, or change the outcome of its lifecycle owner.

### Migration and Restore Lifecycle Evidence Sources

The migration and restore health sources observe lifecycle state through their
existing Infrastructure owners. They do not create independent state machines,
infer ownership from arbitrary artifacts, or execute lifecycle recovery.

#### Migration Evidence and Initialization Coordination

`MigrationLifecycleHealthCheckSource` derives the two supported migration
artifact paths directly from the configured canonical database path:

- `{DatabasePath}.migration`; and
- `{DatabasePath}.migration-backup`.

It inspects only those known artifacts. It does not recursively enumerate the
vault, infer lifecycle state from timestamps, file age, file size, or filename
alone, or open the initialization lock artifact as an independent activity
probe.

The source performs its observation through
`VaultInitializationCoordinator.ExecuteAsync(...)`. The coordinator's
operating-system-held exclusive file handle serializes the observation with
database initialization, migration staging/promotion, schema migration,
backfill, and the initialization owner's authorized cleanup. The existence of
`.initialization.lock` without a held exclusive handle is not evidence that an
initialization is active or stale; a lock file may remain after the owning
handle is released.

Migration artifacts are interpreted using the existing `DatabaseInitializer`
recovery rules and `IDatabaseFormatDetector`. A retained `.migration-backup`
that is verified as plaintext after the canonical database is known to be
encrypted is a security-sensitive residual and is reported as a verified
unsafe finding with `StopAndInvestigate` guidance. The health source preserves
the artifact. An inaccessible or ambiguous artifact is reported as incomplete
or unverified evidence; it is not described as confirmed corruption. The
source performs no deletion, promotion, migration, or repair.

#### Restore Evidence and Active-Use Admission

`RestoreLifecycleHealthCheckSource` reuses the existing restore journal store,
preparation-intent representation, and `VaultRestoreOperationPathResolver`
validation and no-orphan rules. It inspects restore state only while the normal
host-owned shared active-use admission is already held by the caller.

Shared active-use participation is obtained through the existing
`IVaultActiveUseAdmissionService` contract and remains owned by the host for the
active-vault lifetime. `VaultMaintenanceCoordinator` retains exclusive
whole-vault maintenance ownership for restore and interrupted-startup recovery;
the health source does not enter that exclusive path.

The source does not acquire, replace, or release shared admission; it does not
acquire exclusive maintenance ownership; and it does not invoke startup
recovery, cleanup, rollback, promotion, or authority selection. A valid
unresolved preparation intent or nonterminal restore journal found after
successful shared admission contradicts the startup admission invariant and is
reported conservatively as verified unsafe evidence. A residual unowned
restore artifact is classified only through the existing path resolver's
authoritative no-orphan rule. Inaccessible, malformed, or ambiguous evidence
that does not establish a definite contradiction makes the source incomplete
rather than a claim of corruption.

A restore/startup state that prevents normal shared admission is outside the
scope of on-demand health-source execution. The startup recovery owner remains
fail-closed; the health assessment is not invoked before admission and cannot
bypass that gate. A blocked startup is represented separately by the
`StartupRecoveryBlocked` observation and the existing safe startup-failure
presentation path.

#### Lifecycle Observation Publication Points

Startup observations record completed or blocked outcomes from their existing
owners. Publication is diagnostic-only: it does not grant authority, alter
recovery decisions, or change whether initialization or admission succeeds.

`DatabaseInitializer` publishes `MigrationCompleted` only after migration or
migration-recovery work observed during that initialization has completed
successfully through the normal initialization boundary, including the
existing authorized migration-backup cleanup. Routine clean initialization
without migration lifecycle work does not publish this observation. Failure or
cancellation before successful completion does not publish migration success.
The existing backup-presence condition remains the sole authority for
migration-backup cleanup; the separate lifecycle-observed condition controls
only whether completion is reported.

`VaultRestoreStartupRecoveryCoordinator` publishes the relevant restore
observation only after the corresponding owner-controlled work has completed
and its existing completion checks have succeeded:

- `InterruptedRestoreRollbackCompleted` after interrupted rollback has reached
  its verified terminal rollback state and the matching preparation intent
  has been retired;
- `RestorePreparationCleanupCompleted` after preparation cleanup and the
  existing no-orphan check succeed;
- `RestoreTerminalCleanupCompleted` after terminal cleanup and the existing
  no-orphan check succeed; and
- `StartupRecoveryBlocked` when startup recovery fails before shared admission
  can be granted.

Caller cancellation remains cancellation and is not converted into a blocked
startup observation. A blocked observation does not replace or wrap the
original recovery failure. A successful rollback or cleanup observation is
not proof that the later on-demand health assessment is complete or healthy.

These publication points preserve the existing lifecycle owners as the only
authorities for migration, restore recovery, cleanup, and active-use admission.
They do not add operation identifiers, paths, timestamps used as lifecycle
proof, journal contents, exception messages, document identifiers, or
protected key material to the process-local observation.

### Existing Lifecycle and Security Owners Remain Authoritative

The contract preserves these established boundaries:

- `VaultInitializationCoordinator` and `DatabaseInitializer` remain
  authoritative for database creation, migration staging/promotion, schema
  evolution, and initialization backfills. Presence of the initialization
  lock file alone is not proof that initialization is active or stale.
- The restore journal, preparation intent, path resolver, maintenance
  coordinator, and startup admission owner remain authoritative for
  interrupted restore recovery, rollback, cleanup, and normal active-use
  admission. A health source does not acquire or release admission ownership,
  take the exclusive maintenance gate, or make an independent restore
  authority decision.
- The existing document-artifact reconciliation handler remains authoritative
  for document/artifact relationship findings. Health assessment uses its
  opt-in coordinated read-only mode and the existing per-document lease
  contract; it does not create a parallel scanner or repair path.
- The application security session remains authoritative for authentication,
  lock state, protected access, and session revision.
- The Application layer remains independent of Infrastructure and WinForms.

## Consequences

### Positive

- Health sources and orchestration share a stable Application vocabulary
  without coupling Application contracts to persistence or presentation.
- Verified warnings and unsafe findings remain visible even when another
  required source cannot complete.
- Health state, assessment completeness, evidence confidence, and recommended
  action are communicated as distinct controlled values.
- Unverified evidence is retained conservatively without being elevated to
  confirmed corruption.
- Aggregation is pure and deterministic, making precedence and ordering
  independently testable.
- Controlled diagnostic and presentation identifiers avoid passing sensitive
  paths, document identities, raw exceptions, provider text, or protected data
  into the result contract.
- Existing lifecycle owners can report safe startup outcomes without giving
  the health feature authority over recovery or admission.
- Startup observations are bounded, process-local, immutable to readers, and
  independent of the health state and completeness calculation.
- Application composition exposes one shared buffer through narrow ports
  without adding Infrastructure or UI dependencies.
- Health progress uses a stable Application-owned contract that exposes
  actual sequential stages and cancellation capability without coupling the
  use case to WinForms or presentation wording.
- Missing optional health sources are not represented as executed stages, and
  synchronous finalization is explicitly distinguishable from cancellable
  source work.

### Negative

- Every new required source or controlled outcome code requires an intentional
  contract and aggregation review rather than being inferred dynamically.
- The observation buffer retains only the latest 32 outcomes; older outcomes
  are intentionally discarded and no durable history is available.
- Process restart clears all retained startup observations.
- A health assessment may be incomplete when an existing source cannot safely
  establish evidence; the contract favors an explicit indeterminate result
  over a false healthy claim.
- User-facing wording for controlled presentation and guidance identifiers
  must be maintained in the presentation boundary without moving arbitrary
  display text into Application contracts.

## Alternatives Considered

### Collapse Health State and Completeness into One Status

Rejected.

A verified warning or unsafe finding can coexist with an incomplete source.
One status cannot simultaneously preserve the confirmed condition and
communicate that the full assessment did not complete. Separate properties
preserve both facts without weakening the verified finding.

### Treat Any Unsafe-Severity Finding as Confirmed Corruption

Rejected.

A finding may be unverified or ambiguous. Severity alone is not proof. Evidence
confidence participates explicitly in state precedence so that unverified
unsafe evidence is retained without being represented as confirmed unsafe
corruption.

### Let an Incomplete Source Hide Confirmed Findings

Rejected.

Missing or incomplete evidence must not erase independently verified
warnings or unsafe findings. The aggregate preserves every accepted finding
and applies verified finding precedence independently from completeness.

### Put Raw Diagnostics or Filesystem Details in the Shared Result

Rejected.

Raw exception/provider text, filesystem paths, document identifiers, and
protected values create disclosure and presentation-coupling risks. Stable
controlled identifiers provide the boundary required for safe diagnostics
and localized presentation.

### Reimplement Database, Reconciliation, Migration, or Restore Inspection in the Aggregator

Rejected.

The aggregator is a pure Application operation over source results. Existing
owners retain inspection, coordination, authority, and lifecycle semantics.
Duplicating these responsibilities would create competing interpretations
of canonical vault state.

### Persist Startup Observations or Introduce a General Event Framework

Rejected.

The requirement is limited to a small amount of process-startup diagnostic
context. Persisted history and a general-purpose event system would introduce
lifecycle and retention concerns not required by the feature. A bounded
process-local buffer is sufficient.

### Put Presentation or WinForms Types in Application

Rejected.

The Application result uses controlled identifiers and remains independent of
WinForms. The UI maps those identifiers to safe wording and owns presentation
and user interaction.

## Validation Scenarios

The contract and its implementation must demonstrate at least:

1. All required sources complete with no findings and produce `Healthy`,
   `Complete`, and `SafeToContinue`.
2. A verified warning produces `Warning` and remains present when another
   required source is incomplete.
3. A verified unsafe finding produces `Unsafe` and remains present when
   another required source is incomplete.
4. Verified unsafe evidence takes precedence over verified warnings.
5. A missing or incomplete required source independently makes completeness
   `Incomplete` and prevents a verified healthy result.
6. An unverified unsafe-severity finding is retained but does not alone produce
   `Unsafe`; it produces `Indeterminate` and at least `ContinueWithCaution`.
7. An empty source result set identifies all required sources as incomplete.
8. Duplicate or null source results are rejected, and accepted results/findings
   are returned in deterministic order.
9. Assessment, source-result, finding, and observation collections cannot be
   mutated through returned read-only snapshots.
10. Cancellation propagates as cancellation and is not converted into an
    incomplete or completed health assessment.
11. Undefined controlled identifiers are rejected at construction boundaries.
12. Startup observations remain separate from health findings and do not
    affect health state or completeness.
13. Publishing more than 32 startup observations retains only the newest 32
    in publication order.
14. Concurrent observation publication and snapshot reads remain thread-safe,
    bounded, and non-mutating.
15. The publisher and reader resolve to the same Application singleton buffer.
16. The Application project has no Infrastructure or WinForms dependency for
    these contracts.
17. No health assessment contract or observation publication changes
    initialization, migration, reconciliation, restore, rollback, cleanup,
    active-use admission, or authentication behavior.
18. Diagnostic/result values contain no paths, document identities, raw
    exception/provider messages, credentials, or protected key material.
19. Every supported diagnostic code accepts only its mapped source, category,
    evidence confidence, presentation identifier, and guidance identifier;
    mismatched combinations are rejected at finding construction.
20. A verified unsafe finding cannot recommend `SafeToContinue` or
    `ContinueWithCaution`; it must recommend `StopAndInvestigate`.
21. A verified warning finding cannot recommend `SafeToContinue`, while
    `ContinueWithCaution` and the more restrictive `StopAndInvestigate` remain
    valid.
22. An unverified unsafe-severity finding remains unverified and is not forced
    to `StopAndInvestigate`; aggregation retains it and applies at least
    `ContinueWithCaution`.
23. The aggregate retains the most restrictive explicit recommendation across
    findings, including when a finding carries stronger guidance than its
    severity minimum.
24. Migration artifact paths are derived only from the configured canonical
    database path and the two established suffixes; no arbitrary directory scan
    or age/timestamp heuristic is used.
25. Migration evidence is observed inside `VaultInitializationCoordinator`'s
    existing exclusive initialization critical section; lock-file existence
    without an OS-held exclusive handle is not treated as active/stale state.
26. A verified plaintext `.migration-backup` remaining after successful
    encrypted initialization produces a verified unsafe finding and is
    preserved; ambiguous or inaccessible artifacts remain incomplete/unverified.
27. Restore evidence is inspected only while caller-owned shared active-use
    admission is already held; the health source does not acquire/release
    admission or exclusive maintenance ownership.
28. A valid unresolved preparation intent, nonterminal journal, or resolver-
    confirmed unowned restore artifact discovered after admission is reported
    conservatively without cleanup, rollback, promotion, deletion, or authority
    selection by the health source.
29. A startup condition that prevents shared admission does not invoke the
    on-demand health source; the owning startup recovery path remains fail-closed.
30. Migration completion is published only after observed migration/recovery
    work succeeds through initialization and authorized cleanup; routine clean
    startup and failed/cancelled migration work do not publish success.
31. Restore rollback and cleanup observations are published only after their
    existing owner-controlled completion checks; non-cancellation startup
    recovery failure publishes `StartupRecoveryBlocked` while preserving the
    original failure, and cancellation remains cancellation.
32. Startup-observation publication does not change migration, restore,
    rollback, cleanup, or active-use admission outcomes.
33. The Application orchestrator invokes the required health sources
    sequentially, preserves confirmed findings from successful sources when
    another required source is incomplete, and never returns a completed
    partial assessment after cancellation.
34. The orchestrator requires an authenticated session snapshot and refuses
    to return an assessment when protected access is lost or the session
    revision changes before publication.
35. Health assessment uses the existing #102 reconciliation handler in its
    opt-in coordinated mode; the default query behavior of existing callers
    remains unchanged.
36. Coordinated document assessment acquires no more than one document lease
    at a time, re-reads authoritative metadata after acquisition, and
    revalidates canonical artifact ownership and existence before retaining a
    finding.
37. An orphan candidate that becomes associated, or an artifact that
    disappears while the scan waits for its lease, does not produce a stale
    orphan finding. An artifact without a usable document ID remains an
    unverified observation and never authorizes cleanup or repair.
38. The health scan does not acquire a vault-wide lock or change host-owned
    shared active-use admission or exclusive maintenance ownership.
39. Production dependency injection resolves the Application health
    orchestrator together with the three Infrastructure health sources and
    the authoritative reconciliation handler.
40. `VaultHealthProgress` is immutable and contains only a defined
    `VaultHealthProgressStage` and the cancellation capability; it exposes no
    arbitrary UI text, percentages, durations, findings, provider details,
    paths, document identities, credentials, or protected data.
41. The Application orchestrator publishes each source-stage notification
    immediately before that source is invoked and in deterministic execution
    order. The document/artifact reconciliation stage is reported whenever
    its required handler is invoked.
42. Database-integrity, migration-lifecycle, and restore-lifecycle progress
    stages are emitted only when the corresponding optional source is
    registered and will be invoked; an absent optional source is not reported
    as running and cannot be treated as a successful result.
43. `FinalizingAssessment` is published only after all invoked source checks
    have returned and startup observations have been collected, immediately
    before synchronous aggregation, with `CanCancel = false`.
44. A progress-observer failure does not alter source execution, assessment
    results, aggregation, source-failure classification, or session
    authorization; assessment cancellation and session invalidation remain
    authoritative.
45. Presentation maps only controlled stage values to safe messages, keeps
    its UI message loop responsive, and does not infer a passed check from a
    stage-start or execution-finished notification. A check that did not run
    remains distinguishable from one that executed; authoritative outcomes
    come from the returned assessment and source results.

## Related Decisions

- ADR-0002 defines the Application vertical-slice organization and the
  separation between Application contracts, Infrastructure implementations,
  and presentation composition.
- ADR-0007 defines the WinForms Passive View/presenter interaction model
  and the session-bound modal-dialog lifetime reused by the health progress
  and results dialogs.
- ADR-0004 defines document encryption, canonical document-artifact identity,
  and document-key ownership.
- ADR-0009 defines encrypted SQLite, strict database-key retrieval, and the
  vault-initialization/migration coordination boundary.
- ADR-0014 defines the authoritative application security session, immutable
  session snapshots, and revision-aware protected access.
- ADR-0016 defines document-artifact coordination and whole-vault shared /
  exclusive maintenance ownership.
- ADR-0017 defines the authoritative restore journal, startup recovery,
  rollback, cleanup, and active-use admission boundaries.
