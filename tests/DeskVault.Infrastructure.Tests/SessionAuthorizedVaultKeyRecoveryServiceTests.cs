using System.Security.Cryptography;
using DeskVault.Application.Interfaces;
using DeskVault.Application.Security.Sessions;
using DeskVault.Infrastructure.Backup;
using DeskVault.Infrastructure.Services;
using Moq;

namespace DeskVault.Infrastructure.Tests;

/// <summary>
/// Verifies that vault key recovery is permitted only for an authenticated
/// application security session whose revision remains unchanged.
/// </summary>
public sealed class SessionAuthorizedVaultKeyRecoveryServiceTests
{
    /// <summary>
    /// Verifies that every non-authenticated session state denies recovery
    /// before the underlying recovery service is invoked.
    /// </summary>
    /// <param name="state">
    /// The application security-session state to test.
    /// </param>
    [Theory]
    [InlineData(ApplicationSecuritySessionState.Unauthenticated)]
    [InlineData(ApplicationSecuritySessionState.Authenticating)]
    [InlineData(ApplicationSecuritySessionState.Locked)]
    [InlineData(ApplicationSecuritySessionState.Unavailable)]
    public void Recover_WhenSessionIsNotAuthenticated_DoesNotInvokeRecovery(
        ApplicationSecuritySessionState state)
    {
        // Arrange
        var sessionMock =
            new Mock<IApplicationSecuritySession>(
                MockBehavior.Strict);

        sessionMock
            .SetupGet(session => session.CurrentSnapshot)
            .Returns(
                new ApplicationSecuritySessionSnapshot(
                    state,
                    revision: 1));

        var recoveryServiceMock =
            new Mock<IVaultKeyRecoveryService>(
                MockBehavior.Strict);

        var service =
            new SessionAuthorizedVaultKeyRecoveryService(
                recoveryServiceMock.Object,
                sessionMock.Object);

        // Act
        void act() => service.Recover(
                CreateManifest(),
                ReadOnlyMemory<byte>.Empty,
                ReadOnlyMemory<byte>.Empty,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Throws<UnauthorizedAccessException>(act);

        recoveryServiceMock.Verify(
            recoveryService => recoveryService.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);

        sessionMock.VerifyGet(
            session => session.CurrentSnapshot,
            Times.Once);
    }

    /// <summary>
    /// Verifies that recovery returns the complete result when the
    /// authenticated session remains at its original revision.
    /// </summary>
    [Fact]
    public void Recover_WhenSessionRemainsAuthenticated_ReturnsRecoveryMaterial()
    {
        // Arrange
        ApplicationSecuritySession session =
            CreateAuthenticatedSession();

        using RecoveryMaterialFixture fixture =
            CreateRecoveryMaterial();

        var recoveryServiceMock =
            new Mock<IVaultKeyRecoveryService>(
                MockBehavior.Strict);

        recoveryServiceMock
            .Setup(recoveryService => recoveryService.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()))
            .Returns(fixture.Material);

        var service =
            new SessionAuthorizedVaultKeyRecoveryService(
                recoveryServiceMock.Object,
                session);

        // Act
        VaultKeyRecoveryMaterial returnedMaterial =
            service.Recover(
                CreateManifest(),
                ReadOnlyMemory<byte>.Empty,
                ReadOnlyMemory<byte>.Empty,
                TestContext.Current.CancellationToken);

        try
        {
            // Assert
            Assert.Same(
                fixture.Material,
                returnedMaterial);

            Assert.Equal(
                ApplicationSecuritySessionState.Authenticated,
                session.CurrentSnapshot.State);

            Assert.Equal(
                fixture.DocumentKeyBytes,
                returnedMaterial.DocumentKey.KeyBytes);

            Assert.Equal(
                fixture.DatabaseKeyBytes,
                returnedMaterial.DatabaseKey.KeyBytes);

            recoveryServiceMock.Verify(
                recoveryService => recoveryService.Recover(
                    It.IsAny<VaultBackupManifest>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<ReadOnlyMemory<byte>>(),
                    It.IsAny<CancellationToken>()),
                Times.Once);
        }
        finally
        {
            // Successful return transfers disposal responsibility to the caller.
            returnedMaterial.Dispose();
        }
    }

