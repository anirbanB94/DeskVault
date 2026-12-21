using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using DeskVault.Shared.Extensions;
using DeskVault.Shared.Resources;
using DeskVault.UI.Forms;
using DeskVault.UI.Hosting;
using DeskVault.UI.Resources;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Serilog;
using System.Diagnostics;
using WindowsForms = System.Windows.Forms;

namespace DeskVault.UI;

/// <summary>
/// Provides the STA process entry point and safe startup-failure
/// presentation for DeskVault.
/// </summary>
internal static class Program
{
    /// <summary>
    /// Starts the application host, establishes authenticated vault startup
    /// admission, and exposes MainForm only after initialization succeeds.
    /// </summary>
    [STAThread]
    static void Main()
    {
        ApplicationConfiguration.Initialize();

        IHost? host = TryBuildHost(
            HostConfigurator.Build,
            static (message, title) =>
            {
                WindowsForms.MessageBox.Show(
                    message,
                    title,
                    WindowsForms.MessageBoxButtons.OK,
                    WindowsForms.MessageBoxIcon.Error);
            });

        if (host is null)
        {
            return;
        }

        var hostLifetime = new DeskVaultHostLifetime(host);

        try
        {
            // Start all hosted services before startup authentication.
            // Keep Main synchronous so execution remains on the STA thread.
            hostLifetime
                .StartAsync()
                .GetAwaiter()
                .GetResult();

            WindowsForms.DialogResult authenticationResult;

            using (var startupAuthenticationForm =
                host.Services.GetRequiredService<StartupAuthenticationForm>())
            {
                authenticationResult =
                    startupAuthenticationForm.ShowDialog();
            }

            if (authenticationResult != WindowsForms.DialogResult.OK)
            {
                return;
            }

            var startupCoordinator =
                host.Services.GetRequiredService<DeskVaultStartupCoordinator>();

            try
            {
                startupCoordinator
                    .InitializeDatabaseAsync()
                    .GetAwaiter()
                    .GetResult();
            }
            catch (Exception ex)
            {
                Log.Error(
                    "{SafeMessage} OperationCode={OperationCode} FailureType={FailureType} FailureCategory={FailureCategory}.",
                    Shared.Resources.LogMessages.DatabaseInitializationFailed,
                    DiagnosticOperationCodes.DatabaseInitializationFailure,
                    ex.GetType().Name,
                    DiagnosticFailureClassifier.Classify(ex));

                // Only controlled process-local observations may refine the
                // startup-blocked message. Never inspect exception.Message.
                string startupFailureMessage =
                    GetVaultStartupFailureMessage(
                        host.Services.GetService<IVaultStartupObservationReader>());

                WindowsForms.MessageBox.Show(
                    startupFailureMessage,
                    UiMessages.VaultStartupFailedTitle,
                    WindowsForms.MessageBoxButtons.OK,
                    WindowsForms.MessageBoxIcon.Error);

                return;
            }

            Log.Information(Resources.LogMessages.ApplicationStarting);

            var mainForm =
                host.Services.GetRequiredService<MainForm>();

            WindowsForms.Application.Run(mainForm);
        }
        finally
        {
            try
            {
                // Covers startup cancellation, startup/database failure,
                // normal WinForms shutdown, and exceptions.
                hostLifetime
                    .DisposeAsync()
                    .AsTask()
                    .GetAwaiter()
                    .GetResult();
            }
            finally
            {
                Log.CloseAndFlush();
            }
        }
    }

    /// <summary>
    /// Selects a safe startup-failure message using only controlled
    /// process-local startup observations.
    /// </summary>
    /// <param name="startupObservationReader">
    /// The Application observation reader, or null when unavailable.
    /// </param>
    /// <returns>A safe message suitable for display before MainForm is exposed.</returns>
    internal static string GetVaultStartupFailureMessage(
        IVaultStartupObservationReader? startupObservationReader)
    {
        const string genericMessage =
            UiMessages.VaultStartupVerificationUnavailableMessage;

        if (startupObservationReader is null)
        {
            return genericMessage;
        }

        try
        {
            IReadOnlyList<VaultStartupObservation>? observations =
                startupObservationReader.ReadAll();

            if (observations is null)
            {
                return genericMessage;
            }

            foreach (VaultStartupObservation observation in observations)
            {
                if (observation is not null &&
                    observation.Code ==
                        VaultStartupObservationCode.StartupRecoveryBlocked)
                {
                    return UiMessages.VaultStartupRecoveryBlockedMessage;
                }
            }

            return genericMessage;
        }
        catch (Exception observationReadException)
        {
            // Observation retrieval is diagnostic-only. Its failure must not
            // replace the original startup failure or expose its message.
            Trace.TraceWarning(
                "DeskVault startup observation retrieval failed. FailureType={0}",
                observationReadException.GetType().Name);

            return genericMessage;
        }
    }

    /// <summary>
    /// Attempts to build the configured application host and presents a
    /// controlled startup error when host construction fails.
    /// </summary>
    /// <param name="buildHost">Creates the configured application host.</param>
    /// <param name="showStartupError">Displays the controlled startup error.</param>
    /// <returns>The created host, or null when construction fails.</returns>
    /// <exception cref="ArgumentNullException">
    /// Thrown when either supplied delegate is null.
    /// </exception>
    internal static IHost? TryBuildHost(
        Func<IHost> buildHost,
        Action<string, string> showStartupError)
    {
        ArgumentNullException.ThrowIfNull(buildHost);
        ArgumentNullException.ThrowIfNull(showStartupError);

        try
        {
            return buildHost();
        }
        catch (Exception exception)
        {
            // Host construction occurs before the production host and its
            // configured logger are available. Record only the exception
            // type and show a safe, actionable message to the user.
            Trace.TraceError(
                "DeskVault host construction failed. FailureType={0}",
                exception.GetType().Name);

            showStartupError(
                UiMessages.UnableToInitializeStartupConfiguration,
                UiMessages.StartupConfigurationFailedTitle);

            return null;
        }
    }
}
