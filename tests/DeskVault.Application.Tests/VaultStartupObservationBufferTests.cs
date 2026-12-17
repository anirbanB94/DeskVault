using DeskVault.Application.Interfaces;
using DeskVault.Application.Vaults.Queries.AssessVaultHealth;
using Microsoft.Extensions.DependencyInjection;

namespace DeskVault.Application.Tests;

/// <summary>
/// Verifies the immutable startup-observation contract, bounded in-memory
/// buffer behavior, and Application dependency-injection composition.
/// </summary>
public sealed class VaultStartupObservationBufferTests
{
    /// <summary>
    /// Verifies that every supported controlled lifecycle outcome can be represented.
    /// </summary>
    /// <param name="code">The supported lifecycle outcome code.</param>
    [Theory]
    [InlineData(VaultStartupObservationCode.MigrationCompleted)]
    [InlineData(VaultStartupObservationCode.InterruptedRestoreRollbackCompleted)]
    [InlineData(VaultStartupObservationCode.RestorePreparationCleanupCompleted)]
    [InlineData(VaultStartupObservationCode.RestoreTerminalCleanupCompleted)]
    [InlineData(VaultStartupObservationCode.StartupRecoveryBlocked)]
    public void Constructor_WhenCodeIsDefined_CreatesImmutableObservation(
        VaultStartupObservationCode code)
    {
        // Arrange
        // The supplied code is one of the explicitly supported lifecycle outcomes.

        // Act
        VaultStartupObservation observation =
            new(code);

        // Assert
        Assert.Equal(code, observation.Code);
    }

    /// <summary>
    /// Verifies that an undefined code cannot enter the startup-observation contract.
    /// </summary>
    [Fact]
    public void Constructor_WhenCodeIsUndefined_ThrowsArgumentOutOfRangeException()
    {
        // Arrange
        VaultStartupObservationCode undefinedCode =
            (VaultStartupObservationCode)999;

        // Act
        void act()
        {
            _ = new VaultStartupObservation(undefinedCode);
        }

        // Assert
        ArgumentOutOfRangeException exception =
            Assert.Throws<ArgumentOutOfRangeException>(act);

        Assert.Equal("code", exception.ParamName);
    }

    /// <summary>
    /// Verifies that a new buffer initially exposes no observations.
    /// </summary>
    [Fact]
    public void ReadAll_WhenBufferIsEmpty_ReturnsEmptySnapshot()
    {
        // Arrange
        var buffer =
            new VaultStartupObservationBuffer();

        // Act
        IReadOnlyList<VaultStartupObservation> observations =
            buffer.ReadAll();

        // Assert
        Assert.Empty(observations);
    }

    /// <summary>
    /// Verifies that publishing a null observation is rejected.
    /// </summary>
    [Fact]
    public void Publish_WhenObservationIsNull_ThrowsArgumentNullException()
    {
        // Arrange
        var buffer =
            new VaultStartupObservationBuffer();

        // Act
        void act()
        {
            buffer.Publish(null!);
        }

        // Assert
        Assert.Throws<ArgumentNullException>(act);
    }

    /// <summary>
    /// Verifies that observations are returned in their publication order.
    /// </summary>
    [Fact]
    public void ReadAll_WhenObservationsArePublished_PreservesPublicationOrder()
    {
        // Arrange
        var buffer =
            new VaultStartupObservationBuffer();

        VaultStartupObservation[] publishedObservations =
        [
            new(VaultStartupObservationCode.MigrationCompleted),
            new(VaultStartupObservationCode.InterruptedRestoreRollbackCompleted),
            new(VaultStartupObservationCode.StartupRecoveryBlocked)
        ];

        // Act
        foreach (VaultStartupObservation observation in publishedObservations)
        {
            buffer.Publish(observation);
        }

        IReadOnlyList<VaultStartupObservation> actual =
            buffer.ReadAll();

        // Assert
        Assert.Equal(
            publishedObservations.Select(static observation => observation.Code),
            actual.Select(static observation => observation.Code));
    }

