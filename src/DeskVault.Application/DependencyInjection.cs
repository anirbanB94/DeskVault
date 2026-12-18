using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Chunking;
using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Documents.Commands.ProcessDocument;
using DeskVault.Application.Documents.Commands.RecoverDocumentArtifacts;
using DeskVault.Application.Documents.Commands.RemoveDocument;
using DeskVault.Application.Documents.Extraction;
using DeskVault.Application.Documents.Extraction.ConfigDocument;
using DeskVault.Application.Documents.Extraction.CSVDocument;
using DeskVault.Application.Documents.Extraction.IniDocument;
using DeskVault.Application.Documents.Extraction.JsonDocument;
using DeskVault.Application.Documents.Extraction.MarkdownDocument;
using DeskVault.Application.Documents.Extraction.TextDocument;
using DeskVault.Application.Documents.Extraction.XmlDocument;
using DeskVault.Application.Documents.Extraction.YamlDocument;
using DeskVault.Application.Documents.Normalization;
using DeskVault.Application.Documents.Processing;
using DeskVault.Application.Documents.Queries.ListDocuments;
using DeskVault.Application.Documents.Queries.OpenDocument;
using DeskVault.Application.Documents.Queries.ReconcileDocumentArtifacts;
using DeskVault.Application.Documents.Queries.SearchDocuments;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Authentication;
using DeskVault.Application.Security.AutomaticLock;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Security.Workstation;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Application.Workspaces;
using DeskVault.Application.Workspaces.Commands.ActivateWorkspace;
using DeskVault.Application.Workspaces.Commands.AddDocumentToWorkspace;
using DeskVault.Application.Workspaces.Commands.CloseWorkspace;
using DeskVault.Application.Workspaces.Commands.CreateWorkspace;
using DeskVault.Application.Workspaces.Commands.DeleteWorkspace;
using DeskVault.Application.Workspaces.Commands.OpenWorkspace;
using DeskVault.Application.Workspaces.Commands.RemoveDocumentFromWorkspace;
using DeskVault.Application.Workspaces.Commands.RenameWorkspace;
using DeskVault.Application.Workspaces.Commands.SaveTemporaryWorkspace;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceDescription;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceLastActiveDocument;
using DeskVault.Application.Workspaces.Queries.GetWorkspace;
using DeskVault.Application.Workspaces.Queries.GetWorkspaces;
using Microsoft.Extensions.DependencyInjection;

namespace DeskVault.Application;

