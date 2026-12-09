using DeskVault.Application;
using DeskVault.Application.Configurations;
using DeskVault.Application.Documents.Commands.ImportDocument;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Infrastructure;
using DeskVault.Infrastructure.Persistence;
using DeskVault.Infrastructure.Persistence.Context;
using DeskVault.Infrastructure.Restore;
using DeskVault.Infrastructure.Services;
using DeskVault.Tests.ProcessHosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using System.Security.Cryptography;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies that startup recovery restores the previous authoritative vault
/// after the restore-owning operating-system process terminates unexpectedly.
/// </summary>
public sealed class VaultRestoreProcessIntegrationTests
{
    private const string OriginalDocumentFileName =
        "process-restore-original.txt";

    private const string OriginalDocumentContent =
        "Original document content before process-interrupted restore.";

    private const string LaterDocumentFileName =
        "process-restore-later.txt";

    private const string LaterDocumentContent =
        "Document added after the requested backup was created.";


    private static readonly TimeSpan ProcessReadinessTimeout =
        TimeSpan.FromSeconds(20);

    private static readonly TimeSpan RecoveryTimeout =
        TimeSpan.FromSeconds(30);

    private static readonly TimeSpan ProcessCleanupTimeout =
        TimeSpan.FromSeconds(5);

    /// <summary>
    /// Verifies that terminating the restore process during post-promotion
    /// verification causes startup admission to recover the previous vault first.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenRestoreProcessTerminatesDuringPostPromotionVerification_RollsBackBeforeGrantingAdmission()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var fixture =
            new RestoreProcessTestFixture();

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
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Equal(
            new[] { originalDocumentId, laterDocumentId }.OrderBy(id => id),
            expectedPreviousDocumentIds);


        ProcessHostClient? restoreProcess = null;

        try
        {
            // Act 1: start a separate process using the production restore service.
            restoreProcess =
                StartRestoreProcess(
                    fixture.RootDirectory,
                    requestedBackup.BackupDirectoryPath,
                    requestedBackup.BackupId);

            await restoreProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            // Assert 1: READY is emitted only on the second recovery of
            // the requested backup. Production invokes that recovery from
            // post-promotion verification, after persisting its journal phase.
            Assert.False(restoreProcess.Process.HasExited);

            // The child must still own exclusive maintenance at this boundary.
            IAsyncDisposable? unexpectedExclusiveLease =
                await fixture.Services
                    .GetRequiredService<IVaultMaintenanceCoordinator>()
                    .TryAcquireExclusiveAsync(cancellationToken);

            if (unexpectedExclusiveLease is not null)
            {
                await unexpectedExclusiveLease.DisposeAsync();
            }

            Assert.Null(unexpectedExclusiveLease);

            // Act 2: terminate the child without allowing managed cleanup to run.
            restoreProcess.Process.Kill(
                entireProcessTree: true);

            await restoreProcess.Process.WaitForExitAsync(
                    cancellationToken)
                .WaitAsync(
                    ProcessCleanupTimeout,
                    cancellationToken);

            // Assert 2: the process has actually terminated.
            Assert.True(restoreProcess.Process.HasExited);

            // Act 3: normal admission must recover the interrupted operation first.
            await using IAsyncDisposable sharedAdmissionLease =
                await fixture.Services
                    .GetRequiredService<IVaultActiveUseAdmissionService>()
                    .AcquireAsync(cancellationToken)
                    .WaitAsync(
                        RecoveryTimeout,
                        cancellationToken);

            // Assert 3: admission returned only after startup recovery completed.
            // The exact previous document inventory below distinguishes rollback
            // from accepting the requested backup as the authoritative vault.

            Guid[] restoredDocumentIds =
                await fixture.ReadCanonicalDocumentIdsAsync(
                    cancellationToken);

            Assert.Equal(
                expectedPreviousDocumentIds,
                restoredDocumentIds);

            Assert.Contains(
                originalDocumentId,
                restoredDocumentIds);

            Assert.Contains(
                laterDocumentId,
                restoredDocumentIds);

            // Both previous encrypted artifacts must be restored to canonical paths.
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

            // Candidate-format artifact names must not remain in the canonical directory.
            Assert.False(
                File.Exists(
                    GetCandidateDocumentArtifactPath(
                        fixture.DataPaths,
                        originalDocumentId)));

            Assert.False(
                File.Exists(
                    GetCandidateDocumentArtifactPath(
                        fixture.DataPaths,
                        laterDocumentId)));

            // Normal shared admission must continue to exclude exclusive maintenance.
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
        finally
        {
            if (restoreProcess is not null)
            {
                await TerminateProcessAsync(
                    restoreProcess);

                restoreProcess.Dispose();
            }
        }
    }

