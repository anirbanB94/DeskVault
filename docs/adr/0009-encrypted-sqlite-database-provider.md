# ADR-0009: Encrypted SQLite Database Provider

## Status

Accepted

## Context

DeskVault stores document metadata, processing state, and derived document
chunks in a local SQLite database through Entity Framework Core.

Document content encryption is already established separately by
ADR-0004. The database therefore represents a distinct persistence
boundary that also requires protection at rest.

The database persistence architecture currently uses:

```text
Application
    ↓
Repository / Persistence Abstraction
    ↓
Entity Framework Core
    ↓
SQLite
    ↓
Local Database File
```

A standard plaintext SQLite database would expose persisted document
metadata and derived processing information directly to anyone who could
read the local database file.

Database encryption must therefore be introduced without changing the
existing Application-layer persistence abstractions or the
`IDbContextFactory<DeskVaultDbContext>` boundary.

Two native SQLite encryption approaches were investigated during the
database-encryption spike.

SQLCipher was investigated first but could not be loaded successfully in
the spike environment because of native library loading/runtime
integration problems.

SQLite3MC was subsequently evaluated through the SQLitePCLRaw provider
architecture. The required provider integration successfully supported
the EF Core SQLite persistence path and produced an encrypted database
whose file header was not exposed as a standard plaintext SQLite
database.

Database encryption also introduces a separate key-management concern.
The database encryption key must not be embedded in application
configuration, source code, or database connection strings as plaintext.
Key generation, protection, and retrieval therefore remain separate from
the database provider decision.

Database-key provisioning must also be safe when multiple callers attempt
first-time initialization concurrently. A check-then-create operation
against the canonical `Security\database.key` path is insufficient:
multiple callers can observe that the key is absent and independently
attempt to write their protected key candidates to the same destination.
Without an atomic publication boundary, these callers can interfere with
one another and cannot reliably establish a single authoritative key.

The canonical database-key artifact must therefore be published only
after a complete protected key has been written. Concurrent provisioning
attempts must converge on the same authoritative persisted key without
overwriting an already-published key or leaving competing temporary
candidates behind.

The database-key provisioning mechanism must preserve the distinction
between explicit key creation/retrieval and strict retrieval of an
existing key. A caller that requires an existing database key must not
silently create a replacement when that key is absent.

The database-encryption implementation must also preserve the existing
persistence lifecycle:

```text
Application Startup
    ↓
Resolve Database Encryption Key
    ↓
Configure Encrypted SQLite Provider
    ↓
Create DbContext
    ↓
Apply EF Core Migrations
    ↓
Application Persistence Operations
```

This ordering is important because database connectivity and migration
operations must occur against the encrypted database rather than first
creating or opening an unencrypted database.

Plaintext-to-encrypted migration introduces an additional lifecycle
requirement. Existing plaintext databases must not be rekeyed directly
in place because an interruption during the synchronous SQLite3MC
`sqlite3_rekey()` operation can leave the canonical database in an unsafe
state.

The migration therefore requires a staging and promotion strategy that
keeps the original plaintext database recoverable until the encrypted
database has been verified.

Existing-vault startup also performs schema evolution and any required
persistence backfills. These operations can modify the canonical database
or replace persisted rows and therefore form part of the same
initialization critical section as migration staging, promotion, and
recovery.

Without explicit coordination, two DeskVault application instances that
start against the same vault could concurrently inspect migration
artifacts, modify schema state, execute required backfills, or attempt
canonical-database replacement. These operations must therefore be
serialized per vault.

## Decision

DeskVault will use SQLite3MC as the SQLite database-encryption provider.

The provider will be integrated through the existing SQLitePCLRaw
architecture while retaining `Microsoft.EntityFrameworkCore.Sqlite.Core`
as the Entity Framework Core provider boundary.

The persistence architecture remains:

```text
Application
    ↓
Repository / Persistence Abstraction
    ↓
IDbContextFactory<DeskVaultDbContext>
    ↓
Entity Framework Core SQLite Provider
    ↓
SQLite3MC / SQLitePCLRaw
    ↓
Encrypted SQLite Database
```

### SQLite Provider Initialization Lifetime

SQLite3MC provider initialization is process-wide and must be completed once
before the application uses provider-backed SQLite connections. Infrastructure
owns this initialization through `SqliteProviderBootstrap.EnsureInitialized()`.
The bootstrap uses a shared `Lazy<bool>` with
`LazyThreadSafetyMode.ExecutionAndPublication`, so concurrent callers share one
initialization rather than repeatedly invoking `SQLitePCL.Batteries_V2.Init()`.

