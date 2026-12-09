using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using System.Reflection;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies deterministic and isolated path resolution for vault restore
/// operations, including preservation of the canonical vault boundary.
/// </summary>
public sealed class VaultRestoreOperationPathResolverTests
{
    private const string RestoreStagingDirectoryName =
        ".DeskVault-Restore";

    private const string RollbackDirectoryName =
        ".DeskVault-Restore-Rollback";

    private const string BackupDirectoryPrefix =
        "DeskVault-Backup-";

    /// <summary>
    /// Verifies that a valid journal resolves to the expected canonical,
    /// candidate, operation-workspace, and rollback paths.
    /// </summary>
    [Fact]
    public void Resolve_WhenJournalIsValid_ReturnsExpectedPaths()
    {
        // Arrange
        using var context = new TestContext();

        Guid operationId = Guid.NewGuid();
        Guid requestedBackupId = Guid.NewGuid();
        Guid candidateDirectoryId = Guid.NewGuid();
        Guid previousBackupId = Guid.NewGuid();
        Guid previousCandidateDirectoryId = Guid.NewGuid();

        VaultRestoreJournal journal =
            CreateJournal(
                operationId,
                requestedBackupId,
                candidateDirectoryId,
                previousBackupId,
                previousCandidateDirectoryId);

        string restoreStagingRoot =
            Path.Combine(
                context.VaultDirectory,
                RestoreStagingDirectoryName);

        string operationWorkspace =
            Path.Combine(
                restoreStagingRoot,
                operationId.ToString("N"));

        string requestedCandidateDirectory =
            Path.Combine(
                restoreStagingRoot,
                candidateDirectoryId.ToString("N"));

        string previousCandidateDirectory =
            Path.Combine(
                restoreStagingRoot,
                previousCandidateDirectoryId.ToString("N"));

        string rollbackRoot =
            Path.Combine(
                context.TestDirectory,
                RollbackDirectoryName);

        string rollbackOperationDirectory =
            Path.Combine(
                rollbackRoot,
                operationId.ToString("N"));

        string previousBackupDirectory =
            Path.Combine(
                rollbackOperationDirectory,
                $"{BackupDirectoryPrefix}{previousBackupId:N}");

        string securityDirectory =
            Path.Combine(
                context.VaultDirectory,
                "Security");

        string[] expectedPaths =
        [
            context.VaultDirectory,
            restoreStagingRoot,
            operationWorkspace,
            requestedCandidateDirectory,
            previousCandidateDirectory,
            rollbackRoot,
            rollbackOperationDirectory,
            previousBackupDirectory,

            Path.Combine(
                context.VaultDirectory,
                "DeskVault.db"),

            Path.Combine(
                context.VaultDirectory,
                "Documents"),

            securityDirectory,

            Path.Combine(
                securityDirectory,
                "master.key"),

            Path.Combine(
                securityDirectory,
                "database.key"),

            Path.Combine(
                operationWorkspace,
                "Documents.incoming"),

            Path.Combine(
                operationWorkspace,
                "Documents.previous"),

            Path.Combine(
                operationWorkspace,
                "Documents.uncommitted"),

            Path.Combine(
                operationWorkspace,
                "Database.restore.tmp"),

            Path.Combine(
                operationWorkspace,
                "master-key.restore.tmp"),

            Path.Combine(
                operationWorkspace,
                "database-key.restore.tmp")
        ];

        // Act
        VaultRestoreOperationPaths actual =
            context.Resolver.Resolve(
                journal);

        string[] actualPaths =
            GetPathValues(actual);

        // Assert
        Assert.NotEmpty(actualPaths);

        Assert.All(
            expectedPaths,
            expectedPath =>
            {
                Assert.Contains(
                    expectedPath,
                    actualPaths,
                    StringComparer.OrdinalIgnoreCase);
            });

        Assert.All(
            actualPaths,
            actualPath =>
            {
                Assert.True(
                    Path.IsPathFullyQualified(actualPath),
                    $"Expected an absolute path but received: {actualPath}");
            });
    }

