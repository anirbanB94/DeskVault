using DeskVault.Application.Interfaces;
using DeskVault.Domain.Documents;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;

namespace DeskVault.Application.Documents.Queries.ListDocuments;

/// <summary>
/// Handles document-list queries and projects repository documents
/// into presentation-safe Application read results.
/// </summary>
public sealed class ListDocumentsHandler
{
    /// <summary>
    /// Provides authoritative document retrieval.
    /// </summary>
    private readonly IDocumentRepository _repository;

    /// <summary>
    /// Records document-list retrieval diagnostics.
    /// </summary>
    private readonly ILogger<ListDocumentsHandler> _logger;

    /// <summary>
    /// Initializes the document-list query handler.
    /// </summary>
    /// <param name="repository">The Application document repository abstraction.</param>
    /// <param name="logger">The logger used for retrieval diagnostics.</param>
    public ListDocumentsHandler(
        IDocumentRepository repository,
        ILogger<ListDocumentsHandler> logger)
    {
        _repository = repository;
        _logger = logger;
    }

    /// <summary>
    /// Retrieves document metadata and independently maintained processing
    /// and KeywordSearch availability information.
    /// </summary>
    /// <param name="query">The document-list query.</param>
    /// <param name="cancellationToken">The token used to cancel retrieval.</param>
    /// <returns>
    /// An ordered read-only collection of document-list results.
    /// </returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when the query is null.
    /// </exception>
    /// <remarks>
    /// All document information is obtained from one repository collection
    /// retrieval. KeywordSearch availability is projected from the
    /// authoritative Domain value object; individual document-detail
    /// queries are not issued for list entries.
    /// </remarks>
    public async Task<IReadOnlyList<ListDocumentResult>> HandleAsync(
        ListDocumentsQuery query,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(query);

        cancellationToken.ThrowIfCancellationRequested();

        _logger.LogInformation(
            LogMessages.DocumentListRefreshStarted);

        IReadOnlyList<Document> documents =
            await _repository.GetAllAsync(
                cancellationToken);

        _logger.LogInformation(
            LogMessages.DocumentListRefreshCompleted,
            documents.Count);

        return [.. documents
            .Select(
                document =>
                    new ListDocumentResult(
                        document.Id,
                        document.FileName,
                        document.ImportedAt,
                        document.LifecycleState,
                        document.ProcessingState,
                        document.GetKnowledgeAvailability(
                            DocumentKnowledgeRepresentationKind.KeywordSearch)))];
    }
}
