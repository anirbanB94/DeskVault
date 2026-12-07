using Microsoft.Extensions.DependencyInjection;

namespace DeskVault.Integration.Tests;

/// <summary>
/// Verifies deterministic provider disposal and bounded workspace cleanup
/// in the shared encrypted active-vault test environment.
/// </summary>
public sealed class EncryptedActiveVaultTestEnvironmentCleanupTests
{
    /// <summary>
    /// Verifies that a provider disposal failure does not prevent earlier
    /// providers from being disposed or the shared workspace from being removed.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhenProviderDisposalFails_ContinuesReverseOrderAndRemovesWorkspace()
    {
        // Arrange
        var disposalOrder = new List<string>();
        var environment = new EncryptedActiveVaultTestEnvironment();

        string rootDirectory = environment.RootDirectory;

        ServiceProvider firstProvider = CreateProvider(
            environment,
            "first",
            disposalOrder,
            shouldThrow: false);

        ServiceProvider secondProvider = CreateProvider(
            environment,
            "second",
            disposalOrder,
            shouldThrow: true);

        Assert.NotSame(firstProvider, secondProvider);

        // Act
        Exception? disposalException =
            await Record.ExceptionAsync(
                () => environment.DisposeAsync().AsTask());

        // Assert
        Assert.NotNull(disposalException);

        Assert.Equal(
            ["second", "first"],
            disposalOrder);

        Assert.Contains(
            "second provider disposal failed",
            disposalException.ToString(),
            StringComparison.OrdinalIgnoreCase);

        Assert.False(
            Directory.Exists(rootDirectory),
            "The workspace must be removed even when a provider fails to dispose.");
    }

    /// <summary>
    /// Verifies that failures from multiple providers are retained while
    /// every provider is still attempted in reverse creation order.
    /// </summary>
    [Fact]
    public async Task DisposeAsync_WhenMultipleProvidersFail_RetainsEveryFailureAndRemovesWorkspace()
    {
        // Arrange
        var disposalOrder = new List<string>();
        var environment = new EncryptedActiveVaultTestEnvironment();

        string rootDirectory = environment.RootDirectory;

        CreateProvider(
            environment,
            "first",
            disposalOrder,
            shouldThrow: true);

        CreateProvider(
            environment,
            "second",
            disposalOrder,
            shouldThrow: true);

        // Act
        Exception? disposalException =
            await Record.ExceptionAsync(
                () => environment.DisposeAsync().AsTask());

        // Assert
        Assert.NotNull(disposalException);

        Assert.Equal(
            ["second", "first"],
            disposalOrder);

        Assert.Contains(
            "second provider disposal failed",
            disposalException.ToString(),
            StringComparison.OrdinalIgnoreCase);

        Assert.Contains(
            "first provider disposal failed",
            disposalException.ToString(),
            StringComparison.OrdinalIgnoreCase);

        Assert.False(
            Directory.Exists(rootDirectory),
            "The workspace must be removed after all provider disposal attempts.");
    }

    /// <summary>
    /// Creates and initializes a provider-owned asynchronous disposal probe.
    /// Resolving the probe ensures that the dependency-injection container owns it.
    /// </summary>
    private static ServiceProvider CreateProvider(
        EncryptedActiveVaultTestEnvironment environment,
        string providerName,
        List<string> disposalOrder,
        bool shouldThrow)
    {
        ServiceProvider serviceProvider =
            environment.CreateServiceProvider(
                services =>
                {
                    services.AddSingleton<DisposalProbe>(
                        _ => new DisposalProbe(
                            providerName,
                            disposalOrder,
                            shouldThrow));
                });

        _ = serviceProvider.GetRequiredService<DisposalProbe>();

        return serviceProvider;
    }

    /// <summary>
    /// Records disposal order and optionally reports a simulated cleanup failure.
    /// </summary>
    private sealed class DisposalProbe : IAsyncDisposable
    {
        private readonly string _providerName;
        private readonly List<string> _disposalOrder;
        private readonly bool _shouldThrow;

        /// <summary>
        /// Creates a disposal probe for one service provider.
        /// </summary>
        public DisposalProbe(
            string providerName,
            List<string> disposalOrder,
            bool shouldThrow)
        {
            _providerName = providerName;
            _disposalOrder = disposalOrder;
            _shouldThrow = shouldThrow;
        }

        /// <summary>
        /// Records the disposal attempt and optionally returns a failed operation.
        /// </summary>
        public ValueTask DisposeAsync()
        {
            _disposalOrder.Add(
                _providerName);

            if (_shouldThrow)
            {
                return ValueTask.FromException(
                    new InvalidOperationException(
                        $"{_providerName} provider disposal failed."));
            }

            return ValueTask.CompletedTask;
        }
    }
}