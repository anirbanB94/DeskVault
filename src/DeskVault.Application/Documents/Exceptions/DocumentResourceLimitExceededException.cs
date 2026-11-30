namespace DeskVault.Application.Documents.Exceptions;

/// <summary>
/// Indicates that document processing attempted to consume more bytes
/// than the configured resource limit permits.
/// </summary>
public sealed class DocumentResourceLimitExceededException : InvalidOperationException
{
    /// <summary>
    /// Initializes a new instance of the
    /// <see cref="DocumentResourceLimitExceededException"/> class.
    /// </summary>
    /// <param name="limitBytes">
    /// The maximum number of bytes permitted for the resource.
    /// </param>
    /// <param name="attemptedBytes">
    /// The number of bytes the operation attempted to consume.
    /// </param>
    public DocumentResourceLimitExceededException(
        long limitBytes,
        long attemptedBytes)
        : base(
            $"Document processing resource limit exceeded. " +
            $"Limit: {limitBytes} bytes; attempted: {attemptedBytes} bytes.")
    {
        LimitBytes = limitBytes;
        AttemptedBytes = attemptedBytes;
    }

    /// <summary>
    /// Gets the maximum number of bytes permitted for the resource.
    /// </summary>
    public long LimitBytes { get; }

    /// <summary>
    /// Gets the number of bytes the operation attempted to consume.
    /// </summary>
    public long AttemptedBytes { get; }
}
