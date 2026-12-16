using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Extraction;
using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Application.Documents.Queries.SearchDocuments;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Application.Workspaces.Commands.CloseWorkspace;
using DeskVault.Application.Workspaces.Commands.CreateWorkspace;
using DeskVault.Application.Workspaces.Commands.DeleteWorkspace;
using DeskVault.Application.Workspaces.Commands.OpenWorkspace;
using DeskVault.Application.Workspaces.Queries.GetWorkspaces;
using DeskVault.UI.Forms;
using DeskVault.UI.Hosting;
using DeskVault.UI.Presenters;
using DeskVault.UI.Resources;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Tests.TestDoubles;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using Moq;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies main-window dialog routing is bound to the originating security session and locked-state
/// presentation.
/// </summary>
public sealed class MainFormDialogTests
{
    /// <summary>
    /// Verifies informational, warning, error, and confirmation dialogs use the session-bound dialog
    /// coordinator.
    /// </summary>
    [Fact]
    public void ProtectedMessagesAndConfirmations_UseSessionBoundCoordinator()
    {
        const long expectedSessionRevision = 29;

        List<string> dialogTitles = [];

        var coordinator =
            new Mock<ISessionBoundDialogCoordinator>();

        coordinator
            .Setup(x => x.ShowDialog(
                It.IsAny<Form>(),
                expectedSessionRevision,
                It.IsAny<IWin32Window?>()))
            .Callback<Form, long, IWin32Window?>(
                (dialog, _, _) =>
                    dialogTitles.Add(dialog.Text))
            .Returns(DialogResult.Yes);

        using MainForm form =
            CreateMainForm(coordinator.Object);

        form.ShowInformation(
            "Information message",
            "Information title",
            expectedSessionRevision);

        form.ShowWarning(
            "Warning message",
            "Warning title",
            expectedSessionRevision);

        form.ShowError(
            "Error message",
            "Error title",
            expectedSessionRevision);

        bool documentRemovalConfirmed =
            form.ConfirmRemoval(
                "document.csv",
                expectedSessionRevision);

        bool workspaceRemovalConfirmed =
            form.ConfirmWorkspaceRemoval(
                "Archive",
                expectedSessionRevision);

        Assert.True(documentRemovalConfirmed);
        Assert.True(workspaceRemovalConfirmed);

        Assert.Equal(
            [
                "Information title",
                "Warning title",
                "Error title",
                UiMessages.RemoveDocumentTitle,
                UiMessages.DeleteWorkspace
            ],
            dialogTitles);

        coordinator.Verify(
            x => x.ShowDialog(
                It.IsAny<Form>(),
                expectedSessionRevision,
                form),
            Times.Exactly(5));

        form.Close();
    }

    /// <summary>
    /// Verifies locked-state presentation exposes reauthentication and a cancelled attempt leaves the
    /// application locked.
    /// </summary>
    [Fact]
    public void LockedState_ShowsUnlockAction_AndInvokesReauthenticationDialog()
    {
        var dialogCoordinator =
            new Mock<ISessionBoundDialogCoordinator>();

        var reauthenticationDialog =
            new Mock<IStartupAuthenticationDialogService>();

        reauthenticationDialog
            .Setup(x => x.ShowDialog(It.IsAny<IWin32Window>()))
            .Returns(DialogResult.Cancel);

        using MainForm form =
            CreateMainForm(
                dialogCoordinator.Object,
                reauthenticationDialog.Object);

        StatusStrip statusStrip =
            Assert.Single(form.Controls.OfType<StatusStrip>());

        ToolStripButton unlockButton =
            Assert.Single(
                statusStrip.Items.OfType<ToolStripButton>(),
                item => item.Name == "unlockButton");

        Assert.Equal(
            "unlockButton",
            unlockButton.Name);

        Assert.Equal(
            UiMessages.UnlockDeskVaultButton,
            unlockButton.Text);

        // The action must not be exposed while the session is authenticated.
        Assert.False(unlockButton.Available);

        // A lock exposes the reauthentication route without enabling
        // any protected document or workspace actions.
        form.ShowLockedState();

        Assert.True(unlockButton.Available);
        Assert.True(unlockButton.Enabled);

        unlockButton.PerformClick();

        reauthenticationDialog.Verify(
            x => x.ShowDialog(form),
            Times.Once);

        // Cancelling authentication must leave the application locked.
        Assert.True(unlockButton.Available);
        Assert.True(unlockButton.Enabled);

        // The authenticated presentation hides the reauthentication action.
        form.ShowAuthenticatedState();

        Assert.False(unlockButton.Available);
    }