    /// <summary>
    /// Verifies that rollback artifacts are located outside the canonical
    /// vault directory so they cannot be lost when canonical components
    /// are promoted or replaced.
    /// </summary>
    [Fact]
    public void Resolve_WhenJournalIsValid_KeepsRollbackPathsOutsideCanonicalVault()
    {
        // Arrange
        using var context = new TestContext();

        Guid operationId = Guid.NewGuid();
        Guid requestedBackupId = Guid.NewGuid();
        Guid candidateDirectoryId = Guid.NewGuid();
        Guid previousBackupId = Guid.NewGuid();
        Guid previousCandidateDirectoryId = Guid.NewGuid();

        VaultRestoreJournal journal =
            CreateJournal(
                operationId,
                requestedBackupId,
                candidateDirectoryId,
                previousBackupId,
                previousCandidateDirectoryId);

        string rollbackRoot =
            Path.Combine(
                context.TestDirectory,
                RollbackDirectoryName);

        string rollbackOperationDirectory =
            Path.Combine(
                rollbackRoot,
                operationId.ToString("N"));

        string previousBackupDirectory =
            Path.Combine(
                rollbackOperationDirectory,
                $"{BackupDirectoryPrefix}{previousBackupId:N}");

        // Act
        VaultRestoreOperationPaths paths =
            context.Resolver.Resolve(
                journal);

        string[] actualPaths =
            GetPathValues(paths);

        // Assert
        Assert.Contains(
            rollbackRoot,
            actualPaths,
            StringComparer.OrdinalIgnoreCase);

        Assert.Contains(
            rollbackOperationDirectory,
            actualPaths,
            StringComparer.OrdinalIgnoreCase);

        Assert.Contains(
            previousBackupDirectory,
            actualPaths,
            StringComparer.OrdinalIgnoreCase);

        Assert.False(
            IsPathWithinDirectory(
                context.VaultDirectory,
                rollbackRoot));

        Assert.False(
            IsPathWithinDirectory(
                context.VaultDirectory,
                rollbackOperationDirectory));

        Assert.False(
            IsPathWithinDirectory(
                context.VaultDirectory,
                previousBackupDirectory));
    }

    /// <summary>
    /// Verifies that resolving operation paths does not create staging,
    /// operation-workspace, or rollback directories.
    /// </summary>
    [Fact]
    public void Resolve_WhenJournalIsValid_DoesNotCreateDirectories()
    {
        // Arrange
        using var context = new TestContext();

        VaultRestoreJournal journal =
            CreateJournal(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid());

        string restoreStagingRoot =
            Path.Combine(
                context.VaultDirectory,
                RestoreStagingDirectoryName);

        string rollbackRoot =
            Path.Combine(
                context.TestDirectory,
                RollbackDirectoryName);

        // Act
        context.Resolver.Resolve(
            journal);

        // Assert
        Assert.False(
            Directory.Exists(restoreStagingRoot));

        Assert.False(
            Directory.Exists(rollbackRoot));
    }

