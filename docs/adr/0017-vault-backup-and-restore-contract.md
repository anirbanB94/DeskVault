# ADR-0017: Vault Backup and Restore Contract

## Status

Accepted

## Context

DeskVault is an offline-first application whose usable vault state is distributed
across multiple protected persistence components. A complete vault depends on
the relationship between:

- the encrypted SQLite database (`DeskVault.db`), which is authoritative for
  persisted document identities and metadata;
- the canonical encrypted document artifacts under `Documents`, each named by
  its document identity and stored with the `.dvault` extension; and
- the protected document-encryption and database-encryption key artifacts
  under `Security` (`master.key` and `database.key`).

A copy of only the database, only the document directory, or only the
protected key files does not establish a recoverable vault. The database and
filesystem are separate persistence resources, and the key files are protected
by Windows DPAPI using `DataProtectionScope.CurrentUser`. Their successful
copy does not establish that they can be unprotected in another Windows user
context or on another device.

The existing architecture already assigns distinct responsibilities to
document-artifact reconciliation, database initialization and migration,
active-vault concurrency, application-session authorization, and key
identity/provisioning. A vault-level recovery contract must compose those
boundaries without replacing them or claiming an atomic transaction across
SQLite and the filesystem.

There is no general-purpose cloud or cross-device recovery service in scope.
The recovery contract is local-first and must preserve the established
ciphertext and key lineage rather than creating a new key lineage to make an
unusable backup appear restorable.

## Decision

DeskVault defines a vault backup as a versioned logical recovery set containing
one coherent encrypted database snapshot, the exact canonical encrypted
document artifacts represented by that database snapshot, and the protected
key-recovery artifacts required to access those existing encrypted assets.

A backup is not considered complete or restorable merely because its files
were copied. The manifest, component inventory, component integrity, database
to-document relationships, key identity/version relationships, and supported
recovery prerequisites must all validate before the backup is reported as
restorable.

The architecture separates protected-key recovery, consistent backup capture
and publication, staged restore and authority transition, and user-facing
presentation. These are distinct capabilities with explicit security,
persistence, and presentation boundaries; each implementation must conform
to this contract and preserve the existing decisions referenced below.

For single-file publication, the logical backup set is represented as a
versioned inner ZIP archive and then protected by a versioned authenticated
encrypted envelope. The physical `.dvaultbackup` file is always the `DVLTENC2`
envelope; an unencrypted or raw ZIP is never a supported single-file package.
The inner package descriptor, manifest, and envelope have separate version
boundaries. The existing directory-backed restore representation remains
supported as a distinct input form.

## Logical Backup Set

### Required Components

A complete logical backup set contains:

1. Exactly one encrypted SQLite database snapshot at the canonical relative
   component path `Database/DeskVault.db`.
2. Zero or more canonical encrypted document artifacts at
   `Documents/{document-id}.dvault`, where each document ID is obtained from
   the database snapshot.
3. Exactly one protected document-encryption key recovery component at
   `Security/master.key`.
4. Exactly one protected database-encryption key recovery component at
   `Security/database.key`.

The database snapshot is the authority for the set of document identities in
the backup. The backup process must not derive the expected document set from
an arbitrary recursive filesystem enumeration, a directory listing, or a
persisted physical file-path string. For each document ID represented by the
snapshot, Infrastructure resolves the canonical document-artifact path from
the ID. Persisted physical paths are not authoritative artifact identities.

The document artifacts remain encrypted `.dvault` records. The database
snapshot remains encrypted SQLite state. The two protected key components are
the exact protected artifacts needed to retrieve the established document and
database keys under the supported recovery target. The logical backup does
not contain plaintext document content or plaintext key material.

### Component Descriptor and Backup Identity

The backup descriptor is versioned independently of the encrypted database,
document-record, and key-payload formats. The current manifest format is
version `1` and records:

- the format version;
- a unique backup ID;
- a stable, non-secret logical vault identity;
- a UTC creation timestamp;
- the supported recovery target;
- versioned key-recovery protection metadata; and
- the complete component inventory.

Each component descriptor records its component kind, canonical relative path,
positive byte size, SHA-256 digest, and the applicable document ID or key ID
and key version. Document artifacts carry their document identity. Document
and database key-recovery components carry the key identity and key version
for their respective purposes. The database snapshot has no document or key
identity fields of its own.

The logical vault identity is derived deterministically from the document-key
and database-key identities using a domain-separated versioned identity
calculation. The document-key identity and database-key identity are supplied
in that role order. Key versions are not part of the logical vault identity;
versions describe concrete key material within an established lineage, while
`KeyId` identifies the lineage. The identity is not secret material and is
not an authentication signature.

The component paths are canonical and purpose-bound:

| Component kind | Canonical relative path | Identity relationship |
| --- | --- | --- |
| Database snapshot | `Database/DeskVault.db` | One snapshot; no document or key identity |
| Document artifact | `Documents/{document-id}.dvault` | Path is derived from the non-empty document ID |
| Document key recovery | `Security/master.key` | Document key purpose, `KeyId`, and `KeyVersion` |
| Database key recovery | `Security/database.key` | Database key purpose, `KeyId`, and `KeyVersion` |

The manifest is the descriptor for the logical component set, not another
encrypted vault data component. In a single-file package, it is stored as the
`manifest.json` entry inside the inner ZIP archive. It remains the sole
authority for the component inventory, component identities, canonical paths,
sizes, digests, and key-recovery relationships. The physical package-format
descriptor is separate and does not duplicate that inventory.

## Single-File Backup Package Format

### Physical Encrypted Envelope

A published single-file vault backup uses the `.dvaultbackup` extension and
its physical file representation is always the DeskVault authenticated
encrypted envelope identified by the eight-byte magic `DVLTENC2`. The current
physical envelope format version is `2`. A raw ZIP archive, including a ZIP
whose entries would otherwise form a valid DeskVault logical backup, is not a
supported `.dvaultbackup` representation and must be rejected by the package
reader before ZIP parsing. The envelope signature and version are mandatory;
there is no raw-ZIP or unencrypted-package fallback.

