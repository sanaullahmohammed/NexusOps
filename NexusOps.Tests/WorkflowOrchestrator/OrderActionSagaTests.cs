using System.Diagnostics.Metrics;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.AgentHost.ChatGuardrails;
using NexusOps.WorkflowOrchestrator.Messaging;
using NexusOps.WorkflowOrchestrator.OrderAction;
using OA = NexusOps.WorkflowOrchestrator.OrderAction;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Covers spec 006 User Stories 1, 2, 3, 4 (finalize/decision logic), and 5 (notification) at the
/// saga level, plus User Story 7's concurrent-decision safety property. Uses MassTransit's
/// in-memory test harness with only the saga registered (no validation/execution consumers) --
/// exactly 005's <c>OrderInvestigationSagaTests.cs</c> shape: validation and execution outcomes
/// are driven by manually publishing the events those consumers would otherwise produce.
/// </summary>
public sealed class OrderActionSagaTests : IAsyncDisposable
{
    private readonly ServiceProvider _provider;
    private readonly ITestHarness _harness;
    private readonly ISagaStateMachineTestHarness<OA.OrderActionSaga, OA.OrderActionSagaState> _sagaHarness;
    private readonly CapturingLoggerProvider _logs = new();

    public OrderActionSagaTests()
    {
        _provider = new ServiceCollection()
            .AddLogging(b => b.AddProvider(_logs))
            .AddBusReplies(new ConfigurationBuilder().Build())
            .AddOrderActionMetrics()
            .AddOrderActionLifecycle(new ConfigurationBuilder().Build())
            .AddMassTransitTestHarness(x =>
            {
                x.AddSagaStateMachine<OA.OrderActionSaga, OA.OrderActionSagaState>()
                    .InMemoryRepository();
            })
            .BuildServiceProvider(true);

        _harness = _provider.GetRequiredService<ITestHarness>();
        _sagaHarness = _harness.GetSagaStateMachineHarness<OA.OrderActionSaga, OA.OrderActionSagaState>();
    }

    public async ValueTask DisposeAsync() => await _provider.DisposeAsync();

    private static readonly OrderSummary SampleOrder = new(
        OrderId: "ORD-0003",
        CustomerId: "CUST-003",
        Status: "processing",
        TotalAmount: 299.99m,
        ExpectedDelivery: DateOnly.FromDateTime(DateTime.UtcNow),
        ActualDelivery: null,
        LineItems: [new OrderLineItem("SKU-ELEC-001", "Wireless Headphones Pro", 1, 299.99m)]);

    private async Task<(Guid CorrelationId, Task<Response<OrderActionRequestResult>> ResponseTask)> StartRefundAsync(
        string orderId, decimal? amount = null)
    {
        var client = _harness.GetRequestClient<RequestOrderRefund>();
        var task = client.GetResponse<OrderActionRequestResult>(new RequestOrderRefund(orderId, amount, null, TestCallers.Alice), timeout: RequestTimeout.After(s: 10));

        var ids = await _sagaHarness.Exists(x => x.OrderId == orderId, _sagaHarness.StateMachine.Validating, TimeSpan.FromSeconds(5));
        Assert.NotNull(ids);
        Assert.NotEmpty(ids);

        return (ids[0], task);
    }

    private async Task<(Guid CorrelationId, Task<Response<OrderActionRequestResult>> ResponseTask)> StartCancellationAsync(string orderId)
    {
        var client = _harness.GetRequestClient<RequestOrderCancellation>();
        var task = client.GetResponse<OrderActionRequestResult>(new RequestOrderCancellation(orderId, null, TestCallers.Alice), timeout: RequestTimeout.After(s: 10));

        var ids = await _sagaHarness.Exists(x => x.OrderId == orderId, _sagaHarness.StateMachine.Validating, TimeSpan.FromSeconds(5));
        Assert.NotNull(ids);
        Assert.NotEmpty(ids);

        return (ids[0], task);
    }

    private async Task<Guid> RequestAndAwaitApprovalAsync(string orderId)
    {
        var (correlationId, responseTask) = await StartRefundAsync(orderId);
        await _harness.Bus.Publish(new ActionValidationCompleted(correlationId, SourceFindingStatus.Succeeded, SampleOrder));

        var awaitingApproval = await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.AwaitingApproval, TimeSpan.FromSeconds(5));
        Assert.NotNull(awaitingApproval);

        var response = await responseTask;
        Assert.Equal(OrderActionStatus.AwaitingApproval, response.Message.Status);

