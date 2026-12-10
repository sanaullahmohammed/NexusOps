namespace NexusOps.IntegrationTests;

/// <summary>
/// One <see cref="WorkflowOrchestratorFixture"/> for every integration test class (feature 028): the
/// saga scenarios, the bus refusal tests and the user checks all talk to the same real broker, and
/// booting the whole topology once per class would repeat a multi-minute startup. Test parallelism is
/// off assembly-wide (<c>AssemblyInfo.cs</c>), so the classes in this collection run one after another.
/// </summary>
[CollectionDefinition(Name)]
public sealed class IntegrationCollection : ICollectionFixture<WorkflowOrchestratorFixture>
{
    public const string Name = "NexusOps integration topology";
}
