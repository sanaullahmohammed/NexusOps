using NexusOps.Contracts.Dtos;
using OA = NexusOps.WorkflowOrchestrator.OrderAction;
using Reach = NexusOps.Tests.WorkflowOrchestrator.OrderActionLifecycleHarness.Reach;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 032, user story 4 (FR-021, FR-023, FR-024, SC-006): the reason of a rejection is stored word for
/// word beside the decider and added to the notification. The saga never shortens one (AgentHost bounds
/// its length before anything is sent).
/// </summary>
public sealed class OrderActionRejectionReasonTests
{
    private static string Label(OrderActionType type) => type == OrderActionType.Refund ? "refund" : "cancellation";

    private static string Plain(OrderActionType type) =>
        $"The {Label(type)} for order {OrderActionLifecycleHarness.OrderId} was rejected.";

    public static TheoryData<string> Reasons => new()
    {
        "The customer already got a replacement.",
        "Two lines.\nThe second line.\r\nA third, after a carriage return.",
        "Not worth it \U0001F4E6\U0001F6AB, per the \u00fcber-manager.",
        "  outer spaces stay  ",
        new string('x', 600),
        "A reason that contains: Reason: and a trailing period.",
    };

    [Theory]
    [MemberData(nameof(Reasons))]
    public async Task AReason_IsStoredWordForWord_AndEndsTheNotification_ButNotTheApproversAnswer(string reason)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund);

        var answer = await h.RejectAsync(id, TestCallers.Bob, reason);

        var row = h.Take(id);
        Assert.Equal(nameof(OA.OrderActionSaga.Rejected), row.CurrentState);
        Assert.Equal(reason, row.RejectionReason);
        Assert.Equal("bob", row.DecidedBySubject);

        Assert.Equal(OrderActionDecisionOutcome.Rejected, answer.DecisionStatus);
        Assert.Equal(Plain(OrderActionType.Refund), answer.Message);
        Assert.DoesNotContain(reason.Trim(), answer.Message);

        var notification = Assert.Single(h.Notifications(id));
        Assert.Equal("Rejected", notification.Outcome);
        Assert.Equal($"{Plain(OrderActionType.Refund)} Reason: {reason}", notification.Message);
        Assert.EndsWith(" Reason: " + reason, notification.Message);
    }

    [Fact]
    public async Task ACancellationsNotification_NamesTheCancellation()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Cancellation);

        await h.RejectAsync(id, TestCallers.Bob, "Customer changed their mind again.");

        Assert.Equal(
            "The cancellation for order ORD-0003 was rejected. Reason: Customer changed their mind again.",
            Assert.Single(h.Notifications(id)).Message);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\r\n ")]
    public async Task AMissingEmptyOrBlankReason_StoresNull_AndTheNotificationEndsAfterRejected(string? reason)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund);

        var answer = await h.RejectAsync(id, TestCallers.Bob, reason);

        Assert.Null(h.Row(id).RejectionReason);
        Assert.Equal(Plain(OrderActionType.Refund), answer.Message);
        Assert.Equal(Plain(OrderActionType.Refund), Assert.Single(h.Notifications(id)).Message);
    }

    [Fact]
    public async Task ARejectionByTheRequester_StillWorks_AndKeepsItsReason()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund, TestCallers.Alice);

        var answer = await h.RejectAsync(id, TestCallers.Alice, "I changed my mind.");

        Assert.Equal(OrderActionDecisionOutcome.Rejected, answer.DecisionStatus);
        Assert.Equal("I changed my mind.", h.Row(id).RejectionReason);
    }

    // ---- A reason that arrives too late is dropped ----

    [Theory]
    [InlineData(Reach.Executing)]
    [InlineData(Reach.Completed)]
    [InlineData(Reach.Rejected)]
    [InlineData(Reach.FailedWithOutcome)]
    [InlineData(Reach.FailedWithoutOutcome)]
    public async Task AReasonSentForADecidedAction_IsStoredNowhere_AndAppearsInNoNotification(Reach state)
    {
        const string reason = "a-reason-that-must-be-dropped-91c2";
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.DriveToAsync(state);
        var before = h.Take(id);
        var notifications = h.Notifications(id);

        var answer = await h.RejectAsync(id, TestCallers.Carol, reason);

        Assert.NotEqual(OrderActionDecisionOutcome.Rejected, answer.DecisionStatus);
        Assert.DoesNotContain(reason, answer.Message);
        Assert.Equal(before, h.Take(id));
        Assert.Equal(notifications, h.Notifications(id));
        Assert.DoesNotContain(h.Notifications(id), n => n.Message.Contains(reason));
    }

    [Fact]
    public async Task AReasonSentAfterTheDeadline_IsStoredNowhere_AndAppearsInNoNotification()
    {
        const string reason = "a-reason-that-came-too-late-5b70";
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund);
        h.Clock.Advance(TimeSpan.FromMinutes(1440));

        var answer = await h.RejectAsync(id, TestCallers.Bob, reason);

        Assert.Equal(OrderActionDecisionOutcome.Expired, answer.DecisionStatus);
        Assert.DoesNotContain(reason, answer.Message);
        Assert.Null(h.Row(id).RejectionReason);
        var notification = Assert.Single(h.Notifications(id));
        Assert.Equal("Expired", notification.Outcome);
        Assert.DoesNotContain(reason, notification.Message);

        var again = await h.RejectAsync(id, TestCallers.Bob, reason);
        Assert.Equal(OrderActionDecisionOutcome.Expired, again.DecisionStatus);
        Assert.Null(h.Row(id).RejectionReason);
    }

    [Fact]
    public async Task ASecondRejection_KeepsTheFirstReason_AndPublishesNoSecondNotification()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund);
        await h.RejectAsync(id, TestCallers.Bob, "The first reason.");

        var late = await h.RejectAsync(id, TestCallers.Carol, "A second reason.");

        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, late.DecisionStatus);
        Assert.Equal("The first reason.", h.Row(id).RejectionReason);
        Assert.Equal("bob", h.Row(id).DecidedBySubject);
        Assert.Single(h.Notifications(id));
    }

    [Fact]
    public async Task ARefusedApproval_DoesNotStoreARejectionReason()
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund, TestCallers.Alice);

        var refused = await h.ApproveAsync(id, TestCallers.Alice);

        Assert.Equal(OrderActionDecisionOutcome.SelfApprovalRefused, refused.DecisionStatus);
        Assert.Null(h.Row(id).RejectionReason);
    }

    // ---- No log holds the reason ----

    [Fact]
    public async Task NoLogEntryAndNoMetricTag_HoldsTheReason()
    {
        const string reason = "the-rejection-reason-that-must-never-be-logged-c44e";
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.AwaitingApprovalAsync(OrderActionType.Refund);
        await h.RejectAsync(id, TestCallers.Bob, reason);
        await h.RejectAsync(id, TestCallers.Carol, reason);
        var expired = await h.AwaitingApprovalAsync(OrderActionType.Cancellation);
        h.Clock.Advance(TimeSpan.FromMinutes(1440));
        await h.RejectAsync(expired, TestCallers.Bob, reason);

        Assert.DoesNotContain(h.Logs.Entries, e =>
            e.Message.Contains(reason) || e.State.Any(p => p.Value is string text && text.Contains(reason)));
        Assert.DoesNotContain(h.EverythingEmitted(), text => text.Contains(reason));
    }
}
