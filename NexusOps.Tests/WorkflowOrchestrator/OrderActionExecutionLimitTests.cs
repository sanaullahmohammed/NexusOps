using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using OA = NexusOps.WorkflowOrchestrator.OrderAction;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 032, user story 2 (FR-008 to FR-010, FR-012, FR-013, FR-026): an approved action whose
/// execution never reports back ends as <c>RequiresReconciliation</c> with the reason
/// <c>execution_unconfirmed</c>, and a real result that still arrives corrects the record once. No
/// execution consumer is registered, so an approved action stays in <c>Executing</c>.
/// </summary>
public sealed class OrderActionExecutionLimitTests
{
    private static readonly TimeSpan Limit = TimeSpan.FromSeconds(120);

    public static TheoryData<OrderActionType> Types => new() { OrderActionType.Refund, OrderActionType.Cancellation };

    private static string Description(OrderActionType type, int seconds = 120) => type == OrderActionType.Refund
        ? $"Refund for order {OrderActionLifecycleHarness.OrderId}: the execution did not report back within its limit ({seconds} s), so none, some or all of the change may have been made. Check the order before acting."
        : $"Cancellation for order {OrderActionLifecycleHarness.OrderId}: the execution did not report back within its limit ({seconds} s), so none, some or all of the change may have been made. Check the order and the stock before acting.";

    private static string Label(OrderActionType type) => type == OrderActionType.Refund ? "refund" : "cancellation";

    /// <summary>Approves an action, lets the limit pass, and returns it once it ended as unconfirmed.</summary>
    private static async Task<(Guid Id, Task<MassTransit.Response<OrderActionDecisionResult>> Approval)> EndUnconfirmedAsync(
        OrderActionLifecycleHarness h, OrderActionType type)
    {
        var id = await h.AwaitingApprovalAsync(type);
        var approval = await h.ApproveToExecutingAsync(id);
        h.Clock.Advance(Limit);
        await h.OverdueAsync(id);
        return (id, approval);
    }

    // ---- At the limit ----

    [Theory]
    [MemberData(nameof(Types))]
    public async Task AtTheLimit_TheActionEndsAsUnconfirmed_WithTheContractsDescription_OneSignalAndOneNotification(OrderActionType type)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(type);
        _ = await h.ApproveToExecutingAsync(id);
        var decidedAt = h.Row(id).DecidedAt;

        h.Clock.Advance(Limit - TimeSpan.FromSeconds(1));
        await h.OverdueAsync(id);
        Assert.Equal(nameof(OA.OrderActionSaga.Executing), h.Row(id).CurrentState);
        Assert.Empty(h.Log("order_action.reconciliation_required"));
        Assert.Empty(h.Notifications(id));

        h.Clock.Advance(TimeSpan.FromSeconds(1));
        await h.OverdueAsync(id);

