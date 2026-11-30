namespace DeskVault.Domain.Workspaces;

/// <summary>
/// Represents a workspace aggregate and its document memberships.
/// </summary>
/// <remarks>
/// A workspace can be temporary or persistent. Temporary workspaces exist
/// only in memory, whereas persistent workspaces are stored by the
/// persistence layer.
/// The revision is used by persistent workspaces for optimistic
/// concurrency control. It is managed by the persistence boundary and
/// is not incremented by domain operations.
/// </remarks>
public sealed class Workspace
{
    /// <summary>
    /// Stores the document memberships owned by this workspace aggregate.
    /// </summary>
    private readonly List<WorkspaceDocumentMembership> _memberships = [];

    /// <summary>
    /// Gets the unique identifier of the workspace.
    /// </summary>
    public Guid Id { get; }

    /// <summary>
    /// Gets the workspace name.
    /// </summary>
    public string? Name { get; private set; }

    /// <summary>
    /// Gets the optional workspace description.
    /// </summary>
    public string? Description { get; private set; }

    /// <summary>
    /// Gets the type of workspace.
    /// </summary>
    public WorkspaceType TypeOfWorkspace { get; }

    /// <summary>
    /// Gets the document memberships belonging to the workspace.
    /// </summary>
    public IReadOnlyCollection<WorkspaceDocumentMembership> Memberships =>
        _memberships.AsReadOnly();

    /// <summary>
    /// Gets the identifier of the last active document, if one is selected.
    /// </summary>
    public Guid? LastActiveDocumentId { get; private set; }

    /// <summary>
    /// Gets the timestamp of the most recent workspace state change.
    /// </summary>
    public DateTimeOffset LastUpdated { get; private set; }

    /// <summary>
    /// Gets the persisted revision used for optimistic concurrency checks.
    /// </summary>
    /// <remarks>
    /// Temporary workspaces always have revision zero. For persistent
    /// workspaces, the persistence layer supplies the authoritative revision
    /// after a successful write. Domain operations do not increment it.
    /// </remarks>
    public long Revision { get; }

    /// <summary>
    /// Initializes a workspace aggregate with the supplied state.
    /// </summary>
    /// <param name="id">The workspace identifier.</param>
    /// <param name="name">The workspace name, or <see langword="null"/> for a temporary workspace.</param>
    /// <param name="description">The optional workspace description.</param>
    /// <param name="type">The workspace type.</param>
    /// <param name="memberships">The memberships to copy into the aggregate-owned collection.</param>
    /// <param name="lastActiveDocumentId">The last active document identifier, if one is selected.</param>
    /// <param name="lastUpdated">The timestamp associated with the supplied workspace state.</param>
    /// <param name="revision">The persisted concurrency revision supplied by the persistence boundary.</param>
    /// <remarks>
    /// Copies the membership collection and preserves the supplied timestamp and revision.
    /// </remarks>
    private Workspace(
        Guid id,
        string? name,
        string? description,
        WorkspaceType type,
        IEnumerable<WorkspaceDocumentMembership> memberships,
        Guid? lastActiveDocumentId,
        DateTimeOffset lastUpdated,
        long revision)
    {
        Id = id;
        Name = name;
        Description = description;
        TypeOfWorkspace = type;
        _memberships.AddRange(memberships);
        LastActiveDocumentId = lastActiveDocumentId;
        LastUpdated = lastUpdated;
        Revision = revision;
    }

    /// <summary>
    /// Creates a new temporary workspace.
    /// </summary>
    /// <param name="id">
    /// The unique identifier to assign to the workspace.
    /// </param>
    /// <returns>
    /// A new temporary workspace with no document memberships.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The supplied identifier is empty.
    /// </exception>
    public static Workspace CreateTemporary(Guid id)
    {
        ValidateId(id);

        return new Workspace(
            id,
            null,
            null,
            WorkspaceType.Temporary,
            [],
            null,
            DateTimeOffset.UtcNow,
            0);
    }

    /// <summary>
    /// Creates a new persistent workspace.
    /// </summary>
    /// <param name="id">
    /// The unique identifier to assign to the workspace.
    /// </param>
    /// <param name="name">
    /// The required name of the workspace.
    /// </param>
    /// <param name="description">
    /// The optional description of the workspace.
    /// </param>
    /// <returns>
    /// A new persistent workspace with no document memberships.
    /// </returns>
    /// <exception cref="ArgumentException">
    /// The identifier is empty or the workspace name is missing or
    /// consists only of whitespace.
    /// </exception>
    public static Workspace CreatePersistent(
        Guid id,
        string name,
        string? description = null)
    {
        ValidateId(id);
        ValidatePersistentName(name);

        return new Workspace(
            id,
            name,
            description,
            WorkspaceType.Persistent,
            [],
            null,
            DateTimeOffset.UtcNow,
            0);
    }