    /// <summary>
    /// Verifies that resolving the same journal repeatedly produces
    /// identical paths without introducing operation-specific variation.
    /// </summary>
    [Fact]
    public void Resolve_WhenSameJournalIsResolvedRepeatedly_ReturnsIdenticalPaths()
    {
        // Arrange
        using var context = new TestContext();

        VaultRestoreJournal journal =
            CreateJournal(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid());

        // Act
        VaultRestoreOperationPaths first =
            context.Resolver.Resolve(
                journal);

        VaultRestoreOperationPaths second =
            context.Resolver.Resolve(
                journal);

        // Assert
        Assert.Equal(
            GetPathValues(first),
            GetPathValues(second),
            StringComparer.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that an operation identifier cannot collide with another
    /// journal identifier and cause restore paths to overlap.
    /// </summary>
    [Fact]
    public void Create_WhenOperationAndCandidateIdentifiersCollide_ThrowsInvalidDataException()
    {
        // Arrange
        Guid operationId = Guid.NewGuid();

        Guid requestedBackupId = Guid.NewGuid();
        Guid previousBackupId = Guid.NewGuid();
        Guid previousCandidateDirectoryId = Guid.NewGuid();

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => CreateJournal(
                    operationId,
                    requestedBackupId,
                    operationId,
                    previousBackupId,
                    previousCandidateDirectoryId));

        // Assert
        Assert.Contains(
            "identifiers must be unique",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Creates a valid Prepared journal with independent operation,
    /// backup, and candidate identifiers.
    /// </summary>
    /// <summary>
    /// Verifies that a preparation intent without an authoritative restore
    /// journal prevents normal vault admission.
    /// </summary>
    [Fact]
    public void EnsureNoOrphanedRestoreArtifacts_WhenPreparationIntentExists_RejectsNormalAdmission()
    {
        // Arrange
        using var context = new TestContext();

        string intentDirectory =
            Path.Combine(
                context.VaultDirectory,
                "Security",
                "Coordination",
                "VaultRestore");

        Directory.CreateDirectory(intentDirectory);

        string intentPath =
            Path.Combine(
                intentDirectory,
                "restore.preparation");

        File.WriteAllText(
            intentPath,
            "preparation intent");

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => context.Resolver.EnsureNoOrphanedRestoreArtifacts());

        // Assert
        Assert.Contains(
            "Restore operation artifacts exist",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }
    /// <summary>
    /// Verifies that a valid preparation intent resolves the same deterministic
    /// canonical, candidate, operation-workspace and rollback path structure.
    /// </summary>
    [Fact]
    public void Resolve_WhenPreparationIntentIsValid_ReturnsExpectedPaths()
    {
        // Arrange
        using var context = new TestContext();

        Guid operationId = Guid.NewGuid();
        Guid requestedCandidateDirectoryId = Guid.NewGuid();
        Guid previousCandidateDirectoryId = Guid.NewGuid();
        Guid previousBackupId = Guid.NewGuid();

        VaultRestorePreparationIntent intent =
            VaultRestorePreparationIntent.Create(
                operationId,
                requestedCandidateDirectoryId,
                previousCandidateDirectoryId,
                previousBackupId,
                new string('B', 64),
                DateTimeOffset.UtcNow);

        string restoreStagingRoot =
            Path.Combine(
                context.VaultDirectory,
                RestoreStagingDirectoryName);

        string operationDirectory =
            Path.Combine(
                restoreStagingRoot,
                operationId.ToString("N"));

        string requestedCandidateDirectory =
            Path.Combine(
                restoreStagingRoot,
                requestedCandidateDirectoryId.ToString("N"));

        string previousCandidateDirectory =
            Path.Combine(
                restoreStagingRoot,
                previousCandidateDirectoryId.ToString("N"));

        string rollbackRoot =
            Path.Combine(
                context.TestDirectory,
                RollbackDirectoryName);

        string rollbackOperationDirectory =
            Path.Combine(
                rollbackRoot,
                operationId.ToString("N"));

        string previousBackupDirectory =
            Path.Combine(
                rollbackOperationDirectory,
                $"{BackupDirectoryPrefix}{previousBackupId:N}");

        string[] expectedPaths =
        [
            context.VaultDirectory,
            restoreStagingRoot,
            operationDirectory,
            requestedCandidateDirectory,
            previousCandidateDirectory,
            rollbackRoot,
            rollbackOperationDirectory,
            previousBackupDirectory,
            Path.Combine(context.VaultDirectory, "DeskVault.db"),
            Path.Combine(context.VaultDirectory, "Documents"),
            Path.Combine(context.VaultDirectory, "Security")
        ];

        // Act
        VaultRestoreOperationPaths first =
            context.Resolver.Resolve(intent);

        VaultRestoreOperationPaths second =
            context.Resolver.Resolve(intent);

        string[] actualPaths =
            GetPathValues(first);

        // Assert
        Assert.NotEmpty(actualPaths);

        Assert.All(
            expectedPaths,
            expectedPath =>
            {
                Assert.Contains(
                    expectedPath,
                    actualPaths,
                    StringComparer.OrdinalIgnoreCase);
            });

        Assert.All(
            actualPaths,
            actualPath =>
            {
                Assert.True(
                    Path.IsPathFullyQualified(actualPath),
                    $"Expected an absolute path but received: {actualPath}");
            });

        Assert.Equal(
            GetPathValues(first),
            GetPathValues(second),
            StringComparer.OrdinalIgnoreCase);

        Assert.False(
            IsPathWithinDirectory(
                context.VaultDirectory,
                rollbackRoot));
    }

    /// <summary>
    /// Verifies that resolving paths from a preparation intent does not
    /// create staging, operation-workspace or rollback directories.
    /// </summary>
    [Fact]
    public void Resolve_WhenPreparationIntentIsValid_DoesNotCreateDirectories()
    {
        // Arrange
        using var context = new TestContext();

        VaultRestorePreparationIntent intent =
            VaultRestorePreparationIntent.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                new string('B', 64),
                DateTimeOffset.UtcNow);

        string restoreStagingRoot =
            Path.Combine(
                context.VaultDirectory,
                RestoreStagingDirectoryName);

        string rollbackRoot =
            Path.Combine(
                context.TestDirectory,
                RollbackDirectoryName);

        // Act
        context.Resolver.Resolve(intent);

        // Assert
        Assert.False(
            Directory.Exists(restoreStagingRoot));

        Assert.False(
            Directory.Exists(rollbackRoot));
    }

    /// <summary>
    /// Verifies that path resolution rejects an intent whose identifiers
    /// are not unique.
    /// </summary>
    [Fact]
    public void Resolve_WhenPreparationIntentIdentifiersCollide_ThrowsInvalidDataException()
    {
        // Arrange
        using var context = new TestContext();

        VaultRestorePreparationIntent validIntent =
            VaultRestorePreparationIntent.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                new string('B', 64),
                DateTimeOffset.UtcNow);

        VaultRestorePreparationIntent invalidIntent =
            validIntent with
            {
                RequestedCandidateDirectoryId =
                    validIntent.OperationId
            };

        // Act
        InvalidDataException exception =
            Assert.Throws<InvalidDataException>(
                () => context.Resolver.Resolve(invalidIntent));

        // Assert
        Assert.Contains(
            "identifiers must be unique",
            exception.Message,
            StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Verifies that the preparation-intent overload rejects null input.
    /// </summary>
    [Fact]
    public void Resolve_WhenPreparationIntentIsNull_ThrowsArgumentNullException()
    {
        // Arrange
        using var context = new TestContext();

        // Act
        ArgumentNullException exception =
            Assert.Throws<ArgumentNullException>(
                () => context.Resolver.Resolve(
                    (VaultRestorePreparationIntent)null!));

        // Assert
        Assert.Equal(
            "intent",
            exception.ParamName);
    }

    private static VaultRestoreJournal CreateJournal(
        Guid operationId,
        Guid requestedBackupId,
        Guid candidateDirectoryId,
        Guid previousBackupId,
        Guid previousCandidateDirectoryId)
    {
        return VaultRestoreJournal.Create(
            operationId,
            requestedBackupId,
            candidateDirectoryId,
            previousBackupId,
            previousCandidateDirectoryId,
            new string('A', 64), // Vault identity
            new string('B', 64), // Canonical database fingerprint
            new string('C', 64), // Requested candidate database fingerprint
            new string('D', 64), // Previous candidate database fingerprint
            DateTimeOffset.UtcNow);
    }

    /// <summary>
    /// Reads all public string-valued paths from the operation-path result.
    /// </summary>
    private static string[] GetPathValues(
        VaultRestoreOperationPaths paths)
    {
        return [.. typeof(VaultRestoreOperationPaths)
            .GetProperties(
                BindingFlags.Instance |
                BindingFlags.Public)
            .Where(
                property =>
                    property.PropertyType == typeof(string))
            .Select(
                property =>
                    property.GetValue(paths) as string)
            .OfType<string>()];
    }

    /// <summary>
    /// Determines whether a path is the same as or contained within
    /// the supplied directory.
    /// </summary>
    private static bool IsPathWithinDirectory(
        string directoryPath,
        string candidatePath)
    {
        string relativePath =
            Path.GetRelativePath(
                directoryPath,
                candidatePath);

        return
            !Path.IsPathRooted(relativePath) &&
            !string.Equals(
                relativePath,
                "..",
                StringComparison.Ordinal) &&
            !relativePath.StartsWith(
                $"..{Path.DirectorySeparatorChar}",
                StringComparison.Ordinal);
    }

    /// <summary>
    /// Owns an isolated temporary vault directory for one test.
    /// </summary>
    private sealed class TestContext : IDisposable
    {
        /// <summary>
        /// Gets the isolated temporary test directory.
        /// </summary>
        public string TestDirectory { get; }

        /// <summary>
        /// Gets the canonical vault directory for the test.
        /// </summary>
        public string VaultDirectory { get; }

        /// <summary>
        /// Gets the configured data paths for the test vault.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the canonical directory resolver.
        /// </summary>
        public CanonicalVaultDirectoryResolver DirectoryResolver { get; }

        /// <summary>
        /// Gets the restore operation path resolver.
        /// </summary>
        public VaultRestoreOperationPathResolver Resolver { get; }

        /// <summary>
        /// Creates an isolated vault and its path resolvers.
        /// </summary>
        public TestContext()
        {
            TestDirectory =
                Path.Combine(
                    Path.GetTempPath(),
                    "DeskVaultVaultRestoreOperationPathResolverTests",
                    Guid.NewGuid().ToString("N"));

            VaultDirectory =
                Path.Combine(
                    TestDirectory,
                    "Vault");

            Directory.CreateDirectory(
                VaultDirectory);

            DataPaths =
                new DeskVaultDataPaths(
                    VaultDirectory);

            DirectoryResolver =
                new CanonicalVaultDirectoryResolver(
                    DataPaths);

            Resolver =
                new VaultRestoreOperationPathResolver(
                    DirectoryResolver);
        }

        /// <summary>
        /// Removes the temporary test directory and its artifacts.
        /// </summary>
        public void Dispose()
        {
            if (Directory.Exists(TestDirectory))
            {
                Directory.Delete(
                    TestDirectory,
                    recursive: true);
            }
        }
    }
}
