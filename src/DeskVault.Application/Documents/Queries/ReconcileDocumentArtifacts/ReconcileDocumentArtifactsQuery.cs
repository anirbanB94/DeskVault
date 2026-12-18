namespace DeskVault.Application.Documents.Queries.ReconcileDocumentArtifacts;

/// <summary>
/// Requests a read-only reconciliation of persisted document metadata
/// and its canonical encrypted artifacts.
/// </summary>
/// <param name="UseDocumentArtifactCoordination">
/// When true, coordinates each document assessment through its existing
/// per-document lifecycle lease. The default remains false to preserve
/// the behavior of existing reconciliation and recovery callers.
/// </param>
/// <remarks>
/// Coordinated assessment is intended for vault-health diagnostics. It
/// does not acquire a vault-wide maintenance lock and does not perform
/// repair, cleanup, or persistence mutation.
/// </remarks>
public sealed record ReconcileDocumentArtifactsQuery(
    bool UseDocumentArtifactCoordination = false);