This is a provider-lifetime invariant, not a change to provider selection or the
EF Core persistence boundary. Reinitializing the provider after database
connections have registered SQLite scalar-function callbacks can replace
provider-global state associated with those callbacks. The provider bootstrap
must therefore remain centralized; production composition and Infrastructure
test fixtures must call `EnsureInitialized()` rather than invoke
`Batteries_V2.Init()` independently.

Database encryption remains an Infrastructure concern. The Application and
Domain layers will not perform SQLite encryption operations directly and
will not depend on SQLite3MC-specific implementation details.

The database encryption key will be managed separately from the database
provider.

The Infrastructure layer will be responsible for:

```text
Generate database key
        ↓
Protect key using Windows DPAPI
        ↓
Store protected key in the local Security boundary
        ↓
Retrieve and unprotect key when configuring database access
        ↓
Supply key to encrypted SQLite connection
        ↓
Clear transient key material after use
```

The database encryption key is protected using Windows Data Protection
API (DPAPI) with `DataProtectionScope.CurrentUser`. The protected key is
stored as the local `Security\database.key` artifact rather than as
plaintext configuration.

The plaintext database encryption key is not intentionally persisted by
DeskVault. Where the implementation controls the transient key buffer,
the buffer is cleared after use.

The database encryption key must not be logged, exposed through
user-facing exceptions, or stored as plaintext application configuration.

### Database-key Handling During Context Creation

`EncryptedDeskVaultDbContextFactory` retrieves the established database key through strict
`IDatabaseEncryptionKeyService.GetKeyAsync()` retrieval. The factory owns the operation's
returned `EncryptionKeyMaterial.KeyBytes` buffer for the context-creation operation and clears
that exact buffer with `CryptographicOperations.ZeroMemory` in a `finally` block. Cleanup
therefore runs after successful context construction and when connection configuration or
context construction throws. Clearing this buffer does not clear independent key-service
backing state or guarantee erasure of copies made by a provider or runtime.

The factory minimizes avoidable key-bearing string representations by encoding the key bytes
directly into the final password-bearing SQLite connection string using
`Convert.TryToBase64Chars`. It does not first create a separate Base64 password string with
`Convert.ToBase64String`. The current SQLite and Entity Framework Core connection-configuration
path still requires a managed connection string containing the Base64 password. The final
connection string, EF Core options, SQLite connection/provider, or runtime may retain
references or copies of that string. Managed immutable strings and provider/runtime-owned
copies cannot be assumed to be reliably zeroable.

The factory must not explicitly log the key or password-bearing connection string, and
connection-configuration or context-construction failures must not disclose key material
through avoidable diagnostic output. Regression tests cover both synchronous and asynchronous
factory creation, checking key-buffer cleanup on success and construction failure, preserving
independent key-service state, confirming successful database connectivity, and checking that
the tested construction exception does not contain the Base64-encoded key.

#### Session-Authorized Strict Database-Key Retrieval

Production Infrastructure composition exposes strict database-key retrieval through `SessionAuthorizedDatabaseEncryptionKeyService`, which implements only `IDatabaseEncryptionKeyService`. The wrapper delegates to the existing strict `WindowsDatabaseEncryptionKeyService.GetKeyAsync()` implementation; it does not change how the canonical `database.key` is read, unprotected, or validated. The underlying Windows service is constructed inside the production registration and is not registered as a concrete DI service. The separate `WindowsDatabaseEncryptionKeyProvisioningService` exposes only `IDatabaseEncryptionKeyProvisioningService`; the dual-capability Windows implementation is therefore not published from the production container as an unguarded retrieval service.

Before invoking the underlying strict retrieval, the wrapper reads the authoritative `IApplicationSecuritySession.CurrentSnapshot`. Protected retrieval is permitted only when the snapshot is `Authenticated`, and the wrapper captures that snapshot's `Revision`. `Unauthenticated`, `Authenticating`, `Locked`, and `Unavailable` states deny retrieval before the underlying database-key service is invoked.

After the asynchronous strict retrieval completes, the wrapper checks cancellation and reads the current session snapshot again. It returns the acquired material only when the session remains `Authenticated` and the current revision equals the captured revision. If authorization is no longer available or the revision changed, the wrapper clears the locally acquired `EncryptionKeyMaterial.KeyBytes` buffer with `CryptographicOperations.ZeroMemory` and throws `UnauthorizedAccessException` rather than returning the key.

The revision check rejects a retrieval that overlaps a lock even when a later unlock or re-authentication has completed before the underlying read finishes. A transition away from and back to `Authenticated` is a different session revision and does not restore authorization to the earlier in-flight retrieval. Cancellation after material has been acquired also prevents return and clears the locally acquired buffer.

