using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using NexusOps.Contracts.Dtos;
using NexusOps.WorkflowOrchestrator.OrderAction;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 032 (FR-002, FR-017, FR-018, research D15): the periodic check's and the list's queries agree
/// with the one deadline policy, are ordered and bounded, and translate for PostgreSQL.
/// </summary>
public class OrderActionQueriesTests
{
    private static readonly DateTimeOffset Start = new(2026, 12, 23, 8, 0, 0, TimeSpan.Zero);
    private static readonly string[] OpenStates =
        [nameof(OrderActionSaga.Validating), nameof(OrderActionSaga.AwaitingApproval), nameof(OrderActionSaga.Executing)];
    private static readonly string[] EndedStates =
        [nameof(OrderActionSaga.Completed), nameof(OrderActionSaga.Rejected), nameof(OrderActionSaga.Failed), "Expired"];

    private static OrderActionDeadlines Policy() =>
        new(Options.Create(new OrderActionLifecycleOptions()), new ManualTimeProvider(Start));

    private static OrderActionSagaState Row(string state, DateTimeOffset requestedAt, DateTimeOffset? decidedAt = null, DateTimeOffset? expiresAt = null) => new()
    {
        CorrelationId = Guid.NewGuid(),
        CurrentState = state,
        ActionType = OrderActionType.Refund,
        OrderId = "ORD-0001",
        RequestedAt = requestedAt,
        DecidedAt = decidedAt,
        ApprovalExpiresAt = expiresAt
    };

    /// <summary>One row of every state, with times before, at and after each limit, with and without a stored deadline.</summary>
    private static List<OrderActionSagaState> Rows(OrderActionDeadlines policy, DateTimeOffset now)
    {
        var rows = new List<OrderActionSagaState>();
        TimeSpan[] offsets = [TimeSpan.FromSeconds(-1), TimeSpan.Zero, TimeSpan.FromSeconds(1)];
        foreach (var offset in offsets)
        {
            // Requested so that the deadline falls at now + offset.
            rows.Add(Row(nameof(OrderActionSaga.Validating), now + offset - policy.ValidationTimeout));
            rows.Add(Row(nameof(OrderActionSaga.AwaitingApproval), now + offset - policy.ApprovalWindow));
            rows.Add(Row(nameof(OrderActionSaga.AwaitingApproval), now - TimeSpan.FromHours(3), expiresAt: now + offset));
            rows.Add(Row(nameof(OrderActionSaga.Executing), now - TimeSpan.FromHours(5), decidedAt: now + offset - policy.ExecutionTimeout));
            rows.Add(Row(nameof(OrderActionSaga.Executing), now + offset - policy.ExecutionTimeout)); // no DecidedAt
        }
        foreach (var state in EndedStates)
            rows.Add(Row(state, now - TimeSpan.FromDays(30)));
        // An action that was decided before the start, and is therefore not due until the start plus the limit.
        rows.Add(Row(nameof(OrderActionSaga.Executing), Start - TimeSpan.FromHours(2), decidedAt: Start - TimeSpan.FromHours(1)));
        return rows;
    }

    [Theory]
    [InlineData(0)]       // at the start: executing actions are inside their grace
    [InlineData(60)]      // still inside it
    [InlineData(121)]     // the grace has passed
    [InlineData(100000)]  // long after
    public void TheOverdueQueryHoldsExactlyTheRowsThatTheDeadlinesCallOverdue(int secondsAfterStart)
    {
        var policy = Policy();
        var now = Start + TimeSpan.FromSeconds(secondsAfterStart);
        var rows = Rows(policy, now);

        var overdue = OrderActionQueries.Overdue(rows.AsQueryable(), policy, now).ToList();

        var expected = rows.Where(r => policy.IsOverdue(r, now)).Select(r => r.CorrelationId).ToHashSet();
        Assert.Equal(expected.Count, overdue.Count);
        Assert.True(expected.SetEquals(overdue));
        Assert.NotEmpty(expected);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(60)]
    [InlineData(121)]
    [InlineData(100000)]
    public void ThePendingQueryHoldsExactlyTheWaitingRowsThatAreNotOverdue(int secondsAfterStart)
    {
        var policy = Policy();
        var now = Start + TimeSpan.FromSeconds(secondsAfterStart);
        var rows = Rows(policy, now);

        var pending = OrderActionQueries.Pending(rows.AsQueryable(), policy, now).Select(r => r.CorrelationId).ToList();

        var expected = rows
            .Where(r => r.CurrentState == nameof(OrderActionSaga.AwaitingApproval) && !policy.IsOverdue(r, now))
            .Select(r => r.CorrelationId).ToHashSet();
        Assert.True(expected.SetEquals(pending));
        Assert.NotEmpty(expected);
    }