    /// <summary>
    /// Verifies that a fresh operating-system process performs production
    /// startup rollback before it receives shared active-vault admission
    /// after the restore-owning process terminates following database promotion.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenRestoreProcessTerminatesAfterDatabasePromotion_FreshProcessRecoversBeforeSharedAdmission()
    {
        // Arrange
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var fixture =
            new RestoreProcessTestFixture();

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
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Equal(
            new[] { originalDocumentId, laterDocumentId }.OrderBy(id => id),
            expectedPreviousDocumentIds);

        ProcessHostClient? restoreProcess = null;
        ProcessHostClient? recoveryProcess = null;

        try
        {
            // Act 1: restore in a separate process. READY is emitted only
            // after the canonical database has been atomically promoted and
            // before the DatabasePromoted journal phase is published.
            restoreProcess =
                StartRestoreProcessAtCheckpoint(
                    fixture.RootDirectory,
                    requestedBackup.BackupDirectoryPath,
                    requestedBackup.BackupId,
                    "DatabasePromotionCompletedBeforeJournalAdvance");

            await restoreProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(restoreProcess.Process.HasExited);

            // The restore child must still own exclusive whole-vault maintenance.
            IAsyncDisposable? unexpectedExclusiveLease =
                await fixture.Services
                    .GetRequiredService<IVaultMaintenanceCoordinator>()
                    .TryAcquireExclusiveAsync(cancellationToken);

            if (unexpectedExclusiveLease is not null)
            {
                await unexpectedExclusiveLease.DisposeAsync();
            }

            Assert.Null(unexpectedExclusiveLease);

            // Act 2: terminate the restore-owning process without allowing
            // managed rollback or lease-disposal code to execute.
            restoreProcess.Process.Kill(
                entireProcessTree: true);

            await restoreProcess.Process.WaitForExitAsync(
                    cancellationToken)
                .WaitAsync(
                    ProcessCleanupTimeout,
                    cancellationToken);

            Assert.True(restoreProcess.Process.HasExited);

            // Act 3: start a distinct process and request normal production
            // startup admission. Its READY signal is emitted only after
            // IVaultActiveUseAdmissionService.AcquireAsync has returned.
            recoveryProcess =
                StartStartupRecoveryProcess(
                    fixture.RootDirectory);

            await recoveryProcess.WaitForReadyAsync(
                RecoveryTimeout,
                cancellationToken);

            Assert.False(recoveryProcess.Process.HasExited);

            // Assert 1: the fresh process recovered the entire previous
            // document inventory before returning shared admission.
            Guid[] restoredDocumentIds =
                await fixture.ReadCanonicalDocumentIdsAsync(
                    cancellationToken);

            Assert.Equal(
                expectedPreviousDocumentIds,
                restoredDocumentIds);

            Assert.Contains(
                originalDocumentId,
                restoredDocumentIds);

            Assert.Contains(
                laterDocumentId,
                restoredDocumentIds);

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

            Assert.False(
                File.Exists(
                    GetCandidateDocumentArtifactPath(
                        fixture.DataPaths,
                        originalDocumentId)));

            Assert.False(
                File.Exists(
                    GetCandidateDocumentArtifactPath(
                        fixture.DataPaths,
                        laterDocumentId)));

            // Assert 2: the recovery process continues to hold shared
            // admission, so exclusive maintenance cannot be acquired.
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
        finally
        {
            if (recoveryProcess is not null)
            {
                await TerminateProcessAsync(
                    recoveryProcess);

                recoveryProcess.Dispose();
            }

            if (restoreProcess is not null)
            {
                await TerminateProcessAsync(
                    restoreProcess);

                restoreProcess.Dispose();
            }
        }
    }
    /// <summary>
    /// Verifies that terminal cleanup resumes in a fresh process after the
    /// restore-owning process terminates at plan publication or after a deletion.
    /// </summary>
    [Theory]
    [InlineData("TerminalCleanupPlanPublished")]
    [InlineData("CleanupEntryDeleted")]
    public async Task AcquireAsync_WhenRestoreProcessTerminatesDuringTerminalCleanup_FreshProcessCompletesCleanupBeforeSharedAdmission(
        string checkpointKind)
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var fixture =
            new RestoreProcessTestFixture();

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

        ProcessHostClient? interruptedProcess = null;
        ProcessHostClient? recoveryProcess = null;

        try
        {
            interruptedProcess =
                StartRestoreProcessAtCheckpoint(
                    fixture.RootDirectory,
                    requestedBackup.BackupDirectoryPath,
                    requestedBackup.BackupId,
                    checkpointKind);

            await interruptedProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(interruptedProcess.Process.HasExited);

            VaultRestoreJournalStore journalStore =
                fixture.Services.GetRequiredService<VaultRestoreJournalStore>();

            VaultRestoreJournal terminalJournal =
                await journalStore.ReadAsync(cancellationToken)
                ?? throw new InvalidOperationException(
                    "The restore process reached terminal cleanup without a persisted journal.");

            Assert.Equal(
                VaultRestoreJournalPhase.Committed,
                terminalJournal.Phase);

            VaultRestoreTerminalCleanupPlan terminalPlan =
                await journalStore.ReadTerminalCleanupPlanAsync(
                    terminalJournal,
                    cancellationToken)
                ?? throw new InvalidOperationException(
                    "The terminal cleanup checkpoint was reached without a persisted cleanup plan.");

            Assert.NotEmpty(terminalPlan.Entries);

            var pathResolver =
                new VaultRestoreOperationPathResolver(
                    new CanonicalVaultDirectoryResolver(
                        fixture.DataPaths));

            VaultRestoreOperationPaths operationPaths =
                pathResolver.Resolve(terminalJournal);

            if (string.Equals(
                    checkpointKind,
                    "CleanupEntryDeleted",
                    StringComparison.Ordinal))
            {
                Assert.Contains(
                    terminalPlan.Entries,
                    entry => !IsTerminalCleanupEntryPresent(
                        entry,
                        operationPaths));
            }
            else
            {
                Assert.All(
                    terminalPlan.Entries,
                    entry => Assert.True(
                        IsTerminalCleanupEntryPresent(
                            entry,
                            operationPaths)));
            }

            // Kill the restore-owning process while it is paused inside
            // the production terminal cleanup executor.
            await TerminateProcessAsync(interruptedProcess);
            interruptedProcess.Dispose();
            interruptedProcess = null;

            // A distinct process must finish cleanup before receiving admission.
            recoveryProcess =
                StartStartupRecoveryProcess(
                    fixture.RootDirectory);

            await recoveryProcess.WaitForReadyAsync(
                RecoveryTimeout,
                cancellationToken);

            Assert.False(recoveryProcess.Process.HasExited);

            // The committed backup state is authoritative after restart.
            Guid[] restoredDocumentIds =
                await fixture.ReadCanonicalDocumentIdsAsync(
                    cancellationToken);

            Assert.Equal(
                new[] { originalDocumentId },
                restoredDocumentIds);

            Assert.True(
                File.Exists(
                    GetCanonicalDocumentArtifactPath(
                        fixture.DataPaths,
                        originalDocumentId)));

            Assert.False(
                File.Exists(
                    GetCanonicalDocumentArtifactPath(
                        fixture.DataPaths,
                        laterDocumentId)));

            // Terminal journal and cleanup plan must both be retired.
            Assert.Null(
                await journalStore.ReadAsync(
                    cancellationToken));

            string journalDirectory =
                Path.Combine(
                    fixture.DataPaths.SecurityDirectory,
                    "Coordination",
                    "VaultRestore");

            AssertDirectoryEmptyOrMissing(journalDirectory);
            AssertDirectoryEmptyOrMissing(operationPaths.RestoreStagingRoot);
            AssertDirectoryEmptyOrMissing(operationPaths.RollbackBackupRoot);

            // The recovery process has completed startup admission and
            // continues to hold shared ownership.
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
        finally
        {
            if (recoveryProcess is not null)
            {
                await TerminateProcessAsync(recoveryProcess);
                recoveryProcess.Dispose();
            }

            if (interruptedProcess is not null)
            {
                await TerminateProcessAsync(interruptedProcess);
                interruptedProcess.Dispose();
            }
        }
    }
    /// <summary>
    /// Verifies that a startup process observing completed concurrent recovery
    /// obtains shared admission while the recovery winner remains active.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenConcurrentStartupRecoveryCompletes_ContendingProcessObtainsSharedAdmissionWhileWinnerRemainsActive()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var fixture =
            new RestoreProcessTestFixture();

        Guid originalDocumentId =
            await fixture.ImportDocumentAsync(
                OriginalDocumentFileName,
                OriginalDocumentContent,
                cancellationToken);

        (VaultRestorePreparationIntent seededIntent, VaultRestoreOperationPaths seededPaths) =
            await fixture.SeedInterruptedPreparationAsync(
                cancellationToken);

        var journalStore =
            new VaultRestoreJournalStore(
                new CanonicalVaultDirectoryResolver(
                    fixture.DataPaths));

        Assert.Null(
            await journalStore.ReadAsync(cancellationToken));

        Assert.Equal(
            seededIntent,
            await journalStore.ReadPreparationIntentAsync(
                cancellationToken));

        ProcessHostClient? contenderProcess = null;
        ProcessHostClient? recoveryWinnerProcess = null;

        try
        {
            // Pause the contender after it detects the interrupted preparation
            // and releases its initial shared lease, but before exclusive recovery.
            contenderProcess =
                StartStartupRecoveryProcessAtCheckpoint(
                    fixture.RootDirectory,
                    "StartupRecoveryDetectedBeforeExclusiveAcquisition");

            await contenderProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(contenderProcess.Process.HasExited);

            Assert.Equal(
                seededIntent,
                await journalStore.ReadPreparationIntentAsync(
                    cancellationToken));

            // The winner performs production recovery, then retains shared
            // admission while waiting for an explicit parent-process release.
            recoveryWinnerProcess =
                StartStartupRecoveryProcess(
                    fixture.RootDirectory);

            await recoveryWinnerProcess.WaitForReadyAsync(
                RecoveryTimeout,
                cancellationToken);

            Assert.False(recoveryWinnerProcess.Process.HasExited);

            Assert.Null(
                await journalStore.ReadAsync(cancellationToken));

            Assert.Null(
                await journalStore.ReadPreparationIntentAsync(
                    cancellationToken));

            Assert.False(
                Directory.Exists(
                    seededPaths.RequestedCandidateDirectory));

            Assert.False(
                Directory.Exists(
                    seededPaths.PreviousCandidateDirectory));

            Assert.False(
                Directory.Exists(
                    seededPaths.RollbackBackupDestinationDirectory));

            AssertDirectoryEmptyOrMissing(
                seededPaths.RestoreStagingRoot);

            AssertDirectoryEmptyOrMissing(
                seededPaths.RollbackBackupRoot);

            // Release the contender. It must inspect the clean durable state
            // under a new shared lease rather than retrying exclusive ownership
            // indefinitely while the winner retains its shared admission.
            await contenderProcess.RequestReleaseAsync();

            await contenderProcess.WaitForAdditionalReadyAsync(
                RecoveryTimeout,
                cancellationToken);

            Assert.False(contenderProcess.Process.HasExited);
            Assert.False(recoveryWinnerProcess.Process.HasExited);

            // Both processes must have reached normal admission without
            // changing the previously authoritative canonical document inventory.
            Assert.Equal(
                new[] { originalDocumentId },
                await fixture.ReadCanonicalDocumentIdsAsync(
                    cancellationToken));

            Assert.Null(
                await journalStore.ReadAsync(cancellationToken));

            Assert.Null(
                await journalStore.ReadPreparationIntentAsync(
                    cancellationToken));

            // Exclusive maintenance must remain unavailable while both
            // independent startup processes retain shared admission.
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
        finally
        {
            if (recoveryWinnerProcess is not null)
            {
                await TerminateProcessAsync(recoveryWinnerProcess);
                recoveryWinnerProcess.Dispose();
            }

            if (contenderProcess is not null)
            {
                await TerminateProcessAsync(contenderProcess);
                contenderProcess.Dispose();
            }
        }
    }
    /// <summary>
    /// Verifies that interrupted preparation cleanup resumes in a fresh process
    /// after plan publication or after an individual planned entry is deleted.
    /// </summary>
    [Theory]
    [InlineData("PreparationCleanupPlanPublished")]
    [InlineData("CleanupEntryDeleted")]
    public async Task AcquireAsync_WhenPreparationCleanupProcessTerminates_FreshProcessResumesBeforeSharedAdmission(
        string checkpointKind)
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var fixture =
            new RestoreProcessTestFixture();

        Guid originalDocumentId =
            await fixture.ImportDocumentAsync(
                OriginalDocumentFileName,
                OriginalDocumentContent,
                cancellationToken);

        (VaultRestorePreparationIntent seededIntent, VaultRestoreOperationPaths seededPaths) =
            await fixture.SeedInterruptedPreparationAsync(
                cancellationToken);

        var directoryResolver =
            new CanonicalVaultDirectoryResolver(
                fixture.DataPaths);

        var journalStore =
            new VaultRestoreJournalStore(
                directoryResolver);

        Assert.Null(
            await journalStore.ReadAsync(
                cancellationToken));

        Assert.Equal(
            seededIntent,
            await journalStore.ReadPreparationIntentAsync(
                cancellationToken));

        ProcessHostClient? interruptedProcess = null;
        ProcessHostClient? recoveryProcess = null;

        try
        {
            interruptedProcess =
                StartStartupRecoveryProcessAtCheckpoint(
                    fixture.RootDirectory,
                    checkpointKind);

            await interruptedProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(interruptedProcess.Process.HasExited);

            VaultRestorePreparationCleanupPlan cleanupPlan =
                await journalStore.ReadPreparationCleanupPlanAsync(
                    seededIntent,
                    cancellationToken)
                ?? throw new InvalidOperationException(
                    "The preparation cleanup checkpoint was reached without a persisted cleanup plan.");

            Assert.NotEmpty(cleanupPlan.Entries);

            if (string.Equals(
                    checkpointKind,
                    "CleanupEntryDeleted",
                    StringComparison.Ordinal))
            {
                Assert.Contains(
                    cleanupPlan.Entries,
                    entry => !IsPreparationCleanupEntryPresent(
                        entry,
                        seededPaths));
            }
            else
            {
                Assert.All(
                    cleanupPlan.Entries,
                    entry => Assert.True(
                        IsPreparationCleanupEntryPresent(
                            entry,
                            seededPaths)));
            }

            // Kill the startup-recovery process at the selected boundary.
            await TerminateProcessAsync(interruptedProcess);
            interruptedProcess.Dispose();
            interruptedProcess = null;

            // A new process must reuse the durable plan, skip entries already
            // removed, finish cleanup and only then return shared admission.
            recoveryProcess =
                StartStartupRecoveryProcess(
                    fixture.RootDirectory);

            await recoveryProcess.WaitForReadyAsync(
                RecoveryTimeout,
                cancellationToken);

            Assert.False(recoveryProcess.Process.HasExited);

            Assert.Null(
                await journalStore.ReadAsync(
                    cancellationToken));

            Assert.Null(
                await journalStore.ReadPreparationIntentAsync(
                    cancellationToken));

            string journalDirectory =
                Path.Combine(
                    fixture.DataPaths.SecurityDirectory,
                    "Coordination",
                    "VaultRestore");

            AssertDirectoryEmptyOrMissing(journalDirectory);

            Assert.False(
                Directory.Exists(
                    seededPaths.RequestedCandidateDirectory));

            Assert.False(
                Directory.Exists(
                    seededPaths.PreviousCandidateDirectory));

            Assert.False(
                Directory.Exists(
                    seededPaths.RollbackBackupDestinationDirectory));

            AssertDirectoryEmptyOrMissing(
                seededPaths.RestoreStagingRoot);

            AssertDirectoryEmptyOrMissing(
                seededPaths.RollbackBackupRoot);

            // Preparation recovery must not change canonical vault content.
            Guid[] canonicalDocumentIds =
                await fixture.ReadCanonicalDocumentIdsAsync(
                    cancellationToken);

            Assert.Equal(
                new[] { originalDocumentId },
                canonicalDocumentIds);

            Assert.True(
                File.Exists(
                    GetCanonicalDocumentArtifactPath(
                        fixture.DataPaths,
                        originalDocumentId)));

            // The successful READY signal means shared admission was returned.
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
        finally
        {
            if (recoveryProcess is not null)
            {
                await TerminateProcessAsync(recoveryProcess);
                recoveryProcess.Dispose();
            }

            if (interruptedProcess is not null)
            {
                await TerminateProcessAsync(interruptedProcess);
                interruptedProcess.Dispose();
            }
        }
    }
    /// <summary>
    /// Verifies that startup recovery safely removes the exclusively created
    /// temporary ownership marker after the restore process is terminated
    /// before the marker is written or atomically published.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenRestoreProcessTerminatesAfterTemporaryOwnershipFileCreation_FreshProcessCleansCandidateBeforeSharedAdmission()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var fixture =
            new RestoreProcessTestFixture();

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

        Guid[] expectedDocumentIds =
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Equal(
            new[] { originalDocumentId, laterDocumentId }.OrderBy(id => id),
            expectedDocumentIds);

        CanonicalVaultFingerprintSnapshot expectedCanonicalArtifacts =
            await CaptureCanonicalVaultFingerprintSnapshotAsync(
                fixture,
                expectedDocumentIds,
                cancellationToken);

        VaultRestoreJournalStore journalStore =
            fixture.Services.GetRequiredService<VaultRestoreJournalStore>();

        ProcessHostClient? interruptedProcess = null;
        ProcessHostClient? recoveryProcess = null;

        try
        {
            interruptedProcess =
                StartRestoreProcessAtCheckpoint(
                    fixture.RootDirectory,
                    requestedBackup.BackupDirectoryPath,
                    requestedBackup.BackupId,
                    "CandidateOwnershipTemporaryFileCreated");

            await interruptedProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(interruptedProcess.Process.HasExited);

            VaultRestorePreparationIntent interruptedIntent =
                await journalStore.ReadPreparationIntentAsync(
                    cancellationToken)
                ?? throw new InvalidOperationException(
                    "The candidate-ownership checkpoint was reached without a durable preparation intent.");

            // The preparation intent is authoritative at this boundary;
            // the Prepared restore journal has not yet been published.
            Assert.Null(
                await journalStore.ReadAsync(
                    cancellationToken));

            var pathResolver =
                new VaultRestoreOperationPathResolver(
                    new CanonicalVaultDirectoryResolver(
                        fixture.DataPaths));

            VaultRestoreOperationPaths operationPaths =
                pathResolver.Resolve(interruptedIntent);

            string temporaryOwnershipRecordPath =
                Path.Combine(
                    operationPaths.RequestedCandidateDirectory,
                    VaultRestoreCandidateStagingOwnershipRecord.TemporaryOwnershipFileName);

            string finalOwnershipRecordPath =
                Path.Combine(
                    operationPaths.RequestedCandidateDirectory,
                    VaultRestoreCandidateStagingOwnershipRecord.OwnershipFileName);

            Assert.True(
                Directory.Exists(
                    operationPaths.RequestedCandidateDirectory));

            // Terminate the process while its exclusive temporary-file handle
            // is still open. This prevents managed cleanup from running.
            await TerminateProcessAsync(interruptedProcess);
            interruptedProcess.Dispose();
            interruptedProcess = null;

            // The checkpoint is reached immediately after CreateNew and before
            // the first write, so the surviving marker must be empty.
            Assert.True(File.Exists(temporaryOwnershipRecordPath));

            Assert.Equal(
                0L,
                new FileInfo(temporaryOwnershipRecordPath).Length);

            Assert.False(File.Exists(finalOwnershipRecordPath));

            string[] candidateRootEntries =
                [.. Directory.EnumerateFileSystemEntries(
                        operationPaths.RequestedCandidateDirectory)
                    .Select(entry => Path.GetFileName(entry)!)
                    .OrderBy(name => name, StringComparer.Ordinal)];

            Assert.Equal(
                new[]
                {
                    VaultRestoreCandidateStagingOwnershipRecord.TemporaryOwnershipFileName
                },
                candidateRootEntries);

            // A separate production startup process must recover the durable
            // preparation intent, validate the exact temporary-marker-only
            // state, remove it, and only then acquire shared admission.
            recoveryProcess =
                StartStartupRecoveryProcess(
                    fixture.RootDirectory);

            await recoveryProcess.WaitForReadyAsync(
                RecoveryTimeout,
                cancellationToken);

            Assert.False(recoveryProcess.Process.HasExited);

            Assert.Null(
                await journalStore.ReadAsync(
                    cancellationToken));

            Assert.Null(
                await journalStore.ReadPreparationIntentAsync(
                    cancellationToken));

            Assert.False(
                Directory.Exists(
                    operationPaths.RequestedCandidateDirectory));

            AssertDirectoryEmptyOrMissing(
                operationPaths.RestoreStagingRoot);

            AssertDirectoryEmptyOrMissing(
                operationPaths.RollbackBackupRoot);

            string journalDirectory =
                Path.Combine(
                    fixture.DataPaths.SecurityDirectory,
                    "Coordination",
                    "VaultRestore");

            AssertDirectoryEmptyOrMissing(journalDirectory);

            // The restore interruption occurred before candidate publication.
            // The canonical database, protected keys and encrypted documents
            // must therefore remain byte-for-byte unchanged.
            Guid[] recoveredDocumentIds =
                await fixture.ReadCanonicalDocumentIdsAsync(
                    cancellationToken);

            Assert.Equal(
                expectedDocumentIds.OrderBy(id => id),
                recoveredDocumentIds.OrderBy(id => id));

            string recoveredDatabaseSha256 =
                await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                    fixture.DataPaths.DatabasePath,
                    cancellationToken);

            Assert.Equal(
                expectedCanonicalArtifacts.DatabaseSha256,
                recoveredDatabaseSha256);

            await AssertCanonicalProtectedKeysAndDocumentsMatchAsync(
                fixture,
                expectedCanonicalArtifacts,
                expectedDocumentIds,
                cancellationToken);

            // The requested backup is external to the candidate-cleanup scope.
            Assert.True(
                Directory.Exists(
                    requestedBackup.BackupDirectoryPath));

            // READY means startup recovery returned shared admission. A new
            // exclusive whole-vault operation must remain blocked while this
            // process continues to hold that admission lease.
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
        finally
        {
            if (recoveryProcess is not null)
            {
                await TerminateProcessAsync(recoveryProcess);
                recoveryProcess.Dispose();
            }

            if (interruptedProcess is not null)
            {
                await TerminateProcessAsync(interruptedProcess);
                interruptedProcess.Dispose();
            }
        }
    }
    /// <summary>
    /// Verifies that startup recovery restores the previous vault after the
    /// restore-owning process terminates at an individual promotion boundary.
    /// </summary>
    [Theory]
    [InlineData("PreviousDocumentsMovedBeforeJournalAdvance")]
    [InlineData("RequestedDocumentsInstalledBeforeJournalAdvance")]
    [InlineData("DocumentEncryptionKeyPromotedBeforeJournalAdvance")]
    [InlineData("DatabaseEncryptionKeyPromotedBeforeJournalAdvance")]
    public Task AcquireAsync_WhenRestoreProcessTerminatesAtPromotionBoundary_FreshProcessRestoresPreviousVaultBeforeSharedAdmission(
        string checkpointKind)
    {
        return AssertInterruptedRestoreRecoversPreviousVaultAsync(
            checkpointKind,
            forcePostPromotionVerificationFailure: false);
    }

