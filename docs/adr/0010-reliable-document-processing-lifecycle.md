# ADR-0010: Reliable Document Processing Lifecycle

## Status

Accepted

## Context

DeskVault processes an imported document through a separate Application-layer
workflow:

```text
Stored Document
    ↓
Extract
    ↓
Normalize
    ↓
Chunk
    ↓
Persist Derived Result
```

Document import and document processing are intentionally separate
responsibilities. The import workflow establishes the stored document and
its persistent metadata, while the processing workflow creates the derived
document representation.

The initial processing implementation supports extraction, normalization,
chunking, transactional chunk replacement, repeated processing, cancellation,
and failure handling. Investigation of the processing lifecycle identified a
concurrency and stale-result problem.

An older processing attempt can retain an older `Document` snapshot and later
publish a status update after a newer attempt has already changed the
document state.

Similarly, chunk replacement is transactional for an individual replacement
operation, but persisted chunks are not associated with a processing attempt.
An older processing result can therefore replace chunks produced by a newer
processing attempt.

Cancellation during extraction can also leave a document persisted in
`Processing` because cancellation may occur after the processing state
transition but before derived content is published.

Repeated sequential processing is deterministic and existing transactional
replacement prevents duplicate chunks from accumulating. These properties
must be preserved while adding protection against competing processing
attempts.

The processing lifecycle therefore requires an authoritative mechanism that
can identify which processing attempt is current and prevent obsolete
attempts from publishing state or derived content.

The lifecycle also needs to distinguish three concerns that were previously
represented through a combined `DocumentStatus`:

```text
Document lifecycle
Processing execution
Derived knowledge availability
```

These concerns must remain independent.

Document processing lifecycle consistency is distinct from document-artifact
consistency. A persisted document record and its encrypted `.dvault` artifact
cross a database/filesystem persistence boundary. An interrupted import or
removal can therefore leave metadata and the corresponding encrypted
artifact temporarily inconsistent. That consistency problem must be handled
by document-artifact reconciliation and explicit recovery rather than by
changing the processing generation model.

## Decision

DeskVault will use a **monotonic processing generation** as the authoritative
processing-attempt identity for a document.

Each document will have a persisted processing generation.

The generation represents the ordering of processing attempts for that
document:

```text
Document
    |
    +-- ProcessingGeneration = 5
```

When a new processing attempt starts, the persistence boundary will
atomically establish the next generation:

```text
Current generation: 5
        ↓
Start processing
        ↓
Current generation: 6
        ↓
Processing attempt identity: 6
```

The processing attempt retains the generation it acquired.

All state and derived-content publication performed by that attempt must be
conditional on that generation still being authoritative.

If another processing attempt has already established generation `N + 1`,
attempt `N` is obsolete and must not overwrite the newer processing state or
derived content.

### Atomic Attempt Acquisition

Generation acquisition must occur atomically at the persistence boundary.

The implementation must not rely on a read-increment-write sequence in the
Application layer because two concurrent processing attempts could otherwise
observe the same previous generation.

The authoritative persistence operation must establish a unique, ordered
generation for each processing attempt.

### Processing Execution State Publication

Processing execution state is represented independently through:

```text
NeverProcessed
Processing
Succeeded
Failed
Cancelled
```

`ProcessingState` is the source of truth for processing execution. The legacy
`DocumentStatus` may remain temporarily as a compatibility projection while
persistence migration is performed, but it is not the processing execution
source of truth.

Processing state transitions must be protected by the same processing
generation. An obsolete processing attempt must not be able to overwrite a
newer processing state.

A renderer may observe processing information for presentation, but it must not
change processing state as a side effect of rendering.

### Durable Lifecycle Persistence

The independent lifecycle model is durable, not merely an in-memory domain
projection.

The `Documents` persistence record stores:

```text
LifecycleState
ProcessingState
ProcessingGeneration
LastSuccessfulProcessingGeneration
LastSuccessfulProcessingRuleVersion?
```

The legacy `DocumentStatus` column remains as a compatibility projection while
existing callers and historical data are transitioned, but it is not the
authoritative source of lifecycle or processing execution state.

Each derived knowledge representation is persisted independently through a
`DocumentKnowledgeAvailabilities` record identified by `(DocumentId,
Representation)`:

```text
Representation
State
LastAvailableProcessingGeneration?
```

Generic document persistence must restore and update all of these values
without silently discarding processing lineage or unrelated knowledge state.

`UpdateAsync` therefore preserves `ProcessingGeneration`,
`LastSuccessfulProcessingGeneration`, and
`LastSuccessfulProcessingRuleVersion` in addition to ordinary document
metadata. Processing-state publication and knowledge-availability publication
remain separate persistence concerns.

Processing-store publication may update the legacy `DocumentStatus`
compatibility projection and the durable `ProcessingState`. A successful
processing publication establishes the concrete MVP2
`KeywordSearch` availability as an explicit `Available` representation in the
same atomic publication boundary. This does not make future knowledge
representations dependent on processing success; each representation remains
independently owned by its own availability lifecycle.

### Derived Content Publication

Persisted document chunks represent the current successful derived processing
result.

Chunk replacement and successful-processing publication must form a single
atomic persistence boundary for an authoritative processing generation.

