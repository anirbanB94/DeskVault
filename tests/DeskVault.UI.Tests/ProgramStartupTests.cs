using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.UI.Resources;
using Microsoft.Extensions.Hosting;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies safe startup host construction and fail-closed vault-admission
/// failure presentation.
/// </summary>
public sealed class ProgramStartupTests
{
    /// <summary>
    /// Verifies a typed blocked-startup observation selects its controlled
    /// user-facing message.
    /// </summary>
    [Fact]
    public void GetVaultStartupFailureMessage_WhenRecoveryIsBlocked_ReturnsControlledMessage()
    {
        // Arrange
        var reader = new TestVaultStartupObservationReader(
        [
            new VaultStartupObservation(
                VaultStartupObservationCode.StartupRecoveryBlocked)
        ]);

        // Act
        string message =
            DeskVault.UI.Program.GetVaultStartupFailureMessage(reader);

        // Assert
        Assert.Equal(
            UiMessages.VaultStartupRecoveryBlockedMessage,
            message);
    }

    /// <summary>
    /// Verifies successful lifecycle observations do not become a
    /// startup-blocked health diagnosis.
    /// </summary>
    [Fact]
    public void GetVaultStartupFailureMessage_WhenNoBlockingObservationExists_ReturnsGenericFallback()
    {
        // Arrange
        var reader = new TestVaultStartupObservationReader(
        [
            new VaultStartupObservation(
                VaultStartupObservationCode.MigrationCompleted)
        ]);

        // Act
        string message =
            DeskVault.UI.Program.GetVaultStartupFailureMessage(reader);

        // Assert
        Assert.Equal(
            UiMessages.VaultStartupVerificationUnavailableMessage,
            message);
    }

    /// <summary>
    /// Verifies the generic fallback is used when the observation reader
    /// is unavailable.
    /// </summary>
    [Fact]
    public void GetVaultStartupFailureMessage_WhenReaderIsUnavailable_ReturnsGenericFallback()
    {
        // Act
        string message =
            DeskVault.UI.Program.GetVaultStartupFailureMessage(null);

        // Assert
        Assert.Equal(
            UiMessages.VaultStartupVerificationUnavailableMessage,
            message);
    }

    /// <summary>
    /// Verifies an observation-reader failure cannot expose arbitrary
    /// exception details in the startup message.
    /// </summary>
    [Fact]
    public void GetVaultStartupFailureMessage_WhenReaderThrows_DoesNotExposeFailureDetails()
    {
        // Arrange
        const string failureSentinel =
            "PBI212_STARTUP_OBSERVATION_FAILURE_SENTINEL";

        var reader = new TestVaultStartupObservationReader(
            [],
            new InvalidOperationException(failureSentinel));

        // Act
        string message =
            DeskVault.UI.Program.GetVaultStartupFailureMessage(reader);

        // Assert
        Assert.Equal(
            UiMessages.VaultStartupVerificationUnavailableMessage,
            message);

        Assert.DoesNotContain(
            failureSentinel,
            message,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies host-construction failure produces a safe error and does
    /// not expose raw exception details.
    /// </summary>
    [Fact]
    public void TryBuildHost_WhenHostConstructionFails_ShowsSafeStartupErrorAndReturnsNull()
    {
        // Arrange
        const string failureSentinel =
            "PBI190_AUTOMATIC_LOCK_CONFIGURATION_FAILURE_SENTINEL";

        int buildAttempts = 0;
        string? displayedMessage = null;
        string? displayedTitle = null;

        // Act
        IHost? host = DeskVault.UI.Program.TryBuildHost(
            () =>
            {
                buildAttempts++;

                throw new InvalidOperationException(failureSentinel);
            },
            (message, title) =>
            {
                displayedMessage = message;
                displayedTitle = title;
            });

        // Assert
        Assert.Null(host);
        Assert.Equal(1, buildAttempts);

        Assert.Equal(
            UiMessages.UnableToInitializeStartupConfiguration,
            displayedMessage);

        Assert.Equal(
            UiMessages.StartupConfigurationFailedTitle,
            displayedTitle);

        Assert.DoesNotContain(
            failureSentinel,
            displayedMessage,
            StringComparison.Ordinal);

        Assert.Contains(
            "Security:AutomaticLock:Enabled",
            displayedMessage,
            StringComparison.Ordinal);

        Assert.Contains(
            "Security:AutomaticLock:InactivityTimeoutMinutes",
            displayedMessage,
            StringComparison.Ordinal);
    }

    /// <summary>
    /// Verifies successful host construction returns the same host without
    /// displaying a startup error.
    /// </summary>
    [Fact]
    public void TryBuildHost_WhenHostConstructionSucceeds_ReturnsHostWithoutShowingError()
    {
        // Arrange
        using IHost expectedHost =
            Host.CreateApplicationBuilder().Build();

        bool startupErrorShown = false;

        // Act
        IHost? actualHost = DeskVault.UI.Program.TryBuildHost(
            () => expectedHost,
            (_, _) => startupErrorShown = true);

        // Assert
        Assert.Same(expectedHost, actualHost);
        Assert.False(startupErrorShown);
    }

    /// <summary>
    /// Provides deterministic process-local startup-observation snapshots
    /// for startup-presentation tests.
    /// </summary>
    private sealed class TestVaultStartupObservationReader :
        IVaultStartupObservationReader
    {
        /// <summary>Stores the controlled observations returned to the caller.</summary>
        private readonly IReadOnlyList<VaultStartupObservation> _observations;

        /// <summary>Stores an optional controlled read failure for fallback tests.</summary>
        private readonly Exception? _readFailure;

        /// <summary>
        /// Initializes a test reader with an observation snapshot and an optional
        /// read failure.
        /// </summary>
        /// <param name="observations">The observations returned by the reader.</param>
        /// <param name="readFailure">An optional failure raised by the read operation.</param>
        public TestVaultStartupObservationReader(
            IReadOnlyList<VaultStartupObservation> observations,
            Exception? readFailure = null)
        {
            ArgumentNullException.ThrowIfNull(observations);

            _observations = observations;
            _readFailure = readFailure;
        }

        /// <inheritdoc />
        public IReadOnlyList<VaultStartupObservation> ReadAll()
        {
            if (_readFailure is not null)
            {
                throw _readFailure;
            }

            return _observations;
        }
    }
}