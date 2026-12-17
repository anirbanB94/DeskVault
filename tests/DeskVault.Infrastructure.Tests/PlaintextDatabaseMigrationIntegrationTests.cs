using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Chunking;
using DeskVault.Application.Documents.Queries.SearchDocuments;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Domain.Documents;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Persistence.Entities;
using DeskVault.Infrastructure.Services;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using SQLitePCL;
using System.Security.Cryptography;
using System.Text;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies plaintext database migration and recovery through the production
/// Infrastructure initialization composition, including safe startup observations.
/// </summary>
public sealed class PlaintextDatabaseMigrationIntegrationTests
{
    /// <summary>
    /// Verifies that successful plaintext migration publishes one controlled completion observation
    /// and that a later clean initialization does not report migration recovery again.
    /// </summary>
    [Fact]
    public async Task PlaintextDatabase_WhenInitializedThroughProductionInfrastructurePath_IsMigratedAndPreserved()
    {
        // Arrange: initialize the native provider before constructing a legacy plaintext vault fixture.
        SqliteProviderBootstrap.EnsureInitialized();

        string rootDirectory =
            CreateTemporaryDirectory();

        byte[] databaseKey =
            RandomNumberGenerator.GetBytes(32);

        Guid documentId =
            Guid.NewGuid();

        Guid firstChunkId =
            Guid.NewGuid();

        Guid secondChunkId =
            Guid.NewGuid();

        const string firstChunkText =
            "The plaintext migration test contains searchable content.";

        const string secondChunkText =
            "This second chunk verifies that chunk ordering and content survive migration.";

        DateTime importedAt =
            new DateTime(
                2026,
                8,
                1,
                10,
                30,
                0,
                DateTimeKind.Utc);

        string databasePath =
            Path.Combine(
                rootDirectory,
                "DeskVault.db");

        try
        {
            // Create the legacy database directly so the fixture starts in the plaintext state supported by migration.
            CreatePlaintextDeskVaultDatabase(
                databasePath,
                documentId,
                firstChunkId,
                secondChunkId,
                importedAt);

            Assert.True(
                IsPlaintextSqliteDatabase(
                    databasePath));

            AssertPlaintextDocumentExists(
                databasePath,
                documentId);

            Assert.False(
                File.Exists(
                    databasePath + ".plaintext"));

            ServiceProvider serviceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey);

            // Act: run migration through the production Infrastructure initialization composition.
            await using (serviceProvider)
            {
                var initializer =
                    serviceProvider.GetRequiredService<DatabaseInitializer>();

                await initializer.InitializeAsync(TestContext.Current.CancellationToken);

                IVaultStartupObservationReader observationReader =
                    serviceProvider.GetRequiredService<IVaultStartupObservationReader>();

                Assert.Equal(
                    new VaultStartupObservation(
                        VaultStartupObservationCode.MigrationCompleted),
                    Assert.Single(observationReader.ReadAll()));
            }

            // Assert: promotion produced an encrypted canonical database.
            Assert.False(
                IsPlaintextSqliteDatabase(
                    databasePath));

            Assert.True(
                File.Exists(
                    databasePath));

            Assert.False(
                File.Exists(
                    databasePath + ".plaintext"));

            Assert.False(
                File.Exists(
                    databasePath + ".migration"));

            Assert.False(
                File.Exists(
                    databasePath + ".migration-backup"));

            AssertEncryptedDocumentExists(
                databasePath,
                documentId,
                databaseKey);

            // A fresh provider models a later clean startup and must not republish migration completion.
            ServiceProvider verificationServiceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey);