    /// <summary>
    /// Restores a workspace aggregate from previously persisted or captured
    /// state.
    /// </summary>
    /// <param name="id">
    /// The unique identifier of the workspace.
    /// </param>
    /// <param name="name">
    /// The workspace name. Required for persistent workspaces.
    /// </param>
    /// <param name="description">
    /// The optional workspace description.
    /// </param>
    /// <param name="type">
    /// The type of workspace being restored.
    /// </param>
    /// <param name="memberships">
    /// The document memberships to restore.
    /// </param>
    /// <param name="lastActiveDocumentId">
    /// The identifier of the last active document, which must belong to
    /// the restored workspace when specified.
    /// </param>
    /// <param name="lastUpdated">
    /// The timestamp associated with the restored workspace state.
    /// </param>
    /// <param name="revision">
    /// The persisted revision of the workspace. Defaults to zero for
    /// newly created or legacy workspace state.
    /// </param>
    /// <returns>
    /// A workspace aggregate containing the supplied state.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// The memberships collection is null.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The workspace type is invalid or the revision is negative.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The identifier is empty, a persistent workspace has no valid name,
    /// a temporary workspace has a nonzero revision, memberships contain
    /// duplicate document identifiers or order values, or the last active
    /// document is not a workspace member.
    /// </exception>
    public static Workspace Restore(
        Guid id,
        string? name,
        string? description,
        WorkspaceType type,
        IEnumerable<WorkspaceDocumentMembership> memberships,
        Guid? lastActiveDocumentId,
        DateTimeOffset lastUpdated,
        long revision = 0)
    {
        ValidateId(id);
        ArgumentNullException.ThrowIfNull(memberships);

        if (!Enum.IsDefined(type))
        {
            throw new ArgumentOutOfRangeException(
                nameof(type),
                "Workspace type is invalid.");
        }

        if (type == WorkspaceType.Persistent)
        {
            ValidatePersistentName(name);
        }

        if (revision < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(revision),
                "Workspace revision cannot be negative.");
        }

        // Temporary workspaces do not participate in persisted
        // optimistic concurrency checks.
        if (type == WorkspaceType.Temporary &&
            revision != 0)
        {
            throw new ArgumentException(
                "Temporary workspaces cannot have a persisted revision.",
                nameof(revision));
        }

        var restoredMemberships = memberships.ToList();

        if (restoredMemberships
            .GroupBy(membership => membership.DocumentId)
            .Any(group => group.Count() > 1))
        {
            throw new ArgumentException(
                "A workspace cannot contain the same document more than once.",
                nameof(memberships));
        }

        if (restoredMemberships
            .GroupBy(membership => membership.Order)
            .Any(group => group.Count() > 1))
        {
            throw new ArgumentException(
                "Workspace membership order must be unique.",
                nameof(memberships));
        }

        if (lastActiveDocumentId.HasValue &&
            restoredMemberships.All(
                membership =>
                    membership.DocumentId != lastActiveDocumentId.Value))
        {
            throw new ArgumentException(
                "Last active document must be a workspace member.",
                nameof(lastActiveDocumentId));
        }

