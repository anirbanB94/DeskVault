using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Queries.GetDocument;
using DeskVault.Application.Documents.Queries.OpenDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Domain.Documents;
using DeskVault.UI.Presenters;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Tests.TestDoubles;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies the awaitable document-operation quiescence boundary used
/// before a vault restore can replace canonical vault state.
/// </summary>
public sealed partial class DocumentWorkspacePresenterTests
{
    /// <summary>
    /// Verifies that quiescence cancels an active renderer operation and
    /// does not complete until the renderer returns its stream borrow.
    /// </summary>
    [Fact]
    public async Task QuiesceAsync_WhenRendererIsActive_CancelsAndWaitsForRendererAndStreamBorrow()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Guid documentId = Guid.NewGuid();
        Document document = CreateDocument(documentId, "quiescence-render.csv");

        var repository = new Mock<IDocumentRepository>();
        repository
            .Setup(service => service.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var rendererStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var rendererCompletion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        CancellationToken rendererToken = default;
        var view = new Mock<IDocumentView>();
        view
            .Setup(service => service.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns((Stream source, string fileName, CancellationToken token) =>
            {
                rendererToken = token;
                rendererStarted.TrySetResult();
                return rendererCompletion.Task;
            });

        var documentViewer = new Mock<IDocumentViewer>();
        var storageService = new Mock<IStorageService>();
        var presenter = CreatePresenter(
            view,
            documentViewer,
            repository,
            storageService);

        var stream = new TrackingDocumentStream();
        Task? openTask = null;

        try
        {
            // Act: start rendering and hold the stream borrow open.
            openTask = presenter.OpenAsync(
                documentId,
                stream,
                document.FileName,
                cancellationToken);

            await rendererStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

            Task quiescenceTask = presenter.QuiesceAsync();

            // Assert: cancellation is requested, but quiescence waits for the renderer.
            Assert.True(rendererToken.IsCancellationRequested);
            Assert.False(quiescenceTask.IsCompleted);
            Assert.True(stream.CanRead);
            Assert.Equal(0, stream.DisposeCount);

            // Release the renderer so its finally block can return the stream borrow.
            rendererCompletion.TrySetResult();

            await quiescenceTask.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => openTask!);

            await stream.Disposed.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

            Assert.False(stream.CanRead);
            Assert.Equal(1, stream.DisposeCount);
            Assert.Null(presenter.CurrentDocumentId);

            var rejectedStream = new TrackingDocumentStream();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => presenter.OpenAsync(
                    Guid.NewGuid(),
                    rejectedStream,
                    "quiesced.csv",
                    cancellationToken));

            await rejectedStream.Disposed.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);
        }
        finally
        {
            rendererCompletion.TrySetResult();
            presenter.Dispose();

            if (openTask is not null)
            {
                try
                {
                    await openTask;
                }
                catch (OperationCanceledException)
                {
                    // Expected when quiescence or cleanup invalidates the open.
                }
            }
        }
    }

    /// <summary>
    /// Verifies that quiescence cancels an external-viewing operation and
    /// waits until its independent stream borrow has been returned.
    /// </summary>
    [Fact]
    public async Task QuiesceAsync_WhenExternalOpenIsActive_CancelsAndWaitsForExternalStreamBorrow()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Guid documentId = Guid.NewGuid();
        Document document = CreateDocument(documentId, "quiescence-external.csv");

        var repository = new Mock<IDocumentRepository>();
        repository
            .Setup(service => service.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var view = new Mock<IDocumentView>();
        view
            .Setup(service => service.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var externalOpenStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var externalOpenCompletion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        CancellationToken externalOpenToken = default;
        var documentViewer = new Mock<IDocumentViewer>();
        documentViewer
            .Setup(service => service.OpenAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns((Stream source, string fileName, CancellationToken token) =>
            {
                externalOpenToken = token;
                externalOpenStarted.TrySetResult();
                return externalOpenCompletion.Task;
            });

        var storageService = new Mock<IStorageService>();
        var presenter = CreatePresenter(
            view,
            documentViewer,
            repository,
            storageService);

        var stream = new TrackingDocumentStream();

        try
        {
            await presenter.OpenAsync(
                documentId,
                stream,
                document.FileName,
                cancellationToken);

            // Act: start an independent external-viewing borrow.
            view.Raise(
                service => service.OpenExternallyRequested += null,
                EventArgs.Empty);

            await externalOpenStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

            Task quiescenceTask = presenter.QuiesceAsync();

            // Assert: quiescence cancels and awaits the external borrower.
            Assert.True(externalOpenToken.IsCancellationRequested);
            Assert.False(quiescenceTask.IsCompleted);
            Assert.True(stream.CanRead);
            Assert.Equal(0, stream.DisposeCount);

            externalOpenCompletion.TrySetCanceled(
                externalOpenToken);

            await quiescenceTask.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

            Assert.Equal(documentId, presenter.CurrentDocumentId);
            Assert.True(stream.CanRead);
            Assert.Equal(0, stream.DisposeCount);

            // No borrower remains; ordinary synchronous disposal can now release the stream.
            presenter.Dispose();

            await stream.Disposed.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

            Assert.False(stream.CanRead);
            Assert.Equal(1, stream.DisposeCount);
        }
        finally
        {
            externalOpenCompletion.TrySetCanceled(
                externalOpenToken.CanBeCanceled
                    ? externalOpenToken
                    : cancellationToken);

            presenter.Dispose();
        }
    }

    /// <summary>
    /// Verifies that quiescence awaits an already-running document-removal
    /// persistence workflow rather than allowing restore to overlap it.
    /// </summary>
    [Fact]
    public async Task QuiesceAsync_WhenDocumentRemovalIsActive_WaitsForRemovalToFinish()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Guid documentId = Guid.NewGuid();
        Document document = CreateDocument(documentId, "quiescence-remove.csv");

        var deleteStarted = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);
        var deleteCompletion = new TaskCompletionSource(
            TaskCreationOptions.RunContinuationsAsynchronously);

        var repository = new Mock<IDocumentRepository>();
        repository
            .Setup(service => service.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);
        repository
            .Setup(service => service.DeleteAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Callback<Guid, CancellationToken>(
                (_, _) => deleteStarted.TrySetResult())
            .Returns(deleteCompletion.Task);

        var workspaceRepository = new Mock<IWorkspaceRepository>();
        workspaceRepository
            .Setup(service => service.RemoveDocumentFromAllWorkspacesAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var storageService = new Mock<IStorageService>();
        storageService
            .Setup(service => service.DeleteAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var view = new Mock<IDocumentView>();
        view
            .Setup(service => service.ConfirmRemoval(
                document.FileName,
                0))
            .Returns(true);
        view
            .Setup(service => service.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var applicationSecuritySession = new Mock<IApplicationSecuritySession>();
        applicationSecuritySession
            .SetupGet(service => service.CurrentSnapshot)
            .Returns(new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Authenticated,
                0));

        var documentViewer = new Mock<IDocumentViewer>();
        var presenter = new DocumentWorkspacePresenter(
            view.Object,
            documentViewer.Object,
            new GetDocumentHandler(
                repository.Object,
                NullLogger<GetDocumentHandler>.Instance),
            new OpenDocumentHandler(
                repository.Object,
                new Mock<IDocumentReader>().Object,
                new DocumentProcessingOptions(),
                NullLogger<OpenDocumentHandler>.Instance),
            new RemoveDocumentHandler(
                repository.Object,
                workspaceRepository.Object,
                storageService.Object,
                NoOpDocumentArtifactCoordinator.Instance,
                NullLogger<RemoveDocumentHandler>.Instance),
            NullLogger<DocumentWorkspacePresenter>.Instance,
            applicationSecuritySession.Object,
            securitySessionRevision: 0);

        var stream = new MemoryStream([1, 2, 3, 4]);
        int documentRemovedCount = 0;
        presenter.DocumentRemoved += (_, _) => documentRemovedCount++;

        try
        {
            await presenter.OpenAsync(
                documentId,
                stream,
                document.FileName,
                cancellationToken);

            // Start the removal handler and wait until repository deletion is pending.
            view.Raise(
                service => service.RemoveDocumentRequested += null,
                EventArgs.Empty);

            await deleteStarted.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

            // Act: the in-flight removal must remain part of the quiescence barrier.
            Task quiescenceTask = presenter.QuiesceAsync();

            Assert.False(quiescenceTask.IsCompleted);

            deleteCompletion.TrySetResult();

            await quiescenceTask.WaitAsync(
                TimeSpan.FromSeconds(5),
                cancellationToken);

            // Assert
            Assert.Equal(1, documentRemovedCount);
            Assert.False(stream.CanRead);
        }
        finally
        {
            deleteCompletion.TrySetResult();
            presenter.Dispose();
        }
    }
}