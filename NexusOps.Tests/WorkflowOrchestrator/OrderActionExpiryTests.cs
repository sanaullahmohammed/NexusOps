using MassTransit;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using OA = NexusOps.WorkflowOrchestrator.OrderAction;
using Reach = NexusOps.Tests.WorkflowOrchestrator.OrderActionLifecycleHarness.Reach;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 032, user story 1 and the validation limit of story 2 (FR-001 to FR-007, FR-014, FR-026,
/// SC-001, SC-008): an action nobody decides expires, the approval gate refuses a decision after the
/// deadline, and a validation that never reports back ends as failed. The texts are the contract's
/// (contracts/deadlines-and-outcomes.md), asserted word for word.
/// </summary>
public sealed class OrderActionExpiryTests
{
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1440);

    public static TheoryData<OrderActionType> Types => new() { OrderActionType.Refund, OrderActionType.Cancellation };

    private static string Label(OrderActionType type) => type == OrderActionType.Refund ? "refund" : "cancellation";

    private static string NotificationText(OrderActionType type) =>
        $"The {Label(type)} for order {OrderActionLifecycleHarness.OrderId} expired without a decision. Nothing was executed.";

    private static string AnswerText(DateTimeOffset deadline) =>
        $"The approval window for this action closed at {deadline.UtcDateTime:yyyy-MM-dd HH:mm:ss} UTC without a decision. Nothing was executed. Request the action again.";

    private static void AssertExpired(OrderActionLifecycleHarness h, Guid id, OrderActionType type, DateTimeOffset deadline, DateTimeOffset expiredAt, string by)
    {
        var row = h.Take(id);
        Assert.Equal(nameof(OA.OrderActionSaga.Expired), row.CurrentState);
        Assert.Equal(expiredAt, row.CompletedAt);
        Assert.Equal(deadline, row.ApprovalExpiresAt);
        Assert.Null(row.DecidedBySubject);
        Assert.Null(row.DecidedAt);
        Assert.Null(row.Outcome);
        Assert.Null(row.Reason);
        Assert.Null(row.RejectionReason);

        var notification = Assert.Single(h.Notifications(id));
        Assert.Equal("Expired", notification.Outcome);
        Assert.Equal(NotificationText(type), notification.Message);
        Assert.Equal(OrderActionLifecycleHarness.OrderId, notification.OrderId);
        Assert.Equal(type.ToString(), notification.ActionType);

        var logged = Assert.Single(h.Log("order_action.expired"));
        Assert.Equal(LogLevel.Information, logged.Level);
        Assert.Contains(id.ToString(), logged.Message);
        Assert.Equal(by, logged.State.Single(p => p.Key == "By").Value);

        var counted = Assert.Single(h.Expired());
        Assert.Equal(1, counted.Value);
        Assert.Equal(Label(type), counted.Tags["action_type"]);

        Assert.Equal(0, h.Executions(id));
    }

    // ---- The deadline is stored ----

    [Theory]
    [MemberData(nameof(Types))]
    public async Task AnActionThatStartsWaiting_GetsADeadlineOfNowPlusTheWindow(OrderActionType type)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        h.Clock.Advance(TimeSpan.FromMinutes(7));

        var id = await h.AwaitingApprovalAsync(type);

        Assert.Equal(h.Clock.UtcNow + Window, h.Row(id).ApprovalExpiresAt);
    }

    [Fact]
    public async Task TheDeadlineFollowsTheConfiguredWindow()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync(
            new Dictionary<string, string?> { ["OrderAction:ApprovalWindowMinutes"] = "90" });

        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund);

        Assert.Equal(h.Clock.UtcNow + TimeSpan.FromMinutes(90), h.Row(id).ApprovalExpiresAt);
    }

    // ---- By the periodic check ----

    [Theory]
    [MemberData(nameof(Types))]
    public async Task AnOverdueMessageOneSecondBeforeTheDeadline_ChangesNothing(OrderActionType type)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(type);
        var before = h.Take(id);

        h.Clock.Advance(Window - TimeSpan.FromSeconds(1));
        await h.OverdueAsync(id);

        Assert.Equal(before, h.Take(id));
        Assert.Empty(h.Notifications(id));
        Assert.Empty(h.Log("order_action.expired"));
        Assert.Empty(h.Expired());
        Assert.False(h.AnyFaultPublished);
    }

    [Theory]
    [MemberData(nameof(Types))]
    public async Task AnOverdueMessageAtTheDeadline_ExpiresTheAction_WithOneNotification_OneLog_AndOneCount(OrderActionType type)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(type);
        var deadline = h.Row(id).ApprovalExpiresAt!.Value;

        h.Clock.Advance(Window);
        await h.OverdueAsync(id);

        AssertExpired(h, id, type, deadline, h.Clock.UtcNow, "sweep");
        Assert.False(h.AnyFaultPublished);
    }

    // ---- By the gate ----

    [Theory]
    [MemberData(nameof(Types))]
    public async Task AnApprovalAfterTheDeadline_ExpiresTheAction_AndIsAnsweredExpired(OrderActionType type)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(type);
        var deadline = h.Row(id).ApprovalExpiresAt!.Value;

        h.Clock.Advance(Window + TimeSpan.FromMinutes(3));
        var answer = await h.ApproveAsync(id, TestCallers.Bob);

        Assert.Equal(OrderActionDecisionOutcome.Expired, answer.DecisionStatus);
        Assert.Null(answer.ExecutionOutcome);
        Assert.Equal(AnswerText(deadline), answer.Message);
        AssertExpired(h, id, type, deadline, h.Clock.UtcNow, "gate");
    }

    [Theory]
    [MemberData(nameof(Types))]
    public async Task ARejectionAfterTheDeadline_ExpiresTheAction_AndIsAnsweredExpired(OrderActionType type)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(type);
        var deadline = h.Row(id).ApprovalExpiresAt!.Value;

        h.Clock.Advance(Window);
        var answer = await h.RejectAsync(id, TestCallers.Bob, "Too late to matter.");

        Assert.Equal(OrderActionDecisionOutcome.Expired, answer.DecisionStatus);
        Assert.Null(answer.ExecutionOutcome);
        Assert.Equal(AnswerText(deadline), answer.Message);
        AssertExpired(h, id, type, deadline, h.Clock.UtcNow, "gate");
    }

    [Fact]
    public async Task AnApprovalByTheRequester_AfterTheDeadline_IsExpired_NotSelfApprovalRefused()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund, TestCallers.Alice);
        var deadline = h.Row(id).ApprovalExpiresAt!.Value;

        h.Clock.Advance(Window);
        var answer = await h.ApproveAsync(id, TestCallers.Alice);

        Assert.Equal(OrderActionDecisionOutcome.Expired, answer.DecisionStatus);
        Assert.Equal(AnswerText(deadline), answer.Message);
        Assert.Equal(nameof(OA.OrderActionSaga.Expired), h.Row(id).CurrentState);
    }

    [Fact]
    public async Task AnApprovalForAnActionWithNoRequester_AfterTheDeadline_IsExpired_NotRequesterUnknown()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund, withRequester: false);
        Assert.Null(h.Row(id).RequestedBySubject);

        h.Clock.Advance(Window);
        var answer = await h.ApproveAsync(id, TestCallers.Bob);

        Assert.Equal(OrderActionDecisionOutcome.Expired, answer.DecisionStatus);
        Assert.Equal(nameof(OA.OrderActionSaga.Expired), h.Row(id).CurrentState);
    }

    [Fact]
    public async Task AnApprovalFromAnotherProvider_AfterTheDeadline_IsExpired_NotRefused()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund, TestCallers.Alice);

        h.Clock.Advance(Window);
        var answer = await h.ApproveAsync(id, TestCallers.Alice with { Issuer = "another-issuer" });

        Assert.Equal(OrderActionDecisionOutcome.Expired, answer.DecisionStatus);
        Assert.Equal(nameof(OA.OrderActionSaga.Expired), h.Row(id).CurrentState);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADecisionWithNoDecider_StillFaults_AfterTheDeadline_AndTheActionStaysAsItWas(bool approve)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund);
        h.Clock.Advance(Window + TimeSpan.FromHours(1));
        var before = h.Take(id);

        await Assert.ThrowsAsync<RequestFaultException>(() =>
            approve ? h.ApproveAsync(id, null) : h.RejectAsync(id, null, "No decider."));

        Assert.Equal(before, h.Take(id));
        Assert.Equal(nameof(OA.OrderActionSaga.AwaitingApproval), h.Row(id).CurrentState);
        Assert.Empty(h.Notifications(id));
        Assert.Empty(h.Log("order_action.expired"));
        Assert.Empty(h.Expired());
    }

    // ---- Before the deadline, nothing is different ----

    [Fact]
    public async Task OneSecondBeforeTheDeadline_TheTwoRefusalsOfFeature025_AndTheDecisionsWorkAsToday()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var ownRequest = await h.AwaitingApprovalAsync(OrderActionType.Refund, TestCallers.Alice);
        var noRequester = await h.AwaitingApprovalAsync(OrderActionType.Refund, withRequester: false);
        var toApprove = await h.AwaitingApprovalAsync(OrderActionType.Refund, TestCallers.Alice);
        var toReject = await h.AwaitingApprovalAsync(OrderActionType.Cancellation, TestCallers.Alice);

        h.Clock.Advance(Window - TimeSpan.FromSeconds(1));

        var self = await h.ApproveAsync(ownRequest, TestCallers.Alice);
        Assert.Equal(OrderActionDecisionOutcome.SelfApprovalRefused, self.DecisionStatus);
        Assert.Equal("An approver may not approve their own request; another approver must decide it. The action is still pending.", self.Message);

        var unknown = await h.ApproveAsync(noRequester, TestCallers.Bob);
        Assert.Equal(OrderActionDecisionOutcome.RequesterUnknown, unknown.DecisionStatus);
        Assert.Equal("This action was requested before requesters were recorded. Reject it, and request it again.", unknown.Message);

        Assert.Equal(nameof(OA.OrderActionSaga.AwaitingApproval), h.Row(ownRequest).CurrentState);
        Assert.Equal(nameof(OA.OrderActionSaga.AwaitingApproval), h.Row(noRequester).CurrentState);

        _ = await h.ApproveToExecutingAsync(toApprove);
        Assert.Equal(1, h.Executions(toApprove));
        Assert.Equal("bob", h.Row(toApprove).DecidedBySubject);

        var rejected = await h.RejectAsync(toReject, TestCallers.Bob);
        Assert.Equal(OrderActionDecisionOutcome.Rejected, rejected.DecisionStatus);
        Assert.Equal(nameof(OA.OrderActionSaga.Rejected), h.Row(toReject).CurrentState);
        Assert.Empty(h.Expired());
    }

    // ---- Afterwards ----

    [Fact]
    public async Task EveryLaterDecision_GetsTheSameAnswerWithTheSameTime_AndNothingChanges()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund);
        var deadline = h.Row(id).ApprovalExpiresAt!.Value;
        h.Clock.Advance(Window);
        await h.OverdueAsync(id);
        var expired = h.Take(id);

        h.Clock.Advance(TimeSpan.FromDays(3));
        var approve = await h.ApproveAsync(id, TestCallers.Bob);
        var reject = await h.RejectAsync(id, TestCallers.Carol, "Late.");
        var requesterApproves = await h.ApproveAsync(id, TestCallers.Alice);
        var again = await h.ApproveAsync(id, TestCallers.Bob);

        foreach (var answer in new[] { approve, reject, requesterApproves, again })
        {
            Assert.Equal(OrderActionDecisionOutcome.Expired, answer.DecisionStatus);
            Assert.Null(answer.ExecutionOutcome);
            Assert.Equal(AnswerText(deadline), answer.Message);
            Assert.Equal(id, answer.ApprovalReference);
        }

        Assert.Equal(expired, h.Take(id));
        Assert.Single(h.Notifications(id));
        Assert.Single(h.Log("order_action.expired"));
        Assert.Single(h.Expired());
        Assert.Equal(0, h.Executions(id));
    }

    [Fact]
    public async Task ARepeatedOverdueMessage_ForAnExpiredAction_ChangesNothing()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Cancellation);
        h.Clock.Advance(Window);
        await h.OverdueAsync(id);
        var expired = h.Take(id);

        h.Clock.Advance(TimeSpan.FromHours(2));
        await h.OverdueAsync(id);
        await h.OverdueAsync(id);

        Assert.Equal(expired, h.Take(id));
        Assert.Single(h.Notifications(id));
        Assert.Single(h.Log("order_action.expired"));
        Assert.Single(h.Expired());
        Assert.False(h.AnyFaultPublished);
    }

    // ---- An action from before the upgrade ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ARowWithNoDeadline_ExpiresAtItsRequestPlusTheWindow_AlsoWithoutARequester_AndThenHasItStored(bool withRequester)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund, withRequester: withRequester);
        var requested = h.Row(id).RequestedAt;
        h.Row(id).ApprovalExpiresAt = null; // as a row written before the upgrade

        h.Clock.Advance(Window - TimeSpan.FromSeconds(1));
        await h.OverdueAsync(id);
        Assert.Equal(nameof(OA.OrderActionSaga.AwaitingApproval), h.Row(id).CurrentState);
        Assert.Null(h.Row(id).ApprovalExpiresAt);

        h.Clock.Advance(TimeSpan.FromSeconds(1));
        await h.OverdueAsync(id);

        AssertExpired(h, id, OrderActionType.Refund, requested + Window, h.Clock.UtcNow, "sweep");
    }

    [Fact]
    public async Task AStoredDeadline_IsKeptWhenTheActionExpires()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund);
        var stored = h.Row(id).ApprovalExpiresAt!.Value;

        h.Clock.Advance(Window + TimeSpan.FromHours(5));
        await h.OverdueAsync(id);

        Assert.Equal(stored, h.Row(id).ApprovalExpiresAt);
        Assert.Equal(h.Clock.UtcNow, h.Row(id).CompletedAt);
    }

    // ---- Every other state ----

    [Theory]
    [InlineData(Reach.Completed)]
    [InlineData(Reach.Rejected)]
    [InlineData(Reach.Expired)]
    [InlineData(Reach.FailedWithOutcome)]
    [InlineData(Reach.FailedWithoutOutcome)]
    public async Task AnOverdueMessage_ChangesNothing_InAnEndedState_AndDoesNotFault(Reach ended)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.DriveToAsync(ended);
        var notifications = h.Notifications(id).Count;
        var before = h.Take(id);
        var logs = h.Logs.Entries.Count;

        h.Clock.Advance(TimeSpan.FromDays(30));
        await h.OverdueAsync(id);

        Assert.Equal(before, h.Take(id));
        Assert.Equal(notifications, h.Notifications(id).Count);
        Assert.Equal(logs, h.Logs.Entries.Count);
        Assert.False(h.AnyFaultPublished);
    }

    [Fact]
    public async Task AnOverdueMessage_ForAnActionThatDoesNotExist_IsIgnored()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var unknown = Guid.NewGuid();

        await h.OverdueAsync(unknown);

        Assert.Null(h.Saga.Sagas.Contains(unknown));
        Assert.False(h.AnyFaultPublished);
    }

    [Fact]
    public async Task AnExecutionResult_ForAnExpiredAction_IsIgnored_AndLoggedAtWarning()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.DriveToAsync(Reach.Expired);
        var before = h.Take(id);

        await h.CompleteAsync(id, OrderActionExecutionOutcome.Executed, "Done after all.");

        Assert.Equal(before, h.Take(id));
        var entry = Assert.Single(h.Log("order_action.completion_ignored"));
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains(id.ToString(), entry.Message);
        Assert.Single(h.Notifications(id));
        Assert.False(h.AnyFaultPublished);
    }

    // ---- The cells of the state table that fault, as they do today ----

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADecisionForAnActionStillValidating_Faults_AsToday(bool approve)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.RequestAsync(OrderActionType.Refund);
        var before = h.Take(id);

        await Assert.ThrowsAsync<RequestFaultException>(() =>
            approve ? h.ApproveAsync(id, TestCallers.Bob) : h.RejectAsync(id, TestCallers.Bob));

        Assert.Equal(before, h.Take(id));
    }

    [Theory]
    [InlineData(Reach.AwaitingApproval)]
    [InlineData(Reach.Rejected)]
    public async Task AnExecutionResult_ForAnActionThatWasNeverApproved_Faults_AsToday(Reach state)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.DriveToAsync(state);
        var before = h.Take(id);

        await h.CompleteAsync(id, OrderActionExecutionOutcome.Executed, "Not expected.");

        Assert.True(await h.Harness.Published.Any<Fault<OrderActionExecutionCompleted>>());
        Assert.Equal(before, h.Take(id));
        Assert.Empty(h.Log("order_action.completion_ignored"));
    }

    [Fact]
    public async Task AValidationResult_ForAnActionThatDoesNotExist_IsIgnored()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var unknown = Guid.NewGuid();

        await h.ValidateAsync(unknown, SourceFindingStatus.Succeeded, OrderActionLifecycleHarness.SampleOrder);
        await h.CompleteAsync(unknown, OrderActionExecutionOutcome.Executed, "Nothing to complete.");

        Assert.Null(h.Saga.Sagas.Contains(unknown));
        Assert.False(h.AnyFaultPublished);
    }

    // ---- No identity ----

    [Fact]
    public async Task NothingTheSagaLogsOrCounts_HoldsACallerOrTheRequestsReason()
    {
        const string requestReason = "customer-said-the-parcel-was-crushed-7f3a";
        await using var h = await OrderActionLifecycleHarness.StartAsync();

        var bySweep = await h.AwaitingApprovalAsync(OrderActionType.Refund, TestCallers.Alice, requestReason);
        var byGate = await h.AwaitingApprovalAsync(OrderActionType.Cancellation, TestCallers.Alice, requestReason);
        h.Clock.Advance(Window);
        await h.OverdueAsync(bySweep);
        await h.ApproveAsync(byGate, TestCallers.Bob);
        await h.ApproveAsync(byGate, TestCallers.Carol);
        var limited = await h.RequestAsync(OrderActionType.Refund, TestCallers.Alice, requestReason);
        h.Clock.Advance(TimeSpan.FromSeconds(31));
        await h.OverdueAsync(limited);

        var emitted = h.EverythingEmitted().ToList();
        Assert.NotEmpty(emitted);
        foreach (var identity in new[]
                 {
                     TestCallers.Alice.Subject, TestCallers.Alice.DisplayName!, TestCallers.Alice.Issuer,
                     TestCallers.Bob.Subject, TestCallers.Bob.DisplayName!, TestCallers.Carol.Subject, requestReason
                 })
        {
            Assert.DoesNotContain(emitted, text => text.Contains(identity, StringComparison.OrdinalIgnoreCase));
        }
    }

    // ---- The validation limit (FR-014) ----

    [Fact]
    public async Task AValidationThatNeverReportsBack_EndsAsFailed_AtItsLimit_WithoutANotificationOrAnAnswer()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.RequestAsync(OrderActionType.Refund);
        Assert.NotNull(h.Row(id).RequestResponseAddress);

        h.Clock.Advance(TimeSpan.FromSeconds(29));
        await h.OverdueAsync(id);
        Assert.Equal(nameof(OA.OrderActionSaga.Validating), h.Row(id).CurrentState);
        Assert.Empty(h.Log("order_action.validation_expired"));

        h.Clock.Advance(TimeSpan.FromSeconds(1));
        await h.OverdueAsync(id);

        var row = h.Take(id);
        Assert.Equal(nameof(OA.OrderActionSaga.Failed), row.CurrentState);
        Assert.Null(row.Outcome);
        Assert.Null(row.Reason);
        Assert.Equal(h.Clock.UtcNow, row.CompletedAt);
        Assert.Null(row.RequestResponseAddress);
        Assert.Equal(0, h.RequestAnswersSent(id));
        Assert.False(h.RequesterTask!.IsCompleted);
        Assert.Empty(h.Notifications(id));
        Assert.Empty(h.Reconciliations());
        Assert.Empty(h.Expired());
        Assert.Empty(h.Log("order_action.reconciliation_required"));

        var entry = Assert.Single(h.Log("order_action.validation_expired"));
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains(id.ToString(), entry.Message);
        Assert.False(h.AnyFaultPublished);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ADecisionAfterTheValidationLimit_GetsNotFound(bool approve)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.RequestAsync(OrderActionType.Cancellation);
        h.Clock.Advance(TimeSpan.FromSeconds(30));
        await h.OverdueAsync(id);

        var answer = approve ? await h.ApproveAsync(id, TestCallers.Bob) : await h.RejectAsync(id, TestCallers.Bob);

        Assert.Equal(OrderActionDecisionOutcome.NotFound, answer.DecisionStatus);
        Assert.Equal("No pending action exists for this reference.", answer.Message);
        Assert.Equal(nameof(OA.OrderActionSaga.Failed), h.Row(id).CurrentState);
    }

    [Fact]
    public async Task AValidationResultAfterTheLimit_ButBeforeACheck_CountsAsUsual_AndTheWindowStartsThen()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.RequestAsync(OrderActionType.Refund);

        h.Clock.Advance(TimeSpan.FromSeconds(31));
        await h.ValidateAsync(id, SourceFindingStatus.Succeeded, OrderActionLifecycleHarness.SampleOrder);

        var row = h.Take(id);
        Assert.Equal(nameof(OA.OrderActionSaga.AwaitingApproval), row.CurrentState);
        Assert.Equal(h.Clock.UtcNow + Window, row.ApprovalExpiresAt);
        Assert.Empty(h.Log("order_action.validation_ignored"));
        Assert.Empty(h.Log("order_action.validation_expired"));
        Assert.Equal(1, h.RequestAnswersSent(id));
    }

    [Theory]
    [InlineData(Reach.AwaitingApproval)]
    [InlineData(Reach.Executing)]
    [InlineData(Reach.Completed)]
    [InlineData(Reach.Rejected)]
    [InlineData(Reach.Expired)]
    [InlineData(Reach.FailedWithOutcome)]
    [InlineData(Reach.FailedWithoutOutcome)]
    public async Task ALateValidationResult_ChangesNothing_DoesNotFault_AndIsLoggedWithTheStateName(Reach state)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.DriveToAsync(state);
        var stateName = h.Row(id).CurrentState;
        var before = h.Take(id);
        var notifications = h.Notifications(id).Count;

        await h.ValidateAsync(id, SourceFindingStatus.Succeeded, OrderActionLifecycleHarness.SampleOrder with { TotalAmount = 1m });

        Assert.Equal(before, h.Take(id));
        Assert.Equal(notifications, h.Notifications(id).Count);
        var entry = Assert.Single(h.Log("order_action.validation_ignored"));
        Assert.Equal(LogLevel.Information, entry.Level);
        Assert.Contains(id.ToString(), entry.Message);
        Assert.EndsWith(stateName, entry.Message);
        Assert.False(h.AnyFaultPublished);
    }
}