The final snapshot check is the retrieval authorization point and the retrieval's linearization point. It prevents a key obtained by a pending retrieval from being authorized after a session transition that occurred before that check. A lock committed after the final snapshot read is later than that retrieval authorization point; it cannot revoke key material already authorized at that point, even if the caller observes asynchronous task completion afterward. The check cannot erase copies already handed to independent operations or cancel work that has already consumed returned material. Those limits do not change the context factory's responsibility to clear the exact buffer it owns after connection configuration.

This enforcement occurs at the Infrastructure retrieval boundary used by the production `EncryptedDeskVaultDbContextFactory`; it is not a UI-only or caller-only check. When the session is not `Authenticated` at the initial authorization check, strict retrieval is denied before the underlying `WindowsDatabaseEncryptionKeyService.GetKeyAsync()` call. If a retrieval starts under an authenticated revision but cancellation or a session transition prevents successful post-retrieval revalidation, any locally acquired key buffer is cleared and no database key material is returned. This boundary never invokes or falls back to `IDatabaseEncryptionKeyProvisioningService.GetOrCreateKeyAsync()`.

### Atomic Database Encryption Key Provisioning

`IDatabaseEncryptionKeyProvisioningService.GetOrCreateKeyAsync` is the
provisioning-capable operation for the database encryption key, not a
replacement, rotation, repair, or recovery API. `DatabaseInitializer`
may use this capability only when the initialization lifecycle has
explicitly authorized provisioning for a new database or for an existing
plaintext database undergoing migration to the encrypted format. The
retrieval-only `IDatabaseEncryptionKeyService` exposes only
`GetKeyAsync()` and does not inherit or expose provisioning capability.

When the canonical `Security\database.key` artifact already exists, the
provisioning service reads and validates that artifact rather than
generating a replacement. For reads performed by
`IDatabaseEncryptionKeyProvisioningService.GetOrCreateKeyAsync`, a
Windows sharing violation is treated as transient only when the
low-order 16 bits of `IOException.HResult` equal `32`
(`ERROR_SHARING_VIOLATION`). The provisioning service waits 100
milliseconds using the operation's cancellation token and retries the
canonical-key read. It continues until the read succeeds or cancellation
is requested. Other I/O failures are not retried.

This retry behavior applies both to the initial read of an existing
canonical key and to the losing initializer's read after another
initializer wins non-overwriting publication. It does not apply to
`IDatabaseEncryptionKeyService.GetKeyAsync`, whose strict retrieval
remains non-provisioning and fail-fast. An existing encrypted database
must use strict retrieval of its established key. A missing, unreadable,
invalid, or unprotectable key must fail startup without provisioning a
new database key. Cancellation remains cancellation.

When the canonical key is absent, provisioning follows an atomic
publication strategy:

```text
Check canonical database.key
        ↓
Generate candidate database key
        ↓
Protect candidate using Windows DPAPI
        ↓
Write protected candidate to a unique temporary file
        ↓
Flush temporary file contents
        ↓
Publish using a non-overwriting file move
        ↓
Canonical database.key becomes authoritative
```

The temporary file is created in the same Security directory as the
canonical key, using a unique name and create-new semantics. The
protected candidate is written and flushed before publication.

Publication uses a file move that does not overwrite an existing
destination. The complete protected key is therefore published at the
canonical path only after the temporary file has been written.

The non-overwriting publication step is the concurrency boundary.
Concurrent first-time initializers may generate different in-memory
candidates, but only one candidate can be published at the canonical
destination.

If another initializer publishes the canonical key first, the losing
initializer discards its own candidate and retrieves the persisted
authoritative key. It must not return its losing candidate as the
database key or overwrite the already-published canonical artifact.

This ensures that callers completing concurrent first-time provisioning
converge on the same persisted database key.

Temporary protected-key files are cleanup artifacts, not authoritative
key storage. Candidate ownership begins only after exclusive create-new
file creation succeeds; generating or assigning a candidate path alone
does not establish ownership. If exclusive creation fails, the operation
must not delete or modify a pre-existing file at that path.

The provisioning operation attempts best-effort deletion only for its own
candidate while ownership remains established. Once non-overwriting
publication moves the candidate to the canonical `database.key` path,
temporary-candidate ownership is relinquished and no subsequent cleanup
may act on the canonical key path. On publication conflict, the losing
initializer retrieves the winner's canonical key and cleans up only its
own candidate.

A candidate left by abrupt process termination remains non-authoritative.
Subsequent initialization must not promote or reuse abandoned candidates,
and must not automatically delete them based only on age, filename,
canonical-key absence, or presumed inactivity. Since ownership or absence
of a live contender cannot be established safely, abandoned candidates
are preserved.

Cleanup failure is reported only through the existing generic, non-secret
diagnostic. It must not expose key material, mask a primary provisioning
exception or cancellation, change canonical-key authority, or turn
successful retrieval of a key published by another initializer into a
provisioning failure.