    /// <summary>
    /// Verifies that startup recovery resumes production rollback after the
    /// restore-owning process terminates at an individual rollback boundary.
    /// </summary>
    [Theory]
    [InlineData("DatabaseRollbackCompletedBeforeJournalAdvance")]
    [InlineData("DocumentEncryptionKeyRestoredBeforeJournalAdvance")]
    [InlineData("DatabaseEncryptionKeyRestoredBeforeJournalAdvance")]
    [InlineData("UncommittedDocumentsPreservedBeforeJournalAdvance")]
    [InlineData("PreviousDocumentsRestoredBeforeJournalAdvance")]
    public Task AcquireAsync_WhenRestoreProcessTerminatesDuringRollback_FreshProcessCompletesRollbackBeforeSharedAdmission(
        string checkpointKind)
    {
        return AssertInterruptedRestoreRecoversPreviousVaultAsync(
            checkpointKind,
            forcePostPromotionVerificationFailure: true);
    }

    /// <summary>
    /// Terminates the restore-owning process immediately after each durable
    /// promotion, verification, commit, rollback and rollback-verification
    /// journal phase has been published.
    /// </summary>
    [Theory]
    [InlineData(false, "Prepared")]
    [InlineData(false, "PromotionStarted")]
    [InlineData(false, "DatabasePromotionStarted")]
    [InlineData(false, "DatabasePromoted")]
    [InlineData(false, "DocumentsPromotionStarted")]
    [InlineData(false, "PreviousDocumentsPreserved")]
    [InlineData(false, "DocumentsPromoted")]
    [InlineData(false, "DocumentKeyPromotionStarted")]
    [InlineData(false, "DocumentKeyPromoted")]
    [InlineData(false, "DatabaseKeyPromotionStarted")]
    [InlineData(false, "DatabaseKeyPromoted")]
    [InlineData(false, "PostPromotionVerificationStarted")]
    [InlineData(false, "PostPromotionVerified")]
    [InlineData(false, "Committed")]
    [InlineData(true, "RollbackStarted")]
    [InlineData(true, "DatabaseRollbackStarted")]
    [InlineData(true, "DatabaseRolledBack")]
    [InlineData(true, "DocumentsRollbackStarted")]
    [InlineData(true, "UncommittedDocumentsPreserved")]
    [InlineData(true, "DocumentsRolledBack")]
    [InlineData(true, "DocumentKeyRollbackStarted")]
    [InlineData(true, "DocumentKeyRolledBack")]
    [InlineData(true, "DatabaseKeyRollbackStarted")]
    [InlineData(true, "DatabaseKeyRolledBack")]
    [InlineData(true, "RollbackVerificationStarted")]
    [InlineData(true, "RollbackVerified")]
    [InlineData(true, "RolledBack")]
    public Task AcquireAsync_WhenRestoreProcessTerminatesAfterJournalPhasePublication_FreshProcessReconcilesAuthorityBeforeSharedAdmission(
        bool forcePostPromotionVerificationFailure,
        string journalPhase)
    {
        return AssertInterruptedRestoreRecoversPreviousVaultAsync(
            "JournalPhasePublished",
            forcePostPromotionVerificationFailure,
            targetJournalPhase: journalPhase);
    }

