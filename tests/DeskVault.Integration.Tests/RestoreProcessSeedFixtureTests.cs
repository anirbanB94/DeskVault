using DeskVault.Infrastructure.Services;
using DeskVault.Tests.ProcessHosting;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies the production-generated immutable restore-process seed lifecycle.
/// </summary>
public sealed class RestoreProcessSeedFixtureTests
{
    /// <summary>
    /// Verifies that production import and backup creation produce a closed
    /// encrypted seed without retaining plaintext source inputs or SQLite sidecars.
    /// </summary>
    [Fact]
    public async Task InitializeAsync_WhenProductionSeedIsCreated_RetainsOnlyClosedEncryptedSeedArtifacts()
    {
        // Arrange
        var fixture =
            new RestoreProcessSeedFixture();

        string? seedWorkspaceRoot = null;

        try
        {
            // Act
            await fixture.InitializeAsync();

            seedWorkspaceRoot =
                Directory.GetParent(fixture.SeedVaultDirectory)?.FullName
                ?? throw new InvalidOperationException(
                    "The seed workspace root could not be resolved.");

            string sourceWorkspaceRoot =
                fixture.SourceWorkspaceRootDirectory
                ?? throw new InvalidOperationException(
                    "The plaintext import-source workspace path was not captured.");

            var dataPaths =
                new DeskVaultDataPaths(
                    fixture.SeedVaultDirectory);

            // Assert: the production backup and both imported document identities exist.
            Assert.NotEqual(Guid.Empty, fixture.BackupId);
            Assert.NotEqual(Guid.Empty, fixture.OriginalDocumentId);
            Assert.NotEqual(Guid.Empty, fixture.LaterDocumentId);

            Assert.NotEqual(
                fixture.OriginalDocumentId,
                fixture.LaterDocumentId);

            Assert.True(
                Directory.Exists(fixture.SeedVaultDirectory));

            Assert.True(
                Directory.Exists(fixture.SeedBackupDirectory));

            Assert.Equal(
                fixture.BackupDirectoryName,
                Path.GetFileName(fixture.SeedBackupDirectory));

            Guid[] expectedDocumentIds =
                fixture.ExpectedPreviousDocumentIds;

            Assert.Equal(
                new[]
                {
                    fixture.OriginalDocumentId,
                    fixture.LaterDocumentId
                }.OrderBy(documentId => documentId),
                expectedDocumentIds);

            Assert.Equal(
                expectedDocumentIds.Length,
                fixture.ExpectedPreviousArtifacts.DocumentArtifactSha256ById.Count);

            // The database, protected keys, and encrypted document artifacts
            // must all remain available after the seed provider is disposed.
            Assert.True(File.Exists(dataPaths.DatabasePath));

            Assert.True(
                File.Exists(
                    Path.Combine(
                        dataPaths.SecurityDirectory,
                        "master.key")));

            Assert.True(
                File.Exists(
                    Path.Combine(
                        dataPaths.SecurityDirectory,
                        "database.key")));

            foreach (Guid documentId in expectedDocumentIds)
            {
                string documentArtifactPath =
                    Path.Combine(
                        dataPaths.DocumentsDirectory,
                        $"{documentId:D}.dvault");

                Assert.True(
                    File.Exists(documentArtifactPath));
            }

            // The plaintext source workspace is separate from the encrypted seed.
            // Verify that its actual directory was removed before seed reuse.
            Assert.False(
                Directory.Exists(sourceWorkspaceRoot));

            // SQLite must be fully closed before the seed is retained.
            Assert.False(File.Exists(dataPaths.DatabasePath + "-wal"));
            Assert.False(File.Exists(dataPaths.DatabasePath + "-shm"));
            Assert.False(File.Exists(dataPaths.DatabasePath + "-journal"));
        }
        finally
        {
            // The fixture owns both the production provider and its workspace.
            await fixture.DisposeAsync();
        }

        Assert.NotNull(seedWorkspaceRoot);

        Assert.False(
            Directory.Exists(seedWorkspaceRoot));
    }
    /// <summary>
    /// Verifies that successful provider disposal is completed before
    /// process cleanup and workspace deletion, and remains idempotent.
    /// </summary>
    [Fact]
    public async Task ServiceProviderDisposalPrerequisite_WhenDisposalSucceeds_RunsOnceBeforeWorkspaceDeletion()
    {
        // Arrange
        string workspaceRoot =
            Path.Combine(
                Path.GetTempPath(),
                nameof(RestoreProcessSeedFixtureTests),
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(workspaceRoot);

        var cleanupOrder = new List<string>();

        void deleteDirectory(string path)
        {
            cleanupOrder.Add("workspace");

            Directory.Delete(
                path,
                recursive: true);
        }

        var workspace =
            new TemporaryTestWorkspace(
                workspaceRoot,
                TimeSpan.FromSeconds(2),
                TimeSpan.FromMilliseconds(1),
                1,
                deleteDirectory,
                _ => Task.CompletedTask);

        var providerDisposal =
            new ServiceProviderDisposalPrerequisite(
                () =>
                {
                    cleanupOrder.Add("provider");

                    return ValueTask.CompletedTask;
                });

        workspace.RegisterCleanupPrerequisite(
            providerDisposal.DisposeAsync);

        workspace.RegisterCleanupPrerequisite(
            () =>
            {
                cleanupOrder.Add("process");

                return Task.CompletedTask;
            });

        try
        {
            // Act
            await workspace.DisposeAsync();

            // A later caller must observe the same completed disposal task.
            await providerDisposal.DisposeAsync();

            // Assert
            Assert.Equal(
                new[]
                {
                    "provider",
                    "process",
                    "workspace"
                },
                cleanupOrder);

            Assert.False(
                Directory.Exists(workspaceRoot));
        }
        finally
        {
            if (Directory.Exists(workspaceRoot))
            {
                Directory.Delete(
                    workspaceRoot,
                    recursive: true);
            }
        }
    }

    /// <summary>
    /// Verifies that a failed provider disposal is not retried,
    /// process cleanup is still attempted, and workspace deletion remains blocked.
    /// </summary>
    [Fact]
    public async Task ServiceProviderDisposalPrerequisite_WhenDisposalFails_DoesNotRetryAndBlocksWorkspaceDeletion()
    {
        // Arrange
        string workspaceRoot =
            Path.Combine(
                Path.GetTempPath(),
                nameof(RestoreProcessSeedFixtureTests),
                Guid.NewGuid().ToString("N"));

        Directory.CreateDirectory(workspaceRoot);

        int providerDisposalAttempts = 0;
        int processCleanupAttempts = 0;
        int workspaceDeletionAttempts = 0;

        var providerDisposalFailure =
            new InvalidOperationException(
                "Simulated provider disposal failure.");

        void deleteDirectory(string path)
        {
            workspaceDeletionAttempts++;

            Directory.Delete(
                path,
                recursive: true);
        }

        var workspace =
            new TemporaryTestWorkspace(
                workspaceRoot,
                TimeSpan.FromSeconds(2),
                TimeSpan.FromMilliseconds(1),
                3,
                deleteDirectory,
                _ => Task.CompletedTask);

        var providerDisposal =
            new ServiceProviderDisposalPrerequisite(
                () =>
                {
                    providerDisposalAttempts++;

                    return ValueTask.FromException(
                        providerDisposalFailure);
                });

        workspace.RegisterCleanupPrerequisite(
            providerDisposal.DisposeAsync);

        workspace.RegisterCleanupPrerequisite(
            () =>
            {
                processCleanupAttempts++;

                return Task.CompletedTask;
            });

        try
        {
            // Act 1: provider disposal fails, but process cleanup must still run.
            AggregateException firstCleanupFailure =
                await Assert.ThrowsAsync<AggregateException>(
                    () => workspace.DisposeAsync().AsTask());

            // Assert 1: workspace deletion is blocked and the original failure remains visible.
            Assert.Single(firstCleanupFailure.InnerExceptions);
            Assert.Same(
                providerDisposalFailure,
                firstCleanupFailure.InnerExceptions[0]);

            Assert.Equal(1, providerDisposalAttempts);
            Assert.Equal(1, processCleanupAttempts);
            Assert.Equal(0, workspaceDeletionAttempts);
            Assert.True(Directory.Exists(workspaceRoot));

            // Act 2: retry workspace cleanup after the failed prerequisite was retained.
            AggregateException secondCleanupFailure =
                await Assert.ThrowsAsync<AggregateException>(
                    () => workspace.DisposeAsync().AsTask());

            // Assert 2: the original provider disposal is not invoked again.
            Assert.Single(secondCleanupFailure.InnerExceptions);
            Assert.Same(
                providerDisposalFailure,
                secondCleanupFailure.InnerExceptions[0]);

            Assert.Equal(1, providerDisposalAttempts);
            Assert.Equal(1, processCleanupAttempts);
            Assert.Equal(0, workspaceDeletionAttempts);
            Assert.True(Directory.Exists(workspaceRoot));
        }
        finally
        {
            // This test owns the deliberately retained directory after assertions.
            if (Directory.Exists(workspaceRoot))
            {
                Directory.Delete(
                    workspaceRoot,
                    recursive: true);
            }
        }
    }
}
