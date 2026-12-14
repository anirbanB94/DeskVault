using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Commands.RestoreVault;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies the Application vault-restore command, service delegation,
/// progress forwarding, cancellation handling and dependency-injection registration.
/// </summary>
public sealed class RestoreVaultHandlerTests
{
    /// <summary>
    /// Identifies the representative published backup directory used by tests.
    /// </summary>
    private const string BackupDirectory =
        @"C:\DeskVaultBackups\DeskVault-Backup-Test";

    /// <summary>
    /// Identifies the representative backup used by restore-handler tests.
    /// </summary>
    private static readonly Guid BackupId =
        Guid.Parse("a8cc8a3e-33bd-4d9c-9ca1-0f8d5640f002");

    /// <summary>
    /// Verifies that a completed service result is returned unchanged.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenRestoreCompletes_ReturnsCompletedResult()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultRestoreService>(
                MockBehavior.Strict);

        RestoreVaultResult expectedResult =
            RestoreVaultResult.Completed(
                BackupId);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        serviceMock
            .Setup(service => service.RestoreAsync(
                BackupDirectory,
                cancellationToken))
            .ReturnsAsync(expectedResult);

        RestoreVaultHandler handler =
            CreateHandler(serviceMock);

        var command =
            new RestoreVaultCommand(
                BackupDirectory);

        // Act
        RestoreVaultResult result =
            await handler.HandleAsync(
                command,
                cancellationToken);

        // Assert
        Assert.Same(
            expectedResult,
            result);

        Assert.Equal(
            RestoreVaultResultStatus.Completed,
            result.Status);

        Assert.Equal(
            BackupId,
            result.BackupId);

        Assert.Equal(
            RestoreVaultFailureReason.None,
            result.FailureReason);

        serviceMock.Verify(
            service => service.RestoreAsync(
                BackupDirectory,
                cancellationToken),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a supplied progress observer is forwarded to
    /// the progress-aware restore-service overload.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenProgressIsSupplied_ForwardsProgressToRestoreService()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultRestoreService>(
                MockBehavior.Strict);

        var progressMock =
            new Mock<IProgress<RestoreVaultProgress>>(
                MockBehavior.Strict);

        RestoreVaultResult expectedResult =
            RestoreVaultResult.Completed(
                BackupId);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        serviceMock
            .Setup(service => service.RestoreAsync(
                BackupDirectory,
                cancellationToken,
                progressMock.Object))
            .ReturnsAsync(expectedResult);

        RestoreVaultHandler handler =
            CreateHandler(serviceMock);

        var command =
            new RestoreVaultCommand(
                BackupDirectory);

        // Act
        RestoreVaultResult result =
            await handler.HandleAsync(
                command,
                cancellationToken,
                progressMock.Object);

        // Assert
        Assert.Same(
            expectedResult,
            result);

        serviceMock.Verify(
            service => service.RestoreAsync(
                BackupDirectory,
                cancellationToken,
                progressMock.Object),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a missing backup directory is rejected before
    /// the restore service is invoked.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public async Task HandleAsync_WhenBackupDirectoryIsMissing_ReturnsRejected(
        string backupDirectory)
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultRestoreService>(
                MockBehavior.Strict);

        RestoreVaultHandler handler =
            CreateHandler(serviceMock);

        var command =
            new RestoreVaultCommand(
                backupDirectory);

        // Act
        RestoreVaultResult result =
            await handler.HandleAsync(
                command,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            RestoreVaultResultStatus.Rejected,
            result.Status);

        Assert.Equal(
            RestoreVaultFailureReason.InvalidOrIncompleteBackup,
            result.FailureReason);

        Assert.Null(result.BackupId);

        serviceMock.Verify(
            service => service.RestoreAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that cancellation requested before execution prevents
    /// the restore service from being invoked.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenAlreadyCancelled_ReturnsCancelledWithoutInvokingService()
    {
        // Arrange
        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        var serviceMock =
            new Mock<IVaultRestoreService>(
                MockBehavior.Strict);

        RestoreVaultHandler handler =
            CreateHandler(serviceMock);

        var command =
            new RestoreVaultCommand(
                BackupDirectory);

        // Act
        RestoreVaultResult result =
            await handler.HandleAsync(
                command,
                cancellationTokenSource.Token);

        // Assert
        Assert.Equal(
            RestoreVaultResultStatus.Cancelled,
            result.Status);

        Assert.Equal(
            RestoreVaultFailureReason.None,
            result.FailureReason);

        Assert.Null(result.BackupId);

        serviceMock.Verify(
            service => service.RestoreAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that the handler preserves every non-completed outcome
    /// reported by the restore-service boundary.
    /// </summary>
    [Theory]
    [InlineData(RestoreVaultResultStatus.Rejected)]
    [InlineData(RestoreVaultResultStatus.ActiveSessionsRemain)]
    [InlineData(RestoreVaultResultStatus.Cancelled)]
    [InlineData(RestoreVaultResultStatus.Failed)]
    [InlineData(RestoreVaultResultStatus.RolledBack)]
    [InlineData(RestoreVaultResultStatus.RecoveryRequired)]
    public async Task HandleAsync_WhenServiceReportsNonCompletedOutcome_PreservesResult(
        RestoreVaultResultStatus status)
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultRestoreService>(
                MockBehavior.Strict);

        RestoreVaultResult expectedResult =
            CreateResult(status);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        serviceMock
            .Setup(service => service.RestoreAsync(
                BackupDirectory,
                cancellationToken))
            .ReturnsAsync(expectedResult);

        RestoreVaultHandler handler =
            CreateHandler(serviceMock);

        var command =
            new RestoreVaultCommand(
                BackupDirectory);

        // Act
        RestoreVaultResult result =
            await handler.HandleAsync(
                command,
                cancellationToken);

        // Assert
        Assert.Same(
            expectedResult,
            result);

        Assert.Equal(
            status,
            result.Status);

        serviceMock.Verify(
            service => service.RestoreAsync(
                BackupDirectory,
                cancellationToken),
            Times.Once);
    }

    /// <summary>
    /// Verifies that cancellation raised by the restore service
    /// is converted into the explicit cancelled result.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenServiceThrowsOperationCanceledException_ReturnsCancelled()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultRestoreService>(
                MockBehavior.Strict);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        serviceMock
            .Setup(service => service.RestoreAsync(
                BackupDirectory,
                cancellationToken))
            .ThrowsAsync(
                new OperationCanceledException());

        RestoreVaultHandler handler =
            CreateHandler(serviceMock);

        var command =
            new RestoreVaultCommand(
                BackupDirectory);

        // Act
        RestoreVaultResult result =
            await handler.HandleAsync(
                command,
                cancellationToken);

        // Assert
        Assert.Equal(
            RestoreVaultResultStatus.Cancelled,
            result.Status);

        Assert.Equal(
            RestoreVaultFailureReason.None,
            result.FailureReason);

        Assert.Null(result.BackupId);

        serviceMock.Verify(
            service => service.RestoreAsync(
                BackupDirectory,
                cancellationToken),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a null command is rejected before any service
    /// interaction takes place.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenCommandIsNull_ThrowsArgumentNullException()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultRestoreService>(
                MockBehavior.Strict);

        RestoreVaultHandler handler =
            CreateHandler(serviceMock);

        // Act
        Task act() =>
            handler.HandleAsync(
                null!,
                TestContext.Current.CancellationToken);

        // Assert
        await Assert.ThrowsAsync<ArgumentNullException>(
            act);

        serviceMock.Verify(
            service => service.RestoreAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that Application composition registers the restore
    /// handler as a singleton.
    /// </summary>
    [Fact]
    public void AddApplication_RegistersRestoreVaultHandlerAsSingleton()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultRestoreService>(
                MockBehavior.Strict);

        var services =
            new ServiceCollection();

        services.AddSingleton<IVaultRestoreService>(
            serviceMock.Object);

        services.AddApplication();

        using ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        // Act
        RestoreVaultHandler firstHandler =
            serviceProvider.GetRequiredService<RestoreVaultHandler>();

        RestoreVaultHandler secondHandler =
            serviceProvider.GetRequiredService<RestoreVaultHandler>();

        // Assert
        Assert.Same(
            firstHandler,
            secondHandler);
    }

    /// <summary>
    /// Creates a handler using the supplied mocked restore service.
    /// </summary>
    /// <param name="serviceMock">
    /// The strict mock representing the restore-service boundary.
    /// </param>
    /// <returns>
    /// A handler using the mocked service.
    /// </returns>
    private static RestoreVaultHandler CreateHandler(
        Mock<IVaultRestoreService> serviceMock)
    {
        return new RestoreVaultHandler(
            serviceMock.Object);
    }

    /// <summary>
    /// Creates a representative result for each supported restore outcome.
    /// </summary>
    /// <param name="status">
    /// The result status to construct.
    /// </param>
    /// <returns>
    /// A result representing the requested status.
    /// </returns>
    private static RestoreVaultResult CreateResult(
        RestoreVaultResultStatus status)
    {
        return status switch
        {
            RestoreVaultResultStatus.Completed =>
                RestoreVaultResult.Completed(
                    BackupId),

            RestoreVaultResultStatus.Rejected =>
                RestoreVaultResult.Rejected(),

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
                "Unsupported restore result status.")
        };
    }
}
