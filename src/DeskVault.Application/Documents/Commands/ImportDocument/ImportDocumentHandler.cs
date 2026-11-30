using DeskVault.Application.Documents.Exceptions;
using DeskVault.Application.Interfaces;
using DeskVault.Domain.Documents;
using DeskVault.Shared.Extensions;
using DeskVault.Shared.Resources;
using Microsoft.Extensions.Logging;

namespace DeskVault.Application.Documents.Commands.ImportDocument;

public sealed class ImportDocumentHandler
{
    private readonly IImportDocumentValidator _validator;
    private readonly IHashService _hashService;
    private readonly IStorageService _storageService;
    private readonly IDocumentRepository _repository;
    private readonly IDocumentArtifactCoordinator _artifactCoordinator;
    private readonly ILogger<ImportDocumentHandler> _logger;

    public ImportDocumentHandler(
        IImportDocumentValidator validator,
        IHashService hashService,
        IStorageService storageService,
        IDocumentRepository repository,
        IDocumentArtifactCoordinator artifactCoordinator,
        ILogger<ImportDocumentHandler> logger)
    {
        _validator = validator;
        _hashService = hashService;
        _storageService = storageService;
        _repository = repository;
        _artifactCoordinator = artifactCoordinator;
        _logger = logger;
    }

    public async Task<ImportDocumentResult> HandleAsync(
        ImportDocumentCommand command,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();

        _logger.LogInformation(
            LogMessages.DocumentImportStarted);

        var validationResult =
            _validator.Validate(command);

        if (validationResult.Status !=
            ImportDocumentResultStatus.Success)
        {
            _logger.LogWarning(
                LogMessages.DocumentImportValidationRejected);

            return validationResult;
        }

        var sha256Hash =
            await _hashService.ComputeSha256Async(
                command.FilePath,
                cancellationToken);

        var exists =
            await _repository.ExistsByHashAsync(
                sha256Hash,
                cancellationToken);

        if (exists)
        {
            _logger.LogWarning(
                LogMessages.DocumentImportDuplicate);

            return new ImportDocumentResult(
                ImportDocumentResultStatus.Duplicate,
                null,
                "The document has already been imported.");
        }

        var documentId = Guid.NewGuid();

        var fileName =
            Path.GetFileName(command.FilePath);

        var displayName =
            string.IsNullOrWhiteSpace(command.DisplayName)
                ? Path.GetFileNameWithoutExtension(
                    command.FilePath)
                : command.DisplayName;

        IAsyncDisposable documentArtifactLease;

        try
        {
            // Acquire before creating the canonical encrypted artifact.
            documentArtifactLease =
                await _artifactCoordinator.AcquireAsync(
                    documentId,
                    cancellationToken);
        }
        catch (OperationCanceledException)
        {
            // Cancellation while waiting must prevent the protected operation.
            throw;
        }
        catch (Exception ex)
        {
            // Never continue an import without its required coordination lease.
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentArtifactCoordinationFailure,
                LogMessages.DocumentArtifactCoordinationFailed,
                ex);

            return new ImportDocumentResult(
                ImportDocumentResultStatus.UnexpectedError,
                null,
                "The document could not be imported because the required document-artifact operation could not be coordinated.");
        }

        await using (documentArtifactLease)
        {
            string? storedFilePath = null;

            bool importCompleted = false;

            try
            {
                storedFilePath =
                    await _storageService.StoreAsync(
                        command.FilePath,
                        documentId,
                        cancellationToken,
                        expectedSha256Hash: sha256Hash);

                var document =
                    Document.Create(
                        documentId,
                        fileName,
                        displayName,
                        sha256Hash,
                        storedFilePath);

                await _repository.AddAsync(
                    document,
                    cancellationToken);

                importCompleted = true;

                _logger.LogInformation(
                    LogMessages.DocumentImportCompleted);

                return new ImportDocumentResult(
                    ImportDocumentResultStatus.Success,
                    document.Id,
                    "Document imported successfully.");
            }
            catch (DocumentHashConflictException ex)
            {
                _logger.LogSafeFailure(
                    LogLevel.Warning,
                    DiagnosticOperationCodes.DocumentImportDuplicate,
                    LogMessages.DocumentImportDuplicate,
                    ex,
                    failureCategory: DiagnosticFailureCategory.DuplicateConflict);

                return new ImportDocumentResult(
                    ImportDocumentResultStatus.Duplicate,
                    null,
                    "The document has already been imported.");
            }
            catch (IOException ex)
            {
                _logger.LogSafeFailure(
                    LogLevel.Error,
                    DiagnosticOperationCodes.DocumentImportStorageFailure,
                    LogMessages.DocumentImportStorageFailed,
                    ex);

                return new ImportDocumentResult(
                    ImportDocumentResultStatus.StorageFailed,
                    null,
                    "The document could not be imported because storage failed.");
            }
            catch (UnauthorizedAccessException ex)
            {
                _logger.LogSafeFailure(
                    LogLevel.Error,
                    DiagnosticOperationCodes.DocumentImportStorageFailure,
                    LogMessages.DocumentImportStorageFailed,
                    ex);

                return new ImportDocumentResult(
                    ImportDocumentResultStatus.StorageFailed,
                    null,
                    "The document could not be imported because storage failed.");
            }
            finally
            {
                // Compensation must finish before the lease is released.
                if (!importCompleted &&
                    storedFilePath is not null)
                {
                    await TryCleanupStoredArtifactAsync(
                        documentId);
                }
            }
        }
    }

    private async Task TryCleanupStoredArtifactAsync(
        Guid documentId)
    {
        try
        {
            await _storageService.DeleteAsync(
                documentId,
                CancellationToken.None);
        }
        catch (Exception cleanupException)
        {
            _logger.LogSafeFailure(
                LogLevel.Error,
                DiagnosticOperationCodes.DocumentImportArtifactCleanupFailure,
                LogMessages.DocumentImportCleanupFailed,
                cleanupException);
        }
    }
}