Transient key buffers that are no longer needed are cleared. This
includes rejected candidate keys, protected-key buffers, and protected
key bytes read from storage when those buffers are no longer required.
The authoritative candidate returned to the successful caller remains
available to that caller under the existing key-service contract, and
its consumer remains responsible for clearing the returned key buffer
after use.

Strict retrieval through `IDatabaseEncryptionKeyService.GetKeyAsync`
remains distinct from provisioning. The retrieval-only
`IDatabaseEncryptionKeyService` exposes only `GetKeyAsync()` and does not
inherit or expose provisioning capability. The authorized initialization
boundary uses `IDatabaseEncryptionKeyProvisioningService.GetOrCreateKeyAsync()`
for provisioning. Strict retrieval must read and validate the existing
canonical key or fail when the key is missing, unreadable, invalid, or
cannot be unprotected. It must not create a replacement key as a fallback,
change canonical key state, or fall back to an unencrypted database.
Cancellation remains cancellation and must not be converted into a key-failure
result.

Atomic provisioning does not introduce another encryption hierarchy.
The shared key identity/version payload is defined by ADR-0004 and its use for the
database key is documented in the following subsection.
Intentional key replacement and rotation are unsupported by the current runtime.
The shared policy boundary is described by ADR-0004; operational recovery remains separate
and must restore the established key identity/version rather than inventing a new lineage.

### Database Key Identity and Version Semantics

The database key uses the shared DPAPI-protected `DVKP` payload contract described in ADR-0004,
including the payload format version, non-secret `KeyId`, lifecycle `KeyVersion`, and purpose marker. The purpose value for a database key is `2`.
Newly provisioned database keys receive a new `KeyId` and begin at key version `1`; repeated retrieval returns the persisted metadata without changing the canonical `database.key` artifact.

Legacy `database.key` artifacts that contain only a DPAPI-protected raw 32-byte key are decoded as key version `0`. Their deterministic legacy identity is derived from the expected database
purpose and exact persisted protected artifact. Retrieval does not rewrite or re-protect the legacy artifact. Because the legacy payload contains no purpose marker, its intended purpose cannot
be proven from the payload itself; this compatibility limitation is documented in ADR-0004.

The database encryption provider continues to receive the actual key bytes as its SQLite encryption password. `KeyId` and `KeyVersion` are not embedded in the SQLite database file and this decision
does not change the encrypted database format or trigger database re-encryption. Instead, the identity/version metadata is protected together with the key in the canonical DPAPI-protected key artifact.
Missing or invalid key state fails through strict retrieval; it must not cause implicit key replacement or fallback to an unencrypted database.

Intentional key replacement and rotation are unsupported by the current runtime. For a future authorized rotation within an established lineage, `KeyId` must remain stable and `KeyVersion` must increase
with the new concrete key. A future intentional replacement that starts a new lineage must use a new `KeyId` and version `1`. Any such operation requires an explicit authorization boundary, an end-to-end
database re-encryption or data-transition procedure, verification before the new key becomes authoritative, and a recoverable failure path. Normal retrieval never infers rotation or replacement from missing,
unreadable, invalid, or unprotectable key material. The shared key lifecycle policy is defined by ADR-0004.

#### Session-Authorized Database-Key Recovery

Backup recovery of an existing database key uses the dedicated `IVaultKeyRecoveryService` capability defined by ADR-0017.
It is separate from `IDatabaseEncryptionKeyService.GetKeyAsync()` because the supplied backup component is not yet the canonical `database.key` file.

The recovery implementation validates the supplied protected database-key component against its manifest descriptor,
including the exact byte count and SHA-256 digest, before unprotecting it with Windows DPAPI under `DataProtectionScope.CurrentUser`.
It decodes the shared `DVKP` payload with the database-key purpose and requires the recovered `KeyId` and `KeyVersion` to match the descriptor.
Legacy raw-key payloads remain at version `0`, with their deterministic identity derived from the exact protected artifact.

The database key is returned only as part of the complete document/database recovery pair.
The recovery boundary does not configure SQLite, read or write the canonical `database.key`, re-protect the key, provision a replacement, or expose provisioning capability.
After a higher-level restore promotes a coherent candidate, ordinary database context creation continues to use session-authorized strict retrieval of the canonical database key.

Production Infrastructure composition exposes recovery through `SessionAuthorizedVaultKeyRecoveryService`, not the raw Windows recovery implementation.
The adapter requires an authenticated application security session and an unchanged session revision before returning the recovered pair.
Cancellation or a session transition after acquisition disposes the pair and clears both key buffers.

### Database Initialization

Database initialization will configure the encrypted SQLite connection
before Entity Framework Core migrations are executed:

```text
Application Startup
        ↓
DatabaseInitializer
        ↓
Encrypted DbContext configuration
        ↓
EF Core MigrateAsync
        ↓
Application starts
```

