using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Queries.GetDocument;
using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Application.Documents.Queries.OpenDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Workspaces.Commands.AddDocumentToWorkspace;
using DeskVault.Application.Workspaces.Commands.RemoveDocumentFromWorkspace;
using DeskVault.Application.Workspaces.Commands.RenameWorkspace;
using DeskVault.Application.Workspaces.Commands.SaveTemporaryWorkspace;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceDescription;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceLastActiveDocument;
using DeskVault.Application.Workspaces.Exceptions;
using DeskVault.Domain.Documents;
using DeskVault.Domain.Workspaces;
using DeskVault.UI.Presenters;
using DeskVault.UI.Resources;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Services.Workspace;
using DeskVault.UI.Tests.TestDoubles;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Reflection;
using DiagnosticOperationCodes = DeskVault.Shared.Resources.DiagnosticOperationCodes;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies workspace presentation behavior, including document lifecycle,
/// persistence coordination, security-session boundaries, and concurrency handling.
/// </summary>
public sealed class WorkspacePresentationTests
{
    /// <summary>
    /// Confirms that a newly created persistent workspace starts in tab navigation mode.
    /// </summary>
    [Fact]
    public void PersistentWorkspace_DefaultsToTabs()
    {
        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                "Description");

        Assert.Equal(
            WorkspacePresentationNavigationMode.Tabs,
            presentation.NavigationMode);
    }

    /// <summary>
    /// Confirms that a persistent workspace can switch between tab and sidebar navigation and updates its view for each change.
    /// </summary>
    [Fact]
    public void PersistentWorkspace_CanSwitchBetweenTabsAndSidebar()
    {
        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view);

        presentation.SetNavigationMode(
            WorkspacePresentationNavigationMode.Sidebar);

        Assert.Equal(
            WorkspacePresentationNavigationMode.Sidebar,
            presentation.NavigationMode);

        view.View.Verify(
            x => x.SetNavigationMode(
                WorkspacePresentationNavigationMode.Sidebar),
            Times.Once);

        presentation.SetNavigationMode(
            WorkspacePresentationNavigationMode.Tabs);

        Assert.Equal(
            WorkspacePresentationNavigationMode.Tabs,
            presentation.NavigationMode);

        view.View.Verify(
            x => x.SetNavigationMode(
                WorkspacePresentationNavigationMode.Tabs),
            Times.Once);
    }

    /// <summary>
    /// Confirms that navigation changes reported by the view update the presentation state without sending the same change back to the view.
    /// </summary>
    [Fact]
    public void NavigationModeChanged_FromView_UpdatesAuthoritativeNavigationMode()
    {
        // Arrange
        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view);

        // Act
        view.View.Raise(
            x => x.NavigationModeChanged += null,
            new NavigationModeChangedEventArgs(
                WorkspacePresentationNavigationMode.Sidebar));

        // Assert
        Assert.Equal(
            WorkspacePresentationNavigationMode.Sidebar,
            presentation.NavigationMode);

        view.View.Verify(
            x => x.SetNavigationMode(
                It.IsAny<WorkspacePresentationNavigationMode>()),
            Times.Never);

        // Act: change the authoritative state back through the view event.
        view.View.Raise(
            x => x.NavigationModeChanged += null,
            new NavigationModeChangedEventArgs(
                WorkspacePresentationNavigationMode.Tabs));

        // Assert
        Assert.Equal(
            WorkspacePresentationNavigationMode.Tabs,
            presentation.NavigationMode);

        view.View.Verify(
            x => x.SetNavigationMode(
                It.IsAny<WorkspacePresentationNavigationMode>()),
            Times.Never);
    }

    /// <summary>
    /// Confirms that a close request from a persistent workspace view is forwarded with the workspace presentation as its sender.
    /// </summary>
    [Fact]
    public void PersistentWorkspace_CloseWorkspaceRequested_ForwardsRequest()
    {
        // Arrange
        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view);

        int requestCount = 0;
        object? requestSender = null;

        presentation.WorkspaceCloseRequested +=
            (sender, _) =>
            {
                requestCount++;
                requestSender = sender;
            };

        // Act
        view.View.Raise(
            x => x.CloseWorkspaceRequested += null,
            EventArgs.Empty);

        // Assert
        Assert.Equal(1, requestCount);

        Assert.Same(
            presentation,
            requestSender);
    }

    /// <summary>
    /// Confirms that a delete request from a persistent workspace view is forwarded with the workspace presentation as its sender.
    /// </summary>
    [Fact]
    public void PersistentWorkspace_DeleteWorkspaceRequested_ForwardsRequest()
    {
        // Arrange
        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view);

        int requestCount = 0;
        object? requestSender = null;

        presentation.WorkspaceDeleteRequested +=
            (sender, _) =>
            {
                requestCount++;
                requestSender = sender;
            };

        // Act
        view.View.Raise(
            x => x.DeleteWorkspaceRequested += null,
            EventArgs.Empty);

        // Assert
        Assert.Equal(1, requestCount);

        Assert.Same(
            presentation,
            requestSender);
    }

    /// <summary>
    /// Confirms that a temporary workspace remains in tab mode and does not forward navigation-mode changes to its view.
    /// </summary>
    [Fact]
    public void TemporaryWorkspace_DoesNotChangeNavigationMode()
    {
        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Temporary,
                null,
                null,
                view);

        presentation.SetNavigationMode(
            WorkspacePresentationNavigationMode.Sidebar);

        Assert.Equal(
            WorkspacePresentationNavigationMode.Tabs,
            presentation.NavigationMode);

        view.View.Verify(
            x => x.SetNavigationMode(
                It.IsAny<WorkspacePresentationNavigationMode>()),
            Times.Never);
    }

    /// <summary>
    /// Confirms that a failed child-document open is logged without sensitive details, rethrows the original exception, and removes and disposes the partial presentation.
    /// </summary>
    [Fact]
    public async Task OpenDocumentAsync_WhenPresenterFails_LogsSafeDiagnosticAndRethrows()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        string[] sensitiveMarkers =
        [
            "DOCUMENT-CONTENT-SENTINEL-232",
            "ENCRYPTION-KEY-SENTINEL-232",
            @"C:\Sensitive\Vault\CustomerReport-232.pdf",
            "SEARCH-QUERY-SENTINEL-232",
            "EXCEPTION-DETAIL-SENTINEL-232"
        ];

        var originalException =
            new InvalidOperationException(
                string.Join("|", sensitiveMarkers));

        var logger =
            new RecordingLogger<WorkspacePresentation>();

        var documentView =
            new Mock<IDocumentView>();

        var disposableDocumentView =
            documentView.As<IDisposable>();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        bool detachAttempted = false;

        view.View
            .Setup(x => x.RemoveDocumentPresentation(documentId))
            .Callback(() => detachAttempted = true)
            .Returns(false);

        disposableDocumentView
            .Setup(x => x.Dispose())
            .Callback(() => Assert.True(detachAttempted));

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(
                documentId,
                originalException,
                documentView);

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId, 0))
            .Returns(documentPresentation);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory,
                logger: logger);

        // Act
        InvalidOperationException thrownException =
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => presentation.OpenDocumentAsync(
                    documentId,
                    TestContext.Current.CancellationToken));

        // Assert: preserve the original exception.
        Assert.Same(originalException, thrownException);
        Assert.Empty(presentation.PresentedDocumentIds);

        // Removal is attempted before disposal of the owned view.
        view.View.Verify(
            x => x.RemoveDocumentPresentation(documentId),
            Times.Once);

        disposableDocumentView.Verify(
            x => x.Dispose(),
            Times.Once);

        RecordedLogEntry logEntry =
            Assert.Single(logger.Entries);

        Assert.Equal(LogLevel.Error, logEntry.Level);

        Assert.Contains(
            LogMessages.WorkspacePresentationDocumentOpenSafeFailure,
            logEntry.Message);

        Assert.Contains(
            $"OperationCode={DiagnosticOperationCodes.WorkspacePresentationDocumentOpenFailure}",
            logEntry.Message);

        Assert.Contains(
            $"FailureType={nameof(InvalidOperationException)}",
            logEntry.Message);

        Assert.DoesNotContain("{WorkspaceId}", logEntry.Message);
        Assert.DoesNotContain("{DocumentId}", logEntry.Message);
        Assert.DoesNotContain("{Description}", logEntry.Message);

        Assert.Null(logEntry.Exception);

        Assert.DoesNotContain(workspaceId.ToString(), logEntry.Message);
        Assert.DoesNotContain(documentId.ToString(), logEntry.Message);

        Assert.DoesNotContain("WorkspaceId", logEntry.Properties.Keys);
        Assert.DoesNotContain("DocumentId", logEntry.Properties.Keys);
        Assert.DoesNotContain("Description", logEntry.Properties.Keys);

        foreach (string marker in sensitiveMarkers)
        {
            Assert.DoesNotContain(marker, logEntry.Message);

            foreach (object? value in logEntry.Properties.Values)
            {
                Assert.DoesNotContain(
                    marker,
                    value?.ToString() ?? string.Empty);
            }
        }

        presentation.Dispose();
    }

    /// <summary>
    /// Confirms that a hosting failure detaches the partial document view and disposes its owned presentation without activating it.
    /// </summary>
    [Fact]
    public void OpenDocument_WhenViewAdditionFails_RemovesAndDisposesCreatedPresentation()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        var hostingException =
            new InvalidOperationException(
                "Document hosting failed.");

        var documentView =
            new Mock<IDocumentView>();

        var disposableDocumentView =
            documentView.As<IDisposable>();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        bool detachAttempted = false;

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(
                documentId,
                documentView: documentView);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId, 0))
            .Returns(documentPresentation);

        view.View
            .Setup(x => x.AddDocumentPresentation(
                documentPresentation.DocumentId,
                documentPresentation.FileName,
                documentPresentation.HostedForm))
            .Throws(hostingException);

        view.View
            .Setup(x => x.RemoveDocumentPresentation(documentId))
            .Callback(() => detachAttempted = true)
            .Returns(true);

        disposableDocumentView
            .Setup(x => x.Dispose())
            .Callback(() => Assert.True(detachAttempted));

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory);

        // Act
        InvalidOperationException thrownException =
            Assert.Throws<InvalidOperationException>(
                () => presentation.OpenDocument(documentId));

        // Assert
        Assert.Same(hostingException, thrownException);

        Assert.Empty(presentation.PresentedDocumentIds);
        Assert.Null(presentation.ActiveDocumentId);

        // The workspace view gets an opportunity to detach partial hosting.
        view.View.Verify(
            x => x.RemoveDocumentPresentation(documentId),
            Times.Once);

        // The owner disposes its document view exactly once.
        disposableDocumentView.Verify(
            x => x.Dispose(),
            Times.Once);

        documentPresentationFactory.Verify(
            x => x.Create(
                documentId, 0),
            Times.Once);

        // Failed presentations must not be activated.
        view.View.Verify(
            x => x.ActivateDocumentPresentation(documentId),
            Times.Never);
    }

    /// <summary>
    /// Confirms that opening a document creates its child presentation, adds it to the workspace view, and makes it the active document.
    /// </summary>
    [Fact]
    public void OpenDocument_CreatesAndActivatesDocumentPresentation()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(
                documentId);

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId, 0))
            .Returns(documentPresentation);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                documentPresentationFactory:
                    documentPresentationFactory,
                workspaceId: workspaceId);

        WorkspaceDocumentPresentation result =
            presentation.OpenDocument(documentId);

        Assert.Same(
            documentPresentation,
            result);

        Assert.Contains(
            documentId,
            presentation.PresentedDocumentIds);

        Assert.Equal(
            documentId,
            presentation.ActiveDocumentId);

        view.View.Verify(
            x => x.AddDocumentPresentation(
                documentPresentation.DocumentId,
                documentPresentation.FileName,
                documentPresentation.HostedForm),
            Times.Once);

        view.View.Verify(
            x => x.ActivateDocumentPresentation(
                documentId),
            Times.Once);

        documentPresentationFactory.Verify(
            x => x.Create(
                documentId, 0),
            Times.Once);
    }

    /// <summary>
    /// Confirms that document chrome is configured for the workspace type before the child presentation is hosted.
    /// </summary>
    /// <param name="workspaceType">The workspace type under test.</param>
    /// <param name="expectedChromeVisible">Whether document chrome is expected to be visible.</param>
    [Theory]
    [InlineData(WorkspaceType.Persistent, true)]
    [InlineData(WorkspaceType.Temporary, false)]
    public async Task OpenDocumentAsync_SetsDocumentChromeVisibilityBeforeHosting(
        WorkspaceType workspaceType,
        bool expectedChromeVisible)
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Document document = Document.Create(
            documentId,
            "document.csv",
            "Document",
            "test-sha256",
            $"Data\\{documentId}\\document.csv");

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var documentReader =
            new Mock<IDocumentReader>();

        documentReader
            .Setup(x => x.OpenReadAsync(
                documentId,
                document.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                () => new MemoryStream(
                    "Id,Name\r\n1,Example\r\n"u8.ToArray()));

        var documentView =
            new Mock<IDocumentView>();

        List<string> operationOrder = [];

        documentView
            .Setup(x => x.SetDocumentChromeVisible(
                expectedChromeVisible))
            .Callback(() => operationOrder.Add("Chrome"));

        documentView
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(
                documentId,
                documentView: documentView,
                documentRepository: documentRepository,
                documentReader: documentReader);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId,
                0))
            .Returns(documentPresentation);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        view.View
            .Setup(x => x.AddDocumentPresentation(
                documentPresentation.DocumentId,
                It.IsAny<string?>(),
                documentPresentation.HostedForm))
            .Callback(() => operationOrder.Add("Host"));

        using WorkspacePresentation presentation =
            CreatePresentation(
                workspaceType,
                workspaceType == WorkspaceType.Persistent
                    ? "Workspace"
                    : null,
                null,
                view,
                documentPresentationFactory:
                    documentPresentationFactory,
                documentRepository: documentRepository);

        // Act
        await presentation.OpenDocumentAsync(
            documentId,
            TestContext.Current.CancellationToken);

        // Assert
        documentView.Verify(
            x => x.SetDocumentChromeVisible(
                expectedChromeVisible),
            Times.Once);

        Assert.Equal(
            ["Chrome", "Host"],
            operationOrder);

        view.View.Verify(
            x => x.AddDocumentPresentation(
                documentPresentation.DocumentId,
                documentPresentation.FileName,
                documentPresentation.HostedForm),
            Times.Once);
    }

    /// <summary>
    /// Confirms that opening an already-presented document reuses its existing child presentation instead of creating another one.
    /// </summary>
    [Fact]
    public void OpenDocument_WhenDocumentAlreadyPresented_ReusesExistingPresentation()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(
                documentId);

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId, 0))
            .Returns(documentPresentation);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                documentPresentationFactory:
                    documentPresentationFactory,
                workspaceId: workspaceId);

        WorkspaceDocumentPresentation first =
            presentation.OpenDocument(documentId);

        WorkspaceDocumentPresentation second =
            presentation.OpenDocument(documentId);

        Assert.Same(
            first,
            second);

        Assert.Single(
            presentation.PresentedDocumentIds);

        Assert.Equal(
            documentId,
            presentation.ActiveDocumentId);

        documentPresentationFactory.Verify(
            x => x.Create(
                documentId, 0),
            Times.Once);

        view.View.Verify(
            x => x.AddDocumentPresentation(
                documentPresentation.DocumentId,
                documentPresentation.FileName,
                documentPresentation.HostedForm),
            Times.Exactly(2));

        view.View.Verify(
            x => x.ActivateDocumentPresentation(
                documentId),
            Times.Exactly(2));
    }

    /// <summary>
    /// Confirms that multiple document presentations can remain open and that the active document can be switched between them.
    /// </summary>
    [Fact]
    public void OpenMultipleDocuments_CanSwitchActiveDocument()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation firstPresentation =
            CreateDocumentPresentation(
                firstDocumentId);

        WorkspaceDocumentPresentation secondPresentation =
            CreateDocumentPresentation(
                secondDocumentId);

        documentPresentationFactory
            .Setup(x => x.Create(
                firstDocumentId, 0))
            .Returns(firstPresentation);

        documentPresentationFactory
            .Setup(x => x.Create(
                secondDocumentId, 0))
            .Returns(secondPresentation);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                documentPresentationFactory:
                    documentPresentationFactory,
                workspaceId: workspaceId);

        presentation.OpenDocument(firstDocumentId);
        presentation.OpenDocument(secondDocumentId);

        Assert.Equal(
            secondDocumentId,
            presentation.ActiveDocumentId);

        Assert.Contains(
            firstDocumentId,
            presentation.PresentedDocumentIds);

        Assert.Contains(
            secondDocumentId,
            presentation.PresentedDocumentIds);

        Assert.Equal(
            2,
            presentation.PresentedDocumentIds.Count);

        Assert.True(
            presentation.ActivateDocument(
                firstDocumentId));

        Assert.Equal(
            firstDocumentId,
            presentation.ActiveDocumentId);

        view.View.Verify(
            x => x.ActivateDocumentPresentation(
                firstDocumentId),
            Times.Exactly(2));

        view.View.Verify(
            x => x.ActivateDocumentPresentation(
                secondDocumentId),
            Times.Once);
    }

    /// <summary>
    /// Confirms that closing a document presentation removes it from the open set while retaining the document's workspace membership.
    /// </summary>
    [Fact]
    public async Task CloseDocumentPresentation_RemovesPresentationButKeepsWorkspaceMembership()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(
                documentId);

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId, 0))
            .Returns(documentPresentation);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                documentPresentationFactory:
                    documentPresentationFactory,
                workspaceId: workspaceId);

        await presentation.SetWorkspaceDocumentsAsync([documentId], TestContext.Current.CancellationToken);

        presentation.OpenDocument(documentId);

        Assert.Contains(
            documentId,
            presentation.WorkspaceDocumentIds);

        Assert.Contains(
            documentId,
            presentation.PresentedDocumentIds);

        Assert.True(
            presentation.CloseDocumentPresentation(
                documentId));

        Assert.Contains(
            documentId,
            presentation.WorkspaceDocumentIds);

        Assert.DoesNotContain(
            documentId,
            presentation.PresentedDocumentIds);

        Assert.False(
            presentation.ContainsDocument(
                documentId));

        Assert.Null(
            presentation.ActiveDocumentId);

        view.View.Verify(
            x => x.RemoveDocumentPresentation(
                documentId),
            Times.Once);
    }

    /// <summary>
    /// Confirms that a view-removal failure does not prevent the child presenter from being cleared and its owned view from being disposed.
    /// </summary>
    [Fact]
    public async Task CloseDocumentPresentation_WhenViewRemovalThrows_StillDisposesOwnedPresentation()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        List<string> cleanupOrder = [];

        var viewRemovalException =
            new InvalidOperationException(
                "Workspace view removal failed.");

        var documentView =
            new Mock<IDocumentView>();

        documentView
            .Setup(x => x.ClearPresentation())
            .Callback(() => cleanupOrder.Add("presenter-clear"));

        var disposableDocumentView =
            documentView.As<IDisposable>();

        disposableDocumentView
            .Setup(x => x.Dispose())
            .Callback(() => cleanupOrder.Add("document-view-dispose"));

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        view.View
            .Setup(x => x.RemoveDocumentPresentation(documentId))
            .Callback(() => cleanupOrder.Add("workspace-detach"))
            .Throws(viewRemovalException);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(
                documentId,
                documentView: documentView);

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId, 0))
            .Returns(documentPresentation);

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory);

        await presentation.SetWorkspaceDocumentsAsync(
            [documentId],
            TestContext.Current.CancellationToken);

        presentation.OpenDocument(documentId);

        // Act
        InvalidOperationException thrownException =
            Assert.Throws<InvalidOperationException>(
                () => presentation.CloseDocumentPresentation(documentId));

        // Assert
        Assert.Same(viewRemovalException, thrownException);

        Assert.Empty(presentation.PresentedDocumentIds);
        Assert.Null(presentation.ActiveDocumentId);

        // Detachment was attempted before presenter/view disposal.
        Assert.Equal(
            [
                "workspace-detach",
                "presenter-clear",
                "document-view-dispose"
            ],
            cleanupOrder);

        disposableDocumentView.Verify(
            x => x.Dispose(),
            Times.Once);

        view.View.Verify(
            x => x.RemoveDocumentPresentation(documentId),
            Times.Once);
    }

    /// <summary>
    /// Confirms that a workspace member can be opened again with a new child presentation after its previous presentation is closed.
    /// </summary>
    [Fact]
    public async Task ClosedWorkspaceDocument_CanBePresentedAgain()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation firstPresentation =
            CreateDocumentPresentation(
                documentId);

        WorkspaceDocumentPresentation secondPresentation =
            CreateDocumentPresentation(
                documentId);

        documentPresentationFactory
            .SetupSequence(x => x.Create(
                documentId, 0))
            .Returns(firstPresentation)
            .Returns(secondPresentation);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                documentPresentationFactory:
                    documentPresentationFactory,
                workspaceId: workspaceId);

        await presentation.SetWorkspaceDocumentsAsync([documentId], TestContext.Current.CancellationToken);

        presentation.OpenDocument(documentId);

        Assert.Same(
            firstPresentation,
            presentation.GetDocumentPresentation(
                documentId));

        Assert.True(
            presentation.CloseDocumentPresentation(
                documentId));

        Assert.Contains(
            documentId,
            presentation.WorkspaceDocumentIds);

        Assert.DoesNotContain(
            documentId,
            presentation.PresentedDocumentIds);

        WorkspaceDocumentPresentation reopenedPresentation =
            presentation.OpenDocument(documentId);

        Assert.Same(
            secondPresentation,
            reopenedPresentation);

        Assert.Contains(
            documentId,
            presentation.WorkspaceDocumentIds);

        Assert.Contains(
            documentId,
            presentation.PresentedDocumentIds);

        Assert.Equal(
            documentId,
            presentation.ActiveDocumentId);

        documentPresentationFactory.Verify(
            x => x.Create(
                documentId, 0),
            Times.Exactly(2));

        view.View.Verify(
            x => x.AddDocumentPresentation(
                firstPresentation.DocumentId,
                firstPresentation.FileName,
                firstPresentation.HostedForm),
            Times.Once);

        view.View.Verify(
            x => x.AddDocumentPresentation(
                secondPresentation.DocumentId,
                secondPresentation.FileName,
                secondPresentation.HostedForm),
            Times.Once);

        view.View.Verify(
            x => x.ActivateDocumentPresentation(
                documentId),
            Times.Exactly(2));
    }

    /// <summary>
    /// Confirms that closing the active document presentation activates another document that remains open in the workspace.
    /// </summary>
    [Fact]
    public void CloseDocumentPresentation_WhenMultipleDocumentsArePresented_ActivatesAnotherDocument()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation firstPresentation =
            CreateDocumentPresentation(
                firstDocumentId);

        WorkspaceDocumentPresentation secondPresentation =
            CreateDocumentPresentation(
                secondDocumentId);

        documentPresentationFactory
            .Setup(x => x.Create(
                firstDocumentId, 0))
            .Returns(firstPresentation);

        documentPresentationFactory
            .Setup(x => x.Create(
                secondDocumentId, 0))
            .Returns(secondPresentation);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                documentPresentationFactory:
                    documentPresentationFactory,
                workspaceId: workspaceId);

        presentation.OpenDocument(firstDocumentId);
        presentation.OpenDocument(secondDocumentId);

        Assert.True(
            presentation.CloseDocumentPresentation(
                secondDocumentId));

        Assert.DoesNotContain(
            secondDocumentId,
            presentation.PresentedDocumentIds);

        Assert.Contains(
            firstDocumentId,
            presentation.PresentedDocumentIds);

        Assert.Equal(
            firstDocumentId,
            presentation.ActiveDocumentId);

        view.View.Verify(
            x => x.RemoveDocumentPresentation(
                secondDocumentId),
            Times.Once);

        view.View.Verify(
            x => x.ActivateDocumentPresentation(
                firstDocumentId),
            Times.Exactly(2));
    }

    /// <summary>
    /// Confirms that an activation event for a document outside workspace membership is ignored and does not create a presentation.
    /// </summary>
    [Fact]
    public void DocumentActivated_ForNonMember_DoesNothing()
    {
        Guid documentId = Guid.NewGuid();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                documentPresentationFactory:
                    documentPresentationFactory);

        view.View.Raise(
            x => x.DocumentActivated += null,
            new DocumentActivatedEventArgs(
                documentId));

        Assert.Empty(
            presentation.PresentedDocumentIds);

        Assert.Null(
            presentation.ActiveDocumentId);

        documentPresentationFactory.Verify(
            x => x.Create(
                documentId, 0),
            Times.Never);

        view.View.Verify(
            x => x.AddDocumentPresentation(
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<Form>()),
            Times.Never);
    }

    /// <summary>
    /// Confirms that user activation of a persistent workspace member persists the last-active document and replaces the active registry entry.
    /// </summary>
    [Fact]
    public async Task DocumentActivated_ForPersistentWorkspaceMember_PersistsLastActiveDocument()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Workspace activeWorkspace =
            Workspace.CreatePersistent(workspaceId, "Workspace");

        activeWorkspace.AddDocument(documentId);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        var persistedWorkspace =
            new TaskCompletionSource<Workspace>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(() => activeWorkspace);

        activeWorkspaceRegistry
            .Setup(x => x.Replace(It.IsAny<Workspace>()))
            .Callback<Workspace>(updatedWorkspace =>
            {
                activeWorkspace = updatedWorkspace;
                persistedWorkspace.TrySetResult(updatedWorkspace);
            });

        workspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .Returns((Workspace candidate, CancellationToken _) =>
                Task.FromResult(
                    candidate.WithPersistedRevision(candidate.Revision + 1)));

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(documentId);

        documentPresentationFactory
            .Setup(x => x.Create(documentId, 0))
            .Returns(documentPresentation);

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                workspaceRepository: workspaceRepository,
                activeWorkspaceRegistry: activeWorkspaceRegistry,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory);

        await presentation.SetWorkspaceDocumentsAsync(
            [documentId],
            TestContext.Current.CancellationToken);

        presentation.OpenDocument(documentId);

        // Act
        view.View.Raise(
            x => x.DocumentActivated += null,
            new DocumentActivatedEventArgs(documentId));

        Workspace updatedWorkspace =
            await persistedWorkspace.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            documentId,
            updatedWorkspace.LastActiveDocumentId);

        Assert.Equal(1L, updatedWorkspace.Revision);

        workspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.Is<Workspace>(workspace =>
                    workspace.LastActiveDocumentId == documentId),
                It.IsAny<CancellationToken>()),
            Times.Once);

        activeWorkspaceRegistry.Verify(
            x => x.Replace(It.IsAny<Workspace>()),
            Times.Once);
    }

    /// <summary>
    /// Confirms that programmatic document activation changes presentation state without persisting a last-active selection.
    /// </summary>
    [Fact]
    public void ProgrammaticDocumentActivation_DoesNotPersistLastActiveDocument()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(documentId);

        documentPresentationFactory
            .Setup(x => x.Create(documentId, 0))
            .Returns(documentPresentation);

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                workspaceRepository: workspaceRepository,
                activeWorkspaceRegistry: activeWorkspaceRegistry,
                documentPresentationFactory: documentPresentationFactory);

        // Act
        presentation.OpenDocument(documentId);

        presentation.ActivateDocument(documentId);

        // Assert
        workspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        activeWorkspaceRegistry.Verify(
            x => x.Replace(It.IsAny<Workspace>()),
            Times.Never);
    }

    /// <summary>
    /// Confirms that overlapping activation updates leave the most recent user selection as the persisted last-active document.
    /// </summary>
    [Fact]
    public async Task DocumentActivated_WhenSelectionsOverlap_PersistsLatestSelectionLast()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        Workspace activeWorkspace =
            Workspace.CreatePersistent(workspaceId, "Workspace");

        activeWorkspace.AddDocument(firstDocumentId);
        activeWorkspace.AddDocument(secondDocumentId);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        var firstUpdateStarted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var releaseFirstUpdate =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var secondUpdateReplaced =
            new TaskCompletionSource<Workspace>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        int updateCount = 0;

        async Task<Workspace> WaitForFirstUpdateAsync(
            Workspace candidate,
            CancellationToken cancellationToken)
        {
            firstUpdateStarted.TrySetResult(true);

            // Keep the first persistence result pending while the second selection is saved.
            await releaseFirstUpdate.Task.WaitAsync(
                cancellationToken);

            return candidate.WithPersistedRevision(
                candidate.Revision + 1);
        }

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(() => activeWorkspace);

        activeWorkspaceRegistry
            .Setup(x => x.Replace(It.IsAny<Workspace>()))
            .Callback<Workspace>(updatedWorkspace =>
            {
                activeWorkspace = updatedWorkspace;

                if (updatedWorkspace.LastActiveDocumentId == secondDocumentId)
                {
                    secondUpdateReplaced.TrySetResult(updatedWorkspace);
                }
            });

        workspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .Returns((Workspace candidate, CancellationToken cancellationToken) =>
                Interlocked.Increment(ref updateCount) == 1
                    ? WaitForFirstUpdateAsync(candidate, cancellationToken)
                    : Task.FromResult(
                        candidate.WithPersistedRevision(
                            candidate.Revision + 1)));

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation firstPresentation =
            CreateDocumentPresentation(firstDocumentId);

        WorkspaceDocumentPresentation secondPresentation =
            CreateDocumentPresentation(secondDocumentId);

        documentPresentationFactory
            .Setup(x => x.Create(firstDocumentId, 0))
            .Returns(firstPresentation);

        documentPresentationFactory
            .Setup(x => x.Create(secondDocumentId, 0))
            .Returns(secondPresentation);

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                workspaceRepository: workspaceRepository,
                activeWorkspaceRegistry: activeWorkspaceRegistry,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory);

        await presentation.SetWorkspaceDocumentsAsync(
            [firstDocumentId, secondDocumentId],
            TestContext.Current.CancellationToken);

        presentation.OpenDocument(firstDocumentId);
        presentation.OpenDocument(secondDocumentId);

        // Act
        view.View.Raise(
            x => x.DocumentActivated += null,
            new DocumentActivatedEventArgs(firstDocumentId));

        await firstUpdateStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        view.View.Raise(
            x => x.DocumentActivated += null,
            new DocumentActivatedEventArgs(secondDocumentId));

        releaseFirstUpdate.TrySetResult(true);

        Workspace finalWorkspace =
            await secondUpdateReplaced.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            secondDocumentId,
            finalWorkspace.LastActiveDocumentId);

        Assert.Equal(
            secondDocumentId,
            activeWorkspace.LastActiveDocumentId);

        Assert.Equal(
            2,
            updateCount);
    }

    /// <summary>
    /// Confirms that removing a selected document removes its workspace membership and open presentation, persists the revised workspace, and updates the active workspace registry.
    /// </summary>
    [Fact]
    public async Task RemoveDocuments_Successfully_RemovesMembershipAndPresentation()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace");

        workspace.AddDocument(
            documentId);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        dialogService
            .Setup(x => x.ShowDocumentRemoval(
                It.IsAny<IReadOnlyList<ListDocumentResult>>()))
            .Returns(
                new WorkspaceDocumentSelectionResult(
                    [documentId]));

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        ConfigureSuccessfulWorkspaceUpdate(workspaceRepository);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(
                documentId);

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId, 0))
            .Returns(documentPresentation);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId,
                documentPresentationFactory);

        await presentation.SetWorkspaceDocumentsAsync([documentId], TestContext.Current.CancellationToken);

        presentation.OpenDocument(
            documentId);

        TaskCompletionSource<bool> updateCompleted =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        presentation.WorkspaceDocumentsUpdated +=
            (_, _) => updateCompleted.TrySetResult(true);

        // Act
        view.View.Raise(
            x => x.RemoveDocumentsRequested += null,
            EventArgs.Empty);

        await updateCompleted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        // Assert
        Assert.DoesNotContain(
            documentId,
            presentation.WorkspaceDocumentIds);

        Assert.DoesNotContain(
            documentId,
            presentation.PresentedDocumentIds);

        Assert.False(
            presentation.ContainsDocument(
                documentId));

        workspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.Is<Workspace>(
                    updatedWorkspace =>
                        !updatedWorkspace.Memberships.Any(
                            membership =>
                                membership.DocumentId == documentId)),
                It.IsAny<CancellationToken>()),
            Times.Once);

        activeWorkspaceRegistry.Verify(
            x => x.Replace(
                It.Is<Workspace>(
                    updatedWorkspace =>
                        !updatedWorkspace.Memberships.Any(
                            membership =>
                                membership.DocumentId == documentId))),
            Times.Once);

        view.View.Verify(
            x => x.RemoveDocumentPresentation(
                documentId),
            Times.Once);
    }

    /// <summary>
    /// Confirms that removing a document through its child presenter deletes the document and storage, updates workspace membership, raises removal and update notifications, and requests workspace closure only for a temporary workspace.
    /// </summary>
    /// <param name="workspaceType">The workspace type under test.</param>
    /// <param name="expectedWorkspaceCloseRequest">
    /// Whether removal should request that the temporary workspace close.
    /// </param>
    [Theory]
    [InlineData(WorkspaceType.Persistent, false)]
    [InlineData(WorkspaceType.Temporary, true)]
    public async Task RemovingDocumentThroughChildPresenter_UpdatesWorkspaceAndClosesOnlyTemporaryWorkspace(
        WorkspaceType workspaceType,
        bool expectedWorkspaceCloseRequest)
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Document document = Document.Create(
            documentId,
            "document.csv",
            "document",
            "test-sha256",
            $"Data\\{documentId}\\document.csv");

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        documentRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([document]);

        documentRepository
            .Setup(x => x.DeleteAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var storageService =
            new Mock<IStorageService>();

        storageService
            .Setup(x => x.DeleteAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var documentView =
            new Mock<IDocumentView>();

        documentView
            .Setup(x => x.ConfirmRemoval(
                document.FileName,
                It.IsAny<long>()))
            .Returns(true);

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(
                documentId,
                documentView: documentView,
                documentRepository: documentRepository,
                storageService: storageService);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId,
                0))
            .Returns(documentPresentation);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        using WorkspacePresentation presentation =
            CreatePresentation(
                workspaceType,
                workspaceType == WorkspaceType.Persistent ? "Workspace" : null,
                null,
                view,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory,
                documentRepository: documentRepository);

        await presentation.SetWorkspaceDocumentsAsync(
            [documentId],
            TestContext.Current.CancellationToken);

        WorkspaceDocumentPresentation openedPresentation =
            presentation.OpenDocument(documentId);

        var documentStream =
            new MemoryStream(
                "Id,Name\r\n1,Alice\r\n"u8.ToArray());

        await openedPresentation.Presenter.OpenAsync(
            documentId,
            documentStream,
            document.FileName,
            TestContext.Current.CancellationToken);

        TaskCompletionSource<bool> workspaceDocumentsUpdated =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        List<Guid> removedDocumentIds = [];
        int workspaceDocumentsUpdatedCount = 0;
        int workspaceCloseRequestedCount = 0;

        presentation.DocumentRemoved +=
            (_, args) => removedDocumentIds.Add(args.DocumentId);

        presentation.WorkspaceDocumentsUpdated +=
            (_, _) =>
            {
                workspaceDocumentsUpdatedCount++;
                workspaceDocumentsUpdated.TrySetResult(true);
            };

        presentation.WorkspaceCloseRequested +=
            (_, _) => workspaceCloseRequestedCount++;

        // Act
        documentView.Raise(
            x => x.RemoveDocumentRequested += null,
            EventArgs.Empty);

        await workspaceDocumentsUpdated.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            documentId,
            Assert.Single(removedDocumentIds));

        Assert.Equal(
            1,
            workspaceDocumentsUpdatedCount);

        Assert.False(
            presentation.IsWorkspaceDocument(documentId));

        Assert.DoesNotContain(
            documentId,
            presentation.WorkspaceDocumentIds);

        Assert.Empty(
            presentation.PresentedDocumentIds);

        Assert.False(
            presentation.ContainsDocument(documentId));

        Assert.Null(
            presentation.GetDocumentPresentation(documentId));

        Assert.Null(
            presentation.ActiveDocumentId);

        Assert.False(
            documentStream.CanRead);

        Assert.Equal(
            expectedWorkspaceCloseRequest ? 1 : 0,
            workspaceCloseRequestedCount);

        view.View.Verify(
            x => x.RemoveDocumentPresentation(documentId),
            Times.Once);

        documentView.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        storageService.Verify(
            x => x.DeleteAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        documentRepository.Verify(
            x => x.DeleteAsync(
                documentId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        documentPresentationFactory.Verify(
            x => x.Create(
                documentId,
                0),
            Times.Once);
    }

    /// <summary>
    /// Confirms that a temporary workspace forwards its removal request to the active document presenter without closing or removing an inactive document presentation.
    /// </summary>
    [Fact]
    public async Task RemoveDocumentRequested_ForTemporaryWorkspace_DelegatesToActiveDocumentPresentation()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid inactiveDocumentId = Guid.NewGuid();
        Guid activeDocumentId = Guid.NewGuid();

        Document inactiveDocument = Document.Create(
            inactiveDocumentId,
            "inactive.csv",
            "Inactive document",
            "inactive-sha256",
            $"Data\\{inactiveDocumentId}\\inactive.csv");

        Document activeDocument = Document.Create(
            activeDocumentId,
            "active.csv",
            "Active document",
            "active-sha256",
            $"Data\\{activeDocumentId}\\active.csv");

        var documentRepository = new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetAllAsync(It.IsAny<CancellationToken>()))
            .ReturnsAsync([inactiveDocument, activeDocument]);

        documentRepository
            .Setup(x => x.GetByIdAsync(
                inactiveDocumentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(inactiveDocument);

        documentRepository
            .Setup(x => x.GetByIdAsync(
                activeDocumentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(activeDocument);

        documentRepository
            .Setup(x => x.DeleteAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var storageService = new Mock<IStorageService>();

        storageService
            .Setup(x => x.DeleteAsync(
                It.IsAny<Guid>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var inactiveDocumentView = new Mock<IDocumentView>();
        var activeDocumentView = new Mock<IDocumentView>();

        inactiveDocumentView
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        activeDocumentView
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        inactiveDocumentView
            .Setup(x => x.ConfirmRemoval(
                inactiveDocument.FileName,
                It.IsAny<long>()))
            .Returns(true);

        activeDocumentView
            .Setup(x => x.ConfirmRemoval(
                activeDocument.FileName,
                It.IsAny<long>()))
            .Returns(true);

        WorkspaceDocumentPresentation inactivePresentation =
            CreateDocumentPresentation(
                inactiveDocumentId,
                documentView: inactiveDocumentView,
                documentRepository: documentRepository,
                storageService: storageService);

        WorkspaceDocumentPresentation activePresentation =
            CreateDocumentPresentation(
                activeDocumentId,
                documentView: activeDocumentView,
                documentRepository: documentRepository,
                storageService: storageService);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(inactiveDocumentId, 0))
            .Returns(inactivePresentation);

        documentPresentationFactory
            .Setup(x => x.Create(activeDocumentId, 0))
            .Returns(activePresentation);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Temporary,
                null,
                null,
                view,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory,
                documentRepository: documentRepository);

        await presentation.SetWorkspaceDocumentsAsync(
            [inactiveDocumentId, activeDocumentId],
            TestContext.Current.CancellationToken);

        WorkspaceDocumentPresentation openedInactivePresentation =
            presentation.OpenDocument(inactiveDocumentId);

        WorkspaceDocumentPresentation openedActivePresentation =
            presentation.OpenDocument(activeDocumentId);

        var inactiveDocumentStream =
            new MemoryStream("Id,Name\r\n1,Inactive\r\n"u8.ToArray());

        var activeDocumentStream =
            new MemoryStream("Id,Name\r\n2,Active\r\n"u8.ToArray());

        await openedInactivePresentation.Presenter.OpenAsync(
            inactiveDocumentId,
            inactiveDocumentStream,
            inactiveDocument.FileName,
            TestContext.Current.CancellationToken);

        await openedActivePresentation.Presenter.OpenAsync(
            activeDocumentId,
            activeDocumentStream,
            activeDocument.FileName,
            TestContext.Current.CancellationToken);

        Assert.Equal(activeDocumentId, presentation.ActiveDocumentId);

        TaskCompletionSource<bool> workspaceDocumentsUpdated =
            new(TaskCreationOptions.RunContinuationsAsynchronously);

        int workspaceDocumentsUpdatedCount = 0;

        presentation.WorkspaceDocumentsUpdated +=
            (_, _) =>
            {
                workspaceDocumentsUpdatedCount++;
                workspaceDocumentsUpdated.TrySetResult(true);
            };

        // Act: invoke the workspace-level temporary "Remove Document" action.
        view.View.Raise(
            x => x.RemoveDocumentRequested += null,
            EventArgs.Empty);

        await workspaceDocumentsUpdated.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert: only the active child presenter handled the request.
        activeDocumentView.Verify(
            x => x.ConfirmRemoval(
                activeDocument.FileName,
                It.IsAny<long>()),
            Times.Once);

        inactiveDocumentView.Verify(
            x => x.ConfirmRemoval(
                inactiveDocument.FileName,
                It.IsAny<long>()),
            Times.Never);

        documentRepository.Verify(
            x => x.DeleteAsync(
                activeDocumentId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        documentRepository.Verify(
            x => x.DeleteAsync(
                inactiveDocumentId,
                It.IsAny<CancellationToken>()),
            Times.Never);

        storageService.Verify(
            x => x.DeleteAsync(
                activeDocumentId,
                It.IsAny<CancellationToken>()),
            Times.Once);

        storageService.Verify(
            x => x.DeleteAsync(
                inactiveDocumentId,
                It.IsAny<CancellationToken>()),
            Times.Never);

        Assert.DoesNotContain(
            activeDocumentId,
            presentation.WorkspaceDocumentIds);

        Assert.Contains(
            inactiveDocumentId,
            presentation.WorkspaceDocumentIds);

        Assert.DoesNotContain(
            activeDocumentId,
            presentation.PresentedDocumentIds);

        Assert.Contains(
            inactiveDocumentId,
            presentation.PresentedDocumentIds);

        Assert.Equal(
            inactiveDocumentId,
            presentation.ActiveDocumentId);

        Assert.Equal(1, workspaceDocumentsUpdatedCount);

        Assert.False(activeDocumentStream.CanRead);
        Assert.True(inactiveDocumentStream.CanRead);

        view.View.Verify(
            x => x.RemoveDocumentPresentation(activeDocumentId),
            Times.Once);
    }

    /// <summary>
    /// Confirms that a close-document request from a temporary workspace view raises the workspace-close notification.
    /// </summary>
    [Fact]
    public void TemporaryWorkspace_CloseDocumentRequested_RaisesWorkspaceCloseRequested()
    {
        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Temporary,
                "Document.txt",
                null,
                view);

        int closeRequestedCount = 0;

        presentation.WorkspaceCloseRequested +=
            (_, _) => closeRequestedCount++;

        view.View.Raise(
            x => x.CloseDocumentRequested += null,
            EventArgs.Empty);

        Assert.Equal(
            1,
            closeRequestedCount);
    }

    /// <summary>
    /// Confirms that a temporary workspace is identified as temporary, configures its temporary-document presentation, and does not set persistent workspace identity.
    /// </summary>
    [Fact]
    public void TemporaryWorkspace_UsesTemporaryPresentation()
    {
        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Temporary,
                null,
                null,
                view);

        Assert.True(
            presentation.IsTemporary);

        view.View.Verify(
            x => x.SetTemporaryDocumentPresentation(
                It.IsAny<string>()),
            Times.Once);

        view.View.Verify(
            x => x.SetWorkspaceIdentity(
                It.IsAny<string>(),
                It.IsAny<string?>()),
            Times.Never);
    }

    /// <summary>
    /// Confirms that a lifetime cancellation callback failure is propagated without preventing retained workspace state from being cleared, the view from being disposed, or repeated disposal from remaining safe.
    /// </summary>
    [Fact]
    public void Dispose_WhenLifetimeCancellationCallbackThrows_StillCompletesWorkspaceCleanup()
    {
        // Arrange
        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Sensitive workspace name",
                "Sensitive workspace description",
                view);

        CancellationTokenSource lifetimeCancellationTokenSource =
            GetLifetimeCancellationTokenSource(presentation);

        using CancellationTokenRegistration registration =
            lifetimeCancellationTokenSource.Token.Register(
                static () => throw new InvalidOperationException(
                    "Lifetime cancellation callback failed."));

        // Act
        AggregateException exception =
            Assert.Throws<AggregateException>(
                () => presentation.Dispose());

        // Assert: cancellation failure is preserved.
        Assert.IsType<InvalidOperationException>(
            Assert.Single(exception.InnerExceptions));

        // Retained workspace state must still be cleared.
        Assert.Null(presentation.WorkspaceName);
        Assert.Null(presentation.WorkspaceDescription);
        Assert.Null(presentation.ActiveDocumentId);
        Assert.Empty(presentation.WorkspaceDocumentIds);
        Assert.Empty(presentation.PresentedDocumentIds);

        // Both workspace-view cleanup operations must still run.
        view.View.Verify(
            workspaceView => workspaceView.ClearPresentation(),
            Times.Once);

        view.View.Verify(
            workspaceView => workspaceView.Dispose(),
            Times.Once);

        // A repeated Dispose must remain idempotent, even after the
        // first Dispose propagated the cancellation callback failure.
        presentation.Dispose();

        view.View.Verify(
            workspaceView => workspaceView.ClearPresentation(),
            Times.Once);

        view.View.Verify(
            workspaceView => workspaceView.Dispose(),
            Times.Once);
    }

    /// <summary>
    /// Confirms that a lifetime cancellation callback failure during session revocation does not prevent workspace cleanup from being posted to the UI thread and completed.
    /// </summary>
    [Fact]
    public void SessionRevocation_WhenLifetimeCancellationCallbackThrows_StillSchedulesWorkspaceCleanup()
    {
        // Arrange
        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        Action? scheduledCleanup = null;

        view.View
            .Setup(workspaceView => workspaceView.PostToUi(
                It.IsAny<Action>()))
            .Callback<Action>(action => scheduledCleanup = action);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Sensitive workspace name",
                "Sensitive workspace description",
                view,
                applicationSecuritySession: securitySession.Object);

        CancellationTokenSource lifetimeCancellationTokenSource =
            GetLifetimeCancellationTokenSource(presentation);

        using CancellationTokenRegistration registration =
            lifetimeCancellationTokenSource.Token.Register(
                static () => throw new InvalidOperationException(
                    "Lifetime cancellation callback failed."));

        // Act: revoke the presentation's owning security-session revision.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            session => session.StateChanged += null,
            currentSnapshot);

        // Cancellation failure must not prevent posting cleanup.
        Assert.NotNull(scheduledCleanup);

        // Execute the cleanup action as if it were dispatched to the UI thread.
        scheduledCleanup();

        // Assert
        Assert.Null(presentation.WorkspaceName);
        Assert.Null(presentation.WorkspaceDescription);
        Assert.Null(presentation.ActiveDocumentId);

        Assert.Empty(presentation.WorkspaceDocumentIds);
        Assert.Empty(presentation.PresentedDocumentIds);

        view.View.Verify(
            workspaceView => workspaceView.PostToUi(
                It.IsAny<Action>()),
            Times.Once);

        view.View.Verify(
            workspaceView => workspaceView.ClearPresentation(),
            Times.Once);

        view.View.Verify(
            workspaceView => workspaceView.Dispose(),
            Times.Once);
    }

    /// <summary>
    /// Confirms that disposal removes the workspace-view and application security-session event subscriptions established by the presentation.
    /// </summary>
    [Fact]
    public void Dispose_UnsubscribesFromWorkspaceViewAndApplicationSecuritySessionEvents()
    {
        // Arrange
        var securitySession =
            new Mock<IApplicationSecuritySession>();

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    0));

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                applicationSecuritySession: securitySession.Object);

        // Act
        presentation.Dispose();

        // Assert: every workspace-view subscription is added and removed once.
        view.View.VerifyAdd(
            x => x.DocumentActivated +=
                It.IsAny<EventHandler<DocumentActivatedEventArgs>>(),
            Times.Once);

        view.View.VerifyRemove(
            x => x.DocumentActivated -=
                It.IsAny<EventHandler<DocumentActivatedEventArgs>>(),
            Times.Once);

        view.View.VerifyAdd(
            x => x.NavigationModeChanged +=
                It.IsAny<EventHandler<NavigationModeChangedEventArgs>>(),
            Times.Once);

        view.View.VerifyRemove(
            x => x.NavigationModeChanged -=
                It.IsAny<EventHandler<NavigationModeChangedEventArgs>>(),
            Times.Once);

        view.View.VerifyAdd(
            x => x.AddDocumentsRequested +=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyRemove(
            x => x.AddDocumentsRequested -=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyAdd(
            x => x.RemoveDocumentsRequested +=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyRemove(
            x => x.RemoveDocumentsRequested -=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyAdd(
            x => x.RemoveDocumentRequested +=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyRemove(
            x => x.RemoveDocumentRequested -=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyAdd(
            x => x.UpdateWorkspaceDetailsRequested +=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyRemove(
            x => x.UpdateWorkspaceDetailsRequested -=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyAdd(
            x => x.SaveAsWorkspaceRequested +=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyRemove(
            x => x.SaveAsWorkspaceRequested -=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyAdd(
            x => x.DocumentInformationRequested +=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyRemove(
            x => x.DocumentInformationRequested -=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyAdd(
            x => x.DeleteWorkspaceRequested +=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyRemove(
            x => x.DeleteWorkspaceRequested -=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyAdd(
            x => x.CloseWorkspaceRequested +=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyRemove(
            x => x.CloseWorkspaceRequested -=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyAdd(
            x => x.CloseDocumentRequested +=
                It.IsAny<EventHandler>(),
            Times.Once);

        view.View.VerifyRemove(
            x => x.CloseDocumentRequested -=
                It.IsAny<EventHandler>(),
            Times.Once);

        // The application security-session subscription must also be removed.
        securitySession.VerifyAdd(
            x => x.StateChanged +=
                It.IsAny<Action<ApplicationSecuritySessionSnapshot>>(),
            Times.Once);

        securitySession.VerifyRemove(
            x => x.StateChanged -=
                It.IsAny<Action<ApplicationSecuritySessionSnapshot>>(),
            Times.Once);

        // A later lock notification must not call back into the disposed
        // workspace presentation or schedule further UI cleanup.
        securitySession.Raise(
            x => x.StateChanged += null,
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1));

        view.View.Verify(
            x => x.PostToUi(It.IsAny<Action>()),
            Times.Never);

        view.View.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        view.View.Verify(
            x => x.Dispose(),
            Times.Once);
    }

    /// <summary>
    /// Confirms that disposal clears retained workspace and document state, disposes the workspace view, and prevents retained child presentations from remaining usable.
    /// </summary>
    [Fact]
    public async Task Dispose_ClearsRetainedWorkspaceStateAndDisposesView()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(
                documentId);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId, 0))
            .Returns(documentPresentation);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Sensitive workspace name",
                "Sensitive workspace description",
                view,
                workspaceId: workspaceId,
                documentPresentationFactory:
                    documentPresentationFactory);

        // Arrange: retain workspace membership and an opened document presentation.
        await presentation.SetWorkspaceDocumentsAsync(
            [documentId],
            TestContext.Current.CancellationToken);

        WorkspaceDocumentPresentation openedPresentation =
            presentation.OpenDocument(documentId);

        Assert.Contains(
            documentId,
            presentation.WorkspaceDocumentIds);

        Assert.Contains(
            documentId,
            presentation.PresentedDocumentIds);

        // Act: dispose the workspace presentation.
        presentation.Dispose();
        presentation.Dispose();

        // Assert: sensitive workspace metadata and retained state are cleared.
        Assert.Null(presentation.WorkspaceName);
        Assert.Null(presentation.WorkspaceDescription);
        Assert.Null(presentation.ActiveDocumentId);

        Assert.Empty(presentation.WorkspaceDocumentIds);
        Assert.Empty(presentation.PresentedDocumentIds);

        await Assert.ThrowsAsync<ObjectDisposedException>(
            () => openedPresentation.Presenter.OpenAsync(
                documentId,
                TestContext.Current.CancellationToken));

        view.View.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        view.View.Verify(
            x => x.Dispose(),
            Times.Once);
    }

    /// <summary>
    /// Confirms that a child document-view disposal failure does not prevent cleanup of remaining presentations or clearing and disposing the workspace view.
    /// </summary>
    [Fact]
    public async Task Dispose_WhenDocumentViewDisposalThrows_StillDisposesRemainingPresentationsAndClearsWorkspace()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();
        List<string> cleanupOrder = [];

        var firstDocumentView =
            new Mock<IDocumentView>();

        var firstDisposableView =
            firstDocumentView.As<IDisposable>();

        firstDisposableView
            .Setup(x => x.Dispose())
            .Callback(() =>
                cleanupOrder.Add("first-document-view-dispose"))
            .Throws(new InvalidOperationException(
                "First document view disposal failed."));

        var secondDocumentView =
            new Mock<IDocumentView>();

        var secondDisposableView =
            secondDocumentView.As<IDisposable>();

        secondDisposableView
            .Setup(x => x.Dispose())
            .Callback(() =>
                cleanupOrder.Add("second-document-view-dispose"));

        WorkspaceDocumentPresentation firstDocumentPresentation =
            CreateDocumentPresentation(
                firstDocumentId,
                documentView: firstDocumentView);

        WorkspaceDocumentPresentation secondDocumentPresentation =
            CreateDocumentPresentation(
                secondDocumentId,
                documentView: secondDocumentView);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(
                firstDocumentId, 0))
            .Returns(firstDocumentPresentation);

        documentPresentationFactory
            .Setup(x => x.Create(
                secondDocumentId, 0))
            .Returns(secondDocumentPresentation);

        WorkspacePresentationViewHarness workspaceView =
            CreateViewHarness();

        workspaceView.View
            .Setup(x => x.ClearPresentation())
            .Callback(() => cleanupOrder.Add("workspace-clear"));

        var disposableWorkspaceView =
            workspaceView.View.As<IDisposable>();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Sensitive workspace name",
                "Sensitive workspace description",
                workspaceView,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory);

        await presentation.SetWorkspaceDocumentsAsync(
            [firstDocumentId, secondDocumentId],
            TestContext.Current.CancellationToken);

        presentation.OpenDocument(firstDocumentId);
        presentation.OpenDocument(secondDocumentId);

        // The first document view throws during disposal.
        Assert.Throws<InvalidOperationException>(
            () => presentation.Dispose());

        // Remaining document presentation must still be disposed.
        secondDisposableView.Verify(
            x => x.Dispose(),
            Times.Once);

        // Workspace-level cleanup must still run.
        workspaceView.View.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        disposableWorkspaceView.Verify(
            x => x.Dispose(),
            Times.Once);

        // Retained workspace and document state must be cleared.
        Assert.Null(presentation.WorkspaceName);
        Assert.Null(presentation.WorkspaceDescription);
        Assert.Null(presentation.ActiveDocumentId);

        Assert.Empty(presentation.WorkspaceDocumentIds);
        Assert.Empty(presentation.PresentedDocumentIds);

        int workspaceClearIndex =
            cleanupOrder.IndexOf("workspace-clear");

        int firstDocumentDisposeIndex =
            cleanupOrder.IndexOf("first-document-view-dispose");

        int secondDocumentDisposeIndex =
            cleanupOrder.IndexOf("second-document-view-dispose");

        Assert.True(workspaceClearIndex >= 0);
        Assert.True(firstDocumentDisposeIndex > workspaceClearIndex);
        Assert.True(secondDocumentDisposeIndex > firstDocumentDisposeIndex);
    }

    /// <summary>
    /// Confirms that cancelling the save-as-workspace dialog leaves the temporary workspace unchanged.
    /// </summary>
    [Fact]
    public void SaveAsWorkspace_Cancelled_DoesNotChangeTemporaryWorkspace()
    {
        Guid workspaceId = Guid.NewGuid();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        dialogService
            .Setup(x => x.ShowWorkspaceDetails(
                It.IsAny<string>(),
                It.IsAny<string?>(),
                "Save as Workspace"))
            .Returns((WorkspaceDetailsDialogResult?)null);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Temporary,
                null,
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId);

        view.View.Raise(
            x => x.SaveAsWorkspaceRequested += null,
            EventArgs.Empty);

        Assert.True(
            presentation.IsTemporary);

        Assert.Null(
            presentation.WorkspaceName);

        Assert.Null(
            presentation.WorkspaceDescription);

        dialogService.Verify(
            x => x.ShowWorkspaceDetails(
                string.Empty,
                null,
                "Save as Workspace"),
            Times.Once);
    }

    /// <summary>
    /// Confirms that saving a temporary workspace as persistent updates its identity and restores document chrome for every open child presentation before publishing the completed details update.
    /// </summary>
    [Fact]
    public async Task SaveAsWorkspace_Success_RestoresDocumentChromeForAllOpenPresentations()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        Document firstDocument = Document.Create(
            firstDocumentId,
            "first.csv",
            "First document",
            "first-sha256",
            $"Data\\{firstDocumentId}\\first.csv");

        Document secondDocument = Document.Create(
            secondDocumentId,
            "second.csv",
            "Second document",
            "second-sha256",
            $"Data\\{secondDocumentId}\\second.csv");

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetByIdAsync(
                firstDocumentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(firstDocument);

        documentRepository
            .Setup(x => x.GetByIdAsync(
                secondDocumentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(secondDocument);

        var documentReader =
            new Mock<IDocumentReader>();

        documentReader
            .Setup(x => x.OpenReadAsync(
                firstDocumentId,
                firstDocument.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                () => new MemoryStream(
                    "Id,Name\r\n1,First\r\n"u8.ToArray()));

        documentReader
            .Setup(x => x.OpenReadAsync(
                secondDocumentId,
                secondDocument.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                () => new MemoryStream(
                    "Id,Name\r\n2,Second\r\n"u8.ToArray()));

        var firstDocumentView =
            new Mock<IDocumentView>();

        firstDocumentView
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                firstDocument.FileName,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var secondDocumentView =
            new Mock<IDocumentView>();

        secondDocumentView
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                secondDocument.FileName,
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        List<string> transitionOrder = [];

        firstDocumentView
            .Setup(x => x.SetDocumentChromeVisible(true))
            .Callback(() => transitionOrder.Add("FirstDocumentChrome"));

        secondDocumentView
            .Setup(x => x.SetDocumentChromeVisible(true))
            .Callback(() => transitionOrder.Add("SecondDocumentChrome"));

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspaceDocumentPresentation firstPresentation =
            CreateDocumentPresentation(
                firstDocumentId,
                documentView: firstDocumentView,
                documentRepository: documentRepository,
                documentReader: documentReader);

        WorkspaceDocumentPresentation secondPresentation =
            CreateDocumentPresentation(
                secondDocumentId,
                documentView: secondDocumentView,
                documentRepository: documentRepository,
                documentReader: documentReader);

        documentPresentationFactory
            .Setup(x => x.Create(firstDocumentId, 0))
            .Returns(firstPresentation);

        documentPresentationFactory
            .Setup(x => x.Create(secondDocumentId, 0))
            .Returns(secondPresentation);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(x => x.AddAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        Workspace temporaryWorkspace =
            Workspace.CreateTemporary(workspaceId);

        temporaryWorkspace.AddDocument(firstDocumentId);
        temporaryWorkspace.AddDocument(secondDocumentId);

        Workspace? persistedWorkspace = null;

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(temporaryWorkspace);

        activeWorkspaceRegistry
            .Setup(x => x.Replace(It.IsAny<Workspace>()))
            .Callback<Workspace>(
                workspace => persistedWorkspace = workspace);

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        dialogService
            .Setup(x => x.ShowWorkspaceDetails(
                string.Empty,
                null,
                UiMessages.SaveAsWorkspace,
                0))
            .Returns(
                new WorkspaceDetailsDialogResult(
                    "Saved Workspace",
                    "Saved description"));

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        view.View
            .Setup(x => x.SetWorkspaceIdentity(
                "Saved Workspace",
                "Saved description"))
            .Callback(
                () => transitionOrder.Add("WorkspaceIdentity"));

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Temporary,
                null,
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId,
                documentPresentationFactory,
                documentRepository: documentRepository);

        var workspaceDetailsUpdated =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        presentation.WorkspaceDetailsUpdated +=
            (_, _) =>
            {
                transitionOrder.Add("WorkspaceDetailsUpdated");
                workspaceDetailsUpdated.TrySetResult();
            };

        // Act: open both documents while the workspace is temporary.
        await presentation.OpenDocumentAsync(
            firstDocumentId,
            TestContext.Current.CancellationToken);

        await presentation.OpenDocumentAsync(
            secondDocumentId,
            TestContext.Current.CancellationToken);

        // Request conversion to a persistent workspace.
        view.View.Raise(
            x => x.SaveAsWorkspaceRequested += null,
            EventArgs.Empty);

        await workspaceDetailsUpdated.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert: each child was initially configured for temporary mode.
        firstDocumentView.Verify(
            x => x.SetDocumentChromeVisible(false),
            Times.Once);

        secondDocumentView.Verify(
            x => x.SetDocumentChromeVisible(false),
            Times.Once);

        // Assert: conversion restored chrome on every already-open child.
        firstDocumentView.Verify(
            x => x.SetDocumentChromeVisible(true),
            Times.Once);

        secondDocumentView.Verify(
            x => x.SetDocumentChromeVisible(true),
            Times.Once);

        Assert.False(presentation.IsTemporary);
        Assert.Equal("Saved Workspace", presentation.WorkspaceName);
        Assert.Equal("Saved description", presentation.WorkspaceDescription);

        Assert.NotNull(persistedWorkspace);
        Assert.Equal(
            WorkspaceType.Persistent,
            persistedWorkspace!.TypeOfWorkspace);

        // The outer workspace identity is applied before child chrome is
        // restored, and the details update is published after both.
        int workspaceIdentityIndex =
            transitionOrder.IndexOf("WorkspaceIdentity");

        int firstChromeIndex =
            transitionOrder.IndexOf("FirstDocumentChrome");

        int secondChromeIndex =
            transitionOrder.IndexOf("SecondDocumentChrome");

        int detailsUpdatedIndex =
            transitionOrder.IndexOf("WorkspaceDetailsUpdated");

        Assert.True(workspaceIdentityIndex >= 0);
        Assert.True(firstChromeIndex > workspaceIdentityIndex);
        Assert.True(secondChromeIndex > workspaceIdentityIndex);
        Assert.True(detailsUpdatedIndex > firstChromeIndex);
        Assert.True(detailsUpdatedIndex > secondChromeIndex);

        workspaceRepository.Verify(
            x => x.AddAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Once);

        activeWorkspaceRegistry.Verify(
            x => x.Replace(It.IsAny<Workspace>()),
            Times.Once);
    }

    /// <summary>
    /// Confirms that cancelling the workspace-details dialog leaves the workspace name and description unchanged.
    /// </summary>
    [Fact]
    public void UpdateWorkspaceDetails_Cancelled_DoesNotChangeIdentity()
    {
        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        dialogService
            .Setup(x => x.ShowWorkspaceDetails(
                "Workspace",
                "Description",
                "Update Workspace Details"))
            .Returns((WorkspaceDetailsDialogResult?)null);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                "Description",
                view,
                dialogService);

        view.View.Raise(
            x => x.UpdateWorkspaceDetailsRequested += null,
            EventArgs.Empty);

        Assert.Equal(
            "Workspace",
            presentation.WorkspaceName);

        Assert.Equal(
            "Description",
            presentation.WorkspaceDescription);
    }

    /// <summary>
    /// Confirms that cancelling the document-picker dialog does not add any document to workspace membership.
    /// </summary>
    [Fact]
    public void AddDocuments_Cancelled_DoesNotChangeMembership()
    {
        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        dialogService
            .Setup(x => x.ShowDocumentPicker(
                It.IsAny<IReadOnlyList<ListDocumentResult>>(),
                It.IsAny<IEnumerable<Guid>>()))
            .Returns((WorkspaceDocumentSelectionResult?)null);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService);

        view.View.Raise(
            x => x.AddDocumentsRequested += null,
            EventArgs.Empty);

        Assert.Empty(
            presentation.WorkspaceDocumentIds);
    }

    /// <summary>
    /// Confirms that cancelling the document-removal dialog preserves the document's existing workspace membership.
    /// </summary>
    [Fact]
    public async Task RemoveDocuments_Cancelled_DoesNotChangeMembership()
    {
        Guid documentId = Guid.NewGuid();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        dialogService
            .Setup(x => x.ShowDocumentRemoval(
                It.IsAny<IReadOnlyList<ListDocumentResult>>()))
            .Returns((WorkspaceDocumentSelectionResult?)null);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService);

        await presentation.SetWorkspaceDocumentsAsync([documentId], TestContext.Current.CancellationToken);

        view.View.Raise(
            x => x.RemoveDocumentsRequested += null,
            EventArgs.Empty);

        Assert.Contains(
            documentId,
            presentation.WorkspaceDocumentIds);
    }

    /// <summary>
    /// Confirms that document metadata returned after workspace disposal is not published to the workspace view.
    /// </summary>
    [Fact]
    public async Task SetWorkspaceDocumentsAsync_WhenDisposedBeforeLookupCompletes_DoesNotUpdateView()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            Document.Create(
                documentId,
                "delayed.csv",
                "delayed",
                "test-sha256",
                $"Data\\{documentId}\\delayed.csv");

        var repository =
            new Mock<IDocumentRepository>();

        var lookupCompletion =
            new TaskCompletionSource<IReadOnlyList<Document>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                documentRepository: repository);

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .Returns(() => lookupCompletion.Task);

        Task updateTask =
            presentation.SetWorkspaceDocumentsAsync(
                [documentId],
                TestContext.Current.CancellationToken);

        // Simulate the workspace being closed by the security lock lifecycle.
        presentation.Dispose();

        Assert.Empty(presentation.WorkspaceDocumentIds);

        // The previously started query completes after disposal.
        lookupCompletion.SetResult([document]);

        await updateTask;

        view.View.Verify(
            x => x.SetWorkspaceDocuments(
                It.IsAny<IReadOnlyDictionary<Guid, string>>()),
            Times.Never);
    }

    /// <summary>
    /// Confirms that document metadata retrieved under an authenticated session is not published when the session locks before the lookup completes.
    /// </summary>
    [Fact]
    public async Task SetWorkspaceDocumentsAsync_WhenSessionLocksDuringLookup_DoesNotPublishStaleWorkspaceDocuments()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            Document.Create(
                documentId,
                "security-policy.md",
                "Security Policy",
                "test-sha256",
                $"Data\\{documentId}\\security-policy.md");

        var lookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var lookupCompletion =
            new TaskCompletionSource<IReadOnlyList<Document>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var repository =
            new Mock<IDocumentRepository>();

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .Callback<CancellationToken>(
                _ => lookupStarted.TrySetResult())
            .Returns(lookupCompletion.Task);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                documentRepository: repository,
                applicationSecuritySession: securitySession.Object);

        // Arrange: begin loading workspace document metadata.
        Task updateTask =
            presentation.SetWorkspaceDocumentsAsync(
                [documentId],
                TestContext.Current.CancellationToken);

        await lookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Act: lock the session before the metadata lookup completes.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        // Complete the lookup with authenticated-era metadata.
        lookupCompletion.SetResult([document]);

        await updateTask;

        // Assert: stale metadata must not reach the workspace view.
        view.View.Verify(
            x => x.SetWorkspaceDocuments(
                It.IsAny<IReadOnlyDictionary<Guid, string>>()),
            Times.Never);
    }

    /// <summary>
    /// Confirms that disposing the workspace while the document lookup is pending prevents the add-document picker from being shown.
    /// </summary>
    [Fact]
    public async Task AddDocumentsRequested_WhenDisposedDuringDocumentLookup_DoesNotShowPicker()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            Document.Create(
                documentId,
                "delayed.csv",
                "delayed",
                "test-sha256",
                $"Data\\{documentId}\\delayed.csv");

        var repository =
            new Mock<IDocumentRepository>();

        var lookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var lookupCompletion =
            new TaskCompletionSource<IReadOnlyList<Document>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                documentRepository: repository);

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .Returns((CancellationToken _) =>
            {
                lookupStarted.TrySetResult();
                return lookupCompletion.Task;
            });

        view.View.Raise(
            x => x.AddDocumentsRequested += null,
            EventArgs.Empty);

        await lookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        presentation.Dispose();

        lookupCompletion.SetResult([document]);

        await Task.Delay(
            100,
            TestContext.Current.CancellationToken);

        dialogService.Verify(
            x => x.ShowDocumentPicker(
                It.IsAny<IReadOnlyList<ListDocumentResult>>(),
                It.IsAny<IReadOnlyCollection<Guid>>()),
            Times.Never);
    }

    /// <summary>
    /// Confirms that locking the application security session during the document lookup prevents stale document metadata from reaching the add-document picker.
    /// </summary>
    [Fact]
    public async Task AddDocumentsRequested_WhenSessionLocksDuringDocumentLookup_DoesNotShowPicker()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            Document.Create(
                documentId,
                "security-policy.md",
                "Security Policy",
                "test-sha256",
                $"Data\\{documentId}\\security-policy.md");

        var lookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var lookupCompletion =
            new TaskCompletionSource<IReadOnlyList<Document>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .Callback<CancellationToken>(
                _ => lookupStarted.TrySetResult())
            .Returns(lookupCompletion.Task);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                documentRepository: documentRepository,
                applicationSecuritySession: securitySession.Object);

        // Arrange: begin retrieving documents for the selection dialog.
        view.View.Raise(
            x => x.AddDocumentsRequested += null,
            EventArgs.Empty);

        await lookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Act: lock the authoritative session before the lookup completes.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        // Complete the lookup with authenticated-era document metadata.
        lookupCompletion.SetResult([document]);

        await Task.Delay(
            100,
            TestContext.Current.CancellationToken);

        // Assert: the stale result must not be passed to the picker.
        dialogService.Verify(
            x => x.ShowDocumentPicker(
                It.IsAny<IReadOnlyList<ListDocumentResult>>(),
                It.IsAny<IEnumerable<Guid>>()),
            Times.Never);

        Assert.Empty(presentation.WorkspaceDocumentIds);

        Assert.Empty(presentation.PresentedDocumentIds);

        presentation.Dispose();
    }

    /// <summary>
    /// Confirms that disposing the workspace from the document-picker interaction prevents the pending selection from mutating workspace membership.
    /// </summary>
    [Fact]
    public async Task AddDocumentsRequested_WhenDisposedByDocumentPicker_DoesNotMutateWorkspace()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Document document =
            Document.Create(
                documentId,
                "selected.csv",
                "selected",
                "test-sha256",
                $"Data\\{documentId}\\selected.csv");

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace");

        var repository =
            new Mock<IDocumentRepository>();

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        ConfigureSuccessfulWorkspaceUpdate(workspaceRepository);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        WorkspacePresentation? presentation = null;

        presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId,
                documentRepository: repository);

        // Configure after CreatePresentation because the helper supplies
        // a default empty result for GetAllAsync.
        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([document]);

        repository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        dialogService
            .Setup(x => x.ShowDocumentPicker(
                It.IsAny<IReadOnlyList<ListDocumentResult>>(),
                It.IsAny<IEnumerable<Guid>>()))
            .Callback(() => presentation.Dispose())
            .Returns(
                new WorkspaceDocumentSelectionResult(
                    [documentId]));

        view.View.Raise(
            x => x.AddDocumentsRequested += null,
            EventArgs.Empty);

        await Task.Delay(
            150,
            TestContext.Current.CancellationToken);

        dialogService.Verify(
            x => x.ShowDocumentPicker(
                It.IsAny<IReadOnlyList<ListDocumentResult>>(),
                It.IsAny<IEnumerable<Guid>>()),
            Times.Once);

        workspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        activeWorkspaceRegistry.Verify(
            x => x.Replace(It.IsAny<Workspace>()),
            Times.Never);

        Assert.Empty(presentation.WorkspaceDocumentIds);
    }

    /// <summary>
    /// Confirms that disposing the workspace while an add-membership update is pending prevents the completed update from restoring membership, creating document presentations, or publishing an update event.
    /// </summary>
    [Fact]
    public async Task AddDocumentsRequested_WhenDisposedDuringWorkspaceUpdate_DoesNotRestoreMembership()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Document document = Document.Create(
            documentId,
            "document.csv",
            "Document",
            "test-sha256",
            $"Data\\{documentId}\\document.csv");

        Workspace workspace = Workspace.CreatePersistent(
            workspaceId,
            "Workspace");

        var updateStarted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var updateRelease =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([document]);

        documentRepository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (Workspace candidate, CancellationToken _) =>
            {
                updateStarted.TrySetResult(true);

                // Keep persistence pending until the presentation is disposed.
                await updateRelease.Task;

                return candidate.WithPersistedRevision(
                    candidate.Revision + 1);
            });

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        dialogService
            .Setup(x => x.ShowDocumentPicker(
                It.IsAny<IReadOnlyList<ListDocumentResult>>(),
                It.IsAny<IEnumerable<Guid>>()))
            .Returns(
                new WorkspaceDocumentSelectionResult([documentId]));

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId,
                documentPresentationFactory,
                documentRepository: documentRepository);

        int updatedEventCount = 0;

        presentation.WorkspaceDocumentsUpdated +=
            (_, _) => updatedEventCount++;

        view.View.Raise(
            x => x.AddDocumentsRequested += null,
            EventArgs.Empty);

        await updateStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        presentation.Dispose();

        updateRelease.TrySetResult();

        await Task.Delay(
            100,
            TestContext.Current.CancellationToken);

        Assert.Empty(presentation.WorkspaceDocumentIds);
        Assert.Empty(presentation.PresentedDocumentIds);
        Assert.Equal(0, updatedEventCount);

        view.View.Verify(
            x => x.SetWorkspaceDocuments(
                It.IsAny<IReadOnlyDictionary<Guid, string>>()),
            Times.Never);

        documentPresentationFactory.Verify(
            x => x.Create(
                documentId, 0),
            Times.Never);
    }

    /// <summary>
    /// Confirms that disposing the workspace from the removal dialog prevents the selected removal from being persisted or replacing the active workspace snapshot.
    /// </summary>
    [Fact]
    public async Task RemoveDocumentsRequested_WhenDisposedByRemovalDialog_DoesNotMutateWorkspace()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Document document =
            Document.Create(
                documentId,
                "selected.csv",
                "selected",
                "test-sha256",
                $"Data\\{documentId}\\selected.csv");

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace");

        workspace.AddDocument(documentId);

        var repository =
            new Mock<IDocumentRepository>();

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        ConfigureSuccessfulWorkspaceUpdate(workspaceRepository);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        WorkspacePresentation? presentation = null;

        presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId,
                documentRepository: repository);

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([document]);

        await presentation.SetWorkspaceDocumentsAsync(
            [documentId],
            TestContext.Current.CancellationToken);

        dialogService
            .Setup(x => x.ShowDocumentRemoval(
                It.IsAny<IReadOnlyList<ListDocumentResult>>()))
            .Callback(() => presentation.Dispose())
            .Returns(
                new WorkspaceDocumentSelectionResult(
                    [documentId]));

        view.View.Raise(
            x => x.RemoveDocumentsRequested += null,
            EventArgs.Empty);

        await Task.Delay(
            150,
            TestContext.Current.CancellationToken);

        dialogService.Verify(
            x => x.ShowDocumentRemoval(
                It.IsAny<IReadOnlyList<ListDocumentResult>>()),
            Times.Once);

        workspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        activeWorkspaceRegistry.Verify(
            x => x.Replace(It.IsAny<Workspace>()),
            Times.Never);

        Assert.Contains(
            documentId,
            workspace.Memberships.Select(
                membership => membership.DocumentId));
    }

    /// <summary>
    /// Confirms that disposing the workspace while document metadata is being loaded prevents the document-removal dialog from being shown.
    /// </summary>
    [Fact]
    public async Task RemoveDocumentsRequested_WhenDisposedDuringDocumentLookup_DoesNotShowRemovalDialog()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            Document.Create(
                documentId,
                "delayed.csv",
                "delayed",
                "test-sha256",
                $"Data\\{documentId}\\delayed.csv");

        var repository =
            new Mock<IDocumentRepository>();

        var lookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var lookupCompletion =
            new TaskCompletionSource<IReadOnlyList<Document>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                documentRepository: repository);

        repository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .Returns((CancellationToken _) =>
            {
                lookupStarted.TrySetResult();
                return lookupCompletion.Task;
            });

        view.View.Raise(
            x => x.RemoveDocumentsRequested += null,
            EventArgs.Empty);

        await lookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        presentation.Dispose();

        lookupCompletion.SetResult([document]);

        await Task.Delay(
            100,
            TestContext.Current.CancellationToken);

        dialogService.Verify(
            x => x.ShowDocumentRemoval(
                It.IsAny<IReadOnlyList<ListDocumentResult>>()),
            Times.Never);
    }

    /// <summary>
    /// Confirms that locking the application security session during document lookup prevents stale metadata from reaching the removal dialog.
    /// </summary>
    [Fact]
    public async Task RemoveDocumentsRequested_WhenSessionLocksDuringDocumentLookup_DoesNotShowRemovalDialog()
    {
        Guid documentId = Guid.NewGuid();

        Document document =
            Document.Create(
                documentId,
                "security-policy.md",
                "Security Policy",
                "test-sha256",
                $"Data\\{documentId}\\security-policy.md");

        var lookupStarted =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var lookupCompletion =
            new TaskCompletionSource<IReadOnlyList<Document>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .Callback<CancellationToken>(
                _ => lookupStarted.TrySetResult())
            .Returns(lookupCompletion.Task);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                documentRepository: documentRepository,
                applicationSecuritySession: securitySession.Object);

        view.View.Raise(
            x => x.RemoveDocumentsRequested += null,
            EventArgs.Empty);

        await lookupStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        lookupCompletion.SetResult([document]);

        await Task.Delay(
            100,
            TestContext.Current.CancellationToken);

        dialogService.Verify(
            x => x.ShowDocumentRemoval(
                It.IsAny<IReadOnlyList<ListDocumentResult>>()),
            Times.Never);

        presentation.Dispose();
    }

    /// <summary>
    /// Confirms that disposing the workspace during a pending removal update prevents subsequent presentation removal and update notifications.
    /// </summary>
    [Fact]
    public async Task RemoveDocumentsRequested_WhenDisposedDuringWorkspaceUpdate_DoesNotContinueRemoval()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Document document = Document.Create(
            documentId,
            "document.csv",
            "Document",
            "test-sha256",
            $"Data\\{documentId}\\document.csv");

        Workspace workspace = Workspace.CreatePersistent(
            workspaceId,
            "Workspace");

        workspace.AddDocument(documentId);

        var updateStarted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var updateRelease =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([document]);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (Workspace candidate, CancellationToken _) =>
            {
                updateStarted.TrySetResult(true);

                // Keep persistence pending until the presentation is disposed.
                await updateRelease.Task;

                return candidate.WithPersistedRevision(
                    candidate.Revision + 1);
            });

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        dialogService
            .Setup(x => x.ShowDocumentRemoval(
                It.IsAny<IReadOnlyList<ListDocumentResult>>()))
            .Returns(
                new WorkspaceDocumentSelectionResult([documentId]));

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var logger =
            new RecordingLogger<WorkspacePresentation>();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId,
                logger: logger,
                documentRepository: documentRepository);

        await presentation.SetWorkspaceDocumentsAsync(
            [documentId],
            TestContext.Current.CancellationToken);

        int updatedEventCount = 0;

        presentation.WorkspaceDocumentsUpdated +=
            (_, _) => updatedEventCount++;

        view.View.Raise(
            x => x.RemoveDocumentsRequested += null,
            EventArgs.Empty);

        await updateStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        presentation.Dispose();

        updateRelease.TrySetResult();

        await Task.Delay(
            100,
            TestContext.Current.CancellationToken);

        Assert.Empty(presentation.WorkspaceDocumentIds);
        Assert.Empty(presentation.PresentedDocumentIds);
        Assert.Equal(0, updatedEventCount);

        view.View.Verify(
            x => x.SetWorkspaceDocuments(
                It.IsAny<IReadOnlyDictionary<Guid, string>>()),
            Times.Once);

        view.View.Verify(
            x => x.RemoveDocumentPresentation(documentId),
            Times.Never);

        Assert.DoesNotContain(
            logger.Entries,
            entry => entry.Level == LogLevel.Error);
    }

    /// <summary>
    /// Confirms that disposing the presentation from the workspace-details dialog prevents persistence, registry replacement, and workspace-identity updates.
    /// </summary>
    [Fact]
    public async Task UpdateWorkspaceDetails_WhenDisposedByDialog_DoesNotUpdateWorkspace()
    {
        Guid workspaceId = Guid.NewGuid();

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace");

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        ConfigureSuccessfulWorkspaceUpdate(workspaceRepository);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        WorkspacePresentation? presentation = null;

        presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId);

        dialogService
            .Setup(x => x.ShowWorkspaceDetails(
                "Workspace",
                null,
                UiMessages.UpdateWorkspaceDetailsTitle))
            .Callback(() => presentation.Dispose())
            .Returns(
                new WorkspaceDetailsDialogResult(
                    "Updated Workspace",
                    "Updated description"));

        view.View.Raise(
            x => x.UpdateWorkspaceDetailsRequested += null,
            EventArgs.Empty);

        await Task.Delay(
            150,
            TestContext.Current.CancellationToken);

        dialogService.Verify(
            x => x.ShowWorkspaceDetails(
                "Workspace",
                null,
                UiMessages.UpdateWorkspaceDetailsTitle),
            Times.Once);

        workspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        activeWorkspaceRegistry.Verify(
            x => x.Replace(It.IsAny<Workspace>()),
            Times.Never);

        view.View.Verify(
            x => x.SetWorkspaceIdentity(
                "Updated Workspace",
                "Updated description"),
            Times.Never);
    }

    /// <summary>
    /// Confirms that locking the application security session while the workspace-details dialog is open prevents the requested workspace update.
    /// </summary>
    [Fact]
    public async Task UpdateWorkspaceDetails_WhenSessionLocksDuringDialog_DoesNotUpdateWorkspace()
    {
        Guid workspaceId = Guid.NewGuid();

        Workspace workspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace");

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        ConfigureSuccessfulWorkspaceUpdate(workspaceRepository);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId,
                applicationSecuritySession: securitySession.Object);

        dialogService
            .Setup(x => x.ShowWorkspaceDetails(
                "Workspace",
                null,
                UiMessages.UpdateWorkspaceDetailsTitle))
            .Callback(() =>
            {
                currentSnapshot =
                    new ApplicationSecuritySessionSnapshot(
                        ApplicationSecuritySessionState.Locked,
                        1);

                securitySession.Raise(
                    x => x.StateChanged += null,
                    currentSnapshot);
            })
            .Returns(
                new WorkspaceDetailsDialogResult(
                    "Updated Workspace",
                    "Updated description"));

        view.View.Raise(
            x => x.UpdateWorkspaceDetailsRequested += null,
            EventArgs.Empty);

        await Task.Delay(
            100,
            TestContext.Current.CancellationToken);

        dialogService.Verify(
            x => x.ShowWorkspaceDetails(
                "Workspace",
                null,
                UiMessages.UpdateWorkspaceDetailsTitle),
            Times.Once);

        workspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        activeWorkspaceRegistry.Verify(
            x => x.Replace(It.IsAny<Workspace>()),
            Times.Never);

        view.View.Verify(
            x => x.SetWorkspaceIdentity(
                "Updated Workspace",
                "Updated description"),
            Times.Never);

        Assert.Equal("Workspace", presentation.WorkspaceName);
        Assert.Null(presentation.WorkspaceDescription);

        presentation.Dispose();
    }

    /// <summary>
    /// Confirms that disposing the temporary workspace from the save-as dialog prevents it from being persisted or published as a persistent workspace.
    /// </summary>
    [Fact]
    public async Task SaveAsWorkspace_WhenDisposedByDialog_DoesNotSaveWorkspace()
    {
        Guid workspaceId = Guid.NewGuid();

        Workspace workspace =
            Workspace.CreateTemporary(workspaceId);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(x => x.AddAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        WorkspacePresentation? presentation = null;

        presentation =
            CreatePresentation(
                WorkspaceType.Temporary,
                null,
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId);

        dialogService
            .Setup(x => x.ShowWorkspaceDetails(
                string.Empty,
                null,
                UiMessages.SaveAsWorkspace))
            .Callback(() => presentation.Dispose())
            .Returns(
                new WorkspaceDetailsDialogResult(
                    "Saved Workspace",
                    "Description"));

        view.View.Raise(
            x => x.SaveAsWorkspaceRequested += null,
            EventArgs.Empty);

        await Task.Delay(
            150,
            TestContext.Current.CancellationToken);

        dialogService.Verify(
            x => x.ShowWorkspaceDetails(
                string.Empty,
                null,
                UiMessages.SaveAsWorkspace),
            Times.Once);

        workspaceRepository.Verify(
            x => x.AddAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        activeWorkspaceRegistry.Verify(
            x => x.Replace(It.IsAny<Workspace>()),
            Times.Never);

        view.View.Verify(
            x => x.SetWorkspaceIdentity(
                "Saved Workspace",
                "Description"),
            Times.Never);
    }

    /// <summary>
    /// Confirms that locking the application security session while the save-as dialog is open prevents the temporary workspace from being saved.
    /// </summary>
    [Fact]
    public async Task SaveAsWorkspace_WhenSessionLocksDuringDialog_DoesNotSaveWorkspace()
    {
        Guid workspaceId = Guid.NewGuid();

        Workspace workspace =
            Workspace.CreateTemporary(workspaceId);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        workspaceRepository
            .Setup(x => x.AddAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Temporary,
                null,
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId,
                applicationSecuritySession: securitySession.Object);

        dialogService
            .Setup(x => x.ShowWorkspaceDetails(
                string.Empty,
                null,
                UiMessages.SaveAsWorkspace))
            .Callback(() =>
            {
                currentSnapshot =
                    new ApplicationSecuritySessionSnapshot(
                        ApplicationSecuritySessionState.Locked,
                        1);

                securitySession.Raise(
                    x => x.StateChanged += null,
                    currentSnapshot);
            })
            .Returns(
                new WorkspaceDetailsDialogResult(
                    "Saved Workspace",
                    "Description"));

        view.View.Raise(
            x => x.SaveAsWorkspaceRequested += null,
            EventArgs.Empty);

        await Task.Delay(
            100,
            TestContext.Current.CancellationToken);

        dialogService.Verify(
            x => x.ShowWorkspaceDetails(
                string.Empty,
                null,
                UiMessages.SaveAsWorkspace),
            Times.Once);

        workspaceRepository.Verify(
            x => x.AddAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        activeWorkspaceRegistry.Verify(
            x => x.Replace(It.IsAny<Workspace>()),
            Times.Never);

        view.View.Verify(
            x => x.SetWorkspaceIdentity(
                "Saved Workspace",
                "Description"),
            Times.Never);

        Assert.True(presentation.IsTemporary);

        presentation.Dispose();
    }

    /// <summary>
    /// Confirms that disposing the workspace while a document is rendering prevents the completed asynchronous open from reattaching or activating its child presentation.
    /// </summary>
    [Fact]
    public async Task OpenDocumentAsync_WhenDisposedDuringRender_DoesNotReattachDocumentPresentation()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Document document = Document.Create(
            documentId,
            "document.csv",
            "Document",
            "test-sha256",
            $"Data\\{documentId}\\document.csv");

        var renderStarted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var renderRelease =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var documentView =
            new Mock<IDocumentView>();

        documentView
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Callback<Stream, string, CancellationToken>(
                (_, _, _) => renderStarted.TrySetResult(true))
            .Returns(renderRelease.Task);

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var documentReader =
            new Mock<IDocumentReader>();

        documentReader
            .Setup(x => x.OpenReadAsync(
                documentId,
                document.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new MemoryStream([1, 2, 3]));

        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(
                documentId,
                documentView: documentView,
                documentRepository: documentRepository,
                documentReader: documentReader);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId, 0))
            .Returns(documentPresentation);

        WorkspacePresentationViewHarness workspaceView =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                workspaceView,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory);

        Task openTask =
            presentation.OpenDocumentAsync(
                documentId,
                TestContext.Current.CancellationToken);

        await renderStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        presentation.Dispose();

        renderRelease.TrySetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => openTask);

        Assert.Empty(presentation.PresentedDocumentIds);

        workspaceView.View.Verify(
            x => x.AddDocumentPresentation(
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<Form>()),
            Times.Never);

        workspaceView.View.Verify(
            x => x.ActivateDocumentPresentation(documentId),
            Times.Never);
    }

    /// <summary>
    /// Confirms that a delayed failure from a replaced child presentation cannot remove or clear the newer presentation registered for the same document.
    /// </summary>
    [Fact]
    public async Task OpenDocumentAsync_WhenClosedPresentationFailsAfterReplacement_DoesNotRemoveReplacement()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Document document = Document.Create(
            documentId,
            "document.csv",
            "Document",
            "test-sha256",
            $"Data\\{documentId}\\document.csv");

        var renderStarted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var renderRelease =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var firstDocumentView =
            new Mock<IDocumentView>();

        firstDocumentView
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Callback<Stream, string, CancellationToken>(
                (_, _, _) => renderStarted.TrySetResult(true))
            .Returns(renderRelease.Task);

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var documentReader =
            new Mock<IDocumentReader>();

        documentReader
            .Setup(x => x.OpenReadAsync(
                documentId,
                document.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                new MemoryStream([1, 2, 3]));

        var replacementDocumentView =
            new Mock<IDocumentView>();

        WorkspaceDocumentPresentation firstPresentation =
            CreateDocumentPresentation(
                documentId,
                documentView: firstDocumentView,
                documentRepository: documentRepository,
                documentReader: documentReader);

        WorkspaceDocumentPresentation replacementPresentation =
            CreateDocumentPresentation(
                documentId,
                documentView: replacementDocumentView);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .SetupSequence(x => x.Create(
                documentId, 0))
            .Returns(firstPresentation)
            .Returns(replacementPresentation);

        WorkspacePresentationViewHarness workspaceView =
            CreateViewHarness();

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                workspaceView,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory);

        // Act: begin opening the first presentation and pause during rendering.
        Task openTask =
            presentation.OpenDocumentAsync(
                documentId,
                TestContext.Current.CancellationToken);

        await renderStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Close and dispose the first presentation while its render is pending.
        Assert.True(
            presentation.CloseDocumentPresentation(documentId));

        // Create a replacement for the same document ID.
        WorkspaceDocumentPresentation actualReplacement =
            presentation.OpenDocument(documentId);

        Assert.Same(
            replacementPresentation,
            actualReplacement);

        // Complete the stale render. Its continuation must not remove the replacement.
        renderRelease.TrySetResult();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => openTask);

        // Assert
        Assert.Same(
            replacementPresentation,
            presentation.GetDocumentPresentation(documentId));

        Assert.Contains(
            documentId,
            presentation.PresentedDocumentIds);

        Assert.Equal(
            documentId,
            presentation.ActiveDocumentId);

        // The first presentation was disposed only by its explicit close.
        firstDocumentView.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        // The stale failed operation must not dispose the replacement.
        replacementDocumentView.Verify(
            x => x.ClearPresentation(),
            Times.Never);

        // The first close is the only removal request; stale cleanup must
        // not issue another request against the replacement's document ID.
        workspaceView.View.Verify(
            x => x.RemoveDocumentPresentation(documentId),
            Times.Once);

        workspaceView.View.Verify(
            x => x.AddDocumentPresentation(
                replacementPresentation.DocumentId,
                replacementPresentation.FileName,
                replacementPresentation.HostedForm),
            Times.Once);
    }

    /// <summary>
    /// Confirms that locking the workspace security session during document rendering prevents the completed child presentation from being attached or activated.
    /// </summary>
    [Fact]
    public async Task OpenDocumentAsync_WhenWorkspaceSessionLocksDuringRender_DoesNotAttachDocumentPresentation()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Document document =
            Document.Create(
                documentId,
                "security-policy.csv",
                "Security Policy",
                "test-sha256",
                $"Data\\{documentId}\\security-policy.csv");

        var renderStarted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var renderRelease =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var documentView =
            new Mock<IDocumentView>();

        documentView
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                document.FileName,
                It.IsAny<CancellationToken>()))
            .Callback<Stream, string, CancellationToken>(
                (_, _, _) => renderStarted.TrySetResult(true))
            .Returns(renderRelease.Task);

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var documentReader =
            new Mock<IDocumentReader>();

        documentReader
            .Setup(x => x.OpenReadAsync(
                documentId,
                document.Sha256Hash,
                It.IsAny<long>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(new MemoryStream([1, 2, 3]));

        // Keep the child presenter authenticated so this test isolates
        // the workspace presentation's own session-revision responsibility.
        WorkspaceDocumentPresentation documentPresentation =
            CreateDocumentPresentation(
                documentId,
                documentView: documentView,
                documentRepository: documentRepository,
                documentReader: documentReader);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId, 0))
            .Returns(documentPresentation);

        var workspaceSecuritySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        workspaceSecuritySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        WorkspacePresentationViewHarness workspaceView =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                workspaceView,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory,
                applicationSecuritySession: workspaceSecuritySession.Object);

        // Arrange: begin opening a document and pause during rendering.
        Task openTask =
            presentation.OpenDocumentAsync(
                documentId,
                TestContext.Current.CancellationToken);

        await renderStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Act: lock the workspace's authoritative session before rendering completes.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        workspaceSecuritySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        renderRelease.TrySetResult();

        try
        {
            await openTask;
        }
        catch (OperationCanceledException)
        {
            // Cancellation is an acceptable outcome for an invalidated open.
        }

        // Assert: the stale child presentation must never be attached or activated.
        Assert.Empty(presentation.PresentedDocumentIds);
        Assert.Null(presentation.ActiveDocumentId);

        workspaceView.View.Verify(
            x => x.AddDocumentPresentation(
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<Form>()),
            Times.Never);

        workspaceView.View.Verify(
            x => x.ActivateDocumentPresentation(documentId),
            Times.Never);
    }

    /// <summary>
    /// Confirms that disposal clears retained workspace name, description, document membership, and active-document metadata from the presentation and its view.
    /// </summary>
    [Fact]
    public void Dispose_ClearsRetainedWorkspaceMetadata()
    {
        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Confidential Workspace",
                "Confidential workspace description",
                view);

        presentation.Dispose();

        Assert.Null(presentation.WorkspaceName);
        Assert.Null(presentation.WorkspaceDescription);

        Assert.Empty(presentation.WorkspaceDocumentIds);
        Assert.Empty(presentation.PresentedDocumentIds);
        Assert.Null(presentation.ActiveDocumentId);

        view.View.Verify(
            x => x.ClearPresentation(),
            Times.Once);

        view.View.Verify(
            x => x.Dispose(),
            Times.Once);
    }

    /// <summary>
    /// Confirms that disposing the workspace during the post-add metadata refresh prevents document presentation creation and further workspace-update publication.
    /// </summary>
    [Fact]
    public async Task AddDocumentsRequested_WhenDisposedDuringWorkspaceRefresh_DoesNotContinueOpeningDocuments()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Document document = Document.Create(
            documentId,
            "document.csv",
            "Document",
            "test-sha256",
            $"Data\\{documentId}\\document.csv");

        Workspace workspace = Workspace.CreatePersistent(
            workspaceId,
            "Workspace");

        var refreshStarted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var refreshCompletion =
            new TaskCompletionSource<IReadOnlyList<Document>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        int getAllCallCount = 0;

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                int callNumber =
                    Interlocked.Increment(ref getAllCallCount);

                if (callNumber == 1)
                {
                    return Task.FromResult<IReadOnlyList<Document>>(
                        [document]);
                }

                refreshStarted.TrySetResult(true);

                return refreshCompletion.Task;
            });

        documentRepository
            .Setup(x => x.GetByIdAsync(
                documentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(document);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        ConfigureSuccessfulWorkspaceUpdate(workspaceRepository);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        dialogService
            .Setup(x => x.ShowDocumentPicker(
                It.IsAny<IReadOnlyList<ListDocumentResult>>(),
                It.IsAny<IEnumerable<Guid>>()))
            .Returns(
                new WorkspaceDocumentSelectionResult([documentId]));

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var logger =
            new RecordingLogger<WorkspacePresentation>();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId,
                documentPresentationFactory,
                logger,
                documentRepository);

        int updatedEventCount = 0;

        presentation.WorkspaceDocumentsUpdated +=
            (_, _) => updatedEventCount++;

        view.View.Raise(
            x => x.AddDocumentsRequested += null,
            EventArgs.Empty);

        await refreshStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        presentation.Dispose();

        refreshCompletion.TrySetResult([document]);

        await Task.Delay(
            100,
            TestContext.Current.CancellationToken);

        Assert.Empty(presentation.WorkspaceDocumentIds);
        Assert.Empty(presentation.PresentedDocumentIds);
        Assert.Equal(0, updatedEventCount);

        documentRepository.Verify(
            x => x.GetAllAsync(
                It.IsAny<CancellationToken>()),
            Times.Exactly(2));

        documentPresentationFactory.Verify(
            x => x.Create(
                documentId, 0),
            Times.Never);

        view.View.Verify(
            x => x.SetWorkspaceDocuments(
                It.IsAny<IReadOnlyDictionary<Guid, string>>()),
            Times.Never);

        Assert.DoesNotContain(
            logger.Entries,
            entry => entry.Level == LogLevel.Error);
    }

    /// <summary>
    /// Confirms that disposing the workspace during the post-removal metadata refresh prevents the workspace-updated event from being raised.
    /// </summary>
    [Fact]
    public async Task RemoveDocumentsRequested_WhenDisposedDuringWorkspaceRefresh_DoesNotRaiseUpdatedEvent()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Document document = Document.Create(
            documentId,
            "document.csv",
            "Document",
            "test-sha256",
            $"Data\\{documentId}\\document.csv");

        Workspace workspace = Workspace.CreatePersistent(
            workspaceId,
            "Workspace");

        workspace.AddDocument(documentId);

        var refreshStarted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var refreshCompletion =
            new TaskCompletionSource<IReadOnlyList<Document>>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        int getAllCallCount = 0;

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                getAllCallCount++;

                if (getAllCallCount <= 2)
                {
                    return Task.FromResult<IReadOnlyList<Document>>(
                        [document]);
                }

                refreshStarted.TrySetResult(true);

                return refreshCompletion.Task;
            });

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        ConfigureSuccessfulWorkspaceUpdate(workspaceRepository);

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(x => x.Get(workspaceId))
            .Returns(workspace);

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        dialogService
            .Setup(x => x.ShowDocumentRemoval(
                It.IsAny<IReadOnlyList<ListDocumentResult>>()))
            .Returns(
                new WorkspaceDocumentSelectionResult([documentId]));

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId,
                documentRepository: documentRepository);

        await presentation.SetWorkspaceDocumentsAsync(
            [documentId],
            TestContext.Current.CancellationToken);

        int updatedEventCount = 0;

        presentation.WorkspaceDocumentsUpdated +=
            (_, _) => updatedEventCount++;

        view.View.Raise(
            x => x.RemoveDocumentsRequested += null,
            EventArgs.Empty);

        await refreshStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        presentation.Dispose();

        refreshCompletion.TrySetResult([document]);

        await Task.Delay(
            100,
            TestContext.Current.CancellationToken);

        Assert.Empty(presentation.WorkspaceDocumentIds);
        Assert.Empty(presentation.PresentedDocumentIds);
        Assert.Null(presentation.ActiveDocumentId);
        Assert.Equal(0, updatedEventCount);

        view.View.Verify(
            x => x.SetWorkspaceDocuments(
                It.IsAny<IReadOnlyDictionary<Guid, string>>()),
            Times.Once);

        view.View.Verify(
            x => x.ClearPresentation(),
            Times.Once);
    }

    /// <summary>
    /// Confirms that a locked application security session rejects document opening before a child presentation is created or added to the workspace view.
    /// </summary>
    [Fact]
    public void OpenDocument_WhenSessionIsLocked_RejectsPresentationCreation()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Locked,
                    1));

        var view = CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
        .Setup(x => x.Create(
            documentId, 0))
        .Returns(
            CreateDocumentPresentation(
                documentId));

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory,
                applicationSecuritySession: securitySession.Object);

        Assert.Throws<OperationCanceledException>(
            () => presentation.OpenDocument(documentId));

        Assert.Empty(presentation.PresentedDocumentIds);

        documentPresentationFactory.Verify(
            x => x.Create(
                documentId, 0),
            Times.Never);

        view.View.Verify(
            x => x.AddDocumentPresentation(
                It.IsAny<Guid>(),
                It.IsAny<string>(),
                It.IsAny<Form>()),
            Times.Never);
    }

    /// <summary>
    /// Confirms that a locked application security session prevents an existing child document presentation from being activated.
    /// </summary>
    [Fact]
    public void ActivateDocument_WhenSessionIsLocked_DoesNotActivateDocument()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var view = CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId, 0))
            .Returns(
                CreateDocumentPresentation(documentId));

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory,
                applicationSecuritySession: securitySession.Object);

        // Arrange: establish an existing document presentation while authenticated.
        presentation.OpenDocument(documentId);

        view.View.Invocations.Clear();

        // Act: lock the session.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        bool activated =
            presentation.ActivateDocument(documentId);

        // Assert.
        Assert.False(activated);

        view.View.Verify(
            x => x.ActivateDocumentPresentation(documentId),
            Times.Never);
    }

    /// <summary>
    /// Confirms that a locked application security session prevents both workspace activation and child-document activation.
    /// </summary>
    [Fact]
    public void Activate_WhenSessionIsLocked_DoesNotActivateWorkspaceOrDocument()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var view = CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId, 0))
            .Returns(
                CreateDocumentPresentation(documentId));

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory,
                applicationSecuritySession: securitySession.Object);

        // Arrange: create an active document while authenticated.
        presentation.OpenDocument(documentId);

        view.View.Invocations.Clear();

        // Act: lock the session.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        bool activated = presentation.Activate();

        // Assert.
        Assert.False(activated);

        view.View.Verify(
            x => x.ActivateWorkspace(),
            Times.Never);

        view.View.Verify(
            x => x.ActivateDocumentPresentation(documentId),
            Times.Never);
    }

    /// <summary>
    /// Confirms that revoking the owning security-session revision cancels a pending last-active-document update and prevents the stale workspace snapshot from being published.
    /// </summary>
    [Fact]
    public async Task DocumentActivated_WhenSessionIsRevokedDuringPersistence_CancelsUpdateWithoutPublishingWorkspace()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();
        Guid documentId = Guid.NewGuid();

        Workspace activeWorkspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Workspace");

        activeWorkspace.AddDocument(documentId);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(registry => registry.Get(workspaceId))
            .Returns(activeWorkspace);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        var updateStarted =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var updateCancelled =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        workspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .Returns(async (Workspace candidate, CancellationToken cancellationToken) =>
            {
                updateStarted.TrySetResult(true);

                try
                {
                    await Task.Delay(
                        Timeout.InfiniteTimeSpan,
                        cancellationToken);
                }
                catch (OperationCanceledException)
                {
                    updateCancelled.TrySetResult(true);
                    throw;
                }

                return candidate.WithPersistedRevision(
                    candidate.Revision + 1);
            });

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        view.View
            .Setup(workspaceView => workspaceView.PostToUi(
                It.IsAny<Action>()))
            .Callback<Action>(action => action());

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(factory => factory.Create(documentId, 0))
            .Returns(CreateDocumentPresentation(documentId));

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                workspaceRepository: workspaceRepository,
                activeWorkspaceRegistry: activeWorkspaceRegistry,
                workspaceId: workspaceId,
                documentPresentationFactory: documentPresentationFactory,
                applicationSecuritySession: securitySession.Object);

        await presentation.SetWorkspaceDocumentsAsync(
            [documentId],
            TestContext.Current.CancellationToken);

        // Opening is programmatic and does not persist a selection.
        presentation.OpenDocument(documentId);

        // Act: simulate a user selection and wait for persistence to start.
        view.View.Raise(
            workspaceView => workspaceView.DocumentActivated += null,
            new DocumentActivatedEventArgs(documentId));

        await updateStarted.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Revoke the presentation's owning security-session revision.
        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            session => session.StateChanged += null,
            currentSnapshot);

        await updateCancelled.Task.WaitAsync(
            TimeSpan.FromSeconds(5),
            TestContext.Current.CancellationToken);

        // Assert
        Assert.Empty(presentation.PresentedDocumentIds);
        Assert.Null(presentation.ActiveDocumentId);
        Assert.Null(activeWorkspace.LastActiveDocumentId);

        activeWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);

        workspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>
    /// Confirms that workspace activation reapplies navigation mode before activating the workspace and its active document presentation.
    /// </summary>
    [Fact]
    public void Activate_ReappliesNavigationModeBeforeWorkspaceAndDocumentActivation()
    {
        // Arrange
        Guid documentId = Guid.NewGuid();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(
                documentId,
                0))
            .Returns(
                CreateDocumentPresentation(documentId));

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                documentPresentationFactory: documentPresentationFactory);

        presentation.OpenDocument(documentId);

        presentation.SetNavigationMode(
            WorkspacePresentationNavigationMode.Sidebar);

        List<string> activationOrder = [];

        view.View
            .Setup(x => x.SetNavigationMode(
                WorkspacePresentationNavigationMode.Sidebar))
            .Callback(() => activationOrder.Add("NavigationMode"));

        view.View
            .Setup(x => x.ActivateWorkspace())
            .Callback(() => activationOrder.Add("Workspace"));

        view.View
            .Setup(x => x.ActivateDocumentPresentation(documentId))
            .Callback(() => activationOrder.Add("Document"))
            .Returns(true);

        // Act
        bool activated = presentation.Activate();

        // Assert
        Assert.True(activated);

        Assert.Equal(
            [
                "NavigationMode",
            "Workspace",
            "Document"
            ],
            activationOrder);
    }

    /// <summary>
    /// Confirms that a locked application security session prevents a requested navigation-mode change from changing presentation state or updating the workspace view.
    /// </summary>
    [Fact]
    public void SetNavigationMode_WhenSessionIsLocked_DoesNotChangeNavigationMode()
    {
        var securitySession =
            new Mock<IApplicationSecuritySession>();

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Locked,
                    1));

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                applicationSecuritySession: securitySession.Object);

        presentation.SetNavigationMode(
            WorkspacePresentationNavigationMode.Sidebar);

        Assert.Equal(
            WorkspacePresentationNavigationMode.Tabs,
            presentation.NavigationMode);

        view.View.Verify(
            x => x.SetNavigationMode(
                It.IsAny<WorkspacePresentationNavigationMode>()),
            Times.Never);
    }

    /// <summary>
    /// Confirms that a document activation event received after the application security session locks does not replace the currently active document.
    /// </summary>
    [Fact]
    public void DocumentActivated_WhenSessionIsLocked_DoesNotChangeActiveDocument()
    {
        Guid workspaceId = Guid.NewGuid();
        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        WorkspaceDocumentPresentation firstPresentation =
            CreateDocumentPresentation(
                firstDocumentId);

        WorkspaceDocumentPresentation secondPresentation =
            CreateDocumentPresentation(
                secondDocumentId);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(
                firstDocumentId, 0))
            .Returns(firstPresentation);

        documentPresentationFactory
            .Setup(x => x.Create(
                secondDocumentId, 0))
            .Returns(secondPresentation);

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        ApplicationSecuritySessionSnapshot currentSnapshot =
            new(
                ApplicationSecuritySessionState.Authenticated,
                0);

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(() => currentSnapshot);

        WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                documentPresentationFactory: documentPresentationFactory,
                workspaceId: workspaceId,
                applicationSecuritySession: securitySession.Object);

        presentation.OpenDocument(firstDocumentId);
        presentation.OpenDocument(secondDocumentId);

        Assert.Equal(
            secondDocumentId,
            presentation.ActiveDocumentId);

        currentSnapshot =
            new ApplicationSecuritySessionSnapshot(
                ApplicationSecuritySessionState.Locked,
                1);

        securitySession.Raise(
            x => x.StateChanged += null,
            currentSnapshot);

        view.View.Raise(
            x => x.DocumentActivated += null,
            new DocumentActivatedEventArgs(firstDocumentId));

        Assert.Equal(
            secondDocumentId,
            presentation.ActiveDocumentId);

        presentation.Dispose();
    }

    /// <summary>
    /// Confirms that a document-information request is delegated only to the active child document presentation and is not sent to an inactive open presentation.
    /// </summary>
    [Fact]
    public async Task DocumentInformationRequested_DelegatesToActiveDocumentPresentation()
    {
        // Arrange
        Guid inactiveDocumentId = Guid.NewGuid();
        Guid activeDocumentId = Guid.NewGuid();

        Document inactiveDocument = Document.Create(
            inactiveDocumentId,
            "inactive.csv",
            "Inactive document",
            "inactive-sha256",
            $"Data\\{inactiveDocumentId}\\inactive.csv");

        Document activeDocument = Document.Create(
            activeDocumentId,
            "active.csv",
            "Active document",
            "active-sha256",
            $"Data\\{activeDocumentId}\\active.csv");

        var documentRepository = new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetByIdAsync(
                inactiveDocumentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(inactiveDocument);

        documentRepository
            .Setup(x => x.GetByIdAsync(
                activeDocumentId,
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(activeDocument);

        var inactiveDocumentView = new Mock<IDocumentView>();
        var activeDocumentView = new Mock<IDocumentView>();

        inactiveDocumentView
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        activeDocumentView
            .Setup(x => x.ShowDocumentAsync(
                It.IsAny<Stream>(),
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()))
            .Returns(Task.CompletedTask);

        WorkspaceDocumentPresentation inactivePresentation =
            CreateDocumentPresentation(
                inactiveDocumentId,
                documentView: inactiveDocumentView,
                documentRepository: documentRepository);

        WorkspaceDocumentPresentation activePresentation =
            CreateDocumentPresentation(
                activeDocumentId,
                documentView: activeDocumentView,
                documentRepository: documentRepository);

        var documentPresentationFactory =
            new Mock<IWorkspaceDocumentPresentationFactory>();

        documentPresentationFactory
            .Setup(x => x.Create(inactiveDocumentId, 0))
            .Returns(inactivePresentation);

        documentPresentationFactory
            .Setup(x => x.Create(activeDocumentId, 0))
            .Returns(activePresentation);

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Workspace",
                null,
                view,
                documentPresentationFactory: documentPresentationFactory);

        WorkspaceDocumentPresentation openedInactivePresentation =
            presentation.OpenDocument(inactiveDocumentId);

        WorkspaceDocumentPresentation openedActivePresentation =
            presentation.OpenDocument(activeDocumentId);

        await openedInactivePresentation.Presenter.OpenAsync(
            inactiveDocumentId,
            new MemoryStream("Id,Name\r\n1,Inactive\r\n"u8.ToArray()),
            inactiveDocument.FileName,
            TestContext.Current.CancellationToken);

        await openedActivePresentation.Presenter.OpenAsync(
            activeDocumentId,
            new MemoryStream("Id,Name\r\n2,Active\r\n"u8.ToArray()),
            activeDocument.FileName,
            TestContext.Current.CancellationToken);

        Assert.Equal(activeDocumentId, presentation.ActiveDocumentId);

        // Act
        view.View.Raise(
            x => x.DocumentInformationRequested += null,
            EventArgs.Empty);

        // Assert
        activeDocumentView.Verify(
            x => x.ShowDocumentInformation(
                activeDocument.DisplayName,
                activeDocument.FileName,
                "CSV",
                activeDocument.ImportedAt,
                "Never Processed",
                "Unavailable",
                activeDocument.Sha256Hash,
                It.IsAny<long>()),
            Times.Once);

        inactiveDocumentView.Verify(
            x => x.ShowDocumentInformation(
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<DateTime>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<string>(),
                It.IsAny<long>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that a workspace description conflict is surfaced to the
    /// owning presenter with both revision values and without replacing
    /// the active workspace snapshot.
    /// </summary>
    [Fact]
    public async Task UpdateWorkspaceDetailsRequested_WhenRevisionConflictOccurs_RaisesConflictEvent()
    {
        // Arrange
        Guid workspaceId = Guid.NewGuid();

        Workspace activeWorkspace =
            Workspace.CreatePersistent(
                workspaceId,
                "Research",
                "Original description")
            .WithPersistedRevision(4L);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        activeWorkspaceRegistry
            .Setup(registry => registry.Get(workspaceId))
            .Returns(activeWorkspace);

        var conflict =
            new WorkspaceConcurrencyConflictException(
                workspaceId,
                4L,
                5L);

        workspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            .ThrowsAsync(conflict);

        var dialogService =
            new Mock<IWorkspaceDialogService>();

        dialogService
            .Setup(dialog => dialog.ShowWorkspaceDetails(
                "Research",
                "Original description",
                UiMessages.UpdateWorkspaceDetailsTitle,
                It.IsAny<long>()))
            .Returns(
                new WorkspaceDetailsDialogResult(
                    "Research",
                    "Updated description"));

        WorkspacePresentationViewHarness view =
            CreateViewHarness();

        using WorkspacePresentation presentation =
            CreatePresentation(
                WorkspaceType.Persistent,
                "Research",
                "Original description",
                view,
                dialogService,
                workspaceRepository,
                activeWorkspaceRegistry,
                workspaceId);

        var conflictRaised =
            new TaskCompletionSource<WorkspaceConcurrencyConflictEventArgs>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        presentation.WorkspaceConcurrencyConflict +=
            (_, eventArgs) =>
                conflictRaised.TrySetResult(eventArgs);

        // Act
        view.View.Raise(
            control => control.UpdateWorkspaceDetailsRequested += null,
            EventArgs.Empty);

        WorkspaceConcurrencyConflictEventArgs eventArgs =
            await conflictRaised.Task.WaitAsync(
                TimeSpan.FromSeconds(5),
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(workspaceId, eventArgs.WorkspaceId);
        Assert.Equal(4L, eventArgs.ExpectedRevision);
        Assert.Equal(5L, eventArgs.CurrentRevision);

        Assert.Same(
            activeWorkspace,
            activeWorkspaceRegistry.Object.Get(workspaceId));

        Assert.Equal(
            "Original description",
            activeWorkspace.Description);

        Assert.Equal(4L, activeWorkspace.Revision);

        activeWorkspaceRegistry.Verify(
            registry => registry.Replace(
                It.IsAny<Workspace>()),
            Times.Never);

        workspaceRepository.Verify(
            repository => repository.UpdateWithRevisionAsync(
                It.Is<Workspace>(
                    candidate =>
                        candidate.Id == workspaceId &&
                        candidate.Revision == 4L &&
                        candidate.Description == "Updated description"),
                It.IsAny<CancellationToken>()),
            Times.Once);
    }

    /// <summary>Gets the presentation lifetime token source for lifecycle assertions.</summary>
    /// <param name="presentation">The presentation whose lifetime source is inspected.</param>
    /// <returns>The presentation-owned lifetime cancellation source.</returns>
    private static CancellationTokenSource GetLifetimeCancellationTokenSource(
        WorkspacePresentation presentation)
    {
        FieldInfo field =
            typeof(WorkspacePresentation).GetField(
                "_lifetimeCancellationTokenSource",
                BindingFlags.Instance |
                BindingFlags.NonPublic)
            ?? throw new InvalidOperationException(
                "Workspace lifetime cancellation source was not found.");

        return field.GetValue(presentation) as CancellationTokenSource
            ?? throw new InvalidOperationException(
                "Workspace lifetime cancellation source had an unexpected type.");
    }

    /// <summary>
    /// Configures a successful revision-aware workspace update for tests that do not
    /// need to control persistence timing or simulate a concurrency conflict.
    /// </summary>
    /// <param name="workspaceRepository">The workspace repository mock to configure.</param>
    private static void ConfigureSuccessfulWorkspaceUpdate(
        Mock<IWorkspaceRepository> workspaceRepository)
    {
        ArgumentNullException.ThrowIfNull(workspaceRepository);

        workspaceRepository
            .Setup(repository => repository.UpdateWithRevisionAsync(
                It.IsAny<Workspace>(),
                It.IsAny<CancellationToken>()))
            // Model a committed update by returning the authoritative next revision.
            .Returns((Workspace candidate, CancellationToken _) =>
                Task.FromResult(
                    candidate.WithPersistedRevision(
                        checked(candidate.Revision + 1L))));
    }

    /// <summary>Creates a workspace presentation using configurable test doubles.</summary>
    /// <param name="workspaceType">The kind of workspace to present.</param>
    /// <param name="workspaceName">The workspace name, or <see langword="null"/> for unnamed workspaces.</param>
    /// <param name="description">The workspace description, when available.</param>
    /// <param name="view">The optional workspace view harness.</param>
    /// <param name="dialogService">The optional workspace dialog service mock.</param>
    /// <param name="workspaceRepository">The optional workspace repository mock.</param>
    /// <param name="activeWorkspaceRegistry">The optional active-workspace registry mock.</param>
    /// <param name="workspaceId">The optional workspace identity.</param>
    /// <param name="documentPresentationFactory">The optional document-presentation factory mock.</param>
    /// <param name="logger">The optional presentation logger.</param>
    /// <param name="documentRepository">The optional document repository mock.</param>
    /// <param name="applicationSecuritySession">The optional application security session.</param>
    /// <param name="securitySessionRevision">The security-session revision owned by the presentation.</param>
    /// <returns>A presentation wired to the supplied or default test doubles.</returns>
    private static WorkspacePresentation CreatePresentation(
        WorkspaceType workspaceType,
        string? workspaceName,
        string? description,
        WorkspacePresentationViewHarness? view = null,
        Mock<IWorkspaceDialogService>? dialogService = null,
        Mock<IWorkspaceRepository>? workspaceRepository = null,
        Mock<IActiveWorkspaceRegistry>? activeWorkspaceRegistry = null,
        Guid? workspaceId = null,
        Mock<IWorkspaceDocumentPresentationFactory>? documentPresentationFactory = null,
        ILogger<WorkspacePresentation>? logger = null,
        Mock<IDocumentRepository>? documentRepository = null,
        IApplicationSecuritySession? applicationSecuritySession = null,
        long securitySessionRevision = 0)
    {
        Guid id =
            workspaceId ?? Guid.NewGuid();

        view ??=
            CreateViewHarness();

        dialogService ??=
            new Mock<IWorkspaceDialogService>();

        workspaceRepository ??=
            new Mock<IWorkspaceRepository>();

        activeWorkspaceRegistry ??=
            new Mock<IActiveWorkspaceRegistry>();

        documentPresentationFactory ??=
            new Mock<IWorkspaceDocumentPresentationFactory>();

        bool ownsDocumentRepository =
            documentRepository is null;

        Mock<IDocumentRepository> repository =
            documentRepository ?? new Mock<IDocumentRepository>();

        if (ownsDocumentRepository)
        {
            repository
                .Setup(x => x.GetAllAsync(
                    It.IsAny<CancellationToken>()))
                .ReturnsAsync([]);
        }

        var listDocumentsHandler =
            new ListDocumentsHandler(
                repository.Object,
                NullLogger<ListDocumentsHandler>.Instance);

        var addDocumentToWorkspaceHandler =
            new AddDocumentToWorkspaceHandler(
                repository.Object,
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<AddDocumentToWorkspaceHandler>.Instance);

        var removeDocumentFromWorkspaceHandler =
            new RemoveDocumentFromWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<RemoveDocumentFromWorkspaceHandler>.Instance);

        var renameWorkspaceHandler =
            new RenameWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<RenameWorkspaceHandler>.Instance);

        var saveTemporaryWorkspaceHandler =
            new SaveTemporaryWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<SaveTemporaryWorkspaceHandler>.Instance);

        var updateWorkspaceDescriptionHandler =
            new UpdateWorkspaceDescriptionHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<UpdateWorkspaceDescriptionHandler>.Instance);

        var updateWorkspaceLastActiveDocumentHandler =
            new UpdateWorkspaceLastActiveDocumentHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<UpdateWorkspaceLastActiveDocumentHandler>.Instance);

        var workspaceSecuritySession =
            applicationSecuritySession ??
            CreateAuthenticatedApplicationSecuritySession(
                securitySessionRevision);

        return new WorkspacePresentation(
            id,
            workspaceType,
            workspaceName,
            description,
            documentPresentationFactory.Object,
            listDocumentsHandler,
            addDocumentToWorkspaceHandler,
            removeDocumentFromWorkspaceHandler,
            renameWorkspaceHandler,
            saveTemporaryWorkspaceHandler,
            updateWorkspaceDescriptionHandler,
            updateWorkspaceLastActiveDocumentHandler,
            dialogService.Object,
            view.View.Object,
            logger ?? NullLogger<WorkspacePresentation>.Instance,
            workspaceSecuritySession,
            securitySessionRevision);
    }

    /// <summary>Creates a document presentation backed by configurable test doubles.</summary>
    /// <param name="documentId">The identity of the document being presented.</param>
    /// <param name="openException">An optional exception to throw during document lookup.</param>
    /// <param name="documentView">The optional document view mock.</param>
    /// <param name="documentRepository">The optional document repository mock.</param>
    /// <param name="documentReader">The optional document reader mock.</param>
    /// <param name="securitySessionRevision">The security-session revision owned by the presenter.</param>
    /// <param name="storageService">The optional document storage service mock.</param>
    /// <returns>A document presentation wired to the supplied or default test doubles.</returns>
    private static WorkspaceDocumentPresentation CreateDocumentPresentation(
        Guid documentId,
        Exception? openException = null,
        Mock<IDocumentView>? documentView = null,
        Mock<IDocumentRepository>? documentRepository = null,
        Mock<IDocumentReader>? documentReader = null,
        long securitySessionRevision = 0,
        Mock<IStorageService>? storageService = null)
    {
        documentView ??= new Mock<IDocumentView>();
        documentRepository ??= new Mock<IDocumentRepository>();
        documentReader ??= new Mock<IDocumentReader>();
        IDocumentView hostedDocumentView =
            PresentationSessionRevisionTestSupport.CreateHostedDocumentView(
                documentView.Object);

        if (openException is not null)
        {
            documentRepository
                .Setup(x => x.GetByIdAsync(
                    documentId,
                    It.IsAny<CancellationToken>()))
                .ThrowsAsync(openException);
        }

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        storageService ??=
            new Mock<IStorageService>();

        var documentViewer =
            new Mock<IDocumentViewer>();

        var getDocumentHandler =
            new GetDocumentHandler(
                documentRepository.Object,
                NullLogger<GetDocumentHandler>.Instance);

        var openDocumentHandler =
            new OpenDocumentHandler(
                documentRepository.Object,
                documentReader.Object,
                new DocumentProcessingOptions(),
                NullLogger<OpenDocumentHandler>.Instance);

        var removeDocumentHandler =
            new RemoveDocumentHandler(
                documentRepository.Object,
                workspaceRepository.Object,
                storageService.Object,
                NoOpDocumentArtifactCoordinator.Instance,
                NullLogger<RemoveDocumentHandler>.Instance);

        var applicationSecuritySession =
            new Mock<IApplicationSecuritySession>();

        applicationSecuritySession
            .Setup(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    securitySessionRevision));

        var presenter =
            new DocumentWorkspacePresenter(
                hostedDocumentView,
                documentViewer.Object,
                getDocumentHandler,
                openDocumentHandler,
                removeDocumentHandler,
                NullLogger<DocumentWorkspacePresenter>.Instance,
                applicationSecuritySession.Object,
                securitySessionRevision);

        return new WorkspaceDocumentPresentation(
            documentId,
            presenter,
            hostedDocumentView);
    }

    /// <summary>Creates an authenticated application security session for presentation tests.</summary>
    /// <param name="securitySessionRevision">The authenticated session revision to expose.</param>
    /// <returns>An application security session mock with the requested snapshot.</returns>
    private static IApplicationSecuritySession CreateAuthenticatedApplicationSecuritySession(
        long securitySessionRevision = 0)
    {
        var applicationSecuritySession =
            new Mock<IApplicationSecuritySession>();

        applicationSecuritySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    securitySessionRevision));

        return applicationSecuritySession.Object;
    }

    /// <summary>Creates a mock-backed workspace presentation view harness.</summary>
    /// <returns>A harness containing a mock workspace presentation view.</returns>
    private static WorkspacePresentationViewHarness CreateViewHarness()
    {
        return new WorkspacePresentationViewHarness();
    }

    /// <summary>Provides the mock workspace view used by presentation tests.</summary>
    private sealed class WorkspacePresentationViewHarness
    {
        /// <summary>Initializes the view harness with a mock view.</summary>
        public WorkspacePresentationViewHarness()
        {
            View =
                new Mock<IWorkspacePresentationView>();
        }

        /// <summary>Gets the mock workspace presentation view.</summary>
        public Mock<IWorkspacePresentationView> View { get; }
    }

    /// <summary>Captures structured log entries emitted by the tested component.</summary>
    private sealed class RecordingLogger<TCategory> : ILogger<TCategory>
    {
        /// <summary>
        /// Stores captured log entries in write order for inspection by test assertions.
        /// </summary>
        private readonly List<RecordedLogEntry> _entries = [];

        /// <summary>Gets the captured log entries.</summary>
        public IReadOnlyList<RecordedLogEntry> Entries => _entries;

        /// <summary>Returns a no-op scope because the test logger does not track scopes.</summary>
        /// <typeparam name="TState">The scope state type.</typeparam>
        /// <param name="state">The state associated with the requested logging scope.</param>
        /// <returns>A shared no-op disposable.</returns>
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
                NoopDisposable.Instance;

        /// <summary>Indicates that all log levels are enabled for test capture.</summary>
        /// <param name="logLevel">The level being queried.</param>
        /// <returns><see langword="true"/> for every log level.</returns>
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <summary>Captures a formatted message and its structured properties.</summary>
        /// <typeparam name="TState">The structured log-state type.</typeparam>
        /// <param name="logLevel">The severity of the captured entry.</param>
        /// <param name="eventId">The associated logging event identifier.</param>
        /// <param name="state">The structured log state.</param>
        /// <param name="exception">The optional exception associated with the entry.</param>
        /// <param name="formatter">The formatter used to create the rendered message.</param>
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            string message =
                formatter(state, exception);

            Dictionary<string, object?> properties = [];

            if (state is IEnumerable<KeyValuePair<string, object?>> structuredState)
            {
                foreach (KeyValuePair<string, object?> property in structuredState)
                {
                    properties[property.Key] = property.Value;
                }
            }

            _entries.Add(
                new RecordedLogEntry(
                    logLevel,
                    message,
                    exception,
                    properties));
        }
    }

    /// <summary>
    /// Represents one log entry captured by <see cref="RecordingLogger{TCategory}"/>.
    /// </summary>
    /// <param name="Level">The severity of the entry.</param>
    /// <param name="Message">The formatted log message.</param>
    /// <param name="Exception">The optional exception associated with the entry.</param>
    /// <param name="Properties">The structured properties captured with the entry.</param>
    private sealed record RecordedLogEntry(
        LogLevel Level,
        string Message,
        Exception? Exception,
        IReadOnlyDictionary<string, object?> Properties);

    /// <summary>Provides the no-op disposable returned by the recording logger.</summary>
    private sealed class NoopDisposable : IDisposable
    {
        /// <summary>Gets the shared no-op disposable instance.</summary>
        public static NoopDisposable Instance { get; } = new();

        /// <summary>Completes disposal without performing any action.</summary>
        public void Dispose()
        {
        }
    }
}
