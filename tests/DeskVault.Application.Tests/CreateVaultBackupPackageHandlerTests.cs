using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Commands.CreateVaultBackup;
using DeskVault.Application.Vaults.Commands.CreateVaultBackupPackage;
using Microsoft.Extensions.DependencyInjection;
using Moq;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies package-command validation, service delegation,
/// progress forwarding, cancellation handling and DI registration.
/// </summary>
public sealed class CreateVaultBackupPackageHandlerTests
{
    /// <summary>
    /// Identifies the complete selected package filename used by handler tests.
    /// </summary>
    private const string DestinationFilePath =
        @"C:\DeskVaultBackups\DeskVault-Backup-Test.dvaultbackup";

    /// <summary>
    /// Identifies the representative published package path used by tests.
    /// </summary>
    private const string PublishedPackageFile =
        @"C:\DeskVaultBackups\DeskVault-Backup-Test.dvaultbackup";

    /// <summary>
    /// Verifies that a completed service result is returned unchanged.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenPackageCompletes_ReturnsCompletedResult()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupPackageService>(
                MockBehavior.Strict);

        CreateVaultBackupPackageResult expectedResult =
            CreateResult(
                CreateVaultBackupPackageResultStatus.Completed);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        serviceMock
            .Setup(service => service.CreatePackageAsync(
                DestinationFilePath,
                cancellationToken))
            .ReturnsAsync(expectedResult);

        CreateVaultBackupPackageHandler handler =
            CreateHandler(serviceMock);

        var command =
            new CreateVaultBackupPackageCommand(
                DestinationFilePath);

        // Act
        CreateVaultBackupPackageResult result =
            await handler.HandleAsync(
                command,
                cancellationToken);

        // Assert
        Assert.Same(expectedResult, result);

        Assert.Equal(
            CreateVaultBackupPackageResultStatus.Completed,
            result.Status);

        Assert.NotNull(result.BackupId);

        Assert.Equal(
            PublishedPackageFile,
            result.PackageFilePath);

        Assert.Equal(
            4096L,
            result.PackageFileLength);

        serviceMock.Verify(
            service => service.CreatePackageAsync(
                DestinationFilePath,
                cancellationToken),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a supplied progress observer is forwarded
    /// to the progress-aware package-service overload.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenProgressIsSupplied_ForwardsProgressToPackageService()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupPackageService>(
                MockBehavior.Strict);

        var progressMock =
            new Mock<IProgress<VaultBackupProgress>>(
                MockBehavior.Strict);

        CreateVaultBackupPackageResult expectedResult =
            CreateResult(
                CreateVaultBackupPackageResultStatus.Completed);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        serviceMock
            .Setup(service => service.CreatePackageAsync(
                DestinationFilePath,
                cancellationToken,
                progressMock.Object))
            .ReturnsAsync(expectedResult);

        CreateVaultBackupPackageHandler handler =
            CreateHandler(serviceMock);

        var command =
            new CreateVaultBackupPackageCommand(
                DestinationFilePath);

        // Act
        CreateVaultBackupPackageResult result =
            await handler.HandleAsync(
                command,
                cancellationToken,
                progressMock.Object);

        // Assert
        Assert.Same(expectedResult, result);

        serviceMock.Verify(
            service => service.CreatePackageAsync(
                DestinationFilePath,
                cancellationToken,
                progressMock.Object),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a missing or whitespace-only destination
    /// is rejected before the package service is invoked.
    /// </summary>
    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("\t")]
    public async Task HandleAsync_WhenDestinationIsMissing_ReturnsUnsupportedDestination(
        string destinationFilePath)
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupPackageService>(
                MockBehavior.Strict);

        CreateVaultBackupPackageHandler handler =
            CreateHandler(serviceMock);

        var command =
            new CreateVaultBackupPackageCommand(
                destinationFilePath);

        // Act
        CreateVaultBackupPackageResult result =
            await handler.HandleAsync(
                command,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Equal(
            CreateVaultBackupPackageResultStatus.UnsupportedDestination,
            result.Status);

        Assert.Null(result.BackupId);
        Assert.Null(result.PackageFilePath);
        Assert.Null(result.PackageFileLength);

        serviceMock.Verify(
            service => service.CreatePackageAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that an already-cancelled request does not invoke
    /// the package service.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenAlreadyCancelled_ReturnsCancelledWithoutInvokingService()
    {
        // Arrange
        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        var serviceMock =
            new Mock<IVaultBackupPackageService>(
                MockBehavior.Strict);

        CreateVaultBackupPackageHandler handler =
            CreateHandler(serviceMock);

        var command =
            new CreateVaultBackupPackageCommand(
                DestinationFilePath);

        // Act
        CreateVaultBackupPackageResult result =
            await handler.HandleAsync(
                command,
                cancellationTokenSource.Token);

        // Assert
        Assert.Equal(
            CreateVaultBackupPackageResultStatus.Cancelled,
            result.Status);

        serviceMock.Verify(
            service => service.CreatePackageAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that every non-successful service outcome is preserved.
    /// </summary>
    [Theory]
    [InlineData(CreateVaultBackupPackageResultStatus.Cancelled)]
    [InlineData(CreateVaultBackupPackageResultStatus.InvalidSourceState)]
    [InlineData(CreateVaultBackupPackageResultStatus.UnsupportedDestination)]
    [InlineData(CreateVaultBackupPackageResultStatus.IoOrSecurityFailure)]
    public async Task HandleAsync_WhenServiceReportsNonSuccessfulOutcome_PreservesResult(
        CreateVaultBackupPackageResultStatus status)
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupPackageService>(
                MockBehavior.Strict);

        CreateVaultBackupPackageResult expectedResult =
            CreateResult(status);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        serviceMock
            .Setup(service => service.CreatePackageAsync(
                DestinationFilePath,
                cancellationToken))
            .ReturnsAsync(expectedResult);

        CreateVaultBackupPackageHandler handler =
            CreateHandler(serviceMock);

        var command =
            new CreateVaultBackupPackageCommand(
                DestinationFilePath);

        // Act
        CreateVaultBackupPackageResult result =
            await handler.HandleAsync(
                command,
                cancellationToken);

        // Assert
        Assert.Same(expectedResult, result);
        Assert.Equal(status, result.Status);

        Assert.Null(result.BackupId);
        Assert.Null(result.PackageFilePath);
        Assert.Null(result.PackageFileLength);

        serviceMock.Verify(
            service => service.CreatePackageAsync(
                DestinationFilePath,
                cancellationToken),
            Times.Once);
    }

    /// <summary>
    /// Verifies that an OperationCanceledException from the service
    /// is converted into the explicit cancelled result.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenServiceThrowsOperationCanceledException_ReturnsCancelled()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupPackageService>(
                MockBehavior.Strict);

        CancellationToken cancellationToken =
            TestContext.Current.CancellationToken;

        serviceMock
            .Setup(service => service.CreatePackageAsync(
                DestinationFilePath,
                cancellationToken))
            .ThrowsAsync(
                new OperationCanceledException());

        CreateVaultBackupPackageHandler handler =
            CreateHandler(serviceMock);

        var command =
            new CreateVaultBackupPackageCommand(
                DestinationFilePath);

        // Act
        CreateVaultBackupPackageResult result =
            await handler.HandleAsync(
                command,
                cancellationToken);

        // Assert
        Assert.Equal(
            CreateVaultBackupPackageResultStatus.Cancelled,
            result.Status);

        Assert.Null(result.BackupId);
        Assert.Null(result.PackageFilePath);
        Assert.Null(result.PackageFileLength);

        serviceMock.Verify(
            service => service.CreatePackageAsync(
                DestinationFilePath,
                cancellationToken),
            Times.Once);
    }

    /// <summary>
    /// Verifies that a null command is rejected before service interaction.
    /// </summary>
    [Fact]
    public async Task HandleAsync_WhenCommandIsNull_ThrowsArgumentNullException()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupPackageService>(
                MockBehavior.Strict);

        CreateVaultBackupPackageHandler handler =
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
            service => service.CreatePackageAsync(
                It.IsAny<string>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Verifies that Application composition registers the package handler as a singleton.
    /// </summary>
    [Fact]
    public void AddApplication_RegistersCreateVaultBackupPackageHandlerAsSingleton()
    {
        // Arrange
        var serviceMock =
            new Mock<IVaultBackupPackageService>(
                MockBehavior.Strict);

        var services =
            new ServiceCollection();

        services.AddSingleton<IVaultBackupPackageService>(
            serviceMock.Object);

        services.AddApplication();

        using ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        // Act
        CreateVaultBackupPackageHandler firstHandler =
            serviceProvider.GetRequiredService<CreateVaultBackupPackageHandler>();

        CreateVaultBackupPackageHandler secondHandler =
            serviceProvider.GetRequiredService<CreateVaultBackupPackageHandler>();

        // Assert
        Assert.Same(firstHandler, secondHandler);
    }

    /// <summary>
    /// Creates a package handler using the supplied mocked service.
    /// </summary>
    /// <param name="serviceMock">The strict package-service mock.</param>
    /// <returns>A handler using the mocked service.</returns>
    private static CreateVaultBackupPackageHandler CreateHandler(
        Mock<IVaultBackupPackageService> serviceMock)
    {
        return new CreateVaultBackupPackageHandler(
            serviceMock.Object);
    }

    /// <summary>
    /// Creates a representative result for each supported package-service outcome.
    /// </summary>
    /// <param name="status">The status to construct.</param>
    /// <returns>A result representing the requested outcome.</returns>
    private static CreateVaultBackupPackageResult CreateResult(
        CreateVaultBackupPackageResultStatus status)
    {
        return status switch
        {
            CreateVaultBackupPackageResultStatus.Completed =>
                CreateVaultBackupPackageResult.Completed(
                    Guid.NewGuid(),
                    PublishedPackageFile,
                    4096L),

            CreateVaultBackupPackageResultStatus.Cancelled =>
                CreateVaultBackupPackageResult.Cancelled(),

            CreateVaultBackupPackageResultStatus.InvalidSourceState =>
                CreateVaultBackupPackageResult.InvalidSourceState(),

            CreateVaultBackupPackageResultStatus.UnsupportedDestination =>
                CreateVaultBackupPackageResult.UnsupportedDestination(),

            CreateVaultBackupPackageResultStatus.IoOrSecurityFailure =>
                CreateVaultBackupPackageResult.IoOrSecurityFailure(),

            _ => throw new ArgumentOutOfRangeException(
                nameof(status),
                status,
                "Unsupported package result status.")
        };
    }
}