The envelope encrypts the complete inner ZIP archive, including its package
format descriptor, logical manifest, and every component entry. For each
package, DeskVault generates an independent random 256-bit content-encryption
key and protects that key with Windows DPAPI using
`DataProtectionScope.CurrentUser` and a dedicated package-content-key DPAPI
entropy value. This
package content key is separate from the existing document-encryption and
database-encryption keys. It does not replace, derive, re-protect, or change
the identity or version of either vault key.

The envelope uses AES-256-GCM in authenticated records. Each data record
carries at most 1 MiB of plaintext, uses a fresh 96-bit nonce and a 128-bit
authentication tag, and authenticates the complete envelope header, record
type, sequence number, and declared plaintext length as associated data. A
separate authenticated terminal record binds the completed data-record count
and total plaintext length. Missing completion records, altered or reordered
records, truncation, and trailing data are invalid. The reader authenticates
the complete envelope before it exposes a seekable stream of the inner ZIP
bytes to archive parsing or component validation.

The envelope format version is independent of every inner format version.
The current version boundaries are:

- physical encrypted envelope: `DVLTENC2`, version `2`;
- inner logical package descriptor: identifier
  `DeskVault.VaultBackupPackage`, version `1`, stored at `format.json`;
- logical backup manifest: version `1`, stored at `manifest.json`.

The inner package version is also independent of the encrypted SQLite
database format, encrypted document-record format, and protected-key payload
format. A change to one format does not implicitly change any other version.
The package reader must reject an unsupported physical envelope version or
unsupported inner package identifier/version; it must not infer compatibility
from a matching filename extension or from the presence of a ZIP signature.

### Inner ZIP Archive and Manifest Authority

The authenticated plaintext carried by the envelope is one ZIP archive. The
archive contains exactly:

1. `format.json`, containing the package-format identifier and version only;
2. `manifest.json`, containing the existing versioned logical backup
   descriptor and the sole component inventory; and
3. the exact component files declared by that manifest, at their canonical
   relative component paths.

The required component paths remain `Database/DeskVault.db`, zero or more
`Documents/{document-id}.dvault` entries, `Security/master.key`, and
`Security/database.key`. The archive does not contain a second component
inventory, ZIP directory entries, internal staging ownership records,
coordination artifacts, SQLite sidecars, restore journals, or unrelated
filesystem entries. The `format.json` descriptor identifies the physical
inner package format; it does not determine which vault components belong to
the backup. `manifest.json` remains authoritative for that decision.

The package reader validates the complete archive inventory against the
format descriptor and manifest before the backup is accepted. Duplicate,
missing, unexpected, ambiguous, or unsupported entries are rejected. Archive
entry names and declared component paths must satisfy the canonical path and
identity rules in this ADR. The reader rejects traversal and rooted paths,
alternate path separators, unsafe or non-canonical names, case-insensitive
collisions, directory or non-regular-file entries, and entries that do not
correspond to a manifest-declared component. Entry counts and expanded data
sizes are bounded by the implementation's package resource limits. The
reader does not extract arbitrary archive paths or allow archive entries to
choose destinations outside the operation-owned restore candidate.

The package writer streams the inner ZIP archive directly into the encrypted
envelope writer. It must not create a plaintext ZIP temporary file on disk.
The temporary file used for publication contains only the encrypted physical
envelope; its existence does not create a plaintext archive staging path.

### Directory-Backup Compatibility Boundary

The existing directory-backed backup representation remains supported as a
separate restore input. The restore workflow may receive the legacy backup
directory path or its `manifest.json` path; when the manifest path is
provided, the workflow resolves the containing directory and uses the existing
logical backup-set validation and candidate-staging contract. This compatibility applies to directory-backed backup sets only.
It does not authorize an unencrypted ZIP file with a `.dvaultbackup`
extension, and it does not create a legacy raw-ZIP package format.

## Supported Recovery Target and Key Prerequisites

### Original Windows DPAPI CurrentUser Context

The only recovery target defined by this contract is the original Windows
DPAPI `CurrentUser` protection context, represented by the manifest recovery
target `OriginalWindowsDpapiCurrentUser`.

Both canonical key artifacts are protected with Windows DPAPI using
`DataProtectionScope.CurrentUser`. A backup preserves the exact protected key
artifact bytes. It does not re-protect the key under a different context, add a
portable wrapping key, derive a replacement key, or imply that copying a DPAPI
blob makes it portable.

Restoration is supported only where the original DPAPI CurrentUser context
can unprotect the protected key artifacts. A different Windows user profile
or another device is not a supported target under this contract. The
manifest's recovery-target declaration is a prerequisite statement, not proof
that the target context is currently available; the restore workflow must
verify the actual key-retrieval prerequisites before it reports success or
promotes the restored vault.

No cross-user, cross-profile, or cross-device key portability is implied.
Any future portable recovery representation requires a separately designed
and explicitly authorized key-recovery decision; it is not obtained by
copying the existing DPAPI artifacts and is not introduced by this ADR.

### Recovery-Only Protected-Key Boundary

Before canonical promotion, the two protected key-recovery components are
recovered together through the dedicated `IVaultKeyRecoveryService`
capability. This is distinct from strict existing-key retrieval:
the supplied backup components are not yet the canonical `master.key`
and `database.key` files, so recovery must operate on the exact component
bytes supplied by the backup workflow rather than reading or changing
canonical key state.

The recovery service first validates the manifest and then checks the
actual protected document-key and database-key byte arrays against their
component descriptors, including exact byte sizes and SHA-256 digests.
Only after those checks does it invoke Windows DPAPI using
`DataProtectionScope.CurrentUser` to unprotect the artifacts.

The existing shared `ProtectedEncryptionKeyPayload` decoder remains the
authoritative payload-format implementation. Recovery validates the
document and database purposes independently and requires each decoded
`KeyId` and `KeyVersion` to match the corresponding manifest descriptor.
It preserves legacy raw-key payloads at version `0` and retains the
deterministic legacy identity derived from the exact protected artifact.
The recovered pair must have distinct key identities and distinct key
material, and the role-ordered vault identity computed from the recovered
keys must match the manifest.

