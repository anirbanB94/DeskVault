using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Queries.GetDocument;
using DeskVault.Application.Documents.Queries.OpenDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.UI.Forms;
using DeskVault.UI.Presenters;
using DeskVault.UI.Resources;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Services.Workspace;
using DeskVault.UI.Tests.TestDoubles;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Reflection;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies workspace view rendering, navigation, document hosting, and form ownership behavior.
/// </summary>
public sealed class WorkspaceViewFormTests
{
    /// <summary>
    /// Verifies persistent workspace identity and its available workspace actions are rendered.
    /// </summary>
    [Fact]
    public void SetWorkspaceIdentity_RendersPersistentIdentityAndWorkspaceActions()
    {
        // Arrange
        using var form = new WorkspaceViewForm();

        const string workspaceName = "Project Alpha";
        const string workspaceDescription = "Customer onboarding";

        // Act
        form.SetWorkspaceIdentity(
            workspaceName,
            workspaceDescription);

        // Assert
        Assert.Equal(
            workspaceName,
            GetControl<Label>(form, "workspaceTitleLabel").Text);

        Assert.Equal(
            workspaceDescription,
            GetControl<Label>(form, "workspaceMetadataLabel").Text);

        Assert.Equal(
            UiMessages.BackToWorkspaces,
            GetControl<Button>(form, "backButton").Text);

        Assert.Equal(
            [
                "documentInformationMenuItem",
            "addDocumentsMenuItem",
            "removeDocumentsMenuItem",
            "updateWorkspaceDetailsMenuItem",
            "deleteWorkspaceMenuItem",
            "workspaceMenuSeparator",
            "viewMenuItem",
            "viewMenuSeparator",
            "closeWorkspaceMenuItem"
            ],
            GetWorkspaceMenuItemNames(form));
    }

    /// <summary>
    /// Verifies temporary document identity and its available temporary workspace actions are rendered.
    /// </summary>
    [Fact]
    public void SetTemporaryDocumentPresentation_RendersDocumentIdentityAndTemporaryActions()
    {
        // Arrange
        using var form = new WorkspaceViewForm();

        const string documentFileName = "report.csv";

        // Act
        form.SetTemporaryDocumentPresentation(
            documentFileName);

        // Assert
        Assert.Equal(
            documentFileName,
            GetControl<Label>(form, "workspaceTitleLabel").Text);

        Assert.Equal(
            UiMessages.TemporaryWorkspace,
            GetControl<Label>(form, "workspaceMetadataLabel").Text);

        Assert.Equal(
            UiMessages.BackToDocuments,
            GetControl<Button>(form, "backButton").Text);

        Assert.Equal(
            [
                "documentInformationMenuItem",
            "updateWorkspaceDetailsMenuItem",
            "temporaryMenuSeparator",
            "removeDocumentsMenuItem",
            "closeWorkspaceMenuItem"
            ],
            GetWorkspaceMenuItemNames(form));
    }

    /// <summary>
    /// Verifies navigation menu selections raise the corresponding navigation-mode change events.
    /// </summary>
    [Fact]
    public void PersistentWorkspace_NavigationMenu_ForwardsNavigationModeChanges()
    {
        // Arrange
        using var form = new WorkspaceViewForm();

        form.SetWorkspaceIdentity(
            "Project Alpha",
            null);

        List<WorkspacePresentationNavigationMode> observedModes = [];

        form.NavigationModeChanged +=
            (_, e) => observedModes.Add(e.NavigationMode);

        // Act
        GetMenuItem(form, "sidebarMenuItem").PerformClick();

        GetMenuItem(form, "tabsMenuItem").PerformClick();

        // Assert
        Assert.Equal(
            [
                WorkspacePresentationNavigationMode.Sidebar,
                WorkspacePresentationNavigationMode.Tabs
            ],
            observedModes);
    }

