using DeskVault.Application.Documents.Queries.ListDocuments;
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
    /// Creates the dialog service with a coordinator that captures the displayed dialog.
    /// </summary>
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
