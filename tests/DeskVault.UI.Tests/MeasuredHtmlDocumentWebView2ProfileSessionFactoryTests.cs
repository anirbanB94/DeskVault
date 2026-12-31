using DeskVault.UI.Rendering.HtmlDocumentRendering;
using DeskVault.UI.Tests.Diagnostics;
using Microsoft.Web.WebView2.Core;
using Microsoft.Web.WebView2.WinForms;
using System.Diagnostics;
using System.Text.Json;
using WindowsForms = System.Windows.Forms;

namespace DeskVault.UI.Tests;

/// <summary>
/// Verifies that the measured profile-session factory observes real WebView2
/// initialization, navigation completion, and physical profile release.
/// </summary>
public sealed class MeasuredHtmlDocumentWebView2ProfileSessionFactoryTests
{
    /// <summary>
    /// Bounds the readiness wait for the controlled local HTML document.
    /// </summary>
    private static readonly TimeSpan BrowserEventTimeout =
        TimeSpan.FromSeconds(15);

    /// <summary>
    /// Verifies that one real WebView2 session emits all expected lifecycle
    /// phase measurements through the versioned test output contract.
    /// </summary>
    [Fact]
    public async Task Factory_RecordsProfileInitializationNavigationAndDirectoryRelease()
    {
        // Arrange
        var outputHelper = TestContext.Current.TestOutputHelper ??
            throw new InvalidOperationException(
                "xUnit test output is unavailable for this runtime test.");

        var output = new List<string>();

        var diagnostics =
            new UiPerformancePhaseDiagnostics(
                "DeskVault.UI.Tests.MeasuredHtmlDocumentWebView2ProfileSessionFactoryTests",
                nameof(Factory_RecordsProfileInitializationNavigationAndDirectoryRelease),
                output.Add);

        try
        {
            // Act: create and exercise the actual WebView2 runtime on an STA
            // thread with a WinForms message loop.
            await RunOnStaThreadAsync(
                async form =>
                {
                    var webView = new WebView2
                    {
                        Dock = DockStyle.Fill
                    };

                    form.Controls.Add(webView);

                    var measuredFactory =
                        new MeasuredHtmlDocumentWebView2ProfileSessionFactory(
                            diagnostics);

                    try
                    {
                        HtmlDocumentWebView2ProfileSession? profileSession = null;

                        try
                        {
                            profileSession =
                                await measuredFactory.CreateAsync(
                                    webView,
                                    TestContext.Current.CancellationToken);

                            // Keep the real production HTML security policy
                            // in place while exercising the measured navigation.
                            using var securityPolicy =
                                new HtmlDocumentWebView2SecurityPolicy(
                                    profileSession.WebView.CoreWebView2);

                            const string html =
                                """
                                <!DOCTYPE html>
                                <html>
                                <head>
                                    <meta charset="utf-8" />
                                </head>
                                <body>
                                    <p>WebView2 phase diagnostics runtime test.</p>
                                </body>
                                </html>
                                """;

                            securityPolicy.AuthorizeInitialDocumentNavigation();

                            profileSession.WebView.NavigateToString(html);

                            await WaitForDocumentReadyAsync(
                                profileSession.WebView.CoreWebView2);
                        }
                        finally
                        {
                            // The profile session owns the WebView2 control.
                            // Complete its real asynchronous cleanup before
                            // detaching the test-only lifecycle observer.
                            if (profileSession is not null)
                            {
                                await profileSession.DisposeAsync();
                            }
                        }
                    }
                    finally
                    {
                        await measuredFactory.DisposeAsync();
                    }
                });
        }
        finally
        {
            // Flush only after the STA operation and all observer tasks finish.
            diagnostics.Flush();
        }

        // Assert
        Assert.NotEmpty(output);

        // Publish the structured phase records so the TRX artifact retains them.
        foreach (string outputLine in output)
        {
            outputHelper.WriteLine(outputLine);
        }

        var measurements = output
            .Select(ParseMeasurement)
            .ToArray();

        Assert.Contains(
            measurements,
            measurement =>
                measurement.PhaseName == "webview2.profile.initialize");

        Assert.Contains(
            measurements,
            measurement =>
                measurement.PhaseName == "webview2.navigation");

        Assert.Contains(
            measurements,
            measurement =>
                measurement.PhaseName == "webview2.profile.directory-release");

        Assert.All(
            measurements,
            measurement => Assert.Equal(
                "Completed",
                measurement.Outcome));
    }