            await using (verificationServiceProvider)
            {
                var initializer =
                    verificationServiceProvider.GetRequiredService<DatabaseInitializer>();

                await initializer.InitializeAsync(TestContext.Current.CancellationToken);

                Assert.Empty(
                    verificationServiceProvider
                        .GetRequiredService<IVaultStartupObservationReader>()
                        .ReadAll());

                Assert.False(
                    IsPlaintextSqliteDatabase(
                        databasePath));

                var repository =
                    verificationServiceProvider.GetRequiredService<IDocumentRepository>();

                var searchHandler =
                    verificationServiceProvider.GetRequiredService<SearchDocumentsHandler>();

                var dbContextFactory =
                    verificationServiceProvider.GetRequiredService<
                        IDbContextFactory<DeskVaultDbContext>>();

                IReadOnlyList<Document> allDocuments =
                    await repository.GetAllAsync(TestContext.Current.CancellationToken);

                Document allDocumentsMatch =
                    Assert.Single(
                        allDocuments);

                Assert.Equal(
                    documentId,
                    allDocumentsMatch.Id);

                Document? document =
                    await repository.GetByIdAsync(documentId, TestContext.Current.CancellationToken);

                Assert.NotNull(
                    document);

                Assert.Equal(
                    documentId,
                    document.Id);

                Assert.Equal(
                    "migration-test.txt",
                    document.FileName);

                Assert.Equal(
                    "Plaintext Migration Test",
                    document.DisplayName);

                Assert.Equal(
                    "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa",
                    document.Sha256Hash);

                Assert.Equal(
                    importedAt,
                    document.ImportedAt);

                Assert.Equal(
                    DocumentStatus.Available,
                    document.Status);

                Assert.Equal(
                    DocumentLifecycleState.Active,
                    document.LifecycleState);

                Assert.Equal(
                    DocumentProcessingState.Succeeded,
                    document.ProcessingState);

                Assert.Equal(
                    0L,
                    document.ProcessingGeneration);

                Assert.Equal(
                    0L,
                    document.LastSuccessfulProcessingGeneration);

                DocumentKnowledgeAvailability keywordSearchAvailability =
                    document.GetKnowledgeAvailability(
                        DocumentKnowledgeRepresentationKind.KeywordSearch);

                Assert.Equal(
                    DocumentKnowledgeAvailabilityState.Available,
                    keywordSearchAvailability.State);

                Assert.Equal(
                    0L,
                    keywordSearchAvailability.LastAvailableProcessingGeneration);

                Assert.Null(
                    document.LastSuccessfulProcessingRuleVersion);

                Assert.Equal(
                    Path.Combine(
                        rootDirectory,
                        "Documents",
                        "migration-test.dvault"),
                    document.StoredFilePath);

                await using DeskVaultDbContext dbContext =
                    await dbContextFactory.CreateDbContextAsync(TestContext.Current.CancellationToken);

                List<DocumentKnowledgeAvailabilityEntity>
                    knowledgeAvailabilities =
                        await dbContext.DocumentKnowledgeAvailabilities
                            .AsNoTracking()
                            .Where(
                                availability =>
                                    availability.DocumentId ==
                                    documentId)
                            .ToListAsync(cancellationToken: TestContext.Current.CancellationToken);

                DocumentKnowledgeAvailabilityEntity
                    persistedKeywordSearchAvailability =
                        Assert.Single(
                            knowledgeAvailabilities,
                            availability =>
                                availability.Representation ==
                                (int)
                                    DocumentKnowledgeRepresentationKind.KeywordSearch);

                Assert.Equal(
                    DocumentKnowledgeAvailabilityState.Available,
                    (DocumentKnowledgeAvailabilityState)
                        persistedKeywordSearchAvailability.State);

                Assert.Equal(
                    0L,
                    persistedKeywordSearchAvailability
                        .LastAvailableProcessingGeneration);

                List<DocumentChunkEntity> chunks =
                    await dbContext.DocumentChunks
                        .AsNoTracking()
                        .Where(
                            chunk =>
                                chunk.DocumentId == documentId)
                        .OrderBy(
                            chunk => chunk.Order)
                        .ToListAsync(cancellationToken: TestContext.Current.CancellationToken);

                Assert.Equal(
                    2,
                    chunks.Count);

                DocumentChunkEntity firstChunk =
                    Assert.Single(
                        chunks,
                        chunk => chunk.Order == 0);

                DocumentChunkEntity secondChunk =
                    Assert.Single(
                        chunks,
                        chunk => chunk.Order == 1);

                Assert.NotEqual(
                    firstChunkId,
                    firstChunk.Id);

                Assert.NotEqual(
                    secondChunkId,
                    secondChunk.Id);

                Assert.Equal(
                    DocumentChunkIdentity.CreateLogicalId(
                        documentId,
                        0),
                    firstChunk.Id);

                Assert.Equal(
                    DocumentChunkIdentity.CreateLogicalId(
                        documentId,
                        1),
                    secondChunk.Id);

                Assert.Equal(
                    documentId,
                    firstChunk.DocumentId);

                Assert.Equal(
                    documentId,
                    secondChunk.DocumentId);

                Assert.Equal(
                    firstChunkText,
                    firstChunk.Text);

                Assert.Equal(
                    secondChunkText,
                    secondChunk.Text);

                Assert.Equal(
                    DocumentChunkIdentity.ComputeContentHash(
                        firstChunkText),
                    firstChunk.ContentHash);

                Assert.Equal(
                    DocumentChunkIdentity.ComputeContentHash(
                        secondChunkText),
                    secondChunk.ContentHash);

                Assert.Equal(
                    0L,
                    firstChunk.ProcessingGeneration);

                Assert.Equal(
                    0L,
                    secondChunk.ProcessingGeneration);

                Assert.Null(
                    firstChunk.ChunkingRuleVersion);

                Assert.Null(
                    secondChunk.ChunkingRuleVersion);

                Assert.Null(
                    firstChunk.SourceLocationStartLine);

                Assert.Null(
                    firstChunk.SourceLocationEndLine);

                Assert.Null(
                    secondChunk.SourceLocationStartLine);

                Assert.Null(
                    secondChunk.SourceLocationEndLine);

                SearchDocumentsPage searchPage =
                    await searchHandler.HandleAsync(new SearchDocumentsQuery(
                            "plaintext migration"), TestContext.Current.CancellationToken);

                IReadOnlyList<SearchDocumentsResult> searchResults =
                    searchPage.Results;

                SearchDocumentsResult matchingResult =
                    Assert.Single(
                        searchResults,
                        result =>
                            result.DocumentId == documentId);

                Assert.Equal(
                    "migration-test.txt",
                    matchingResult.FileName);

                Assert.Equal(
                    "Plaintext Migration Test",
                    matchingResult.DisplayName);

                Assert.Equal(
                    2,
                    matchingResult.MatchCount);

                SearchMatch retainedMatch =
                    Assert.Single(matchingResult.Matches);

                Assert.Equal(
                    SearchMatchSource.DocumentMetadata,
                    retainedMatch.Source);

                Assert.Equal(
                    SearchMatchKind.Exact,
                    retainedMatch.Kind);

                Assert.Equal(
                    "Plaintext Migration Test",
                    retainedMatch.Context);

                Assert.NotNull(
                    matchingResult.RelevanceScore);

                Assert.Equal(
                    160,
                    matchingResult.RelevanceScore.Value);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseKey);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that a failing process-local observation publisher cannot turn
    /// a successfully completed plaintext migration into an initialization failure.
    /// </summary>
    [Fact]
    public async Task PlaintextDatabase_WhenMigrationObservationPublicationFails_InitializationStillCompletesAndCleansAuthorizedArtifacts()
    {
        // Arrange: initialize the provider before creating the plaintext legacy database.
        SqliteProviderBootstrap.EnsureInitialized();

        string rootDirectory =
            CreateTemporaryDirectory();

        byte[] databaseKey =
            RandomNumberGenerator.GetBytes(32);

        Guid documentId = Guid.NewGuid();
        Guid firstChunkId = Guid.NewGuid();
        Guid secondChunkId = Guid.NewGuid();

        DateTime importedAt =
            new(
                2026,
                8,
                1,
                12,
                0,
                0,
                DateTimeKind.Utc);

        string databasePath =
            Path.Combine(
                rootDirectory,
                "DeskVault.db");

        Mock<IVaultStartupObservationPublisher> throwingPublisher =
            new(MockBehavior.Strict);

        throwingPublisher
            .Setup(publisher => publisher.Publish(
                It.Is<VaultStartupObservation>(
                    observation =>
                        observation.Code ==
                        VaultStartupObservationCode.MigrationCompleted)))
            .Throws(
                new InvalidOperationException(
                    "Injected diagnostic publication failure."));

        try
        {
            CreatePlaintextDeskVaultDatabase(
                databasePath,
                documentId,
                firstChunkId,
                secondChunkId,
                importedAt);

            Assert.True(
                IsPlaintextSqliteDatabase(databasePath));

            // Act: production initialization must succeed even though the
            // diagnostic-only publisher throws after successful migration.
            ServiceProvider serviceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey,
                    startupObservationPublisherOverride: throwingPublisher.Object);

            await using (serviceProvider)
            {
                DatabaseInitializer initializer =
                    serviceProvider.GetRequiredService<DatabaseInitializer>();

                await initializer.InitializeAsync(
                    TestContext.Current.CancellationToken);
            }

            // Assert: migration and existing authorized cleanup completed.
            Assert.True(File.Exists(databasePath));

            Assert.False(
                IsPlaintextSqliteDatabase(databasePath));

            Assert.False(
                File.Exists(databasePath + ".migration"));

            Assert.False(
                File.Exists(databasePath + ".migration-backup"));

            throwingPublisher.Verify(
                publisher => publisher.Publish(
                    It.Is<VaultStartupObservation>(
                        observation =>
                            observation.Code ==
                            VaultStartupObservationCode.MigrationCompleted)),
                Times.Once);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(databaseKey);

            DeleteTemporaryDirectory(rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that migrating a legacy document marked as failed preserves its previously persisted
    /// searchable chunks and keyword-search availability without treating migration as reprocessing.
    /// </summary>
    [Fact]
    public async Task PlaintextDatabase_WhenLegacyFailedDocumentHasPersistedChunks_PreservesSearchableKnowledge()
    {
        // Arrange: retain a legacy failed-processing state with previously generated search knowledge.
        SqliteProviderBootstrap.EnsureInitialized();

        string rootDirectory =
            CreateTemporaryDirectory();

        byte[] databaseKey =
            RandomNumberGenerator.GetBytes(32);

        Guid documentId =
            Guid.NewGuid();

        Guid firstChunkId =
            Guid.NewGuid();

        Guid secondChunkId =
            Guid.NewGuid();

        DateTime importedAt =
            new DateTime(
                2026,
                8,
                1,
                11,
                0,
                0,
                DateTimeKind.Utc);

        string databasePath =
            Path.Combine(
                rootDirectory,
                "DeskVault.db");

        try
        {
            CreatePlaintextDeskVaultDatabase(
                databasePath,
                documentId,
                firstChunkId,
                secondChunkId,
                importedAt,
                DocumentStatus.Failed);

            // Act: migrate the legacy database without invoking document processing.
            ServiceProvider serviceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey);

            await using (serviceProvider)
            {
                DatabaseInitializer initializer =
                    serviceProvider.GetRequiredService<DatabaseInitializer>();

                await initializer.InitializeAsync(TestContext.Current.CancellationToken);
            }

            // Assert: processing state, persisted chunks, and keyword-search results survive migration.
            ServiceProvider verificationServiceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey);

            await using (verificationServiceProvider)
            {
                DatabaseInitializer initializer =
                    verificationServiceProvider.GetRequiredService<DatabaseInitializer>();

                await initializer.InitializeAsync(TestContext.Current.CancellationToken);

                IDocumentRepository repository =
                    verificationServiceProvider.GetRequiredService<IDocumentRepository>();

                SearchDocumentsHandler searchHandler =
                    verificationServiceProvider.GetRequiredService<SearchDocumentsHandler>();

                Document? document =
                    await repository.GetByIdAsync(documentId, TestContext.Current.CancellationToken);

                Assert.NotNull(
                    document);

                Assert.Equal(
                    DocumentLifecycleState.Active,
                    document.LifecycleState);

                Assert.Equal(
                    DocumentProcessingState.Failed,
                    document.ProcessingState);

                Assert.Equal(
                    0L,
                    document.ProcessingGeneration);

                Assert.Equal(
                    0L,
                    document.LastSuccessfulProcessingGeneration);

                DocumentKnowledgeAvailability keywordSearchAvailability =
                    document.GetKnowledgeAvailability(
                        DocumentKnowledgeRepresentationKind.KeywordSearch);

                Assert.Equal(
                    DocumentKnowledgeAvailabilityState.Available,
                    keywordSearchAvailability.State);

                Assert.Equal(
                    0L,
                    keywordSearchAvailability.LastAvailableProcessingGeneration);

                await using DeskVaultDbContext dbContext =
                    await verificationServiceProvider
                        .GetRequiredService<
                            IDbContextFactory<DeskVaultDbContext>>()
                        .CreateDbContextAsync(TestContext.Current.CancellationToken);

                List<DocumentChunkEntity> chunks =
                    await dbContext.DocumentChunks
                        .AsNoTracking()
                        .Where(
                            chunk =>
                                chunk.DocumentId ==
                                documentId)
                        .OrderBy(
                            chunk =>
                                chunk.Order)
                        .ToListAsync(cancellationToken: TestContext.Current.CancellationToken);

                Assert.Equal(
                    2,
                    chunks.Count);

                Assert.Equal(
                    "The plaintext migration test contains searchable content.",
                    chunks[0].Text);

                Assert.Equal(
                    "This second chunk verifies that chunk ordering and content survive migration.",
                    chunks[1].Text);

                Assert.All(
                    chunks,
                    chunk =>
                        Assert.Equal(
                            0L,
                            chunk.ProcessingGeneration));

                SearchDocumentsPage searchPage =
                    await searchHandler.HandleAsync(new SearchDocumentsQuery(
                            "plaintext migration"), TestContext.Current.CancellationToken);

                SearchDocumentsResult matchingResult =
                    Assert.Single(
                        searchPage.Results,
                        result =>
                            result.DocumentId ==
                            documentId);

                Assert.Equal(
                    2,
                    matchingResult.MatchCount);

                SearchMatch retainedMatch =
                    Assert.Single(matchingResult.Matches);

                Assert.Equal(
                    SearchMatchSource.DocumentMetadata,
                    retainedMatch.Source);

                Assert.Equal(
                    SearchMatchKind.Exact,
                    retainedMatch.Kind);

                Assert.Equal(
                    "Plaintext Migration Test",
                    retainedMatch.Context);

                Assert.NotNull(
                    matchingResult.RelevanceScore);

                Assert.Equal(
                    160,
                    matchingResult.RelevanceScore.Value);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseKey);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that startup cleanup of a retained migration backup publishes completion
    /// only after the encrypted canonical database has completed initialization.
    /// </summary>
    [Fact]
    public async Task EncryptedDatabase_WhenMigrationBackupRemainsAfterPromotion_IsRecoveredAndBackupRemoved()
    {
        // Arrange: create a valid encrypted canonical database before introducing a retained recovery copy.
        SqliteProviderBootstrap.EnsureInitialized();

        string rootDirectory =
            CreateTemporaryDirectory();

        byte[] databaseKey =
            RandomNumberGenerator.GetBytes(32);

        Guid documentId =
            Guid.NewGuid();

        Guid firstChunkId =
            Guid.NewGuid();

        Guid secondChunkId =
            Guid.NewGuid();

        DateTime importedAt =
            new DateTime(
                2026,
                8,
                2,
                11,
                45,
                0,
                DateTimeKind.Utc);

        string databasePath =
            Path.Combine(
                rootDirectory,
                "DeskVault.db");

        string migrationBackupPath =
            databasePath +
            ".migration-backup";

        string backupSourcePath =
            Path.Combine(
                rootDirectory,
                "migration-backup-source.db");

        try
        {
            CreatePlaintextDeskVaultDatabase(
                databasePath,
                documentId,
                firstChunkId,
                secondChunkId,
                importedAt);

            ServiceProvider migrationServiceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey);

            await using (migrationServiceProvider)
            {
                var initializer =
                    migrationServiceProvider.GetRequiredService<DatabaseInitializer>();

                await initializer.InitializeAsync(TestContext.Current.CancellationToken);
            }

            Assert.False(
                IsPlaintextSqliteDatabase(
                    databasePath));

            AssertEncryptedDocumentExists(
                databasePath,
                documentId,
                databaseKey);

            CreatePlaintextDeskVaultDatabase(
                backupSourcePath,
                documentId,
                firstChunkId,
                secondChunkId,
                importedAt);

            // Reintroduce a verified plaintext backup to model interruption after canonical database promotion.
            File.Copy(
                backupSourcePath,
                migrationBackupPath);

            Assert.True(
                File.Exists(
                    migrationBackupPath));

            Assert.True(
                IsPlaintextSqliteDatabase(
                    migrationBackupPath));

            // Act: let normal startup initialization classify and retire the retained backup.
            ServiceProvider recoveryServiceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey);

            await using (recoveryServiceProvider)
            {
                var initializer =
                    recoveryServiceProvider.GetRequiredService<DatabaseInitializer>();

                await initializer.InitializeAsync(TestContext.Current.CancellationToken);

                Assert.Equal(
                    new VaultStartupObservation(
                        VaultStartupObservationCode.MigrationCompleted),
                    Assert.Single(
                        recoveryServiceProvider
                            .GetRequiredService<IVaultStartupObservationReader>()
                            .ReadAll()));

                // Assert: the encrypted canonical database remains authoritative after recovery.
                Assert.False(
                    IsPlaintextSqliteDatabase(
                        databasePath));

                Assert.False(
                    File.Exists(
                        databasePath + ".migration"));

                Assert.False(
                    File.Exists(
                        migrationBackupPath));

                AssertEncryptedDocumentExists(
                    databasePath,
                    documentId,
                    databaseKey);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseKey);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that failure after promotion does not publish migration completion
    /// until a subsequent initialization safely completes retained-backup cleanup.
    /// </summary>
    [Fact]
    public async Task PlaintextDatabase_WhenInitializationFailsAfterPromotion_RetainedBackupIsProtectedAndRecoveryCleansIt()
    {
        // Arrange
        SqliteProviderBootstrap.EnsureInitialized();

        Pbi234MigrationTestRoot testRoot =
            CreatePbi234MigrationTestRoot("MigrationBackup");

        string rootDirectory =
            testRoot.RootDirectory;

        byte[] databaseKey =
            RandomNumberGenerator.GetBytes(32);

        Guid documentId =
            Guid.NewGuid();

        Guid firstChunkId =
            Guid.NewGuid();

        Guid secondChunkId =
            Guid.NewGuid();

        DateTime importedAt =
            new DateTime(
                2026,
                10,
                20,
                11,
                45,
                0,
                DateTimeKind.Utc);

        string databasePath =
            Path.Combine(
                rootDirectory,
                "DeskVault.db");

        string migrationPath =
            databasePath + ".migration";

        string migrationBackupPath =
            databasePath + ".migration-backup";

        const string injectedFailureMessage =
            "Injected database context creation failure after promotion.";

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        try
        {
            Directory.CreateDirectory(rootDirectory);
            AssertPbi234MigrationTestRootAcl(rootDirectory);

            CreatePlaintextDeskVaultDatabase(
                databasePath,
                documentId,
                firstChunkId,
                secondChunkId,
                importedAt);

            Assert.True(
                IsPlaintextSqliteDatabase(databasePath));

            AssertPlaintextDocumentExists(
                databasePath,
                documentId);

            Mock<IDbContextFactory<DeskVaultDbContext>> failingFactory =
                new(MockBehavior.Strict);

            failingFactory
                .Setup(factory =>
                    factory.CreateDbContextAsync(
                        It.IsAny<CancellationToken>()))
                .Returns((CancellationToken _) =>
                    Task.FromException<DeskVaultDbContext>(
                        new InvalidOperationException(
                            injectedFailureMessage)));

            // Act: allow the production migration and promotion to run,
            // then fail at the next database-context creation.
            await using (ServiceProvider failingProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey,
                    failingFactory.Object))
            {
                DatabaseInitializer initializer =
                    failingProvider.GetRequiredService<DatabaseInitializer>();

                InvalidOperationException exception =
                    await Assert.ThrowsAsync<InvalidOperationException>(
                        () => initializer.InitializeAsync(cancellationToken));

                Assert.Equal(
                    injectedFailureMessage,
                    exception.Message);

                Assert.Empty(
                    failingProvider
                        .GetRequiredService<IVaultStartupObservationReader>()
                        .ReadAll());
            }

            failingFactory.Verify(
                factory => factory.CreateDbContextAsync(
                    It.IsAny<CancellationToken>()),
                Times.Once);

            // Assert: promotion succeeded and the previous plaintext
            // database remains available as a recovery artifact.
            Assert.True(
                File.Exists(databasePath));

            Assert.False(
                File.Exists(migrationPath));

            Assert.True(
                File.Exists(migrationBackupPath));

            Assert.False(
                IsPlaintextSqliteDatabase(databasePath));

            Assert.True(
                IsPlaintextSqliteDatabase(migrationBackupPath));

            AssertPlaintextDocumentExists(
                migrationBackupPath,
                documentId);

            AssertEncryptedDocumentExists(
                databasePath,
                documentId,
                databaseKey);

            // Check explicit and inherited ACLs on the real backup produced
            // by File.Replace, while it is retained for recovery.
            var backupRules =
                AuxiliaryArtifactAclAssertions.CaptureAccessRules(
                    migrationBackupPath,
                    isDirectory: false);

            AuxiliaryArtifactAclAssertions
                .AssertProtectedArtifactAcl(
                    backupRules,
                    "retained plaintext migration backup",
                    migrationBackupPath);

            // Act: normal startup recovery with the real infrastructure.
            await using (ServiceProvider recoveryProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey))
            {
                DatabaseInitializer recoveryInitializer =
                    recoveryProvider.GetRequiredService<DatabaseInitializer>();

                await recoveryInitializer.InitializeAsync(
                    cancellationToken);

                Assert.Equal(
                    new VaultStartupObservation(
                        VaultStartupObservationCode.MigrationCompleted),
                    Assert.Single(
                        recoveryProvider
                            .GetRequiredService<IVaultStartupObservationReader>()
                            .ReadAll()));
            }

            // Assert: successful retry retains the encrypted database/data
            // and cleans up the migration recovery artifacts.
            Assert.True(
                File.Exists(databasePath));

            Assert.False(
                IsPlaintextSqliteDatabase(databasePath));

            Assert.False(
                File.Exists(migrationPath));

            Assert.False(
                File.Exists(migrationBackupPath));

            AssertEncryptedDocumentExists(
                databasePath,
                documentId,
                databaseKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseKey);

            DeletePbi234MigrationTestRoot(testRoot);
        }
    }