        return new Workspace(
            id,
            name,
            description,
            type,
            restoredMemberships,
            lastActiveDocumentId,
            lastUpdated,
            revision);
    }

    /// <summary>
    /// Adds a document to the workspace.
    /// </summary>
    /// <param name="documentId">
    /// The identifier of the document to add.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The document identifier is empty.
    /// </exception>
    /// <exception cref="InvalidOperationException">
    /// The document is already a member of the workspace.
    /// </exception>
    /// <remarks>
    /// The new membership receives the next available order value, and
    /// <see cref="LastUpdated"/> is updated.
    /// </remarks>
    public void AddDocument(Guid documentId)
    {
        if (documentId == Guid.Empty)
        {
            throw new ArgumentException(
                "Document ID cannot be empty.",
                nameof(documentId));
        }

        if (_memberships.Any(
                membership => membership.DocumentId == documentId))
        {
            throw new InvalidOperationException(
                "The document is already a member of this workspace.");
        }

        var nextOrder = _memberships.Count == 0
            ? 0
            : _memberships.Max(membership => membership.Order) + 1;

        _memberships.Add(
            WorkspaceDocumentMembership.Create(
                documentId,
                nextOrder));

        LastUpdated = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Creates a copy of this persistent workspace with the supplied
    /// authoritative persisted revision.
    /// </summary>
    /// <param name="revision">
    /// The revision returned by the persistence boundary.
    /// </param>
    /// <returns>
    /// A new workspace aggregate containing the same business state
    /// and the supplied persisted revision.
    /// </returns>
    /// <exception cref="InvalidOperationException">
    /// The workspace is temporary.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The revision is negative.
    /// </exception>
    /// <remarks>
    /// The original aggregate remains unchanged. This method is intended
    /// to apply the authoritative revision returned after a successful
    /// persistence operation.
    /// </remarks>
    public Workspace WithPersistedRevision(long revision)
    {
        if (TypeOfWorkspace != WorkspaceType.Persistent)
        {
            throw new InvalidOperationException(
                "Only persistent workspaces can have a persisted revision.");
        }

        if (revision < 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(revision),
                "Workspace revision cannot be negative.");
        }

        // Reuse Restore so the copied aggregate retains all workspace
        // membership and last-active-document invariants.
        return Restore(
            Id,
            Name,
            Description,
            TypeOfWorkspace,
            _memberships,
            LastActiveDocumentId,
            LastUpdated,
            revision);
    }

    /// <summary>
    /// Removes a document from the workspace.
    /// </summary>
    /// <param name="documentId">
    /// The identifier of the document to remove.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The document is not a member of the workspace.
    /// </exception>
    /// <remarks>
    /// If the removed document was the last active document, the
    /// last-active selection is cleared. <see cref="LastUpdated"/>
    /// is also updated.
    /// </remarks>
    public void RemoveDocument(Guid documentId)
    {
        var membership = _memberships.FirstOrDefault(
            existingMembership =>
                existingMembership.DocumentId == documentId);

        if (membership is null)
        {
            throw new InvalidOperationException(
                "The document is not a member of this workspace.");
        }

        _memberships.Remove(membership);

        if (LastActiveDocumentId == documentId)
        {
            LastActiveDocumentId = null;
        }

        LastUpdated = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Sets the last active document for the workspace.
    /// </summary>
    /// <param name="documentId">
    /// The identifier of the document to make active, or
    /// <see langword="null"/> to clear the selection.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The specified document is not a member of the workspace.
    /// </exception>
    /// <remarks>
    /// If the requested selection is already active, the workspace
    /// state remains unchanged. Otherwise, <see cref="LastUpdated"/>
    /// is updated.
    /// </remarks>
    public void SetLastActiveDocument(Guid? documentId)
    {
        if (documentId.HasValue &&
            !_memberships.Any(
                membership =>
                    membership.DocumentId == documentId.Value))
        {
            throw new InvalidOperationException(
                "Last active document must be a workspace member.");
        }

        if (LastActiveDocumentId == documentId)
        {
            return;
        }

        LastActiveDocumentId = documentId;

        LastUpdated = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Renames the persistent workspace.
    /// </summary>
    /// <param name="name">
    /// The new workspace name.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The workspace is temporary.
    /// </exception>
    /// <exception cref="ArgumentException">
    /// The supplied name is missing or consists only of whitespace.
    /// </exception>
    /// <remarks>
    /// If the supplied name is unchanged, the workspace state remains
    /// unchanged. Otherwise, <see cref="LastUpdated"/> is updated.
    /// </remarks>
    public void Rename(string name)
    {
        if (TypeOfWorkspace != WorkspaceType.Persistent)
        {
            throw new InvalidOperationException(
                "Only persistent workspaces can be renamed.");
        }

        ValidatePersistentName(name);

        if (Name == name)
        {
            return;
        }

        Name = name;

        LastUpdated = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Changes the description of the persistent workspace.
    /// </summary>
    /// <param name="description">
    /// The new description, or <see langword="null"/> to remove the
    /// existing description.
    /// </param>
    /// <exception cref="InvalidOperationException">
    /// The workspace is temporary.
    /// </exception>
    /// <remarks>
    /// Null, empty and whitespace-only descriptions are normalized to
    /// <see langword="null"/>. Non-empty descriptions are trimmed.
    /// If the normalized description is unchanged, the workspace state
    /// remains unchanged. Otherwise, <see cref="LastUpdated"/> is updated.
    /// </remarks>
    public void ChangeDescription(string? description)
    {
        if (TypeOfWorkspace != WorkspaceType.Persistent)
        {
            throw new InvalidOperationException(
                "Only persistent workspaces can have a description.");
        }

        string? normalizedDescription =
            string.IsNullOrWhiteSpace(description)
                ? null
                : description.Trim();

        if (Description == normalizedDescription)
        {
            return;
        }

        Description = normalizedDescription;

        LastUpdated = DateTimeOffset.UtcNow;
    }

    /// <summary>
    /// Validates that a workspace identifier is not empty.
    /// </summary>
    /// <param name="id">The workspace identifier to validate.</param>
    /// <exception cref="ArgumentException">The identifier is empty.</exception>
    private static void ValidateId(Guid id)
    {
        if (id == Guid.Empty)
        {
            throw new ArgumentException(
                "Workspace ID cannot be empty.",
                nameof(id));
        }
    }

    /// <summary>
    /// Validates that a persistent workspace name is provided.
    /// </summary>
    /// <param name="name">The workspace name to validate.</param>
    /// <exception cref="ArgumentException">The name is null, empty or consists only of whitespace.</exception>
    private static void ValidatePersistentName(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
        {
            throw new ArgumentException(
                "Persistent workspace name is required.",
                nameof(name));
        }
    }
}
