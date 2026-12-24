using NexusOps.Contracts.Dtos;
using NexusOps.WorkflowOrchestrator.OrderAction;
using NexusOps.WorkflowOrchestrator.OrderInvestigation;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 041 (FR-009, FR-010, FR-013, FR-014, data-model.md): which records a clean-up may touch. What
/// it removes cannot be brought back, so the rule is compared over every combination of its inputs with
/// the same rule written out here, step by step, from the data model.
/// </summary>
public class RetentionQueriesTests
{
    private static readonly DateTimeOffset Cut = new(2026, 11, 24, 12, 0, 0, TimeSpan.Zero);

    /// <summary>No time, long before the cut, one second before it, at it, one second after it, and long after it.</summary>
    private static readonly DateTimeOffset?[] Times =
        [null, Cut.AddDays(-300), Cut.AddSeconds(-1), Cut, Cut.AddSeconds(1), Cut.AddDays(20)];

    private static bool IsDue(OrderActionSagaState action) =>
        OrderActionQueries.DueForCleanup(new[] { action }.AsQueryable(), Cut).Any();

    private static bool IsDue(OrderInvestigationSagaState investigation) =>
        OrderInvestigationQueries.DueForDeletion(new[] { investigation }.AsQueryable(), Cut).Any();

    /// <summary>data-model.md section 1, "Due for the clean-up".</summary>
    private static bool Expected(OrderActionSagaState a)
    {
        if (a.PersonalDataRemovedAt is not null) return false;
        if (a.CurrentState is not ("Completed" or "Rejected" or "Expired" or "Failed")) return false;

        DateTimeOffset end;
        if (a.CompletedAt is { } completed) end = completed;
        else if (a.DecidedAt is { } decided) end = decided;
        else end = a.RequestedAt;
        if (end > Cut) return false;

        if (a.ExecutionOutcome == OrderActionExecutionOutcome.RequiresReconciliation)
        {
            if (a.ReconciledAt is not { } noted) return false;
            if (noted < end) return false;
            if (noted > Cut) return false;
        }

        return true;
    }

    [Fact]
    public void Actions_EveryCombination_FollowsTheDataModel()
    {
        string[] states = ["Validating", "AwaitingApproval", "Executing", "Completed", "Rejected", "Expired", "Failed"];
        OrderActionExecutionOutcome?[] outcomes = [null, .. Enum.GetValues<OrderActionExecutionOutcome>()];
        var actions = new List<OrderActionSagaState>();
        foreach (var state in states)
        foreach (var outcome in outcomes)
        foreach (var requested in Times.Where(t => t is not null))
        foreach (var decided in Times)
        foreach (var completed in Times)
        foreach (var reconciled in Times)
        foreach (var removed in new DateTimeOffset?[] { null, Cut })
        {
            actions.Add(new OrderActionSagaState
            {
                CorrelationId = Guid.NewGuid(), CurrentState = state, OrderId = "ORD-0004", ExecutionOutcome = outcome,
                RequestedAt = requested!.Value, DecidedAt = decided, CompletedAt = completed, ReconciledAt = reconciled,
                PersonalDataRemovedAt = removed
            });
        }

        // One run over all of them: the expression is compiled once.
        var due = OrderActionQueries.DueForCleanup(actions.AsQueryable(), Cut).ToHashSet();
        foreach (var a in actions)
        {
            var expected = Expected(a);
            Assert.True(expected == due.Contains(a),
                $"{a.CurrentState}, {a.ExecutionOutcome?.ToString() ?? "no outcome"}, requested {a.RequestedAt:u}, decided {a.DecidedAt:u}, completed {a.CompletedAt:u}, reconciled {a.ReconciledAt:u}, removed {a.PersonalDataRemovedAt:u}: expected {expected}.");
        }

        // Both answers occur often: a rule that never or always said "due" would not pass by accident.
        Assert.Equal(7 * 5 * 5 * 6 * 6 * 6 * 2, actions.Count);
        Assert.InRange(due.Count, 1000, actions.Count / 2);
    }

    private static OrderActionSagaState Ended(string state, OrderActionExecutionOutcome? outcome = null, DateTimeOffset? completed = null) => new()
    {
        CorrelationId = Guid.NewGuid(), CurrentState = state, OrderId = "ORD-0004", ExecutionOutcome = outcome,
        RequestedAt = Cut.AddDays(-60), DecidedAt = Cut.AddDays(-59), CompletedAt = completed ?? Cut
    };

    [Theory]
    [InlineData("Completed", OrderActionExecutionOutcome.Executed)]
    [InlineData("Failed", OrderActionExecutionOutcome.Failed)]
    [InlineData("Failed", OrderActionExecutionOutcome.FailedAndCompensated)]
    [InlineData("Failed", null)]
    [InlineData("Rejected", null)]
    [InlineData("Expired", null)]
    public void AnEndedAction_IsDueAtTheCut_AndNotOneSecondEarlier(string state, OrderActionExecutionOutcome? outcome)
    {
        Assert.True(IsDue(Ended(state, outcome)));
        Assert.False(IsDue(Ended(state, outcome, Cut.AddSeconds(1))));
    }

    [Theory]
    [InlineData("Validating")]
    [InlineData("AwaitingApproval")]
    [InlineData("Executing")]
    public void AnOpenAction_IsNeverDue_WhateverItsAge(string state)
    {
        var action = Ended(state);
        action.CompletedAt = null;
        action.DecidedAt = null;
        action.RequestedAt = Cut.AddYears(-10);

        Assert.False(IsDue(action));
    }

    [Fact]
    public void AnActionThatNeedsReconciliation_IsDueOnlyAfterItsNote()
    {
        var action = Ended("Failed", OrderActionExecutionOutcome.RequiresReconciliation, Cut.AddDays(-40));
        Assert.False(IsDue(action));

        action.ReconciledAt = Cut.AddSeconds(1);
        Assert.False(IsDue(action));

        action.ReconciledAt = Cut;
        Assert.True(IsDue(action));
    }

    [Fact]
    public void ANoteOlderThanTheEnd_DoesNotCount()
    {
        // The previous version does not clear the note when a late result corrects the record.
        var action = Ended("Failed", OrderActionExecutionOutcome.RequiresReconciliation, Cut.AddDays(-10));
        action.ReconciledAt = Cut.AddDays(-20);

        Assert.False(IsDue(action));
    }

    [Fact]
    public void ACorrectedAction_CountsFromItsCorrection()
    {
        // The saga writes the correction's time to CompletedAt.
        Assert.False(IsDue(Ended("Completed", OrderActionExecutionOutcome.Executed, Cut.AddSeconds(1))));
        Assert.True(IsDue(Ended("Completed", OrderActionExecutionOutcome.Executed, Cut)));
    }

    // ---- Investigations ----

    [Fact]
    public void Investigations_EveryCombination_FollowsTheDataModel()
    {
        var (due, kept) = (0, 0);
        foreach (var state in new[] { "Investigating", "Completed", "Failed" })
        foreach (var started in Times.Where(t => t is not null))
        foreach (var completed in Times)
        {
            var expected = state != "Investigating" && (completed ?? started) <= Cut;
            Assert.Equal(expected, IsDue(new OrderInvestigationSagaState
            {
                CorrelationId = Guid.NewGuid(), CurrentState = state, OrderId = "ORD-0004", StartedAt = started!.Value, CompletedAt = completed
            }));
            if (expected) due++; else kept++;
        }

        Assert.Equal((36, 54), (due, kept));
    }
}
