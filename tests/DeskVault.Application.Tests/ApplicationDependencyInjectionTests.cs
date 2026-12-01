using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Chunking;
using DeskVault.Application.Documents.Commands.RecoverDocumentArtifacts;
using DeskVault.Application.Documents.Exceptions;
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
using DeskVault.Application.Documents.Queries.SearchDocuments;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Authentication;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Security.Workstation;
using DeskVault.Application.Workspaces.Commands.UpdateWorkspaceLastActiveDocument;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using System.Text;

namespace DeskVault.Application.Tests;

public sealed class ApplicationDependencyInjectionTests
{
    [Fact]
    public void AddApplication_RegistersDocumentProcessingPipeline()
    {
        var services =
            new ServiceCollection();

        services.AddSingleton(
            new DocumentProcessingOptions());

        services.AddApplication();

        using ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        Assert.NotNull(
            serviceProvider.GetRequiredService<IDocumentTextNormalizer>());

        Assert.NotNull(
            serviceProvider.GetRequiredService<IDocumentTextChunker>());

        Assert.NotNull(
            serviceProvider.GetRequiredService<DocumentTextExtractorResolver>());
    }

    [Fact]
    public void AddApplication_RegistersExpectedConcreteImplementations()
    {
        var services =
            new ServiceCollection();

        services.AddSingleton(
            new DocumentProcessingOptions());

        services.AddApplication();

        using ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        Assert.IsType<DocumentTextNormalizer>(
            serviceProvider.GetRequiredService<IDocumentTextNormalizer>());

        Assert.IsType<DocumentTextChunker>(
            serviceProvider.GetRequiredService<IDocumentTextChunker>());

        Assert.IsType<SearchDocumentsRanker>(
            serviceProvider.GetRequiredService<ISearchDocumentsRanker>());

        Assert.IsType<SearchDocumentsContinuationCodec>(
            serviceProvider.GetRequiredService<ISearchDocumentsContinuationCodec>());

        Assert.Contains(
            services,
            descriptor =>
                descriptor.ServiceType ==
                    typeof(ISearchDocumentsRetriever)
                && descriptor.ImplementationType ==
                    typeof(SearchDocumentsRetriever)
                && descriptor.Lifetime ==
                    ServiceLifetime.Singleton);

        Assert.Contains(
            services,
            descriptor =>
                descriptor.ServiceType ==
                    typeof(RecoverDocumentArtifactsHandler)
                && descriptor.ImplementationType ==
                    typeof(RecoverDocumentArtifactsHandler)
                && descriptor.Lifetime ==
                    ServiceLifetime.Singleton);

        var extractors =
            serviceProvider
                .GetServices<IDocumentTextExtractor>()
                .ToList();

        Assert.Equal(
            8,
            extractors.Count);

        Assert.Contains(
            extractors,
            extractor => extractor is TextDocumentTextExtractor);

        Assert.Contains(
            extractors,
            extractor => extractor is MarkdownDocumentTextExtractor);

        Assert.Contains(
            extractors,
            extractor => extractor is CsvDocumentTextExtractor);

        Assert.Contains(
            extractors,
            extractor => extractor is JsonDocumentTextExtractor);

        Assert.Contains(
            extractors,
            extractor => extractor is XmlDocumentTextExtractor);

        Assert.Contains(
            extractors,
            extractor => extractor is YamlDocumentTextExtractor);

        Assert.Contains(
            extractors,
            extractor => extractor is IniDocumentTextExtractor);

        Assert.Contains(
            extractors,
            extractor => extractor is ConfigDocumentTextExtractor);
    }

    [Fact]
    public void AddApplication_UsesConfiguredChunkingOptions()
    {
        // Arrange
        const int configuredMaxChunkSize =
            120;

        const int configuredChunkOverlap =
            20;

        var services =
            new ServiceCollection();

        services.AddSingleton(
            new DocumentProcessingOptions
            {
                MaxChunkSize =
                    configuredMaxChunkSize,

                ChunkOverlap =
                    configuredChunkOverlap
            });

        services.AddApplication();

        using ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        // Act
        DocumentTextChunker chunker =
            Assert.IsType<DocumentTextChunker>(
                serviceProvider.GetRequiredService<IDocumentTextChunker>());

        DocumentChunkingRuleVersion expectedRuleVersion =
            DocumentRuleVersionFactory.CreateChunkingRuleVersion(
                "paragraph-chunker-v1",
                configuredMaxChunkSize,
                configuredChunkOverlap);

        // Assert
        Assert.Equal(
            expectedRuleVersion,
            chunker.RuleVersion);
    }