    /// <summary>
    /// Verifies that a process interruption after RecoveryRequired publication
    /// causes a fresh startup process to retry rollback before granting admission.
    /// </summary>
    [Fact]
    public async Task AcquireAsync_WhenRestoreProcessTerminatesAfterRecoveryRequiredPublication_FreshProcessRetriesRollbackBeforeGrantingAdmission()
    {
        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var fixture =
            new RestoreProcessTestFixture();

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
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Equal(
            new[] { originalDocumentId, laterDocumentId }.OrderBy(id => id),
            expectedPreviousDocumentIds);

        ProcessHostClient? interruptedProcess = null;
        ProcessHostClient? freshStartupProcess = null;

        try
        {
            interruptedProcess =
                StartRestoreProcessAtRollbackCheckpoint(
                    fixture.RootDirectory,
                    requestedBackup.BackupDirectoryPath,
                    requestedBackup.BackupId,
                    "JournalPhasePublished",
                    targetJournalPhase: "RecoveryRequired",
                    failCheckpointKind: "DatabaseRollbackCompletedBeforeJournalAdvance");

            await interruptedProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(interruptedProcess.Process.HasExited);

            VaultRestoreJournalStore journalStore =
                fixture.Services.GetRequiredService<VaultRestoreJournalStore>();

            VaultRestoreJournal interruptedJournal =
                await journalStore.ReadAsync(cancellationToken)
                ?? throw new InvalidOperationException(
                    "The process reached RecoveryRequired without a durable journal.");

            Assert.Equal(
                VaultRestoreJournalPhase.RecoveryRequired,
                interruptedJournal.Phase);

            // Terminate the process after RecoveryRequired is durable.
            await TerminateProcessAsync(interruptedProcess);
            interruptedProcess.Dispose();
            interruptedProcess = null;

            // RecoveryRequired is a durable nonterminal state. A fresh
            // process must retry rollback under exclusive maintenance and
            // withhold shared admission until rollback and terminal cleanup
            // have completed.
            freshStartupProcess =
                StartStartupRecoveryProcess(
                    fixture.RootDirectory);

            // READY is emitted only after production startup recovery has
            // completed and returned the shared active-use admission lease.
            await freshStartupProcess.WaitForReadyAsync(
                RecoveryTimeout,
                cancellationToken);

            Assert.False(freshStartupProcess.Process.HasExited);

            // The retry must have reached RolledBack, completed operation-owned
            // terminal cleanup and retired the terminal journal before admission.
            VaultRestoreJournal? recoveredJournal =
                await journalStore.ReadAsync(cancellationToken);

            Assert.Null(recoveredJournal);

            // The previous authoritative document inventory must be restored.
            Guid[] recoveredDocumentIds =
                await fixture.ReadCanonicalDocumentIdsAsync(
                    cancellationToken);

            Assert.Equal(
                new[] { originalDocumentId, laterDocumentId }.OrderBy(id => id),
                recoveredDocumentIds);

            // Both previous encrypted document artifacts must be canonical.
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

            // Candidate-format document artifacts must not remain canonical.
            Assert.False(
                File.Exists(
                    GetCandidateDocumentArtifactPath(
                        fixture.DataPaths,
                        originalDocumentId)));

            Assert.False(
                File.Exists(
                    GetCandidateDocumentArtifactPath(
                        fixture.DataPaths,
                        laterDocumentId)));
        }
        finally
        {
            if (freshStartupProcess is not null)
            {
                await TerminateProcessAsync(freshStartupProcess);
                freshStartupProcess.Dispose();
            }

            if (interruptedProcess is not null)
            {
                await TerminateProcessAsync(interruptedProcess);
                interruptedProcess.Dispose();
            }
        }
    }
    /// <summary>
    /// Runs a process-interruption scenario and verifies that a fresh production
    /// startup-recovery process restores the previous candidate before admission.
    /// </summary>
    /// <param name="checkpointKind">The exact typed restore checkpoint.</param>
    /// <param name="forcePostPromotionVerificationFailure">
    /// Whether the process host must inject a failure to enter production rollback.
    /// </param>
    private static async Task AssertInterruptedRestoreRecoversPreviousVaultAsync(
        string checkpointKind,
        bool forcePostPromotionVerificationFailure,
        string? targetJournalPhase = null,
        string? failCheckpointKind = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkpointKind);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        await using var fixture =
            new RestoreProcessTestFixture();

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
            await fixture.ReadCanonicalDocumentIdsAsync(
                cancellationToken);