    /// <summary>
    /// Verifies that an earlier read remains a stable snapshot after a later publication.
    /// </summary>
    [Fact]
    public void ReadAll_WhenLaterObservationIsPublished_PreservesEarlierSnapshot()
    {
        // Arrange
        var buffer =
            new VaultStartupObservationBuffer();

        buffer.Publish(
            new VaultStartupObservation(
                VaultStartupObservationCode.MigrationCompleted));

        IReadOnlyList<VaultStartupObservation> earlierSnapshot =
            buffer.ReadAll();

        // Act
        buffer.Publish(
            new VaultStartupObservation(
                VaultStartupObservationCode.RestoreTerminalCleanupCompleted));

        IReadOnlyList<VaultStartupObservation> laterSnapshot =
            buffer.ReadAll();

        // Assert
        VaultStartupObservation earlierObservation = Assert.Single(earlierSnapshot);
        Assert.Equal(2, laterSnapshot.Count);

        Assert.Equal(
            VaultStartupObservationCode.MigrationCompleted,
            earlierObservation.Code);
    }

    /// <summary>
    /// Verifies that callers cannot mutate a snapshot returned by the buffer.
    /// </summary>
    [Fact]
    public void ReadAll_WhenSnapshotIsExposed_PreventsCallerMutation()
    {
        // Arrange
        var buffer =
            new VaultStartupObservationBuffer();

        buffer.Publish(
            new VaultStartupObservation(
                VaultStartupObservationCode.MigrationCompleted));

        IReadOnlyList<VaultStartupObservation> snapshot =
            buffer.ReadAll();

        ICollection<VaultStartupObservation> collection =
            (ICollection<VaultStartupObservation>)snapshot;

        // Act
        // Assert
        Assert.Throws<NotSupportedException>(
            () => collection.Clear());

        Assert.Single(buffer.ReadAll());
    }

    /// <summary>
    /// Verifies that publishing beyond the fixed capacity evicts the oldest
    /// observations and retains the newest outcomes in publication order.
    /// </summary>
    [Fact]
    public void Publish_WhenCapacityIsExceeded_EvictsOldestObservations()
    {
        // Arrange
        var buffer =
            new VaultStartupObservationBuffer();

        const int overflowCount = 3;

        VaultStartupObservation[] publishedObservations =
            [.. Enumerable
                .Range(
                    0,
                    VaultStartupObservationBuffer.MaximumObservationCount +
                    overflowCount)
                .Select(
                    index =>
                        new VaultStartupObservation(
                            GetObservationCode(index)))];

        // Act
        foreach (VaultStartupObservation observation in publishedObservations)
        {
            buffer.Publish(observation);
        }

        IReadOnlyList<VaultStartupObservation> actual =
            buffer.ReadAll();

        // Assert
        Assert.Equal(
            VaultStartupObservationBuffer.MaximumObservationCount,
            actual.Count);

        Assert.Equal(
            publishedObservations
                .Skip(overflowCount)
                .Select(static observation => observation.Code),
            actual.Select(static observation => observation.Code));
    }

    /// <summary>
    /// Verifies that concurrent publishers cannot exceed the fixed buffer
    /// capacity or introduce undefined observation values.
    /// </summary>
    [Fact]
    public void Publish_WhenCalledConcurrently_RemainsBoundedAndValid()
    {
        // Arrange
        var buffer =
            new VaultStartupObservationBuffer();

        int publicationCount =
            VaultStartupObservationBuffer.MaximumObservationCount * 8;

        // Act
        Parallel.For(
            0,
            publicationCount,
            index =>
                buffer.Publish(
                    new VaultStartupObservation(
                        GetObservationCode(index))));

        IReadOnlyList<VaultStartupObservation> actual =
            buffer.ReadAll();

        // Assert
        Assert.Equal(
            VaultStartupObservationBuffer.MaximumObservationCount,
            actual.Count);

        Assert.All(
            actual,
            observation =>
                Assert.True(
                    Enum.IsDefined(observation.Code)));
    }