The existing `IDbContextFactory<DeskVaultDbContext>` boundary will remain
intact so that repositories and processing services continue to operate
through the existing persistence abstractions.

Fresh databases must therefore be created encrypted from the beginning.

### Consistent Encrypted Database Snapshots

Infrastructure creates encrypted database snapshots using SQLite's
incremental online backup API exposed through the configured
SQLitePCLRaw/SQLite3MC provider.

The implementation does not copy the active database file as an ordinary
filesystem file. It opens the active encrypted database and a uniquely
reserved destination database through SQLitePCLRaw, applies the established
database encryption key to both database handles, and verifies that the
source database can be read before starting the snapshot.

The snapshot uses the SQLite backup API:

```text
Open active encrypted database
        ↓
Open reserved snapshot database
        ↓
Apply the established database key to both handles
        ↓
Verify source database readability
        ↓
sqlite3_backup_init(destination, "main", source, "main")
        ↓
Copy database pages incrementally
        ↓
sqlite3_backup_finish()
        ↓
Verify snapshot integrity
        ↓
Read document IDs from the completed snapshot
```

The incremental operation uses `sqlite3_backup_step()` with a
maximum batch size of 128 pages. Cancellation is checked between page batches
and during asynchronous retry delays. A successful intermediate step
yields asynchronously for 1 millisecond. `SQLITE_BUSY` and `SQLITE_LOCKED`
results are retried after a cancellation-aware 25-millisecond delay.
Other SQLite errors fail the snapshot operation.

The backup handle is finalized with `sqlite3_backup_finish()` after
successful page transfer. If the operation fails or is cancelled before
normal finalization, Infrastructure attempts to finalize the incomplete
backup handle before closing the source and destination database handles.

After finalization, Infrastructure verifies the destination database
integrity and reads the document identities directly from the completed
snapshot. The resulting document inventory, rather than a filesystem
enumeration or the active database's separately queried state, determines
which canonical encrypted document artifacts must be captured.

The snapshot service reserves its destination using create-new semantics.
When snapshot creation fails after reservation, it removes only the
snapshot file and known SQLite sidecar files owned by that operation.
Transient database and key buffers are cleared according to their
existing ownership contracts.

This provider-specific snapshot implementation establishes consistency
at the SQLite database boundary. It does not claim a distributed
transaction across the database and document-artifact filesystem.
Document-artifact capture remains coordinated by the per-document
lease contract in ADR-0016, and the complete backup protocol remains
defined by ADR-0017.

### Plaintext-to-Encrypted Migration

Existing plaintext SQLite databases are migrated by
`DatabaseInitializer` through a staged migration lifecycle.

The canonical plaintext database is never directly rekeyed. Instead:

```text
Canonical plaintext database
        ↓
Copy to .migration staging database
        ↓
SQLite3MC sqlite3_rekey()
        ↓
Verify staging database is encrypted
        ↓
File.Replace()
        ↓
Canonical encrypted database
        +
.migration-backup plaintext recovery copy
        ↓
EF Core initialization succeeds
        ↓
Remove .migration-backup
```

The `.migration` file is disposable staging state. It is removed when it
is stale or after successful promotion.

The `.migration-backup` file temporarily contains the previous canonical
plaintext database after successful promotion. It is retained until the
encrypted canonical database has successfully completed normal Entity
Framework Core initialization.

This ordering provides a recovery point if the process is interrupted
after promotion but before backup cleanup.

On a subsequent startup:

- If the canonical database is encrypted and a migration backup exists,
  the encrypted canonical database is treated as authoritative.
- Normal Entity Framework Core initialization is performed against the
  encrypted canonical database.
- The migration backup is removed only after successful initialization.
- A stale `.migration` staging file can be discarded when the canonical
  database is already encrypted.
- If the canonical database is plaintext while a migration backup exists,
  the backup must also be a plaintext SQLite database before it can be
  discarded and migration retried.
- If the canonical database is missing while migration artifacts exist,
  initialization fails rather than guessing which artifact is
  authoritative.
- If the canonical database and migration artifacts are all absent,
  normal first-run database initialization remains possible.

The migration process verifies that the staging database no longer has a
standard plaintext SQLite header before promotion and verifies the
canonical database again after promotion.

Database migration failures therefore leave the original canonical
plaintext database available for retry rather than silently replacing it
with an unverified staging result.

The synchronous SQLite3MC `sqlite3_rekey()` operation itself is not
directly cancellation-interruptible. The staging strategy isolates this
provider-level limitation from the canonical database.

The migration implementation does not change the document-file
encryption strategy.

### Cross-Process Initialization Coordination

Existing-vault and new-vault database initialization is coordinated per
vault by `VaultInitializationCoordinator`.

