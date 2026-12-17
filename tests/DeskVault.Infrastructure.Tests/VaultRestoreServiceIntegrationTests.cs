using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using System.ComponentModel;
using System.Security;
using System.Security.Cryptography;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies the application-facing vault-restore orchestration against the
/// production Infrastructure dependency-injection composition.
/// </summary>
/// <remarks>
/// These tests exercise the complete restore boundary: an encrypted backup is
/// staged, the previous authoritative vault is captured for rollback, the
/// requested candidate is promoted, and the resulting canonical state is
/// verified before the service reports completion.
///
/// The failure-path test deliberately makes post-promotion recovery
/// verification fail for the requested backup. It verifies that the restore
/// service restores and verifies the previous authoritative vault before it
/// reports a rolled-back result.
///
/// Filename conventions are deliberately distinguished:
/// - Backup and staged candidate document artifacts use GUID N-format names.
/// - Published canonical document artifacts use GUID D-format names.
///
/// These tests verify the published canonical paths and ensure candidate-format
/// filenames are not left behind in the canonical Documents directory.
/// </remarks>
public sealed class VaultRestoreServiceIntegrationTests
{
    /// <summary>
    /// Identifies the document present in the authoritative vault before a restore.
    /// </summary>
    private const string OriginalDocumentFileName =
        "original-document.txt";

    /// <summary>
    /// Supplies the original document content used to verify restored state.
    /// </summary>
    private const string OriginalDocumentContent =
        "Original authoritative document content before restore.";

    /// <summary>
    /// Identifies a later document that a successful earlier-backup restore must remove.
    /// </summary>
    private const string LaterDocumentFileName =
        "later-document.txt";

    /// <summary>
    /// Supplies the later document content used to verify restore replacement behavior.
    /// </summary>
    private const string LaterDocumentContent =
        "A later document that must be removed by a successful restore.";

    /// <summary>
    /// Asserts that a preparation exception maps to the expected safe restore status without assigning a
    /// backup identity.
    /// </summary>
    /// <param name="exception">
    /// The preparation exception to classify.
    /// </param>
    /// <param name="expectedStatus">
    /// The restore status expected from the exception classification.
    /// </param>
    private static void AssertPreparationFailureStatus(
        Exception exception,
        RestoreVaultResultStatus expectedStatus)
    {
        RestoreVaultResult result =
            VaultRestoreService.MapPreparationFailure(exception);

        Assert.Equal(expectedStatus, result.Status);
        Assert.Null(result.BackupId);
    }

    /// <summary>
    /// Records restore progress notifications synchronously for deterministic
    /// end-to-end stage-order assertions.
    /// </summary>
    private sealed class RecordingRestoreProgress : IProgress<RestoreVaultProgress>
    {
        /// <summary>
        /// Stores progress notifications in the order reported by the restore operation.
        /// </summary>
        private readonly List<RestoreVaultProgress> _notifications = [];

        /// <summary>
        /// Gets the notifications in their original reporting order.
        /// </summary>
        public IReadOnlyList<RestoreVaultProgress> Notifications =>
            _notifications;

        /// <summary>
        /// Records one restore progress notification.
        /// </summary>
        /// <param name="value">
        /// The notification supplied by the restore operation.
        /// </param>
        public void Report(RestoreVaultProgress value)
        {
            _notifications.Add(value);
        }
    }

    /// <summary>
    /// Captures one formatted restore log entry for deterministic diagnostic assertions.
    /// </summary>
    /// <param name="Level">The severity recorded by the logger.</param>
    /// <param name="Message">The formatted, safe diagnostic message.</param>
    /// <param name="Exception">The exception supplied to the logging API, when present.</param>
    private sealed record RestoreTestLogEntry(
        LogLevel Level,
        string Message,
        Exception? Exception);

    /// <summary>
    /// Records restore-service diagnostics without forwarding them to an external logging provider.
    /// </summary>
    /// <typeparam name="TCategory">The logger category under test.</typeparam>
    private sealed class RestoreRecordingLogger<TCategory> : ILogger<TCategory>
    {
        /// <summary>
        /// Stores the formatted log entries captured from the restore service.
        /// </summary>
        private readonly List<RestoreTestLogEntry> _entries = [];

        /// <summary>
        /// Gets the restore log entries in the order in which they were emitted.
        /// </summary>
        public IReadOnlyList<RestoreTestLogEntry> Entries => _entries;

        /// <inheritdoc />
        public IDisposable? BeginScope<TState>(TState state)
            where TState : notnull =>
            NoOpScope.Instance;

        /// <inheritdoc />
        public bool IsEnabled(LogLevel logLevel) => true;

        /// <inheritdoc />
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            ArgumentNullException.ThrowIfNull(formatter);

            _entries.Add(
                new RestoreTestLogEntry(
                    logLevel,
                    formatter(state, exception),
                    exception));
        }

        /// <summary>
        /// Represents the inert logging scope used by the restore integration-test logger.
        /// </summary>
        private sealed class NoOpScope : IDisposable
        {
            /// <summary>
            /// Gets the shared no-op scope instance.
            /// </summary>
            public static NoOpScope Instance { get; } = new();