    /// <summary>
    /// Creates a MainForm with the supplied dialog coordinator and optional authentication and workspace
    /// services.
    /// </summary>
    /// <param name="dialogCoordinator">
    /// The session-bound coordinator used for modal dialogs.
    /// </param>
    /// <param name="reauthenticationDialogService">
    /// The optional service used by the unlock action.
    /// </param>
    /// <param name="workspacePresentationManager">
    /// The optional manager used for workspace presentation.
    /// </param>
    /// <returns>
    /// A configured MainForm instance with isolated test dependencies.
    /// </returns>
    internal static MainForm CreateMainForm(
        ISessionBoundDialogCoordinator dialogCoordinator,
        IStartupAuthenticationDialogService? reauthenticationDialogService = null,
        IWorkspacePresentationManager? workspacePresentationManager = null)
    {
        var applicationInfo =
            new Mock<IApplicationInfoService>();

        applicationInfo
            .SetupGet(x => x.ApplicationName)
            .Returns("DeskVault");

        applicationInfo
            .SetupGet(x => x.Version)
            .Returns("1.0");

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(x => x.GetAllAsync(
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                []);

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var activeWorkspaceRegistry =
            new Mock<IActiveWorkspaceRegistry>();

        var storageService =
            new Mock<IStorageService>();

        var hashService =
            new Mock<IHashService>();

        var importValidator =
            new Mock<IImportDocumentValidator>();

        var searchStore =
            new Mock<IDocumentSearchStore>();

        searchStore
            .Setup(x => x.SearchAsync(
                It.IsAny<SearchDocumentsQuery>(),
                It.IsAny<SearchDocumentsRankingKey?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync(
                []);

        var processingService =
            new Mock<IDocumentProcessingService>();

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    0));

        var userActivityService =
            new Mock<IApplicationUserActivityService>();

        var importDocumentHandler =
            new ImportDocumentHandler(
                importValidator.Object,
                hashService.Object,
                storageService.Object,
                documentRepository.Object,
                NoOpDocumentArtifactCoordinator.Instance,
                NullLogger<ImportDocumentHandler>.Instance);

        var removeDocumentHandler =
            new RemoveDocumentHandler(
                documentRepository.Object,
                workspaceRepository.Object,
                storageService.Object,
                NoOpDocumentArtifactCoordinator.Instance,
                NullLogger<RemoveDocumentHandler>.Instance);

        var listDocumentsHandler =
            new ListDocumentsHandler(
                documentRepository.Object,
                NullLogger<ListDocumentsHandler>.Instance);

        var searchDocumentsRetriever =
            new SearchDocumentsRetriever(
                searchStore.Object,
                new SearchDocumentsRanker(),
                new SearchDocumentsContinuationCodec(),
                NullLogger<SearchDocumentsRetriever>.Instance);

        var searchDocumentsHandler =
            new SearchDocumentsHandler(
                searchDocumentsRetriever);

        var createWorkspaceHandler =
            new CreateWorkspaceHandler(
                documentRepository.Object,
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<CreateWorkspaceHandler>.Instance);

        var deleteWorkspaceHandler =
            new DeleteWorkspaceHandler(
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<DeleteWorkspaceHandler>.Instance);

        var getWorkspacesHandler =
            new GetWorkspacesHandler(
                workspaceRepository.Object);

        var openWorkspaceHandler =
            new OpenWorkspaceHandler(
                documentRepository.Object,
                workspaceRepository.Object,
                activeWorkspaceRegistry.Object,
                NullLogger<OpenWorkspaceHandler>.Instance);

        var closeWorkspaceHandler =
            new CloseWorkspaceHandler(
                activeWorkspaceRegistry.Object,
                NullLogger<CloseWorkspaceHandler>.Instance);

        workspacePresentationManager ??=
            new Mock<IWorkspacePresentationManager>().Object;

        DocumentTextExtractorResolver extractorResolver =
            new([]);

        var presenterFactory =
            new MainFormPresenterFactory(
                new CreateVaultBackupPackageHandler(
                    new Mock<IVaultBackupPackageService>().Object),
                new RestoreVaultHandler(
                    new Mock<IVaultRestoreService>().Object),
                new DeskVaultStartupCoordinator(
                    securitySession.Object,
                    _ => Task.CompletedTask,
                    _ => Task.CompletedTask,
                    Mock.Of<IVaultActiveUseAdmissionService>()),
                importDocumentHandler,
                removeDocumentHandler,
                listDocumentsHandler,
                searchDocumentsHandler,
                createWorkspaceHandler,
                deleteWorkspaceHandler,
                getWorkspacesHandler,
                openWorkspaceHandler,
                closeWorkspaceHandler,
                workspacePresentationManager,
                processingService.Object,
                extractorResolver,
                NullLogger<MainFormPresenter>.Instance,
                Options.Create(
                    new SearchOptions
                    {
                        PageSize = SearchOptions.DefaultPageSize
                    }),
                securitySession.Object);

        return new MainForm(
            applicationInfo.Object,
            securitySession.Object,
            userActivityService.Object,
            presenterFactory,
            NullLogger<MainForm>.Instance,
            dialogCoordinator,
            reauthenticationDialogService ?? new Mock<IStartupAuthenticationDialogService>().Object);
    }

    /// <summary>
    /// Verifies that backup publication uses a native Save File dialog
    /// restricted to the supported encrypted package extension.
    /// </summary>
    [Fact]
    public void CreateVaultBackupSaveFileDialog_UsesSupportedPackageExtensionAndNoOverwritePolicy()
    {
        // Arrange
        using SaveFileDialog dialog =
            MainForm.CreateVaultBackupSaveFileDialog();

        // Assert
        Assert.Equal(
            UiMessages.VaultBackupTitle,
            dialog.Title);

        Assert.Equal(
            UiMessages.SelectVaultBackupSaveFilter,
            dialog.Filter);

        Assert.Equal(
            UiMessages.DefaultVaultBackupFileName,
            dialog.FileName);

        Assert.Equal(1, dialog.FilterIndex);
        Assert.Equal("dvaultbackup", dialog.DefaultExt);
        Assert.True(dialog.AddExtension);
        Assert.True(dialog.CheckPathExists);
        Assert.False(dialog.OverwritePrompt);
        Assert.True(dialog.ValidateNames);
    }

    /// <summary>
    /// Verifies that the restore picker supports both single-file packages
    /// and legacy directory-backed backup manifests.
    /// </summary>
    [Fact]
    public void CreateVaultRestoreBackupOpenFileDialog_OffersPackageAndLegacyManifest()
    {
        // Arrange
        using var dialog =
            MainForm.CreateVaultRestoreBackupOpenFileDialog();

        // Assert
        Assert.Equal(
            UiMessages.SelectVaultRestoreBackupFilter,
            dialog.Filter);

        Assert.Equal(1, dialog.FilterIndex);
        Assert.True(dialog.CheckFileExists);
        Assert.True(dialog.CheckPathExists);
        Assert.False(dialog.Multiselect);

        Assert.Contains("*.dvaultbackup", dialog.Filter);
        Assert.Contains("manifest.json", dialog.Filter);
    }

    /// <summary>
    /// Verifies that restore confirmation explains the replacement and
    /// Windows-account requirements without exposing internal terminology.
    /// </summary>
    [Fact]
    public void ConfirmVaultRestoreMessage_UsesPlainLanguageAndKeepsCriticalWarnings()
    {
        // Arrange
        string message = UiMessages.ConfirmVaultRestoreMessage;

        // Assert
        Assert.Contains(
            "replace everything currently stored in DeskVault",
            message);

        Assert.Contains(
            "same Windows account on this computer",
            message);

        Assert.Contains(
            "different Windows account or on another computer is not supported",
            message);

        Assert.Contains(
            "Do you want to continue?",
            message);

        Assert.Contains("\r\n\r\n", message);

        Assert.DoesNotContain("DPAPI", message);
        Assert.DoesNotContain("CurrentUser", message);
    }

    /// <summary>
    /// Verifies that backup confirmation uses the session-bound dialog coordinator.
    /// </summary>
    [Fact]
    public void ConfirmVaultBackup_UsesSessionBoundCoordinator()
    {
        // Arrange
        const long expectedSessionRevision = 29;

        List<string> dialogTitles = [];

        var coordinator =
            new Mock<ISessionBoundDialogCoordinator>();

        coordinator
            .Setup(x => x.ShowDialog(
                It.IsAny<Form>(),
                expectedSessionRevision,
                It.IsAny<IWin32Window?>()))
            .Callback<Form, long, IWin32Window?>(
                (dialog, _, _) => dialogTitles.Add(dialog.Text))
            .Returns(DialogResult.Yes);

        using MainForm form = CreateMainForm(coordinator.Object);

        // Act
        bool confirmed = form.ConfirmVaultBackup(expectedSessionRevision);

        // Assert
        Assert.True(confirmed);

        Assert.Equal(
            UiMessages.VaultBackupTitle,
            Assert.Single(dialogTitles));

        coordinator.Verify(
            x => x.ShowDialog(
                It.IsAny<Form>(),
                expectedSessionRevision,
                form),
            Times.Once);
    }

    /// <summary>
    /// Verifies that backup confirmation explains the encryption,
    /// restore-account requirement and safe-storage recommendation
    /// in language intended for end users.
    /// </summary>
    [Fact]
    public void ConfirmVaultBackupMessage_UsesPlainLanguageAndExplainsRestoreRequirement()
    {
        // Arrange
        string message = UiMessages.ConfirmVaultBackupMessage;

        // Assert
        Assert.Contains(
            "encrypted backup of everything currently stored in your vault",
            message);

        Assert.Contains(
            "same Windows account on this computer",
            message);

        Assert.Contains(
            "Keep the backup file somewhere safe.",
            message);

        Assert.Contains(
            "Do you want to continue?",
            message);

        Assert.Contains("\r\n\r\n", message);

        Assert.DoesNotContain("DPAPI", message);
        Assert.DoesNotContain("CurrentUser", message);
    }
}