        return correlationId;
    }

    [Fact]
    public async Task RefundWithNoAmount_ValidatesAndDefaultsAmountToOrderTotal()
    {
        await _harness.Start();

        var (correlationId, responseTask) = await StartRefundAsync("ORD-0003");
        await _harness.Bus.Publish(new ActionValidationCompleted(correlationId, SourceFindingStatus.Succeeded, SampleOrder));

        var awaitingApproval = await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.AwaitingApproval, TimeSpan.FromSeconds(5));
        Assert.NotNull(awaitingApproval);

        var response = await responseTask;
        Assert.Equal(OrderActionStatus.AwaitingApproval, response.Message.Status);
        Assert.Equal(SampleOrder.TotalAmount, response.Message.Amount);
    }

    [Theory]
    [InlineData(SourceFindingStatus.Unavailable)]
    [InlineData(SourceFindingStatus.TimedOut)]
    public async Task ValidationSourceUnavailable_RespondsUnavailableNotNotFound(SourceFindingStatus sourceStatus)
    {
        // Regression test (code review finding): a genuine validation-leg outage was previously
        // collapsed into the same OrderActionStatus.NotFound the caller sees for a confirmed
        // nonexistent order, misleadingly telling the operator the order doesn't exist rather than
        // that the order service could not be reached -- a real regression vs. feature 005's
        // SourceFindingStatus three-way distinction (NotFound vs. Unavailable/TimedOut).
        await _harness.Start();

        var (correlationId, responseTask) = await StartCancellationAsync("ORD-0003");
        await _harness.Bus.Publish(new ActionValidationCompleted(correlationId, sourceStatus, null));

        await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.Failed, TimeSpan.FromSeconds(5));

        var response = await responseTask;
        Assert.Equal(OrderActionStatus.Unavailable, response.Message.Status);
    }

    [Fact]
    public async Task CancellationForNonexistentOrder_RespondsNotFoundAndFinalizesFailedWithoutAwaitingApproval()
    {
        await _harness.Start();

        var (correlationId, responseTask) = await StartCancellationAsync("ORD-9999");
        await _harness.Bus.Publish(new ActionValidationCompleted(correlationId, SourceFindingStatus.NotFound, null));

        var failed = await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.Failed, TimeSpan.FromSeconds(5));
        Assert.NotNull(failed);

        var response = await responseTask;
        Assert.Equal(OrderActionStatus.NotFound, response.Message.Status);

        // CurrentState is Failed (asserted above), not AwaitingApproval -- the saga never passed
        // through the approval-gated state at all for a confirmed not-found order.
    }

    [Fact]
    public async Task ApproveAgainstReferenceThatFinalizedNotFoundAtValidation_RespondsNotFoundNotAlreadyDecided()
    {
        await _harness.Start();

        var (correlationId, requestTask) = await StartCancellationAsync("ORD-9999");
        await _harness.Bus.Publish(new ActionValidationCompleted(correlationId, SourceFindingStatus.NotFound, null));
        await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.Failed, TimeSpan.FromSeconds(5));
        await requestTask;

        var approveClient = _harness.GetRequestClient<ApproveOrderAction>();
        var decision = await approveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(correlationId, TestCallers.Bob));

        Assert.Equal(OrderActionDecisionOutcome.NotFound, decision.Message.DecisionStatus);
    }

    [Fact]
    public async Task Approve_ExecutesAndRespondsWithRealOutcome_ThenTransitionsToCompleted()
    {
        await _harness.Start();

        var correlationId = await RequestAndAwaitApprovalAsync("ORD-0003");

        var approveClient = _harness.GetRequestClient<ApproveOrderAction>();
        var decisionTask = approveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(correlationId, TestCallers.Bob), timeout: RequestTimeout.After(s: 10));

        var executing = await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.Executing, TimeSpan.FromSeconds(5));
        Assert.NotNull(executing);
        Assert.True(await _harness.Published.Any<BeginOrderActionExecution>(m => m.Context.Message.CorrelationId == correlationId));

        await _harness.Bus.Publish(new OrderActionExecutionCompleted(correlationId, OrderActionExecutionOutcome.Executed, "Refund executed.", "Processing"));

        var completed = await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.Completed, TimeSpan.FromSeconds(5));
        Assert.NotNull(completed);

        var decision = await decisionTask;
        Assert.Equal(OrderActionDecisionOutcome.Approved, decision.Message.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.Executed, decision.Message.ExecutionOutcome);
    }

    [Fact]
    public async Task SecondApprove_AfterAlreadyExecuting_RespondsAlreadyDecidedWithoutPublishingExecutionAgain()
    {
        await _harness.Start();

        var correlationId = await RequestAndAwaitApprovalAsync("ORD-0003");

        var approveClient = _harness.GetRequestClient<ApproveOrderAction>();
        var firstDecisionTask = approveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(correlationId, TestCallers.Bob), timeout: RequestTimeout.After(s: 10));
        await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.Executing, TimeSpan.FromSeconds(5));

        var secondDecision = await approveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(correlationId, TestCallers.Bob));
        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, secondDecision.Message.DecisionStatus);

        Assert.Single(await _harness.Published.SelectAsync<BeginOrderActionExecution>(m => m.Context.Message.CorrelationId == correlationId).ToListAsync());

        // Let the first approval resolve so the harness can shut down cleanly.
        await _harness.Bus.Publish(new OrderActionExecutionCompleted(correlationId, OrderActionExecutionOutcome.Executed, "Refund executed.", "Processing"));
        await firstDecisionTask;
    }

    [Fact]
    public async Task ApproveRetriedAfterExecutionAlreadyCompleted_SurfacesTheRealOutcomeNotNull()
    {
        // Regression test (code review finding): a legitimate retry (e.g. the caller's own HTTP
        // timeout fired just as the first attempt was finishing) previously always got
        // ExecutionOutcome: null from the AlreadyDecided branch, even once the saga had a perfectly
        // good outcome sitting on it -- no better informed than if someone else had decided it.
        await _harness.Start();

        var correlationId = await RequestAndAwaitApprovalAsync("ORD-0003");

        var approveClient = _harness.GetRequestClient<ApproveOrderAction>();
        var firstDecisionTask = approveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(correlationId, TestCallers.Bob), timeout: RequestTimeout.After(s: 10));
        await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.Executing, TimeSpan.FromSeconds(5));

        await _harness.Bus.Publish(new OrderActionExecutionCompleted(correlationId, OrderActionExecutionOutcome.Executed, "Refund executed.", "Processing"));
        await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.Completed, TimeSpan.FromSeconds(5));
        await firstDecisionTask;

        var retriedDecision = await approveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(correlationId, TestCallers.Bob));
        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, retriedDecision.Message.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.Executed, retriedDecision.Message.ExecutionOutcome);
    }

    [Fact]
    public async Task ApproveAgainstUnknownReference_RespondsNotFoundWithoutFaulting()
    {
        await _harness.Start();

        var approveClient = _harness.GetRequestClient<ApproveOrderAction>();
        var decision = await approveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(Guid.NewGuid(), TestCallers.Bob));

        Assert.Equal(OrderActionDecisionOutcome.NotFound, decision.Message.DecisionStatus);
        Assert.False(await _harness.Published.Any<Fault<ApproveOrderAction>>());
    }

    [Fact]
    public async Task Reject_RespondsImmediatelyWithoutPublishingExecution_AndTransitionsToRejected()
    {
        await _harness.Start();

        var correlationId = await RequestAndAwaitApprovalAsync("ORD-0003");

        var rejectClient = _harness.GetRequestClient<RejectOrderAction>();
        var decision = await rejectClient.GetResponse<OrderActionDecisionResult>(new RejectOrderAction(correlationId, "Customer changed their mind.", TestCallers.Bob));

        Assert.Equal(OrderActionDecisionOutcome.Rejected, decision.Message.DecisionStatus);

        var rejected = await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.Rejected, TimeSpan.FromSeconds(5));
        Assert.NotNull(rejected);
        Assert.False(await _harness.Published.Any<BeginOrderActionExecution>(m => m.Context.Message.CorrelationId == correlationId));
    }

    [Fact]
    public async Task ApproveAfterReject_RespondsAlreadyDecided_AndViceVersa()
    {
        await _harness.Start();

        var correlationId = await RequestAndAwaitApprovalAsync("ORD-0003");

        var rejectClient = _harness.GetRequestClient<RejectOrderAction>();
        await rejectClient.GetResponse<OrderActionDecisionResult>(new RejectOrderAction(correlationId, null, TestCallers.Bob));
        await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.Rejected, TimeSpan.FromSeconds(5));

        var approveClient = _harness.GetRequestClient<ApproveOrderAction>();
        var lateApproval = await approveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(correlationId, TestCallers.Bob));
        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, lateApproval.Message.DecisionStatus);

        var lateRejection = await rejectClient.GetResponse<OrderActionDecisionResult>(new RejectOrderAction(correlationId, null, TestCallers.Bob));
        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, lateRejection.Message.DecisionStatus);
    }

    [Fact]
    public async Task ExecutionFailedAndCompensated_RespondsWithThatOutcome_AndFinalizesFailedNotCompleted()
    {
        await _harness.Start();

        var correlationId = await RequestAndAwaitApprovalAsync("ORD-0003");

        var approveClient = _harness.GetRequestClient<ApproveOrderAction>();
        var decisionTask = approveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(correlationId, TestCallers.Bob), timeout: RequestTimeout.After(s: 10));
        await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.Executing, TimeSpan.FromSeconds(5));

        await _harness.Bus.Publish(new OrderActionExecutionCompleted(
            correlationId, OrderActionExecutionOutcome.FailedAndCompensated, "Inventory release failed; order reverted.", "Processing"));

        var failed = await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.Failed, TimeSpan.FromSeconds(5));
        Assert.NotNull(failed);

        var decision = await decisionTask;
        Assert.Equal(OrderActionExecutionOutcome.FailedAndCompensated, decision.Message.ExecutionOutcome);
    }

    [Fact]
    public async Task EveryTerminalOutcome_PublishesExactlyOneCorrectlyLabeledNotification()
    {
        await _harness.Start();

        // Rejected
        var rejectedId = await RequestAndAwaitApprovalAsync("ORD-0003");
        var rejectClient = _harness.GetRequestClient<RejectOrderAction>();
        await rejectClient.GetResponse<OrderActionDecisionResult>(new RejectOrderAction(rejectedId, null, TestCallers.Bob));
        await _sagaHarness.Exists(rejectedId, _sagaHarness.StateMachine.Rejected, TimeSpan.FromSeconds(5));

        // Executed
        var executedId = await RequestAndAwaitApprovalAsync("ORD-0003");
        var approveClient = _harness.GetRequestClient<ApproveOrderAction>();
        var executedTask = approveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(executedId, TestCallers.Bob), timeout: RequestTimeout.After(s: 10));
        await _sagaHarness.Exists(executedId, _sagaHarness.StateMachine.Executing, TimeSpan.FromSeconds(5));
        await _harness.Bus.Publish(new OrderActionExecutionCompleted(executedId, OrderActionExecutionOutcome.Executed, "Executed.", "Processing"));
        await executedTask;

        // Failed
        var failedId = await RequestAndAwaitApprovalAsync("ORD-0003");
        var failedTask = approveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(failedId, TestCallers.Bob), timeout: RequestTimeout.After(s: 10));
        await _sagaHarness.Exists(failedId, _sagaHarness.StateMachine.Executing, TimeSpan.FromSeconds(5));
        await _harness.Bus.Publish(new OrderActionExecutionCompleted(failedId, OrderActionExecutionOutcome.Failed, "Failed.", "Processing"));
        await failedTask;

        Assert.True(await _harness.Published.Any<NotificationRequested>(m =>
            m.Context.Message.CorrelationId == rejectedId && m.Context.Message.Outcome == "Rejected"));
        Assert.True(await _harness.Published.Any<NotificationRequested>(m =>
            m.Context.Message.CorrelationId == executedId && m.Context.Message.Outcome == "Executed"));
        Assert.True(await _harness.Published.Any<NotificationRequested>(m =>
            m.Context.Message.CorrelationId == failedId && m.Context.Message.Outcome == "Failed"));
    }

    [Fact]
    public async Task ConcurrentRejections_ForTheSameReference_ExactlyOneIsHonored()
    {
        await _harness.Start();

        var correlationId = await RequestAndAwaitApprovalAsync("ORD-0003");

        var rejectClient = _harness.GetRequestClient<RejectOrderAction>();
        var results = await Task.WhenAll(
            rejectClient.GetResponse<OrderActionDecisionResult>(new RejectOrderAction(correlationId, "first", TestCallers.Bob)),
            rejectClient.GetResponse<OrderActionDecisionResult>(new RejectOrderAction(correlationId, "second", TestCallers.Bob)));

        var statuses = results.Select(r => r.Message.DecisionStatus).ToArray();
        Assert.Single(statuses, s => s == OrderActionDecisionOutcome.Rejected);
        Assert.Single(statuses, s => s == OrderActionDecisionOutcome.AlreadyDecided);
    }

    // ---- Feature 025: requester and decider identity (FR-007 to FR-010, SC-002, SC-003) ----

    private async Task<Guid> RequestAndAwaitApprovalAsync(string orderId, CallerIdentity? requester)
    {
        var client = _harness.GetRequestClient<RequestOrderRefund>();
        var task = client.GetResponse<OrderActionRequestResult>(
            new RequestOrderRefund(orderId, 10m, null, requester), timeout: RequestTimeout.After(s: 10));

        var ids = await _sagaHarness.Exists(x => x.OrderId == orderId, _sagaHarness.StateMachine.Validating, TimeSpan.FromSeconds(5));
        Assert.NotNull(ids);
        var correlationId = ids!.First();

        await _harness.Bus.Publish(new ActionValidationCompleted(correlationId, SourceFindingStatus.Succeeded, SampleOrder));
        Assert.NotNull(await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.AwaitingApproval, TimeSpan.FromSeconds(5)));
        await task;
        return correlationId;
    }

    private OA.OrderActionSagaState Row(Guid correlationId) =>
        _sagaHarness.Sagas.Contains(correlationId) ?? throw new InvalidOperationException("No saga row.");

    private static async Task<OrderActionDecisionResult> ApproveAsync(IRequestClient<ApproveOrderAction> client, Guid id, CallerIdentity? by) =>
        (await client.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(id, by), timeout: RequestTimeout.After(s: 10))).Message;

    [Fact]
    public async Task Request_RecordsTheRequestersIssuerSubjectAndName()
    {
        await _harness.Start();

        var id = await RequestAndAwaitApprovalAsync("ORD-0003", TestCallers.Alice);

        var row = Row(id);
        Assert.Equal(TestCallers.Alice.Issuer, row.RequestedByIssuer);
        Assert.Equal("alice", row.RequestedBySubject);
        Assert.Equal("alice", row.RequestedByName);
        Assert.Null(row.DecidedBySubject);
    }

    [Fact]
    public async Task CancellationRequest_RecordsTheRequesterToo()
    {
        await _harness.Start();

        var client = _harness.GetRequestClient<RequestOrderCancellation>();
        var task = client.GetResponse<OrderActionRequestResult>(
            new RequestOrderCancellation("ORD-0007", null, TestCallers.Alice), timeout: RequestTimeout.After(s: 10));
        var ids = await _sagaHarness.Exists(x => x.OrderId == "ORD-0007", _sagaHarness.StateMachine.Validating, TimeSpan.FromSeconds(5));
        Assert.NotNull(ids);

        var row = Row(ids!.First());
        Assert.Equal("alice", row.RequestedBySubject);
        Assert.Equal(TestCallers.Alice.Issuer, row.RequestedByIssuer);

        await _harness.Bus.Publish(new ActionValidationCompleted(ids!.First(), SourceFindingStatus.Succeeded, SampleOrder));
        await task;
    }

    [Fact]
    public async Task SelfApproval_IsRefused_ChangesNothing_AndAnotherApproverThenExecutes()
    {
        await _harness.Start();
        var id = await RequestAndAwaitApprovalAsync("ORD-0003", TestCallers.Alice);
        var client = _harness.GetRequestClient<ApproveOrderAction>();

        var refused = await ApproveAsync(client, id, TestCallers.Alice);

        Assert.Equal(OrderActionDecisionOutcome.SelfApprovalRefused, refused.DecisionStatus);
        Assert.Null(refused.ExecutionOutcome);
        var row = Row(id);
        Assert.Equal(_sagaHarness.StateMachine.AwaitingApproval.Name, row.CurrentState);
        Assert.Null(row.DecidedAt);
        Assert.Null(row.DecidedBySubject);
        Assert.Null(row.DecidedByIssuer);
        Assert.Null(row.DecidedByName);
        Assert.False(await _harness.Published.Any<BeginOrderActionExecution>(m => m.Context.Message.CorrelationId == id));

        var bobTask = client.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(id, TestCallers.Bob), timeout: RequestTimeout.After(s: 10));
        Assert.NotNull(await _sagaHarness.Exists(id, _sagaHarness.StateMachine.Executing, TimeSpan.FromSeconds(5)));
        await _harness.Bus.Publish(new OrderActionExecutionCompleted(id, OrderActionExecutionOutcome.Executed, "Executed.", "Processing"));
        var decision = await bobTask;

        Assert.Equal(OrderActionDecisionOutcome.Approved, decision.Message.DecisionStatus);
        row = Row(id);
        Assert.Equal("bob", row.DecidedBySubject);
        Assert.Equal(TestCallers.Bob.Issuer, row.DecidedByIssuer);
        Assert.Equal("bob", row.DecidedByName);
        Assert.NotNull(row.DecidedAt);
        Assert.Equal("alice", row.RequestedBySubject);
    }

    [Fact]
    public async Task RequesterMayRejectTheirOwnRequest_AndIsRecordedAsTheDecider()
    {
        await _harness.Start();
        var id = await RequestAndAwaitApprovalAsync("ORD-0003", TestCallers.Alice);

        var decision = await _harness.GetRequestClient<RejectOrderAction>()
            .GetResponse<OrderActionDecisionResult>(new RejectOrderAction(id, null, TestCallers.Alice));

        Assert.Equal(OrderActionDecisionOutcome.Rejected, decision.Message.DecisionStatus);
        Assert.NotNull(await _sagaHarness.Exists(id, _sagaHarness.StateMachine.Rejected, TimeSpan.FromSeconds(5)));
        var row = Row(id);
        Assert.Equal("alice", row.DecidedBySubject);
        Assert.NotNull(row.DecidedAt);
    }

    [Fact]
    public async Task RequestWithoutRequestedBy_CannotBeApproved_ButCanBeRejected()
    {
        await _harness.Start();
        var id = await RequestAndAwaitApprovalAsync("ORD-0003", requester: null);
        var row = Row(id);
        Assert.Null(row.RequestedBySubject);
        Assert.Null(row.RequestedByIssuer);

        var refused = await ApproveAsync(_harness.GetRequestClient<ApproveOrderAction>(), id, TestCallers.Bob);

        Assert.Equal(OrderActionDecisionOutcome.RequesterUnknown, refused.DecisionStatus);
        Assert.Null(refused.ExecutionOutcome);
        Assert.Equal(_sagaHarness.StateMachine.AwaitingApproval.Name, Row(id).CurrentState);
        Assert.Null(Row(id).DecidedAt);
        Assert.False(await _harness.Published.Any<BeginOrderActionExecution>(m => m.Context.Message.CorrelationId == id));

        var rejected = await _harness.GetRequestClient<RejectOrderAction>()
            .GetResponse<OrderActionDecisionResult>(new RejectOrderAction(id, null, TestCallers.Bob));
        Assert.Equal(OrderActionDecisionOutcome.Rejected, rejected.Message.DecisionStatus);
    }

    [Fact]
    public async Task ApproveWithoutDecidedBy_Faults_AndTheRowIsUnchanged()
    {
        await _harness.Start();
        var id = await RequestAndAwaitApprovalAsync("ORD-0003", TestCallers.Alice);

        await Assert.ThrowsAsync<RequestFaultException>(() =>
            _harness.GetRequestClient<ApproveOrderAction>().GetResponse<OrderActionDecisionResult>(
                new ApproveOrderAction(id, null), timeout: RequestTimeout.After(s: 10)));

        Assert.True(await _harness.Sent.Any<Fault<ApproveOrderAction>>());
        var row = Row(id);
        Assert.Equal(_sagaHarness.StateMachine.AwaitingApproval.Name, row.CurrentState);
        Assert.Null(row.DecidedAt);
        Assert.Null(row.DecidedBySubject);
    }

    [Fact]
    public async Task RejectWithoutDecidedBy_Faults_AndTheRowIsUnchanged()
    {
        await _harness.Start();
        var id = await RequestAndAwaitApprovalAsync("ORD-0003", TestCallers.Alice);

        await Assert.ThrowsAsync<RequestFaultException>(() =>
            _harness.GetRequestClient<RejectOrderAction>().GetResponse<OrderActionDecisionResult>(
                new RejectOrderAction(id, null, null), timeout: RequestTimeout.After(s: 10)));

        Assert.True(await _harness.Sent.Any<Fault<RejectOrderAction>>());
        var row = Row(id);
        Assert.Equal(_sagaHarness.StateMachine.AwaitingApproval.Name, row.CurrentState);
        Assert.Null(row.DecidedAt);
        Assert.Null(row.DecidedBySubject);
    }

    [Fact]
    public async Task TheIdentityRule_IgnoresTheDisplayName()
    {
        await _harness.Start();
        var id = await RequestAndAwaitApprovalAsync("ORD-0003", TestCallers.Alice);
        var client = _harness.GetRequestClient<ApproveOrderAction>();

        var renamed = TestCallers.Alice with { DisplayName = "Alice Renamed" };
        var refused = await ApproveAsync(client, id, renamed);
        Assert.Equal(OrderActionDecisionOutcome.SelfApprovalRefused, refused.DecisionStatus);
    }

    /// <summary>
    /// Feature 043 FR-022. Feature 025 let these approve: the same subject at another provider counted as
    /// somebody else. After a change of provider it is usually the same person, or that person's new subject.
    /// </summary>
    [Theory]
    [InlineData("alice")]
    [InlineData("alices-new-subject")]
    public async Task AnApproverOfAnotherIssuer_IsRefused_ChangesNothing_AndMayStillReject(string subject)
    {
        await _harness.Start();
        var id = await RequestAndAwaitApprovalAsync("ORD-0003", TestCallers.Alice);
        var client = _harness.GetRequestClient<ApproveOrderAction>();
        var elsewhere = new CallerIdentity("another-issuer", subject, "alice");

        var refused = await ApproveAsync(client, id, elsewhere);

        Assert.Equal(OrderActionDecisionOutcome.RequesterFromAnotherProvider, refused.DecisionStatus);
        Assert.Null(refused.ExecutionOutcome);
        Assert.DoesNotContain("issuer", refused.Message);
        var row = Row(id);
        Assert.Equal(_sagaHarness.StateMachine.AwaitingApproval.Name, row.CurrentState);
        Assert.Null(row.DecidedAt);
        Assert.Null(row.DecidedBySubject);
        Assert.Null(row.DecidedByIssuer);
        Assert.Null(row.DecidedByName);
        Assert.False(await _harness.Published.Any<BeginOrderActionExecution>(m => m.Context.Message.CorrelationId == id));

        var rejected = await _harness.GetRequestClient<RejectOrderAction>().GetResponse<OrderActionDecisionResult>(
            new RejectOrderAction(id, "Requested before the change of provider.", elsewhere), timeout: RequestTimeout.After(s: 10));
        Assert.Equal(OrderActionDecisionOutcome.Rejected, rejected.Message.DecisionStatus);
        Assert.Equal("another-issuer", Row(id).DecidedByIssuer);
        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, (await ApproveAsync(client, id, elsewhere)).DecisionStatus);
    }

    [Fact]
    public async Task ConcurrentApprovals_ByTheRequesterAndAnotherApprover_ExecuteExactlyOnce_AndTheRefusalNeverCounts()
    {
        await _harness.Start();
        var id = await RequestAndAwaitApprovalAsync("ORD-0003", TestCallers.Alice);
        var client = _harness.GetRequestClient<ApproveOrderAction>();

        var aliceTask = ApproveAsync(client, id, TestCallers.Alice);
        var bobTask = ApproveAsync(client, id, TestCallers.Bob);

        Assert.NotNull(await _sagaHarness.Exists(id, _sagaHarness.StateMachine.Executing, TimeSpan.FromSeconds(5)));
        await _harness.Bus.Publish(new OrderActionExecutionCompleted(id, OrderActionExecutionOutcome.Executed, "Executed.", "Processing"));
        var results = await Task.WhenAll(aliceTask, bobTask);

        Assert.Single(await _harness.Published.SelectAsync<BeginOrderActionExecution>(m => m.Context.Message.CorrelationId == id).ToListAsync());
        Assert.Equal(OrderActionDecisionOutcome.Approved, results[1].DecisionStatus);
        Assert.Contains(results[0].DecisionStatus, new[] { OrderActionDecisionOutcome.SelfApprovalRefused, OrderActionDecisionOutcome.AlreadyDecided });
        Assert.Equal("bob", Row(id).DecidedBySubject);
    }

    [Fact]
    public async Task OnceADecisionExists_TheRequestersOwnApproval_GetsAlreadyDecided()
    {
        await _harness.Start();
        var id = await RequestAndAwaitApprovalAsync("ORD-0003", TestCallers.Alice);
        await _harness.GetRequestClient<RejectOrderAction>()
            .GetResponse<OrderActionDecisionResult>(new RejectOrderAction(id, null, TestCallers.Bob));
        await _sagaHarness.Exists(id, _sagaHarness.StateMachine.Rejected, TimeSpan.FromSeconds(5));

        var late = await ApproveAsync(_harness.GetRequestClient<ApproveOrderAction>(), id, TestCallers.Alice);

        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, late.DecisionStatus);
    }
    // ---- Feature 030: a repeated completion is ignored (FR-013, research D7) ----

    /// <summary>Drives one approved action to its recorded outcome, then returns its reference.</summary>
    private async Task<Guid> DriveToOutcomeAsync(OrderActionExecutionOutcome outcome, string detail = "Recorded.", string? reason = null)
    {
        var id = await RequestAndAwaitApprovalAsync("ORD-0003");
        var decisionTask = _harness.GetRequestClient<ApproveOrderAction>()
            .GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(id, TestCallers.Bob), timeout: RequestTimeout.After(s: 10));
        Assert.NotNull(await _sagaHarness.Exists(id, _sagaHarness.StateMachine.Executing, TimeSpan.FromSeconds(5)));

        await _harness.Bus.Publish(new OrderActionExecutionCompleted(id, outcome, detail, "Processing", reason));

        var final = outcome == OrderActionExecutionOutcome.Executed ? _sagaHarness.StateMachine.Completed : _sagaHarness.StateMachine.Failed;
        Assert.NotNull(await _sagaHarness.Exists(id, final, TimeSpan.FromSeconds(5)));
        await decisionTask;
        return id;
    }

    private async Task<IReadOnlyList<CapturingLoggerProvider.Entry>> WaitForLogAsync(string eventName, int count = 1)
    {
        var deadline = DateTime.UtcNow.AddSeconds(5);
        while (DateTime.UtcNow < deadline)
        {
            var found = _logs.Named(eventName).ToList();
            if (found.Count >= count) return found;
            await Task.Delay(25);
        }

        return [.. _logs.Named(eventName)];
    }

    [Theory]
    [InlineData(OrderActionExecutionOutcome.Executed, OrderActionExecutionOutcome.Executed, LogLevel.Information)]
    [InlineData(OrderActionExecutionOutcome.FailedAndCompensated, OrderActionExecutionOutcome.FailedAndCompensated, LogLevel.Information)]
    [InlineData(OrderActionExecutionOutcome.Executed, OrderActionExecutionOutcome.Failed, LogLevel.Warning)]
    [InlineData(OrderActionExecutionOutcome.FailedAndCompensated, OrderActionExecutionOutcome.Executed, LogLevel.Warning)]
    public async Task ARepeatedCompletion_ChangesNothing_PublishesNoSecondNotification_AndIsLogged(
        OrderActionExecutionOutcome recorded, OrderActionExecutionOutcome arriving, LogLevel expectedLevel)
    {
        await _harness.Start();
        var id = await DriveToOutcomeAsync(recorded, "First answer.");
        var before = Row(id);
        var (state, completedAt, detail) = (before.CurrentState, before.CompletedAt, before.PriorStatus);

        await _harness.Bus.Publish(new OrderActionExecutionCompleted(id, arriving, "A later answer.", "Elsewhere"));

        var logged = await WaitForLogAsync("order_action.completion_ignored");
        var entry = Assert.Single(logged);
        Assert.Equal(expectedLevel, entry.Level);
        Assert.Contains(recorded.ToString(), entry.Message);
        Assert.Contains(arriving.ToString(), entry.Message);
        Assert.Contains(id.ToString(), entry.Message);

        var after = Row(id);
        Assert.Equal(state, after.CurrentState);
        Assert.Equal(recorded, after.ExecutionOutcome);
        Assert.Equal(completedAt, after.CompletedAt);
        Assert.Equal(detail, after.PriorStatus);

        Assert.Single(await _harness.Published.SelectAsync<NotificationRequested>(m => m.Context.Message.CorrelationId == id).ToListAsync());
        Assert.False(await _harness.Published.Any<Fault<OrderActionExecutionCompleted>>());
    }
    // ---- Feature 030: RequiresReconciliation, stored, replied, notified and signalled (FR-010, FR-011) ----

    /// <summary>This host's reconciliation measurements only: the listener is scoped to the provider's meter factory.</summary>
    private sealed class Measurements : IDisposable
    {
        private readonly MeterListener _listener = new();
        private readonly Lock _lock = new();

        public List<(string Instrument, long Value, string? ActionType, string? Reason)> Recorded { get; } = [];

        public Measurements(IServiceProvider provider)
        {
            var scope = provider.GetRequiredService<IMeterFactory>();
            _listener.InstrumentPublished = (instrument, listener) =>
            {
                if (instrument.Meter.Name == OA.OrderActionMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, scope))
                {
                    listener.EnableMeasurementEvents(instrument);
                }
            };
            _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
            {
                string? actionType = null, reason = null;
                foreach (var tag in tags)
                {
                    if (tag.Key == "action_type") actionType = tag.Value as string;
                    if (tag.Key == "reason") reason = tag.Value as string;
                }

                lock (_lock) { Recorded.Add((instrument.Name, value, actionType, reason)); }
            });
            _listener.Start();
        }

        public IReadOnlyList<(string Instrument, long Value, string? ActionType, string? Reason)> Counted()
        {
            lock (_lock) { return [.. Recorded.Where(r => r.Instrument == "nexusops.order_action.reconciliation_required")]; }
        }

        public void Dispose() => _listener.Dispose();
    }

    private async Task<Guid> RequestAndAwaitApprovalAsync(string orderId, OrderActionType actionType)
    {
        if (actionType == OrderActionType.Refund)
        {
            return await RequestAndAwaitApprovalAsync(orderId);
        }

        var (correlationId, responseTask) = await StartCancellationAsync(orderId);
        await _harness.Bus.Publish(new ActionValidationCompleted(correlationId, SourceFindingStatus.Succeeded, SampleOrder));
        Assert.NotNull(await _sagaHarness.Exists(correlationId, _sagaHarness.StateMachine.AwaitingApproval, TimeSpan.FromSeconds(5)));
        await responseTask;
        return correlationId;
    }

    /// <summary>Approves an action as Bob, completes its execution with the given outcome, and returns the approval's reply.</summary>
    private async Task<(Guid Id, OrderActionDecisionResult Reply)> ApproveAndCompleteAsync(
        OrderActionType actionType, OrderActionExecutionOutcome outcome, string detail, string? reason)
    {
        var id = await RequestAndAwaitApprovalAsync("ORD-0003", actionType);
        var decisionTask = _harness.GetRequestClient<ApproveOrderAction>()
            .GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(id, TestCallers.Bob), timeout: RequestTimeout.After(s: 10));
        Assert.NotNull(await _sagaHarness.Exists(id, _sagaHarness.StateMachine.Executing, TimeSpan.FromSeconds(5)));

        await _harness.Bus.Publish(new OrderActionExecutionCompleted(id, outcome, detail, "Processing", reason));

        var final = outcome == OrderActionExecutionOutcome.Executed ? _sagaHarness.StateMachine.Completed : _sagaHarness.StateMachine.Failed;
        Assert.NotNull(await _sagaHarness.Exists(id, final, TimeSpan.FromSeconds(5)));
        return (id, (await decisionTask).Message);
    }

    public static TheoryData<string, OrderActionType> ReconciliationCases => new()
    {
        { ReconciliationReasons.OrderUnconfirmed, OrderActionType.Refund },
        { ReconciliationReasons.OrderUnconfirmed, OrderActionType.Cancellation },
        { ReconciliationReasons.RestockUnconfirmed, OrderActionType.Cancellation },
        { ReconciliationReasons.CompensationRefused, OrderActionType.Cancellation },
        { ReconciliationReasons.CompensationFailed, OrderActionType.Cancellation },
        { ReconciliationReasons.CompensationUnconfirmed, OrderActionType.Cancellation },
    };

    [Theory]
    [MemberData(nameof(ReconciliationCases))]
    public async Task RequiresReconciliation_IsStored_Replied_Notified_AndAnsweredAgainByLaterDecisions(string reason, OrderActionType actionType)
    {
        await _harness.Start();
        var detail = $"Detail for {reason}: nothing was confirmed.";

        var (id, reply) = await ApproveAndCompleteAsync(actionType, OrderActionExecutionOutcome.RequiresReconciliation, detail, reason);

        // The approval reply carries the outcome and the description.
        Assert.Equal(OrderActionDecisionOutcome.Approved, reply.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, reply.ExecutionOutcome);
        Assert.Equal(detail, reply.Message);

        // The row rests in Failed, with the outcome, the reason and the description stored.
        var row = Row(id);
        Assert.Equal(_sagaHarness.StateMachine.Failed.Name, row.CurrentState);
        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, row.ExecutionOutcome);
        Assert.Equal(reason, row.ReconciliationReason);
        Assert.Equal(detail, row.ExecutionDetail);

        // The notification carries the outcome's name and the description.
        var notification = Assert.Single(await _harness.Published
            .SelectAsync<NotificationRequested>(m => m.Context.Message.CorrelationId == id).ToListAsync());
        Assert.Equal("RequiresReconciliation", notification.Context.Message.Outcome);
        Assert.Equal(detail, notification.Context.Message.Message);

        // A later decision gets the same outcome and description.
        var expectedMessage = $"This action has already been decided. Outcome: RequiresReconciliation. {detail}";
        var lateApprove = await ApproveAsync(_harness.GetRequestClient<ApproveOrderAction>(), id, TestCallers.Bob);
        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, lateApprove.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, lateApprove.ExecutionOutcome);
        Assert.Equal(expectedMessage, lateApprove.Message);

        var lateReject = (await _harness.GetRequestClient<RejectOrderAction>()
            .GetResponse<OrderActionDecisionResult>(new RejectOrderAction(id, null, TestCallers.Bob))).Message;
        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, lateReject.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, lateReject.ExecutionOutcome);
        Assert.Equal(expectedMessage, lateReject.Message);
    }

    [Theory]
    [MemberData(nameof(ReconciliationCases))]
    public async Task RequiresReconciliation_LogsOneErrorAndCountsOnce_WithNoIdentity(string reason, OrderActionType actionType)
    {
        await _harness.Start();
        using var measurements = new Measurements(_provider);

        var (id, _) = await ApproveAndCompleteAsync(
            actionType, OrderActionExecutionOutcome.RequiresReconciliation, $"Detail for {reason}.", reason);

        var entry = Assert.Single(await WaitForLogAsync("order_action.reconciliation_required"));
        Assert.Equal(LogLevel.Error, entry.Level);
        Assert.Contains(id.ToString(), entry.Message);
        Assert.Contains("ORD-0003", entry.Message);
        Assert.Contains(actionType.ToString(), entry.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(reason, entry.Message);

        var counted = Assert.Single(measurements.Counted());
        Assert.Equal(1, counted.Value);
        Assert.Equal(actionType == OrderActionType.Refund ? "refund" : "cancellation", counted.ActionType);
        Assert.Equal(reason, counted.Reason);

        AssertNoIdentity(entry);
    }

    [Fact]
    public async Task RequiresReconciliationWithNoReason_IsLoggedAndCountedAsUnknown()
    {
        await _harness.Start();
        using var measurements = new Measurements(_provider);

        await ApproveAndCompleteAsync(OrderActionType.Cancellation, OrderActionExecutionOutcome.RequiresReconciliation, "No reason given.", reason: null);

        var entry = Assert.Single(await WaitForLogAsync("order_action.reconciliation_required"));
        Assert.EndsWith("unknown", entry.Message);
        Assert.Equal("unknown", Assert.Single(measurements.Counted()).Reason);
    }

    [Theory]
    [InlineData(OrderActionExecutionOutcome.Executed)]
    [InlineData(OrderActionExecutionOutcome.Failed)]
    [InlineData(OrderActionExecutionOutcome.FailedAndCompensated)]
    public async Task OtherOutcomes_ProduceNoReconciliationSignal(OrderActionExecutionOutcome outcome)
    {
        await _harness.Start();
        using var measurements = new Measurements(_provider);

        var (id, reply) = await ApproveAndCompleteAsync(OrderActionType.Cancellation, outcome, "Some detail.", reason: null);

        Assert.Equal(outcome, reply.ExecutionOutcome);
        // A notification is published last of the saga's side effects here, so once it is in, a signal would be too.
        Assert.True(await _harness.Published.Any<NotificationRequested>(m => m.Context.Message.CorrelationId == id));
        Assert.Empty(_logs.Named("order_action.reconciliation_required"));
        Assert.Empty(measurements.Counted());
        Assert.Null(Row(id).ReconciliationReason);
    }

    [Fact]
    public async Task ARowFromBeforeTheUpgrade_KeepsTheShortAlreadyDecidedMessage()
    {
        await _harness.Start();
        var (id, _) = await ApproveAndCompleteAsync(OrderActionType.Refund, OrderActionExecutionOutcome.FailedAndCompensated, "Old detail.", reason: null);
        Row(id).ExecutionDetail = null;

        var late = await ApproveAsync(_harness.GetRequestClient<ApproveOrderAction>(), id, TestCallers.Bob);

        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, late.DecisionStatus);
        Assert.Equal("This action has already been decided. Outcome: FailedAndCompensated.", late.Message);
    }

    private static void AssertNoIdentity(CapturingLoggerProvider.Entry entry)
    {
        foreach (var identity in new[] { TestCallers.Alice.Subject, TestCallers.Alice.DisplayName, TestCallers.Alice.Issuer,
                     TestCallers.Bob.Subject, TestCallers.Bob.DisplayName, TestCallers.Bob.Issuer })
        {
            if (string.IsNullOrEmpty(identity)) continue;
            Assert.DoesNotContain(identity, entry.Message, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(entry.State, kv => kv.Value is string v && v.Contains(identity, StringComparison.OrdinalIgnoreCase));
        }
    }

    // ---- Feature 041 (FR-012, SC-004): a decision after the personal data was removed ----

    /// <summary>The eight columns of data-model.md section 1.</summary>
    private static readonly string[] PersonalData =
    [
        "RequestedByIssuer", "RequestedBySubject", "RequestedByName",
        "DecidedByIssuer", "DecidedBySubject", "DecidedByName", "Reason", "RejectionReason"
    ];

    public static TheoryData<OrderActionLifecycleHarness.Reach, OrderActionExecutionOutcome?> EndedActions => new()
    {
        { OrderActionLifecycleHarness.Reach.Completed, null },
        { OrderActionLifecycleHarness.Reach.Rejected, null },
        { OrderActionLifecycleHarness.Reach.Expired, null },
        { OrderActionLifecycleHarness.Reach.FailedWithOutcome, null },
        { OrderActionLifecycleHarness.Reach.FailedWithoutOutcome, null },
        { OrderActionLifecycleHarness.Reach.FailedWithOutcome, OrderActionExecutionOutcome.FailedAndCompensated },
        { OrderActionLifecycleHarness.Reach.FailedWithOutcome, OrderActionExecutionOutcome.RequiresReconciliation },
    };

    [Theory]
    [MemberData(nameof(EndedActions))]
    public async Task ADecisionOnAnEndedAction_GetsTheSameAnswer_WithAndWithoutItsPersonalData(
        OrderActionLifecycleHarness.Reach ended, OrderActionExecutionOutcome? outcome)
    {
        await using var h = await OrderActionLifecycleHarness.StartAsync();
        var id = await h.DriveToAsync(ended);
        var row = h.Row(id);
        if (outcome is not null) row.ExecutionOutcome = outcome;

        // Alice requested it, so her own approval would show a rule that still looked at the requester.
        async Task<OrderActionDecisionResult[]> AskAsync() =>
        [
            await h.ApproveAsync(id, TestCallers.Alice), await h.ApproveAsync(id, TestCallers.Bob),
            await h.RejectAsync(id, TestCallers.Alice, "late"), await h.RejectAsync(id, TestCallers.Bob)
        ];
        var before = await AskAsync();

        Assert.NotNull(row.RequestedByName);
        foreach (var column in PersonalData) typeof(OA.OrderActionSagaState).GetProperty(column)!.SetValue(row, null);
        row.PersonalDataRemovedAt = h.Clock.GetUtcNow();

        Assert.Equal(before, await AskAsync());
        Assert.False(h.AnyFaultPublished);
        Assert.All(PersonalData, column => Assert.Null(typeof(OA.OrderActionSagaState).GetProperty(column)!.GetValue(h.Row(id))));
    }
}
