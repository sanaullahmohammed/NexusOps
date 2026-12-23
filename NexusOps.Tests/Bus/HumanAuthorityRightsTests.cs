using System.Text.RegularExpressions;
using NexusOps.Contracts.Bus;
using NexusOps.Messaging.BusTopology;

namespace NexusOps.Tests.Bus;

/// <summary>
/// Story 2 (feature 028): requests and decisions, which carry a requester or decider identity, are
/// accepted only from <c>agent-host</c>.
/// </summary>
public sealed class HumanAuthorityRightsTests
{
    private static readonly IReadOnlyDictionary<string, ParticipantRights> Rights = RightsGenerator.Generate(BusDeclaration.Routes);

    private static readonly MessageRoute[] HumanRoutes =
        BusDeclaration.Routes.Where(r => r.TrustClass == TrustClass.HumanAuthority).ToArray();

    private static bool CanWrite(string participant, string name) => Regex.IsMatch(name, Rights[participant].Write);

    [Fact]
    public void The_six_human_authority_types_are_declared()
    {
        Assert.Equal(
            ["ApproveOrderAction", "InvestigateOrderRootCause", "ListPendingOrderActions", "RejectOrderAction", "RequestOrderCancellation", "RequestOrderRefund"],
            HumanRoutes.Select(r => r.MessageType.Name).Order().ToArray());
    }

    [Fact]
    public void Only_the_agent_host_can_write_a_human_authority_exchange()
    {
        foreach (var route in HumanRoutes)
        {
            var writers = Rights.Keys.Where(p => CanWrite(p, route.EntityName)).ToList();

            Assert.Equal([BusParticipant.AgentHost], writers);
        }
    }

    [Fact]
    public void The_orchestrator_cannot_state_a_requester_or_a_decider()
    {
        // The most privileged other participant: it holds the execution rights, and still no authority.
        foreach (var route in HumanRoutes)
        {
            Assert.False(CanWrite(BusParticipant.WorkflowOrchestrator, route.EntityName), route.MessageType.Name);
        }
    }

    [Fact]
    public void Only_the_orchestrator_can_write_a_saga_endpoint()
    {
        foreach (var saga in new[] { "OrderActionSagaState", "OrderInvestigationSagaState" })
        {
            var writers = Rights.Keys.Where(p => CanWrite(p, saga)).ToList();

            Assert.Equal([BusParticipant.WorkflowOrchestrator], writers);
        }
    }

    [Fact]
    public void The_agent_host_writes_nothing_but_its_six_types_and_its_own_reply_endpoint()
    {
        var expected = HumanRoutes.Select(r => r.EntityName).Concat(["agent-host_bus_abc"]).ToHashSet();
        var other = BusDeclaration.Routes.Select(r => r.EntityName)
            .Concat(BusDeclaration.Routes.SelectMany(r => r.Consumers).Select(c => c.Name))
            .Concat(["amq.default", "workflow-orchestrator_bus_abc", "order-service_bus_abc"])
            .Where(n => !expected.Contains(n));

        foreach (var name in other)
        {
            Assert.False(CanWrite(BusParticipant.AgentHost, name), name);
        }
    }
}