    /// <summary>
    /// Verifies that recovery material is disposed when the session locks
    /// while the underlying recovery operation is executing.
    /// </summary>
    [Fact]
    public void Recover_WhenSessionLocksDuringRecovery_DeniesAndClearsMaterial()
    {
        // Arrange
        ApplicationSecuritySession session =
            CreateAuthenticatedSession();

        using RecoveryMaterialFixture fixture =
            CreateRecoveryMaterial();

        var recoveryServiceMock =
            new Mock<IVaultKeyRecoveryService>(
                MockBehavior.Strict);

        recoveryServiceMock
            .Setup(recoveryService => recoveryService.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()))
            .Returns(
                () =>
                {
                    // Simulate a session transition before recovery returns.
                    session.Lock();

                    return fixture.Material;
                });

        var service =
            new SessionAuthorizedVaultKeyRecoveryService(
                recoveryServiceMock.Object,
                session);

        // Act
        void act() => service.Recover(
                CreateManifest(),
                ReadOnlyMemory<byte>.Empty,
                ReadOnlyMemory<byte>.Empty,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Throws<UnauthorizedAccessException>(act);

        Assert.Equal(
            ApplicationSecuritySessionState.Locked,
            session.CurrentSnapshot.State);

        AssertFixtureBuffersCleared(
            fixture);
    }

    /// <summary>
    /// Verifies that a lock followed by re-authentication still invalidates
    /// recovery material acquired under the earlier session revision.
    /// </summary>
    [Fact]
    public void Recover_WhenSessionLocksAndReauthenticates_DeniesAndClearsMaterial()
    {
        // Arrange
        ApplicationSecuritySession session =
            CreateAuthenticatedSession();

        long originalRevision =
            session.CurrentSnapshot.Revision;

        using RecoveryMaterialFixture fixture =
            CreateRecoveryMaterial();

        var recoveryServiceMock =
            new Mock<IVaultKeyRecoveryService>(
                MockBehavior.Strict);

        recoveryServiceMock
            .Setup(recoveryService => recoveryService.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()))
            .Returns(
                () =>
                {
                    // A new authenticated revision must not inherit a result
                    // acquired under the previous authenticated revision.
                    session.Lock();

                    Authenticate(session);

                    return fixture.Material;
                });

        var service =
            new SessionAuthorizedVaultKeyRecoveryService(
                recoveryServiceMock.Object,
                session);

        // Act
        void act() => service.Recover(
                CreateManifest(),
                ReadOnlyMemory<byte>.Empty,
                ReadOnlyMemory<byte>.Empty,
                TestContext.Current.CancellationToken);

        // Assert
        Assert.Throws<UnauthorizedAccessException>(act);

        Assert.Equal(
            ApplicationSecuritySessionState.Authenticated,
            session.CurrentSnapshot.State);

        Assert.NotEqual(
            originalRevision,
            session.CurrentSnapshot.Revision);