The coordinator derives a lock artifact from the canonical database path:

```text
DeskVault.db
    ↓
DeskVault.db.initialization.lock
```

The lock is acquired by opening the coordination file with exclusive file
sharing (`FileShare.None`). A held file handle therefore provides the
cross-process exclusion boundary.

The coordinator acquires the lock before any initialization work begins
and holds it for the complete initialization critical section:

```text
Acquire vault initialization lock
        ↓
Inspect migration/recovery artifacts
        ↓
Stage and rekey plaintext database when required
        ↓
Promote canonical database when required
        ↓
Create/open encrypted DbContext
        ↓
EF Core MigrateAsync
        ↓
Required existing-vault backfill
        ↓
Remove migration backup after successful initialization
        ↓
Release vault initialization lock
```

This critical section deliberately includes canonical-database
replacement, schema migration, and required backfill work. The individual
migration and backfill components therefore do not implement separate
coordination mechanisms for the same-vault initialization race.

Coordination is scoped to the canonical database path. Different vaults
therefore use different lock files and do not unnecessarily block one
another.

The existence of the `.initialization.lock` file is not interpreted as
proof that a process is still running. The authoritative coordination
state is the operating-system file handle and its exclusive sharing mode.
The lock file itself may remain after successful initialization.

If the initializing process terminates or otherwise abandons the critical
section, the operating system releases its file handle. A subsequent
initialization can then acquire the same lock and retry the existing
initialization/recovery workflow.

If the coordination file cannot be created or opened for reasons other
than the expected sharing violation, initialization fails rather than
proceeding without the required same-vault exclusion.

The coordinator ensures the vault root directory exists before creating
the coordination file so that first-run initialization remains valid even
when the vault has not yet created its application-data directories.

Cross-process coordination does not replace or weaken the existing
migration recovery protocol. It only serializes access to the lifecycle
that owns migration staging, promotion, schema evolution, backfill, and
cleanup.

#### Separation from Active-Vault Coordination

`VaultInitializationCoordinator` remains limited to database creation,
migration staging and promotion, schema evolution, and required startup
backfills. Its initialization lock is not an active-document or
workspace-mutation lock and must not be extended to ordinary vault
operations.

Active encrypted document-artifact operations use the separate
vault/document-scoped lease defined by ADR-0016. Persistent workspace
aggregate mutations use the optimistic revision contract defined by
ADR-0016. These mechanisms have different resource identities and
lifetimes from initialization coordination.

The initialization lock therefore does not serialize import, removal,
artifact recovery, workspace updates, or all SQLite writes after startup.
The active-document lease does not replace or extend the initialization
critical section. This separation preserves per-document independence and
prevents a global active-vault lock from being introduced under the
initialization coordinator's existing responsibility.

### Startup Failure Handling

Database initialization is a security-sensitive startup boundary.
Failures use the shared safe-failure logging policy: preserve the
operation's severity and stable operation code, emit a source-controlled
non-sensitive message and the exception type as a failure classification,
and do not forward the raw exception object, exception message,
inner-exception chain, or serialized exception details to the application
logging provider. The user-facing path remains generic.

When database initialization fails, DeskVault displays a fixed generic
message and exits without starting the main application window.

This prevents database-provider, migration, key-protection, or other
initialization exception details from being exposed through the
user-facing startup error path.

## Consequences

The local SQLite database is protected at rest rather than being exposed
as an ordinary plaintext SQLite database.

Existing repository, processing, and search workflows can continue to
use the same Entity Framework Core and `IDbContextFactory` abstractions.

Database encryption is isolated inside Infrastructure, preserving the
existing Application and Domain boundaries.

SQLite3MC initialization is centralized as a once-per-process provider
lifecycle invariant. Repeated callers share the completed initialization
and must not independently reinitialize provider-global state after
connections and scalar-function callbacks are in use.

Database key management becomes an explicit security responsibility
separate from the database provider itself.

The database encryption key is protected by Windows DPAPI using the
current Windows user context. Consequently, access to the protected key
depends on continued access to the Windows DPAPI context under which the
key was protected. The dedicated vault recovery capability can recover
the backup's protected database-key component only when the executing
DPAPI CurrentUser context can unprotect that exact artifact. It does not
provide an independent, portable, or alternate-context recovery mechanism
when the original DPAPI context is unavailable.

Atomic database-key provisioning ensures that the canonical protected
key is published only after the complete candidate has been written.
Concurrent first-time provisioning attempts converge on the key
published first, rather than overwriting the canonical artifact with
competing candidates.

Provisioning can recover from transient Windows sharing violations while
reading the canonical database-key artifact. This retry is restricted to
Win32 sharing-violation error `32` and uses a cancellation-aware
100-millisecond delay. It does not weaken strict existing-key retrieval:
`GetKeyAsync` remains fail-fast, and non-sharing I/O failures are not
retried.

