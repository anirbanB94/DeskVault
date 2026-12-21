using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Extraction;
using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Application.Documents.Queries.SearchDocuments;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Application.Workspaces.Commands.CloseWorkspace;
using DeskVault.Application.Workspaces.Commands.CreateWorkspace;
using DeskVault.Application.Workspaces.Commands.DeleteWorkspace;
using DeskVault.Application.Workspaces.Commands.OpenWorkspace;
using DeskVault.Application.Workspaces.Queries.GetWorkspaces;
using DeskVault.UI.Hosting;
using DeskVault.UI.Services.Interfaces;
using DeskVault.UI.Views;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace DeskVault.UI.Presenters;

/// <summary>
/// Creates MainFormPresenter instances using the shared Application services and a caller-owned view.
/// </summary>
public sealed class MainFormPresenterFactory : IMainFormPresenterFactory
{
    /// <summary>Handles encrypted vault-backup requests.</summary>
    private readonly CreateVaultBackupPackageHandler _createVaultBackupPackageHandler;
    /// <summary>Handles Application-level vault restoration requests.</summary>
    private readonly RestoreVaultHandler _restoreVaultHandler;
    /// <summary>Handles read-only Application-level vault-health assessments.</summary>
    private readonly AssessVaultHealthHandler _assessVaultHealthHandler;
    /// <summary>Coordinates process-local active-use admission around maintenance.</summary>
    private readonly DeskVaultStartupCoordinator _startupCoordinator;
    /// <summary>Handles document import requests.</summary>
    private readonly ImportDocumentHandler _importDocumentHandler;
    /// <summary>Handles document removal requests.</summary>
    private readonly RemoveDocumentHandler _removeDocumentHandler;
    /// <summary>Retrieves document metadata.</summary>
    private readonly ListDocumentsHandler _listDocumentsHandler;
    /// <summary>Executes document-search requests.</summary>
    private readonly SearchDocumentsHandler _searchDocumentsHandler;
    /// <summary>Creates workspace aggregates.</summary>
    private readonly CreateWorkspaceHandler _createWorkspaceHandler;
    /// <summary>Deletes workspace aggregates.</summary>
    private readonly DeleteWorkspaceHandler _deleteWorkspaceHandler;
    /// <summary>Retrieves persistent workspace metadata.</summary>
    private readonly GetWorkspacesHandler _getWorkspacesHandler;
    /// <summary>Opens workspace aggregates.</summary>
    private readonly OpenWorkspaceHandler _openWorkspaceHandler;
    /// <summary>Closes workspace aggregates.</summary>
    private readonly CloseWorkspaceHandler _closeWorkspaceHandler;
    /// <summary>Manages workspace presentation instances.</summary>
    private readonly IWorkspacePresentationManager _workspacePresentationManager;
    /// <summary>Processes imported document content.</summary>
    private readonly IDocumentProcessingService _documentProcessingService;
    /// <summary>Resolves supported document text extractors.</summary>
    private readonly DocumentTextExtractorResolver _documentTextExtractorResolver;
    /// <summary>Records presenter workflow diagnostics.</summary>
    private readonly ILogger<MainFormPresenter> _logger;
    /// <summary>Supplies the configured search page size.</summary>
    private readonly IOptions<SearchOptions> _searchOptions;
    /// <summary>Provides the authoritative application security-session state.</summary>
    private readonly IApplicationSecuritySession _applicationSecuritySession;