    /// <summary>
    /// Verifies the selected sidebar navigation mode is preserved when the form is hidden and shown again.
    /// </summary>
    [Fact]
    public void WorkspaceViewForm_WhenHiddenAndShownAgain_PreservesSidebarNavigationMode()
    {
        // Arrange
        using var form = new WorkspaceViewForm();

        form.SetWorkspaceIdentity(
            "Workspace",
            null);

        Panel tabsPanel =
            GetControl<Panel>(
                form,
                "documentTabsPanel");

        Panel sidebarPanel =
            GetControl<Panel>(
                form,
                "documentSidebarPanel");

        form.Show();

        form.SetNavigationMode(
            WorkspacePresentationNavigationMode.Sidebar);

        // Act
        form.Hide();
        form.Show();

        // Assert
        Assert.True(sidebarPanel.Visible);
        Assert.False(tabsPanel.Visible);
    }

    /// <summary>
    /// Verifies persistent workspace menu selections forward the corresponding workspace requests.
    /// </summary>
    [Fact]
    public void PersistentWorkspace_MenuActions_ForwardWorkspaceRequests()
    {
        // Arrange
        using var form = new WorkspaceViewForm();

        form.SetWorkspaceIdentity(
            "Project Alpha",
            null);

        List<string> observedRequests = [];

        form.AddDocumentsRequested +=
            (_, _) => observedRequests.Add(nameof(form.AddDocumentsRequested));

        form.RemoveDocumentsRequested +=
            (_, _) => observedRequests.Add(nameof(form.RemoveDocumentsRequested));

        form.RemoveDocumentRequested +=
            (_, _) => observedRequests.Add(nameof(form.RemoveDocumentRequested));

        form.UpdateWorkspaceDetailsRequested +=
            (_, _) => observedRequests.Add(nameof(form.UpdateWorkspaceDetailsRequested));

        form.SaveAsWorkspaceRequested +=
            (_, _) => observedRequests.Add(nameof(form.SaveAsWorkspaceRequested));

        form.DeleteWorkspaceRequested +=
            (_, _) => observedRequests.Add(nameof(form.DeleteWorkspaceRequested));

        form.CloseWorkspaceRequested +=
            (_, _) => observedRequests.Add(nameof(form.CloseWorkspaceRequested));

        form.CloseDocumentRequested +=
            (_, _) => observedRequests.Add(nameof(form.CloseDocumentRequested));

        // Act
        GetMenuItem(form, "addDocumentsMenuItem").PerformClick();
        GetMenuItem(form, "removeDocumentsMenuItem").PerformClick();
        GetMenuItem(form, "updateWorkspaceDetailsMenuItem").PerformClick();
        GetMenuItem(form, "deleteWorkspaceMenuItem").PerformClick();
        GetMenuItem(form, "closeWorkspaceMenuItem").PerformClick();

        // Assert
        Assert.Equal(
            [
                nameof(form.AddDocumentsRequested),
                nameof(form.RemoveDocumentsRequested),
                nameof(form.UpdateWorkspaceDetailsRequested),
                nameof(form.DeleteWorkspaceRequested),
                nameof(form.CloseWorkspaceRequested)
            ],
            observedRequests);
    }

    /// <summary>
    /// Verifies temporary workspace menu selections forward the supported document and workspace requests.
    /// </summary>
    [Fact]
    public void TemporaryWorkspace_MenuActions_ForwardTemporaryDocumentRequests()
    {
        // Arrange
        using var form = new WorkspaceViewForm();

        form.SetTemporaryDocumentPresentation(
            "report.csv");

        List<string> observedRequests = [];

        form.AddDocumentsRequested +=
            (_, _) => observedRequests.Add(nameof(form.AddDocumentsRequested));

        form.RemoveDocumentsRequested +=
            (_, _) => observedRequests.Add(nameof(form.RemoveDocumentsRequested));

        form.RemoveDocumentRequested +=
            (_, _) => observedRequests.Add(nameof(form.RemoveDocumentRequested));

        form.UpdateWorkspaceDetailsRequested +=
            (_, _) => observedRequests.Add(nameof(form.UpdateWorkspaceDetailsRequested));

        form.SaveAsWorkspaceRequested +=
            (_, _) => observedRequests.Add(nameof(form.SaveAsWorkspaceRequested));

        form.DocumentInformationRequested +=
            (_, _) => observedRequests.Add(nameof(form.DocumentInformationRequested));

        form.DeleteWorkspaceRequested +=
            (_, _) => observedRequests.Add(nameof(form.DeleteWorkspaceRequested));

        form.CloseWorkspaceRequested +=
            (_, _) => observedRequests.Add(nameof(form.CloseWorkspaceRequested));

        form.CloseDocumentRequested +=
            (_, _) => observedRequests.Add(nameof(form.CloseDocumentRequested));

        // Act
        GetMenuItem(form, "_documentInformationMenuItem").PerformClick();
        GetMenuItem(form, "removeDocumentsMenuItem").PerformClick();
        GetMenuItem(form, "updateWorkspaceDetailsMenuItem").PerformClick();
        GetMenuItem(form, "closeWorkspaceMenuItem").PerformClick();

        // Assert
        Assert.Equal(
            [
                nameof(form.DocumentInformationRequested),
                nameof(form.RemoveDocumentRequested),
                nameof(form.SaveAsWorkspaceRequested),
                nameof(form.CloseDocumentRequested)
            ],
            observedRequests);
    }