A temporary protected-key file may exist while provisioning is in
progress. Cleanup is attempted only for a candidate the operation
successfully created and still owns. Successful publication relinquishes
that ownership, so cleanup does not act on the canonical key. An
abandoned candidate left by abrupt process termination remains
non-authoritative and is preserved when safe ownership cannot be
established. Cleanup failures are logged without exposing key material
and do not mask the primary provisioning outcome.

Strict existing-key retrieval remains separate from provisioning.
Missing or invalid existing keys result in controlled failure rather
than silently triggering replacement-key creation in the read path.

Database context creation additionally requires a currently authenticated application security session. The registered `SessionAuthorizedDatabaseEncryptionKeyService` captures the authenticated session revision before strict retrieval and revalidates the authenticated state and same revision after the asynchronous read. A lock or other session transition that occurs before the final check prevents return and causes the acquired key buffer to be cleared. The check does not revoke database-key material returned before a later lock or copies already consumed by independent operations.

The production DI composition resolves `IDatabaseEncryptionKeyService` to the session-authorized retrieval adapter and resolves `IDatabaseEncryptionKeyProvisioningService` to a provisioning-only adapter. The underlying dual-capability Windows key service is not registered as a concrete DI service, so production consumers cannot obtain an unguarded retrieval service from the container by resolving that concrete type or by casting the provisioning adapter to the retrieval interface.

Unauthorized retrieval does not invoke the strict underlying key service, create or replace canonical key state, call the provisioning API, or fall back to an unencrypted database. Provisioning remains a separate capability and continues to be invoked by the explicitly authorized initialization lifecycle.

Backup database-key recovery is a separate, session-authorized capability. It validates the protected database-key component under the supported DPAPI CurrentUser context and returns it only as part of a complete, validated document/database key pair. It does not make the database key portable or change the canonical database-key artifact.

Incorrect or unavailable database keys result in controlled database
initialization failure rather than silently falling back to an unencrypted
database.

Database context creation avoids a separate intermediate Base64 password string by encoding
the key bytes directly into the final connection string. The operation-owned key buffer is
cleared on success and context-construction failure, while the final immutable connection
string and provider/runtime-owned copies are explicitly not guaranteed to be erasable.

Plaintext-to-encrypted migration now has an explicit recovery-safe
lifecycle based on staging, verification, promotion, and delayed cleanup.

The canonical database is protected from direct in-place rekey
interruption because SQLite3MC rekeying occurs against the staging copy.

The implementation introduces a native SQLite dependency that must be
packaged correctly for the supported Windows runtime architectures.

SQLite3MC also introduces an additional dependency and licensing
consideration that must be reviewed as part of production distribution.

The database encryption decision does not replace the document-content
encryption strategy defined by ADR-0004. Document content and database
metadata remain separate storage and encryption boundaries.

Same-vault initialization now has an explicit cross-process exclusion
boundary. Schema migration, required backfills, migration artifact
management, and canonical-database replacement cannot be performed by
multiple DeskVault initializers simultaneously for the same vault.

The coordination state does not depend on application-managed stale
timestamps or a separately persisted ownership record. Operating-system
handle release makes an interrupted or terminated initializer eligible
for retry without requiring manual lock cleanup.

The coordination file introduces a small persistent filesystem artifact
per vault. Its presence alone does not represent an active initialization
and it is not part of the database's authoritative data.

The initialization lock is scoped to the vault's canonical database path,
so unrelated vaults can initialize concurrently.

Plaintext-to-encrypted migration introduces temporary plaintext recovery
artifacts. These artifacts are deliberately retained only until
successful encrypted database initialization and must not be treated as
permanent database copies.

Database initialization failures are intentionally surfaced to users
through a generic startup error message rather than raw exception
details. The normal application log retains approved operational context:
a source-controlled message, stable operation code, severity, and
exception-type classification. It does not retain raw exception messages,
exception objects, inner-exception chains, or serialized exception
details. Any future need for richer diagnostics must be reviewed against
the sensitive-data classification and must not weaken this boundary.

The selected provider can be reconsidered in the future if native
runtime support, licensing requirements, platform support, or security
requirements change.

## Verification

The provider-level migration spike established the following behavior:

- SQLite3MC `sqlite3_rekey()` successfully encrypts the database.
- The encrypted database no longer exposes the standard plaintext SQLite
  header.
- The correct encryption key can reopen the encrypted database.
- An incorrect key fails to open the encrypted database normally.
- A busy database returns a controlled SQLite busy result while leaving
  the source recoverable.
- Interrupted provider-level rekeying can affect the file being rekeyed,
  which is why production migration does not operate directly on the
  canonical database.
