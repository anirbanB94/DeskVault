using DeskVault.Application.Vaults.Commands.RestoreVault;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies that restore results expose safe, specific rejection reasons
/// without assigning rejection reasons to other terminal outcomes.
/// </summary>
public sealed class RestoreVaultResultFailureReasonTests
{
    private static readonly Guid BackupId =
        Guid.Parse("a8cc8a3e-33bd-4d9c-9ca1-0f8d5640f002");

    /// <summary>
    /// Verifies that every supported rejection reason is retained
    /// by the Application result.
    /// </summary>
    [Theory]
    [InlineData(RestoreVaultFailureReason.InvalidOrIncompleteBackup)]
    [InlineData(RestoreVaultFailureReason.UnsupportedRecoveryTarget)]
    [InlineData(RestoreVaultFailureReason.RecoveryPrerequisiteUnavailable)]
    public void Rejected_WhenReasonIsSupported_RetainsFailureReason(
        RestoreVaultFailureReason failureReason)
    {
        // Arrange

        // Act
        RestoreVaultResult result =
            RestoreVaultResult.Rejected(
                failureReason);

        // Assert
        Assert.Equal(
            RestoreVaultResultStatus.Rejected,
            result.Status);

        Assert.Equal(
            failureReason,
            result.FailureReason);

        Assert.Null(result.BackupId);
    }

    /// <summary>
    /// Verifies that existing callers of Rejected() retain a deterministic
    /// invalid-or-incomplete-backup classification.
    /// </summary>
    [Fact]
    public void Rejected_WhenReasonIsOmitted_UsesInvalidOrIncompleteBackup()
    {
        // Arrange

        // Act
        RestoreVaultResult result =
            RestoreVaultResult.Rejected();

        // Assert
        Assert.Equal(
            RestoreVaultFailureReason.InvalidOrIncompleteBackup,
            result.FailureReason);
    }

    /// <summary>
    /// Verifies that None cannot be supplied as the reason for a rejected result.
    /// </summary>
    [Fact]
    public void Rejected_WhenReasonIsNone_ThrowsArgumentOutOfRangeException()
    {
        // Arrange

        // Act
        static RestoreVaultResult act() => RestoreVaultResult.Rejected(
                RestoreVaultFailureReason.None);

        // Assert
        Assert.Throws<ArgumentOutOfRangeException>(
            (Func<RestoreVaultResult>)act);
    }

    /// <summary>
    /// Verifies that undefined rejection reasons cannot be stored in a result.
    /// </summary>
    [Fact]
    public void Rejected_WhenReasonIsUndefined_ThrowsArgumentOutOfRangeException()
    {
        // Arrange
        RestoreVaultFailureReason invalidReason =
            (RestoreVaultFailureReason)999;

        // Act
        RestoreVaultResult act() => RestoreVaultResult.Rejected(
                invalidReason);

        // Assert
        Assert.Throws<ArgumentOutOfRangeException>(
            (Func<RestoreVaultResult>)act);
    }

    /// <summary>
    /// Verifies that results other than Rejected do not expose a rejection reason.
    /// </summary>
    [Theory]
    [InlineData(RestoreVaultResultStatus.Completed)]
    [InlineData(RestoreVaultResultStatus.ActiveSessionsRemain)]
    [InlineData(RestoreVaultResultStatus.Cancelled)]
    [InlineData(RestoreVaultResultStatus.Failed)]
    [InlineData(RestoreVaultResultStatus.RolledBack)]
    [InlineData(RestoreVaultResultStatus.RecoveryRequired)]
    public void NonRejectedResult_WhenCreated_HasNoFailureReason(
        RestoreVaultResultStatus status)
    {
        // Arrange

        // Act
        RestoreVaultResult result =
            CreateNonRejectedResult(status);

        // Assert
        Assert.Equal(
            status,
            result.Status);

        Assert.Equal(
            RestoreVaultFailureReason.None,
            result.FailureReason);
    }

    /// <summary>
    /// Creates a representative result for every non-rejected terminal outcome.
    /// </summary>
    /// <param name="status">The non-rejected status to construct.</param>
    /// <returns>The result corresponding to the supplied status.</returns>
    /// <exception cref="ArgumentOutOfRangeException">
    /// Thrown when the supplied status is Rejected or is not defined.
    /// </exception>
    private static RestoreVaultResult CreateNonRejectedResult(
        RestoreVaultResultStatus status)
    {
        return status switch
        {
            RestoreVaultResultStatus.Completed =>
                RestoreVaultResult.Completed(
                    BackupId),

            RestoreVaultResultStatus.ActiveSessionsRemain =>
                RestoreVaultResult.ActiveSessionsRemain(),

            RestoreVaultResultStatus.Cancelled =>
                RestoreVaultResult.Cancelled(),

            RestoreVaultResultStatus.Failed =>
                RestoreVaultResult.Failed(),

            RestoreVaultResultStatus.RolledBack =>
                RestoreVaultResult.RolledBack(
                    BackupId),

            RestoreVaultResultStatus.RecoveryRequired =>
                RestoreVaultResult.RecoveryRequired(
                    BackupId),

            _ => throw new ArgumentOutOfRangeException(
                nameof(status),
                status,
                "The supplied status is not a supported non-rejected restore outcome.")
        };
    }
}