The service returns neither key unless both artifacts pass the complete
validation. If either DPAPI operation, payload decode, metadata comparison,
vault-identity check, or cancellation boundary fails, any key material
already recovered is cleared and no partial pair is returned.

The recovery operation is non-provisioning and non-authoritative. It does
not call either `GetOrCreateKeyAsync()` provisioning interface, read or
write the canonical key files, replace or re-protect either supplied
artifact, or publish recovered keys as active vault state. The caller
retains ownership of the supplied protected input buffers. The recovery
service clears its local protected-artifact copies and plaintext DPAPI
payloads. The returned disposable recovery result owns both key buffers
and clears both when disposed.

Production composition exposes the recovery capability through
`SessionAuthorizedVaultKeyRecoveryService`. It requires an authenticated
application security session and an unchanged session revision. If
cancellation or a session transition is observed after the inner recovery
operation has acquired both keys, the complete recovery result is disposed
and neither key is returned. The final snapshot check is the authorization
point for returning the pair; a later lock cannot revoke material already
returned to a caller.

Successful unprotection establishes that the executing DPAPI CurrentUser
context can unprotect the supplied artifacts. The manifest declaration
alone does not prove that the required context is available, and this
recovery capability does not establish cross-profile or cross-device
portability. A different user profile or device remains unsupported.

After the higher-level restore workflow promotes a complete verified
candidate, subsequent normal document and database operations use the
existing session-authorized strict retrieval interfaces against the
canonical key files. Strict retrieval remains non-provisioning.

### Key Identity, Purpose, Version, and Legacy Compatibility

The backup preserves the existing key-lineage semantics defined by ADR-0004
and ADR-0009:

- the document and database keys remain distinct by purpose;
- each key retains its established non-empty `KeyId`;
- each key retains its `KeyVersion`;
- new metadata-bearing payloads retain their purpose marker; and
- legacy key payloads remain compatible at key version `0`.

A legacy key identity is derived from the expected purpose and the exact
persisted protected artifact. Re-protecting the same legacy raw key can change
the protected artifact bytes and therefore change the derived legacy identity.
The backup must preserve the original protected legacy artifact exactly. It
must not unprotect and re-protect a legacy key merely to normalize its storage.

Pre-promotion restoration uses the recovery-only protected-key boundary
defined above. Missing, unreadable, invalid, inaccessible, unprotectable,
or purpose-mismatched key material is a recovery failure. The recovery
workflow must not call `GetOrCreateKeyAsync()` or otherwise use ordinary
first-run provisioning as a fallback. After successful canonical promotion,
subsequent normal access uses strict existing-key retrieval. A missing or
unusable key never authorizes replacement of the existing key lineage.

The backup contract does not add key rotation, key replacement, a new key
hierarchy, or a new cryptographic primitive. Those remain governed by the
existing key-management decisions and separately authorized future work.

## Manifest Integrity and Validation

### Structural and Path Validation

The manifest validator must reject a backup descriptor that has an unsupported
format version, invalid backup or vault identity, an invalid recovery-target
or key-protection declaration, an invalid timestamp, or a missing or malformed
component inventory.

The logical component inventory must contain exactly one database snapshot,
exactly one document-key recovery component, exactly one database-key recovery
component, and zero or more document artifacts. Duplicate, missing,
unsupported, unexpected, or ambiguous components are invalid.

Component relative paths must be safe and canonical. Validation rejects
rooted paths, traversal segments, empty or ambiguous segments, alternate path
separators, invalid Windows path characters, reserved device names, trailing
spaces or dots, duplicate paths under Windows case-insensitive comparison,
and a path that does not match the component kind and its authoritative
identity. Document artifact paths must be derived from their document IDs.
Key-recovery paths must match their key purposes. A document identity must not
appear more than once in the component inventory.

A component must have a positive size and a well-formed SHA-256 digest. Key
components must carry a non-empty key identity and a non-negative key version;
version zero remains valid for legacy key material. Component metadata must
not attach document identities to key-recovery components or key identities
to document artifacts. The vault identity must match the document-key and
database-key IDs in their correct roles.

### Integrity Evidence and Relationship Validation

The declared size and SHA-256 digest are checked against the exact bytes of
each component. The database snapshot is opened using the existing encrypted
SQLite provider and its document identities are compared with the document
artifact inventory. The document artifacts must be the canonical artifacts
for those identities. Key recovery components must be checked against the
expected key purpose, identity, version, and supported protection context.

The manifest and component relationships must be sufficient to reject
missing, duplicated, unexpected, altered, truncated, path-redirected,
unsupported, or mutually inconsistent components before the backup is
reported as restorable.

SHA-256 values provide component integrity evidence for accidental corruption
and comparison against the descriptor. They do not provide a digital
signature, provenance, or authenticity against an actor capable of replacing
both a component and its descriptor digest. This contract does not claim that
a manifest digest alone authenticates a backup's origin.

The descriptor validator performs structural and relationship checks that
can be established from the manifest. Actual cryptographic key recovery,
opening the encrypted database, and validating the recovered assets remain
responsibilities of the recovery workflow; a structurally valid manifest
alone is not proof that a backup can be opened under the target context.

## Backup Consistency Contract

### Coherent Encrypted Database Snapshot

The database component must represent one coherent SQLite snapshot of the
active encrypted database. A live database file must not be copied as an
ordinary file while SQLite may be modifying it. The selected snapshot
mechanism must preserve the encrypted database semantics of the existing
SQLite3MC provider and must produce a self-consistent encrypted database
snapshot.

This ADR defines the required snapshot property, not a specific SQLite API,
backup algorithm, journal mode, or archive/container format. The implementation
must verify its selected method against the actual configured encrypted
provider and its supported runtime.

### Document Set and Per-Document Coordination

After the database snapshot is established, the document IDs represented in
that snapshot determine the exact document-artifact set. The backup process
resolves each canonical path from its document ID and coordinates artifact
copying through the per-document lease contract defined by ADR-0016.