    /// <summary>
    /// Verifies that concurrent publication and snapshot reads remain
    /// thread-safe, bounded, and stable after subsequent publications.
    /// </summary>
    [Fact]
    public async Task PublishAndReadAll_WhenCalledConcurrently_RemainsBoundedAndThreadSafe()
    {
        // Arrange
        var buffer =
            new VaultStartupObservationBuffer();

        const int writerCount = 3;
        const int readerCount = 3;
        const int operationsPerWorker = 512;

        var snapshots =
            new System.Collections.Concurrent.ConcurrentBag<
                IReadOnlyList<VaultStartupObservation>>();

        var startGate =
            new TaskCompletionSource<bool>(
                TaskCreationOptions.RunContinuationsAsynchronously);

        Task[] writers =
            [.. Enumerable
                .Range(0, writerCount)
                .Select(
                    workerIndex =>
                        Task.Run(
                            async () =>
                            {
                                await startGate.Task;

                                for (int index = 0;
                                    index < operationsPerWorker;
                                    index++)
                                {
                                    int publicationIndex =
                                        workerIndex * operationsPerWorker +
                                        index;

                                    buffer.Publish(
                                        new VaultStartupObservation(
                                            GetObservationCode(publicationIndex)));
                                }
                            }))];

        Task[] readers =
            [.. Enumerable
                .Range(0, readerCount)
                .Select(
                    _ =>
                        Task.Run(
                            async () =>
                            {
                                await startGate.Task;

                                for (int index = 0;
                                    index < operationsPerWorker;
                                    index++)
                                {
                                    IReadOnlyList<VaultStartupObservation> snapshot =
                                        buffer.ReadAll();

                                    snapshots.Add(snapshot);
                                }
                            }))];

        // Act
        startGate.SetResult(true);

        await Task.WhenAll(
            writers.Concat(readers));

        IReadOnlyList<VaultStartupObservation> finalSnapshot =
            buffer.ReadAll();

        // Assert
        Assert.Equal(
            readerCount * operationsPerWorker,
            snapshots.Count);

        Assert.All(
            snapshots,
            snapshot =>
            {
                Assert.InRange(
                    snapshot.Count,
                    0,
                    VaultStartupObservationBuffer.MaximumObservationCount);

                Assert.All(
                    snapshot,
                    observation =>
                        Assert.True(
                            Enum.IsDefined(observation.Code)));
            });

        Assert.Equal(
            VaultStartupObservationBuffer.MaximumObservationCount,
            finalSnapshot.Count);

        Assert.All(
            finalSnapshot,
            observation =>
                Assert.True(
                    Enum.IsDefined(observation.Code)));
    }

    /// <summary>
    /// Verifies that Application composition exposes one shared bounded buffer
    /// through both startup-observation contracts.
    /// </summary>
    [Fact]
    public void AddApplication_RegistersOneSharedStartupObservationBuffer()
    {
        // Arrange
        var services =
            new ServiceCollection();

        services.AddApplication();

        // Act
        using ServiceProvider serviceProvider =
            services.BuildServiceProvider();

        IVaultStartupObservationPublisher publisher =
            serviceProvider.GetRequiredService<IVaultStartupObservationPublisher>();

        IVaultStartupObservationReader reader =
            serviceProvider.GetRequiredService<IVaultStartupObservationReader>();

        VaultStartupObservationBuffer buffer =
            serviceProvider.GetRequiredService<VaultStartupObservationBuffer>();

        // Assert
        Assert.Same(publisher, reader);
        Assert.Same(buffer, publisher);

        Assert.IsType<VaultStartupObservationBuffer>(publisher);

        Assert.Contains(
            services,
            descriptor =>
                descriptor.ServiceType ==
                    typeof(VaultStartupObservationBuffer)
                && descriptor.ImplementationType ==
                    typeof(VaultStartupObservationBuffer)
                && descriptor.Lifetime ==
                    ServiceLifetime.Singleton);

        Assert.Contains(
            services,
            descriptor =>
                descriptor.ServiceType ==
                    typeof(IVaultStartupObservationPublisher)
                && descriptor.ImplementationFactory is not null
                && descriptor.Lifetime ==
                    ServiceLifetime.Singleton);

        Assert.Contains(
            services,
            descriptor =>
                descriptor.ServiceType ==
                    typeof(IVaultStartupObservationReader)
                && descriptor.ImplementationFactory is not null
                && descriptor.Lifetime ==
                    ServiceLifetime.Singleton);

        publisher.Publish(
            new VaultStartupObservation(
                VaultStartupObservationCode.MigrationCompleted));

        Assert.Single(reader.ReadAll());
    }

    /// <summary>
    /// Selects a supported observation code by a deterministic index for buffer tests.
    /// </summary>
    /// <param name="index">The zero-based index used to select a code.</param>
    /// <returns>A supported startup observation code.</returns>
    private static VaultStartupObservationCode GetObservationCode(int index)
    {
        VaultStartupObservationCode[] supportedCodes =
            Enum.GetValues<VaultStartupObservationCode>();

        return supportedCodes[index % supportedCodes.Length];
    }
}
