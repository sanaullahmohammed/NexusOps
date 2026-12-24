namespace NexusOps.AgentHost.Guardrails;

/// <summary>
/// Connects to the tally and makes the first write when the service starts, so that no chat pays for either
/// (feature 043 D4). The start does not wait for it.
/// </summary>
public sealed class TallyWarmUp(IDailyTokenBudget budget) : BackgroundService
{
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => budget.WarmUpAsync(stoppingToken);
}