    /// <summary>
    /// Verifies a document presentation retains the same hosted form instance when moved between tabs and sidebar navigation.
    /// </summary>
    [Fact]
    public void AddActivateAndMoveDocumentPresentation_UsesSameGenericFormInstanceAcrossTabsAndSidebar()
    {
        // Arrange
        using var workspaceView = new WorkspaceViewForm();

        Guid documentId = Guid.NewGuid();

        var documentForm = new TestDocumentViewForm();

        using WorkspaceDocumentPresentation presentation =
            CreateDocumentPresentation(
                documentId,
                documentForm);

        TabControl tabControl =
            GetControl<TabControl>(
                workspaceView,
                "documentTabControl");

        Panel sidebarContentPanel =
            GetControl<Panel>(
                workspaceView,
                "documentSidebarContentPanel");

        // Act
        workspaceView.AddDocumentPresentation(
            presentation.DocumentId,
            presentation.FileName,
            presentation.HostedForm);

        TabPage tabPage =
            Assert.Single(
                tabControl.TabPages.Cast<TabPage>());

        // Assert: initial tab hosting uses the generic Form instance.
        Assert.Same(
            documentForm,
            Assert.Single(
                tabPage.Controls.OfType<Form>()));

        Assert.Same(
            documentForm,
            presentation.HostedForm);

        Assert.Same(
            tabPage,
            documentForm.Parent);

        // Act: activate and move the document into sidebar hosting.
        Assert.True(
            workspaceView.ActivateDocumentPresentation(
                documentId));

        workspaceView.SetNavigationMode(
            WorkspacePresentationNavigationMode.Sidebar);

        // Assert: the same Form instance is hosted in the sidebar.
        Assert.Same(
            documentForm,
            Assert.Single(
                sidebarContentPanel.Controls.OfType<Form>()));

        Assert.Same(
            sidebarContentPanel,
            documentForm.Parent);

        // Act: return to tab hosting.
        workspaceView.SetNavigationMode(
            WorkspacePresentationNavigationMode.Tabs);

        // Assert: the original Form instance returns to the original tab.
        Assert.Same(
            documentForm,
            Assert.Single(
                tabPage.Controls.OfType<Form>()));

        Assert.Same(
            tabPage,
            documentForm.Parent);
    }

    /// <summary>
    /// Verifies implicit document selection does not raise activation while explicit user selection raises the activation event.
    /// </summary>
    [Fact]
    public void AddDocumentPresentation_SuppressesImplicitSelectionButUserSelectionRaisesDocumentActivated()
    {
        // Arrange
        using var workspaceView = new WorkspaceViewForm();

        workspaceView.Show();

        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        using WorkspaceDocumentPresentation firstPresentation =
            CreateDocumentPresentation(
                firstDocumentId,
                new TestDocumentViewForm());

        using WorkspaceDocumentPresentation secondPresentation =
            CreateDocumentPresentation(
                secondDocumentId,
                new TestDocumentViewForm());

        var activatedDocumentIds = new List<Guid>();

        workspaceView.DocumentActivated +=
            (_, args) => activatedDocumentIds.Add(args.DocumentId);

        TabControl tabControl =
            GetControl<TabControl>(
                workspaceView,
                "documentTabControl");

        // Act
        workspaceView.AddDocumentPresentation(
            firstPresentation.DocumentId,
            firstPresentation.FileName,
            firstPresentation.HostedForm);

        workspaceView.AddDocumentPresentation(
            secondPresentation.DocumentId,
            secondPresentation.FileName,
            secondPresentation.HostedForm);

        // Assert
        Assert.Empty(activatedDocumentIds);

        // Act
        tabControl.SelectedIndex = 1;

        // Assert
        Assert.Equal(
            [secondDocumentId],
            activatedDocumentIds);
    }

