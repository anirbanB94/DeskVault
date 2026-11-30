namespace DeskVault.Infrastructure.Persistence.Entities;

/// <summary>
/// Represents the persistence model for a workspace.
/// </summary>
/// <remarks>
/// This entity stores the workspace metadata and its persisted revision.
/// Document memberships are stored separately in the
/// <see cref="WorkspaceDocumentMembershipEntity"/> table.
/// </remarks>
public sealed class WorkspaceEntity
{
    /// <summary>
    /// Gets or sets the unique identifier of the workspace.
    /// </summary>
    public Guid Id { get; set; }

    /// <summary>
    /// Gets or sets the workspace name.
    /// </summary>
    public string? Name { get; set; }

    /// <summary>
    /// Gets or sets the optional workspace description.
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Gets or sets the numeric representation of the workspace type.
    /// </summary>
    public int Type { get; set; }

    /// <summary>
    /// Gets or sets the identifier of the last active document, if available.
    /// </summary>
    public Guid? LastActiveDocumentId { get; set; }

    /// <summary>
    /// Gets or sets the timestamp of the most recent workspace state change.
    /// </summary>
    public DateTimeOffset LastUpdated { get; set; }

    /// <summary>
    /// Gets or sets the persisted revision used for optimistic concurrency.
    /// </summary>
    /// <remarks>
    /// The revision starts at zero and is stored as a 64-bit integer.
    /// The database default also ensures that existing workspace rows
    /// receive revision zero when the revision column is introduced.
    /// </remarks>
    public long Revision { get; set; }
}