The backup process must acquire the required document leases in a deterministic
order, retain each acquired lease for the complete copy and verification of
its corresponding artifact, and release all leases on every success, failure,
and cancellation path. The lease protects the canonical artifact lifecycle
while the artifact is read; it is not a vault-wide backup lock and does not
replace the SQLite snapshot.

Every document artifact represented by the database snapshot is required.
If an expected artifact is missing, cannot be read, fails identity or
integrity verification, or changes in a way that invalidates the capture,
the backup operation fails. It must not silently omit the document, substitute
another file, accept a non-canonical path, or claim that the output is complete.
The backup must not recursively enumerate `Documents` to add artifacts that
are not represented by the database snapshot.

The database snapshot and filesystem artifacts are separate resources; this
contract does not claim a distributed transaction across them. The selected
snapshot plus the per-document lease and fail-closed rules define the required
capture protocol. Any interleaving that prevents the required components from
being shown to belong to the declared backup state causes the candidate backup
to be rejected rather than presented as a valid recovery point.

### Publication of a Completed Backup

Backup output is a candidate until every required component has been captured,
the descriptor has been completed, and the component inventory and integrity
checks have succeeded. An incomplete, cancelled, interrupted, or failed
candidate must not be exposed as a completed valid backup.

A completed backup must not be silently replaced by an incomplete or failed
operation. Publication of a newly completed backup must not destroy an
existing completed backup without an explicit, separately defined replacement
policy.

For a `.dvaultbackup` package, Infrastructure writes the encrypted envelope
to a newly created temporary file beside the requested destination. The inner
ZIP is streamed directly into the encrypted envelope writer; no plaintext
ZIP temporary file is created. After the archive and authenticated terminal
record are complete, the writer validates the temporary package through the
production package reader, flushes the completed encrypted file, and publishes
it with a same-volume move that does not overwrite an existing destination.
The temporary-file cleanup path may remove only the temporary file owned by
that operation. A pre-existing destination is preserved on failure,
cancellation, or a no-overwrite collision.

## Excluded Vault-Intrinsic Files

The logical backup payload contains only the defined database snapshot,
the exact document artifacts represented by that snapshot, and the two
protected key-recovery artifacts.

It excludes transient or operational files, including:

- temporary backup candidates and unpublished temporary files;
- document-artifact coordination lock files;
- whole-vault maintenance coordination artifacts;
- database initialization lock files;
- SQLite WAL, SHM, journal, or other live sidecar files as independent
  components;
- migration staging and migration-backup files;
- restore staging, rollback, and journal files from any previous operation;
- abandoned key-provisioning candidate files; and
- unrelated filesystem entries, unknown files, and arbitrary subdirectories.

Transient files are not promoted into the logical backup set merely because
they reside beneath the vault root. The database snapshot mechanism is
responsible for producing a coherent database component without treating live
SQLite sidecars as separate vault components.

## Restore Preconditions and Authority Transition

### Validate Before Promotion

A restore must validate the selected source before it can become an
eligible candidate. For a `.dvaultbackup` source, the package reader first
requires the supported `DVLTENC2` envelope and authenticates the complete
envelope. It then validates the inner `format.json` descriptor, the
`manifest.json` descriptor, the exact archive inventory, component paths,
sizes, digests, document relationships, key identity/version relationships,
all applicable format versions, and the recovery target. A raw ZIP file is
rejected; the restore workflow must not open it directly or treat its ZIP
contents as an alternate package representation.

For a directory-backed source, the existing manifest-based validation path
remains available. Selecting the legacy `manifest.json` resolves its
containing backup directory. This directory restore path is distinct from
single-file package parsing and does not weaken the encrypted-only
`.dvaultbackup` rule.

After package or directory validation, the restore workflow must verify that
the required original DPAPI CurrentUser context can unprotect both exact
protected key components and must recover and validate the complete key pair
through `IVaultKeyRecoveryService` before the candidate is eligible for
promotion. For a package source, only the manifest-declared components are
streamed into operation-owned candidate paths; archive paths are never used
as direct canonical destinations.

This pre-promotion operation is recovery-only; it does not use strict
canonical-key retrieval because the candidate key artifacts are not yet
canonical. After promotion, subsequent normal access uses the existing
strict document-key and database-key retrieval interfaces against the
canonical key files.

A backup that fails any precondition is rejected while the current canonical
vault remains unchanged. Unsupported targets and unavailable recovery
prerequisites must be reported as unsupported or unavailable; they must not
be converted into an attempt to provision replacement keys.

### Isolated Staging

All restored components are assembled and validated in an isolated candidate
state that is not visible to normal DeskVault consumers. Staging must not
partially overwrite or mix with the currently authoritative vault. The
candidate contains the database snapshot, the complete set of canonical
document artifacts, and the protected key artifacts belonging to the same
backup identity.

Before promotion, the candidate is revalidated as a complete set. No canonical
vault component is replaced while validation is incomplete. The existing
valid vault remains available and recoverable until the new state has passed
the authority-transition verification required by this contract.

### Whole-Vault Maintenance Exclusion

Restore must use the separate whole-vault maintenance-exclusion boundary
defined by ADR-0016. It must not treat per-document leases, workspace
optimistic revisions, or `VaultInitializationCoordinator` as a whole-vault
restore lock.

An authenticated restore request may prepare and validate its isolated
candidate, but it must not begin changing authoritative vault components
until it has acquired exclusive maintenance ownership. Existing active
sessions must have quiesced and released their vault-use participation before
that exclusive ownership is granted. New application sessions must be
prevented from starting while restore holds the exclusive maintenance gate.
Normal application sessions may coexist with one another; the maintenance
gate is shared for normal use and exclusive only for restore and the recovery
of an interrupted restore transition.

The exclusive maintenance ownership is held while authoritative components
are being promoted, while rollback is being performed, and until one coherent
state has been verified and is safe for normal startup. Failure to acquire or
retain the required maintenance boundary fails closed; restore must not
continue with uncoordinated canonical file replacement.