    /// <summary>
    /// Verifies removing the selected tab does not raise an activation event for its implicitly selected replacement.
    /// </summary>
    [Fact]
    public void RemoveDocumentPresentation_WhenRemovingSelectedTab_DoesNotRaiseDocumentActivatedForImplicitReplacement()
    {
        // Arrange
        using var workspaceView = new WorkspaceViewForm();

        workspaceView.Show();

        Guid firstDocumentId = Guid.NewGuid();
        Guid secondDocumentId = Guid.NewGuid();

        using WorkspaceDocumentPresentation firstPresentation =
            CreateDocumentPresentation(
                firstDocumentId,
                new TestDocumentViewForm());

        using WorkspaceDocumentPresentation secondPresentation =
            CreateDocumentPresentation(
                secondDocumentId,
                new TestDocumentViewForm());

        List<Guid> activatedDocumentIds = [];

        workspaceView.DocumentActivated +=
            (_, args) => activatedDocumentIds.Add(args.DocumentId);

        TabControl tabControl =
            GetControl<TabControl>(
                workspaceView,
                "documentTabControl");

        workspaceView.AddDocumentPresentation(
            firstPresentation.DocumentId,
            firstPresentation.FileName,
            firstPresentation.HostedForm);

        workspaceView.AddDocumentPresentation(
            secondPresentation.DocumentId,
            secondPresentation.FileName,
            secondPresentation.HostedForm);

        // Act: select the second tab as the user.
        tabControl.SelectedIndex = 1;

        Assert.Equal(
            [secondDocumentId],
            activatedDocumentIds);

        // Removing the selected tab implicitly selects the first tab.
        bool removed =
            workspaceView.RemoveDocumentPresentation(secondDocumentId);

        // Assert
        Assert.True(removed);
        Assert.Single(tabControl.TabPages);

        Assert.Equal(
            [secondDocumentId],
            activatedDocumentIds);
    }

    /// <summary>
    /// Verifies removing a tab detaches its hosted form without disposing the form owned by its presentation.
    /// </summary>
    [Fact]
    public void RemoveDocumentPresentation_WhenHostedInTabs_DetachesWithoutDisposingOwnedForm()
    {
        // Arrange
        using var workspaceView = new WorkspaceViewForm();

        Guid documentId = Guid.NewGuid();

        var documentForm = new TestDocumentViewForm();

        using WorkspaceDocumentPresentation presentation =
            CreateDocumentPresentation(
                documentId,
                documentForm);

        TabControl tabControl =
            GetControl<TabControl>(
                workspaceView,
                "documentTabControl");

        workspaceView.AddDocumentPresentation(
            presentation.DocumentId,
            presentation.FileName,
            presentation.HostedForm);

        TabPage tabPage =
            Assert.Single(tabControl.TabPages.Cast<TabPage>());

        Assert.Same(tabPage, documentForm.Parent);

        // Act
        bool removed =
            workspaceView.RemoveDocumentPresentation(documentId);

        // Assert
        Assert.True(removed);
        Assert.Empty(tabControl.TabPages);
        Assert.Null(documentForm.Parent);

        // The workspace view detached the Form but did not dispose it.
        Assert.False(documentForm.IsDisposed);

        // The owning presentation remains responsible for disposal.
        presentation.Dispose();

        Assert.True(documentForm.IsDisposed);
    }