            /// <inheritdoc />
            public void Dispose()
            {
            }
        }
    }

    /// <summary>
    /// Verifies an I/O preparation failure is classified as a failed restore operation.
    /// </summary>
    [Fact]
    public void MapPreparationFailure_WhenIOExceptionOccurs_ReturnsFailed()
    {
        // Arrange / Act / Assert
        AssertPreparationFailureStatus(
            new IOException("Internal filesystem diagnostic."),
            RestoreVaultResultStatus.Failed);
    }

    /// <summary>
    /// Verifies an access-denied preparation failure is classified as a failed restore operation.
    /// </summary>
    [Fact]
    public void MapPreparationFailure_WhenAccessIsDenied_ReturnsFailed()
    {
        // Arrange / Act / Assert
        AssertPreparationFailureStatus(
            new UnauthorizedAccessException("Internal access diagnostic."),
            RestoreVaultResultStatus.Failed);
    }

    /// <summary>
    /// Verifies a security-operation failure is classified as a failed restore operation.
    /// </summary>
    [Fact]
    public void MapPreparationFailure_WhenSecurityOperationFails_ReturnsFailed()
    {
        // Arrange / Act / Assert
        AssertPreparationFailureStatus(
            new SecurityException("Internal security diagnostic."),
            RestoreVaultResultStatus.Failed);
    }

    /// <summary>
    /// Verifies a Win32 preparation failure is classified as a failed restore operation.
    /// </summary>
    [Fact]
    public void MapPreparationFailure_WhenWin32OperationFails_ReturnsFailed()
    {
        // Arrange / Act / Assert
        AssertPreparationFailureStatus(
            new Win32Exception(5),
            RestoreVaultResultStatus.Failed);
    }

    /// <summary>
    /// Verifies a missing backup source remains a rejected request rather than an operational failure.
    /// </summary>
    [Fact]
    public void MapPreparationFailure_WhenBackupSourceIsMissing_RemainsRejected()
    {
        // Arrange / Act / Assert
        AssertPreparationFailureStatus(
            new FileNotFoundException(),
            RestoreVaultResultStatus.Rejected);

        AssertPreparationFailureStatus(
            new DirectoryNotFoundException(),
            RestoreVaultResultStatus.Rejected);
    }

    /// <summary>
    /// Verifies that an unsupported recovery target is returned as a rejected
    /// result with its dedicated Application failure reason.
    /// </summary>
    [Fact]
    public void MapPreparationFailure_WhenRecoveryTargetIsUnsupported_ReturnsTypedRejectedReason()
    {
        // Arrange
        var exception =
            new UnsupportedVaultBackupRecoveryTargetException();

        // Act
        RestoreVaultResult result =
            VaultRestoreService.MapPreparationFailure(exception);

        // Assert
        Assert.Equal(
            RestoreVaultResultStatus.Rejected,
            result.Status);

        Assert.Equal(
            RestoreVaultFailureReason.UnsupportedRecoveryTarget,
            result.FailureReason);

        Assert.Null(result.BackupId);
    }

    /// <summary>
    /// Verifies that failure of the supported protected-key recovery context
    /// is distinct from invalid backup or recovered-key metadata.
    /// </summary>
    [Fact]
    public void MapPreparationFailure_WhenKeyRecoveryPrerequisiteIsUnavailable_ReturnsTypedRejectedReason()
    {
        // Arrange
        var exception =
            new VaultKeyRecoveryPrerequisiteUnavailableException(
                "The current Windows user context cannot recover the protected key.",
                new CryptographicException(
                    "Simulated DPAPI unprotection failure."));

        // Act
        RestoreVaultResult result =
            VaultRestoreService.MapPreparationFailure(exception);

        // Assert
        Assert.Equal(
            RestoreVaultResultStatus.Rejected,
            result.Status);

        Assert.Equal(
            RestoreVaultFailureReason.RecoveryPrerequisiteUnavailable,
            result.FailureReason);

        Assert.Null(result.BackupId);
    }

    /// <summary>
    /// Verifies that an unrelated cryptographic validation failure remains
    /// classified as an invalid or incomplete backup.
    /// </summary>
    [Fact]
    public void MapPreparationFailure_WhenCryptographicValidationFails_KeepsInvalidBackupReason()
    {
        // Arrange
        var exception =
            new CryptographicException(
                "The recovered key metadata is inconsistent.");

        // Act
        RestoreVaultResult result =
            VaultRestoreService.MapPreparationFailure(exception);

        // Assert
        Assert.Equal(
            RestoreVaultResultStatus.Rejected,
            result.Status);

        Assert.Equal(
            RestoreVaultFailureReason.InvalidOrIncompleteBackup,
            result.FailureReason);

        Assert.Null(result.BackupId);
    }

    /// <summary>
    /// Verifies a durable unresolved cleanup intent produces a recovery-required outcome.
    /// </summary>
    [Fact]
    public void MapPreparationFailure_WhenDurableCleanupIntentRemains_ReturnsRecoveryRequired()
    {
        // Arrange
        var exception =
            new VaultRestorePreparationRecoveryRequiredException(
                new InvalidDataException("Internal preparation diagnostic."),
                new IOException("Internal cleanup diagnostic."));

        // Act
        RestoreVaultResult result =
            VaultRestoreService.MapPreparationFailure(exception);

        // Assert
        Assert.Equal(
            RestoreVaultResultStatus.RecoveryRequired,
            result.Status);

        Assert.Null(result.BackupId);

        Assert.Equal(
            RestoreVaultResult.RecoveryRequired().Message,
            result.Message);
    }

    /// <summary>
    /// Verifies that restoring a valid earlier backup replaces the current
    /// canonical document inventory and returns success only after promotion
    /// and post-promotion verification have completed.
    /// </summary>
    /// <remarks>
    /// The restored document must exist under its canonical GUID D-format
    /// filename. The later document must be absent, and no GUID N-format
    /// candidate filename may remain in the canonical Documents directory.
    /// </remarks>
    [Fact]
    public async Task RestoreAsync_WhenBackupIsValid_RestoresRequestedVaultAndRemovesLaterDocument()
    {
        // Arrange
        await using var fixture =
            new RestoreServiceTestFixture();

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Guid originalDocumentId =
            await fixture.ImportDocumentAsync(
                OriginalDocumentFileName,
                OriginalDocumentContent,
                cancellationToken);

        CreatedVaultBackup requestedBackup =
            await fixture.CreateBackupAsync(
                cancellationToken);

        Guid laterDocumentId =
            await fixture.ImportDocumentAsync(
                LaterDocumentFileName,
                LaterDocumentContent,
                cancellationToken);

        Guid[] documentIdsBeforeRestore =
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Equal(
            new[] { originalDocumentId, laterDocumentId }
                .OrderBy(documentId => documentId),
            documentIdsBeforeRestore);

        var progress =
            new RecordingRestoreProgress();

        // Act
        RestoreVaultResult restoreResult =
            await fixture.Services
                .GetRequiredService<IVaultRestoreService>()
                .RestoreAsync(
                    requestedBackup.BackupDirectoryPath,
                    cancellationToken,
                    progress);

        // Assert: the restore must complete only after the requested
        // candidate has been promoted and verified.
        Assert.Equal(
            RestoreVaultResultStatus.Completed,
            restoreResult.Status);

        Assert.Equal(
            requestedBackup.BackupId,
            restoreResult.BackupId);

                RestoreVaultProgress[] stageNotifications =
            [.. progress.Notifications.Where(
                notification => !notification.CompletedDocuments.HasValue)];

        Assert.Equal(
            [
                RestoreVaultProgressStage.ValidatingBackup,
                RestoreVaultProgressStage.RecoveringKeys,
                RestoreVaultProgressStage.ValidatingBackup,
                RestoreVaultProgressStage.PreparingRollback,
                RestoreVaultProgressStage.PromotingComponents,
                RestoreVaultProgressStage.VerifyingRestoredVault,
                RestoreVaultProgressStage.CommittingRestore
            ],
            stageNotifications.Select(notification => notification.Stage));

        RestoreVaultProgress[] documentProgress =
            [.. progress.Notifications.Where(
                notification => notification.CompletedDocuments.HasValue)];

        Assert.NotEmpty(documentProgress);
        Assert.True(documentProgress[0].TotalDocuments.HasValue);
        int totalDocuments = documentProgress[0].TotalDocuments!.Value;
        Assert.All(
            documentProgress,
            notification => Assert.Equal(totalDocuments, notification.TotalDocuments));
        Assert.Equal(
            Enumerable.Range(0, totalDocuments + 1),
            documentProgress.Select(notification => notification.CompletedDocuments!.Value));

        var restoredDocument =
            await fixture.Services
                .GetRequiredService<IDocumentRepository>()
                .GetByIdAsync(
                    originalDocumentId,
                    cancellationToken)
            ?? throw new InvalidOperationException(
                "The restored document metadata was not available.");

        string restoredDocumentContent;
        await using (Stream restoredDocumentStream =
            await fixture.Services
                .GetRequiredService<IDocumentReader>()
                .OpenReadAsync(
                    restoredDocument.Id,
                    restoredDocument.Sha256Hash,
                    DocumentProcessingOptions.DefaultMaxDecryptedDocumentBytes,
                    cancellationToken))
        {
            using var restoredDocumentReader =
                new StreamReader(restoredDocumentStream);

            restoredDocumentContent =
                await restoredDocumentReader.ReadToEndAsync(cancellationToken);
        }

        Assert.Equal(
            OriginalDocumentContent,
            restoredDocumentContent);

        VaultRestoreJournalStore journalStore =
            fixture.Services.GetRequiredService<VaultRestoreJournalStore>();

        Assert.Null(
            await journalStore.ReadAsync(cancellationToken));

        // Repeat the same restore from the still-published external backup.
        // The first terminal operation must have been fully retired.
        RestoreVaultResult repeatedRestoreResult =
            await fixture.Services
                .GetRequiredService<IVaultRestoreService>()
                .RestoreAsync(
                    requestedBackup.BackupDirectoryPath,
                    cancellationToken);

        Assert.Equal(
            RestoreVaultResultStatus.Completed,
            repeatedRestoreResult.Status);

        Assert.Equal(
            requestedBackup.BackupId,
            repeatedRestoreResult.BackupId);

        Assert.Null(
            await journalStore.ReadAsync(cancellationToken));

        Guid[] documentIdsAfterRestore =
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        // The canonical database must contain exactly the document inventory
        // that was captured in the requested backup.
        Assert.Equal(
            new[] { originalDocumentId },
            documentIdsAfterRestore);

        Assert.DoesNotContain(
            laterDocumentId,
            documentIdsAfterRestore);

        // The restored artifact must use the published canonical GUID D format.
        string originalCanonicalArtifactPath =
            GetCanonicalDocumentArtifactPath(
                fixture.DataPaths,
                originalDocumentId);

        Assert.True(
            File.Exists(originalCanonicalArtifactPath));

        // Candidate GUID N-format filenames must not remain in the canonical
        // Documents directory after promotion.
        Assert.False(
            File.Exists(
                GetNFormatDocumentArtifactPath(
                    fixture.DataPaths.DocumentsDirectory,
                    originalDocumentId)));

        // The later document must not survive under either filename convention.
        Assert.False(
            File.Exists(
                GetCanonicalDocumentArtifactPath(
                    fixture.DataPaths,
                    laterDocumentId)));

        Assert.False(
            File.Exists(
                GetNFormatDocumentArtifactPath(
                    fixture.DataPaths.DocumentsDirectory,
                    laterDocumentId)));
    }

    /// <summary>
    /// Verifies that a post-commit cleanup failure retains its committed journal
    /// and persisted plan, then resumes cleanup before startup grants admission.
    /// </summary>
    [Fact]
    public async Task RestoreAsync_WhenTerminalCleanupCannotDeleteRollbackBackupFile_PreservesCommittedPlanAndStartupResumesCleanup()
    {
        // Arrange
        await using var fixture =
            new RestoreServiceTestFixture();

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Guid originalDocumentId =
            await fixture.ImportDocumentAsync(
                OriginalDocumentFileName,
                OriginalDocumentContent,
                cancellationToken);

        CreatedVaultBackup requestedBackup =
            await fixture.CreateBackupAsync(
                cancellationToken);

        Guid laterDocumentId =
            await fixture.ImportDocumentAsync(
                LaterDocumentFileName,
                LaterDocumentContent,
                cancellationToken);

        fixture.BlockTerminalCleanupOnRollbackBackupFileAfterPostPromotionVerification(
            requestedBackup.BackupId);

        // Act: promotion and verification succeed. Terminal cleanup encounters
        // the read-only rollback-backup file after its cleanup plan is persisted.
        RestoreVaultResult restoreResult =
            await fixture.Services
                .GetRequiredService<IVaultRestoreService>()
                .RestoreAsync(
                    requestedBackup.BackupDirectoryPath,
                    cancellationToken);

        // Assert: a durable commit remains successful even though post-commit
        // cleanup is deferred.
        Assert.Equal(
            RestoreVaultResultStatus.Completed,
            restoreResult.Status);

        Assert.Equal(
            requestedBackup.BackupId,
            restoreResult.BackupId);

        string blockerFilePath =
            fixture.TerminalCleanupBlockerFilePath
            ?? throw new InvalidOperationException(
                "The terminal-cleanup test did not establish its filesystem blocker.");

        Assert.True(File.Exists(blockerFilePath));
        Assert.Equal(
            FileAttributes.ReadOnly,
            File.GetAttributes(blockerFilePath) & FileAttributes.ReadOnly);

        VaultRestoreJournalStore journalStore =
            fixture.Services.GetRequiredService<VaultRestoreJournalStore>();

        VaultRestoreJournal committedJournal =
            await journalStore.ReadAsync(CancellationToken.None)
            ?? throw new InvalidOperationException(
                "The committed restore journal was not retained after cleanup failed.");

        Assert.Equal(
            VaultRestoreJournalPhase.Committed,
            committedJournal.Phase);

        VaultRestoreTerminalCleanupPlan? persistedPlan =
            await journalStore.ReadTerminalCleanupPlanAsync(
                committedJournal,
                CancellationToken.None);

        Assert.NotNull(persistedPlan);
        Assert.NotEmpty(persistedPlan.Entries);

        // Startup must fail closed while the persisted cleanup plan cannot
        // remove its remaining read-only file.
        IAsyncDisposable? unexpectedAdmissionLease = null;

        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                async () =>
                {
                    unexpectedAdmissionLease =
                        await fixture.Services
                            .GetRequiredService<IVaultActiveUseAdmissionService>()
                            .AcquireAsync(cancellationToken);
                });
        }
        finally
        {
            if (unexpectedAdmissionLease is not null)
            {
                await unexpectedAdmissionLease.DisposeAsync();
            }
        }

        Assert.Contains(
            new VaultStartupObservation(
                VaultStartupObservationCode.StartupRecoveryBlocked),
            fixture.Services
                .GetRequiredService<IVaultStartupObservationReader>()
                .ReadAll());

        VaultRestoreJournal? retainedJournal =
            await journalStore.ReadAsync(CancellationToken.None);

        Assert.NotNull(retainedJournal);
        Assert.Equal(
            VaultRestoreJournalPhase.Committed,
            retainedJournal.Phase);

        Assert.NotNull(
            await journalStore.ReadTerminalCleanupPlanAsync(
                committedJournal,
                CancellationToken.None));

        // A failed startup recovery must release exclusive maintenance ownership.
        IAsyncDisposable? exclusiveLease =
            await fixture.Services
                .GetRequiredService<IVaultMaintenanceCoordinator>()
                .TryAcquireExclusiveAsync(cancellationToken);

        Assert.NotNull(exclusiveLease);
        await exclusiveLease!.DisposeAsync();

        // Act: repair the filesystem condition and retry normal startup admission.
        fixture.ReleaseTerminalCleanupBlocker();

        Assert.Equal(
            (FileAttributes)0,
            File.GetAttributes(blockerFilePath) & FileAttributes.ReadOnly);

        await using IAsyncDisposable sharedAdmissionLease =
            await fixture.Services
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);

        Assert.Contains(
            new VaultStartupObservation(
                VaultStartupObservationCode.RestoreTerminalCleanupCompleted),
            fixture.Services
                .GetRequiredService<IVaultStartupObservationReader>()
                .ReadAll());

        // Assert: startup resumed the persisted plan and retired terminal metadata.
        Assert.Null(
            await journalStore.ReadAsync(cancellationToken));

        Assert.False(File.Exists(blockerFilePath));

        Guid[] restoredDocumentIds =
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Equal(
            new[] { originalDocumentId },
            restoredDocumentIds);

        Assert.DoesNotContain(
            laterDocumentId,
            restoredDocumentIds);

        // Shared admission must continue to exclude exclusive maintenance.
        IAsyncDisposable? competingExclusiveLease =
            await fixture.Services
                .GetRequiredService<IVaultMaintenanceCoordinator>()
                .TryAcquireExclusiveAsync(cancellationToken);

        if (competingExclusiveLease is not null)
        {
            await competingExclusiveLease.DisposeAsync();
        }

        Assert.Null(competingExclusiveLease);
    }
    /// <summary>
    /// Verifies that a failure during post-promotion verification causes the
    /// restore operation to roll back the complete previous vault and report
    /// <see cref="RestoreVaultResultStatus.RolledBack"/> only after rollback
    /// verification succeeds.
    /// </summary>
    /// <remarks>
    /// Both previously authoritative encrypted document artifacts must be
    /// restored to their canonical GUID D-format paths. Candidate GUID
    /// N-format filenames must not remain in the canonical directory.
    /// </remarks>
    [Fact]
    public async Task RestoreAsync_WhenPostPromotionVerificationFails_RestoresAndVerifiesPreviousVault()
    {
        // Arrange
        await using var fixture =
            new RestoreServiceTestFixture();

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Guid originalDocumentId =
            await fixture.ImportDocumentAsync(
                OriginalDocumentFileName,
                OriginalDocumentContent,
                cancellationToken);

        CreatedVaultBackup requestedBackup =
            await fixture.CreateBackupAsync(
                cancellationToken);

        Guid laterDocumentId =
            await fixture.ImportDocumentAsync(
                LaterDocumentFileName,
                LaterDocumentContent,
                cancellationToken);

        Guid[] documentIdsBeforeRestore =
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        // The first recovery of the requested backup occurs while staging
        // the candidate. The second occurs during post-promotion verification.
        // The decorator targets only this backup identity, so recovery of the
        // independently captured previous-state backup remains unaffected.
        fixture.FailPostPromotionVerificationFor(
            requestedBackup.BackupId);

        // Act
        RestoreVaultResult restoreResult =
            await fixture.Services
                .GetRequiredService<IVaultRestoreService>()
                .RestoreAsync(
                    requestedBackup.BackupDirectoryPath,
                    cancellationToken);

        // Assert: the service must not report completion for an unverified
        // requested candidate. It must establish the previous vault instead.
        Assert.Equal(
            RestoreVaultResultStatus.RolledBack,
            restoreResult.Status);

        Assert.Contains(
            fixture.RestoreLogEntries,
            entry =>
                entry.Level == LogLevel.Error &&
                entry.Message.Contains(
                    "RestoreStage=restore.execute",
                    StringComparison.Ordinal));

        Assert.DoesNotContain(
            fixture.RestoreLogEntries,
            entry => entry.Message.Contains(
                "The integration test deliberately failed post-promotion key verification.",
                StringComparison.Ordinal));

        Assert.Equal(
            requestedBackup.BackupId,
            restoreResult.BackupId);

        // Verify that the failure was injected at post-promotion recovery,
        // rather than during the initial candidate-staging operation.
        Assert.Equal(
            2,
            fixture.TargetBackupRecoveryCount);

        Guid[] documentIdsAfterRollback =
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        // Rollback must restore the complete previous database inventory.
        Assert.Equal(
            documentIdsBeforeRestore,
            documentIdsAfterRollback);

        Assert.Contains(
            originalDocumentId,
            documentIdsAfterRollback);

        Assert.Contains(
            laterDocumentId,
            documentIdsAfterRollback);

        // Both previously authoritative encrypted document artifacts must
        // be present again at their canonical GUID D-format paths.
        Assert.True(
            File.Exists(
                GetCanonicalDocumentArtifactPath(
                    fixture.DataPaths,
                    originalDocumentId)));

        Assert.True(
            File.Exists(
                GetCanonicalDocumentArtifactPath(
                    fixture.DataPaths,
                    laterDocumentId)));

        // Rollback must not leave candidate GUID N-format artifacts in the
        // canonical Documents directory.
        Assert.False(
            File.Exists(
                GetNFormatDocumentArtifactPath(
                    fixture.DataPaths.DocumentsDirectory,
                    originalDocumentId)));

        Assert.False(
            File.Exists(
                GetNFormatDocumentArtifactPath(
                    fixture.DataPaths.DocumentsDirectory,
                    laterDocumentId)));

        // Verify that rollback restored the original document through IDocumentReader.
        // File existence and database inventory checks alone do not prove that
        // the restored encrypted document can be read through the normal application path.
        var restoredOriginalDocument =
            await fixture.Services
                .GetRequiredService<IDocumentRepository>()
                .GetByIdAsync(
                    originalDocumentId,
                    cancellationToken)
            ?? throw new InvalidOperationException(
                "The rolled-back document metadata was not available.");

        string restoredOriginalDocumentContent;
        await using (Stream restoredOriginalDocumentStream =
            await fixture.Services
                .GetRequiredService<IDocumentReader>()
                .OpenReadAsync(
                    restoredOriginalDocument.Id,
                    restoredOriginalDocument.Sha256Hash,
                    DocumentProcessingOptions.DefaultMaxDecryptedDocumentBytes,
                    cancellationToken))
        {
            using var restoredOriginalDocumentReader =
                new StreamReader(restoredOriginalDocumentStream);

            restoredOriginalDocumentContent =
                await restoredOriginalDocumentReader.ReadToEndAsync(cancellationToken);
        }

        Assert.Equal(
            OriginalDocumentContent,
            restoredOriginalDocumentContent);

        VaultRestoreJournal? rolledBackJournal =
            await fixture.Services
                .GetRequiredService<VaultRestoreJournalStore>()
                .ReadAsync(cancellationToken);

        Assert.Null(rolledBackJournal);
    }

    /// <summary>
    /// Verifies that a failed rollback remains fail-closed and can be recovered
    /// after its temporary recovery-source failure is removed.
    /// </summary>
    /// <remarks>
    /// An exclusive handle on the previous candidate database forces rollback
    /// and startup recovery to fail until the test releases that handle.
    /// </remarks>
    [Fact]
    public async Task RestoreAsync_WhenRollbackFails_ReturnsRecoveryRequiredAndBlocksAdmissionUntilRecoverySucceeds()
    {
        // Arrange
        await using var fixture =
            new RestoreServiceTestFixture();

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Guid originalDocumentId =
            await fixture.ImportDocumentAsync(
                OriginalDocumentFileName,
                OriginalDocumentContent,
                cancellationToken);

        CreatedVaultBackup requestedBackup =
            await fixture.CreateBackupAsync(
                cancellationToken);

        Guid laterDocumentId =
            await fixture.ImportDocumentAsync(
                LaterDocumentFileName,
                LaterDocumentContent,
                cancellationToken);

        Guid[] expectedPreviousDocumentIds =
            [.. new[]
            {
                originalDocumentId,
                laterDocumentId
            }
            .OrderBy(documentId => documentId)];

        Assert.Equal(
            expectedPreviousDocumentIds,
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken));

        fixture.FailPostPromotionVerificationAndBlockPreviousCandidateDatabase(
            requestedBackup.BackupId);

        // Act
        RestoreVaultResult restoreResult =
            await fixture.Services
                .GetRequiredService<IVaultRestoreService>()
                .RestoreAsync(
                    requestedBackup.BackupDirectoryPath,
                    cancellationToken);

        // Assert
        Assert.Equal(
            RestoreVaultResultStatus.RecoveryRequired,
            restoreResult.Status);

        Assert.Contains(
            fixture.RestoreLogEntries,
            entry =>
                entry.Level == LogLevel.Error &&
                entry.Message.Contains(
                    "RestoreStage=restore.execute",
                    StringComparison.Ordinal));

        Assert.Contains(
            fixture.RestoreLogEntries,
            entry =>
                entry.Level == LogLevel.Error &&
                entry.Message.Contains(
                    "RestoreStage=restore.rollback",
                    StringComparison.Ordinal));

        Assert.Equal(
            requestedBackup.BackupId,
            restoreResult.BackupId);

        Assert.Equal(
            2,
            fixture.TargetBackupRecoveryCount);

        VaultRestoreJournalStore journalStore =
            fixture.Services.GetRequiredService<VaultRestoreJournalStore>();

        VaultRestoreJournal failedJournal =
            await journalStore.ReadAsync(cancellationToken)
            ?? throw new InvalidOperationException(
                "The recovery-required journal was not persisted.");

        Assert.Equal(
            VaultRestoreJournalPhase.RecoveryRequired,
            failedJournal.Phase);

        // Startup must not grant admission while the previous candidate is unreadable.
        IAsyncDisposable? unexpectedAdmissionLease = null;

        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(
                async () =>
                {
                    unexpectedAdmissionLease =
                        await fixture.Services
                            .GetRequiredService<IVaultActiveUseAdmissionService>()
                            .AcquireAsync(cancellationToken);
                });
        }
        finally
        {
            if (unexpectedAdmissionLease is not null)
            {
                await unexpectedAdmissionLease.DisposeAsync();
            }
        }

        // A failed startup recovery must release its exclusive maintenance lease.
        IAsyncDisposable? exclusiveLease =
            await fixture.Services
                .GetRequiredService<IVaultMaintenanceCoordinator>()
                .TryAcquireExclusiveAsync(cancellationToken);

        Assert.NotNull(exclusiveLease);

        await exclusiveLease!.DisposeAsync();

        // Act: remove the transient failure and retry startup recovery.
        fixture.ReleasePreviousCandidateDatabaseBlocker();

        await using IAsyncDisposable sharedAdmissionLease =
            await fixture.Services
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);

        // Successful startup recovery retires the terminal RolledBack journal.
        Assert.Null(
            await journalStore.ReadAsync(cancellationToken));

        Guid[] restoredDocumentIds =
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Equal(
            expectedPreviousDocumentIds,
            restoredDocumentIds);

        // Shared active-use admission must continue to exclude exclusive maintenance.
        IAsyncDisposable? competingExclusiveLease =
            await fixture.Services
                .GetRequiredService<IVaultMaintenanceCoordinator>()
                .TryAcquireExclusiveAsync(cancellationToken);

        if (competingExclusiveLease is not null)
        {
            await competingExclusiveLease.DisposeAsync();
        }

        Assert.Null(competingExclusiveLease);
    }

    /// <summary>
    /// Verifies that startup recovery rolls back an interrupted restore
    /// before granting shared active-vault admission.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenPreparedRestoreWasInterrupted_RollsBackBeforeReturningSharedAdmission()
    {
        // Arrange
        await using var fixture =
            new RestoreServiceTestFixture();

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Guid originalDocumentId =
            await fixture.ImportDocumentAsync(
                OriginalDocumentFileName,
                OriginalDocumentContent,
                cancellationToken);

        CreatedVaultBackup requestedBackup =
            await fixture.CreateBackupAsync(
                cancellationToken);

        Guid laterDocumentId =
            await fixture.ImportDocumentAsync(
                LaterDocumentFileName,
                LaterDocumentContent,
                cancellationToken);

        Guid[] expectedPreviousDocumentIds =
            [.. new[]
            {
                originalDocumentId,
                laterDocumentId
            }
            .OrderBy(documentId => documentId)];

        Assert.Equal(
            expectedPreviousDocumentIds,
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken));

        VaultRestoreOperationPreparer operationPreparer =
            fixture.Services.GetRequiredService<
                VaultRestoreOperationPreparer>();

        await using VaultRestorePreparedOperation preparedOperation =
            (await operationPreparer.PrepareAsync(
                requestedBackup.BackupDirectoryPath,
                cancellationToken))
            ?? throw new InvalidOperationException(
                "The restore operation could not acquire exclusive maintenance ownership.");



        // The operation must have a durable Prepared journal.
        Assert.Equal(
            VaultRestoreJournalPhase.Prepared,
            preparedOperation.Journal.Phase);

        Assert.Equal(
            requestedBackup.BackupId,
            preparedOperation.Journal.RequestedBackupId);

        // Simulate process termination after preparation but before promotion.
        // Disposing the prepared operation releases its exclusive lease.
        await preparedOperation.DisposeAsync();

        // Act
        await using IAsyncDisposable sharedAdmissionLease =
            await fixture.Services
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);

        Assert.Contains(
            new VaultStartupObservation(
                VaultStartupObservationCode.InterruptedRestoreRollbackCompleted),
            fixture.Services
                .GetRequiredService<IVaultStartupObservationReader>()
                .ReadAll());

        // Assert: startup must have recovered the operation before returning
        // the shared active-use admission lease.
        VaultRestoreJournal? recoveredJournal =
            await fixture.Services
                .GetRequiredService<VaultRestoreJournalStore>()
                .ReadAsync(cancellationToken);

        Assert.Null(recoveredJournal);

        // The previous authoritative document inventory must remain intact.
        Guid[] documentIdsAfterRecovery =
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Equal(
            expectedPreviousDocumentIds,
            documentIdsAfterRecovery);

        // The returned shared lease must continue to prevent exclusive
        // maintenance ownership while normal vault use is admitted.
        IAsyncDisposable? exclusiveLease =
            await fixture.Services
                .GetRequiredService<IVaultMaintenanceCoordinator>()
                .TryAcquireExclusiveAsync(cancellationToken);

        Assert.Null(exclusiveLease);
    }

    /// <summary>
    /// Verifies that startup recovery rolls back an interrupted restore after
    /// all requested components have been promoted but before post-promotion
    /// verification and commit complete.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenComponentPromotionCompletedButRestoreWasInterrupted_RollsBackBeforeReturningSharedAdmission()
    {
        // Arrange
        await using var fixture =
            new RestoreServiceTestFixture();

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Guid originalDocumentId =
            await fixture.ImportDocumentAsync(
                OriginalDocumentFileName,
                OriginalDocumentContent,
                cancellationToken);

        CreatedVaultBackup requestedBackup =
            await fixture.CreateBackupAsync(
                cancellationToken);

        Guid laterDocumentId =
            await fixture.ImportDocumentAsync(
                LaterDocumentFileName,
                LaterDocumentContent,
                cancellationToken);

        Guid[] expectedPreviousDocumentIds =
            [.. new[]
            {
                originalDocumentId,
                laterDocumentId
            }
            .OrderBy(documentId => documentId)];

        Assert.Equal(
            expectedPreviousDocumentIds,
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken));

        VaultRestoreOperationPreparer operationPreparer =
            fixture.Services.GetRequiredService<
                VaultRestoreOperationPreparer>();

        await using VaultRestorePreparedOperation preparedOperation =
            (await operationPreparer.PrepareAsync(
                requestedBackup.BackupDirectoryPath,
                cancellationToken))
            ?? throw new InvalidOperationException(
                "The restore operation could not acquire exclusive maintenance ownership.");

        Guid operationId =
            preparedOperation.Journal.OperationId;



        Assert.Equal(
            VaultRestoreJournalPhase.Prepared,
            preparedOperation.Journal.Phase);

        // Complete real component promotion, stopping before the
        // post-promotion verifier and final commit transition.
        VaultRestoreJournal promotedJournal =
            await fixture.Services
                .GetRequiredService<
                    VaultRestoreComponentPromotionCoordinator>()
                .PromoteAsync(
                    preparedOperation.Journal,
                    preparedOperation.RequestedCandidate,
                    preparedOperation.PreviousCandidate,
                    cancellationToken);

        Assert.Equal(
            VaultRestoreJournalPhase.DatabaseKeyPromoted,
            promotedJournal.Phase);

        VaultRestoreJournal persistedPromotedJournal =
            await fixture.Services
                .GetRequiredService<VaultRestoreJournalStore>()
                .ReadAsync(cancellationToken)
            ?? throw new InvalidOperationException(
                "The promoted restore journal was not durably persisted.");

        Assert.Equal(
            operationId,
            persistedPromotedJournal.OperationId);

        Assert.Equal(
            VaultRestoreJournalPhase.DatabaseKeyPromoted,
            persistedPromotedJournal.Phase);

        // Confirm that forward promotion actually changed the canonical
        // document inventory to the requested backup's inventory.
        Guid[] documentIdsAfterPromotion =
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Equal(
            new[] { originalDocumentId },
            documentIdsAfterPromotion);

        Assert.DoesNotContain(
            laterDocumentId,
            documentIdsAfterPromotion);

        // Simulate interruption after component promotion and before
        // verification/commit by releasing exclusive maintenance ownership.
        await preparedOperation.DisposeAsync();

        // Act
        await using IAsyncDisposable sharedAdmissionLease =
            await fixture.Services
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);

        Assert.Contains(
            new VaultStartupObservation(
                VaultStartupObservationCode.InterruptedRestoreRollbackCompleted),
            fixture.Services
                .GetRequiredService<IVaultStartupObservationReader>()
                .ReadAll());

        // Assert: startup recovery must roll back before granting
        // shared active-vault admission.
        VaultRestoreJournal? recoveredJournal =
            await fixture.Services
                .GetRequiredService<VaultRestoreJournalStore>()
                .ReadAsync(cancellationToken);

        Assert.Null(recoveredJournal);

        Guid[] documentIdsAfterRecovery =
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Equal(
            expectedPreviousDocumentIds,
            documentIdsAfterRecovery);

        Assert.Contains(
            originalDocumentId,
            documentIdsAfterRecovery);

        Assert.Contains(
            laterDocumentId,
            documentIdsAfterRecovery);

        // The returned shared lease must continue to prevent exclusive
        // maintenance ownership while normal vault use is admitted.
        IAsyncDisposable? exclusiveLease =
            await fixture.Services
                .GetRequiredService<IVaultMaintenanceCoordinator>()
                .TryAcquireExclusiveAsync(cancellationToken);

        Assert.Null(exclusiveLease);
    }
    /// <summary>
    /// Verifies that startup resumes cleanup for a durable preparation intent
    /// without a restore journal before granting normal shared admission.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenPreparationIntentExistsWithoutJournal_CleansArtifactsBeforeReturningSharedAdmission()
    {
        // Arrange
        await using var fixture =
            new RestoreServiceTestFixture();

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        VaultRestoreJournalStore journalStore =
            fixture.Services.GetRequiredService<VaultRestoreJournalStore>();

        VaultRestorePreparationIntent preparationIntent =
            VaultRestorePreparationIntent.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                new string('A', 64),
                DateTimeOffset.UtcNow);

        Assert.Null(
            await journalStore.ReadAsync(
                cancellationToken));

        await journalStore.CreatePreparationIntentAsync(
            preparationIntent,
            cancellationToken);

        VaultRestoreOperationPathResolver pathResolver =
            fixture.Services.GetRequiredService<VaultRestoreOperationPathResolver>();

        VaultRestoreOperationPaths paths =
            pathResolver.Resolve(
                preparationIntent);

        // Simulate a process termination after the durable intent was
        // published and operation-owned directories were reserved.
        Directory.CreateDirectory(
            paths.RequestedCandidateDirectory);

        Directory.CreateDirectory(
            paths.PreviousCandidateDirectory);

        Directory.CreateDirectory(
            paths.RollbackBackupDestinationDirectory);

        Assert.True(
            Directory.Exists(paths.RestoreStagingRoot));

        Assert.True(
            Directory.Exists(paths.RollbackBackupRoot));

        // Act
        await using IAsyncDisposable sharedAdmissionLease =
            await fixture.Services
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);

        Assert.Equal(
            new VaultStartupObservation(
                VaultStartupObservationCode.RestorePreparationCleanupCompleted),
            Assert.Single(
                fixture.Services
                    .GetRequiredService<IVaultStartupObservationReader>()
                    .ReadAll()));

        // Assert: all operation-owned directories are gone.
        Assert.False(
            Directory.Exists(paths.RequestedCandidateDirectory));

        Assert.False(
            Directory.Exists(paths.PreviousCandidateDirectory));

        Assert.False(
            Directory.Exists(paths.RollbackBackupDestinationDirectory));

        // Shared roots may remain, but they must be empty physical directories.
        Assert.True(
            Directory.Exists(paths.RestoreStagingRoot));

        Assert.Empty(
            Directory.EnumerateFileSystemEntries(
                paths.RestoreStagingRoot));

        Assert.True(
            Directory.Exists(paths.RollbackBackupRoot));

        Assert.Empty(
            Directory.EnumerateFileSystemEntries(
                paths.RollbackBackupRoot));

        // The cleanup plan and its authoritative intent must both be retired.
        Assert.Null(
            await journalStore.ReadPreparationIntentAsync(
                cancellationToken));

        Assert.Null(
            await journalStore.ReadPreparationCleanupPlanAsync(
                preparationIntent,
                cancellationToken));

        Assert.Null(
            await journalStore.ReadAsync(
                cancellationToken));

        // The returned shared lease must remain held for normal vault use.
        IAsyncDisposable? exclusiveLease =
            await fixture.Services
                .GetRequiredService<IVaultMaintenanceCoordinator>()
                .TryAcquireExclusiveAsync(cancellationToken);

        if (exclusiveLease is not null)
        {
            await exclusiveLease.DisposeAsync();
        }

        Assert.Null(exclusiveLease);
    }

    /// <summary>
    /// Verifies that startup recovery uses validated manifest inventories
    /// when preparation is interrupted after candidate and rollback-backup
    /// ownership markers have been retired.
    /// </summary>
    /// <param name="rollbackBackupIsPublished">
    /// True when interruption occurs after completed-directory publication;
    /// false when the complete marker-retired backup remains in its staging name.
    /// </param>
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AcquireAsync_WhenPreparationArtifactsHaveRetiredOwnershipMarkers_CleansValidatedInventoriesBeforeReturningSharedAdmission(
        bool rollbackBackupIsPublished)
    {
        // Arrange
        await using var fixture =
            new RestoreServiceTestFixture();

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        // Create real canonical state and a valid requested backup. The
        // requested backup is external to this interrupted preparation and
        // must remain untouched by preparation cleanup.
        Guid documentId =
            await fixture.ImportDocumentAsync(
                "marker-retired-recovery.txt",
                "Canonical document retained while interrupted preparation is cleaned.",
                cancellationToken);

        CreatedVaultBackup requestedBackup =
            await fixture.CreateBackupAsync(
                cancellationToken);

        VaultRestoreJournalStore journalStore =
            fixture.Services.GetRequiredService<VaultRestoreJournalStore>();

        VaultRestoreOperationPathResolver pathResolver =
            fixture.Services.GetRequiredService<VaultRestoreOperationPathResolver>();

        VaultRestoreCandidateStager candidateStager =
            fixture.Services.GetRequiredService<VaultRestoreCandidateStager>();

        IVaultBackupService backupService =
            fixture.Services.GetRequiredService<IVaultBackupService>();

        IVaultMaintenanceCoordinator maintenanceCoordinator =
            fixture.Services.GetRequiredService<IVaultMaintenanceCoordinator>();

        string canonicalDatabasePath =
            Path.Combine(
                fixture.RootDirectory,
                "DeskVault.db");

        string canonicalDatabaseSha256 =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                canonicalDatabasePath,
                cancellationToken);

        VaultRestorePreparationIntent preparationIntent =
            VaultRestorePreparationIntent.Create(
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                Guid.NewGuid(),
                canonicalDatabaseSha256,
                DateTimeOffset.UtcNow);

        VaultRestoreOperationPaths paths =
            pathResolver.Resolve(preparationIntent);

        string rollbackBackupDirectoryForCleanup = string.Empty;

        // Model the preparation process holding exclusive whole-vault
        // maintenance ownership while it creates its durable intent,
        // requested candidate, rollback backup and previous candidate.
        IAsyncDisposable exclusiveMaintenanceLease =
            await maintenanceCoordinator.TryAcquireExclusiveAsync(
                cancellationToken)
            ?? throw new InvalidOperationException(
                "The test could not acquire exclusive maintenance ownership.");

        try
        {
            await journalStore.CreatePreparationIntentAsync(
                preparationIntent,
                cancellationToken);

            // Candidate staging uses the production validator, protected-key
            // recovery boundary and candidate database initializer. A
            // successful StageAsync retires its temporary ownership marker.
            VaultRestoreCandidate requestedCandidate =
                await candidateStager.StageAsync(
                    requestedBackup.BackupDirectoryPath,
                    preparationIntent.RequestedCandidateDirectoryId,
                    cancellationToken);

            Assert.Equal(
                Path.GetFullPath(paths.RequestedCandidateDirectory),
                Path.GetFullPath(requestedCandidate.CandidateDirectory));

            // The real backup service requires its operation-owned destination
            // directory to exist before it creates the staging set.
            Directory.CreateDirectory(
                paths.RollbackBackupDestinationDirectory);

            CreateVaultBackupResult rollbackBackupResult =
                await backupService.CreateWithIdAsync(
                    paths.RollbackBackupDestinationDirectory,
                    preparationIntent.PreviousBackupId,
                    cancellationToken);

            Assert.Equal(
                CreateVaultBackupResultStatus.Completed,
                rollbackBackupResult.Status);

            Guid publishedRollbackBackupId =
                rollbackBackupResult.BackupId
                ?? throw new InvalidOperationException(
                    "The completed rollback backup did not return its reserved identity.");

            Assert.Equal(
                preparationIntent.PreviousBackupId,
                publishedRollbackBackupId);

            string completedRollbackBackupDirectory =
                rollbackBackupResult.BackupDirectoryPath
                ?? throw new InvalidOperationException(
                    "The completed rollback backup did not return its published directory.");

            Assert.Equal(
                Path.GetFullPath(paths.PreviousBackupDirectory),
                Path.GetFullPath(completedRollbackBackupDirectory));

            // Stage the previous candidate from the independently captured
            // rollback backup, using the candidate identity reserved in the
            // durable preparation intent.
            VaultRestoreCandidate previousCandidate =
                await candidateStager.StageAsync(
                    completedRollbackBackupDirectory,
                    preparationIntent.PreviousCandidateDirectoryId,
                    cancellationToken);

            Assert.Equal(
                Path.GetFullPath(paths.PreviousCandidateDirectory),
                Path.GetFullPath(previousCandidate.CandidateDirectory));

            // Both successful candidate-staging operations must have retired
            // their temporary ownership markers. Their complete manifests
            // now provide the cleanup inventory evidence.
            Assert.False(
                File.Exists(
                    Path.Combine(
                        paths.RequestedCandidateDirectory,
                        VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName)));

            Assert.False(
                File.Exists(
                    Path.Combine(
                        paths.PreviousCandidateDirectory,
                        VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName)));

            // The backup service retires its staging ownership record only
            // after writing the final manifest. Move the valid published set
            // back to its staging name for the pre-publication interruption
            // case. The completed-publication case retains its final name.
            string rollbackStagingDirectory =
                Path.Combine(
                    paths.RollbackBackupDestinationDirectory,
                    $".DeskVault-Backup-{preparationIntent.PreviousBackupId:N}.staging");

            if (rollbackBackupIsPublished)
            {
                rollbackBackupDirectoryForCleanup =
                    completedRollbackBackupDirectory;
            }
            else
            {
                Directory.Move(
                    completedRollbackBackupDirectory,
                    rollbackStagingDirectory);

                rollbackBackupDirectoryForCleanup =
                    rollbackStagingDirectory;
            }

            Assert.True(
                Directory.Exists(rollbackBackupDirectoryForCleanup));

            Assert.False(
                File.Exists(
                    Path.Combine(
                        rollbackBackupDirectoryForCleanup,
                        VaultBackupStagingOwnershipRecord.OwnershipFileName)));

            // This is the interruption boundary: the preparation intent and
            // all complete artifacts remain durable, but the Prepared restore
            // journal has not yet been published.
            Assert.NotNull(
                await journalStore.ReadPreparationIntentAsync(
                    cancellationToken));

            Assert.Null(
                await journalStore.ReadAsync(
                    cancellationToken));
        }
        finally
        {
            // Releasing the lease models the process no longer owning the
            // maintenance handle. The next admission attempt must recover
            // the durable state before granting normal shared access.
            await exclusiveMaintenanceLease.DisposeAsync();
        }

        // Act: invoke the production startup-recovery path through the
        // application-facing active-use admission service.
        await using IAsyncDisposable sharedAdmissionLease =
            await fixture.Services
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken);

        // Assert: all three manifest-owned inventories were removed.
        Assert.False(
            Directory.Exists(paths.RequestedCandidateDirectory));

        Assert.False(
            Directory.Exists(paths.PreviousCandidateDirectory));

        Assert.False(
            Directory.Exists(rollbackBackupDirectoryForCleanup));

        Assert.False(
            Directory.Exists(paths.RollbackBackupDestinationDirectory));

        // Shared staging roots may remain, but no operation-owned entries
        // may remain beneath them.
        Assert.True(
            Directory.Exists(paths.RestoreStagingRoot));

        Assert.Empty(
            Directory.EnumerateFileSystemEntries(
                paths.RestoreStagingRoot));

        Assert.True(
            Directory.Exists(paths.RollbackBackupRoot));

        Assert.Empty(
            Directory.EnumerateFileSystemEntries(
                paths.RollbackBackupRoot));

        // The durable preparation intent, cleanup plan and restore journal
        // must all be retired before normal admission is returned.
        Assert.Null(
            await journalStore.ReadPreparationIntentAsync(
                cancellationToken));

        Assert.Null(
            await journalStore.ReadPreparationCleanupPlanAsync(
                preparationIntent,
                cancellationToken));

        Assert.Null(
            await journalStore.ReadAsync(
                cancellationToken));

        // Cleanup must not remove the separately published requested backup
        // or change the canonical authoritative vault.
        Assert.True(
            Directory.Exists(requestedBackup.BackupDirectoryPath));

        Guid[] canonicalDocumentIds =
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Contains(
            documentId,
            canonicalDocumentIds);

        Assert.Equal(
            canonicalDatabaseSha256,
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                canonicalDatabasePath,
                cancellationToken));

        // Normal shared admission remains held by the caller. Exclusive
        // maintenance must therefore remain unavailable.
        IAsyncDisposable? exclusiveLease =
            await maintenanceCoordinator.TryAcquireExclusiveAsync(
                cancellationToken);

        if (exclusiveLease is not null)
        {
            await exclusiveLease.DisposeAsync();
        }

        Assert.Null(exclusiveLease);
    }
    /// <summary>
    /// Verifies that orphaned restore artifacts without a durable journal
    /// prevent normal active-vault admission.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenRestoreArtifactsExistWithoutJournal_BlocksNormalVaultAccess()
    {
        // Arrange
        await using var fixture =
            new RestoreServiceTestFixture();

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        string orphanedRestoreStagingRoot =
            Path.Combine(
                fixture.DataPaths.RootDirectory,
                ".DeskVault-Restore");

        Directory.CreateDirectory(
            orphanedRestoreStagingRoot);

        File.WriteAllText(
            Path.Combine(
                orphanedRestoreStagingRoot,
                "unexpected.txt"),
            "Unowned restore artifact.");

        VaultRestoreJournal? existingJournal =
            await fixture.Services
                .GetRequiredService<VaultRestoreJournalStore>()
                .ReadAsync(cancellationToken);

        Assert.Null(existingJournal);

        // Act
        await Assert.ThrowsAsync<InvalidDataException>(
            () => fixture.Services
                .GetRequiredService<IVaultActiveUseAdmissionService>()
                .AcquireAsync(cancellationToken));

        Assert.Equal(
            new VaultStartupObservation(
                VaultStartupObservationCode.StartupRecoveryBlocked),
            Assert.Single(
                fixture.Services
                    .GetRequiredService<IVaultStartupObservationReader>()
                    .ReadAll()));

        // Assert: failed admission must release its shared maintenance lease.
        // Exclusive ownership should therefore be available to a recovery
        // or diagnostic workflow.
        IAsyncDisposable? exclusiveLease =
            await fixture.Services
                .GetRequiredService<IVaultMaintenanceCoordinator>()
                .TryAcquireExclusiveAsync(cancellationToken);

        Assert.NotNull(exclusiveLease);

        await exclusiveLease.DisposeAsync();
    }

    /// <summary>
    /// Returns the expected published canonical document-artifact path.
    /// Canonical document directories use GUID D-format filenames.
    /// </summary>
    /// <param name="dataPaths">
    /// The configured paths for the isolated vault.
    /// </param>
    /// <param name="documentId">
    /// The document identity.
    /// </param>
    /// <returns>
    /// The absolute canonical encrypted document-artifact path.
    /// </returns>
    private static string GetCanonicalDocumentArtifactPath(
        DeskVaultDataPaths dataPaths,
        Guid documentId)
    {
        ArgumentNullException.ThrowIfNull(dataPaths);

        ArgumentOutOfRangeException.ThrowIfEqual(
            documentId,
            Guid.Empty);

        return Path.Combine(
            dataPaths.DocumentsDirectory,
            $"{documentId:D}.dvault");
    }

    /// <summary>
    /// Returns the candidate-format document-artifact path for the supplied
    /// directory. Backup and staged candidate artifacts use GUID N-format names.
    /// </summary>
    /// <param name="documentsDirectory">
    /// The directory in which the candidate-format path is checked.
    /// </param>
    /// <param name="documentId">
    /// The document identity.
    /// </param>
    /// <returns>
    /// The absolute GUID N-format encrypted document-artifact path.
    /// </returns>
    private static string GetNFormatDocumentArtifactPath(
        string documentsDirectory,
        Guid documentId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(
            documentsDirectory);

        ArgumentOutOfRangeException.ThrowIfEqual(
            documentId,
            Guid.Empty);

        return Path.Combine(
            documentsDirectory,
            $"{documentId:N}.dvault");
    }

    /// <summary>
    /// Verifies that a checkpoint failure after durable commit publication
    /// is resolved from the committed journal and logged as a safe warning.
    /// </summary>
    /// <remarks>
    /// The injected checkpoint throws only after the journal store has
    /// completed its write-through rename. The restore service must therefore
    /// inspect the durable journal, report completion, and avoid an execution
    /// error diagnostic for an operation that is already committed.
    /// </remarks>
    [Fact]
    public async Task RestoreAsync_WhenCommittedJournalPublicationCheckpointThrows_ReturnsCompletedAndLogsSafeWarning()
    {
        // Arrange
        var checkpoint =
            new FailAfterCommittedJournalPublicationCheckpoint();

        await using var fixture =
            new RestoreServiceTestFixture(checkpoint);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        Guid originalDocumentId =
            await fixture.ImportDocumentAsync(
                OriginalDocumentFileName,
                OriginalDocumentContent,
                cancellationToken);

        CreatedVaultBackup requestedBackup =
            await fixture.CreateBackupAsync(
                cancellationToken);

        Guid laterDocumentId =
            await fixture.ImportDocumentAsync(
                LaterDocumentFileName,
                LaterDocumentContent,
                cancellationToken);

        // Act
        RestoreVaultResult restoreResult =
            await fixture.Services
                .GetRequiredService<IVaultRestoreService>()
                .RestoreAsync(
                    requestedBackup.BackupDirectoryPath,
                    cancellationToken);

        // Assert: the checkpoint must have failed after the Committed
        // journal was durably published, not before publication.
        Assert.True(checkpoint.FailureInjected);

        Assert.Equal(
            RestoreVaultResultStatus.Completed,
            restoreResult.Status);

        Assert.Equal(
            requestedBackup.BackupId,
            restoreResult.BackupId);

        RestoreTestLogEntry committedWarning =
            Assert.Single(
                fixture.RestoreLogEntries,
                entry =>
                    entry.Level == LogLevel.Warning &&
                    entry.Message.Contains(
                        "RestoreStage=restore.recovery.confirm-committed",
                        StringComparison.Ordinal));

        Assert.Contains(
            "FailureType=InvalidOperationException",
            committedWarning.Message,
            StringComparison.Ordinal);

        Assert.DoesNotContain(
            fixture.RestoreLogEntries,
            entry =>
                entry.Level == LogLevel.Error &&
                entry.Message.Contains(
                    "RestoreStage=restore.execute",
                    StringComparison.Ordinal));

        Assert.DoesNotContain(
            fixture.RestoreLogEntries,
            entry => entry.Message.Contains(
                FailAfterCommittedJournalPublicationCheckpoint.SensitiveFailureMessage,
                StringComparison.Ordinal));

        // The requested backup must be authoritative despite the injected
        // post-publication checkpoint exception.
        Guid[] restoredDocumentIds =
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Contains(
            originalDocumentId,
            restoredDocumentIds);

        Assert.DoesNotContain(
            laterDocumentId,
            restoredDocumentIds);
    }

    /// <summary>
    /// Injects one failure after the Committed journal phase has been
    /// durably published by the restore journal store.
    /// </summary>
    private sealed class FailAfterCommittedJournalPublicationCheckpoint
        : DeskVault.Infrastructure.Restore.IVaultRestoreCheckpoint
    {
        /// <summary>
        /// Test-only exception detail that must never be included in diagnostics.
        /// </summary>
        public const string SensitiveFailureMessage =
            "Sensitive post-publication checkpoint detail.";

        private int _failureInjected;

        /// <summary>
        /// Gets whether the post-publication failure was injected.
        /// </summary>
        public bool FailureInjected =>
            Volatile.Read(ref _failureInjected) == 1;

        /// <inheritdoc />
        public ValueTask ReachAsync(
            DeskVault.Infrastructure.Restore.VaultRestoreCheckpoint checkpoint,
            CancellationToken cancellationToken = default)
        {
            if (checkpoint.Kind ==
                    DeskVault.Infrastructure.Restore.VaultRestoreCheckpointKind.JournalPhasePublished &&
                checkpoint.JournalPhase ==
                    VaultRestoreJournalPhase.Committed &&
                Interlocked.CompareExchange(
                    ref _failureInjected,
                    1,
                    0) == 0)
            {
                throw new InvalidOperationException(
                    SensitiveFailureMessage);
            }

            return ValueTask.CompletedTask;
        }
    }

    /// <summary>
    /// Owns an isolated canonical vault, source-document directory, backup
    /// destination and production dependency-injection provider for one test.
    /// </summary>
    private sealed class RestoreServiceTestFixture : IAsyncDisposable
    {
        /// <summary>
        /// Owns the temporary parent directory containing this fixture's vault,
        /// backup destination and source-document directory.
        /// </summary>
        private readonly string _temporaryRoot;

        /// <summary>
        /// Owns the production-composition service provider and its scoped resources.
        /// </summary>
        private readonly ServiceProvider _serviceProvider;

        /// <summary>
        /// Captures non-secret restore-service diagnostics for integration assertions.
        /// </summary>
        private readonly RestoreRecordingLogger<VaultRestoreService> _restoreLogger = new();

        /// <summary>
        /// Holds an exclusive file handle that prevents rollback and startup recovery
        /// from opening the previous candidate database until the test releases it.
        /// </summary>
        private FileStream? _previousCandidateDatabaseBlocker;

        /// <summary>
        /// Identifies the rollback-backup file made read-only to block terminal cleanup.
        /// </summary>
        private string? _terminalCleanupBlockerFilePath;

        /// <summary>
        /// Retains the file attributes that must be restored when the cleanup blocker is released.
        /// </summary>
        private FileAttributes? _terminalCleanupBlockerOriginalAttributes;

        /// <summary>
        /// Tracks whether the fixture has completed canonical-vault initialization.
        /// </summary>
        private bool _canonicalVaultInitialized;

        /// <summary>
    /// Gets the restore-service diagnostic entries captured by the integration-test logger.
    /// </summary>
    public IReadOnlyList<RestoreTestLogEntry> RestoreLogEntries =>
            _restoreLogger.Entries;

        /// <summary>
        /// Initializes the isolated test filesystem and production services,
        /// including the session-authorized key-recovery capability.
        /// </summary>
        public RestoreServiceTestFixture(
            DeskVault.Infrastructure.Restore.IVaultRestoreCheckpoint? restoreCheckpoint = null)
        {
            _temporaryRoot =
                Path.Combine(
                    Path.GetTempPath(),
                    nameof(VaultRestoreServiceIntegrationTests),
                    Guid.NewGuid().ToString("N"));

            RootDirectory =
                Path.Combine(
                    _temporaryRoot,
                    "Vault");

            BackupDestinationDirectory =
                Path.Combine(
                    _temporaryRoot,
                    "Backups");

            SourceDirectory =
                Path.Combine(
                    _temporaryRoot,
                    "Source");

            Directory.CreateDirectory(RootDirectory);
            Directory.CreateDirectory(BackupDestinationDirectory);
            Directory.CreateDirectory(SourceDirectory);

            DataPaths =
                new DeskVaultDataPaths(
                    RootDirectory);

            var services =
                new ServiceCollection();

            services.AddLogging(
                loggingBuilder =>
                    loggingBuilder.AddProvider(
                        new VaultBackupDiagnosticLoggerProvider()));

            IConfiguration configuration =
                new ConfigurationBuilder()
                    .Build();

            services.AddSingleton(DataPaths);

            services.AddSingleton(
                new DocumentProcessingOptions());

            services.AddApplication();

            if (restoreCheckpoint is not null)
            {
                services.AddSingleton<
                    DeskVault.Infrastructure.Restore.IVaultRestoreCheckpoint>(
                        restoreCheckpoint);
            }

            services.AddInfrastructure(
                configuration);

            services.AddSingleton<ILogger<VaultRestoreService>>(
                _restoreLogger);

            // Replace the production key-recovery registration with a
            // test decorator that continues to use the real Windows DPAPI
            // recovery implementation and the real session authorization
            // boundary. Failure remains disarmed unless a test explicitly
            // targets one backup identity.
            services.AddSingleton<FailingVaultKeyRecoveryService>(
                serviceProvider =>
                {
                    var windowsRecoveryService =
                        new WindowsVaultKeyRecoveryService(
                            serviceProvider.GetRequiredService<
                                ILogger<WindowsVaultKeyRecoveryService>>());

                    var sessionAuthorizedRecoveryService =
                        new SessionAuthorizedVaultKeyRecoveryService(
                            windowsRecoveryService,
                            serviceProvider.GetRequiredService<
                                IApplicationSecuritySession>());

                    return new FailingVaultKeyRecoveryService(
                        sessionAuthorizedRecoveryService);
                });

            services.AddSingleton<IVaultKeyRecoveryService>(
                serviceProvider =>
                    serviceProvider.GetRequiredService<
                        FailingVaultKeyRecoveryService>());

            _serviceProvider =
                services.BuildServiceProvider();

            AuthenticateSession(
                _serviceProvider.GetRequiredService<
                    IApplicationSecuritySession>());
        }

        /// <summary>
        /// Gets the isolated canonical vault root directory.
        /// </summary>
        public string RootDirectory { get; }

        /// <summary>
        /// Gets the destination directory used for completed backup sets.
        /// </summary>
        public string BackupDestinationDirectory { get; }

        /// <summary>
        /// Gets the directory used for temporary source documents.
        /// </summary>
        public string SourceDirectory { get; }

        /// <summary>
        /// Gets the configured paths for the isolated canonical vault.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the production service provider used by the integration test.
        /// </summary>
        public ServiceProvider Services =>
            _serviceProvider;

        /// <summary>
        /// Gets the number of recovery calls observed for the targeted backup.
        /// </summary>
        /// <remarks>
        /// The fixture exposes only the observation required by the enclosing
        /// test, rather than exposing its private recovery-decorator implementation.
        /// </remarks>
        public int TargetBackupRecoveryCount =>
            _serviceProvider
                .GetRequiredService<FailingVaultKeyRecoveryService>()
                .TargetBackupRecoveryCount;

        /// <summary>
        /// Gets the rollback-backup file made read-only by the terminal-cleanup test.
        /// </summary>
        public string? TerminalCleanupBlockerFilePath =>
            _terminalCleanupBlockerFilePath;

        /// <summary>
        /// Imports a uniquely named document through the registered
        /// application handler and returns its canonical document identity.
        /// </summary>
        /// <param name="fileName">
        /// The source filename for the document.
        /// </param>
        /// <param name="content">
        /// The plaintext content imported into the encrypted vault.
        /// </param>
        /// <param name="cancellationToken">
        /// The token used to cancel initialization and import.
        /// </param>
        /// <returns>
        /// The identity assigned to the imported document.
        /// </returns>
        public async Task<Guid> ImportDocumentAsync(
            string fileName,
            string content,
            CancellationToken cancellationToken)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(fileName);
            ArgumentNullException.ThrowIfNull(content);

            await EnsureCanonicalVaultInitializedAsync(
                cancellationToken);

            string safeFileName =
                Path.GetFileName(fileName);

            string sourceFilePath =
                Path.Combine(
                    SourceDirectory,
                    $"{Guid.NewGuid():N}-{safeFileName}");

            await File.WriteAllTextAsync(
                sourceFilePath,
                content,
                cancellationToken);

            ImportDocumentResult importResult =
                await _serviceProvider
                    .GetRequiredService<ImportDocumentHandler>()
                    .HandleAsync(
                        new ImportDocumentCommand(
                            sourceFilePath,
                            Path.GetFileNameWithoutExtension(safeFileName)),
                        cancellationToken);

            Assert.Equal(
                ImportDocumentResultStatus.Success,
                importResult.Status);

            Guid documentId =
                importResult.DocumentId
                ?? throw new InvalidOperationException(
                    "A successful document import did not return a document identity.");

            return documentId;
        }

        /// <summary>
        /// Creates a complete encrypted backup through the production backup
        /// service and returns the published backup identity and directory.
        /// </summary>
        /// <param name="cancellationToken">
        /// The token used to cancel initialization and backup creation.
        /// </param>
        /// <returns>
        /// The published backup identity and absolute directory path.
        /// </returns>
        public async Task<CreatedVaultBackup> CreateBackupAsync(
            CancellationToken cancellationToken)
        {
            await EnsureCanonicalVaultInitializedAsync(
                cancellationToken);

            CreateVaultBackupResult backupResult =
                await _serviceProvider
                    .GetRequiredService<IVaultBackupService>()
                    .CreateAsync(
                        BackupDestinationDirectory,
                        cancellationToken);

            Assert.Equal(
                CreateVaultBackupResultStatus.Completed,
                backupResult.Status);

            Guid backupId =
                backupResult.BackupId
                ?? throw new InvalidOperationException(
                    "A completed backup did not return a backup identity.");

            string backupDirectoryPath =
                backupResult.BackupDirectoryPath
                ?? throw new InvalidOperationException(
                    "A completed backup did not return its published directory.");

            Assert.True(
                Directory.Exists(backupDirectoryPath));

            return new CreatedVaultBackup(
                backupId,
                backupDirectoryPath);
        }

        /// <summary>
        /// Reads the document identities in the canonical encrypted database.
        /// The query is executed through the registered encrypted context factory.
        /// </summary>
        /// <param name="cancellationToken">
        /// The token used to cancel database access.
        /// </param>
        /// <returns>
        /// The canonical document identities in deterministic order.
        /// </returns>
        public async Task<Guid[]> ReadCanonicalDocumentIdsAsync(
            CancellationToken cancellationToken)
        {
            await EnsureCanonicalVaultInitializedAsync(
                cancellationToken);

            IDbContextFactory<DeskVaultDbContext> contextFactory =
                _serviceProvider.GetRequiredService<
                    IDbContextFactory<DeskVaultDbContext>>();

            await using DeskVaultDbContext dbContext =
                await contextFactory.CreateDbContextAsync(
                    cancellationToken);

            return await dbContext.Documents
                .AsNoTracking()
                .OrderBy(document => document.Id)
                .Select(document => document.Id)
                .ToArrayAsync(cancellationToken);
        }

        /// <summary>
        /// Configures the test recovery decorator to fail during the second
        /// recovery of the requested backup. The first recovery validates
        /// the isolated candidate; the second occurs during post-promotion
        /// verification.
        /// </summary>
        /// <param name="requestedBackupId">
        /// The backup identity whose post-promotion verification must fail.
        /// </param>
        public void FailPostPromotionVerificationFor(
            Guid requestedBackupId)
        {
            _serviceProvider
                .GetRequiredService<FailingVaultKeyRecoveryService>()
                .FailOnBackupRecovery(
                    requestedBackupId,
                    failureInvocation: 2);
        }

        /// <summary>
        /// Injects a post-promotion verification failure while preventing
        /// rollback from opening the previous candidate database.
        /// </summary>
        /// <param name="requestedBackupId">
        /// The backup whose post-promotion verification must fail.
        /// </param>
        public void FailPostPromotionVerificationAndBlockPreviousCandidateDatabase(
            Guid requestedBackupId)
        {
            _serviceProvider
                .GetRequiredService<FailingVaultKeyRecoveryService>()
                .FailOnBackupRecovery(
                    requestedBackupId,
                    failureInvocation: 2,
                    beforeFailure: () =>
                    {
                        VaultRestoreJournal journal =
                            _serviceProvider
                                .GetRequiredService<VaultRestoreJournalStore>()
                                .ReadAsync(CancellationToken.None)
                                .GetAwaiter()
                                .GetResult()
                            ?? throw new InvalidOperationException(
                                "The restore journal was unavailable.");

                        string previousCandidateDatabasePath =
                            Path.Combine(
                                RootDirectory,
                                ".DeskVault-Restore",
                                journal.PreviousCandidateDirectoryId.ToString("N"),
                                "Database",
                                "DeskVault.db");

                        // Deny subsequent opens until the test explicitly permits recovery.
                        _previousCandidateDatabaseBlocker =
                            new FileStream(
                                previousCandidateDatabasePath,
                                FileMode.Open,
                                FileAccess.Read,
                                FileShare.None);
                    });
        }

        /// <summary>
        /// Makes a completed rollback-backup file read-only after successful
        /// post-promotion key recovery so terminal cleanup fails during deletion.
        /// </summary>
        /// <param name="requestedBackupId">The backup being restored.</param>
        public void BlockTerminalCleanupOnRollbackBackupFileAfterPostPromotionVerification(
            Guid requestedBackupId)
        {
            _serviceProvider
                .GetRequiredService<FailingVaultKeyRecoveryService>()
                .ObserveSuccessfulBackupRecovery(
                    requestedBackupId,
                    recoveryInvocation: 2,
                    afterRecovery: () =>
                    {
                        VaultRestoreJournal journal =
                            _serviceProvider
                                .GetRequiredService<VaultRestoreJournalStore>()
                                .ReadAsync(CancellationToken.None)
                                .GetAwaiter()
                                .GetResult()
                            ?? throw new InvalidOperationException(
                                "The restore journal was unavailable while establishing the cleanup blocker.");

                        if (journal.RequestedBackupId != requestedBackupId)
                        {
                            throw new InvalidOperationException(
                                "The cleanup blocker callback observed an unexpected restore operation.");
                        }

                        VaultRestoreOperationPaths paths =
                            _serviceProvider
                                .GetRequiredService<VaultRestoreOperationPathResolver>()
                                .Resolve(journal);

                        string blockerFilePath =
                            Directory.EnumerateFiles(
                                    paths.RollbackBackupRoot,
                                    "*",
                                    SearchOption.AllDirectories)
                                .OrderBy(
                                    filePath => filePath,
                                    StringComparer.OrdinalIgnoreCase)
                                .FirstOrDefault()
                            ?? throw new InvalidOperationException(
                                "The completed rollback backup contained no file to use as a cleanup blocker.");

                        FileAttributes originalAttributes =
                            File.GetAttributes(blockerFilePath);

                        if ((originalAttributes & FileAttributes.ReadOnly) != 0)
                        {
                            throw new InvalidOperationException(
                                "The selected rollback-backup file was already read-only.");
                        }

                        File.SetAttributes(
                            blockerFilePath,
                            originalAttributes | FileAttributes.ReadOnly);

                        _terminalCleanupBlockerFilePath = blockerFilePath;
                        _terminalCleanupBlockerOriginalAttributes = originalAttributes;
                    });
        }

        /// <summary>
        /// Restores the original attributes of the file used to block terminal cleanup.
        /// </summary>
        public void ReleaseTerminalCleanupBlocker()
        {
            string? blockerFilePath =
                _terminalCleanupBlockerFilePath;

            FileAttributes? originalAttributes =
                _terminalCleanupBlockerOriginalAttributes;

            _terminalCleanupBlockerFilePath = null;
            _terminalCleanupBlockerOriginalAttributes = null;

            if (blockerFilePath is null ||
                originalAttributes is null ||
                !File.Exists(blockerFilePath))
            {
                return;
            }

            File.SetAttributes(
                blockerFilePath,
                originalAttributes.Value);
        }
        /// <summary>
        /// Releases the previous-candidate database handle so startup recovery can retry.
        /// </summary>
        public void ReleasePreviousCandidateDatabaseBlocker()
        {
            Interlocked.Exchange(
                ref _previousCandidateDatabaseBlocker,
                null)?.Dispose();
        }

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            // Remove the injected filesystem condition before deleting the fixture root.
            ReleasePreviousCandidateDatabaseBlocker();
            ReleaseTerminalCleanupBlocker();

            await _serviceProvider.DisposeAsync();

            if (Directory.Exists(_temporaryRoot))
            {
                Directory.Delete(
                    _temporaryRoot,
                    recursive: true);
            }
        }

        /// <summary>
        /// Initializes the canonical encrypted database and provisions its
        /// initial keys exactly once for this isolated fixture.
        /// </summary>
        private async Task EnsureCanonicalVaultInitializedAsync(
            CancellationToken cancellationToken)
        {
            if (_canonicalVaultInitialized)
            {
                return;
            }

            await _serviceProvider
                .GetRequiredService<DatabaseInitializer>()
                .InitializeAsync(
                    cancellationToken);

            _canonicalVaultInitialized = true;
        }

        /// <summary>
        /// Completes a successful authentication transition for the
        /// fixture's application security session.
        /// </summary>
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
    }

    /// <summary>
    /// Represents a successfully published test backup.
    /// </summary>
    private sealed record CreatedVaultBackup(
        Guid BackupId,
        string BackupDirectoryPath);

    /// <summary>
    /// Delegates to the real session-authorized key-recovery service and can
    /// inject one deterministic recovery failure for a selected backup.
    /// </summary>
    /// <remarks>
    /// The decorator never creates, modifies or returns encryption keys.
    /// It delegates all non-failing calls to the production recovery service.
    /// The failure is scoped to one backup identity and one invocation count,
    /// allowing the test to distinguish candidate staging from the later
    /// post-promotion verification of that same candidate.
    /// </remarks>
    private sealed class FailingVaultKeyRecoveryService
        : IVaultKeyRecoveryService
    {
        /// <summary>
        /// Delegates recovery calls to the production session-authorized recovery service.
        /// </summary>
        private readonly IVaultKeyRecoveryService _innerService;

        /// <summary>
        /// Identifies the backup for which one recovery invocation is deliberately failed.
        /// </summary>
        private Guid _targetBackupId;

        /// <summary>
        /// Specifies the one-based matching recovery invocation that should fail.
        /// </summary>
        private int _failureInvocation;

        /// <summary>
        /// Counts recovery invocations observed for the targeted backup.
        /// </summary>
        private int _targetBackupRecoveryCount;

        /// <summary>
        /// Establishes an optional external test condition immediately before failure injection.
        /// </summary>
        private Action? _beforeFailure;

        /// <summary>
        /// Identifies the backup for which a successful recovery callback is observed.
        /// </summary>
        private Guid _observedBackupId;

        /// <summary>
        /// Specifies the one-based successful recovery invocation that triggers the callback.
        /// </summary>
        private int _observedRecoveryInvocation;

        /// <summary>
        /// Counts successful recovery calls observed for the selected backup.
        /// </summary>
        private int _observedBackupRecoveryCount;

        /// <summary>
        /// Runs the optional test callback after the selected delegated recovery succeeds.
        /// </summary>
        private Action? _afterSuccessfulRecovery;

        /// <summary>
        /// Initializes the decorator with the production session-authorized
        /// recovery service.
        /// </summary>
        /// <param name="innerService">
        /// The production recovery service to delegate to.
        /// </param>
        public FailingVaultKeyRecoveryService(
            IVaultKeyRecoveryService innerService)
        {
            ArgumentNullException.ThrowIfNull(innerService);

            _innerService = innerService;
        }

        /// <summary>
        /// Gets the number of recovery calls observed for the targeted backup.
        /// </summary>
        public int TargetBackupRecoveryCount =>
            Volatile.Read(ref _targetBackupRecoveryCount);

        /// <summary>
        /// Arms a deterministic failure for a selected backup identity and invocation.
        /// </summary>
        /// <param name="backupId">
        /// The backup whose recovery verification should fail.
        /// </param>
        /// <param name="failureInvocation">
        /// The one-based matching recovery invocation that should fail.
        /// </param>
        /// <param name="beforeFailure">
        /// Optional setup performed immediately before the injected failure.
        /// </param>
        public void FailOnBackupRecovery(
            Guid backupId,
            int failureInvocation,
            Action? beforeFailure = null)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
                failureInvocation);

            ArgumentOutOfRangeException.ThrowIfEqual(
                backupId,
                Guid.Empty);

            _targetBackupId = backupId;
            _failureInvocation = failureInvocation;
            _beforeFailure = beforeFailure;

            Interlocked.Exchange(
                ref _targetBackupRecoveryCount,
                0);
        }

        /// <summary>
        /// Registers a callback after one successful recovery of the specified backup.
        /// </summary>
        /// <param name="backupId">The backup identity to observe.</param>
        /// <param name="recoveryInvocation">The one-based matching recovery invocation.</param>
        /// <param name="afterRecovery">The test callback to invoke after delegated recovery succeeds.</param>
        public void ObserveSuccessfulBackupRecovery(
            Guid backupId,
            int recoveryInvocation,
            Action afterRecovery)
        {
            ArgumentOutOfRangeException.ThrowIfNegativeOrZero(
                recoveryInvocation);

            ArgumentOutOfRangeException.ThrowIfEqual(
                backupId,
                Guid.Empty);

            ArgumentNullException.ThrowIfNull(afterRecovery);

            _observedBackupId = backupId;
            _observedRecoveryInvocation = recoveryInvocation;
            _afterSuccessfulRecovery = afterRecovery;

            Interlocked.Exchange(
                ref _observedBackupRecoveryCount,
                0);
        }
        /// <inheritdoc />
        public VaultKeyRecoveryMaterial Recover(
            VaultBackupManifest manifest,
            ReadOnlyMemory<byte> protectedDocumentKeyArtifact,
            ReadOnlyMemory<byte> protectedDatabaseKeyArtifact,
            CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(manifest);

            if (manifest.BackupId == _targetBackupId)
            {
                int recoveryInvocation =
                    Interlocked.Increment(
                        ref _targetBackupRecoveryCount);

                if (recoveryInvocation == _failureInvocation)
                {
                    // Establish the test's external failure condition before injecting the recovery error.
                    _beforeFailure?.Invoke();

                    throw new CryptographicException(
                        "The integration test deliberately failed post-promotion key verification.");
                }
            }

            VaultKeyRecoveryMaterial recoveryMaterial =
                _innerService.Recover(
                    manifest,
                    protectedDocumentKeyArtifact,
                    protectedDatabaseKeyArtifact,
                    cancellationToken);

            if (manifest.BackupId == _observedBackupId)
            {
                int recoveryInvocation =
                    Interlocked.Increment(
                        ref _observedBackupRecoveryCount);

                if (recoveryInvocation == _observedRecoveryInvocation)
                {
                    _afterSuccessfulRecovery?.Invoke();
                }
            }

            return recoveryMaterial;
        }
    }
}
