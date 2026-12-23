namespace NexusOps.Contracts.Messages;

/// <summary>
/// Published by the orchestrator's periodic check to <c>OrderActionSaga</c> (feature 032): look at this
/// action's deadline. It carries no deadline and no state, because the saga checks its own. It is safe
/// to lose, repeat or delay: the next check finds the action again.
/// </summary>
public sealed record OrderActionOverdue(Guid CorrelationId);