        var row = h.Take(id);
        Assert.Equal(nameof(OA.OrderActionSaga.Failed), row.CurrentState);
        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, row.Outcome);
        Assert.Equal(ReconciliationReasons.ExecutionUnconfirmed, row.Reason);
        Assert.Equal(Description(type), row.Detail);
        Assert.Equal(h.Clock.UtcNow, row.CompletedAt);
        Assert.Equal(decidedAt, row.DecidedAt);
        Assert.Equal("bob", row.DecidedBySubject);

        var logged = Assert.Single(h.Log("order_action.reconciliation_required"));
        Assert.Equal(LogLevel.Error, logged.Level);
        Assert.Contains(id.ToString(), logged.Message);
        Assert.Contains(ReconciliationReasons.ExecutionUnconfirmed, logged.Message);

        var counted = Assert.Single(h.Reconciliations());
        Assert.Equal(1, counted.Value);
        Assert.Equal(Label(type), counted.Tags["action_type"]);
        Assert.Equal(ReconciliationReasons.ExecutionUnconfirmed, counted.Tags["reason"]);

        var notification = Assert.Single(h.Notifications(id));
        Assert.Equal("RequiresReconciliation", notification.Outcome);
        Assert.Equal(Description(type), notification.Message);
        Assert.False(h.AnyFaultPublished);
    }

    [Theory]
    [MemberData(nameof(Types))]
    public async Task AtTheLimit_NothingElseHappens_NoSecondExecution_NoAnswerToTheApprover_AndTheReplyAddressIsCleared(OrderActionType type)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(type);
        var approval = await h.ApproveToExecutingAsync(id);
        Assert.NotNull(h.Row(id).ApprovalResponseAddress);
        Assert.Equal(1, h.Executions(id));

        h.Clock.Advance(Limit);
        await h.OverdueAsync(id);

        Assert.Equal(1, h.Executions(id));
        Assert.Null(h.Row(id).ApprovalResponseAddress);
        Assert.Equal(0, h.DecisionAnswersSent(id));
        Assert.False(approval.IsCompleted);
    }

    [Fact]
    public async Task TheLimitFollowsTheConfiguredSetting_AndTheTextNamesIt()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync(
            new Dictionary<string, string?> { ["OrderAction:ExecutionTimeoutSeconds"] = "45" });
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund);
        _ = await h.ApproveToExecutingAsync(id);

        h.Clock.Advance(TimeSpan.FromSeconds(44));
        await h.OverdueAsync(id);
        Assert.Equal(nameof(OA.OrderActionSaga.Executing), h.Row(id).CurrentState);

        h.Clock.Advance(TimeSpan.FromSeconds(1));
        await h.OverdueAsync(id);

        Assert.Equal(Description(OrderActionType.Refund, 45), h.Row(id).ExecutionDetail);
    }

    // ---- After a start ----

    [Fact]
    public async Task AnActionApprovedAnHourBeforeTheOrchestratorStarted_EndsOneLimitAfterTheStart()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund);
        _ = await h.ApproveToExecutingAsync(id);
        // As a row the previous process left behind: requested and approved an hour before this start.
        h.Row(id).RequestedAt = h.Started - TimeSpan.FromHours(2);
        h.Row(id).DecidedAt = h.Started - TimeSpan.FromHours(1);

        await h.OverdueAsync(id);
        Assert.Equal(nameof(OA.OrderActionSaga.Executing), h.Row(id).CurrentState);

        h.Clock.Advance(Limit - TimeSpan.FromSeconds(1));
        await h.OverdueAsync(id);
        Assert.Equal(nameof(OA.OrderActionSaga.Executing), h.Row(id).CurrentState);

        h.Clock.Advance(TimeSpan.FromSeconds(1));
        await h.OverdueAsync(id);
        Assert.Equal(nameof(OA.OrderActionSaga.Failed), h.Row(id).CurrentState);
        Assert.Equal(ReconciliationReasons.ExecutionUnconfirmed, h.Row(id).ReconciliationReason);
    }

    // ---- A result that comes before a check ----

    [Fact]
    public async Task ARealResultAfterTheLimit_ButBeforeACheck_CountsAsUsual_WithNoSignal()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund);
        _ = await h.ApproveToExecutingAsync(id);

        h.Clock.Advance(TimeSpan.FromSeconds(200));
        await h.CompleteAsync(id, OrderActionExecutionOutcome.Executed, "Refund executed.");

        var row = h.Take(id);
        Assert.Equal(nameof(OA.OrderActionSaga.Completed), row.CurrentState);
        Assert.Equal(OrderActionExecutionOutcome.Executed, row.Outcome);
        Assert.Null(row.Reason);
        Assert.Empty(h.Reconciliations());
        Assert.Empty(h.Log("order_action.reconciliation_required"));
        Assert.Empty(h.Log("order_action.outcome_corrected"));
        Assert.Equal("Executed", Assert.Single(h.Notifications(id)).Outcome);

        // A check that comes afterwards finds an ended action.
        await h.OverdueAsync(id);
        Assert.Equal(row, h.Take(id));
    }

    // ---- A later decision ----

    [Theory]
    [MemberData(nameof(Types))]
    public async Task ALaterDecision_GetsAlreadyDecided_WithTheOutcomeAndTheDescription(OrderActionType type)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var (id, _) = await EndUnconfirmedAsync(h, type);
        var expected = $"This action has already been decided. Outcome: RequiresReconciliation. {Description(type)}";

        var approve = await h.ApproveAsync(id, TestCallers.Carol);
        var reject = await h.RejectAsync(id, TestCallers.Carol, "Not now.");

        foreach (var answer in new[] { approve, reject })
        {
            Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, answer.DecisionStatus);
            Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, answer.ExecutionOutcome);
            Assert.Equal(expected, answer.Message);
        }

        Assert.Single(h.Notifications(id));
        Assert.Null(h.Row(id).RejectionReason);
    }

    // ---- A late real result ----

    public static TheoryData<OrderActionExecutionOutcome, string?> LateResults => new()
    {
        { OrderActionExecutionOutcome.Executed, null },
        { OrderActionExecutionOutcome.Failed, null },
        { OrderActionExecutionOutcome.FailedAndCompensated, null },
        { OrderActionExecutionOutcome.RequiresReconciliation, ReconciliationReasons.RestockUnconfirmed },
    };

    [Theory]
    [MemberData(nameof(LateResults))]
    public async Task ALateRealResult_CorrectsTheRecordOnce(OrderActionExecutionOutcome arriving, string? reason)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var (id, _) = await EndUnconfirmedAsync(h, OrderActionType.Cancellation);
        h.Clock.Advance(TimeSpan.FromSeconds(40));
        var lateDetail = $"The real answer: {arriving}.";

        await h.CompleteAsync(id, arriving, lateDetail, reason, priorStatus: "Shipped");

        var row = h.Take(id);
        var expectedState = arriving == OrderActionExecutionOutcome.Executed
            ? nameof(OA.OrderActionSaga.Completed)
            : nameof(OA.OrderActionSaga.Failed);
        Assert.Equal(expectedState, row.CurrentState);
        Assert.Equal(arriving, row.Outcome);
        Assert.Equal(lateDetail, row.Detail);
        Assert.Equal(reason, row.Reason);
        Assert.Equal("Shipped", row.PriorStatus);
        Assert.Equal(h.Clock.UtcNow, row.CompletedAt);

        var corrected = Assert.Single(h.Log("order_action.outcome_corrected"));
        Assert.Equal(LogLevel.Warning, corrected.Level);
        Assert.Contains(id.ToString(), corrected.Message);
        Assert.Contains("RequiresReconciliation", corrected.Message);
        Assert.Contains(arriving.ToString(), corrected.Message);

        var notifications = h.Notifications(id);
        Assert.Equal(2, notifications.Count);
        Assert.Equal("RequiresReconciliation", notifications[0].Outcome);
        Assert.Equal(arriving.ToString(), notifications[1].Outcome);
        Assert.Equal(lateDetail, notifications[1].Message);

        // The signal: a late RequiresReconciliation is also logged and counted with its own reason;
        // the other three are not.
        var counted = h.Reconciliations();
        var logged = h.Log("order_action.reconciliation_required");
        if (arriving == OrderActionExecutionOutcome.RequiresReconciliation)
        {
            Assert.Equal(2, counted.Count);
            Assert.Equal(ReconciliationReasons.RestockUnconfirmed, counted[1].Tags["reason"]);
            Assert.Equal(2, logged.Count);
            Assert.Contains(ReconciliationReasons.RestockUnconfirmed, logged[1].Message);
        }
        else
        {
            Assert.Single(counted);
            Assert.Single(logged);
        }

        Assert.False(h.AnyFaultPublished);
    }

    [Theory]
    [MemberData(nameof(LateResults))]
    public async Task ALateRealResult_ClearsTheReconciliationNote(OrderActionExecutionOutcome arriving, string? reason)
    {
        // Feature 041 (FR-018): the note belonged to the outcome that the late result replaces.
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var (id, _) = await EndUnconfirmedAsync(h, OrderActionType.Cancellation);
        h.Row(id).ReconciledAt = h.Clock.GetUtcNow();
        h.Clock.Advance(TimeSpan.FromSeconds(40));

        await h.CompleteAsync(id, arriving, "The real answer.", reason, priorStatus: "Shipped");

        Assert.Equal(arriving, h.Row(id).ExecutionOutcome);
        Assert.Null(h.Row(id).ReconciledAt);
    }

    [Fact]
    public async Task AResultThatIsIgnored_LeavesTheReconciliationNote()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var (id, _) = await EndUnconfirmedAsync(h, OrderActionType.Cancellation);
        await h.CompleteAsync(id, OrderActionExecutionOutcome.RequiresReconciliation, "The first real answer.", ReconciliationReasons.RestockUnconfirmed);
        h.Clock.Advance(TimeSpan.FromHours(1));
        var noted = h.Clock.GetUtcNow();
        h.Row(id).ReconciledAt = noted;

        await h.CompleteAsync(id, OrderActionExecutionOutcome.Executed, "A second answer.");

        Assert.Single(h.Log("order_action.completion_ignored"));
        Assert.Equal(noted, h.Row(id).ReconciledAt);
    }

    [Fact]
    public async Task AfterAnExecutedCorrection_ALaterDecisionGetsAlreadyDecidedWithTheRealOutcome()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var (id, _) = await EndUnconfirmedAsync(h, OrderActionType.Refund);
        await h.CompleteAsync(id, OrderActionExecutionOutcome.Executed, "Refund executed.");

        var answer = await h.ApproveAsync(id, TestCallers.Carol);

        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, answer.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.Executed, answer.ExecutionOutcome);
        Assert.Equal("This action has already been decided. Outcome: Executed. Refund executed.", answer.Message);
    }

    [Theory]
    [MemberData(nameof(LateResults))]
    public async Task ASecondLateResult_ChangesNothing_IsLogged_AndGetsNoThirdNotification(OrderActionExecutionOutcome first, string? reason)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var (id, _) = await EndUnconfirmedAsync(h, OrderActionType.Refund);
        await h.CompleteAsync(id, first, "The first real answer.", reason);
        var corrected = h.Take(id);
        var signals = h.Reconciliations().Count;
        h.Clock.Advance(TimeSpan.FromSeconds(30));

        await h.CompleteAsync(id, OrderActionExecutionOutcome.FailedAndCompensated, "A second, different answer.");

        Assert.Equal(corrected, h.Take(id));
        Assert.Equal(2, h.Notifications(id).Count);
        Assert.Single(h.Log("order_action.outcome_corrected"));
        Assert.Equal(signals, h.Reconciliations().Count);
        var ignored = Assert.Single(h.Log("order_action.completion_ignored"));
        Assert.Contains(id.ToString(), ignored.Message);
        Assert.Contains("FailedAndCompensated", ignored.Message);
        Assert.False(h.AnyFaultPublished);
    }

    [Fact]
    public async Task AResultForAnActionThatFailedWithARealOutcome_IsIgnored_NotACorrection()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.DriveToAsync(OrderActionLifecycleHarness.Reach.FailedWithOutcome);
        var before = h.Take(id);

        await h.CompleteAsync(id, OrderActionExecutionOutcome.Executed, "A different answer.");

        Assert.Equal(before, h.Take(id));
        Assert.Empty(h.Log("order_action.outcome_corrected"));
        Assert.Single(h.Log("order_action.completion_ignored"));
        Assert.Single(h.Notifications(id));
    }

    [Fact]
    public async Task AResultForAnActionThatFailedItsValidation_IsIgnoredAndLoggedAtWarning()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.DriveToAsync(OrderActionLifecycleHarness.Reach.FailedWithoutOutcome);
        var before = h.Take(id);

        await h.CompleteAsync(id, OrderActionExecutionOutcome.Executed, "Not expected.");

        Assert.Equal(before, h.Take(id));
        var ignored = Assert.Single(h.Log("order_action.completion_ignored"));
        Assert.Equal(LogLevel.Warning, ignored.Level);
        Assert.Empty(h.Notifications(id));
    }

    [Theory]
    [InlineData(OrderActionLifecycleHarness.Reach.Completed)]
    [InlineData(OrderActionLifecycleHarness.Reach.FailedWithOutcome)]
    public async Task AnOverdueMessage_ForAnExecutionThatAlreadyReported_ChangesNothing(OrderActionLifecycleHarness.Reach ended)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.DriveToAsync(ended);
        var before = h.Take(id);
        h.Clock.Advance(TimeSpan.FromHours(1));

        await h.OverdueAsync(id);

        Assert.Equal(before, h.Take(id));
        Assert.Empty(h.Reconciliations());
        Assert.Single(h.Notifications(id));
    }
}