    [Fact]
    public void BothAreOrderedByRequestTimeThenReference_AndBounded()
    {
        var policy = Policy();
        var now = Start + TimeSpan.FromDays(3);
        var rows = new List<OrderActionSagaState>();
        for (var i = 0; i < 600; i++)
            rows.Add(Row(nameof(OrderActionSaga.Validating), now - TimeSpan.FromHours(1) + TimeSpan.FromSeconds(i / 3))); // ties on RequestedAt
        for (var i = 0; i < 60; i++)
            rows.Add(Row(nameof(OrderActionSaga.AwaitingApproval), now - TimeSpan.FromMinutes(30) + TimeSpan.FromSeconds(i / 2)));

        var overdue = OrderActionQueries.Overdue(rows.AsQueryable(), policy, now).ToList();
        Assert.Equal(OrderActionQueries.MaxOverdue, overdue.Count);
        var byId = rows.ToDictionary(r => r.CorrelationId);
        var expectedOverdue = rows.Where(r => r.CurrentState == nameof(OrderActionSaga.Validating))
            .OrderBy(r => r.RequestedAt).ThenBy(r => r.CorrelationId).Take(500).Select(r => r.CorrelationId);
        Assert.Equal(expectedOverdue, overdue);

        var page = OrderActionQueries.PendingPage(rows.AsQueryable(), policy, now).ToList();
        Assert.Equal(OrderActionQueries.MaxListed + 1, page.Count);
        Assert.Equal(51, page.Count);
        Assert.Equal(page.OrderBy(r => r.RequestedAt).ThenBy(r => r.CorrelationId).Select(r => r.CorrelationId), page.Select(r => r.CorrelationId));
        Assert.All(page, r => Assert.Equal(nameof(OrderActionSaga.AwaitingApproval), byId[r.CorrelationId].CurrentState));
    }

    [Fact]
    public void TheBacklogIsTheCountAndTheOldestRequestOfThePendingRows()
    {
        var policy = Policy();
        var now = Start + TimeSpan.FromHours(2);
        var rows = new List<OrderActionSagaState>
        {
            Row(nameof(OrderActionSaga.AwaitingApproval), now - TimeSpan.FromMinutes(90)),
            Row(nameof(OrderActionSaga.AwaitingApproval), now - TimeSpan.FromMinutes(10)),
            Row(nameof(OrderActionSaga.AwaitingApproval), now - TimeSpan.FromDays(2)), // past its window: not pending
            Row(nameof(OrderActionSaga.Executing), now - TimeSpan.FromDays(5)),
        };

        var backlog = Assert.Single(OrderActionQueries.Backlog(rows.AsQueryable(), policy, now));

        Assert.Equal(2, backlog.Count);
        Assert.Equal(now - TimeSpan.FromMinutes(90), backlog.OldestRequestedAt);
    }

    [Fact]
    public void TheBacklogHasNoRowIfNothingWaits()
    {
        var policy = Policy();
        var rows = EndedStates.Concat(OpenStates.Where(s => s != nameof(OrderActionSaga.AwaitingApproval)))
            .Select(s => Row(s, Start)).ToList();

        Assert.Empty(OrderActionQueries.Backlog(rows.AsQueryable(), policy, Start));
    }

    private static OrderActionDbContext Db() =>
        new(new DbContextOptionsBuilder<OrderActionDbContext>()
            .UseNpgsql("Host=nowhere.invalid;Database=none;Username=none;Password=none").Options);

    [Fact]
    public void EveryQueryTranslatesForPostgreSql_WithoutAServer()
    {
        using var db = Db();
        var policy = Policy();
        var now = Start + TimeSpan.FromMinutes(5);
        var actions = db.OrderActions.AsNoTracking();

        Assert.Contains("OrderActionSagaState", OrderActionQueries.Overdue(actions, policy, now).ToQueryString());
        Assert.Contains("OrderActionSagaState", OrderActionQueries.Pending(actions, policy, now).ToQueryString());
        Assert.Contains("LIMIT", OrderActionQueries.PendingPage(actions, policy, now).ToQueryString());
        var backlogSql = OrderActionQueries.Backlog(actions, policy, now).ToQueryString();
        Assert.Contains("count(", backlogSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("min(", backlogSql, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void TheMigrationMatchesTheModel()
    {
        using var db = Db();

        Assert.False(db.Database.HasPendingModelChanges());
    }
}
