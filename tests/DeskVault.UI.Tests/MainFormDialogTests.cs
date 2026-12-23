using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Extraction;
using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Application.Documents.Queries.ReconcileDocumentArtifacts;
using DeskVault.Application.Documents.Queries.SearchDocuments;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Application.Workspaces.Commands.CloseWorkspace;
using DeskVault.Application.Workspaces.Commands.CreateWorkspace;
using DeskVault.Application.Workspaces.Commands.DeleteWorkspace;
using DeskVault.Application.Workspaces.Commands.OpenWorkspace;
using DeskVault.Application.Workspaces.Queries.GetWorkspaces;
using DeskVault.UI.Forms;
using DeskVault.UI.Hosting;
using DeskVault.UI.Mappers;
using DeskVault.UI.Presenters;
using DeskVault.UI.Resources;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Tests.TestDoubles;
using DeskVault.UI.Views;
using Microsoft.Extensions.DependencyInjection;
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
    /// Verifies the production host resolves the MainForm presenter factory
    /// with the Application health-assessment handler registered by AddApplication.
    /// </summary>
    [Fact]
    public void HostConfigurator_ResolvesMainFormPresenterFactoryWithHealthAssessmentHandler()
    {
        // Arrange
        using var host = HostConfigurator.Build();

        // Act
        IMainFormPresenterFactory presenterFactory =
            host.Services.GetRequiredService<IMainFormPresenterFactory>();

        // Assert
        Assert.IsType<MainFormPresenterFactory>(presenterFactory);
    }

    /// <summary>
    /// Creates an isolated health-assessment handler for presenter and view tests.
    /// The reconciliation inventory and startup observations remain empty, while tests
    /// may supply deterministic health sources.
    /// </summary>
    /// <param name="securitySession">The authoritative session used by the health handler.</param>
    /// <param name="healthCheckSources">Optional isolated health sources used by lifecycle tests.</param>
    /// <returns>A health handler with the supplied sources, empty reconciliation inventory and empty startup observations.</returns>
    internal static AssessVaultHealthHandler CreateAssessVaultHealthHandler(
        IApplicationSecuritySession securitySession,
        IEnumerable<IVaultHealthCheckSource>? healthCheckSources = null)
    {
        ArgumentNullException.ThrowIfNull(securitySession);

        var documentRepository =
            new Mock<IDocumentRepository>();

        documentRepository
            .Setup(repository => repository.GetPageAsync(
                It.IsAny<DocumentPageCursor?>(),
                It.IsAny<int>(),
                It.IsAny<CancellationToken>()))
            .ReturnsAsync([]);

        var startupObservationReader =
            new Mock<IVaultStartupObservationReader>();

        startupObservationReader
            .Setup(reader => reader.ReadAll())
            .Returns([]);

        var reconciliationHandler =
            new ReconcileDocumentArtifactsHandler(
                documentRepository.Object,
                new EmptyDocumentArtifactEnumerator(),
                Mock.Of<IDocumentReader>(),
                Mock.Of<IStorageService>(),
                new DocumentProcessingOptions(),
                NullLogger<ReconcileDocumentArtifactsHandler>.Instance,
                Mock.Of<IDocumentArtifactCoordinator>());

        return new AssessVaultHealthHandler(
            healthCheckSources ?? [],
            reconciliationHandler,
            startupObservationReader.Object,
            securitySession,
            NullLogger<AssessVaultHealthHandler>.Instance);
    }

    /// <summary>
    /// Verifies results are displayed through the session-bound coordinator
    /// and disposed before the Presenter receives the Check again decision.
    /// </summary>
    [Fact]
    public void ShowVaultHealthResults_WhenCoordinatorReturnsRetry_DisposesResultsBeforeReturning()
    {
        // Arrange
        const long expectedSessionRevision = 17;

        Form shownDialog = null!;

        var coordinator =
            new Mock<ISessionBoundDialogCoordinator>(MockBehavior.Strict);

        coordinator
            .Setup(dialogCoordinator => dialogCoordinator.ShowDialog(
                It.IsAny<Form>(),
                expectedSessionRevision,
                It.IsAny<IWin32Window?>()))
            .Callback<Form, long, IWin32Window?>(
                (dialog, _, _) => shownDialog = dialog)
            .Returns(DialogResult.Retry);

        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(
                [],
                []);

        VaultHealthResultsViewData viewModel =
            VaultHealthPresentationMapper.Map(assessment);

        using MainForm form =
            CreateMainForm(coordinator.Object);

        // Act
        bool checkAgain =
            form.ShowVaultHealthResults(
                viewModel,
                expectedSessionRevision);

        // Assert
        Assert.True(checkAgain);

        VaultHealthResultsDialog resultsDialog =
            Assert.IsType<VaultHealthResultsDialog>(shownDialog);

        // The results Form is disposed before the view method returns to the Presenter.
        Assert.True(resultsDialog.IsDisposed);

        coordinator.Verify(dialogCoordinator => dialogCoordinator.ShowDialog(
            resultsDialog,
            expectedSessionRevision,
            form),
            Times.Once);
    }

    /// <summary>
    /// Verifies a session-revocation cancellation never becomes a Check again request.
    /// </summary>
    [Fact]
    public void ShowVaultHealthResults_WhenCoordinatorCancels_ReturnsFalse()
    {
        // Arrange
        const long expectedSessionRevision = 18;

        var coordinator =
            new Mock<ISessionBoundDialogCoordinator>(MockBehavior.Strict);

        coordinator
            .Setup(dialogCoordinator => dialogCoordinator.ShowDialog(
                It.IsAny<Form>(),
                expectedSessionRevision,
                It.IsAny<IWin32Window?>()))
            .Returns(DialogResult.Cancel);

        VaultHealthAssessment assessment =
            VaultHealthAssessmentAggregator.Aggregate(
                [],
                []);

        VaultHealthResultsViewData viewModel =
            VaultHealthPresentationMapper.Map(assessment);

        using MainForm form =
            CreateMainForm(coordinator.Object);

        // Act
        bool checkAgain =
            form.ShowVaultHealthResults(
                viewModel,
                expectedSessionRevision);

        // Assert
        Assert.False(checkAgain);
    }

    /// <summary>
    /// Verifies a results dialog cannot replace clipboard contents after its
    /// originating security session changes or its authorized revision becomes stale.
    /// </summary>
    [Theory]
    [InlineData(ApplicationSecuritySessionState.Locked)]
    [InlineData(ApplicationSecuritySessionState.Unavailable)]
    [InlineData(ApplicationSecuritySessionState.Authenticated)]
    public void ShowVaultHealthResults_WhenSessionChangesBeforeCopy_DoesNotReplaceClipboard(
        ApplicationSecuritySessionState sessionStateAfterChange)
    {
        RunOnStaThread(() =>
        {
            const long expectedSessionRevision = 27;
            const string existingClipboardText = "existing clipboard sentinel";

            IDataObject? originalClipboardData =
                Clipboard.GetDataObject();

            try
            {
                Clipboard.SetText(existingClipboardText);

                ApplicationSecuritySessionSnapshot currentSnapshot =
                    new(
                        ApplicationSecuritySessionState.Authenticated,
                        expectedSessionRevision);

                var securitySession =
                    new Mock<IApplicationSecuritySession>();

                securitySession
                    .SetupGet(session => session.CurrentSnapshot)
                    .Returns(() => currentSnapshot);

                string? copyStatus = null;

                var coordinator =
                    new Mock<ISessionBoundDialogCoordinator>(MockBehavior.Strict);

                coordinator
                    .Setup(dialogCoordinator => dialogCoordinator.ShowDialog(
                        It.IsAny<Form>(),
                        expectedSessionRevision,
                        It.IsAny<IWin32Window?>()))
                    .Callback<Form, long, IWin32Window?>(
                        (dialog, _, _) =>
                        {
                            var resultsDialog =
                                Assert.IsType<VaultHealthResultsDialog>(dialog);

                            resultsDialog.Show();
                            System.Windows.Forms.Application.DoEvents();

                            // Invalidate the initiating session while the
                            // results dialog is still open.
                            currentSnapshot =
                                new ApplicationSecuritySessionSnapshot(
                                    sessionStateAfterChange,
                                    expectedSessionRevision + 1);

                            Button copyButton =
                                Assert.IsType<Button>(
                                    Assert.Single(
                                        resultsDialog.Controls.Find(
                                            "copyDiagnosticSummaryButton",
                                            searchAllChildren: true)));

                            copyButton.PerformClick();
                            System.Windows.Forms.Application.DoEvents();

                            Label copyStatusLabel =
                                Assert.IsType<Label>(
                                    Assert.Single(
                                        resultsDialog.Controls.Find(
                                            "copyStatusLabel",
                                            searchAllChildren: true)));

                            copyStatus = copyStatusLabel.Text;

                            resultsDialog.Close();
                        })
                    .Returns(DialogResult.Cancel);

                VaultHealthAssessment assessment =
                    VaultHealthAssessmentAggregator.Aggregate(
                        [],
                        []);

                VaultHealthResultsViewData viewModel =
                    VaultHealthPresentationMapper.Map(assessment);

                using MainForm form =
                    CreateMainForm(
                        coordinator.Object,
                        applicationSecuritySession: securitySession);

                // Act
                bool checkAgain =
                    form.ShowVaultHealthResults(
                        viewModel,
                        expectedSessionRevision);

                // Assert
                Assert.False(checkAgain);

                Assert.Equal(
                    UiMessages.VaultHealthResultsCopyFailedStatus,
                    copyStatus);

                Assert.Equal(
                    existingClipboardText,
                    Clipboard.GetText());

                coordinator.Verify(dialogCoordinator => dialogCoordinator.ShowDialog(
                    It.IsAny<Form>(),
                    expectedSessionRevision,
                    form),
                    Times.Once);
            }
            finally
            {
                if (originalClipboardData is null)
                {
                    Clipboard.Clear();
                }
                else
                {
                    Clipboard.SetDataObject(
                        originalClipboardData,
                        copy: true);
                }
            }
        });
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
    /// <param name="applicationSecuritySession">
    /// An optional mutable session mock used to exercise session transitions.
    /// </param>
    /// <returns>
    /// A configured MainForm instance with isolated test dependencies.
    /// </returns>
    internal static MainForm CreateMainForm(
        ISessionBoundDialogCoordinator dialogCoordinator,
        IStartupAuthenticationDialogService? reauthenticationDialogService = null,
        IWorkspacePresentationManager? workspacePresentationManager = null,
        Mock<IApplicationSecuritySession>? applicationSecuritySession = null)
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
            applicationSecuritySession ?? new Mock<IApplicationSecuritySession>();

        if (applicationSecuritySession is null)
        {
            securitySession
                .SetupGet(x => x.CurrentSnapshot)
                .Returns(
                    new ApplicationSecuritySessionSnapshot(
                        ApplicationSecuritySessionState.Authenticated,
                        0));
        }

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
                CreateAssessVaultHealthHandler(securitySession.Object),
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

    /// <summary>
    /// Supplies an empty artifact inventory for isolated health-assessment tests.
    /// </summary>
    private sealed class EmptyDocumentArtifactEnumerator : IDocumentArtifactEnumerator
    {
        /// <inheritdoc />
        public bool ExistsForDocument(Guid documentId)
        {
            return false;
        }

        /// <inheritdoc />
        public async IAsyncEnumerable<string> EnumerateIncrementallyAsync(
            [System.Runtime.CompilerServices.EnumeratorCancellation]
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await Task.CompletedTask;
            yield break;
        }
    }
    /// <summary>
    /// Executes a synchronous WinForms test action on a dedicated STA thread.
    /// </summary>
    /// <param name="action">The test action to execute.</param>
    private static void RunOnStaThread(Action action)
    {
        ArgumentNullException.ThrowIfNull(action);

        Exception? capturedException = null;

        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception exception)
            {
                capturedException = exception;
            }
        });

        thread.SetApartmentState(
            ApartmentState.STA);

        thread.Start();
        thread.Join();

        if (capturedException is not null)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo
                .Capture(capturedException)
                .Throw();
        }
    }
}