    /// <summary>
    /// Waits for the controlled local HTML document to reach its rendered state.
    /// </summary>
    /// <param name="coreWebView2">The initialized WebView2 runtime.</param>
    /// <returns>A task representing document readiness.</returns>
    /// <exception cref="TimeoutException">
    /// Thrown when the document does not reach its rendered state.
    /// </exception>
    private static async Task WaitForDocumentReadyAsync(
        CoreWebView2 coreWebView2)
    {
        long startedAt = Stopwatch.GetTimestamp();

        const string readinessScript =
            """
            (() => {
                const body = document.body;

                return document.readyState === "complete"
                    && body !== null
                    && body.innerText.trim().length > 0;
            })()
            """;

        while (Stopwatch.GetElapsedTime(startedAt) < BrowserEventTimeout)
        {
            string readinessResult =
                await coreWebView2.ExecuteScriptAsync(
                    readinessScript);

            if (string.Equals(
                    readinessResult,
                    "true",
                    StringComparison.Ordinal))
            {
                return;
            }

            await Task.Delay(50);
        }

        throw new TimeoutException(
            "The controlled WebView2 document did not reach the expected rendered state.");
    }

    /// <summary>
    /// Parses one versioned phase measurement emitted by the test recorder.
    /// </summary>
    /// <param name="line">The complete diagnostic output line.</param>
    /// <returns>The phase name and controlled operation outcome.</returns>
    private static (string PhaseName, string Outcome) ParseMeasurement(
        string line)
    {
        Assert.StartsWith(
            UiPerformancePhaseDiagnostics.OutputPrefix,
            line,
            StringComparison.Ordinal);

        string json = line[
            UiPerformancePhaseDiagnostics.OutputPrefix.Length..];

        using JsonDocument document =
            JsonDocument.Parse(json);

        return (
            document.RootElement
                .GetProperty("phaseName")
                .GetString()!,
            document.RootElement
                .GetProperty("outcome")
                .GetString()!);
    }

    /// <summary>
    /// Runs a test body on a dedicated STA thread with a WinForms message loop.
    /// </summary>
    /// <param name="testBody">The asynchronous body to execute on the form thread.</param>
    /// <returns>A task representing the STA test execution.</returns>
    private static Task RunOnStaThreadAsync(
        Func<Form, Task> testBody)
    {
        // The STA runner signals completion only; it does not return a result.
        var completion =
            new TaskCompletionSource(
                TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(
            () =>
            {
                try
                {
                    using var form = new Form
                    {
                        Width = 900,
                        Height = 650,
                        ShowInTaskbar = false,
                        StartPosition = FormStartPosition.Manual,
                        Location = new Point(-2000, -2000)
                    };

                    form.Shown +=
                        async (_, _) =>
                        {
                            try
                            {
                                await testBody(form);
                                completion.TrySetResult();
                            }
                            catch (Exception exception)
                            {
                                completion.TrySetException(exception);
                            }
                            finally
                            {
                                form.Close();
                            }
                        };

                    WindowsForms.Application.Run(form);
                }
                catch (Exception exception)
                {
                    completion.TrySetException(exception);
                }
            })
        {
            IsBackground = true
        };

        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        return completion.Task.WaitAsync(
            TimeSpan.FromSeconds(60));
    }
}