### Promotion, Previous-State Preservation, and Rollback

The database, document artifacts, and protected keys form one logical
recovery state. Promotion must not expose a mixture of components from the
previous vault and the restored backup as an authoritative vault.

The restore implementation must preserve the previous valid vault as a
recoverable rollback state until the restored state has been completely
promoted and verified. The authority transition must be recorded durably so
that interruption between component operations cannot make an arbitrary mix
of old and new files appear authoritative.

The restore journal or equivalent durable transition record must identify the
restore operation and backup identity, distinguish the previous and candidate
states, and record enough phase information to resume or roll back safely. It
must not contain plaintext key material or document content. The journal format
and concrete component-promotion algorithm are implementation decisions, but
they must satisfy the authority and restart invariants in this ADR.

If promotion fails, the implementation must restore the previous coherent
state before normal vault access is allowed. If a process terminates or the
application is interrupted during promotion, startup must detect the
incomplete transition and resolve it under exclusive maintenance ownership
before exposing the vault to normal application workflows.

Restart recovery must select one complete, verified authoritative state:
complete the transition to the restored backup when the candidate is fully
valid and the journal proves that this is safe, or restore the previous valid
state when promotion cannot be completed. It must not infer authority from
file timestamps, directory presence, or an incomplete sequence of component
moves. If neither state can be established safely, the vault remains
unavailable and both recovery candidates are preserved for explicit
intervention; DeskVault must not guess or silently provision replacement keys.

Cancellation before authoritative promotion leaves the existing vault
unchanged and the candidate unpublished. Once the authority transition begins,
cancellation is honored only at safe, journaled phase boundaries; the
operation must complete a coherent transition or perform rollback. Process
termination must leave enough durable evidence for deterministic restart
recovery.

### Operation-Owned Cleanup and Resumable Retirement

Restore preparation and terminal cleanup are separate from the authority
transition itself. Cleanup must not determine which vault is authoritative;
that decision remains governed by the durable restore journal and the
promotion/rollback contract above. Cleanup is permitted only for artifacts
whose ownership and operation identity have been established by the restore
workflow.

#### Preparation Cleanup Before Restore Journal Publication

A restore can fail or be cancelled while candidate and rollback artifacts are
being prepared, before the normal restore journal has been published. In that
case, a durable preparation intent identifies the operation and the
operation-owned locations that may require cleanup. Before deleting any such
entry, the implementation must construct, validate, and persist a preparation
cleanup plan derived from the established operation ownership evidence.

The persisted plan is the deletion authorization boundary. Cleanup must use an
existing validated plan when resuming an interrupted cleanup; it must not
silently rediscover a broader set of files or expand ownership after a process
restart. Only regular files and directories explicitly represented by the
plan may be removed. A directory is removed non-recursively and only when it
is empty. Recursive directory deletion, deletion based solely on age or
filename, and deletion of unknown or unplanned entries are prohibited.
Filesystem type changes, reparse points, unexpected entries, or any mismatch
between the physical filesystem and the persisted plan fail closed. The
operation intent and plan remain available when cleanup cannot be completed.

The preparation plan and intent are retired only after all authorized entries
have been removed or verified absent and cleanup completion has been
established. A failed cleanup must not be represented as successful cleanup or
allow a new restore operation to treat the unresolved operation-owned state as
unowned.

#### Terminal Cleanup After a Durable Restore Decision

Cleanup of restore candidates, operation workspaces, temporary promotion
artifacts, and the independently captured rollback backup is authorized only
after the restore journal has durably reached `Committed` or `RolledBack`.
Before deleting any terminal artifact, the implementation must construct,
validate, and persist a terminal cleanup plan bound to the journal's operation,
backup, candidate, previous-state, and vault identities. The plan enumerates
the operation-owned roots and relative entries that may be retired. It records
whether each entry is a directory or a regular file; regular-file entries
also carry the expected byte size and SHA-256 fingerprint.

The plan must be validated against its allowed roots and the associated
terminal journal. Before removal, the physical filesystem must be checked
against the plan. A planned file must still be a regular file and match its
recorded size and digest. A planned directory must remain a directory and
must not be a reparse point. Entries that have changed type, acquired
unexpected contents, no longer match their fingerprint, or otherwise fail
validation are not deleted. Such a mismatch preserves the affected entry and
the durable cleanup metadata for later recovery or explicit intervention.

Terminal cleanup removes only regular files explicitly authorized by the
validated plan and removes directories non-recursively after their planned
children have been removed and the directories are empty. It must not use
recursive deletion, broaden its inventory from arbitrary directory contents,
or delete the user-selected source backup. The independently captured
rollback backup is an operation-owned recovery artifact and may be retired
only when the durable terminal decision makes that cleanup safe.

#### Restart, Idempotency, and Startup Admission

Both preparation and terminal cleanup must be resumable. Re-execution uses the
persisted plan as the authority; entries already absent are treated as
completed cleanup work, while entries that remain are revalidated before
another deletion attempt. The implementation verifies that all planned
filesystem entries have been retired before deleting the persisted cleanup
plan. The corresponding preparation intent or terminal restore journal is
retired last, so interruption during metadata retirement leaves enough durable
state for another recovery attempt.

Startup recovery must inspect restore preparation intent, restore journal,
and terminal cleanup metadata before granting shared active-vault admission.
It performs any required preparation cleanup, interrupted-operation rollback,
or terminal cleanup under exclusive whole-vault maintenance ownership. Normal
active-vault use remains blocked when the durable state cannot be read, the
cleanup plan cannot be validated, or cleanup cannot be completed safely. A
visible authenticated or unlocked application session does not override this
resource-admission requirement.

A terminal cleanup failure does not reverse or rewrite an already durable
`Committed` or `RolledBack` decision. The restore operation may report the
corresponding terminal result while cleanup is deferred, because the
committed authority or verified rollback has already been established. The
persisted cleanup plan and terminal journal remain in place, and startup must
resume cleanup successfully before it grants normal shared active-vault
admission. Cleanup failure must never cause the implementation to discard the
last recoverable copy or to infer a different authoritative vault.

