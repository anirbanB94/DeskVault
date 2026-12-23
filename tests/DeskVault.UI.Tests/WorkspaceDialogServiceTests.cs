using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Domain.Documents;
using DeskVault.UI.Forms;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Services.Workspace;
using Moq;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies workspace dialog construction and session-bound display behavior.
/// </summary>
public sealed class WorkspaceDialogServiceTests
{
    /// <summary>
    /// Verifies that workspace details are displayed through the session-bound dialog coordinator.
    /// </summary>
    [Fact]
    public void ShowWorkspaceDetails_UsesSessionBoundCoordinator()
    {
        // Arrange
        const long expectedRevision = 17;

        var (service, coordinator, shownDialogs) =
            CreateService(expectedRevision);

        // Act
        WorkspaceDetailsDialogResult? result =
            service.ShowWorkspaceDetails(
                "Workspace",
                "Description",
                "Edit Workspace",
                expectedRevision);

        // Assert
        Assert.Null(result);

        Form dialog = Assert.Single(shownDialogs);

        Assert.Equal(
            "WorkspaceDetailsDialog",
            dialog.GetType().Name);

        Assert.Equal(
            "Edit Workspace",
            dialog.Text);

        coordinator.Verify(
            x => x.ShowDialog(
                It.IsAny<Form>(),
                expectedRevision,
                null),
            Times.Once);
    }

    /// <summary>
    /// Verifies that document selection uses Application read results and the session-bound dialog coordinator.
    /// </summary>
    [Fact]
    public void ShowDocumentPicker_UsesSessionBoundCoordinator()
    {
        // Arrange
        const long expectedRevision = 23;

        var (service, coordinator, shownDialogs) =
            CreateService(expectedRevision);

        // Act
        WorkspaceDocumentSelectionResult? result =
            service.ShowDocumentPicker(
                [],
                [],
                expectedRevision);

        // Assert
        Assert.Null(result);

        Form dialog = Assert.Single(shownDialogs);

        Assert.Equal(
            "WorkspaceDocumentPickerDialog",
            dialog.GetType().Name);

        coordinator.Verify(
            x => x.ShowDialog(
                It.IsAny<Form>(),
                expectedRevision,
                null),
            Times.Once);
    }

    /// <summary>
    /// Verifies that document removal uses Application read results and the session-bound dialog coordinator.
    /// </summary>
    [Fact]
    public void ShowDocumentRemoval_UsesSessionBoundCoordinator()
    {
        // Arrange
        const long expectedRevision = 31;

        var (service, coordinator, shownDialogs) =
            CreateService(expectedRevision);

        // Act
        WorkspaceDocumentSelectionResult? result =
            service.ShowDocumentRemoval(
                [],
                expectedRevision);

        // Assert
        Assert.Null(result);

        Form dialog = Assert.Single(shownDialogs);

        Assert.Equal(
            "WorkspaceDocumentRemovalDialog",
            dialog.GetType().Name);

        coordinator.Verify(
            x => x.ShowDialog(
                It.IsAny<Form>(),
                expectedRevision,
                null),
            Times.Once);
    }

    /// <summary>
    /// Verifies that the workspace document picker displays every supported
    /// processing state using its approved human-readable label.
    /// </summary>
    /// <param name="processingState">The processing state supplied by the Application query.</param>
    /// <param name="expectedLabel">The expected presentation label.</param>
    [Theory]
    [InlineData(DocumentProcessingState.NeverProcessed, "Never Processed")]
    [InlineData(DocumentProcessingState.Processing, "Processing")]
    [InlineData(DocumentProcessingState.Succeeded, "Succeeded")]
    [InlineData(DocumentProcessingState.Failed, "Failed")]
    [InlineData(DocumentProcessingState.Cancelled, "Cancelled")]
    public void WorkspaceDocumentPickerDialog_WithProcessingState_DisplaysHumanReadableLabel(
        DocumentProcessingState processingState,
        string expectedLabel)
    {
        // Arrange
        using var dialog = new WorkspaceDocumentPickerDialog(
            [CreateListDocumentResult(processingState)],
            []);

        // Act
        ListView documentListView =
            Assert.IsType<ListView>(
                Assert.Single(
                    dialog.Controls.Find(
                        "documentListView",
                        true)));

        string actualLabel =
            documentListView.Items[0].SubItems[2].Text;

        // Assert
        Assert.Equal(
            "Processing",
            documentListView.Columns[2].Text);

        Assert.Equal(
            expectedLabel,
            actualLabel);
    }

