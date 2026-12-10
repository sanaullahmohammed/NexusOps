using System.Text.RegularExpressions;
using NexusOps.Contracts.Bus;
using NexusOps.Messaging.BusTopology;

namespace NexusOps.Tests.Bus;

/// <summary>
/// Story 1 (feature 028): execution, compensation, restock and notification messages are accepted only
/// from <c>workflow-orchestrator</c>, however they are sent.
/// </summary>
public sealed class ExecutionRightsTests
{
    private static readonly IReadOnlyDictionary<string, ParticipantRights> Rights = RightsGenerator.Generate(BusDeclaration.Routes);

    private static IReadOnlyList<string> WritersOf(string name) =>
        Rights.Where(p => Regex.IsMatch(name, p.Value.Write)).Select(p => p.Key).ToList();

    private static readonly MessageRoute[] ExecutionRoutes =
        BusDeclaration.Routes.Where(r => r.TrustClass == TrustClass.Execution).ToArray();

    [Fact]
    public void The_four_execution_types_are_declared()
    {
        Assert.Equal(
            ["CompensateOrderMutation", "ExecuteInventoryRestock", "ExecuteOrderMutation", "NotificationRequested"],
            ExecutionRoutes.Select(r => r.MessageType.Name).Order().ToArray());
    }

    [Fact]
    public void Only_the_orchestrator_can_write_an_execution_exchange()
    {
        foreach (var route in ExecutionRoutes)
        {
            Assert.Equal([BusParticipant.WorkflowOrchestrator], WritersOf(route.EntityName));
        }
    }

    [Fact]
    public void Nobody_can_write_the_default_exchange()
    {
        Assert.Empty(WritersOf("amq.default"));
    }

    [Fact]
    public void Only_the_owner_can_write_an_execution_consumers_endpoint()
    {
        var endpoints = ExecutionRoutes.SelectMany(r => r.Consumers).DistinctBy(c => c.Name).ToList();

        Assert.Equal(
            ["CompensateOrderMutation", "ExecuteInventoryRestock", "ExecuteOrderMutation", BusDeclaration.NotificationQueue],
            endpoints.Select(e => e.Name).Order().ToArray());

        foreach (var endpoint in endpoints)
        {
            // An exchange-to-exchange bind into the endpoint needs write on it, so this closes that route too.
            Assert.Equal([endpoint.Owner], WritersOf(endpoint.Name));
        }
    }
}