    /// <summary>
    /// Verifies that cancellation after creation of the plaintext staging copy preserves the canonical
    /// database and protected staging artifact, and that a later initialization safely retries migration.
    /// </summary>
    [Fact]
    public async Task PlaintextDatabase_WhenMigrationIsCancelledAfterStagingCopy_StagingRemainsProtectedAndRecoveryCleansIt()
    {
        // Arrange
        SqliteProviderBootstrap.EnsureInitialized();

        Pbi234MigrationTestRoot testRoot =
            CreatePbi234MigrationTestRoot("CancelledMigration");

        string rootDirectory =
            testRoot.RootDirectory;

        byte[] databaseKey =
            RandomNumberGenerator.GetBytes(32);

        Guid documentId = Guid.NewGuid();
        Guid firstChunkId = Guid.NewGuid();
        Guid secondChunkId = Guid.NewGuid();

        DateTime importedAt =
            new DateTime(
                2026,
                10,
                20,
                11,
                45,
                0,
                DateTimeKind.Utc);

        string databasePath =
            Path.Combine(
                rootDirectory,
                "DeskVault.db");

        string migrationPath =
            databasePath + ".migration";

        string migrationBackupPath =
            databasePath + ".migration-backup";

        using var cancellationSource =
            new CancellationTokenSource();

        Mock<IDatabaseEncryptionMigrator> cancelingMigrator =
            new(MockBehavior.Strict);

        cancelingMigrator
            .Setup(migrator =>
                migrator.MigrateAsync(
                    It.IsAny<string>(),
                    It.IsAny<byte[]>(),
                    It.IsAny<CancellationToken>()))
            .Returns((
                string migrationDatabasePath,
                byte[] migrationDatabaseKey,
                CancellationToken token) =>
            {
                cancellationSource.Cancel();

                return Task.FromCanceled(token);
            });

        try
        {
            Directory.CreateDirectory(rootDirectory);
            AssertPbi234MigrationTestRootAcl(rootDirectory);

            CreatePlaintextDeskVaultDatabase(
                databasePath,
                documentId,
                firstChunkId,
                secondChunkId,
                importedAt);

            Assert.True(
                IsPlaintextSqliteDatabase(databasePath));

            AssertPlaintextDocumentExists(
                databasePath,
                documentId);

            // Act: cancel from the migrator, after production code
            // has created the plaintext staging copy.
            await using (ServiceProvider cancellingProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey,
                    databaseEncryptionMigratorOverride:
                        cancelingMigrator.Object))
            {
                DatabaseInitializer initializer =
                    cancellingProvider.GetRequiredService<DatabaseInitializer>();

                await Assert.ThrowsAnyAsync<OperationCanceledException>(
                    () => initializer.InitializeAsync(
                        cancellationSource.Token));
            }

            cancelingMigrator.Verify(
                migrator => migrator.MigrateAsync(
                    It.IsAny<string>(),
                    It.IsAny<byte[]>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);

            // Assert: cancellation preserves the canonical plaintext database
            // and its staging copy. Neither may be treated as encrypted.
            Assert.True(
                File.Exists(databasePath));

            Assert.True(
                File.Exists(migrationPath));

            Assert.False(
                File.Exists(migrationBackupPath));

            Assert.True(
                IsPlaintextSqliteDatabase(databasePath));

            Assert.True(
                IsPlaintextSqliteDatabase(migrationPath));

            AssertPlaintextDocumentExists(
                databasePath,
                documentId);

            AssertPlaintextDocumentExists(
                migrationPath,
                documentId);

            // Verify the retained staging file's explicit and inherited ACLs.
            var migrationRules =
                AuxiliaryArtifactAclAssertions.CaptureAccessRules(
                    migrationPath,
                    isDirectory: false);

            AuxiliaryArtifactAclAssertions
                .AssertProtectedArtifactAcl(
                    migrationRules,
                    "cancelled plaintext migration staging file",
                    migrationPath);

            // Act: retry with the real production infrastructure.
            await using (ServiceProvider recoveryProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey))
            {
                DatabaseInitializer recoveryInitializer =
                    recoveryProvider.GetRequiredService<DatabaseInitializer>();

                await recoveryInitializer.InitializeAsync(
                    TestContext.Current.CancellationToken);
            }

            // Assert: recovery promotes an encrypted database, preserves data,
            // and cleans the staging and backup artifacts.
            Assert.True(
                File.Exists(databasePath));

            Assert.False(
                IsPlaintextSqliteDatabase(databasePath));

            Assert.False(
                File.Exists(migrationPath));

            Assert.False(
                File.Exists(migrationBackupPath));

            AssertEncryptedDocumentExists(
                databasePath,
                documentId,
                databaseKey);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseKey);

