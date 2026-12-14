using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies the Application vault-backup command, service delegation,
/// progress forwarding, cancellation handling and dependency-injection registration.
/// </summary>
public sealed class CreateVaultBackupHandlerTests
{
    /// <summary>
    /// Identifies the parent directory used by the backup-handler tests.
    /// </summary>
    private const string DestinationDirectory =
        @"C:\DeskVaultBackups";

    /// <summary>
    /// Identifies the representative published backup directory used by tests.
    /// </summary>
    private const string PublishedBackupDirectory =
        @"C:\DeskVaultBackups\DeskVaultBackup-Test";

    /// <summary>
    /// Verifies that a completed service result is returned unchanged.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenBackupCompletes_ReturnsCompletedResult()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupService>(
                MockBehavior.Strict);

        CreateVaultBackupResult expectedResult =
            CreateResult(
                CreateVaultBackupResultStatus.Completed);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        serviceMock
            .Setup(service => service.CreateAsync(
                DestinationDirectory,
                cancellationToken))
            .ReturnsAsync(expectedResult);

        CreateVaultBackupHandler handler =
            CreateHandler(serviceMock);

        var command =
            new CreateVaultBackupCommand(
                DestinationDirectory);

        // Act
        CreateVaultBackupResult result =
            await handler.HandleAsync(
                command,
                cancellationToken);

        // Assert
        Assert.Same(expectedResult, result);

        Assert.Equal(
            CreateVaultBackupResultStatus.Completed,
            result.Status);

        Assert.NotNull(result.BackupId);

        Assert.Equal(
            PublishedBackupDirectory,
            result.BackupDirectoryPath);

        serviceMock.Verify(
            service => service.CreateAsync(
                DestinationDirectory,
                cancellationToken),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a supplied progress observer is forwarded to
    /// the progress-aware backup-service overload.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenProgressIsSupplied_ForwardsProgressToBackupService()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupService>(
                MockBehavior.Strict);

        var progressMock =
            new Mock<IProgress<VaultBackupProgress>>(
                MockBehavior.Strict);

        CreateVaultBackupResult expectedResult =
            CreateResult(
                CreateVaultBackupResultStatus.Completed);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        serviceMock
            .Setup(service => service.CreateAsync(
                DestinationDirectory,
                cancellationToken,
                progressMock.Object))
            .ReturnsAsync(expectedResult);

        CreateVaultBackupHandler handler =
            CreateHandler(serviceMock);

        var command =
            new CreateVaultBackupCommand(
                DestinationDirectory);

        // Act
        CreateVaultBackupResult result =
            await handler.HandleAsync(
                command,
                cancellationToken,
                progressMock.Object);

        // Assert
        Assert.Same(expectedResult, result);

        serviceMock.Verify(
            service => service.CreateAsync(
                DestinationDirectory,
                cancellationToken,
                progressMock.Object),
            Times.Once);
    }

    /// <summary>
    /// Verifies that an absent destination is rejected before
    /// the backup service is invoked.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public async Task HandleAsync_WhenDestinationIsMissing_ReturnsUnsupportedDestination(
        string destinationDirectory)
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupService>(
                MockBehavior.Strict);

        CreateVaultBackupHandler handler =
            CreateHandler(serviceMock);

        var command =
            new CreateVaultBackupCommand(
                destinationDirectory);

        // Act
        CreateVaultBackupResult result =
            await handler.HandleAsync(
                command,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            CreateVaultBackupResultStatus.UnsupportedDestination,
            result.Status);

        Assert.Null(result.BackupId);
        Assert.Null(result.BackupDirectoryPath);

        serviceMock.Verify(
            service => service.CreateAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that cancellation requested before execution prevents
    /// the backup service from being invoked.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenAlreadyCancelled_ReturnsCancelledWithoutInvokingService()
    {
        // Arrange
        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        var serviceMock =
            new Mock<IVaultBackupService>(
                MockBehavior.Strict);

        CreateVaultBackupHandler handler =
            CreateHandler(serviceMock);

        var command =
            new CreateVaultBackupCommand(
                DestinationDirectory);

        // Act
        CreateVaultBackupResult result =
            await handler.HandleAsync(
                command,
                cancellationTokenSource.Token);

        // Assert
        Assert.Equal(
            CreateVaultBackupResultStatus.Cancelled,
            result.Status);

        serviceMock.Verify(
            service => service.CreateAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that the handler preserves every outcome reported
    /// by the underlying backup-service boundary.
    /// </summary>
    [Theory]
    [InlineData(CreateVaultBackupResultStatus.Cancelled)]
    [InlineData(CreateVaultBackupResultStatus.InvalidSourceState)]
    [InlineData(CreateVaultBackupResultStatus.UnsupportedDestination)]
    [InlineData(CreateVaultBackupResultStatus.IoOrSecurityFailure)]
    public async Task HandleAsync_WhenServiceReportsNonSuccessfulOutcome_PreservesResult(
        CreateVaultBackupResultStatus status)
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupService>(
                MockBehavior.Strict);

        CreateVaultBackupResult expectedResult =
            CreateResult(status);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        serviceMock
            .Setup(service => service.CreateAsync(
                DestinationDirectory,
                cancellationToken))
            .ReturnsAsync(expectedResult);

        CreateVaultBackupHandler handler =
            CreateHandler(serviceMock);

        var command =
            new CreateVaultBackupCommand(
                DestinationDirectory);

        // Act
        CreateVaultBackupResult result =
            await handler.HandleAsync(
                command,
                cancellationToken);

        // Assert
        Assert.Same(expectedResult, result);

        Assert.Equal(status, result.Status);

        Assert.Null(result.BackupId);
        Assert.Null(result.BackupDirectoryPath);

        serviceMock.Verify(
            service => service.CreateAsync(
                DestinationDirectory,
                cancellationToken),
            Times.Once);
    }

    /// <summary>
    /// Verifies that cancellation raised by the backup service
    /// is converted into the explicit cancelled result.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenServiceThrowsOperationCanceledException_ReturnsCancelled()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupService>(
                MockBehavior.Strict);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        serviceMock
            .Setup(service => service.CreateAsync(
                DestinationDirectory,
                cancellationToken))
            .ThrowsAsync(
                new OperationCanceledException());

        CreateVaultBackupHandler handler =
            CreateHandler(serviceMock);

        var command =
            new CreateVaultBackupCommand(
                DestinationDirectory);

        // Act
        CreateVaultBackupResult result =
            await handler.HandleAsync(
                command,
                cancellationToken);

        // Assert
        Assert.Equal(
            CreateVaultBackupResultStatus.Cancelled,
            result.Status);

        Assert.Null(result.BackupId);
        Assert.Null(result.BackupDirectoryPath);

        serviceMock.Verify(
            service => service.CreateAsync(
                DestinationDirectory,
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
            new Mock<IVaultBackupService>(
                MockBehavior.Strict);

        CreateVaultBackupHandler handler =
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
            service => service.CreateAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that Application composition registers the backup
    /// handler as a singleton.
    /// </summary>
    [Fact]
    public void AddApplication_RegistersCreateVaultBackupHandlerAsSingleton()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupService>(
                MockBehavior.Strict);

        var services =
            new ServiceCollection();

        services.AddSingleton<IVaultBackupService>(
            serviceMock.Object);

        services.AddApplication();

        using ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        // Act
        CreateVaultBackupHandler firstHandler =
            serviceProvider.GetRequiredService<CreateVaultBackupHandler>();

        CreateVaultBackupHandler secondHandler =
            serviceProvider.GetRequiredService<CreateVaultBackupHandler>();

        // Assert
        Assert.Same(firstHandler, secondHandler);
    }

    /// <summary>
    /// Creates a handler using the supplied mocked backup service.
    /// </summary>
    /// <param name="serviceMock">
    /// The strict mock representing the backup-service boundary.
    /// </param>
    /// <returns>
    /// A handler using the mocked service.
    /// </returns>
    private static CreateVaultBackupHandler CreateHandler(
        Mock<IVaultBackupService> serviceMock)
    {
        return new CreateVaultBackupHandler(
            serviceMock.Object);
    }

    /// <summary>
    /// Creates a representative result for each supported service outcome.
    /// </summary>
    /// <param name="status">
    /// The result status to construct.
    /// </param>
    /// <returns>
    /// A result representing the requested status.
    /// </returns>
    private static CreateVaultBackupResult CreateResult(
        CreateVaultBackupResultStatus status)
    {
        return status switch
        {
            CreateVaultBackupResultStatus.Completed =>
                CreateVaultBackupResult.Completed(
                    Guid.NewGuid(),
                    PublishedBackupDirectory),

            CreateVaultBackupResultStatus.Cancelled =>
                CreateVaultBackupResult.Cancelled(),

            CreateVaultBackupResultStatus.InvalidSourceState =>
                CreateVaultBackupResult.InvalidSourceState(),

            CreateVaultBackupResultStatus.UnsupportedDestination =>
                CreateVaultBackupResult.UnsupportedDestination(),

            CreateVaultBackupResultStatus.IoOrSecurityFailure =>
                CreateVaultBackupResult.IoOrSecurityFailure(),

            _ => throw new ArgumentOutOfRangeException(
                nameof(status),
                status,
                "Unsupported backup result status.")
        };
    }
}
