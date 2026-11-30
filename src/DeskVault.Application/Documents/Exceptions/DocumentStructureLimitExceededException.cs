namespace DeskVault.Application.Documents.Exceptions;

/// <summary>
/// Indicates that document extraction exceeded a configured structural
/// limit.
/// </summary>
public sealed class DocumentStructureLimitExceededException
    : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the
    /// <see cref="DocumentStructureLimitExceededException"/> class.
    /// </summary>
    /// <param name="resourceName">
    /// The name of the structural resource whose limit was exceeded.
    /// </param>
    /// <param name="limit">
    /// The maximum permitted value for the structural resource.
    /// </param>
    /// <param name="attempted">
    /// The value attempted by the operation that exceeded the limit.
    /// </param>
    /// <exception cref="ArgumentException">
    /// The resource name is null, empty, or consists only of white-space
    /// characters.
    /// </exception>
    /// <exception cref="ArgumentOutOfRangeException">
    /// The limit is not positive, or the attempted value does not exceed
    /// the limit.
    /// </exception>
    public DocumentStructureLimitExceededException(
        string resourceName,
        long limit,
        long attempted)
        : base(
            $"Document processing structure limit exceeded for {resourceName}.")
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceName);

        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(limit);

        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(attempted, limit);

        ResourceName = resourceName;
        Limit = limit;
        Attempted = attempted;
    }

    /// <summary>
    /// Gets the name of the structural resource whose limit was exceeded.
    /// </summary>
    public string ResourceName { get; }

    /// <summary>
    /// Gets the maximum permitted value for the structural resource.
    /// </summary>
    public long Limit { get; }

    /// <summary>
    /// Gets the value attempted when the structural limit was exceeded.
    /// </summary>
    public long Attempted { get; }
}