    /// <summary>
    /// Verifies a hosting failure after parenting rolls back the attachment without disposing the owned form.
    /// </summary>
    [Fact]
    public void AddDocumentPresentation_WhenHostingFailsAfterParenting_RollsBackWithoutDisposingOwnedForm()
    {
        // Arrange
        using var workspaceView = new WorkspaceViewForm();

        Guid documentId = Guid.NewGuid();

        var documentForm = new TestDocumentViewForm(
            throwWhenParented: true);

        using WorkspaceDocumentPresentation presentation =
            CreateDocumentPresentation(
                documentId,
                documentForm);

        TabControl tabControl =
            GetControl<TabControl>(
                workspaceView,
                "documentTabControl");

        // Act
        InvalidOperationException exception =
            Assert.Throws<InvalidOperationException>(
                () => workspaceView.AddDocumentPresentation(
                    presentation.DocumentId,
                    presentation.FileName,
                    presentation.HostedForm));

        // Assert: the original hosting failure is preserved.
        Assert.Equal(
            "Document hosting failed.",
            exception.Message);

        // No partial tab or hosted Form remains.
        Assert.Empty(tabControl.TabPages);
        Assert.Null(documentForm.Parent);

        // The workspace view did not dispose the Form.
        Assert.False(documentForm.IsDisposed);

        // The failed hosting attempt left no registry entry.
        Assert.False(
            workspaceView.RemoveDocumentPresentation(
                documentId));

        // The owning presentation remains responsible for disposal.
        presentation.Dispose();

        Assert.True(documentForm.IsDisposed);
    }

    /// <summary>
    /// Verifies removing a sidebar presentation detaches its hosted generic form.
    /// </summary>
    [Fact]
    public void RemoveDocumentPresentation_WhenHostedInSidebar_RemovesGenericForm()
    {
        // Arrange
        using var workspaceView = new WorkspaceViewForm();

        Guid documentId = Guid.NewGuid();

        var documentForm = new TestDocumentViewForm();

        using WorkspaceDocumentPresentation presentation =
            CreateDocumentPresentation(
                documentId,
                documentForm);

        TabControl tabControl =
            GetControl<TabControl>(
                workspaceView,
                "documentTabControl");

        Panel sidebarContentPanel =
            GetControl<Panel>(
                workspaceView,
                "documentSidebarContentPanel");

        workspaceView.AddDocumentPresentation(
            presentation.DocumentId,
            presentation.FileName,
            presentation.HostedForm);

        Assert.True(
            workspaceView.ActivateDocumentPresentation(
                documentId));

        workspaceView.SetNavigationMode(
            WorkspacePresentationNavigationMode.Sidebar);

        Assert.Same(
            sidebarContentPanel,
            documentForm.Parent);

        // Act
        bool removed =
            workspaceView.RemoveDocumentPresentation(
                documentId);

        // Assert
        Assert.True(removed);
        Assert.Empty(tabControl.TabPages);

        Assert.DoesNotContain(
            documentForm,
            sidebarContentPanel.Controls.Cast<Control>());

        Assert.Null(documentForm.Parent);

        // The hosted Form must remain alive after workspace removal.
        Assert.False(documentForm.IsDisposed);

        // Its owning presentation performs the actual disposal.
        presentation.Dispose();

        Assert.True(documentForm.IsDisposed);
    }