    [Fact]
    public async Task AddApplication_PropagatesConfiguredProcessedTextLimitToAllExtractors()
    {
        const long configuredLimit = 1;

        var services =
            new ServiceCollection();

        services.AddSingleton(
            new DocumentProcessingOptions
            {
                MaxProcessedTextBytes =
                    configuredLimit
            });

        services.AddApplication();

        using ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        var extractors =
            serviceProvider
                .GetServices<IDocumentTextExtractor>()
                .ToList();

        var extractorInputs =
            new Dictionary<Type, (string FileName, string Content)>
            {
                [typeof(TextDocumentTextExtractor)] =
                    ("document.txt", "DeskVault text"),

                [typeof(MarkdownDocumentTextExtractor)] =
                    ("document.md", "# DeskVault heading"),

                [typeof(CsvDocumentTextExtractor)] =
                    ("document.csv", "Name,Value\nDeskVault,Test"),

                [typeof(JsonDocumentTextExtractor)] =
                    ("document.json", "{\"name\":\"DeskVault\"}"),

                [typeof(XmlDocumentTextExtractor)] =
                    ("document.xml", "<root><name>DeskVault</name></root>"),

                [typeof(YamlDocumentTextExtractor)] =
                    ("document.yaml", "name: DeskVault"),

                [typeof(IniDocumentTextExtractor)] =
                    ("document.ini", "[General]\nName=DeskVault"),

                [typeof(ConfigDocumentTextExtractor)] =
                    ("document.config", "[General]\nName=DeskVault")
            };

        foreach (IDocumentTextExtractor extractor in extractors)
        {
            (string fileName, string content) =
                extractorInputs[extractor.GetType()];

            await using var stream =
                new MemoryStream(
                    Encoding.UTF8.GetBytes(content));

            DocumentResourceLimitExceededException exception =
                await Assert.ThrowsAsync<DocumentResourceLimitExceededException>(
                    () =>
                        extractor.ExtractAsync(
                            stream,
                            fileName,
                            TestContext.Current.CancellationToken));

            Assert.Equal(
                configuredLimit,
                exception.LimitBytes);
        }
    }

    [Fact]
    public void AddApplication_RegistersApplicationSecuritySessionAsSingleton()
    {
        // Arrange
        var services =
            new ServiceCollection();

        // Act
        services.AddApplication();

        // Assert
        Assert.Contains(
            services,
            descriptor =>
                descriptor.ServiceType ==
                    typeof(IApplicationSecuritySession)
                && descriptor.ImplementationType ==
                    typeof(ApplicationSecuritySession)
                && descriptor.Lifetime ==
                    ServiceLifetime.Singleton);
    }

    [Fact]
    public void AddApplication_ResolvesSameApplicationSecuritySessionInstance()
    {
        // Arrange
        var services =
            new ServiceCollection();

        services.AddApplication();

        using ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        // Act
        IApplicationSecuritySession first =
            serviceProvider.GetRequiredService<IApplicationSecuritySession>();

        IApplicationSecuritySession second =
            serviceProvider.GetRequiredService<IApplicationSecuritySession>();

        // Assert
        Assert.Same(
            first,
            second);

        Assert.IsType<ApplicationSecuritySession>(
            first);

        Assert.Equal(
            ApplicationSecuritySessionState.Unauthenticated,
            first.CurrentSnapshot.State);
    }