The successful publication operation must:

1. verify that the supplied processing generation is still authoritative;
2. replace the document's derived chunks with the candidate derived result;
3. set `LastSuccessfulProcessingGeneration` to the same processing generation;
4. establish or refresh the concrete MVP2 `KeywordSearch` knowledge availability
   as `Available`, associated with the same processing generation;
5. commit the successful derived result, its processing lineage, and the
   concrete `KeywordSearch` availability as one transaction.

The processing execution outcome is `Succeeded`. The legacy `DocumentStatus`
may still receive a compatibility projection during persistence migration.
Derived knowledge availability is a separate state and must not be inferred
solely from the processing execution outcome.

The same successful publication must also persist
`LastSuccessfulProcessingRuleVersion` for the processing-rule version that
produced the candidate result.

For the concrete MVP2 `KeywordSearch` representation, the candidate derived
result becomes searchable only when the persisted `KeywordSearch` availability
is established as `Available` and its `LastAvailableProcessingGeneration`
matches the successful processing generation. Searchability must not be
inferred solely from the presence of chunks or
`LastSuccessfulProcessingGeneration`.

Conceptually:

```text
Extract
    ↓
Normalize
    ↓
Chunk
    ↓
ONE TRANSACTION
    ├── Replace derived chunks
    ├── LastSuccessfulProcessingGeneration = current generation
    ├── KeywordSearch = Available @ current generation
    └── LastSuccessfulProcessingRuleVersion = current processing-rule version
    ↓
Commit
```

The candidate derived result remains non-authoritative until the transaction
commits successfully.

If processing fails, is cancelled, or the generation becomes stale before the
transaction commits, the transaction must not leave a partially replaced
derived result behind. The previous successful derived result and its
`LastSuccessfulProcessingGeneration` must remain intact.

An obsolete processing attempt must not replace chunks produced by a newer
authoritative attempt.

Existing deterministic replacement behavior must be preserved so that
successful repeated processing does not accumulate duplicate chunks.

### Cancellation and Failure

Cancellation remains cooperative and must continue to propagate through the
processing pipeline.

A cancelled processing attempt must not leave the document permanently in
`Processing` or publish misleading derived content as though that attempt
completed successfully.

When a processing attempt is cancelled:

- The cancelled processing generation remains obsolete and must not publish
  further state or derived content.
- A previously successful derived result remains identified by
  `LastSuccessfulProcessingGeneration` and is not removed or replaced.
- Processing outcome is represented as `Cancelled`; previously available
  knowledge representations remain associated with their last valid
  processing generation unless an explicit representation lifecycle operation
  changes them.
- In particular, cancellation or failure of a later processing attempt must
  not remove or reset previously available `KeywordSearch` knowledge.
- Cancellation must not remove or replace previously successful chunks.
- The cancellation recovery state transition must itself be conditional on
  the processing generation remaining authoritative, so an obsolete attempt
  cannot overwrite a newer attempt's state.

Processing failures remain distinct from cancellation. A non-cancellation
processing failure must publish `Failed` only when the failing processing
generation is still authoritative. Failures must not result in a document
being reported as successfully processed when the derived result is
incomplete or belongs to an obsolete attempt.

Parser-specific resource-limit breaches are non-cancellation processing
failures. These include configured limits on structured-document nesting
depth and node count, CSV rows, columns, field length and total cells, INI
entries and line length, and corresponding resource dimensions enforced by
other supported formats.

A parser resource-limit breach that prevents complete extraction must follow
the same generation-aware `Failed` publication rule as any other
non-cancellation processing failure. The incomplete candidate must not enter
the successful derived-content publication transaction.

The previous successful chunks, `LastSuccessfulProcessingGeneration`,
`LastSuccessfulProcessingRuleVersion`, and previously available
`KeywordSearch` knowledge must remain intact when a later authoritative
processing attempt fails at a parser resource boundary. An obsolete attempt
must not publish a failure state over a newer attempt.

Cancellation and failure handling must respect the same authoritative
generation used for successful publication.

### Application-Facing Outcome and Diagnostic Projection

The Application layer may expose a stable, typed document-processing outcome
and diagnostic projection to presentation consumers. This projection
translates the existing processing-handler result or an exception propagated
by the processing workflow. It does not replace or extend the persisted
document lifecycle or processing-execution state model.

The Application-facing outcome distinguishes the following operation results:

- `Succeeded` represents successful completion reported by the processing
  handler.
- `NotFound` represents an operation whose requested document record could
  not be resolved. It is a document-resolution outcome, not a processing
  failure or a successful processing attempt.
- `Failed` represents an unsuccessful processing attempt. Controlled
  diagnostic categories may distinguish supported resource-boundary and
  content-integrity failures from unexpected processing failures.
- `Cancelled` represents cooperative processing cancellation. Existing
  cancellation recovery remains authoritative and cancellation continues to
  propagate through the processing operation.
- `Superseded` represents an attempt that is no longer authoritative because
  its processing generation has been superseded. It is an attempt-level
  outcome, not a persisted processing state or a replacement for the current
  authoritative document outcome.

The outcome projection is an Application-level translation boundary:

- It does not acquire or advance processing generations.
- It does not publish or recover processing state.
- It does not retry processing or manage a second processing state machine.
- It does not persist diagnostics or change successful processing lineage.
- It does not infer, calculate, or modify knowledge availability.
- It remains independent of WinForms, Infrastructure persistence, and
  presentation-specific wording or layout.

Diagnostic identifiers provide the stable mapping contract. Diagnostic
descriptions and next-action guidance must be controlled, safe text. They
must not expose raw exception messages, stack traces, protected document
content, plaintext, filesystem paths, parser internals, encryption details,
credentials, or other sensitive implementation information.

Exception classification is a translation operation only. It must not
swallow, replace, or suppress the processing exception or bypass the
generation-aware failure publication and cancellation-recovery behavior
defined above. A caller may use the safe classification while preserving the
original exception propagation semantics.

Specific diagnostic categories may be assigned only when the existing
Application-owned exception or result provides reliable evidence for that
classification. An exception type that can also describe an unsupported
operation inside an already selected extractor must not, by itself, be
treated as proof that the document format is unsupported. Unclassified
processing exceptions use the controlled generic failure diagnostic.

The projection does not make `Superseded` a new persisted `ProcessingState`.
It also does not make `NotFound` a document lifecycle state. The authoritative
processing generation and persisted processing state remain governed by this
decision, while each derived knowledge representation remains governed by its
independent availability lifecycle.

### Processing Rule Version

`ProcessingGeneration` identifies a processing attempt and establishes
which attempt is authoritative.

`DocumentProcessingRuleVersion` identifies the processing behavior used
by that attempt, including the applicable extraction and normalization
rules.

These concepts are intentionally independent:

```text
ProcessingGeneration
    ↓
Which processing attempt?

DocumentProcessingRuleVersion
    ↓
Which processing rules produced the result?
```

Equivalent processing behavior must resolve to the same processing-rule
version, while behaviorally relevant rule changes must be capable of
producing a different version.

The processing-rule version does not replace, derive from, or participate
in authoritative generation fencing.

### Last Successful Processing Generation

The document persistence boundary also records the last processing generation
whose derived result was successfully published.

`ProcessingGeneration` identifies the current authoritative processing attempt.
`LastSuccessfulProcessingGeneration` identifies the most recent processing
attempt for which derived content and the corresponding successful document
state were published.

These values serve different purposes and must not be treated as interchangeable.

A successful processing attempt updates
`LastSuccessfulProcessingGeneration` in the same atomic transaction that
replaces its derived content and records the successful processing lineage.
Knowledge availability is associated with the corresponding derived
representation separately.

The generation therefore becomes the last-successful generation only when the
corresponding derived representation and successful document state have been
committed together.

Starting a new processing attempt advances `ProcessingGeneration` but does not
change `LastSuccessfulProcessingGeneration`.

When a processing attempt is cancelled:

- If `LastSuccessfulProcessingGeneration` identifies a previously successful
  result, cancellation recovery publishes the legacy `DocumentStatus = Available`
  compatibility projection and preserves that result.
- If no successful processing generation exists, cancellation recovery
  publishes the legacy `DocumentStatus = Imported` compatibility projection.
- Cancellation must not modify `LastSuccessfulProcessingGeneration`.

All updates to `LastSuccessfulProcessingGeneration` and cancellation recovery
remain conditional on the processing generation being authoritative.

### Last Successful Processing Rule Version

The document persistence boundary also records the processing-rule version
associated with the last successfully published derived representation.

`DocumentProcessingRuleVersion` identifies the processing behavior used by
the processing attempt. `LastSuccessfulProcessingRuleVersion` identifies
the processing-rule version of the derived result represented by
`LastSuccessfulProcessingGeneration`.

These values are intentionally paired:

```text
LastSuccessfulProcessingGeneration
            +
LastSuccessfulProcessingRuleVersion
            ↓
The same successfully published derived representation
```

A successful processing attempt updates `LastSuccessfulProcessingRuleVersion`
in the same atomic transaction that replaces its derived chunks, publishes
the legacy `DocumentStatus = Available` compatibility projection, and updates
`LastSuccessfulProcessingGeneration`.

The processing-rule version must never become current independently of the
successful derived representation. Starting a new processing attempt advances
`ProcessingGeneration` but does not change the last successful processing-rule
version.

When a processing attempt is cancelled, fails, or becomes stale, the prior
successful processing-rule version remains intact together with the prior
successful derived result. If no successful processing result exists, the
processing-rule version remains unknown (`NULL`).

The processing-rule version is lineage metadata, not a replacement for
processing generation and not part of authoritative generation fencing.

### Knowledge Availability and Generation Association

Knowledge availability answers a different question from processing execution.

Processing state answers:

```text
Did the processing attempt succeed?
```

Knowledge availability answers:

```text
Is this particular derived representation currently usable?
```

Each derived representation has an independent availability state:

```text
Unavailable
Available
Stale
Failed
```

The current concrete MVP2 representation is `KeywordSearch`.

A processing attempt may finish with:

```text
ProcessingState = Succeeded
```

while other knowledge representations remain `Unavailable`, `Stale`, or
`Failed` without treating the processing attempt as failed. For the concrete
MVP2 `KeywordSearch` representation, successful processing publication
establishes `Available` for the same successful processing generation.