- Rekeying a staging copy preserves the original plaintext source.
- Interrupted staging rekey can be recovered without making the
  canonical database unavailable.
- Production integration tests verify migration, metadata preservation,
  document state, chunks, searchability, encrypted reopen, and
  post-promotion recovery cleanup.
- Database encryption key material is protected using Windows DPAPI with
  `DataProtectionScope.CurrentUser`.
- Database encryption key material is kept separate from the
  document-file encryption key.
- Factory regression tests verify synchronous and asynchronous context
  creation clears the acquired database-key byte buffer, preserves
  independent key-service backing state, and retains connectivity to a
  valid encrypted database.
- Factory regression tests verify that invalid connection-string
  configuration does not bypass key-buffer cleanup and that the tested
  construction exception does not include the Base64-encoded key.
- Database initialization establishes the encrypted database access path
  before EF Core migrations.
- SQLite runtime artifacts are checked to ensure persisted plaintext
  database content is not unintentionally exposed.
- `SqliteProviderBootstrapTests.EnsureInitialized_WhenCalledRepeatedly_PreservesScalarFunctionCallbacksForOpenConnections` verifies that repeated calls through the shared bootstrap do not break a registered scalar-function callback on an open connection after forced garbage collection.
- Production dependency injection and Infrastructure test fixtures use the centralized provider bootstrap; the direct `SQLitePCL.Batteries_V2.Init()` call is limited to `SqliteProviderBootstrap`.
- The supported Windows `win-x64` Release publish was verified to include
  the SQLite3MC native runtime and provider dependencies.
- The production Infrastructure registration uses the encrypted
  SQLite3MC provider path rather than the previous plaintext SQLite
  runtime provider.
- Database initialization failures use safe-failure logging with a stable
  operation code, source-controlled safe message, and exception-type
  classification; raw exception details are not forwarded to the normal
  logger. Startup failures are presented through a fixed generic message.
- `VaultInitializationCoordinator` provides same-vault cross-process
  exclusion using an exclusive filesystem handle on the vault-scoped
  initialization lock.
- Coordinator regression tests verify same-vault serialization,
  release-after-failure, cancellation while waiting, unrelated-vault
  concurrency, and first-run root-directory creation.
- Focused database encryption key-service regression tests verify that
  concurrent independent service instances converge on one persisted
  authoritative key; provisioning retries transient Windows sharing
  violations when reading an existing canonical key and when a losing
  initializer retrieves the winner's key after publication conflict;
  cancellation during the retry delay stops further attempts; non-sharing
  I/O failures are not retried; persisted key bytes and identity/version
  remain unchanged; and temporary candidate files are cleaned up.
  Strict retrieval remains fail-fast when the canonical key file is held
  open.
- Session-authorized retrieval tests verify rejection of `Unauthenticated`,
  `Authenticating`, `Locked`, and `Unavailable` snapshots; successful
  retrieval from an unchanged authenticated revision; denial and buffer
  clearing when a lock occurs during retrieval; denial when a lock and
  re-authentication change the revision before a pending read completes;
  and buffer clearing when cancellation occurs after material acquisition.
- Infrastructure DI tests verify that `IEncryptionKeyService` and
  `IDatabaseEncryptionKeyService` resolve to their session-authorized
  adapters, provisioning interfaces resolve to provisioning-only adapters,
  raw Windows key-service concrete types are not registered, and protected
  retrieval is denied before authentication.
- Production-path integration coverage verifies authenticated database
  initialization, retrieval of the persisted authoritative database key,
  successful encrypted database connectivity, and document/database
  pipeline behavior through the registered Infrastructure services.
- Database-key provisioning integration coverage verifies concurrent
  first-time initialization, retrieval of the persisted authoritative
  key through the registered Infrastructure service, successful database
  initialization through `DatabaseInitializer`, and database
  connectivity through `IDbContextFactory<DeskVaultDbContext>`.
- Key identity/version regression tests verify version `1` metadata for new database keys,
  stable identity/version across repeated reads, rejection of a document-purpose payload by
  the database-key service without modifying either key artifact, and legacy raw-key compatibility
  at version `0` without rewriting the canonical artifact.
- Production-path integration tests verify that concurrent
  initialization of an existing plaintext vault converges on a single
  encrypted canonical database with migration artifacts cleaned up and
  existing document data preserved.

## Related Decisions and Work

- ADR-0002 defines the vertical-slice architecture and the
  Domain/Application/Infrastructure boundaries.
- ADR-0004 establishes document-content encryption.
- ADR-0005 establishes SQLite with EF Core as the persistence boundary
  for document metadata and derived processing results.
- ADR-0010 establishes authoritative processing generation and
  stale-result protection for the document-processing lifecycle.
- ADR-0011 establishes stable document chunk identity and provenance,
  including legacy chunk transition semantics.
