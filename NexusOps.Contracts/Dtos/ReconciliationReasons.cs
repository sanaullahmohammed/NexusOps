namespace NexusOps.Contracts.Dtos;

/// <summary>Why an action's outcome is <see cref="OrderActionExecutionOutcome.RequiresReconciliation"/>.</summary>
public static class ReconciliationReasons
{
    /// <summary>The order change got no answer in time, or its send failed.</summary>
    public const string OrderUnconfirmed = "order_unconfirmed";

    /// <summary>The order change succeeded; the stock release got no answer in time, or its send failed.</summary>
    public const string RestockUnconfirmed = "restock_unconfirmed";

    /// <summary>The reversal faulted.</summary>
    public const string CompensationFailed = "compensation_failed";

    /// <summary>The reversal answered <c>Success: false</c>.</summary>
    public const string CompensationRefused = "compensation_refused";

    /// <summary>The reversal got no answer in time, or its send failed.</summary>
    public const string CompensationUnconfirmed = "compensation_unconfirmed";

    /// <summary>The execution did not report back within its limit.</summary>
    public const string ExecutionUnconfirmed = "execution_unconfirmed";

    /// <summary>All six reasons.</summary>
    public static IReadOnlyList<string> All { get; } =
    [
        OrderUnconfirmed, RestockUnconfirmed, CompensationFailed, CompensationRefused, CompensationUnconfirmed,
        ExecutionUnconfirmed
    ];
}
