using System.Data;
using System.Data.Common;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Options;
using NexusOps.WorkflowOrchestrator.OrderAction;
using NexusOps.WorkflowOrchestrator.OrderInvestigation;

namespace NexusOps.Tests.WorkflowOrchestrator;

/// <summary>
/// Feature 041 (FR-010, FR-013, research D1): the two statements that change or delete old records, as
/// the database would get them. No database is needed: the connection is never opened, and each command is
/// caught before it is sent. What they do to real rows is the integration suite's part, but that runs only
/// after a merge, and a wrong statement here removes data for good.
/// </summary>
public class RetentionSqlTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    private sealed class NoConnection : DbConnectionInterceptor
    {
        public override ValueTask<InterceptionResult> ConnectionOpeningAsync(
            DbConnection connection, ConnectionEventData eventData, InterceptionResult result, CancellationToken cancellationToken = default) =>
            ValueTask.FromResult(InterceptionResult.Suppress());
    }

    private sealed class Capture : DbCommandInterceptor
    {
        public List<string> Statements { get; } = [];

        public override ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            Statements.Add(command.CommandText);
            return ValueTask.FromResult(InterceptionResult<int>.SuppressWithResult(1));
        }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Statements.Add(command.CommandText);
            return ValueTask.FromResult(InterceptionResult<DbDataReader>.SuppressWithResult(new DataTable().CreateDataReader()));
        }
    }

    private static DbContextOptions<T> Options<T>(Capture capture) where T : DbContext =>
        new DbContextOptionsBuilder<T>().UseNpgsql("Host=nowhere.invalid").AddInterceptors(new NoConnection(), capture).Options;

    private static async Task<string> StatementAsync(Func<Capture, Task> run)
    {
        var capture = new Capture();
        await run(capture);
        return Assert.Single(capture.Statements).ReplaceLineEndings(" ");
    }

    private static Task<string> RemovalAsync() => StatementAsync(async capture =>
    {
        await using var db = new OrderActionDbContext(Options<OrderActionDbContext>(capture));
        await new OrderActionRetentionStore(db).RemovePersonalDataAsync([Guid.NewGuid()], Now.AddDays(-30), Now, CancellationToken.None);
    });

    private static Task<string> DeletionAsync() => StatementAsync(async capture =>
    {
        await using var db = new OrderInvestigationDbContext(Options<OrderInvestigationDbContext>(capture));
        var limit = new OrderInvestigationLimit(
            Microsoft.Extensions.Options.Options.Create(new OrderInvestigationLifecycleOptions()), new FixedTimeProvider(Now));
        await new OrderInvestigationStore(db, limit).DeleteAsync([Guid.NewGuid()], Now.AddDays(-7), CancellationToken.None);
    });

    [Fact]
    public async Task TheRemoval_EmptiesExactlyTheEightColumns_AndWritesTheTime()
    {
        var match = Regex.Match(await RemovalAsync(), @"^UPDATE ""OrderActionSagaState"" AS (\w+) SET (.*?) WHERE (.*)$");
        Assert.True(match.Success, "Not one plain UPDATE.");
        var sets = Regex.Matches(match.Groups[2].Value, @"""(\w+)"" = (NULL|@\w+)").ToDictionary(m => m.Groups[1].Value, m => m.Groups[2].Value);

        Assert.Equal(
            new[]
            {
                "DecidedByIssuer", "DecidedByName", "DecidedBySubject", "Reason", "RejectionReason",
                "RequestedByIssuer", "RequestedByName", "RequestedBySubject"
            },
            sets.Where(s => s.Value == "NULL" || s.Key != "PersonalDataRemovedAt").Select(s => s.Key).Order(StringComparer.Ordinal));
        Assert.StartsWith("@", sets["PersonalDataRemovedAt"]);
        Assert.Equal(9, sets.Count);
        Assert.Equal(8, match.Groups[2].Value.Count(c => c == ','));
    }

    [Fact]
    public async Task TheRemoval_RepeatsEveryCondition_OnTheRowItself()
    {
        var where = Regex.Match(await RemovalAsync(), " WHERE (.*)$").Groups[1].Value;

        foreach (var column in new[]
                 {
                     "PersonalDataRemovedAt", "CurrentState", "CompletedAt", "DecidedAt", "RequestedAt",
                     "ExecutionOutcome", "ReconciledAt", "CorrelationId"
                 })
        {
            Assert.Contains($"\"{column}\"", where);
        }

        // A condition inside a subquery is not checked again after a wait for the row (research D1).
        Assert.DoesNotContain("SELECT", where);
        Assert.DoesNotContain("LIMIT", where);
    }

    [Fact]
    public async Task TheDeletion_RepeatsEveryCondition_OnTheRowItself()
    {
        var match = Regex.Match(await DeletionAsync(), @"^DELETE FROM ""OrderInvestigationSagaState"" AS \w+ WHERE (.*)$");
        Assert.True(match.Success, "Not one plain DELETE.");

        foreach (var column in new[] { "CurrentState", "CompletedAt", "StartedAt", "CorrelationId" })
        {
            Assert.Contains($"\"{column}\"", match.Groups[1].Value);
        }

        Assert.DoesNotContain("SELECT", match.Groups[1].Value);
        Assert.DoesNotContain("LIMIT", match.Groups[1].Value);
    }

    [Fact]
    public async Task TheSearches_AreTranslated_WithAnOrderAndALimit()
    {
        var actions = await StatementAsync(async capture =>
        {
            await using var db = new OrderActionDbContext(Options<OrderActionDbContext>(capture));
            await new OrderActionRetentionStore(db).FindDueAsync(Now.AddDays(-30), 1000, CancellationToken.None);
        });
        var investigations = await StatementAsync(async capture =>
        {
            await using var db = new OrderInvestigationDbContext(Options<OrderInvestigationDbContext>(capture));
            var limit = new OrderInvestigationLimit(
                Microsoft.Extensions.Options.Options.Create(new OrderInvestigationLifecycleOptions()), new FixedTimeProvider(Now));
            await new OrderInvestigationStore(db, limit).FindDueForDeletionAsync(Now.AddDays(-7), 1000, CancellationToken.None);
        });

        Assert.All([actions, investigations], sql => Assert.Matches("^SELECT .*ORDER BY .*LIMIT @", sql));
        Assert.Contains("'RequiresReconciliation'", actions);
    }
}