    [Fact]
    public void AddApplication_RegistersApplicationAuthenticationServiceAsSingleton()
    {
        // Arrange
        var services =
            new ServiceCollection();

        services.AddSingleton<ILogger<ApplicationAuthenticationService>>(
            NullLogger<ApplicationAuthenticationService>.Instance);

        services.AddSingleton<IApplicationAuthenticationProvider>(
            Mock.Of<IApplicationAuthenticationProvider>());

        services.AddSingleton<IWorkstationSecurityEventSource>(
            Mock.Of<IWorkstationSecurityEventSource>());

        services.AddSingleton<ILogger<WorkstationSecurityMonitor>>(
            NullLogger<WorkstationSecurityMonitor>.Instance);

        services.AddApplication();

        // Act
        using ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        IApplicationAuthenticationService first =
            serviceProvider.GetRequiredService<IApplicationAuthenticationService>();

        IApplicationAuthenticationService second =
            serviceProvider.GetRequiredService<IApplicationAuthenticationService>();

        // Assert
        Assert.Contains(
            services,
            descriptor =>
                descriptor.ServiceType ==
                    typeof(IApplicationAuthenticationService)
                && descriptor.ImplementationType ==
                    typeof(ApplicationAuthenticationService)
                && descriptor.Lifetime ==
                    ServiceLifetime.Singleton);

        Assert.Same(
            first,
            second);

        Assert.IsType<ApplicationAuthenticationService>(
            first);

        Assert.IsType<ApplicationSecuritySession>(
            serviceProvider.GetRequiredService<IApplicationSecuritySession>());

        Assert.IsType<WorkstationSecurityMonitor>(
            serviceProvider.GetRequiredService<IWorkstationSecurityMonitor>());

        Assert.Same(
            serviceProvider.GetRequiredService<IWorkstationSecurityMonitor>(),
            serviceProvider.GetRequiredService<IWorkstationSecurityReadiness>());
    }

    [Fact]
    public void AddApplication_RegistersApplicationSecuritySessionLifecycleServiceAsSingleton()
    {
        // Arrange
        var services =
            new ServiceCollection();

        services.AddSingleton<ILogger<ApplicationAuthenticationService>>(
            NullLogger<ApplicationAuthenticationService>.Instance);

        services.AddSingleton<IApplicationAuthenticationProvider>(
            Mock.Of<IApplicationAuthenticationProvider>());

        services.AddSingleton<IWorkstationSecurityEventSource>(
            Mock.Of<IWorkstationSecurityEventSource>());

        services.AddSingleton<ILogger<WorkstationSecurityMonitor>>(
            NullLogger<WorkstationSecurityMonitor>.Instance);

        services.AddApplication();

        // Act
        using ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        IApplicationSecuritySessionLifecycleService first =
            serviceProvider.GetRequiredService<IApplicationSecuritySessionLifecycleService>();

        IApplicationSecuritySessionLifecycleService second =
            serviceProvider.GetRequiredService<IApplicationSecuritySessionLifecycleService>();

        // Assert
        Assert.Contains(
            services,
            descriptor =>
                descriptor.ServiceType ==
                    typeof(IApplicationSecuritySessionLifecycleService)
                && descriptor.ImplementationType ==
                    typeof(ApplicationSecuritySessionLifecycleService)
                && descriptor.Lifetime ==
                    ServiceLifetime.Singleton);

        Assert.Same(first, second);

        Assert.IsType<ApplicationSecuritySessionLifecycleService>(first);

        Assert.IsType<ApplicationAuthenticationService>(
            serviceProvider.GetRequiredService<IApplicationAuthenticationService>());

        Assert.Same(
            serviceProvider.GetRequiredService<IWorkstationSecurityMonitor>(),
            serviceProvider.GetRequiredService<IWorkstationSecurityReadiness>());
    }

    [Fact]
    public void AddApplication_RegistersUpdateWorkspaceLastActiveDocumentHandlerAsSingleton()
    {
        // Arrange
        var services =
            new ServiceCollection();

        // Act
        services.AddApplication();

        // Assert
        Assert.Contains(
            services,
            descriptor =>
                descriptor.ServiceType ==
                    typeof(UpdateWorkspaceLastActiveDocumentHandler)
                && descriptor.ImplementationType ==
                    typeof(UpdateWorkspaceLastActiveDocumentHandler)
                && descriptor.Lifetime ==
                    ServiceLifetime.Singleton);
    }
}