    /// <summary>
    /// Verifies clearing presentation detaches forms hosted in tabs and sidebar without disposing their owning presentations.
    /// </summary>
    [Fact]
    public void ClearPresentation_WhenDocumentsAreHostedAcrossTabsAndSidebar_DetachesWithoutDisposingOwnedForms()
    {
        // Arrange
        using var workspaceView = new WorkspaceViewForm();

        Guid tabDocumentId = Guid.NewGuid();
        Guid sidebarDocumentId = Guid.NewGuid();

        var tabDocumentForm = new TestDocumentViewForm();
        var sidebarDocumentForm = new TestDocumentViewForm();

        using WorkspaceDocumentPresentation tabPresentation =
            CreateDocumentPresentation(
                tabDocumentId,
                tabDocumentForm);

        using WorkspaceDocumentPresentation sidebarPresentation =
            CreateDocumentPresentation(
                sidebarDocumentId,
                sidebarDocumentForm);

        TabControl tabControl =
            GetControl<TabControl>(
                workspaceView,
                "documentTabControl");

        Panel sidebarContentPanel =
            GetControl<Panel>(
                workspaceView,
                "documentSidebarContentPanel");

        workspaceView.AddDocumentPresentation(
            tabPresentation.DocumentId,
            tabPresentation.FileName,
            tabPresentation.HostedForm);

        workspaceView.AddDocumentPresentation(
            sidebarPresentation.DocumentId,
            sidebarPresentation.FileName,
            sidebarPresentation.HostedForm);

        // Move one document into Sidebar while keeping the other in Tabs.
        Assert.True(
            workspaceView.ActivateDocumentPresentation(
                sidebarDocumentId));

        workspaceView.SetNavigationMode(
            WorkspacePresentationNavigationMode.Sidebar);

        Assert.Contains(
            tabDocumentForm,
            tabControl.TabPages
                .Cast<TabPage>()
                .SelectMany(page => page.Controls.OfType<Form>()));

        Assert.Same(
            sidebarContentPanel,
            sidebarDocumentForm.Parent);

        // Act
        workspaceView.ClearPresentation();

        // Assert: all workspace-owned containers are cleared.
        Assert.Empty(tabControl.TabPages);
        Assert.Empty(sidebarContentPanel.Controls);

        // Both document Forms are detached.
        Assert.Null(tabDocumentForm.Parent);
        Assert.Null(sidebarDocumentForm.Parent);

        // Neither Form was disposed by the workspace view.
        Assert.False(tabDocumentForm.IsDisposed);
        Assert.False(sidebarDocumentForm.IsDisposed);

        // The individual presentation owners remain responsible for disposal.
        tabPresentation.Dispose();
        sidebarPresentation.Dispose();

        Assert.True(tabDocumentForm.IsDisposed);
        Assert.True(sidebarDocumentForm.IsDisposed);
    }

    /// <summary>
    /// Gets the names of the items displayed in the workspace context menu.
    /// </summary>
    /// <param name="form">The workspace form whose menu is inspected.</param>
    /// <returns>The names of the workspace menu items in display order.</returns>
    private static string[] GetWorkspaceMenuItemNames(
        WorkspaceViewForm form)
    {
        FieldInfo? field =
            typeof(WorkspaceViewForm).GetField(
                "workspaceContextMenu",
                BindingFlags.Instance |
                BindingFlags.NonPublic);

        Assert.NotNull(field);

        ContextMenuStrip? menu =
            field!.GetValue(form) as ContextMenuStrip;

        Assert.NotNull(menu);

        return [.. menu!.Items
            .Cast<ToolStripItem>()
            .Select(static item => item.Name ?? string.Empty)];
    }

    /// <summary>
    /// Gets a named control from the workspace form.
    /// </summary>
    /// <typeparam name="T">The expected control type.</typeparam>
    /// <param name="form">The workspace form containing the control.</param>
    /// <param name="fieldName">The name of the private control field.</param>
    /// <returns>The control matching the requested type and field name.</returns>
    private static T GetControl<T>(
        WorkspaceViewForm form,
        string fieldName)
        where T : Control
    {
        FieldInfo? field =
            typeof(WorkspaceViewForm).GetField(
                fieldName,
                BindingFlags.Instance |
                BindingFlags.NonPublic);

        Assert.NotNull(field);

        T? control =
            field!.GetValue(form) as T;

        Assert.NotNull(control);

        return control!;
    }

    /// <summary>
    /// Gets a named menu item from the workspace context menu.
    /// </summary>
    /// <param name="form">The workspace form containing the menu item.</param>
    /// <param name="fieldName">The name of the private menu-item field.</param>
    /// <returns>The menu item matching the supplied field name.</returns>
    private static ToolStripMenuItem GetMenuItem(
        WorkspaceViewForm form,
        string fieldName)
    {
        FieldInfo? field =
            typeof(WorkspaceViewForm).GetField(
                fieldName,
                BindingFlags.Instance |
                BindingFlags.NonPublic);

        Assert.NotNull(field);

        ToolStripMenuItem? menuItem =
            field!.GetValue(form) as ToolStripMenuItem;

        Assert.NotNull(menuItem);

        return menuItem!;
    }

