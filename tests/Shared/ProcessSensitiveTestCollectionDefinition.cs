namespace DeskVault.Tests.ProcessHosting;

/// <summary>
/// Defines the isolated xUnit collection for tests that start or coordinate
/// external operating-system processes.
/// </summary>
/// <remarks>
/// Tests in this collection do not execute alongside other xUnit collections.
/// Independent test collections retain their existing parallel execution.
/// </remarks>
[CollectionDefinition(CollectionName, DisableParallelization = true)]
public sealed class ProcessSensitiveTestCollectionDefinition
{
    /// <summary>
    /// Identifies the process-sensitive test collection shared by test assemblies.
    /// </summary>
    public const string CollectionName =
        "DeskVault process-sensitive tests";
}