    /// <summary>
    /// Verifies that the workspace document-removal dialog displays every
    /// supported processing state using its approved human-readable label.
    /// </summary>
    /// <param name="processingState">The processing state supplied by the Application query.</param>
    /// <param name="expectedLabel">The expected presentation label.</param>
    [Theory]
    [InlineData(DocumentProcessingState.NeverProcessed, "Never Processed")]
    [InlineData(DocumentProcessingState.Processing, "Processing")]
    [InlineData(DocumentProcessingState.Succeeded, "Succeeded")]
    [InlineData(DocumentProcessingState.Failed, "Failed")]
    [InlineData(DocumentProcessingState.Cancelled, "Cancelled")]
    public void WorkspaceDocumentRemovalDialog_WithProcessingState_DisplaysHumanReadableLabel(
        DocumentProcessingState processingState,
        string expectedLabel)
    {
        // Arrange
        using var dialog = new WorkspaceDocumentRemovalDialog(
            [CreateListDocumentResult(processingState)]);

        // Act
        ListView documentListView =
            Assert.IsType<ListView>(
                Assert.Single(
                    dialog.Controls.Find(
                        "documentListView",
                        true)));

        string actualLabel =
            documentListView.Items[0].SubItems[2].Text;

        // Assert
        Assert.Equal(
            "Processing",
            documentListView.Columns[2].Text);

        Assert.Equal(
            expectedLabel,
            actualLabel);
    }

    /// <summary>
    /// Creates an Application document-list result with a controlled processing state
    /// and an independently unavailable KeywordSearch representation.
    /// </summary>
    /// <param name="processingState">The processing state to expose to the dialog.</param>
    /// <returns>A document-list result suitable for dialog presentation tests.</returns>
    private static ListDocumentResult CreateListDocumentResult(
        DocumentProcessingState processingState)
    {
        return new ListDocumentResult(
            Guid.NewGuid(),
            "document.txt",
            new DateTime(
                2026,
                11,
                18,
                0,
                0,
                0,
                DateTimeKind.Utc),
            DocumentLifecycleState.Active,
            processingState,
            new DocumentKnowledgeAvailability(
                DocumentKnowledgeRepresentationKind.KeywordSearch,
                DocumentKnowledgeAvailabilityState.Unavailable,
                null));
    }
    /// <summary>
    /// Creates the dialog service with a coordinator that captures the displayed dialog.
    /// </summary>
    /// <param name="expectedRevision">The session revision accepted by the mocked coordinator.</param>
    /// <returns>The dialog service, coordinator mock, and dialogs submitted for display.</returns>
    private static (
        WorkspaceDialogService Service,
        Mock<ISessionBoundDialogCoordinator> Coordinator,
        List<Form> ShownDialogs)
        CreateService(long expectedRevision)
    {
        List<Form> shownDialogs = [];

        var coordinator =
            new Mock<ISessionBoundDialogCoordinator>();

        coordinator
            .Setup(x => x.ShowDialog(
                It.IsAny<Form>(),
                expectedRevision,
                null))
            .Callback<Form, long, IWin32Window?>(
                (dialog, _, _) => shownDialogs.Add(dialog))
            .Returns(DialogResult.Cancel);

        var service =
            new WorkspaceDialogService(
                coordinator.Object);

        return (
            service,
            coordinator,
            shownDialogs);
    }
}