/// <summary>
/// Provides dependency-injection registrations for the Application layer.
/// </summary>
public static class DependencyInjection
{
    /// <summary>
    /// Registers Application-layer handlers and services in the supplied service collection.
    /// </summary>
    /// <param name="services">The service collection receiving the Application registrations.</param>
    /// <returns>The same service collection so registrations can be chained.</returns>
    public static IServiceCollection AddApplication(
        this IServiceCollection services)
    {
        services.AddSingleton<IImportDocumentValidator, ImportDocumentValidator>();

        services.AddSingleton<ImportDocumentHandler>();

        services.AddSingleton<OpenDocumentHandler>();

        services.AddSingleton<ListDocumentsHandler>();

        services.AddSingleton<RemoveDocumentHandler>();

        services.AddSingleton<RecoverDocumentArtifactsHandler>();

        services.AddSingleton<CreateVaultBackupHandler>();

        services.AddSingleton<CreateVaultBackupPackageHandler>();

        services.AddSingleton<RestoreVaultHandler>();

        // Startup lifecycle owners publish only controlled outcomes through
        // the shared bounded process-local observation buffer.
        services.AddSingleton<VaultStartupObservationBuffer>();

        services.AddSingleton<IVaultStartupObservationPublisher>(
            serviceProvider =>
                serviceProvider.GetRequiredService<VaultStartupObservationBuffer>());

        services.AddSingleton<IVaultStartupObservationReader>(
            serviceProvider =>
                serviceProvider.GetRequiredService<VaultStartupObservationBuffer>());

        services.AddSingleton<ISearchDocumentsRanker, SearchDocumentsRanker>();

        services.AddSingleton<ISearchDocumentsContinuationCodec, SearchDocumentsContinuationCodec>();

        services.AddSingleton<ISearchDocumentsRetriever, SearchDocumentsRetriever>();

        services.AddSingleton<SearchDocumentsHandler>();

        services.AddSingleton<ReconcileDocumentArtifactsHandler>();

        services.AddSingleton<AssessVaultHealthHandler>();

        services.AddSingleton<IDocumentTextExtractor>(
            serviceProvider =>
                new TextDocumentTextExtractor(
                    serviceProvider.GetRequiredService<DocumentProcessingOptions>()));

        services.AddSingleton<IDocumentTextExtractor>(
            serviceProvider =>
                new MarkdownDocumentTextExtractor(
                    serviceProvider.GetRequiredService<DocumentProcessingOptions>()));

        services.AddSingleton<IDocumentTextExtractor>(
            serviceProvider =>
                new CsvDocumentTextExtractor(
                    serviceProvider.GetRequiredService<DocumentProcessingOptions>()));

        services.AddSingleton<IDocumentTextExtractor>(
            serviceProvider =>
                new JsonDocumentTextExtractor(
                    serviceProvider.GetRequiredService<DocumentProcessingOptions>()));

        services.AddSingleton<IDocumentTextExtractor>(
            serviceProvider =>
                new XmlDocumentTextExtractor(
                    serviceProvider.GetRequiredService<DocumentProcessingOptions>()));

        services.AddSingleton<IDocumentTextExtractor>(
            serviceProvider =>
                new YamlDocumentTextExtractor(
                    serviceProvider.GetRequiredService<DocumentProcessingOptions>()));

        services.AddSingleton<IDocumentTextExtractor>(
            serviceProvider =>
                new IniDocumentTextExtractor(
                    serviceProvider.GetRequiredService<DocumentProcessingOptions>()));

        services.AddSingleton<IDocumentTextExtractor>(
            serviceProvider =>
                new ConfigDocumentTextExtractor(
                    serviceProvider.GetRequiredService<DocumentProcessingOptions>()));

        services.AddSingleton<DocumentTextExtractorResolver>();

        services.AddSingleton<ProcessDocumentHandler>();

        services.AddSingleton<IDocumentProcessingService, DocumentProcessingService>();

        services.AddSingleton<IDocumentTextNormalizer>(
            serviceProvider =>
                new DocumentTextNormalizer(
                    serviceProvider.GetRequiredService<DocumentProcessingOptions>()));

        services.AddSingleton<IDocumentTextChunker>(
            serviceProvider =>
            {
                DocumentProcessingOptions options =
                    serviceProvider.GetRequiredService<DocumentProcessingOptions>();

                return new DocumentTextChunker(
                    options.MaxChunkSize,
                    options.ChunkOverlap);
            });

        // Application security session and authentication.

        services.AddSingleton<IApplicationSecuritySession, ApplicationSecuritySession>();

        services.AddSingleton<IApplicationAuthenticationService, ApplicationAuthenticationService>();

        services.AddSingleton<
            IApplicationSecuritySessionLifecycleService,
            ApplicationSecuritySessionLifecycleService>();

        // Workstation security monitoring.
        //
        // The lifecycle service depends on authentication, and authentication
        // depends on workstation readiness. Defer lifecycle-service resolution
        // so constructing the monitor does not introduce a circular dependency.
        services.AddSingleton<Func<IApplicationSecuritySessionLifecycleService>>(
            serviceProvider =>
                () => serviceProvider.GetRequiredService<
                    IApplicationSecuritySessionLifecycleService>());

        // Register one concrete monitor instance and expose both contracts
        // through that same singleton.
        services.AddSingleton<WorkstationSecurityMonitor>();

        services.AddSingleton<IWorkstationSecurityMonitor>(
            serviceProvider =>
                serviceProvider.GetRequiredService<WorkstationSecurityMonitor>());

        services.AddSingleton<IWorkstationSecurityReadiness>(
            serviceProvider =>
                serviceProvider.GetRequiredService<WorkstationSecurityMonitor>());

        // Automatic application locking.

        services.AddSingleton<ApplicationAutomaticLockService>();

        services.AddSingleton<IApplicationAutomaticLockService>(
            serviceProvider =>
                serviceProvider.GetRequiredService<ApplicationAutomaticLockService>());

        services.AddSingleton<IApplicationUserActivityService>(
            serviceProvider =>
                serviceProvider.GetRequiredService<ApplicationAutomaticLockService>());

        // Workspace services.

        services.AddSingleton<IActiveWorkspaceRegistry, ActiveWorkspaceRegistry>();

        services.AddSingleton<CreateWorkspaceHandler>();

        services.AddSingleton<AddDocumentToWorkspaceHandler>();

        services.AddSingleton<RemoveDocumentFromWorkspaceHandler>();

        services.AddSingleton<ActivateWorkspaceHandler>();

        services.AddSingleton<SaveTemporaryWorkspaceHandler>();

        services.AddSingleton<CloseWorkspaceHandler>();

        services.AddSingleton<RenameWorkspaceHandler>();

        services.AddSingleton<UpdateWorkspaceDescriptionHandler>();

        services.AddSingleton<UpdateWorkspaceLastActiveDocumentHandler>();

        services.AddSingleton<OpenWorkspaceHandler>();

        services.AddSingleton<DeleteWorkspaceHandler>();

        services.AddSingleton<GetWorkspaceHandler>();

        services.AddSingleton<GetWorkspacesHandler>();

        return services;
    }
}