Cleanup plans, preparation intents, and restore journals contain only the
non-secret operation identity, authorized path/inventory metadata, applicable
file fingerprints, and lifecycle state needed for safe recovery. They must not
persist plaintext document content, plaintext key bytes, credentials, or
sensitive diagnostic data.

## Failure and Security Invariants

The backup and restore workflows fail closed for at least the following
conditions:

- missing, duplicate, unexpected, ambiguous, or inconsistent components;
- invalid, altered, truncated, or unreadable component data;
- unsafe, redirected, non-canonical, or purpose-mismatched paths;
- unsupported descriptor or key-recovery format versions;
- mismatched database/document identities or key identities/versions;
- unavailable, invalid, inaccessible, or unprotectable document or database
  key material;
- a recovery target that differs from the supported original DPAPI context;
- source changes, missing canonical artifacts, or failed per-document lease
  acquisition during backup capture;
- cancelled or interrupted backup or restore operations;
- cancellation or session-revision change after protected key material has
  been acquired but before the complete recovery pair is authorized for return;
- failed promotion, failed rollback, or an unresolved restore journal;
- an unreadable, invalid, stale, or filesystem-mismatched preparation or
  terminal cleanup plan;
- an unexpected filesystem entry, a changed entry type, a reparse point, or
  a regular file whose recorded size or SHA-256 fingerprint no longer matches;
- cleanup failure that leaves operation-owned artifacts or durable cleanup
  metadata unresolved; and
- inability to acquire whole-vault maintenance exclusion.

Failure must never authorize silent key provisioning, use of an unrelated
component, acceptance of a partial backup, or presentation of a mixed vault
as authoritative. A failure to roll back is itself a fail-closed condition;
DeskVault preserves recoverable data and does not open the vault normally.

Protected document content and plaintext key bytes are not intentionally
persisted as ordinary backup, staging, journal, or recovery files. The
recovery service clears local protected-artifact copies, plaintext DPAPI
payloads, and unreturned key buffers. Its returned recovery result owns both
key buffers and clears both on disposal; the caller is responsible for
disposing the result after validation or consumption. Diagnostics use stable
non-secret failure classifications and must not expose document content,
plaintext or protected key bytes, credentials, or sensitive local paths.

## Responsibility Boundaries

The vault recovery contract composes existing architectural capabilities
without replacing or duplicating their responsibilities:

- Document-artifact reconciliation, artifact ownership validation, and orphan
  recovery remain distinct from backup capture. Backup derives the expected
  document set from the database snapshot and resolves canonical artifact paths;
  it does not reimplement reconciliation or adopt orphan files. ADR-0004 defines
  the document-owned artifact identity and reconciliation boundary.
- Database creation, schema migration, and startup backfills remain within the
  vault-initialization lifecycle coordinated by `VaultInitializationCoordinator`.
  That initialization boundary is not reused as the whole-vault restore
  maintenance gate. ADR-0009 defines the initialization and encrypted-database
  boundary.
- Authentication and application-session authorization remain within the
  existing application security-session lifecycle. Backup and restore require
  the appropriate authenticated state but do not redesign authentication or
  session transitions. ADR-0014 and ADR-0015 record the related session and
  authentication decisions.
- Document-viewing plaintext protection remains independent of backup capture.
  Backup operates on encrypted document artifacts and does not introduce a
  plaintext viewing or export path.
- Per-document artifact leases and workspace optimistic concurrency retain
  their existing resource scopes. Backup uses the existing per-document lease
  while copying each expected artifact; restore uses the separate whole-vault
  maintenance-exclusion boundary. ADR-0016 defines these concurrency contracts.
- Document and database key purpose, identity, version, legacy compatibility,
  and strict retrieval/provisioning separation remain defined by ADR-0004 and
  ADR-0009. `IVaultKeyRecoveryService` validates and returns the two existing
  keys as one non-authoritative pair before canonical promotion. Recovery
  must not introduce key rotation, replacement, or a provisioning fallback.
- Feature-level backup/restore validation and product release-gate verification
  remain distinct. Recovery validation supplies evidence about the backup and
  restore behavior; release-gate verification consumes that evidence rather
  than duplicating the recovery implementation or its focused regression suite.
- Protected-key recovery, consistent backup capture/publication, staged restore
  and rollback, and the WinForms user-facing workflow remain distinct
  capabilities. The UI communicates user intent, prerequisites, progress,
  cancellation, and outcomes; it does not own persistence, cryptographic
  operations, or restore authority coordination.

## Alternatives Considered

### Copy the database and Documents Directory Independently

Rejected.

Independent copies do not establish that the database and document artifacts
represent the same recoverable point. The database snapshot must determine
the expected document IDs, and the backup must fail when any required
canonical artifact cannot be captured consistently.

### Treat DPAPI CurrentUser Key Files as Portable

Rejected.

Copying a protected key blob does not establish that another user profile or
device can unprotect it. This contract supports only the original DPAPI
CurrentUser context and requires the restore workflow to verify that context.

### Re-Protect or Provision Keys During Ordinary Restore

Rejected.

Re-protecting a legacy key artifact can change its derived legacy identity,
and provisioning a replacement key can make existing ciphertext unreadable.
Restore preserves the established protected key artifacts and uses strict
retrieval; it never creates a replacement as a recovery fallback.

### Use a Global Lock for Ordinary Vault Operations

Rejected.

Normal application sessions must be able to coexist, and unrelated document
operations must retain the independent resource behavior established by
ADR-0016. Whole-vault exclusive maintenance is limited to restore and
interrupted-restore recovery.

### Reuse the Initialization Coordinator for Restore

Rejected.

`VaultInitializationCoordinator` owns database creation, migration staging
and promotion, schema evolution, and startup backfills. Restore replaces the
complete logical vault and has a different lifecycle, resource boundary, and
authority-transition protocol.

### Claim a Distributed Transaction Across SQLite and the Filesystem

Rejected.