        Assert.Equal(
            new[] { originalDocumentId, laterDocumentId }.OrderBy(id => id),
            expectedPreviousDocumentIds);

        CanonicalVaultFingerprintSnapshot expectedPreviousArtifacts =
            await CaptureCanonicalVaultFingerprintSnapshotAsync(
                fixture,
                expectedPreviousDocumentIds,
                cancellationToken);

        ProcessHostClient? interruptedProcess = null;
        ProcessHostClient? recoveryProcess = null;

        try
        {
            interruptedProcess =
                forcePostPromotionVerificationFailure
                    ? StartRestoreProcessAtRollbackCheckpoint(
                        fixture.RootDirectory,
                        requestedBackup.BackupDirectoryPath,
                        requestedBackup.BackupId,
                        checkpointKind,
                        targetJournalPhase,
                        failCheckpointKind)
                    : StartRestoreProcessAtCheckpoint(
                        fixture.RootDirectory,
                        requestedBackup.BackupDirectoryPath,
                        requestedBackup.BackupId,
                        checkpointKind,
                        targetJournalPhase,
                        failCheckpointKind);

            await interruptedProcess.WaitForReadyAsync(
                ProcessReadinessTimeout,
                cancellationToken);

            Assert.False(interruptedProcess.Process.HasExited);

            VaultRestoreJournalStore journalStore =
                fixture.Services.GetRequiredService<VaultRestoreJournalStore>();

            VaultRestoreJournal interruptedJournal =
                await journalStore.ReadAsync(cancellationToken)
                ?? throw new InvalidOperationException(
                    "The selected restore checkpoint was reached without a persisted journal.");

            // The pre-restore canonical fingerprint is recorded separately from
            // the post-staging previous-candidate fingerprint. Staging may apply
            // migrations or backfills, so the latter is the expected final DB hash.
            Assert.Equal(
                expectedPreviousArtifacts.DatabaseSha256,
                interruptedJournal.CanonicalDatabaseSha256);

            if (!string.IsNullOrWhiteSpace(targetJournalPhase))
            {
                VaultRestoreJournalPhase expectedInterruptedPhase =
                    Enum.Parse<VaultRestoreJournalPhase>(
                        targetJournalPhase,
                        ignoreCase: false);

                Assert.Equal(
                    expectedInterruptedPhase,
                    interruptedJournal.Phase);
            }
            else
            {
                Assert.NotEqual(
                    VaultRestoreJournalPhase.Committed,
                    interruptedJournal.Phase);

                Assert.NotEqual(
                    VaultRestoreJournalPhase.RolledBack,
                    interruptedJournal.Phase);
            }

            var pathResolver =
                new VaultRestoreOperationPathResolver(
                    new CanonicalVaultDirectoryResolver(
                        fixture.DataPaths));

            VaultRestoreOperationPaths operationPaths =
                pathResolver.Resolve(interruptedJournal);

            // The interrupted child must still own exclusive whole-vault maintenance.
            IAsyncDisposable? unexpectedExclusiveLease =
                await fixture.Services
                    .GetRequiredService<IVaultMaintenanceCoordinator>()
                    .TryAcquireExclusiveAsync(cancellationToken);

            if (unexpectedExclusiveLease is not null)
            {
                await unexpectedExclusiveLease.DisposeAsync();
            }

            Assert.Null(unexpectedExclusiveLease);

            // Terminate the process without permitting managed rollback or
            // maintenance-lease disposal to complete.
            await TerminateProcessAsync(interruptedProcess);
            interruptedProcess.Dispose();
            interruptedProcess = null;

            // A distinct process must finish startup recovery before receiving
            // normal shared active-vault admission.
            recoveryProcess =
                StartStartupRecoveryProcess(
                    fixture.RootDirectory);

            await recoveryProcess.WaitForReadyAsync(
                RecoveryTimeout,
                cancellationToken);

            Assert.False(recoveryProcess.Process.HasExited);

            bool committedAuthority =
                string.Equals(
                    targetJournalPhase,
                    nameof(VaultRestoreJournalPhase.Committed),
                    StringComparison.Ordinal);

            Guid[] expectedRecoveredDocumentIds =
                committedAuthority
                    ? [originalDocumentId]
                    : expectedPreviousDocumentIds;

            Guid[] restoredDocumentIds =
                await fixture.ReadCanonicalDocumentIdsAsync(
                    cancellationToken);

            Assert.Equal(
                expectedRecoveredDocumentIds,
                restoredDocumentIds);

            string restoredDatabaseSha256 =
                await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                    fixture.DataPaths.DatabasePath,
                    cancellationToken);

