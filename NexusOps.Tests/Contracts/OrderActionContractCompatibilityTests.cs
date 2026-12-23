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
    public void ReconciliationReasons_holds_five_distinct_values()
    {
        Assert.Equal(5, ReconciliationReasons.All.Count);
        Assert.Equal(5, ReconciliationReasons.All.Distinct().Count());
    }
}