When a representation is `Available` or `Stale`, its
`LastAvailableProcessingGeneration` identifies the successful processing
generation whose derived knowledge it represents.

The generation is normally positive for knowledge produced by the current
processing lifecycle. Generation `0` is additionally valid for historical
knowledge whose producing generation cannot be recovered from legacy
persistence. This is an explicit unknown-history value, not a fabricated
attempt identity.

The persistence/domain invariant is:

```text
Available/Stale
    → LastAvailableProcessingGeneration is not NULL
    → LastAvailableProcessingGeneration >= 0
    → LastAvailableProcessingGeneration <= LastSuccessfulProcessingGeneration
```

A knowledge record with a generation greater than the document's
`LastSuccessfulProcessingGeneration` is inconsistent and must be rejected at
the domain or persistence/migration boundary rather than silently retained or
rewritten.

For the concrete MVP2 `KeywordSearch` representation, successful
processing publication establishes `KeywordSearch = Available` for the same
successful processing generation as part of the atomic persistence boundary.
This makes current keyword search immediately usable without introducing a
dependency on any future knowledge or indexing representation. The general
knowledge-availability model remains independent, so other representations
may still be `Unavailable`, `Stale`, or `Failed` without changing the
processing outcome or the availability of `KeywordSearch`.

### Legacy Lifecycle Migration and Historical Knowledge

Legacy documents originally stored a combined `DocumentStatus` and did not
persist independent lifecycle, processing, or knowledge-availability records.

The migration establishes compatible independent state without fabricating
historical information.

The compatibility projection is:

```text
Status = Imported
    → LifecycleState = Active
    → ProcessingState = NeverProcessed
    → KeywordSearch = Unavailable

Status = Processing
    → LifecycleState = Active
    → ProcessingState = Processing
    → KeywordSearch = Available @ LastSuccessfulProcessingGeneration
      when a previous successful generation exists
    → when LastSuccessfulProcessingGeneration = 0 and persisted legacy
      DocumentChunks exist, KeywordSearch = Available @ 0

Status = Failed
    → LifecycleState = Active
    → ProcessingState = Failed
    → KeywordSearch = Available @ LastSuccessfulProcessingGeneration
      when a previous successful generation exists
    → when LastSuccessfulProcessingGeneration = 0 and persisted legacy
      DocumentChunks exist, KeywordSearch = Available @ 0

Status = Indexed / Available
    → LifecycleState = Active
    → ProcessingState = Succeeded
    → KeywordSearch = Available @ LastSuccessfulProcessingGeneration

Status = Archived
    → LifecycleState = Archived
    → ProcessingState reflects a known successful prior processing result
      when one exists; otherwise NeverProcessed
    → KeywordSearch follows the same historical-success rule
    → when LastSuccessfulProcessingGeneration = 0 and persisted legacy
      DocumentChunks exist, KeywordSearch = Available @ 0

Status = Deleted
    → LifecycleState = Deleted
    → ProcessingState reflects a known successful prior processing result
      when one exists; otherwise NeverProcessed
    → KeywordSearch = Unavailable
```

For legacy `Indexed` or `Available` documents where
`LastSuccessfulProcessingGeneration = 0`, migration preserves the fact that
usable knowledge existed while leaving its producing generation explicitly
unknown:

```text
ProcessingState = Succeeded
KeywordSearch = Available
LastAvailableProcessingGeneration = 0
```

For legacy `Processing`, `Failed`, or `Archived` documents where
`LastSuccessfulProcessingGeneration = 0`, persisted `DocumentChunks` are
valid migration evidence that historical keyword knowledge existed even
though the producing processing generation cannot be recovered:

```text
ProcessingState = Processing / Failed / NeverProcessed
KeywordSearch = Available
LastAvailableProcessingGeneration = 0
```

The exact `ProcessingState` remains determined by the legacy status projection.
For `Archived`, the lifecycle remains `Archived`; for `Processing`, it remains
`Processing`; and for `Failed`, it remains `Failed`.

Persisted chunk evidence is migration-specific historical evidence. It does not
change the runtime rule that processed content is searchable only when
persisted `KeywordSearch` availability is `Available` and its
`LastAvailableProcessingGeneration` aligns with the document's
`LastSuccessfulProcessingGeneration`.

A legacy `Imported` document is not treated as searchable merely because
persisted chunk rows exist, and a `Deleted` document remains unavailable.
Migration must not use chunk presence to override those lifecycle semantics.

Migration must not invent a positive historical generation.

Schema migration and lifecycle backfill are separate responsibilities. The EF
Core migration creates the durable schema; the retry-safe backfill interprets
legacy `Status`, existing persisted chunk evidence, and knowledge state to
populate independent lifecycle and knowledge state. The backfill runs after
schema migration inside the existing vault initialization critical section.

If the backfill is interrupted, its transaction must roll back completely and
the same vault must be safe to retry. Existing availability records are not
overwritten merely because startup is being repeated.

### Concurrency

For repeated processing of the same document, persistence behavior must be
deterministic.

If multiple processing attempts compete for the same document, only the
authoritative processing generation may publish the resulting state and
derived content.

The implementation must not rely on timing assumptions to determine which
attempt is authoritative.