    /// <summary>
    /// Creates a workspace document presentation with isolated Application dependencies.
    /// </summary>
    /// <param name="documentId">The identity assigned to the document presentation.</param>
    /// <param name="documentView">The document view hosted by the presentation.</param>
    /// <returns>A document presentation configured for workspace hosting tests.</returns>
    private static WorkspaceDocumentPresentation CreateDocumentPresentation(
        Guid documentId,
        TestDocumentViewForm documentView)
    {
        var documentRepository =
            new Mock<IDocumentRepository>();

        var documentReader =
            new Mock<IDocumentReader>();

        var workspaceRepository =
            new Mock<IWorkspaceRepository>();

        var storageService =
            new Mock<IStorageService>();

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

        var securitySession =
            new Mock<IApplicationSecuritySession>();

        securitySession
            .SetupGet(x => x.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    ApplicationSecuritySessionState.Authenticated,
                    0));

        var presenter =
            new DocumentWorkspacePresenter(
                documentView,
                new Mock<IDocumentViewer>().Object,
                getDocumentHandler,
                openDocumentHandler,
                removeDocumentHandler,
                NullLogger<DocumentWorkspacePresenter>.Instance,
                securitySession.Object);

        return new WorkspaceDocumentPresentation(
            documentId,
            presenter,
            documentView);
    }

    /// <summary>
    /// Adds the supplied document presentation to the workspace view.
    /// </summary>
    /// <param name="workspaceView">The workspace view receiving the presentation.</param>
    /// <param name="presentation">The document presentation to add.</param>
    private static void AddPresentationToView(
        WorkspaceViewForm workspaceView,
        WorkspaceDocumentPresentation presentation)
    {
        workspaceView.AddDocumentPresentation(
            presentation.DocumentId,
            presentation.FileName,
            presentation.HostedForm);
    }

    /// <summary>
    /// Provides a controllable document view for workspace form-hosting tests.
    /// </summary>
    private sealed class TestDocumentViewForm :
        Form,
        IDocumentView
    {
        /// <summary>
        /// Indicates whether assigning a parent should simulate a document-hosting failure.
        /// </summary>
        private readonly bool _throwWhenParented;

        /// <summary>
        /// Initializes a new instance of the <see cref="TestDocumentViewForm"/> class.
        /// </summary>
        /// <param name="throwWhenParented">Whether assigning a parent should simulate a hosting failure.</param>
        public TestDocumentViewForm(
            bool throwWhenParented = false)
        {
            _throwWhenParented = throwWhenParented;
        }

        /// <inheritdoc />
        protected override void OnParentChanged(EventArgs e)
        {
            base.OnParentChanged(e);

            if (_throwWhenParented && Parent is not null)
            {
                throw new InvalidOperationException(
                    "Document hosting failed.");
            }
        }

        /// <inheritdoc />
        public event EventHandler OpenExternallyRequested
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public event EventHandler DocumentInformationRequested
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public event EventHandler RemoveDocumentRequested
        {
            add { }
            remove { }
        }

        /// <inheritdoc />
        public Task ShowDocumentAsync(
            Stream documentStream,
            string fileName,
            CancellationToken cancellationToken = default)
        {
            return Task.CompletedTask;
        }

        /// <inheritdoc />
        public void ShowUnsupportedPreview(
            string message)
        {
        }

        /// <inheritdoc />
        public void SetDocumentChromeVisible(bool visible)
        {
        }

        /// <inheritdoc />
        public void ShowDocumentInformation(
            string displayName,
            string fileName,
            string fileType,
            DateTime importedAt,
            string processingState,
            string keywordSearchAvailability,
            string sha256Hash,
            long expectedSessionRevision = 0)
        {
        }

        /// <inheritdoc />
        public bool ConfirmRemoval(
            string fileName,
            long expectedSessionRevision = 0)
        {
            return false;
        }

        /// <inheritdoc />
        public void ClearPresentation()
        {
        }

        /// <inheritdoc />
        public void PostToUi(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            action();
        }

        /// <inheritdoc />
        public void ShowError(
            string message,
            string title,
            long expectedSessionRevision = 0)
        {
        }
    }
}