The logical backup and restore span independent persistence resources. The
contract uses a coherent SQLite snapshot, per-document artifact leases,
isolated staging, durable transition evidence, preservation of the previous
state, and deterministic rollback/restart behavior. It does not claim a
single atomic transaction across the database and filesystem.

### Publish an Unencrypted ZIP as the Single-File Backup

Rejected.

A ZIP archive by itself does not provide the confidentiality and
authenticated-integrity boundary required for a published `.dvaultbackup` file.
The inner ZIP is used only as a logical container and is always encrypted
inside the `DVLTENC2` envelope. A raw ZIP, even one with a valid descriptor
and manifest, is not accepted as a single-file backup package. Existing
directory-backed restore remains a separate compatibility path.

### Couple the Physical Envelope, Inner Package, and Manifest Versions

Rejected.

The physical envelope, inner package descriptor, and logical manifest have
different responsibilities and independent evolution boundaries. Their
versions are validated independently; changing the envelope record framing
must not implicitly alter the logical component inventory or the version of
the encrypted database, document records, or protected-key payloads.

The encrypted SQLite snapshot mechanism remains governed by ADR-0009. This
ADR defines the required coherent snapshot property and the package boundary,
not a replacement SQLite-provider or snapshot API decision.

## Consequences

### Positive

- A backup represents a complete logical vault state rather than a loose
  collection of unrelated files.
- The database snapshot is authoritative for the document IDs included in
  the backup, and persisted physical paths are not trusted as artifact
  identities.
- Key recovery preserves both established key lineages and explicitly
  communicates the DPAPI CurrentUser limitation.
- Manifest validation detects incomplete, inconsistent, unsafe, or corrupted
  component sets before they are reported as restorable.
- A `.dvaultbackup` is a single physical file whose complete inner ZIP is
  protected by an authenticated encrypted envelope; the manifest remains the
  authority for its logical component inventory.
- Raw or unencrypted ZIP files are not accepted as `.dvaultbackup` packages,
  while the established directory-backed restore path remains supported.
- Package creation does not persist a plaintext ZIP temporary file and
  publishes only a completed package that has passed production-reader
  validation.
- Backup creation reuses document-scoped coordination without introducing a
  global lock for normal active operations.
- Restore cannot destructively overlap active sessions or permit new sessions
  to start while authoritative components are being changed.
- A previous valid vault remains recoverable until the restored state has
  been fully promoted and verified.
- Interrupted promotion has a durable, deterministic recovery contract.
- Operation-owned preparation and terminal cleanup are authorized by
  persisted plans and can resume without broadening the deletion inventory.
- Cleanup failure preserves its plan and lifecycle record and keeps startup
  admission fail-closed until safe cleanup can resume.
- Existing encryption, initialization, reconciliation, authentication, and
  key-lifecycle ownership boundaries remain intact.

### Negative

- A complete backup requires coordination across SQLite, document artifacts,
  and two protected key artifacts; a single-file copy is insufficient.
- Backup may fail when any snapshot-referenced artifact cannot be captured
  under its document lease, even when most components were copied.
- Recovery is intentionally limited to the original Windows DPAPI CurrentUser
  context until a separate portable key-recovery design is approved.
- Opening a `.dvaultbackup` also requires the Windows DPAPI CurrentUser
  context that can unprotect that package's independent content key; the
  package does not provide cross-user or cross-device portability.
- The physical envelope, inner package descriptor, and logical manifest have
  separate version numbers that must be maintained and validated independently.
- Restore requires a durable journal/transition record, isolated candidate
  storage, rollback retention, and exclusive maintenance coordination.
- A failed rollback may leave the vault unavailable until a safe recovery
  decision can be made; availability is sacrificed rather than exposing a
  mixed or unverified vault.
- Deferred cleanup may retain operation-owned staging or rollback artifacts
  and prevent normal startup admission until the persisted plan can be resumed.
- Integrated tests must cover database/document/key relationships, source
  interleavings, maintenance exclusion, promotion, rollback, and interruption.

## Validation Scenarios

The implementation and feature-level validation must demonstrate at least:

1. A manifest contains exactly one database snapshot and exactly one recovery
   component for each key purpose.
2. A manifest with zero document artifacts is valid only when the database
   snapshot represents no documents.
3. Every snapshot document ID maps to exactly one canonical `.dvault` artifact.
4. A persisted physical path does not override the canonical path derived
   from the document ID.
5. Missing, duplicate, unexpected, ambiguous, and extra components are
   rejected.
6. A path traversal, rooted path, reserved Windows name, alternate path
   separator, case-insensitive duplicate, or path-purpose mismatch is rejected.
7. Altered, truncated, unreadable, or size/digest-mismatched components are
   rejected before the backup is reported as restorable.
8. The vault identity matches the document-key and database-key IDs in the
   correct role order.
9. Document and database key purposes, IDs, versions, and legacy version-zero
   semantics are preserved.
10. Exact legacy protected key artifacts are preserved without re-protection,
    retaining their deterministic legacy identity.
11. Restore under the original DPAPI CurrentUser context can retrieve both
    established keys without provisioning.
12. Restore under a different user profile or device is rejected as an
    unsupported recovery target unless a separate future decision adds a
    supported recovery representation.
13. Missing, invalid, inaccessible, or unprotectable keys fail without
    invoking `GetOrCreateKeyAsync()` or modifying canonical key state.
14. The encrypted database snapshot is a coherent SQLite point and is
    validated using the configured SQLite3MC provider.
15. The backup uses document IDs from the database snapshot and does not
    recursively enumerate the filesystem to determine the expected set.
16. Backup acquires per-document leases in deterministic order and retains
    them while copying and verifying the corresponding canonical artifacts.
17. A missing or changed snapshot-referenced artifact causes the candidate
    backup to fail rather than silently omitting or substituting it.
18. A failed, cancelled, or interrupted backup is not published as complete
    and does not replace an existing completed backup.
19. Coordination locks, initialization locks, migration staging/backup,
    SQLite sidecars, temporary candidates, and unrelated files are excluded
    from the logical payload.
20. The complete candidate restore is staged and validated without changing
    the authoritative vault.