### Processing Resource Boundary

Document processing must operate within an explicit maximum plaintext-size
boundary.

The configured boundary applies to plaintext produced while decrypting the
stored document for processing. The decryption boundary must evaluate the
cumulative plaintext size before allocating buffers for the next encrypted
chunk.

If the next decrypted chunk would cause the configured maximum to be
exceeded, processing must fail with the dedicated
`DocumentResourceLimitExceededException`.

A resource-limit failure is a processing failure, not a successful completion
and not a cancellation. The existing processing lifecycle therefore records
the processing attempt as `Failed` through the normal generation-aware failure
publication path.

The resource boundary is a processing policy and does not change the
encrypted document format, encryption algorithm, or key-management boundary.

The reader contract keeps the resource limit optional so consumers outside
the processing workflow are not implicitly subject to the processing
boundary.

The boundary limits decrypted source materialization. It is not a
process-wide operating-system memory cap. Extractors, normalization, and
chunking may still materialize representations of content within the
supported processing boundary; those stages remain subject to the bounded
input established here.

Processing also enforces an explicit maximum processed-text size.

The configured processed-text boundary applies to text accumulated by
document extraction and normalization before chunking. Implementations must
check the cumulative processed-text size before accepting additional content.

If the configured maximum processed-text size would be exceeded, processing
must fail with the dedicated `DocumentResourceLimitExceededException`.

The decrypted-source boundary and processed-text boundary are independent
processing-policy limits. The decrypted-source boundary protects source
materialization, while the processed-text boundary protects accumulation of
the derived textual representation.

#### Format-Specific Parser and Structure Limits

Decrypted-source and processed-text limits do not independently bound every
parser structure, intermediate representation, or traversal operation.
Complete document processing must also enforce the applicable format-specific
resource limits at the parsing and extraction boundaries.

The configured limits include the following dimensions where applicable to a
supported format:

- Structured-document nesting depth.
- Structured node count.
- CSV row count, column count, individual field length, and total cell count.
- INI section/entry structural-node count, entry count, and line length.
- Corresponding structure, expansion, or traversal dimensions for other
  supported formats where such limits are defined by the processing policy.

The CSV field-length and INI line-length limits count decoded .NET string
characters (`string.Length`, UTF-16 code units), not source bytes. The separate
`MaxDecryptedDocumentBytes` boundary limits source bytes. This unit distinction
must remain explicit in configuration documentation and boundary tests.

The applicable dimensions depend on the parser and extraction format. Parser
resource boundaries must be enforced by the relevant parsing or extraction
component; a final processed-text-size check is not a substitute for bounding
structure traversal or intermediate materialization.

Each configured dimension must be checked at the earliest practical boundary
that can prevent excessive materialization or traversal. Where the parser API
allows incremental checks, processing must not wait until the full structure
has been traversed or materialized before detecting that a configured limit
has been exceeded.

A parser resource-limit breach that prevents complete extraction must fail
explicitly. Parser-structure boundary failures are represented by
`DocumentStructureLimitExceededException`; the relevant source-size and
processed-text boundaries use their dedicated `DocumentResourceLimitExceededException`
where applicable. These are non-cancellation processing failures and must
follow the generation-aware failure-publication rules defined above.

A parser must not return a prefix or truncated semantic representation as
though it were a successful complete result when a hard processing limit has
prevented complete extraction. A deliberate bounded preview is a separate
presentation contract and must not be used to turn a processing-limit breach
into successful complete knowledge.

A structure-limit failure must not publish the failed candidate as the new
derived result. If a previous successful result exists, its chunks,
`LastSuccessfulProcessingGeneration`, `LastSuccessfulProcessingRuleVersion`,
and existing `KeywordSearch` availability must remain intact. The current
generation may be recorded as `Failed` only while it remains authoritative;
an obsolete attempt must not overwrite the state of a newer generation.

These parser-specific limits constrain the configured dimensions. They do not
establish a process-wide operating-system memory cap, a universal CPU-time
quota, or a guarantee against allocations performed internally by third-party
parser libraries beyond the boundaries the application can enforce.

Neither the decrypted-source boundary nor the processed-text boundary is a
process-wide operating-system memory cap. Parser-specific preview limits
remain separate from these processing resource policies.

### Architectural Boundaries

The processing lifecycle remains an Application-layer use case.

The Application layer continues to depend on application-defined persistence
abstractions.

EF Core, SQLite, database transactions, and generation-persistence mechanics
remain Infrastructure concerns.

The design does not introduce a dependency on search, embeddings, vector
storage, or AI processing.

The existing encrypted SQLite provider and database key-management boundary
remain unchanged.

### Document Artifact Consistency

Document processing lifecycle consistency and document-artifact consistency
are separate architectural concerns.

The document record in SQLite is the authoritative metadata representation,
while the corresponding encrypted `.dvault` artifact is the authoritative
stored-content representation. Their relationship crosses the database and
filesystem persistence boundary.

Each document therefore has one canonical managed artifact identity derived
from its document identifier:

```text
%LOCALAPPDATA%\DeskVault\Documents\{DocumentId}.dvault
```