    /// <summary>
    /// Initializes the factory with the Application handlers, presentation services and session boundary.
    /// </summary>
    /// <param name="createVaultBackupPackageHandler">Handles encrypted vault-backup use cases.</param>
    /// <param name="restoreVaultHandler">Handles encrypted vault-restore use cases.</param>
    /// <param name="assessVaultHealthHandler">Runs read-only Application vault-health assessments.</param>
    /// <param name="startupCoordinator">Coordinates shared vault admission around exclusive restore maintenance.</param>
    /// <param name="importDocumentHandler">Handles document import use cases.</param>
    /// <param name="removeDocumentHandler">Handles document removal use cases.</param>
    /// <param name="listDocumentsHandler">Retrieves document metadata.</param>
    /// <param name="searchDocumentsHandler">Executes document-search use cases.</param>
    /// <param name="createWorkspaceHandler">Creates workspace aggregates.</param>
    /// <param name="deleteWorkspaceHandler">Deletes workspace aggregates.</param>
    /// <param name="getWorkspacesHandler">Retrieves workspace metadata.</param>
    /// <param name="openWorkspaceHandler">Opens workspace aggregates.</param>
    /// <param name="closeWorkspaceHandler">Closes workspace aggregates.</param>
    /// <param name="workspacePresentationManager">Manages workspace presentations.</param>
    /// <param name="documentProcessingService">Processes imported document content.</param>
    /// <param name="documentTextExtractorResolver">Resolves supported document text extractors.</param>
    /// <param name="logger">Records presenter diagnostics.</param>
    /// <param name="searchOptions">Provides validated search configuration.</param>
    /// <param name="applicationSecuritySession">Provides the authoritative security-session state.</param>
    public MainFormPresenterFactory(
        CreateVaultBackupPackageHandler createVaultBackupPackageHandler,
        RestoreVaultHandler restoreVaultHandler,
        AssessVaultHealthHandler assessVaultHealthHandler,
        DeskVaultStartupCoordinator startupCoordinator,
        ImportDocumentHandler importDocumentHandler,
        RemoveDocumentHandler removeDocumentHandler,
        ListDocumentsHandler listDocumentsHandler,
        SearchDocumentsHandler searchDocumentsHandler,
        CreateWorkspaceHandler createWorkspaceHandler,
        DeleteWorkspaceHandler deleteWorkspaceHandler,
        GetWorkspacesHandler getWorkspacesHandler,
        OpenWorkspaceHandler openWorkspaceHandler,
        CloseWorkspaceHandler closeWorkspaceHandler,
        IWorkspacePresentationManager workspacePresentationManager,
        IDocumentProcessingService documentProcessingService,
        DocumentTextExtractorResolver documentTextExtractorResolver,
        ILogger<MainFormPresenter> logger,
        IOptions<SearchOptions> searchOptions,
        IApplicationSecuritySession applicationSecuritySession)
    {
        ArgumentNullException.ThrowIfNull(createVaultBackupPackageHandler);
        ArgumentNullException.ThrowIfNull(restoreVaultHandler);
        ArgumentNullException.ThrowIfNull(assessVaultHealthHandler);
        ArgumentNullException.ThrowIfNull(startupCoordinator);
        ArgumentNullException.ThrowIfNull(importDocumentHandler);
        ArgumentNullException.ThrowIfNull(removeDocumentHandler);
        ArgumentNullException.ThrowIfNull(listDocumentsHandler);
        ArgumentNullException.ThrowIfNull(searchDocumentsHandler);
        ArgumentNullException.ThrowIfNull(createWorkspaceHandler);
        ArgumentNullException.ThrowIfNull(deleteWorkspaceHandler);
        ArgumentNullException.ThrowIfNull(getWorkspacesHandler);
        ArgumentNullException.ThrowIfNull(openWorkspaceHandler);
        ArgumentNullException.ThrowIfNull(closeWorkspaceHandler);
        ArgumentNullException.ThrowIfNull(workspacePresentationManager);
        ArgumentNullException.ThrowIfNull(documentProcessingService);
        ArgumentNullException.ThrowIfNull(documentTextExtractorResolver);
        ArgumentNullException.ThrowIfNull(logger);
        ArgumentNullException.ThrowIfNull(searchOptions);
        ArgumentNullException.ThrowIfNull(applicationSecuritySession);

        _createVaultBackupPackageHandler = createVaultBackupPackageHandler;
        _restoreVaultHandler = restoreVaultHandler;
        _assessVaultHealthHandler = assessVaultHealthHandler;
        _startupCoordinator = startupCoordinator;
        _importDocumentHandler = importDocumentHandler;
        _removeDocumentHandler = removeDocumentHandler;
        _listDocumentsHandler = listDocumentsHandler;
        _searchDocumentsHandler = searchDocumentsHandler;
        _createWorkspaceHandler = createWorkspaceHandler;
        _deleteWorkspaceHandler = deleteWorkspaceHandler;
        _getWorkspacesHandler = getWorkspacesHandler;
        _openWorkspaceHandler = openWorkspaceHandler;
        _closeWorkspaceHandler = closeWorkspaceHandler;
        _workspacePresentationManager = workspacePresentationManager;
        _documentProcessingService = documentProcessingService;
        _documentTextExtractorResolver = documentTextExtractorResolver;
        _logger = logger;
        _searchOptions = searchOptions;
        _applicationSecuritySession = applicationSecuritySession;
    }

    /// <summary>
    /// Creates a presenter bound to the supplied main-window view.
    /// </summary>
    /// <param name="view">The view instance owned by the MainForm.</param>
    /// <returns>A presenter composed with the shared Application handlers and UI services.</returns>
    public MainFormPresenter Create(IMainFormView view)
    {
        ArgumentNullException.ThrowIfNull(view);

        return new MainFormPresenter(
            view,
            _createVaultBackupPackageHandler,
            _restoreVaultHandler,
            _assessVaultHealthHandler,
            _startupCoordinator,
            _importDocumentHandler,
            _removeDocumentHandler,
            _listDocumentsHandler,
            _searchDocumentsHandler,
            _createWorkspaceHandler,
            _deleteWorkspaceHandler,
            _getWorkspacesHandler,
            _openWorkspaceHandler,
            _closeWorkspaceHandler,
            _workspacePresentationManager,
            _documentProcessingService,
            _documentTextExtractorResolver,
            _logger,
            _searchOptions,
            _applicationSecuritySession);
    }
}
