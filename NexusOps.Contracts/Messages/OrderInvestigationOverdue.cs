namespace NexusOps.Contracts.Messages;

/// <summary>
/// Published by the orchestrator's periodic check to <c>OrderInvestigationSaga</c> (feature 041): look at
/// this investigation's time limit. It carries no limit and no state, because the saga checks its own. It
/// is safe to lose, repeat or delay: the next check finds the investigation again.
/// </summary>
public sealed record OrderInvestigationOverdue(Guid CorrelationId);