            DeletePbi234MigrationTestRoot(testRoot);
        }
    }

    /// <summary>
    /// Verifies that concurrent initialization attempts wait for the existing OS-held initialization
    /// lock and converge on one encrypted canonical database without residual migration artifacts.
    /// </summary>
    [Fact]
    public async Task PlaintextDatabase_WhenInitializedConcurrentlyThroughProductionInfrastructurePath_PreservesConsistentFinalState()
    {
        // Arrange
        SqliteProviderBootstrap.EnsureInitialized();

        string rootDirectory =
            CreateTemporaryDirectory();

        byte[] databaseKey =
            RandomNumberGenerator.GetBytes(32);

        Guid documentId =
            Guid.NewGuid();

        Guid firstChunkId =
            Guid.NewGuid();

        Guid secondChunkId =
            Guid.NewGuid();

        DateTime importedAt =
            new DateTime(
                2026,
                8,
                3,
                12,
                15,
                0,
                DateTimeKind.Utc);

        string databasePath =
            Path.Combine(
                rootDirectory,
                "DeskVault.db");

        string initializationLockPath =
            databasePath +
            ".initialization.lock";

        try
        {
            CreatePlaintextDeskVaultDatabase(
                databasePath,
                documentId,
                firstChunkId,
                secondChunkId,
                importedAt);

            ServiceProvider firstServiceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey);

            ServiceProvider secondServiceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey);

            // Hold the same exclusive file-sharing boundary used by the production initialization coordinator.
            await using (firstServiceProvider)
            await using (secondServiceProvider)
            using (FileStream initializationLock =
                new(
                    initializationLockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    options: FileOptions.Asynchronous))
            {
                DatabaseInitializer firstInitializer =
                    firstServiceProvider.GetRequiredService<DatabaseInitializer>();

                DatabaseInitializer secondInitializer =
                    secondServiceProvider.GetRequiredService<DatabaseInitializer>();

                TaskCompletionSource<bool> startGate =
                    new(
                        TaskCreationOptions.RunContinuationsAsynchronously);

                Task firstInitialization =
                    Task.Run(async () =>
                    {
                        await startGate.Task;

                        await firstInitializer.InitializeAsync();
                    }, TestContext.Current.CancellationToken);

                Task secondInitialization =
                    Task.Run(async () =>
                    {
                        await startGate.Task;

                        await secondInitializer.InitializeAsync();
                    }, TestContext.Current.CancellationToken);

                // Act
                startGate.SetResult(true);

                await Task.Delay(TimeSpan.FromMilliseconds(500), TestContext.Current.CancellationToken);

                // Assert
                Assert.False(
                    firstInitialization.IsCompleted);

                Assert.False(
                    secondInitialization.IsCompleted);

                // Release the competing owner only after both initialization tasks are proven to be waiting.
                initializationLock.Dispose();

                await Task.WhenAll(
                    firstInitialization,
                    secondInitialization);

                Assert.True(
                    File.Exists(
                        databasePath));

                Assert.False(
                    IsPlaintextSqliteDatabase(
                        databasePath));

                Assert.False(
                    File.Exists(
                        databasePath + ".migration"));

                Assert.False(
                    File.Exists(
                        databasePath + ".migration-backup"));

                AssertEncryptedDocumentExists(
                    databasePath,
                    documentId,
                    databaseKey);
            }
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseKey);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that upgrading a workspace-era plaintext vault preserves document metadata, chunk identity,
    /// workspace membership, and encrypted document content while establishing the current database schema.
    /// </summary>
    [Fact]
    public async Task ExistingWorkspaceEraVault_WhenUpgradedThroughProductionInfrastructurePath_PreservesExistingDataAndEstablishesCurrentSchema()
    {
        // Arrange
        SqliteProviderBootstrap.EnsureInitialized();

        string rootDirectory =
            CreateTemporaryDirectory();

        byte[] databaseKey =
            RandomNumberGenerator.GetBytes(32);

        byte[]? documentEncryptionKey = null;

        Guid documentId =
            Guid.NewGuid();

        Guid legacyChunkId =
            Guid.NewGuid();

        Guid workspaceId =
            Guid.NewGuid();

        DateTime importedAt =
            new DateTime(
                2026,
                8,
                20,
                10,
                30,
                0,
                DateTimeKind.Utc);

        const string chunkText =
            "Existing workspace-era data must survive schema evolution.";

        string databasePath =
            Path.Combine(
                rootDirectory,
                "DeskVault.db");

        string expectedStoredFilePath =
            Path.Combine(
                rootDirectory,
                "Documents",
                $"{documentId}.dvault");

        try
        {
            // Build the historical workspace-era schema first; production initialization must upgrade this existing data.
            DbContextOptions<DeskVaultDbContext> options =
                new DbContextOptionsBuilder<DeskVaultDbContext>()
                    .UseSqlite(
                        $"Data Source={databasePath};Pooling=False")
                    .Options;

            await using (var legacyDbContext =
                new DeskVaultDbContext(options))
            {
                await legacyDbContext.Database.MigrateAsync("20260917093951_AddWorkspacePersistence", cancellationToken: TestContext.Current.CancellationToken);

                await legacyDbContext.Database.CloseConnectionAsync();
            }

            await using (SqliteConnection connection =
                new($"Data Source={databasePath};Pooling=False"))
            {
                await connection.OpenAsync(TestContext.Current.CancellationToken);

                await using SqliteCommand command =
                    connection.CreateCommand();

                command.CommandText =
                    """
                INSERT INTO "Documents" (
                    "Id",
                    "FileName",
                    "DisplayName",
                    "Sha256Hash",
                    "ImportedAt",
                    "Status",
                    "StoredFilePath",
                    "ProcessingGeneration",
                    "LastSuccessfulProcessingGeneration")
                VALUES (
                    $documentId,
                    'workspace-era-test.txt',
                    'Workspace Era Test',
                    'cccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccccc',
                    $importedAt,
                    $status,
                    $storedFilePath,
                    0,
                    0);

                INSERT INTO "DocumentChunks" (
                    "Id",
                    "DocumentId",
                    "Order",
                    "Text",
                    "ContentHash",
                    "ProcessingGeneration")
                VALUES (
                    $chunkId,
                    $documentId,
                    0,
                    $chunkText,
                    $contentHash,
                    0);

                INSERT INTO "Workspaces" (
                    "Id",
                    "Name",
                    "Type",
                    "LastActiveDocumentId")
                VALUES (
                    $workspaceId,
                    'Existing Research Workspace',
                    1,
                    $documentId);

                INSERT INTO "WorkspaceDocumentMemberships" (
                    "WorkspaceId",
                    "DocumentId",
                    "Order")
                VALUES (
                    $workspaceId,
                    $documentId,
                    0);
                """;

                command.Parameters.AddWithValue(
                    "$documentId",
                    documentId.ToString().ToUpperInvariant());

                command.Parameters.AddWithValue(
                    "$importedAt",
                    importedAt.ToString("O"));

                command.Parameters.AddWithValue(
                    "$status",
                    (int)DocumentStatus.Available);

                command.Parameters.AddWithValue(
                    "$storedFilePath",
                    expectedStoredFilePath);

                command.Parameters.AddWithValue(
                    "$chunkId",
                    legacyChunkId.ToString().ToUpperInvariant());

                command.Parameters.AddWithValue(
                    "$chunkText",
                    chunkText);

                command.Parameters.AddWithValue(
                    "$contentHash",
                    DocumentChunkIdentity.ComputeContentHash(
                        chunkText));

                command.Parameters.AddWithValue(
                    "$workspaceId",
                    workspaceId.ToString().ToUpperInvariant());

                await command.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            documentEncryptionKey =
                RandomNumberGenerator.GetBytes(32);

            byte[] existingSourceContent =
                Encoding.UTF8.GetBytes(
                    "Existing encrypted source artifact must survive schema evolution.");

            var dataPaths =
                new DeskVaultDataPaths(
                    rootDirectory);

            var documentEncryptionService =
                new DocumentEncryptionService(
                    new TestDocumentEncryptionKeyService(
                        documentEncryptionKey),
                    NullLogger<DocumentEncryptionService>.Instance);

            var storageService =
                new FileSystemStorageService(
                    documentEncryptionService,
                    dataPaths,
                    new DocumentArtifactPathResolver(dataPaths),
                    NullLogger<FileSystemStorageService>.Instance);

            string sourceFilePath =
                Path.Combine(
                    rootDirectory,
                    "existing-source.txt");

            await File.WriteAllBytesAsync(sourceFilePath, existingSourceContent, TestContext.Current.CancellationToken);

            // Store an encrypted document artifact before database migration to verify schema evolution preserves it.
            string storedArtifactPath =
                await storageService.StoreAsync(sourceFilePath, documentId, TestContext.Current.CancellationToken);

            Assert.Equal(
                expectedStoredFilePath,
                storedArtifactPath);

            Assert.True(
                IsPlaintextSqliteDatabase(
                    databasePath));

            ServiceProvider serviceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey);

            await using (serviceProvider)
            {
                DatabaseInitializer initializer =
                    serviceProvider.GetRequiredService<DatabaseInitializer>();

                // Act
                await initializer.InitializeAsync(TestContext.Current.CancellationToken);

                // Assert
                Assert.False(
                    IsPlaintextSqliteDatabase(
                        databasePath));

                Assert.False(
                    File.Exists(
                        databasePath + ".migration"));

                Assert.False(
                    File.Exists(
                        databasePath + ".migration-backup"));

                IDbContextFactory<DeskVaultDbContext> factory =
                    serviceProvider.GetRequiredService<
                        IDbContextFactory<DeskVaultDbContext>>();

                await using DeskVaultDbContext dbContext =
                    await factory.CreateDbContextAsync(TestContext.Current.CancellationToken);

                DocumentEntity document =
                    Assert.Single(
                        await dbContext.Documents
                            .AsNoTracking()
                            .Where(
                                document =>
                                    document.Id ==
                                    documentId)
                            .ToListAsync(cancellationToken: TestContext.Current.CancellationToken));

                Assert.Equal(
                    documentId,
                    document.Id);

                Assert.Equal(
                    "workspace-era-test.txt",
                    document.FileName);

                Assert.Equal(
                    "Workspace Era Test",
                    document.DisplayName);

                Assert.Equal(
                    importedAt,
                    document.ImportedAt);

                Assert.Equal(
                    DocumentStatus.Available,
                    (DocumentStatus)document.Status);

                Assert.Equal(
                    expectedStoredFilePath,
                    document.StoredFilePath);

                Assert.Equal(
                    0L,
                    document.ProcessingGeneration);

                Assert.Equal(
                    0L,
                    document.LastSuccessfulProcessingGeneration);

                DocumentChunkEntity chunk =
                    Assert.Single(
                        await dbContext.DocumentChunks
                            .AsNoTracking()
                            .Where(
                                chunk =>
                                    chunk.DocumentId ==
                                    documentId)
                            .ToListAsync(cancellationToken: TestContext.Current.CancellationToken));

                Assert.NotEqual(
                    legacyChunkId,
                    chunk.Id);

                Assert.Equal(
                    DocumentChunkIdentity.CreateLogicalId(
                        documentId,
                        0),
                    chunk.Id);

                Assert.Equal(
                    documentId,
                    chunk.DocumentId);

                Assert.Equal(
                    chunkText,
                    chunk.Text);

                Assert.Equal(
                    DocumentChunkIdentity.ComputeContentHash(
                        chunkText),
                    chunk.ContentHash);

                Assert.Equal(
                    0L,
                    chunk.ProcessingGeneration);

                Assert.Null(
                    chunk.SourceLocationStartLine);

                Assert.Null(
                    chunk.SourceLocationEndLine);

                WorkspaceEntity workspace =
                    Assert.Single(
                        await dbContext.Workspaces
                            .AsNoTracking()
                            .Where(
                                workspace =>
                                    workspace.Id ==
                                    workspaceId)
                            .ToListAsync(cancellationToken: TestContext.Current.CancellationToken));

                Assert.Equal(
                    workspaceId,
                    workspace.Id);

                Assert.Equal(
                    "Existing Research Workspace",
                    workspace.Name);

                Assert.Null(
                    workspace.Description);

                Assert.Equal(
                    1,
                    workspace.Type);

                Assert.Equal(
                    documentId,
                    workspace.LastActiveDocumentId);

                Assert.NotEqual(
                    default,
                    workspace.LastUpdated);

                WorkspaceDocumentMembershipEntity membership =
                    Assert.Single(
                        await dbContext.WorkspaceDocumentMemberships
                            .AsNoTracking()
                            .Where(
                                membership =>
                                    membership.WorkspaceId ==
                                    workspaceId &&
                                    membership.DocumentId ==
                                    documentId)
                            .ToListAsync(cancellationToken: TestContext.Current.CancellationToken));

                Assert.Equal(
                    workspaceId,
                    membership.WorkspaceId);

                Assert.Equal(
                    documentId,
                    membership.DocumentId);

                Assert.Equal(
                    0,
                    membership.Order);

                SearchDocumentsHandler searchHandler =
                    serviceProvider.GetRequiredService<
                        SearchDocumentsHandler>();

                SearchDocumentsPage searchPage =
                    await searchHandler.HandleAsync(new SearchDocumentsQuery(
                            "workspace-era data"), TestContext.Current.CancellationToken);

                IReadOnlyList<SearchDocumentsResult> searchResults =
                    searchPage.Results;

                SearchDocumentsResult matchingResult =
                    Assert.Single(
                        searchResults,
                        result =>
                            result.DocumentId ==
                            documentId);

                Assert.Equal(
                    "Workspace Era Test",
                    matchingResult.DisplayName);

                Assert.Contains(
                    matchingResult.Matches,
                    match =>
                        match.Context.Contains(
                            "Existing workspace-era data",
                            StringComparison.OrdinalIgnoreCase));
            }

            var documentReader =
                new EncryptedDocumentReader(
                    documentEncryptionService,
                    new DocumentArtifactPathResolver(
                        dataPaths),
                    NullLogger<EncryptedDocumentReader>.Instance);

            string expectedSourceContentHash =
                Convert.ToHexString(
                    SHA256.HashData(
                        existingSourceContent))
                .ToLowerInvariant();

            await using Stream decryptedArtifact =
                await documentReader.OpenReadAsync(
                    documentId,
                    expectedSourceContentHash,
                    DocumentProcessingOptions.DefaultMaxDecryptedDocumentBytes,
                    TestContext.Current.CancellationToken);

            using var decryptedMemory =
                new MemoryStream();

            await decryptedArtifact.CopyToAsync(decryptedMemory, TestContext.Current.CancellationToken);

            Assert.Equal(
                existingSourceContent,
                decryptedMemory.ToArray());
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseKey);

            if (documentEncryptionKey is not null)
            {
                CryptographicOperations.ZeroMemory(
                    documentEncryptionKey);
            }

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Verifies that a deliberately failing schema migration leaves existing vault data recoverable
    /// and that correcting the fixture allows a subsequent initialization to complete the upgrade.
    /// </summary>
    [Fact]
    public async Task ExistingWorkspaceEraVault_WhenSchemaMigrationFails_RetryCompletesUpgradeSafely()
    {
        // Arrange
        SqliteProviderBootstrap.EnsureInitialized();

        string rootDirectory =
            CreateTemporaryDirectory();

        byte[] databaseKey =
            RandomNumberGenerator.GetBytes(32);

        Guid documentId =
            Guid.NewGuid();

        Guid firstChunkId =
            DocumentChunkIdentity.CreateLogicalId(
                documentId,
                0);

        Guid secondChunkId =
            DocumentChunkIdentity.CreateLogicalId(
                documentId,
                1);

        Guid workspaceId =
            Guid.NewGuid();

        DateTime importedAt =
            new DateTime(
                2026,
                8,
                21,
                10,
                30,
                0,
                DateTimeKind.Utc);

        const string firstChunkText =
            "Existing data must remain intact when schema migration fails.";

        const string secondChunkText =
            "The migration must be safely retryable after the failure is corrected.";

        string databasePath =
            Path.Combine(
                rootDirectory,
                "DeskVault.db");

        string databasePassword =
            Convert.ToBase64String(
                databaseKey);

        try
        {
            // Construct the pre-upgrade workspace schema and seed data that must survive failure and retry.
            DbContextOptions<DeskVaultDbContext> legacyOptions =
                new DbContextOptionsBuilder<DeskVaultDbContext>()
                    .UseSqlite(
                        $"Data Source={databasePath};Pooling=False")
                    .Options;

            await using (var legacyDbContext =
                new DeskVaultDbContext(legacyOptions))
            {
                await legacyDbContext.Database.MigrateAsync("20260917093951_AddWorkspacePersistence", cancellationToken: TestContext.Current.CancellationToken);

                await legacyDbContext.Database.CloseConnectionAsync();
            }

            await using (SqliteConnection legacyConnection =
                new(
                    $"Data Source={databasePath};Pooling=False"))
            {
                await legacyConnection.OpenAsync(TestContext.Current.CancellationToken);

                await using SqliteCommand legacyCommand =
                    legacyConnection.CreateCommand();

                legacyCommand.CommandText =
                    """
                INSERT INTO "Documents" (
                    "Id",
                    "FileName",
                    "DisplayName",
                    "Sha256Hash",
                    "ImportedAt",
                    "Status",
                    "StoredFilePath",
                    "ProcessingGeneration",
                    "LastSuccessfulProcessingGeneration")
                VALUES (
                    $documentId,
                    'schema-retry-test.txt',
                    'Schema Retry Test',
                    'dddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddddd',
                    $importedAt,
                    $status,
                    $storedFilePath,
                    0,
                    0);

                INSERT INTO "DocumentChunks" (
                    "Id",
                    "DocumentId",
                    "Order",
                    "Text",
                    "ContentHash",
                    "ProcessingGeneration")
                VALUES (
                    $firstChunkId,
                    $documentId,
                    0,
                    $firstChunkText,
                    $firstChunkContentHash,
                    0);

                INSERT INTO "DocumentChunks" (
                    "Id",
                    "DocumentId",
                    "Order",
                    "Text",
                    "ContentHash",
                    "ProcessingGeneration")
                VALUES (
                    $secondChunkId,
                    $documentId,
                    1,
                    $secondChunkText,
                    $secondChunkContentHash,
                    0);

                INSERT INTO "Workspaces" (
                    "Id",
                    "Name",
                    "Type",
                    "LastActiveDocumentId")
                VALUES (
                    $workspaceId,
                    'Schema Retry Workspace',
                    1,
                    $documentId);

                INSERT INTO "WorkspaceDocumentMemberships" (
                    "WorkspaceId",
                    "DocumentId",
                    "Order")
                VALUES (
                    $workspaceId,
                    $documentId,
                    0);
                """;

                legacyCommand.Parameters.AddWithValue(
                    "$documentId",
                    documentId.ToString().ToUpperInvariant());

                legacyCommand.Parameters.AddWithValue(
                    "$importedAt",
                    importedAt.ToString("O"));

                legacyCommand.Parameters.AddWithValue(
                    "$status",
                    (int)DocumentStatus.Available);

                legacyCommand.Parameters.AddWithValue(
                    "$storedFilePath",
                    Path.Combine(
                        rootDirectory,
                        "Documents",
                        $"{documentId}.dvault"));

                legacyCommand.Parameters.AddWithValue(
                    "$firstChunkId",
                    firstChunkId.ToString().ToUpperInvariant());

                legacyCommand.Parameters.AddWithValue(
                    "$firstChunkText",
                    firstChunkText);

                legacyCommand.Parameters.AddWithValue(
                    "$firstChunkContentHash",
                    DocumentChunkIdentity.ComputeContentHash(
                        firstChunkText));

                legacyCommand.Parameters.AddWithValue(
                    "$secondChunkId",
                    secondChunkId.ToString().ToUpperInvariant());

                legacyCommand.Parameters.AddWithValue(
                    "$secondChunkText",
                    secondChunkText);

                legacyCommand.Parameters.AddWithValue(
                    "$secondChunkContentHash",
                    DocumentChunkIdentity.ComputeContentHash(
                        secondChunkText));

                legacyCommand.Parameters.AddWithValue(
                    "$workspaceId",
                    workspaceId.ToString().ToUpperInvariant());

                await legacyCommand.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            ServiceProvider encryptionServiceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey);

            await using (encryptionServiceProvider)
            {
                IDatabaseEncryptionMigrator encryptionMigrator =
                    encryptionServiceProvider.GetRequiredService<
                        IDatabaseEncryptionMigrator>();

                await encryptionMigrator.MigrateAsync(databasePath, databaseKey, TestContext.Current.CancellationToken);
            }

            Assert.False(
                IsPlaintextSqliteDatabase(
                    databasePath));

            await using (SqliteConnection setupConnection =
                new(
                    $"Data Source={databasePath};Password={databasePassword};Pooling=False"))
            {
                await setupConnection.OpenAsync(TestContext.Current.CancellationToken);

                await using SqliteCommand setupCommand =
                    setupConnection.CreateCommand();

                // Deliberately create a partial current-schema shape so the pending migration fails deterministically.
                setupCommand.CommandText =
                    """
                ALTER TABLE "Workspaces"
                ADD COLUMN "LastUpdated" TEXT;
                """;

                await setupCommand.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            // Act - first initialization must fail during the pending schema migration.
            ServiceProvider failingServiceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey);

            await using (failingServiceProvider)
            {
                DatabaseInitializer initializer =
                    failingServiceProvider.GetRequiredService<DatabaseInitializer>();

                Exception exception =
                    await Assert.ThrowsAnyAsync<Exception>(
                        () =>
                            initializer.InitializeAsync(TestContext.Current.CancellationToken));

                Assert.Contains(
                    "LastUpdated",
                    exception.ToString(),
                    StringComparison.OrdinalIgnoreCase);
            }

            // Assert - the failed migration was not recorded as successfully applied.
            await using (SqliteConnection failedConnection =
                new(
                    $"Data Source={databasePath};Password={databasePassword};Pooling=False"))
            {
                await failedConnection.OpenAsync(TestContext.Current.CancellationToken);

                await using SqliteCommand migrationHistoryCommand =
                    failedConnection.CreateCommand();

                migrationHistoryCommand.CommandText =
                    """
                SELECT COUNT(*)
                FROM "__EFMigrationsHistory"
                WHERE "MigrationId" = '20260922113712_AddWorkspaceMetadata';
                """;

                object? result =
                    await migrationHistoryCommand.ExecuteScalarAsync(TestContext.Current.CancellationToken);

                Assert.Equal(
                    0L,
                    Convert.ToInt64(result));

                migrationHistoryCommand.CommandText =
                    """
                    SELECT COUNT(*)
                    FROM "__EFMigrationsHistory"
                    WHERE "MigrationId" =
                        '20261007051818_PersistIndependentKnowledgeAvailability';
                    """;

                object? knowledgeMigrationResult =
                    await migrationHistoryCommand.ExecuteScalarAsync(TestContext.Current.CancellationToken);

                Assert.Equal(
                    0L,
                    Convert.ToInt64(
                        knowledgeMigrationResult));

                await using SqliteCommand documentCountCommand =
                    failedConnection.CreateCommand();

                documentCountCommand.CommandText =
                    """
                SELECT COUNT(*)
                FROM "Documents"
                WHERE "Id" = $documentId;
                """;

                documentCountCommand.Parameters.AddWithValue(
                    "$documentId",
                    documentId.ToString().ToUpperInvariant());

                object? documentCountResult =
                    await documentCountCommand.ExecuteScalarAsync(TestContext.Current.CancellationToken);

                Assert.Equal(
                    1L,
                    Convert.ToInt64(documentCountResult));
            }

            // Repair the deliberately invalid schema state so the migration can be retried.
            await using (SqliteConnection repairConnection =
                new(
                    $"Data Source={databasePath};Password={databasePassword};Pooling=False"))
            {
                await repairConnection.OpenAsync(TestContext.Current.CancellationToken);

                await using SqliteCommand repairCommand =
                    repairConnection.CreateCommand();

                repairCommand.CommandText =
                    """
                ALTER TABLE "Workspaces"
                DROP COLUMN "LastUpdated";
                """;

                await repairCommand.ExecuteNonQueryAsync(TestContext.Current.CancellationToken);
            }

            // Act - retry against the same vault.
            ServiceProvider retryServiceProvider =
                BuildServiceProvider(
                    rootDirectory,
                    databaseKey);

            await using (retryServiceProvider)
            {
                DatabaseInitializer initializer =
                    retryServiceProvider.GetRequiredService<DatabaseInitializer>();

                await initializer.InitializeAsync(TestContext.Current.CancellationToken);

                IDbContextFactory<DeskVaultDbContext> factory =
                    retryServiceProvider.GetRequiredService<
                        IDbContextFactory<DeskVaultDbContext>>();

                await using DeskVaultDbContext dbContext =
                    await factory.CreateDbContextAsync(TestContext.Current.CancellationToken);

                DocumentEntity document =
                    Assert.Single(
                        await dbContext.Documents
                            .AsNoTracking()
                            .Where(
                                document =>
                                    document.Id ==
                                    documentId)
                            .ToListAsync(cancellationToken: TestContext.Current.CancellationToken));

                Assert.Equal(
                    documentId,
                    document.Id);

                Assert.Equal(
                    "schema-retry-test.txt",
                    document.FileName);

                Assert.Equal(
                    "Schema Retry Test",
                    document.DisplayName);

                Assert.Equal(
                    importedAt,
                    document.ImportedAt);

                Assert.Equal(
                    DocumentStatus.Available,
                    (DocumentStatus)document.Status);

                Assert.Equal(
                    0L,
                    document.ProcessingGeneration);

                Assert.Equal(
                    0L,
                    document.LastSuccessfulProcessingGeneration);

                Assert.Equal(
                    DocumentLifecycleState.Active,
                    (DocumentLifecycleState)
                        document.LifecycleState);

                Assert.Equal(
                    DocumentProcessingState.Succeeded,
                    (DocumentProcessingState)
                        document.ProcessingState);

                List<DocumentKnowledgeAvailabilityEntity>
                    knowledgeAvailabilities =
                        await dbContext.DocumentKnowledgeAvailabilities
                            .AsNoTracking()
                            .Where(
                                availability =>
                                    availability.DocumentId ==
                                    documentId)
                            .ToListAsync(cancellationToken: TestContext.Current.CancellationToken);

                DocumentKnowledgeAvailabilityEntity
                    keywordSearchAvailability =
                        Assert.Single(
                            knowledgeAvailabilities,
                            availability =>
                                availability.Representation ==
                                (int)
                                    DocumentKnowledgeRepresentationKind
                                        .KeywordSearch);

                Assert.Equal(
                    DocumentKnowledgeAvailabilityState.Available,
                    (DocumentKnowledgeAvailabilityState)
                        keywordSearchAvailability.State);

                Assert.Equal(
                    0L,
                    keywordSearchAvailability
                        .LastAvailableProcessingGeneration);

                List<DocumentChunkEntity> chunks =
                    await dbContext.DocumentChunks
                        .AsNoTracking()
                        .Where(
                            chunk =>
                                chunk.DocumentId ==
                                documentId)
                        .OrderBy(
                            chunk =>
                                chunk.Order)
                        .ToListAsync(cancellationToken: TestContext.Current.CancellationToken);

                Assert.Equal(
                    2,
                    chunks.Count);

                Assert.Equal(
                    firstChunkId,
                    chunks[0].Id);

                Assert.Equal(
                    firstChunkText,
                    chunks[0].Text);

                Assert.Equal(
                    DocumentChunkIdentity.ComputeContentHash(
                        firstChunkText),
                    chunks[0].ContentHash);

                Assert.Equal(
                    secondChunkId,
                    chunks[1].Id);

                Assert.Equal(
                    secondChunkText,
                    chunks[1].Text);

                Assert.Equal(
                    DocumentChunkIdentity.ComputeContentHash(
                        secondChunkText),
                    chunks[1].ContentHash);

                WorkspaceEntity workspace =
                    Assert.Single(
                        await dbContext.Workspaces
                            .AsNoTracking()
                            .Where(
                                workspace =>
                                    workspace.Id ==
                                    workspaceId)
                            .ToListAsync(cancellationToken: TestContext.Current.CancellationToken));

                Assert.Equal(
                    workspaceId,
                    workspace.Id);

                Assert.Equal(
                    "Schema Retry Workspace",
                    workspace.Name);

                Assert.Equal(
                    documentId,
                    workspace.LastActiveDocumentId);

                Assert.NotEqual(
                    default,
                    workspace.LastUpdated);

                WorkspaceDocumentMembershipEntity membership =
                    Assert.Single(
                        await dbContext.WorkspaceDocumentMemberships
                            .AsNoTracking()
                            .Where(
                                membership =>
                                    membership.WorkspaceId ==
                                    workspaceId &&
                                    membership.DocumentId ==
                                    documentId)
                            .ToListAsync(cancellationToken: TestContext.Current.CancellationToken));

                Assert.Equal(
                    workspaceId,
                    membership.WorkspaceId);

                Assert.Equal(
                    documentId,
                    membership.DocumentId);

                Assert.Equal(
                    0,
                    membership.Order);
            }

            Assert.False(
                IsPlaintextSqliteDatabase(
                    databasePath));

            Assert.False(
                File.Exists(
                    databasePath + ".migration"));

            Assert.False(
                File.Exists(
                    databasePath + ".migration-backup"));

            await using SqliteConnection finalConnection =
                new(
                    $"Data Source={databasePath};Password={databasePassword};Pooling=False");

            await finalConnection.OpenAsync(TestContext.Current.CancellationToken);

            await using SqliteCommand finalMigrationHistoryCommand =
                finalConnection.CreateCommand();

            finalMigrationHistoryCommand.CommandText =
                """
                SELECT COUNT(*)
                FROM "__EFMigrationsHistory"
                WHERE "MigrationId" = '20260922113712_AddWorkspaceMetadata';
                """;

            object? finalResult =
                await finalMigrationHistoryCommand.ExecuteScalarAsync(TestContext.Current.CancellationToken);

            Assert.Equal(
                1L,
                Convert.ToInt64(finalResult));

            finalMigrationHistoryCommand.CommandText =
                """
                    SELECT COUNT(*)
                    FROM "__EFMigrationsHistory"
                    WHERE "MigrationId" =
                        '20261007051818_PersistIndependentKnowledgeAvailability';
                    """;

            object? finalKnowledgeMigrationResult =
                await finalMigrationHistoryCommand.ExecuteScalarAsync(TestContext.Current.CancellationToken);

            Assert.Equal(
                1L,
                Convert.ToInt64(
                    finalKnowledgeMigrationResult));
        }
        finally
        {
            CryptographicOperations.ZeroMemory(
                databaseKey);

            DeleteTemporaryDirectory(
                rootDirectory);
        }
    }

    /// <summary>
    /// Creates a representative plaintext DeskVault database at the historical schema boundary
    /// used by the production plaintext-to-encrypted migration.
    /// </summary>
    /// <param name="databasePath">The canonical path at which the plaintext database is created.</param>
    /// <param name="documentId">The identity of the seeded document.</param>
    /// <param name="firstChunkId">The supplied identity of the first legacy document chunk.</param>
    /// <param name="secondChunkId">The supplied identity of the second legacy document chunk.</param>
    /// <param name="importedAt">The UTC import timestamp persisted for the seeded document.</param>
    /// <param name="status">The document status to persist in the legacy fixture.</param>
    private static void CreatePlaintextDeskVaultDatabase(
        string databasePath,
        Guid documentId,
        Guid firstChunkId,
        Guid secondChunkId,
        DateTime importedAt,
        DocumentStatus status = DocumentStatus.Available)
    {
        sqlite3? database = null;

        try
        {
            // Use raw SQLite deliberately so this fixture is not affected by the production encrypted-provider setup.
            int openResult =
                raw.sqlite3_open(
                    databasePath,
                    out database);

            Assert.Equal(
                raw.SQLITE_OK,
                openResult);

            string documentIdValue =
                documentId
                    .ToString()
                    .ToUpperInvariant();

            string firstChunkIdValue =
                firstChunkId
                    .ToString()
                    .ToUpperInvariant();

            string secondChunkIdValue =
                secondChunkId
                    .ToString()
                    .ToUpperInvariant();

            string importedAtValue =
                importedAt.ToString(
                    "O");

            string storedFilePath =
                Path.Combine(
                    Path.GetDirectoryName(
                        databasePath)!,
                    "Documents",
                    "migration-test.dvault");

            string sql =
                $"""
                CREATE TABLE "__EFMigrationsHistory" (
                    "MigrationId" TEXT NOT NULL CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY,
                    "ProductVersion" TEXT NOT NULL
                );

                CREATE TABLE "Documents" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_Documents" PRIMARY KEY,
                    "FileName" TEXT NOT NULL,
                    "DisplayName" TEXT NOT NULL,
                    "Sha256Hash" TEXT NOT NULL,
                    "ImportedAt" TEXT NOT NULL,
                    "Status" INTEGER NOT NULL,
                    "StoredFilePath" TEXT NOT NULL
                );

                CREATE TABLE "DocumentChunks" (
                    "Id" TEXT NOT NULL CONSTRAINT "PK_DocumentChunks" PRIMARY KEY,
                    "DocumentId" TEXT NOT NULL,
                    "Order" INTEGER NOT NULL,
                    "Text" TEXT NOT NULL,
                    CONSTRAINT "FK_DocumentChunks_Documents_DocumentId"
                        FOREIGN KEY ("DocumentId")
                        REFERENCES "Documents" ("Id")
                        ON DELETE CASCADE
                );

                CREATE INDEX "IX_DocumentChunks_DocumentId"
                    ON "DocumentChunks" ("DocumentId");

                CREATE UNIQUE INDEX "IX_DocumentChunks_DocumentId_Order"
                    ON "DocumentChunks" ("DocumentId", "Order");

                CREATE INDEX "IX_Documents_ImportedAt"
                    ON "Documents" ("ImportedAt");

                CREATE UNIQUE INDEX "IX_Documents_Sha256Hash"
                    ON "Documents" ("Sha256Hash");

                INSERT INTO "__EFMigrationsHistory" (
                    "MigrationId",
                    "ProductVersion")
                VALUES (
                    '20260821094306_InitialCreate',
                    '10.0.11');

                INSERT INTO "Documents" (
                    "Id",
                    "FileName",
                    "DisplayName",
                    "Sha256Hash",
                    "ImportedAt",
                    "Status",
                    "StoredFilePath")
                VALUES (
                    '{documentIdValue}',
                    'migration-test.txt',
                    'Plaintext Migration Test',
                    'aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa',
                    '{importedAtValue}',
                    {(int)status},
                    '{storedFilePath.Replace("'", "''")}');

                INSERT INTO "DocumentChunks" (
                    "Id",
                    "DocumentId",
                    "Order",
                    "Text")
                VALUES (
                    '{firstChunkIdValue}',
                    '{documentIdValue}',
                    0,
                    'The plaintext migration test contains searchable content.');

                INSERT INTO "DocumentChunks" (
                    "Id",
                    "DocumentId",
                    "Order",
                    "Text")
                VALUES (
                    '{secondChunkIdValue}',
                    '{documentIdValue}',
                    1,
                    'This second chunk verifies that chunk ordering and content survive migration.');
                """;

            int createResult =
                raw.sqlite3_exec(
                    database,
                    sql);

            Assert.Equal(
                raw.SQLITE_OK,
                createResult);
        }
        finally
        {
            if (database is not null)
            {
                raw.sqlite3_close(
                    database);
            }
        }
    }

    /// <summary>
    /// Opens a plaintext SQLite fixture through the native SQLite API and verifies that the expected
    /// document row remains present in the database.
    /// </summary>
    /// <param name="databasePath">The path to the plaintext database being inspected.</param>
    /// <param name="documentId">The document identity expected in the database.</param>
    private static void AssertPlaintextDocumentExists(
        string databasePath,
        Guid documentId)
    {
        sqlite3? database = null;
        sqlite3_stmt? statement = null;

        try
        {
            int openResult =
                raw.sqlite3_open(
                    databasePath,
                    out database);

            Assert.Equal(
                raw.SQLITE_OK,
                openResult);

            // Inspect only the document identity; document content is not needed for this migration-preservation assertion.
            int prepareResult =
                raw.sqlite3_prepare_v2(
                    database,
                    "SELECT \"Id\" FROM \"Documents\";",
                    out statement);

            Assert.Equal(
                raw.SQLITE_OK,
                prepareResult);

            int stepResult =
                raw.sqlite3_step(
                    statement);

            Assert.Equal(
                raw.SQLITE_ROW,
                stepResult);

            string storedId =
                raw.sqlite3_column_text(
                    statement,
                    0)
                    .utf8_to_string();

            Assert.Equal(
                documentId.ToString().ToUpperInvariant(),
                storedId);
        }
        finally
        {
            if (statement is not null)
            {
                raw.sqlite3_finalize(
                    statement);
            }

            if (database is not null)
            {
                raw.sqlite3_close(
                    database);
            }
        }
    }

    /// <summary>
    /// Opens an encrypted SQLite fixture with the supplied database key and verifies that the expected
    /// document row can still be read through the SQLite3MC native API.
    /// </summary>
    /// <param name="databasePath">The path to the encrypted database being inspected.</param>
    /// <param name="documentId">The document identity expected in the database.</param>
    /// <param name="databaseKey">The database key used to authenticate the encrypted database.</param>
    private static void AssertEncryptedDocumentExists(
        string databasePath,
        Guid documentId,
        byte[] databaseKey)
    {
        sqlite3? database = null;
        sqlite3_stmt? statement = null;

        try
        {
            int openResult =
                raw.sqlite3_open(
                    databasePath,
                    out database);

            Assert.Equal(
                raw.SQLITE_OK,
                openResult);

            // Match the encoded password representation consumed by the configured SQLite3MC provider.
            byte[] databasePasswordBytes =
                Encoding.UTF8.GetBytes(
                    Convert.ToBase64String(
                        databaseKey));

            try
            {
                int keyResult =
                    raw.sqlite3_key(
                        database,
                        databasePasswordBytes);

                Assert.Equal(
                    raw.SQLITE_OK,
                    keyResult);
            }
            finally
            {
                // The encoded provider password is operation-owned transient key material.
                CryptographicOperations.ZeroMemory(
                    databasePasswordBytes);
            }

            int prepareResult =
                raw.sqlite3_prepare_v2(
                    database,
                    "SELECT \"Id\" FROM \"Documents\";",
                    out statement);

            Assert.Equal(
                raw.SQLITE_OK,
                prepareResult);

            int stepResult =
                raw.sqlite3_step(
                    statement);

            Assert.Equal(
                raw.SQLITE_ROW,
                stepResult);

            string storedId =
                raw.sqlite3_column_text(
                    statement,
                    0)
                    .utf8_to_string();

            Assert.Equal(
                documentId.ToString().ToUpperInvariant(),
                storedId);
        }
        finally
        {
            if (statement is not null)
            {
                raw.sqlite3_finalize(
                    statement);
            }

            if (database is not null)
            {
                raw.sqlite3_close(
                    database);
            }
        }
    }

    /// <summary>
    /// Completes a successful authentication transition on the supplied test security session
    /// so production Infrastructure services can exercise their authorized retrieval paths.
    /// </summary>
    /// <param name="securitySession">The application security session to authenticate.</param>
    private static void AuthenticateSession(
        IApplicationSecuritySession securitySession)
    {
        ApplicationSecuritySessionAttempt attempt =
            securitySession.BeginAuthentication();

        Assert.True(
            securitySession.TryCompleteAuthentication(
                attempt,
                ApplicationAuthenticationOutcome.Succeeded));
    }

    /// <summary>
    /// Builds the production Application and Infrastructure dependency-injection composition for an
    /// isolated vault root, using test key services and optional fault-injection overrides.
    /// </summary>
    /// <param name="rootDirectory">The isolated root directory used by the test vault.</param>
    /// <param name="databaseKey">The database key supplied to the test key-service implementations.</param>
    /// <param name="dbContextFactoryOverride">An optional database-context factory used to inject initialization failures.</param>
    /// <param name="databaseEncryptionMigratorOverride">An optional migrator used to inject migration cancellation or failure.</param>
    /// <param name="startupObservationPublisherOverride">An optional publisher used to inject diagnostic-publication failures.</param>
    /// <returns>A service provider containing the production Application and Infrastructure registrations.</returns>
    private static ServiceProvider BuildServiceProvider(
        string rootDirectory,
        byte[] databaseKey,
        IDbContextFactory<DeskVaultDbContext>? dbContextFactoryOverride = null,
        IDatabaseEncryptionMigrator? databaseEncryptionMigratorOverride = null,
        IVaultStartupObservationPublisher? startupObservationPublisherOverride = null)
    {
        // Compose the same Application and Infrastructure registrations used by production startup.
        var services =
            new ServiceCollection();

        services.AddLogging();

        IConfiguration configuration =
            new ConfigurationBuilder()
                .Build();

        services.AddSingleton(
            new DeskVaultDataPaths(
                rootDirectory));

        services.AddApplication();

        services.AddInfrastructure(
            configuration);

        var testDatabaseEncryptionKeyService =
            new TestDatabaseEncryptionKeyService(
                databaseKey);

        services.AddSingleton<IDatabaseEncryptionKeyService>(
            testDatabaseEncryptionKeyService);

        services.AddSingleton<IDatabaseEncryptionKeyProvisioningService>(
            testDatabaseEncryptionKeyService);

        // Overrides isolate the selected failure boundary while leaving the remaining production registrations intact.
        if (dbContextFactoryOverride is not null)
        {
            services.AddSingleton<IDbContextFactory<DeskVaultDbContext>>(
                dbContextFactoryOverride);
        }

        if (databaseEncryptionMigratorOverride is not null)
        {
            services.AddSingleton<IDatabaseEncryptionMigrator>(
                databaseEncryptionMigratorOverride);
        }

        // Register the publisher override last so the production initializer
        // resolves the fault-injection publisher for this integration test.
        if (startupObservationPublisherOverride is not null)
        {
            services.AddSingleton<IVaultStartupObservationPublisher>(
                startupObservationPublisherOverride);
        }

        ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        AuthenticateSession(
            serviceProvider.GetRequiredService<IApplicationSecuritySession>());

        return serviceProvider;
    }

    /// <summary>
    /// Determines whether a database file exposes the standard SQLite plaintext header.
    /// </summary>
    /// <param name="databasePath">The database file to inspect.</param>
    /// <returns><see langword="true"/> when the complete standard plaintext SQLite header is present; otherwise, <see langword="false"/>.</returns>
    private static bool IsPlaintextSqliteDatabase(
        string databasePath)
    {
        byte[] header =
            new byte[16];

        using var stream =
            new FileStream(
                databasePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);

        // The standard SQLite file signature distinguishes plaintext fixtures from encrypted SQLite3MC databases.
        int bytesRead =
            stream.Read(
                header,
                0,
                header.Length);

        return bytesRead == header.Length &&
               header.AsSpan()
                   .SequenceEqual(
                       "SQLite format 3\0"u8);
    }

    /// <summary>
    /// Captures the isolated test root and the pre-existing state of its application-data parent
    /// so cleanup can remove only directories created by the test.
    /// </summary>
    /// <param name="ApplicationRootDirectory">The product application-data root containing the isolated test directory.</param>
    /// <param name="RootDirectory">The unique test-owned child directory.</param>
    /// <param name="ApplicationRootExisted">Whether the application-data root existed before the test created its child.</param>
    private sealed record Pbi234MigrationTestRoot(
        string ApplicationRootDirectory,
        string RootDirectory,
        bool ApplicationRootExisted);

    /// <summary>
    /// Creates a unique child beneath the DeskVault application-data root so migration-artifact
    /// access-control assertions exercise the production directory inheritance boundary.
    /// </summary>
    /// <param name="scenario">A non-sensitive scenario label used to distinguish the isolated directory.</param>
    /// <returns>The isolated child path and the original existence state of its application-data parent.</returns>
    private static Pbi234MigrationTestRoot CreatePbi234MigrationTestRoot(
        string scenario)
    {
        string localApplicationData =
            Environment.GetFolderPath(
                Environment.SpecialFolder.LocalApplicationData);

        Assert.False(
            string.IsNullOrWhiteSpace(localApplicationData),
            "LocalApplicationData must resolve to a valid directory.");

        // Use a unique child of the real application-data root so ACL inheritance is exercised without targeting user data.
        string applicationRootDirectory =
            new DeskVaultDataPaths().RootDirectory;

        Assert.Equal(
            Path.GetFullPath(
                Path.Combine(localApplicationData, "DeskVault")),
            Path.GetFullPath(applicationRootDirectory));

        return new Pbi234MigrationTestRoot(
            applicationRootDirectory,
            Path.Combine(
                applicationRootDirectory,
                $"PBI234-{scenario}-{Guid.NewGuid():N}"),
            Directory.Exists(applicationRootDirectory));
    }

    /// <summary>
    /// Verifies that the isolated migration-test directory inherits the protected application-artifact ACL.
    /// </summary>
    /// <param name="rootDirectory">The isolated directory whose effective access rules are inspected.</param>
    private static void AssertPbi234MigrationTestRootAcl(
        string rootDirectory)
    {
        var rootRules =
            AuxiliaryArtifactAclAssertions.CaptureAccessRules(
                rootDirectory,
                isDirectory: true);

        AuxiliaryArtifactAclAssertions.AssertProtectedArtifactAcl(
            rootRules,
            "application-root child containing migration test artifacts",
            rootDirectory);
    }

    /// <summary>
    /// Removes the isolated migration-test directory and removes its parent only when the test created
    /// that parent and it remains empty.
    /// </summary>
    /// <param name="testRoot">The captured directory ownership and parent-existence information.</param>
    private static void DeletePbi234MigrationTestRoot(
        Pbi234MigrationTestRoot testRoot)
    {
        // Remove only the unique test-owned child before considering whether its parent is disposable.
        DeleteTemporaryDirectory(testRoot.RootDirectory);

        // Remove the parent only if this test had to create it and it is
        // still empty. Never remove a pre-existing application data root.
        if (!testRoot.ApplicationRootExisted &&
            Directory.Exists(testRoot.ApplicationRootDirectory) &&
            !Directory.EnumerateFileSystemEntries(
                testRoot.ApplicationRootDirectory).Any())
        {
            Directory.Delete(testRoot.ApplicationRootDirectory);
        }
    }

    /// <summary>
    /// Creates and returns a unique temporary directory dedicated to plaintext migration tests.
    /// </summary>
    /// <returns>The absolute path to the newly created temporary directory.</returns>
    private static string CreateTemporaryDirectory()
    {
        string directory =
            Path.Combine(
                Path.GetTempPath(),
                "DeskVaultPlaintextMigrationTests",
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(
            directory);

        return directory;
    }

    /// <summary>
    /// Deletes a temporary directory owned by the current test after its resources have been released.
    /// </summary>
    /// <param name="directory">The test-owned temporary directory to remove when it exists.</param>
    private static void DeleteTemporaryDirectory(
        string directory)
    {
        // The caller must provide a temporary directory created and owned by this test fixture.
        if (Directory.Exists(
                directory))
        {
            Directory.Delete(
                directory,
                recursive: true);
        }
    }

    /// <summary>
    /// Provides deterministic document-encryption key material for production-composition integration tests.
    /// Each retrieval returns an independent buffer with a stable test identity.
    /// </summary>
    private sealed class TestDocumentEncryptionKeyService
        : IEncryptionKeyService
    {
        /// <summary>
        /// Holds the service-owned copy of the test document-encryption key bytes.
        /// </summary>
        private readonly byte[] _key;

        /// <summary>
        /// Keeps the test key identity stable across retrievals.
        /// </summary>
        private readonly Guid _keyId = Guid.NewGuid();

        /// <summary>
        /// Initializes the service with a defensive copy of the supplied key bytes.
        /// </summary>
        /// <param name="key">The key bytes copied into the service.</param>
        public TestDocumentEncryptionKeyService(
            byte[] key)
        {
            _key = [.. key];
        }

        /// <summary>
        /// Retrieves independently owned key material for the stable test key identity.
        /// </summary>
        /// <param name="cancellationToken">The token used to cancel retrieval before material is returned.</param>
        /// <returns>A task containing independent test encryption-key material.</returns>
        public Task<EncryptionKeyMaterial> GetKeyAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Return a fresh key buffer so callers own the material they receive.
            return Task.FromResult(
                CreateMaterial());
        }

        /// <summary>
        /// Creates a fresh key-material instance without exposing the service-owned key buffer.
        /// </summary>
        /// <returns>New encryption-key material with the stable test identity and version.</returns>
        private EncryptionKeyMaterial CreateMaterial()
        {
            return new EncryptionKeyMaterial(
                [.. _key],
                _keyId,
                keyVersion: 1);
        }
    }

    /// <summary>
    /// Supplies stable database-key retrieval and provisioning capabilities for isolated integration tests.
    /// Both interfaces return independent material with one deterministic test identity.
    /// </summary>
    private sealed class TestDatabaseEncryptionKeyService :
        IDatabaseEncryptionKeyService,
        IDatabaseEncryptionKeyProvisioningService
    {
        /// <summary>
        /// Holds the service-owned copy of the test database-key bytes.
        /// </summary>
        private readonly byte[] _key;

        /// <summary>
        /// Keeps the database-key identity stable across retrieval and provisioning calls.
        /// </summary>
        private readonly Guid _keyId = Guid.NewGuid();

        /// <summary>
        /// Initializes the service with a defensive copy of the supplied database-key bytes.
        /// </summary>
        /// <param name="key">The database key bytes copied into the service.</param>
        public TestDatabaseEncryptionKeyService(
            byte[] key)
        {
            _key = [.. key];
        }

        /// <summary>
        /// Supplies the deterministic test key through the provisioning contract without persisting or replacing it.
        /// </summary>
        /// <param name="cancellationToken">The token used to cancel provisioning before material is returned.</param>
        /// <returns>A task containing independent test database-key material.</returns>
        public Task<EncryptionKeyMaterial> GetOrCreateKeyAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            return Task.FromResult(
                CreateMaterial());
        }

        /// <summary>
        /// Retrieves the existing deterministic test key without invoking the provisioning capability.
        /// </summary>
        /// <param name="cancellationToken">The token used to cancel retrieval before material is returned.</param>
        /// <returns>A task containing independent test database-key material.</returns>
        public Task<EncryptionKeyMaterial> GetKeyAsync(
            CancellationToken cancellationToken = default)
        {
            cancellationToken.ThrowIfCancellationRequested();

            // Strict retrieval remains distinct from the provisioning interface implemented above.
            return Task.FromResult(
                CreateMaterial());
        }

        /// <summary>
        /// Creates fresh key material with the stable test database-key identity.
        /// </summary>
        /// <returns>A new key-material instance that owns a copy of the service key bytes.</returns>
        private EncryptionKeyMaterial CreateMaterial()
        {
            return new EncryptionKeyMaterial(
                [.. _key],
                _keyId,
                keyVersion: 1);
        }
    }
}