21. Restore cannot acquire exclusive maintenance ownership while another
    active vault session retains shared participation.
22. Multiple normal application sessions can hold shared maintenance
    participation concurrently.
23. A new application session cannot start while restore holds exclusive
    maintenance ownership.
24. Restore does not begin canonical component promotion before exclusive
    maintenance ownership has been acquired.
25. The previous valid vault remains recoverable throughout promotion and is
    restored after a failed or cancelled transition at a safe phase boundary.
26. Process termination during promotion leaves durable state that startup
    resolves before normal vault access.
27. Restart recovery establishes either the complete previous state or the
    complete restored state and never exposes a mixture as authoritative.
28. An unresolved journal or failed rollback leaves vault access unavailable
    and preserves the recovery candidates for intervention.
29. Normal document/artifact leases, workspace revisions, and initialization
    coordination retain their existing responsibilities and are not treated
    as a substitute for whole-vault restore maintenance exclusion.
30. Diagnostics do not disclose document content, plaintext/protected key
    material, credentials, or sensitive local paths.
31. The actual protected document-key and database-key component bytes match
    their declared manifest sizes and SHA-256 digests before DPAPI unprotection.
32. Both keys are recovered as one pair, with purpose, identity, version,
    distinct key material, and the role-ordered vault identity validated.
33. Recovery preserves legacy version-zero identity and exact protected
    artifacts without re-protection, canonical-file mutation, or provisioning.
34. An unauthenticated session, cancellation, lock, or session-revision
    transition prevents return and clears both acquired key buffers.
35. Preparation cleanup publishes a validated, operation-owned cleanup plan
    before deleting candidate or rollback preparation artifacts.
36. Preparation cleanup resumes from its persisted plan and never recursively
    deletes directories or deletes entries outside that plan.
37. Terminal cleanup is authorized only after a durable `Committed` or
    `RolledBack` journal decision and persists its plan before deletion.
38. Terminal cleanup validates the allowed roots, entry types, and regular-file
    size/SHA-256 fingerprints before deleting planned artifacts.
39. Unexpected, changed, redirected, or mismatched filesystem entries are
    preserved with their cleanup plan and journal rather than being deleted.
40. Cleanup is idempotent across restart: already-absent entries are accepted,
    remaining entries are revalidated, and no unplanned entry is added.
41. Cleanup metadata is retired only after all planned entries are verified
    absent, with the preparation intent or terminal journal retired last.
42. Failed cleanup prevents shared active-vault admission until startup can
    safely resume and complete the persisted cleanup operation.
43. A terminal cleanup failure does not reverse an already durable `Committed`
    or `RolledBack` result, but it retains cleanup metadata for startup recovery.
44. Cleanup plans, intents, and journals contain no plaintext document content,
    plaintext key bytes, credentials, or sensitive diagnostic data.
45. Every published `.dvaultbackup` is a `DVLTENC2` encrypted envelope at
    physical envelope version `2`; a raw ZIP file is never published as the
    physical package.
46. An unsupported envelope version, malformed header, invalid protected-key
    length, unsupported chunk size, or invalid record boundary is rejected.
47. Each package uses an independently generated 256-bit content key protected
    with Windows DPAPI `CurrentUser`; this key is distinct from the vault's
    document-encryption and database-encryption keys.
48. Package data records use AES-256-GCM with fresh 96-bit nonces and 128-bit
    tags; associated data binds the header, record type, sequence, and declared
    plaintext length.
49. The authenticated terminal record binds the completed data-record count
    and total plaintext length; missing terminal records, tampered or reordered
    records, truncation, and trailing bytes are rejected.
50. The package reader authenticates the complete envelope before returning
    the seekable inner-ZIP stream or parsing any ZIP entry.
51. A raw ZIP signature supplied as a `.dvaultbackup` file is rejected before
    ZIP parsing, even when the ZIP contains a valid `format.json`, manifest,
    and otherwise valid logical backup components.
52. The inner ZIP contains exactly `format.json`, `manifest.json`, and the
    component entries declared by the manifest; directory entries, duplicate
    names, extra entries, and missing entries are rejected.
53. The `format.json` descriptor identifies `DeskVault.VaultBackupPackage`
    version `1` and does not duplicate the component inventory; `manifest.json`
    remains the sole logical component inventory.
54. Physical envelope version, inner package version, manifest version,
    encrypted database format, document-record format, and protected-key
    payload format are independently validated and are not implicitly coupled.
55. ZIP entry names are checked for traversal, rooted paths, alternate
    separators, non-canonical names, case-insensitive collisions, directory
    or non-regular-file entries, and paths not declared by the manifest.
56. Archive entry counts and expanded sizes remain within configured package
    resource limits, and extraction writes only declared components beneath
    operation-owned candidate paths.
57. Package creation streams the ZIP directly into the encrypted output
    stream and never writes a plaintext ZIP temporary file to disk.
58. The completed encrypted temporary package is validated through the
    production package reader before a same-volume no-overwrite publication
    move; an existing destination remains unchanged on failure or collision.
59. The existing directory-backed restore workflow remains supported when
    invoked with the backup directory path or its legacy `manifest.json` path.
60. Legacy directory compatibility does not permit an unencrypted ZIP file
    with a `.dvaultbackup` extension or reinstate a raw-ZIP reader fallback.

## Related Decisions

- ADR-0004 defines document encryption, protected document-key retrieval,
  key identity/version semantics, legacy compatibility, and canonical
  document-artifact ownership.
- ADR-0009 defines encrypted SQLite, protected database-key retrieval,
  key initialization, and the database initialization coordination boundary.
- ADR-0016 defines canonical vault identity, per-document artifact leases,
  workspace optimistic concurrency, and whole-vault restore maintenance
  exclusion.
- ADR-0003 defines document import and provisional-artifact compensation.
- ADR-0005 defines SQLite/EF Core persistence for document metadata.
- ADR-0013 defines retry-convergent document removal.
- ADR-0014 defines application security-session lifecycle.
- ADR-0015 defines Windows Hello application authentication.