Ownership is an exact identity rule, not a filename-only rule. A persisted
`StoredFilePath` is considered an owned artifact reference only when it
resolves to that document's canonical managed artifact. A path containing the
same `{DocumentId}.dvault` filename in another directory is not considered
owned by the document.

The canonical ownership rule is enforced through application-defined storage
abstractions. Ordinary document opening and lifecycle operations resolve the
managed artifact from `DocumentId` rather than trusting the persisted physical
path. Reconciliation may inspect `StoredFilePath` as evidence, but it must
validate the reference against the canonical ownership boundary before it is
classified as valid.

Artifact reconciliation is responsible for detecting and safely classifying
pre-existing inconsistencies such as:

- a persisted document record whose expected encrypted artifact is missing;
- a persisted document record whose stored artifact reference is outside its
  canonical document-owned boundary;
- an encrypted artifact with no corresponding persisted document record;
- an encrypted artifact that exists but cannot be opened or validated;
- an encrypted artifact that is readable but whose decrypted content does not
  match the persisted document identity;
- incomplete import or removal operations that leave metadata and artifacts
  inconsistent.

Readability alone is not sufficient to establish a valid relationship.
For a readable artifact associated with a persisted document, reconciliation
must compare the SHA-256 identity of the decrypted content with the
document's persisted `Sha256Hash`. A different content hash is an explicit
content-mismatch outcome and must not be treated as a match.

A persisted artifact-reference ownership mismatch must be surfaced as a path
mismatch and must not be treated as a valid readable artifact merely because
the file exists or the filename matches the document identifier.

Artifact reconciliation must remain detection-oriented. The reconciliation
query reports findings but does not perform destructive repair.

### Artifact Recovery

Recovery is a separate Application-layer capability that consumes the
reconciliation result and applies only explicitly safe recovery actions.

The safe automatic recovery rule for an orphaned artifact is:

```text
Artifact is orphaned
        ↓
Document identity is known
        ↓
No persisted document with that identity exists
        ↓
Artifact path is the canonical managed path for that identity
        ↓
Cleanup may proceed
```

If the artifact has no usable document identity, if a persisted document with
that identity still exists, or if canonical ownership validation fails, the
artifact is preserved for further recovery.

Missing expected artifacts are not silently recreated. Unreadable or invalid
artifacts are not silently replaced. Path mismatches are not adopted. Content
mismatches are not silently overwritten or repaired.

Recovery therefore prefers preservation when evidence is insufficient rather
than destructive normalization.

Recovery must be retry-safe. If cleanup is interrupted or a repeated
reconciliation finds the same orphan again, repeating the recovery operation
must converge without modifying a valid document/artifact relationship.

A successful orphan cleanup removes only the confirmed canonical artifact
owned by the absent document identity. It must not select another document's
artifact or use an arbitrary persisted physical path as the deletion target.

Recovery must not change the processing generation, processing state, or
derived chunks of any document. Processing-generation authority remains
governed exclusively by this ADR's processing lifecycle rules.

### Chunk Identity and Provenance

Processing generation provides the lifecycle identity required to prevent
obsolete processing attempts from publishing stale results.

It does not replace the separate requirement for stable chunk identity and
provenance.

Stable application-level chunk identity, document relationship, ordering,
content identity, and longer-term retrieval traceability are addressed
separately by the document chunk identity and provenance work.

The processing lifecycle must therefore expose sufficient generation
information for that work without coupling the lifecycle implementation to
search, embeddings, vectors, or AI-specific models.

This separation also keeps artifact reconciliation and recovery independent
from chunk identity and provenance.

## Alternatives Considered

### No processing attempt identity

Rejected.

Document ID alone cannot distinguish competing processing attempts. An older
attempt can therefore publish stale state or derived content after a newer
attempt has started.

### GUID-only processing attempt identity

Rejected as the authoritative ordering mechanism.

A GUID can uniquely identify an attempt but does not inherently provide an
ordering relationship between attempts. The lifecycle requires deterministic
ordering so that an older attempt can be recognized as obsolete after a newer
attempt is established.

### Generic repository-wide concurrency handling

Rejected for this lifecycle decision.

The stale-result problem is specific to the document-processing workflow.
Introducing processing-generation semantics into every generic document CRUD
operation would unnecessarily broaden the responsibility of the generic
document repository.

Processing-specific lifecycle behavior should remain behind
processing-oriented application abstractions.

### Generation stored independently from the document

Rejected.

The document is the natural persistence boundary for the authoritative
ordering of processing attempts. Storing the generation independently would
introduce another coordination point for determining which attempt is
current.

### Generation column on every document chunk

Not selected for the lifecycle implementation.

The processing generation protects chunk publication at the document
processing boundary. Adding the generation redundantly to every chunk would
increase the persistence model without being required for the lifecycle
guarantee.

Stable chunk identity and provenance are addressed separately.

### Treat processing success as universal knowledge availability

Rejected.

Successful processing establishes the concrete MVP2 `KeywordSearch`
representation as available, but it must not imply that every future or
unrelated knowledge representation is available. Representation-specific
availability remains independently governed.

### Treat knowledge-stage failure as processing failure

Rejected.

A representation-specific failure must remain scoped to that representation and
must not implicitly change unrelated processing or document lifecycle state.

## Consequences

### Positive

