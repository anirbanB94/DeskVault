using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies the immutable progress contracts used by vault backup,
/// restore, and health-assessment operations.
/// </summary>
public sealed class VaultOperationProgressContractTests
{
    /// <summary>
    /// Verifies that health progress notifications retain the actual stage
    /// and the supported cancellation capability.
    /// </summary>
    [Theory]
    [InlineData(VaultHealthProgressStage.DatabaseIntegrity, true)]
    [InlineData(VaultHealthProgressStage.DocumentArtifactReconciliation, true)]
    [InlineData(VaultHealthProgressStage.MigrationLifecycle, true)]
    [InlineData(VaultHealthProgressStage.RestoreLifecycle, true)]
    [InlineData(VaultHealthProgressStage.FinalizingAssessment, false)]
    public void VaultHealthProgress_WhenConstructed_StoresStageAndCancellationCapability(
        VaultHealthProgressStage stage,
        bool canCancel)
    {
        // Arrange

        // Act
        var progress =
            new VaultHealthProgress(
                stage,
                canCancel);

        // Assert
        Assert.Equal(stage, progress.Stage);
        Assert.Equal(canCancel, progress.CanCancel);
    }

    /// <summary>
    /// Verifies that an undefined health stage cannot enter the
    /// Application progress contract.
    /// </summary>
    [Fact]
    public void VaultHealthProgress_WhenStageIsUndefined_ThrowsArgumentOutOfRangeException()
    {
        // Arrange
        VaultHealthProgressStage invalidStage =
            (VaultHealthProgressStage)999;

        // Act
        void act()
        {
            _ = new VaultHealthProgress(
                invalidStage,
                canCancel: true);
        }

        // Assert
        Assert.Throws<ArgumentOutOfRangeException>(act);
    }

    /// <summary>
    /// Verifies that the cancellation capability cannot contradict the
    /// actual health-assessment stage.
    /// </summary>
    [Theory]
    [InlineData(VaultHealthProgressStage.DatabaseIntegrity, false)]
    [InlineData(VaultHealthProgressStage.DocumentArtifactReconciliation, false)]
    [InlineData(VaultHealthProgressStage.MigrationLifecycle, false)]
    [InlineData(VaultHealthProgressStage.RestoreLifecycle, false)]
    [InlineData(VaultHealthProgressStage.FinalizingAssessment, true)]
    public void VaultHealthProgress_WhenCancellationCapabilityContradictsStage_ThrowsArgumentException(
        VaultHealthProgressStage stage,
        bool canCancel)
    {
        // Act
        void act()
        {
            _ = new VaultHealthProgress(
                stage,
                canCancel);
        }

        // Assert
        Assert.Throws<ArgumentException>(act);
    }

    /// <summary>
    /// Verifies that a backup progress notification retains its stage
    /// and cancellation capability.
    /// </summary>
    [Theory]
    [InlineData(VaultBackupProgressStage.Preparing, true)]
    [InlineData(VaultBackupProgressStage.PublishingBackup, false)]
    public void VaultBackupProgress_WhenConstructed_StoresStageAndCancellationCapability(
        VaultBackupProgressStage stage,
        bool canCancel)
    {
        // Arrange

        // Act
        var progress =
            new VaultBackupProgress(
                stage,
                canCancel);

        // Assert
        Assert.Equal(stage, progress.Stage);
        Assert.Equal(canCancel, progress.CanCancel);
    }

    /// <summary>
    /// Verifies that an undefined backup stage cannot enter the
    /// Application progress contract.
    /// </summary>
    [Fact]
    public void VaultBackupProgress_WhenStageIsUndefined_ThrowsArgumentOutOfRangeException()
    {
        // Arrange
        VaultBackupProgressStage invalidStage =
            (VaultBackupProgressStage)999;

        // Act
        void act()
        {
            _ = new VaultBackupProgress(
                invalidStage,
                canCancel: true);
        }

        // Assert
        Assert.Throws<ArgumentOutOfRangeException>(act);
    }

    /// <summary>
    /// Verifies that a restore progress notification retains its stage
    /// and cancellation capability.
    /// </summary>
    [Theory]
    [InlineData(RestoreVaultProgressStage.ValidatingBackup, true)]
    [InlineData(RestoreVaultProgressStage.CommittingRestore, false)]
    [InlineData(RestoreVaultProgressStage.RollingBack, false)]
    public void RestoreVaultProgress_WhenConstructed_StoresStageAndCancellationCapability(
        RestoreVaultProgressStage stage,
        bool canCancel)
    {
        // Arrange

        // Act
        var progress =
            new RestoreVaultProgress(
                stage,
                canCancel);

        // Assert
        Assert.Equal(stage, progress.Stage);
        Assert.Equal(canCancel, progress.CanCancel);
    }

    /// <summary>
    /// Verifies that an undefined restore stage cannot enter the
    /// Application progress contract.
    /// </summary>
    [Fact]
    public void RestoreVaultProgress_WhenStageIsUndefined_ThrowsArgumentOutOfRangeException()
    {
        // Arrange
        RestoreVaultProgressStage invalidStage =
            (RestoreVaultProgressStage)999;

        // Act
        void act()
        {
            _ = new RestoreVaultProgress(
                invalidStage,
                canCancel: true);
        }

        // Assert
        Assert.Throws<ArgumentOutOfRangeException>(act);
    }
    /// <summary>Verifies that backup progress retains verified document counts.</summary>
    [Fact]
    public void VaultBackupProgress_WhenDocumentCountsAreValid_StoresVerifiedCounts()
    {
        var progress = new VaultBackupProgress(
            VaultBackupProgressStage.CapturingDocuments,
            canCancel: true,
            completedDocuments: 2,
            totalDocuments: 5);

        Assert.Equal(2, progress.CompletedDocuments);
        Assert.Equal(5, progress.TotalDocuments);
    }

    /// <summary>Verifies that a backup completed count cannot exceed its total.</summary>
    [Fact]
    public void VaultBackupProgress_WhenCompletedCountExceedsTotal_ThrowsArgumentOutOfRangeException()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new VaultBackupProgress(
                VaultBackupProgressStage.CapturingDocuments,
                canCancel: true,
                completedDocuments: 3,
                totalDocuments: 2));
    }

    /// <summary>Verifies that backup document counts are restricted to artifact capture.</summary>
    [Fact]
    public void VaultBackupProgress_WhenCountsAreSuppliedForAnotherStage_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            new VaultBackupProgress(
                VaultBackupProgressStage.ValidatingBackup,
                canCancel: true,
                completedDocuments: 0,
                totalDocuments: 1));
    }

    /// <summary>Verifies that restore progress retains verified document counts.</summary>
    [Fact]
    public void RestoreVaultProgress_WhenDocumentCountsAreValid_StoresVerifiedCounts()
    {
        var progress = new RestoreVaultProgress(
            RestoreVaultProgressStage.ValidatingBackup,
            canCancel: true,
            completedDocuments: 4,
            totalDocuments: 7);

        Assert.Equal(4, progress.CompletedDocuments);
        Assert.Equal(7, progress.TotalDocuments);
    }

    /// <summary>Verifies that restore document counts are restricted to backup verification.</summary>
    [Fact]
    public void RestoreVaultProgress_WhenCountsAreSuppliedForAnotherStage_ThrowsArgumentException()
    {
        Assert.Throws<ArgumentException>(() =>
            new RestoreVaultProgress(
                RestoreVaultProgressStage.RecoveringKeys,
                canCancel: true,
                completedDocuments: 0,
                totalDocuments: 1));
    }
}