        AssertFixtureBuffersCleared(
            fixture);
    }

    /// <summary>
    /// Verifies that cancellation observed after the underlying recovery
    /// returns disposes the complete recovery result before propagating.
    /// </summary>
    [Fact]
    public void Recover_WhenCancelledAfterMaterialIsAcquired_ClearsBothKeys()
    {
        // Arrange
        ApplicationSecuritySession session =
            CreateAuthenticatedSession();

        using RecoveryMaterialFixture fixture =
            CreateRecoveryMaterial();

        using var cancellationTokenSource =
            new CancellationTokenSource();

        var recoveryServiceMock =
            new Mock<IVaultKeyRecoveryService>(
                MockBehavior.Strict);

        recoveryServiceMock
            .Setup(recoveryService => recoveryService.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()))
            .Returns(
                () =>
                {
                    // The result has been acquired, but cancellation is
                    // observed by the session boundary before it is returned.
                    cancellationTokenSource.Cancel();

                    return fixture.Material;
                });

        var service =
            new SessionAuthorizedVaultKeyRecoveryService(
                recoveryServiceMock.Object,
                session);

        // Act
        void act() => service.Recover(
                CreateManifest(),
                ReadOnlyMemory<byte>.Empty,
                ReadOnlyMemory<byte>.Empty,
                cancellationTokenSource.Token);

        // Assert
        Assert.Throws<OperationCanceledException>(act);

        AssertFixtureBuffersCleared(
            fixture);
    }

    /// <summary>
    /// Verifies that a token cancelled before recovery prevents invocation
    /// of the underlying recovery service.
    /// </summary>
    [Fact]
    public void Recover_WhenAlreadyCancelled_DoesNotInvokeRecovery()
    {
        // Arrange
        ApplicationSecuritySession session =
            CreateAuthenticatedSession();

        using var cancellationTokenSource =
            new CancellationTokenSource();

        cancellationTokenSource.Cancel();

        var recoveryServiceMock =
            new Mock<IVaultKeyRecoveryService>(
                MockBehavior.Strict);

        var service =
            new SessionAuthorizedVaultKeyRecoveryService(
                recoveryServiceMock.Object,
                session);

        // Act
        void act() => service.Recover(
                CreateManifest(),
                ReadOnlyMemory<byte>.Empty,
                ReadOnlyMemory<byte>.Empty,
                cancellationTokenSource.Token);

        // Assert
        Assert.Throws<OperationCanceledException>(act);

        recoveryServiceMock.Verify(
            recoveryService => recoveryService.Recover(
                It.IsAny<VaultBackupManifest>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<ReadOnlyMemory<byte>>(),
                It.IsAny<CancellationToken>()),
            Times.Never);
    }

    /// <summary>
    /// Creates an application security session and completes authentication.
    /// </summary>
    /// <returns>
    /// A session in the Authenticated state.
    /// </returns>
    private static ApplicationSecuritySession CreateAuthenticatedSession()
    {
        var session =
            new ApplicationSecuritySession();

        Authenticate(session);

        return session;
    }

    /// <summary>
    /// Completes an authentication attempt successfully.
    /// </summary>
    /// <param name="session">
    /// The application security session to authenticate.
    /// </param>
    private static void Authenticate(
        ApplicationSecuritySession session)
    {
        ApplicationSecuritySessionAttempt attempt =
            session.BeginAuthentication();

        Assert.True(
            session.TryCompleteAuthentication(
                attempt,
                ApplicationAuthenticationOutcome.Succeeded));
    }

    /// <summary>
    /// Creates a disposable recovery result with distinct key identities
    /// and independently owned key buffers.
    /// </summary>
    /// <returns>
    /// A fixture retaining references to both original key buffers.
    /// </returns>
    private static RecoveryMaterialFixture CreateRecoveryMaterial()
    {
        byte[] documentKeyBytes =
            RandomNumberGenerator.GetBytes(
                EncryptionKeyMaterial.KeySizeBytes);

        byte[] databaseKeyBytes =
            RandomNumberGenerator.GetBytes(
                EncryptionKeyMaterial.KeySizeBytes);

        var documentKey =
            new EncryptionKeyMaterial(
                documentKeyBytes,
                Guid.NewGuid(),
                keyVersion: 1);

        var databaseKey =
            new EncryptionKeyMaterial(
                databaseKeyBytes,
                Guid.NewGuid(),
                keyVersion: 1);

        var material =
            new VaultKeyRecoveryMaterial(
                documentKey,
                databaseKey);

        return new RecoveryMaterialFixture(
            material,
            documentKeyBytes,
            databaseKeyBytes);
    }

    /// <summary>
    /// Creates a placeholder manifest for tests that mock the inner
    /// recovery service and focus only on session authorization.
    /// </summary>
    /// <returns>
    /// A manifest instance passed unchanged to the mocked service.
    /// </returns>
    private static VaultBackupManifest CreateManifest()
    {
        return new VaultBackupManifest();
    }

    /// <summary>
    /// Verifies that both key buffers owned by the recovery fixture
    /// have been cleared.
    /// </summary>
    /// <param name="fixture">
    /// The fixture whose key buffers are checked.
    /// </param>
    private static void AssertFixtureBuffersCleared(
        RecoveryMaterialFixture fixture)
    {
        Assert.All(
            fixture.DocumentKeyBytes,
            value => Assert.Equal((byte)0, value));

        Assert.All(
            fixture.DatabaseKeyBytes,
            value => Assert.Equal((byte)0, value));
    }

    /// <summary>
    /// Owns a recovery result and retains references to its original
    /// key buffers so tests can verify disposal behavior.
    /// </summary>
    private sealed class RecoveryMaterialFixture : IDisposable
    {
        public RecoveryMaterialFixture(
            VaultKeyRecoveryMaterial material,
            byte[] documentKeyBytes,
            byte[] databaseKeyBytes)
        {
            Material = material;
            DocumentKeyBytes = documentKeyBytes;
            DatabaseKeyBytes = databaseKeyBytes;
        }

        public VaultKeyRecoveryMaterial Material { get; }

        public byte[] DocumentKeyBytes { get; }

        public byte[] DatabaseKeyBytes { get; }

        /// <summary>
        /// Disposes the owned recovery result and clears both key buffers.
        /// </summary>
        public void Dispose()
        {
            Material.Dispose();
        }
    }
}