* Processing attempts have an authoritative ordered identity.
* Older processing attempts cannot overwrite newer processing state.
* Older processing results cannot replace newer authoritative derived content.
* Same-document concurrent processing has deterministic persistence semantics.
* Sequential repeated processing remains deterministic and idempotent.
* Existing transactional chunk replacement remains useful.
* Processing execution remains separated from derived knowledge availability.
* The concrete MVP2 `KeywordSearch` representation becomes available atomically
  with successful processing at the same authoritative generation.
* Searchability is governed by persisted representation availability and
  generation alignment rather than inferred from chunks alone.
* Previously available `KeywordSearch` knowledge survives later failed,
  cancelled, or stale processing attempts.
* Processing-specific lifecycle concerns remain separated from generic document
  CRUD.
* Document-artifact consistency has a distinct reconciliation boundary.
* Reconciliation can distinguish ownership, readability, and content identity.
* Safe orphan cleanup can converge after interrupted import or removal
  lifecycles.
* Application and Domain remain independent of EF Core and SQLite.
* The design remains compatible with the existing encrypted SQLite persistence
  boundary.
* Format-specific parser resource-limit breaches are explicit processing
  failures rather than successful truncated results.
* Failed parser-boundary checks cannot replace the last successful derived
  result or its processing lineage.

### Negative

* The document persistence model requires a new processing-generation field.
* Processing persistence operations become conditional on the authoritative
  generation.
* Additional lifecycle tests are required.
* Existing repository and processing-store contracts may require
  processing-specific lifecycle operations.
* Individual knowledge representations require explicit availability semantics,
  while the concrete MVP2 `KeywordSearch` representation participates in the
  successful processing publication boundary.
* Generic document updates must preserve processing lineage rather than
  treating the document as metadata-only state.
* Database schema evolution requires an EF Core migration and an explicit
  lifecycle/knowledge backfill for historical documents.
* The transitional compatibility projection of legacy `DocumentStatus` will
  coexist until lifecycle persistence migration is complete.
* Document-artifact reconciliation and recovery require additional detection,
  validation, and recovery-path tests.
* Format-specific processing limits require per-format configuration,
  enforcement, and boundary tests; they do not provide a universal memory or
  CPU-time bound for parser libraries.

These trade-offs are acceptable because stale-result protection is required
for a reliable document-processing lifecycle and artifact consistency must be
handled explicitly at the database/filesystem boundary.

## Implementation Constraints

The implementation must:

* establish processing generation atomically;
* prevent obsolete attempts from publishing document state;
* prevent obsolete attempts from publishing derived chunks;
* preserve transactional chunk replacement;
* make successful derived-content replacement, processing lineage, and
  `LastSuccessfulProcessingGeneration` update one atomic commit boundary;
* keep document lifecycle state independent from processing execution state;
* keep processing execution state independent from knowledge availability;
* persist lifecycle, processing, and knowledge availability independently;
* preserve complete processing lineage across generic document updates;
* associate `Available` and `Stale` knowledge with a non-negative processing generation;
* establish concrete MVP2 `KeywordSearch` availability atomically with a successful
  processing publication and associate it with the same processing generation;
* require persisted `KeywordSearch` availability and generation alignment before
  treating processed content as searchable;
* preserve previously available `KeywordSearch` knowledge when a later processing
  attempt fails, is cancelled, or becomes stale;
* permit generation `0` only as explicit historical unknown-producing-generation semantics;
* during legacy lifecycle migration, allow persisted `DocumentChunks` to establish
  historical `KeywordSearch = Available @ 0` only for `Processing`, `Failed`, or
  `Archived` documents whose `LastSuccessfulProcessingGeneration = 0`;
* preserve `Imported` and `Deleted` legacy knowledge as `Unavailable`;
* treat legacy persisted chunk evidence as migration-specific historical evidence
  rather than a runtime replacement for persisted knowledge availability;
* reject knowledge availability whose generation is greater than the document's
  `LastSuccessfulProcessingGeneration`;
* preserve deterministic repeated processing;
* provide consistent cancellation behavior;
* provide consistent failure behavior;
* preserve existing extraction, normalization, chunking, and persistence
  boundaries;
* avoid logging sensitive document or security material;
* preserve the encrypted SQLite database boundary and existing database key
  management;
* remain independent of search, embeddings, vectors, and AI processing;
* keep document-artifact reconciliation separate from processing-generation
  authority;
* keep reconciliation detection-oriented and separate from destructive
  recovery;
* never silently recreate, overwrite, adopt, or activate document artifacts
  during reconciliation;
* keep destructive orphan cleanup behind an explicit safe recovery decision
  supported by sufficient evidence;
* only clean an orphan when its document identity is known, no persisted
  document with that identity exists, and canonical ownership validation
  succeeds;
* preserve missing, unreadable, invalid, path-mismatch, and content-mismatch
  findings when evidence is insufficient for safe cleanup;
* verify readable artifact content identity against the persisted document
  SHA-256 before classifying the relationship as matched;
* preserve valid document/artifact relationships during recovery;
* make recovery safe to repeat after partial execution or repeated
  reconciliation;
* never use an arbitrary persisted physical path as the ordinary document
  read or deletion target;
