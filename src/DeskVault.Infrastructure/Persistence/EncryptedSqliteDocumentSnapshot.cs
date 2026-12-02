namespace DeskVault.Infrastructure.Persistence;

/// <summary>
/// Represents the document identity and persisted plaintext-content digest
/// read together from one completed encrypted SQLite snapshot.
/// </summary>
/// <remarks>
/// This descriptor is snapshot evidence, not a reference to the active
/// database. The document identity selects the canonical encrypted artifact,
/// while the content digest is used by the artifact-capture boundary to
/// authenticate the captured bytes against the same database state.
/// </remarks>
public sealed record EncryptedSqliteDocumentSnapshot(
    Guid DocumentId,
    string Sha256Hash);