            string expectedDatabaseSha256 =
                committedAuthority
                    ? interruptedJournal.RequestedCandidateDatabaseSha256
                    : interruptedJournal.PreviousCandidateDatabaseSha256;

            Assert.Equal(
                expectedDatabaseSha256,
                restoredDatabaseSha256);

            if (committedAuthority)
            {
                // Committed is the durable authority decision. Fresh startup
                // resumes cleanup and must retain the restored candidate.
                Assert.True(
                    File.Exists(
                        GetCanonicalDocumentArtifactPath(
                            fixture.DataPaths,
                            originalDocumentId)));

                Assert.False(
                    File.Exists(
                        GetCanonicalDocumentArtifactPath(
                            fixture.DataPaths,
                            laterDocumentId)));

                Assert.True(
                    File.Exists(
                        Path.Combine(
                            fixture.DataPaths.SecurityDirectory,
                            "master.key")));

                Assert.True(
                    File.Exists(
                        Path.Combine(
                            fixture.DataPaths.SecurityDirectory,
                            "database.key")));
            }
            else
            {
                // Every non-committed promotion/rollback boundary must resolve
                // to the independently captured previous vault.
                await AssertCanonicalProtectedKeysAndDocumentsMatchAsync(
                    fixture,
                    expectedPreviousArtifacts,
                    expectedPreviousDocumentIds,
                    cancellationToken);
            }

            // Startup recovery must retire the terminal journal and all
            // operation-owned staging and rollback artifacts.
            Assert.Null(
                await journalStore.ReadAsync(
                    cancellationToken));

            string journalDirectory =
                Path.Combine(
                    fixture.DataPaths.SecurityDirectory,
                    "Coordination",
                    "VaultRestore");

            AssertDirectoryEmptyOrMissing(journalDirectory);
            AssertDirectoryEmptyOrMissing(operationPaths.RestoreStagingRoot);
            AssertDirectoryEmptyOrMissing(operationPaths.RollbackBackupRoot);

