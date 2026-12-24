using System.Text.Json;
using MassTransit;
using MassTransit.Serialization;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;

namespace NexusOps.Tests.ContractCompatibility;

/// <summary>Feature 030 (FR-017): the additive contract changes stay readable by older senders and readers.</summary>
public class OrderActionContractCompatibilityTests
{
    private static readonly JsonSerializerOptions Options = SystemTextJsonMessageSerializer.Options;

    [Theory]
    [InlineData(OrderActionExecutionOutcome.Executed, 0)]
    [InlineData(OrderActionExecutionOutcome.Failed, 1)]
    [InlineData(OrderActionExecutionOutcome.FailedAndCompensated, 2)]
    [InlineData(OrderActionExecutionOutcome.RequiresReconciliation, 3)]
    public void Outcome_serializes_as_its_number_and_round_trips_in_both_messages(OrderActionExecutionOutcome outcome, int number)
    {
        var result = new OrderActionDecisionResult(Guid.NewGuid(), OrderActionDecisionOutcome.Approved, outcome, "m");
        var resultJson = JsonSerializer.Serialize(result, Options);
        using (var doc = JsonDocument.Parse(resultJson))
            Assert.Equal(number, doc.RootElement.GetProperty("executionOutcome").GetInt32());
        Assert.Equal(outcome, JsonSerializer.Deserialize<OrderActionDecisionResult>(resultJson, Options)!.ExecutionOutcome);

        var completed = new OrderActionExecutionCompleted(Guid.NewGuid(), outcome, "d", null);
        var completedJson = JsonSerializer.Serialize(completed, Options);
        using (var doc = JsonDocument.Parse(completedJson))
            Assert.Equal(number, doc.RootElement.GetProperty("outcome").GetInt32());
        Assert.Equal(outcome, JsonSerializer.Deserialize<OrderActionExecutionCompleted>(completedJson, Options)!.Outcome);
    }

    [Fact]
    public void Compensated_without_failureReason_reads_it_as_null()
    {
        var id = Guid.NewGuid();
        var msg = JsonSerializer.Deserialize<OrderMutationCompensated>($$"""{"correlationId":"{{id}}","success":false}""", Options)!;
        Assert.Equal(id, msg.CorrelationId);
        Assert.False(msg.Success);
        Assert.Null(msg.FailureReason);
    }

    [Fact]
    public void Completed_without_reconciliationReason_reads_it_as_null()
    {
        var id = Guid.NewGuid();
        var msg = JsonSerializer.Deserialize<OrderActionExecutionCompleted>(
            $$"""{"correlationId":"{{id}}","outcome":1,"detail":"d","priorStatus":"shipped"}""", Options)!;
        Assert.Equal(OrderActionExecutionOutcome.Failed, msg.Outcome);
        Assert.Null(msg.ReconciliationReason);
    }

    [Fact]
    public void ReconciliationReasons_holds_six_distinct_values()
    {
        Assert.Equal(6, ReconciliationReasons.All.Count);
        Assert.Equal(6, ReconciliationReasons.All.Distinct().Count());
        Assert.Contains("execution_unconfirmed", ReconciliationReasons.All);
    }

    [Fact]
    public void Expired_travels_as_six_and_the_older_decision_values_keep_their_numbers()
    {
        var result = new OrderActionDecisionResult(Guid.NewGuid(), OrderActionDecisionOutcome.Expired, null, "m");
        var json = JsonSerializer.Serialize(result, Options);
        using (var doc = JsonDocument.Parse(json))
            Assert.Equal(6, doc.RootElement.GetProperty("decisionStatus").GetInt32());
        Assert.Equal(OrderActionDecisionOutcome.Expired, JsonSerializer.Deserialize<OrderActionDecisionResult>(json, Options)!.DecisionStatus);

        Assert.Equal(0, (int)OrderActionDecisionOutcome.Approved);
        Assert.Equal(1, (int)OrderActionDecisionOutcome.Rejected);
        Assert.Equal(2, (int)OrderActionDecisionOutcome.AlreadyDecided);
        Assert.Equal(3, (int)OrderActionDecisionOutcome.NotFound);
        Assert.Equal(4, (int)OrderActionDecisionOutcome.SelfApprovalRefused);
        Assert.Equal(5, (int)OrderActionDecisionOutcome.RequesterUnknown);
        Assert.Equal(6, (int)OrderActionDecisionOutcome.Expired);
        Assert.Equal(7, (int)OrderActionDecisionOutcome.RequesterFromAnotherProvider);
        Assert.Equal(8, Enum.GetValues<OrderActionDecisionOutcome>().Length);
    }

    [Fact]
    public void PendingOrderAction_without_its_optional_fields_reads_them_as_null()
    {
        var id = Guid.NewGuid();
        var json = $$"""
            {"approvalReference":"{{id}}","actionType":0,"orderId":"ORD-0001",
             "requestedAt":"2026-12-23T10:00:00+00:00","expiresAt":"2026-12-24T10:00:00+00:00"}
            """;
        var item = JsonSerializer.Deserialize<PendingOrderAction>(json, Options)!;
        Assert.Equal(id, item.ApprovalReference);
        Assert.Null(item.Amount);
        Assert.Null(item.RequestedByName);
        Assert.Null(item.Reason);
        Assert.Null(item.CannotApprove);
    }
}