* enforce the configured maximum plaintext size before allocating the next
  decrypted chunk;
* distinguish resource-limit failures from cancellation and successful
  processing;
* enforce applicable format-specific parser structure limits, including
  nesting depth, structured node count, CSV row/column/field/cell dimensions,
  and INI entry/line dimensions;
* check configured parser limits at the earliest practical parsing or
  extraction boundary to prevent excessive materialization or traversal;
* fail complete processing explicitly when a hard parser limit prevents
  complete extraction rather than publishing truncated content as success;
* preserve the last successful chunks, processing generation, rule version,
  and knowledge availability when a later processing attempt fails because a
  resource boundary was exceeded;
* publish a resource-limit failure as `Failed` only when that processing
  generation remains authoritative;
* keep parser-specific processing limits separate from intentional bounded
  preview behavior;
* acknowledge that configured parser boundaries do not establish a process-wide
  operating-system memory cap or universal CPU-time quota;
* preserve the existing encrypted document format and key-management
  boundary;
* keep processing resource policy separate from parser-specific preview
  limits;
* resolve ordinary document-owned artifact access from the document
  identifier;
* validate persisted artifact references against the canonical managed
  document-owned artifact before treating them as valid;
* reject or surface same-identity artifact paths outside the managed document
  storage boundary as ownership mismatches.

The exact Application method signatures, EF Core implementation details,
migration shape, and test structure are implementation concerns of the
reliable processing work and the separate document-artifact reconciliation
and recovery work.

## Related Decisions and Work

* ADR-0003 defines document import as separate from subsequent document
  processing.
* ADR-0005 establishes SQLite / EF Core as the persistence boundary for
  document metadata, processing state, and derived chunks.
* ADR-0008 establishes the semantic distinction between intentional bounded
  previews and resource-limit failures that prevent complete extraction.
* ADR-0009 establishes the encrypted SQLite provider and database
  key-management boundary.
* The reliable document processing lifecycle investigation established the
  need for authoritative processing-attempt identity and stale-result
  protection.
* The persistence design requires independent state persistence, historical
  lifecycle backfill, and lossless processing lineage restoration.
* The document-artifact reconciliation work establishes a separate
  consistency boundary between persisted document metadata and encrypted
  document artifacts.
* The document-owned artifact boundary work establishes canonical
  `{DocumentId}.dvault` identity and managed-storage ownership enforcement.
* The artifact-reconciliation recovery work establishes safe, explicit orphan
  cleanup and preservation of ambiguous findings.
* The bounded document-processing resource policy is part of this lifecycle
  decision.
* Stable chunk identity and provenance are tracked separately.
* Document-artifact reconciliation and recovery are tracked separately from
  database migration recovery.

## Result

DeskVault will treat processing generation as the authoritative ordered
identity of a document-processing attempt.

Processing execution state and derived-knowledge availability are independent:

```text
ProcessingState
└── NeverProcessed / Processing / Succeeded / Failed / Cancelled

KnowledgeAvailability[]
└── Unavailable / Available / Stale / Failed
```

Processing state and derived content may be published only while the
processing attempt remains authoritative.

Document-artifact consistency is handled separately through reconciliation
between persisted document metadata and encrypted `.dvault` artifacts.

The document-artifact consistency boundary uses canonical document-owned
artifact identity. Ordinary document access resolves the managed artifact from
the document identifier, while reconciliation treats persisted physical
artifact references as evidence that must satisfy the canonical ownership
rule before they are considered valid.

Reconciliation additionally verifies decrypted content identity against the
persisted document SHA-256 before classifying an artifact relationship as
matched.

Recovery remains separate from detection and may automatically clean only a
confirmed canonical orphan whose identity is known, whose document is no
longer persisted, and whose ownership validation succeeds. Missing,
unreadable, path-mismatch, content-mismatch, or otherwise ambiguous findings
are preserved for further recovery rather than normalized destructively.

Recovery does not alter processing-generation authority, processing state, or
derived chunks. Knowledge availability remains independently governed by its
representation lifecycle.

Legacy lifecycle migration may use persisted `DocumentChunks` as explicit
historical evidence of keyword knowledge when a `Processing`, `Failed`, or
`Archived` document has `LastSuccessfulProcessingGeneration = 0`. That
evidence is converted into `KeywordSearch = Available @ 0` without inventing
a historical processing attempt. `Imported` and `Deleted` documents remain
unavailable, and runtime searchability continues to require persisted
knowledge availability and generation alignment.

Format-specific parser resource limits are part of the complete processing
contract. If a configured hard limit prevents complete extraction, that
processing attempt fails instead of publishing a truncated result as complete
knowledge. The failure follows generation-aware publication rules and cannot
replace previously successful chunks, their processing lineage, or the
associated `KeywordSearch` availability. These configured boundaries constrain
their named dimensions but do not establish a process-wide memory cap or a
universal CPU-time quota.

This separation prevents obsolete processing attempts from overwriting newer
document state or derived content while ensuring that database/filesystem
artifact inconsistencies are detected and handled without weakening encrypted
storage, key-management, ownership, or document-processing lifecycle
boundaries.

Successful processing-rule lineage remains bound to that same successful
derived result and processing generation rather than becoming independently
authoritative.