            // The recovery process still owns shared admission, preventing
            // another operation from acquiring exclusive maintenance.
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
        finally
        {
            if (recoveryProcess is not null)
            {
                await TerminateProcessAsync(recoveryProcess);
                recoveryProcess.Dispose();
            }

            if (interruptedProcess is not null)
            {
                await TerminateProcessAsync(interruptedProcess);
                interruptedProcess.Dispose();
            }
        }
    }

    /// <summary>
    /// Captures fingerprints for the canonical database, protected key files
    /// and encrypted document artifacts before an interrupted restore begins.
    /// </summary>
    /// <param name="fixture">The isolated production vault fixture.</param>
    /// <param name="documentIds">The complete expected previous document inventory.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>A snapshot containing hashes only, never key or document contents.</returns>
    private static async Task<CanonicalVaultFingerprintSnapshot>
        CaptureCanonicalVaultFingerprintSnapshotAsync(
            RestoreProcessTestFixture fixture,
            IReadOnlyCollection<Guid> documentIds,
            CancellationToken cancellationToken)
    {
        string databaseSha256 =
            await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                fixture.DataPaths.DatabasePath,
                cancellationToken);

        string documentKeySha256 =
            await ComputeFileSha256Async(
                Path.Combine(
                    fixture.DataPaths.SecurityDirectory,
                    "master.key"),
                cancellationToken);

        string databaseKeySha256 =
            await ComputeFileSha256Async(
                Path.Combine(
                    fixture.DataPaths.SecurityDirectory,
                    "database.key"),
                cancellationToken);

        var documentArtifactFingerprints =
            new Dictionary<Guid, string>();

        foreach (Guid documentId in documentIds)
        {
            documentArtifactFingerprints.Add(
                documentId,
                await ComputeFileSha256Async(
                    GetCanonicalDocumentArtifactPath(
                        fixture.DataPaths,
                        documentId),
                    cancellationToken));
        }

        return new CanonicalVaultFingerprintSnapshot(
            databaseSha256,
            documentKeySha256,
            databaseKeySha256,
            documentArtifactFingerprints);
    }

    /// <summary>
    /// Verifies that rollback restored the original protected key artifacts
    /// and encrypted document files byte-for-byte.
    /// </summary>
    /// <param name="fixture">The isolated production vault fixture.</param>
    /// <param name="expected">The captured pre-restore fingerprints.</param>
    /// <param name="documentIds">The expected previous document inventory.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    private static async Task AssertCanonicalProtectedKeysAndDocumentsMatchAsync(
        RestoreProcessTestFixture fixture,
        CanonicalVaultFingerprintSnapshot expected,
        Guid[] documentIds,
        CancellationToken cancellationToken)
    {
        string actualDocumentKeySha256 =
            await ComputeFileSha256Async(
                Path.Combine(
                    fixture.DataPaths.SecurityDirectory,
                    "master.key"),
                cancellationToken);

        string actualDatabaseKeySha256 =
            await ComputeFileSha256Async(
                Path.Combine(
                    fixture.DataPaths.SecurityDirectory,
                    "database.key"),
                cancellationToken);

        Assert.Equal(
            expected.DocumentEncryptionKeySha256,
            actualDocumentKeySha256);

        Assert.Equal(
            expected.DatabaseEncryptionKeySha256,
            actualDatabaseKeySha256);

        Assert.Equal(
            expected.DocumentArtifactSha256ById.Count,
            documentIds.Length);

        foreach (Guid documentId in documentIds)
        {
            string canonicalArtifactPath =
                GetCanonicalDocumentArtifactPath(
                    fixture.DataPaths,
                    documentId);

            string actualArtifactSha256 =
                await ComputeFileSha256Async(
                    canonicalArtifactPath,
                    cancellationToken);

            Assert.Equal(
                expected.DocumentArtifactSha256ById[documentId],
                actualArtifactSha256);

            Assert.False(
                File.Exists(
                    GetCandidateDocumentArtifactPath(
                        fixture.DataPaths,
                        documentId)));
        }
    }

    /// <summary>
    /// Computes a SHA-256 fingerprint for a regular file without retaining
    /// the file contents in a long-lived buffer.
    /// </summary>
    /// <param name="filePath">The canonical file path.</param>
    /// <param name="cancellationToken">The operation cancellation token.</param>
    /// <returns>The uppercase hexadecimal SHA-256 digest.</returns>
    private static async Task<string> ComputeFileSha256Async(
        string filePath,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        await using var stream =
            new FileStream(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read,
                bufferSize: 81920,
                options: FileOptions.Asynchronous |
                         FileOptions.SequentialScan);

        byte[] digest =
            await SHA256.HashDataAsync(
                stream,
                cancellationToken);

        return Convert.ToHexString(digest);
    }

    /// <summary>
    /// Starts production restore with a process-only post-promotion failure
    /// and pauses when the selected production rollback checkpoint is reached.
    /// </summary>
    /// <param name="vaultRoot">The isolated vault root.</param>
    /// <param name="backupDirectory">The requested backup directory.</param>
    /// <param name="requestedBackupId">The requested backup identity.</param>
    /// <param name="checkpointKind">The exact typed rollback checkpoint.</param>
    /// <returns>The started process-host client.</returns>
    private static ProcessHostClient StartRestoreProcessAtRollbackCheckpoint(
        string vaultRoot,
        string backupDirectory,
        Guid requestedBackupId,
        string checkpointKind,
        string? targetJournalPhase = null,
        string? failCheckpointKind = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkpointKind);

        return ProcessHostClient.StartInDirectory(
            ResolveProcessHostAssemblyPath(),
            vaultRoot,
            "restore-rollback-checkpoint-hold",
            vaultRoot,
            backupDirectory,
            requestedBackupId.ToString("D"),
            checkpointKind,
            targetJournalPhase ?? string.Empty,
            failCheckpointKind ?? string.Empty);
    }
    /// <summary>
    /// Starts the production restore workflow and pauses at the requested
    /// typed checkpoint using the process-host standard-stream protocol.
    /// </summary>
    /// <param name="vaultRoot">The isolated vault root.</param>
    /// <param name="backupDirectory">The validated requested backup directory.</param>
    /// <param name="requestedBackupId">The requested backup identity.</param>
    /// <param name="checkpointKind">The exact typed checkpoint enum name.</param>
    /// <returns>The started process-host client.</returns>
    private static ProcessHostClient StartRestoreProcessAtCheckpoint(
        string vaultRoot,
        string backupDirectory,
        Guid requestedBackupId,
        string checkpointKind,
        string? targetJournalPhase = null,
        string? failCheckpointKind = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkpointKind);

        return ProcessHostClient.StartInDirectory(
            ResolveProcessHostAssemblyPath(),
            vaultRoot,
            "restore-checkpoint-hold",
            vaultRoot,
            backupDirectory,
            requestedBackupId.ToString("D"),
            checkpointKind,
            targetJournalPhase ?? string.Empty,
            failCheckpointKind ?? string.Empty);
    }

    /// <summary>
    /// Starts a fresh process that performs production startup recovery and
    /// holds shared admission until the parent requests graceful release.
    /// </summary>
    /// <param name="vaultRoot">The isolated vault root.</param>
    /// <returns>The started process-host client.</returns>
    /// <summary>
    /// Starts production startup recovery and pauses at a selected cleanup checkpoint.
    /// </summary>
    private static ProcessHostClient StartStartupRecoveryProcessAtCheckpoint(
        string vaultRoot,
        string checkpointKind)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(checkpointKind);

        return ProcessHostClient.StartInDirectory(
            ResolveProcessHostAssemblyPath(),
            vaultRoot,
            "startup-recovery-checkpoint-hold",
            vaultRoot,
            checkpointKind);
    }

    private static ProcessHostClient StartStartupRecoveryProcess(
        string vaultRoot)
    {
        return ProcessHostClient.StartInDirectory(
            ResolveProcessHostAssemblyPath(),
            vaultRoot,
            "startup-recovery-hold",
            vaultRoot,
            "shared");
    }
    /// <summary>
    /// Starts the production restore process and pauses at post-promotion
    /// verification using the shared standard-stream protocol.
    /// </summary>
    private static ProcessHostClient StartRestoreProcess(
        string vaultRoot,
        string backupDirectory,
        Guid requestedBackupId)
    {
        return ProcessHostClient.StartInDirectory(
            ResolveProcessHostAssemblyPath(),
            vaultRoot,
            "restore-hold",
            vaultRoot,
            backupDirectory,
            requestedBackupId.ToString("D"));
    }

    /// <summary>
    /// Resolves the process-host assembly built for the integration-test configuration.
    /// </summary>
    private static string ResolveProcessHostAssemblyPath()
    {
        var outputDirectory =
            new DirectoryInfo(
                AppContext.BaseDirectory);

        string targetFramework =
            outputDirectory.Name;

        string configuration =
            outputDirectory.Parent?.Name
            ?? throw new DirectoryNotFoundException(
                "The integration-test configuration directory could not be determined.");

        DirectoryInfo testsDirectory =
            outputDirectory.Parent?.Parent?.Parent?.Parent
            ?? throw new DirectoryNotFoundException(
                "The integration-test repository directory could not be determined.");

        string hostAssemblyPath =
            Path.Combine(
                testsDirectory.FullName,
                "DeskVault.ActiveVaultProcessHost",
                "bin",
                configuration,
                targetFramework,
                "DeskVault.ActiveVaultProcessHost.dll");

        if (!File.Exists(hostAssemblyPath))
        {
            throw new FileNotFoundException(
                "The process host was not built as an integration-test dependency.",
                hostAssemblyPath);
        }

        return hostAssemblyPath;
    }



    /// <summary>
    /// Immediately terminates the restore process tree so cleanup cannot
    /// release the post-promotion pause and allow the interrupted restore to finish.
    /// </summary>
    private static async Task TerminateProcessAsync(
        ProcessHostClient processHostClient)
    {
        ArgumentNullException.ThrowIfNull(processHostClient);

        System.Diagnostics.Process process =
            processHostClient.Process;

        if (process.HasExited)
        {
            return;
        }

        try
        {
            process.Kill(
                entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // The child may have exited between the state check and Kill.
        }

        await process.WaitForExitAsync().WaitAsync(
            ProcessCleanupTimeout);
    }

    /// <summary>
    /// Resolves the canonical GUID D-format encrypted document artifact path.
    /// </summary>
    private static bool IsTerminalCleanupEntryPresent(
        VaultRestoreTerminalCleanupEntry entry,
        VaultRestoreOperationPaths paths)
    {
        string rootPath = entry.Root switch
        {
            VaultRestoreTerminalCleanupRoot.RestoreStagingRoot =>
                paths.RestoreStagingRoot,

            VaultRestoreTerminalCleanupRoot.RollbackBackupRoot =>
                paths.RollbackBackupRoot,

            _ => throw new InvalidOperationException(
                "The terminal cleanup plan contains an unsupported root.")
        };

        string fullPath = Path.Combine(
            rootPath,
            entry.RelativePath.Replace(
                '/',
                Path.DirectorySeparatorChar));

        return File.Exists(fullPath) || Directory.Exists(fullPath);
    }

    private static bool IsPreparationCleanupEntryPresent(
        VaultRestorePreparationCleanupEntry entry,
        VaultRestoreOperationPaths paths)
    {
        string rootPath = entry.Root switch
        {
            VaultRestorePreparationCleanupRoot.RestoreStagingRoot =>
                paths.RestoreStagingRoot,

            VaultRestorePreparationCleanupRoot.RollbackBackupRoot =>
                paths.RollbackBackupRoot,

            _ => throw new InvalidOperationException(
                "The preparation cleanup plan contains an unsupported root.")
        };

        string fullPath = Path.Combine(
            rootPath,
            entry.RelativePath.Replace(
                '/',
                Path.DirectorySeparatorChar));

        return File.Exists(fullPath) || Directory.Exists(fullPath);
    }

    private static void AssertDirectoryEmptyOrMissing(
        string directoryPath)
    {
        if (!Directory.Exists(directoryPath))
        {
            Assert.False(File.Exists(directoryPath));
            return;
        }

        Assert.Empty(
            Directory.EnumerateFileSystemEntries(directoryPath));
    }

    private static string GetCanonicalDocumentArtifactPath(
        DeskVaultDataPaths dataPaths,
        Guid documentId)
    {
        return Path.Combine(
            dataPaths.DocumentsDirectory,
            $"{documentId:D}.dvault");
    }

    /// <summary>
    /// Resolves the candidate GUID N-format encrypted document artifact path.
    /// </summary>
    private static string GetCandidateDocumentArtifactPath(
        DeskVaultDataPaths dataPaths,
        Guid documentId)
    {
        return Path.Combine(
            dataPaths.DocumentsDirectory,
            $"{documentId:N}.dvault");
    }

    /// <summary>
    /// Owns an isolated encrypted vault, backup destination and production services.
    /// </summary>
    private sealed class RestoreProcessTestFixture : IAsyncDisposable
    {
        private readonly ServiceProvider _serviceProvider;
        private bool _canonicalVaultInitialized;

        /// <summary>
        /// Initializes the isolated vault and authenticated production services.
        /// </summary>
        public RestoreProcessTestFixture()
        {
            TemporaryRoot =
                Path.Combine(
                    Path.GetTempPath(),
                    nameof(VaultRestoreProcessIntegrationTests),
                    Guid.NewGuid().ToString("N"));

            RootDirectory =
                Path.Combine(
                    TemporaryRoot,
                    "Vault");

            BackupDestinationDirectory =
                Path.Combine(
                    TemporaryRoot,
                    "Backups");

            SourceDirectory =
                Path.Combine(
                    TemporaryRoot,
                    "Source");

            Directory.CreateDirectory(RootDirectory);
            Directory.CreateDirectory(BackupDestinationDirectory);
            Directory.CreateDirectory(SourceDirectory);

            DataPaths =
                new DeskVaultDataPaths(
                    RootDirectory);

            var services =
                new ServiceCollection();

            services.AddLogging();

            services.AddSingleton(DataPaths);

            services.AddSingleton(
                new DocumentProcessingOptions());

            services.AddApplication();

            services.AddInfrastructure(
                new ConfigurationBuilder().Build());

            _serviceProvider =
                services.BuildServiceProvider(
                    validateScopes: true);

            AuthenticateSession(
                _serviceProvider.GetRequiredService<
                    IApplicationSecuritySession>());
        }

        /// <summary>
        /// Gets the isolated test root.
        /// </summary>
        public string TemporaryRoot { get; }

        /// <summary>
        /// Gets the configured canonical vault root.
        /// </summary>
        public string RootDirectory { get; }

        /// <summary>
        /// Gets the destination for published test backups.
        /// </summary>
        public string BackupDestinationDirectory { get; }

        /// <summary>
        /// Gets the source directory used to create test documents.
        /// </summary>
        public string SourceDirectory { get; }

        /// <summary>
        /// Gets the configured paths for the isolated vault.
        /// </summary>
        public DeskVaultDataPaths DataPaths { get; }

        /// <summary>
        /// Gets the production service provider.
        /// </summary>
        public ServiceProvider Services =>
            _serviceProvider;

        /// <summary>
        /// Imports a document through the production Application handler.
        /// </summary>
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

            return importResult.DocumentId
                ?? throw new InvalidOperationException(
                    "A successful document import did not return an identity.");
        }

        /// <summary>
        /// Creates a complete encrypted backup through the production backup service.
        /// </summary>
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
                    "The completed backup did not return an identity.");

            string backupDirectoryPath =
                backupResult.BackupDirectoryPath
                ?? throw new InvalidOperationException(
                    "The completed backup did not return its directory.");

            Assert.True(
                Directory.Exists(backupDirectoryPath));

            return new CreatedVaultBackup(
                backupId,
                backupDirectoryPath);
        }

        /// <summary>
        /// Publishes a valid preparation intent and creates its reserved
        /// empty candidate and rollback directories to model interrupted preparation.
        /// </summary>
        public async Task<(
            VaultRestorePreparationIntent Intent,
            VaultRestoreOperationPaths Paths)> SeedInterruptedPreparationAsync(
                CancellationToken cancellationToken)
        {
            await EnsureCanonicalVaultInitializedAsync(
                cancellationToken);

            var directoryResolver =
                new CanonicalVaultDirectoryResolver(
                    DataPaths);

            var pathResolver =
                new VaultRestoreOperationPathResolver(
                    directoryResolver);

            var journalStore =
                new VaultRestoreJournalStore(
                    directoryResolver);

            string canonicalDatabaseSha256 =
                await VaultRestoreDatabaseFingerprint.ComputeSha256Async(
                    DataPaths.DatabasePath,
                    cancellationToken);

            VaultRestorePreparationIntent intent =
                VaultRestorePreparationIntent.Create(
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    Guid.NewGuid(),
                    canonicalDatabaseSha256,
                    DateTimeOffset.UtcNow);

            // Publish the write-ahead intent before creating any operation
            // artifacts. The process host will recover this exact operation.
            await journalStore.CreatePreparationIntentAsync(
                intent,
                cancellationToken);

            VaultRestoreOperationPaths paths =
                pathResolver.Resolve(intent);

            Directory.CreateDirectory(
                paths.RestoreStagingRoot);

            Directory.CreateDirectory(
                paths.RequestedCandidateDirectory);

            Directory.CreateDirectory(
                paths.PreviousCandidateDirectory);

            Directory.CreateDirectory(
                paths.RollbackBackupDestinationDirectory);

            return (intent, paths);
        }

        /// <summary>
        /// Reads canonical document identities in deterministic order.
        /// </summary>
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

        /// <inheritdoc />
        public async ValueTask DisposeAsync()
        {
            await _serviceProvider.DisposeAsync();

            if (Directory.Exists(TemporaryRoot))
            {
                Directory.Delete(
                    TemporaryRoot,
                    recursive: true);
            }
        }

        /// <summary>
        /// Initializes the canonical encrypted database exactly once.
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
        /// Authenticates the isolated Application security session for production key access.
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
    /// Stores non-sensitive SHA-256 identities for the previous canonical vault.
    /// </summary>
    private sealed record CanonicalVaultFingerprintSnapshot(
        string DatabaseSha256,
        string DocumentEncryptionKeySha256,
        string DatabaseEncryptionKeySha256,
        IReadOnlyDictionary<Guid, string> DocumentArtifactSha256ById);

    /// <summary>
    /// Represents a successfully published backup and its identity.
    /// </summary>
    private sealed record CreatedVaultBackup(
        Guid BackupId,
        string BackupDirectoryPath);
}
