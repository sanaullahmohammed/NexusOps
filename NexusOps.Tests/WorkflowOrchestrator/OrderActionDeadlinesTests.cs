using Microsoft.Extensions.Options;
using NexusOps.Contracts.Dtos;
using NexusOps.WorkflowOrchestrator.OrderAction;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>Feature 032 (FR-001, FR-007, FR-008, FR-014; data-model.md §3): the one deadline policy.</summary>
public class OrderActionDeadlinesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);

    private static OrderActionDeadlines Policy(ManualTimeProvider clock, int windowMinutes = 1440) =>
        new(Options.Create(new OrderActionLifecycleOptions { ApprovalWindowMinutes = windowMinutes }), clock);

    private static OrderActionSagaState Row(string state, DateTimeOffset requestedAt) => new()
    {
        CorrelationId = Guid.NewGuid(),
        CurrentState = state,
        ActionType = OrderActionType.Refund,
        OrderId = "ORD-0001",
        RequestedAt = requestedAt
    };

    private static void AssertEdge(OrderActionDeadlines policy, OrderActionSagaState row, DateTimeOffset deadline)
    {
        Assert.Equal(deadline, policy.DeadlineOf(row));
        Assert.False(policy.IsOverdue(row, deadline - TimeSpan.FromMilliseconds(1)));
        Assert.True(policy.IsOverdue(row, deadline));
        Assert.True(policy.IsOverdue(row, deadline + TimeSpan.FromSeconds(1)));
    }

    [Fact]
    public void StartedAt_IsReadOnce_WhenThePolicyIsCreated()
    {
        var clock = new ManualTimeProvider(Start);
        var policy = Policy(clock);

        clock.Advance(TimeSpan.FromHours(3));

        Assert.Equal(Start, policy.StartedAt);
    }

    [Fact]
    public void Validating_IsOverdueAtItsRequestTimePlusTheValidationLimit()
    {
        var clock = new ManualTimeProvider(Start);
        var policy = Policy(clock);
        var row = Row(nameof(OrderActionSaga.Validating), Start);

        AssertEdge(policy, row, Start + policy.ValidationTimeout);
    }

    [Fact]
    public void AwaitingApproval_UsesTheStoredDeadline()
    {
        var policy = Policy(new ManualTimeProvider(Start));
        var row = Row(nameof(OrderActionSaga.AwaitingApproval), Start);
        row.ApprovalExpiresAt = Start + TimeSpan.FromMinutes(7);

        AssertEdge(policy, row, Start + TimeSpan.FromMinutes(7));
    }

    [Fact]
    public void AwaitingApproval_WithoutAStoredDeadline_UsesTheRequestTimePlusTheWindow()
    {
        var policy = Policy(new ManualTimeProvider(Start));
        var row = Row(nameof(OrderActionSaga.AwaitingApproval), Start);

        AssertEdge(policy, row, Start + TimeSpan.FromMinutes(1440));
    }

    [Fact]
    public void AnotherWindow_MovesOnlyTheMissingDeadline()
    {
        var shorter = Policy(new ManualTimeProvider(Start), windowMinutes: 60);
        var stored = Row(nameof(OrderActionSaga.AwaitingApproval), Start);
        stored.ApprovalExpiresAt = Start + TimeSpan.FromMinutes(1440);
        var missing = Row(nameof(OrderActionSaga.AwaitingApproval), Start);

        Assert.Equal(Start + TimeSpan.FromMinutes(1440), shorter.DeadlineOf(stored));
        Assert.Equal(Start + TimeSpan.FromMinutes(60), shorter.DeadlineOf(missing));
    }

    [Fact]
    public void Executing_CountsFromTheDecision_WhenItIsAfterTheStart()
    {
        var policy = Policy(new ManualTimeProvider(Start));
        var row = Row(nameof(OrderActionSaga.Executing), Start);
        row.DecidedAt = Start + TimeSpan.FromMinutes(10);

        AssertEdge(policy, row, row.DecidedAt.Value + policy.ExecutionTimeout);
    }

    [Fact]
    public void Executing_GetsTheFullLimitFromTheStart_WhenTheDecisionWasBefore()
    {
        var policy = Policy(new ManualTimeProvider(Start));
        var row = Row(nameof(OrderActionSaga.Executing), Start - TimeSpan.FromHours(2));
        row.DecidedAt = Start - TimeSpan.FromHours(1);

        AssertEdge(policy, row, Start + policy.ExecutionTimeout);
    }

    [Fact]
    public void Executing_WithoutADecisionTime_CountsFromTheRequest()
    {
        var policy = Policy(new ManualTimeProvider(Start));
        var row = Row(nameof(OrderActionSaga.Executing), Start + TimeSpan.FromMinutes(5));

        AssertEdge(policy, row, Start + TimeSpan.FromMinutes(5) + policy.ExecutionTimeout);
    }

    [Theory]
    [InlineData(nameof(OrderActionSaga.Completed))]
    [InlineData(nameof(OrderActionSaga.Rejected))]
    [InlineData(nameof(OrderActionSaga.Failed))]
    [InlineData("Expired")]
    public void AnEndedAction_HasNoDeadline_AndIsNeverOverdue(string state)
    {
        var policy = Policy(new ManualTimeProvider(Start));
        var row = Row(state, Start - TimeSpan.FromDays(90));

        Assert.Null(policy.DeadlineOf(row));
        Assert.False(policy.IsOverdue(row, Start + TimeSpan.FromDays(365)));
    }
}
