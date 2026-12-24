using System.Diagnostics;
using System.Text.Json;
using System.Text.RegularExpressions;
using Npgsql;
using NpgsqlTypes;
using Xunit.Abstractions;

namespace NexusOps.IntegrationTests;

/// <summary>
/// Feature 041 with the real database, bus and orchestrator (quickstart.md section 2): an investigation
/// whose reports never came ends, old records lose their personal data or are deleted, and the note that an
/// action was reconciled, with the statements exactly as README.md gives them.
/// <para>
/// The fixture's orchestrator checks investigations every second with a limit of 30 s, and looks for old
/// records every 2 s with the default retention times. The records are written by SQL, because a test
/// cannot wait 30 days. Whole rows are compared as JSON, so a column added later is covered too.
/// </para>
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class RecordLifecycleTests(WorkflowOrchestratorFixture fixture, ITestOutputHelper output)
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(60);

    /// <summary>Long enough for three clean-ups. "Not touched" is proved after this wait.</summary>
    private static readonly TimeSpan SeveralCleanups = TimeSpan.FromSeconds(3 * WorkflowOrchestratorFixture.CleanupIntervalSeconds + 1);

    private static readonly string[] PersonalData =
    [
        "RequestedByIssuer", "RequestedBySubject", "RequestedByName",
        "DecidedByIssuer", "DecidedBySubject", "DecidedByName", "Reason", "RejectionReason"
    ];

    // ---- helpers ---------------------------------------------------------------------------------------

    private async Task<Guid> InsertActionAsync(string state, string? outcome, double endedDaysAgo, bool ended = true)
    {
        var id = Guid.NewGuid();
        await fixture.ExecuteSqlAsync(
            """
            INSERT INTO "OrderActionSagaState"
                ("CorrelationId", "CurrentState", "ActionType", "OrderId", "Amount", "Reason", "PriorStatus", "ExecutionOutcome", "ExecutionDetail",
                 "ReconciliationReason", "RequestedByIssuer", "RequestedBySubject", "RequestedByName", "DecidedByIssuer", "DecidedBySubject",
                 "DecidedByName", "RejectionReason", "ApprovalExpiresAt", "RequestedAt", "DecidedAt", "CompletedAt")
            VALUES
                (@id, @state, 'Refund', 'ORD-0002', 10, 'a reason', 'delivered', @outcome, 'what happened',
                 CASE WHEN @outcome = 'RequiresReconciliation' THEN 'order_unconfirmed' END, 'issuer', 'alice', 'Alice', 'issuer', 'bob',
                 'Bob', 'another reason', now() + interval '1 day', @at - interval '2 minutes', @at - interval '1 minute', CASE WHEN @ended THEN @at END)
            """,
            expectedRows: 1,
            Uuid(id), new NpgsqlParameter("state", state),
            new NpgsqlParameter("outcome", NpgsqlDbType.Text) { Value = (object?)outcome ?? DBNull.Value },
            new NpgsqlParameter("at", NpgsqlDbType.TimestampTz) { Value = DateTime.UtcNow.AddDays(-endedDaysAgo) },
            new NpgsqlParameter("ended", ended));
        return id;
    }

    private async Task<Guid> InsertInvestigationAsync(string state, DateTimeOffset started, DateTimeOffset? completed, string inventory = "Succeeded")
    {
        var id = Guid.NewGuid();
        await fixture.ExecuteSqlAsync(
            """
            INSERT INTO "OrderInvestigationSagaState"
                ("CorrelationId", "CurrentState", "OrderId", "OrderFinding", "InventoryFinding", "ProductFinding", "StartedAt", "CompletedAt")
            VALUES (@id, @state, 'ORD-0002', 'NotFound', @inventory, 'NotFound', @started, @completed)
            """,
            expectedRows: 1,
            Uuid(id), new NpgsqlParameter("state", state), new NpgsqlParameter("inventory", inventory),
            new NpgsqlParameter("started", NpgsqlDbType.TimestampTz) { Value = started.UtcDateTime },
            new NpgsqlParameter("completed", NpgsqlDbType.TimestampTz) { Value = (object?)completed?.UtcDateTime ?? DBNull.Value });
        return id;
    }

    private static NpgsqlParameter Uuid(Guid id) => new("id", NpgsqlDbType.Uuid) { Value = id };

    /// <summary>The whole row as text by column, or null when there is none.</summary>
    private async Task<IReadOnlyDictionary<string, string?>?> ReadAsync(string table, Guid id)
    {
        await using var connection = await fixture.OpenWorkflowDatabaseAsync();
        await using var command = new NpgsqlCommand($"SELECT to_jsonb(t)::text FROM \"{table}\" t WHERE \"CorrelationId\" = @id", connection);
        command.Parameters.Add(Uuid(id));
        return await command.ExecuteScalarAsync() is string json
            ? JsonSerializer.Deserialize<Dictionary<string, JsonElement>>(json)!
                .ToDictionary(p => p.Key, p => p.Value.ValueKind == JsonValueKind.Null ? null : p.Value.ToString())
            : null;
    }

    private Task<IReadOnlyDictionary<string, string?>?> ReadActionAsync(Guid id) => ReadAsync("OrderActionSagaState", id);

    private Task<IReadOnlyDictionary<string, string?>?> ReadInvestigationAsync(Guid id) => ReadAsync("OrderInvestigationSagaState", id);

    private static async Task EventuallyAsync(Func<Task<bool>> condition, string what)
    {
        var clock = Stopwatch.StartNew();
        while (!await condition())
        {
            Assert.True(clock.Elapsed < Wait, $"After {Wait.TotalSeconds:0} s: {what}");
            await Task.Delay(200);
        }
    }

    private Task WaitUntilCleanedAsync(Guid id) =>
        EventuallyAsync(async () => (await ReadActionAsync(id))!["PersonalDataRemovedAt"] is not null, "the action still had its personal data.");

    /// <summary>One statement of the runbook, exactly as README.md gives it, with the reference filled in.</summary>
    private static string Runbook(int number, Guid? reference = null)
    {
        var folder = new DirectoryInfo(AppContext.BaseDirectory);
        while (folder is not null && !File.Exists(Path.Combine(folder.FullName, "NexusOps.sln"))) folder = folder.Parent;
        var readme = File.ReadAllText(Path.Combine(folder!.FullName, "README.md")).ReplaceLineEndings("\n");
        var match = Assert.Single(Regex.Matches(readme, $@"^-- {number}\. .*?;$", RegexOptions.Singleline | RegexOptions.Multiline));
        if (reference is null) return match.Value;

        Assert.Contains("'<reference>'", match.Value);
        return match.Value.Replace("<reference>", reference.Value.ToString());
    }

    /// <summary>The references that a runbook statement returns.</summary>
    private async Task<IReadOnlyList<Guid>> RunAsync(string sql)
    {
        await using var connection = await fixture.OpenWorkflowDatabaseAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        await using var reader = await command.ExecuteReaderAsync();
        var found = new List<Guid>();
        while (await reader.ReadAsync()) found.Add(reader.GetGuid(reader.GetOrdinal("CorrelationId")));
        return found;
    }

    // ---- investigations (FR-001 to FR-003, FR-009) ------------------------------------------------------

    [Fact]
    public async Task AnInvestigationWhoseReportNeverCame_EndsByItself()
    {
        var refusals = (await fixture.ReadBrokerRefusalsAsync()).Count;
        var id = await InsertInvestigationAsync("Investigating", DateTimeOffset.UtcNow.AddHours(-1), null, inventory: "Pending");

        await EventuallyAsync(async () => (await ReadInvestigationAsync(id))!["CurrentState"] != "Investigating", "the investigation was still open.");

        var row = (await ReadInvestigationAsync(id))!;
        Assert.Equal("Completed", row["CurrentState"]);
        Assert.Equal("TimedOut", row["InventoryFinding"]);
        Assert.Equal("NotFound", row["OrderFinding"]);
        Assert.NotNull(row["CompletedAt"]);
        Assert.Equal(refusals, (await fixture.ReadBrokerRefusalsAsync()).Count);
    }

    [Fact]
    public async Task OnlyInvestigationsThatEndedLongAgo_AreDeleted()
    {
        var now = DateTimeOffset.UtcNow;
        var young = await InsertInvestigationAsync("Completed", now.AddDays(-20), now.AddDays(-6.9));
        var old = await InsertInvestigationAsync("Completed", now.AddDays(-20), now.AddDays(-7.1));
        var oldFailed = await InsertInvestigationAsync("Failed", now.AddDays(-20), now.AddDays(-7.1));
        var withoutAnEnd = await InsertInvestigationAsync("Failed", now.AddDays(-7.1), null);
        var before = await ReadInvestigationAsync(young);

        foreach (var id in new[] { old, oldFailed, withoutAnEnd })
        {
            await EventuallyAsync(async () => await ReadInvestigationAsync(id) is null, "an old investigation was still there.");
        }

        await Task.Delay(SeveralCleanups);
        Assert.Equal(before, await ReadInvestigationAsync(young));
    }

    // ---- actions (FR-010, FR-011, FR-013, FR-014) --------------------------------------------------------

    [Fact]
    public async Task OnlyActionsThatEndedLongAgo_LoseTheirPersonalData_AndNothingElse()
    {
        (string State, string? Outcome)[] kinds =
        [
            ("Completed", "Executed"), ("Failed", "Failed"), ("Failed", "FailedAndCompensated"), ("Failed", null), ("Rejected", null), ("Expired", null)
        ];
        var young = new List<Guid>();
        var old = new List<Guid>();
        foreach (var (state, outcome) in kinds) young.Add(await InsertActionAsync(state, outcome, 29.9));

        // Old but open: its own deadline is tomorrow, so nothing else ends it either.
        young.Add(await InsertActionAsync("AwaitingApproval", null, 400, ended: false));
        young.Add(await InsertActionAsync("Failed", "RequiresReconciliation", 400));
        var before = new Dictionary<Guid, IReadOnlyDictionary<string, string?>?>();
        foreach (var id in young) before[id] = await ReadActionAsync(id);

        foreach (var (state, outcome) in kinds)
        {
            // Written young and complete, read, and then aged in one statement, so that the clean-up cannot be faster than the reading.
            var id = await InsertActionAsync(state, outcome, 1);
            await fixture.ExecuteSqlAsync(
                """
                UPDATE "OrderActionSagaState" SET "RequestedAt" = "RequestedAt" - interval '29.1 days', "DecidedAt" = "DecidedAt" - interval '29.1 days'
                WHERE "CorrelationId" = @id
                """, 1, Uuid(id));
            before[id] = await ReadActionAsync(id);
            await fixture.ExecuteSqlAsync(
                """UPDATE "OrderActionSagaState" SET "CompletedAt" = "CompletedAt" - interval '29.1 days' WHERE "CorrelationId" = @id""", 1, Uuid(id));
            old.Add(id);
        }

        foreach (var id in old)
        {
            await WaitUntilCleanedAsync(id);
            var after = (await ReadActionAsync(id))!;
            var changed = after.Where(p => p.Value != before[id]![p.Key]).Select(p => p.Key).Order(StringComparer.Ordinal);
            Assert.Equal(PersonalData.Append("PersonalDataRemovedAt").Append("CompletedAt").Order(StringComparer.Ordinal), changed);
            Assert.All(PersonalData, column => Assert.Null(after[column]));
        }

        await Task.Delay(SeveralCleanups);
        foreach (var id in young) Assert.Equal(before[id], await ReadActionAsync(id));

        // The waiting action would show up in the other tests' list.
        await fixture.ExecuteSqlAsync("""DELETE FROM "OrderActionSagaState" WHERE "CorrelationId" = @id AND "CurrentState" = 'AwaitingApproval'""", 1, Uuid(young[6]));
    }

    // ---- the note (FR-015 to FR-017, SC-007) ---------------------------------------------------------------

    [Fact]
    public async Task TheRunbook_FindsAnOpenAction_NotesItOnce_AndThenItsDataGoesAfterItsTime()
    {
        var open = await InsertActionAsync("Failed", "RequiresReconciliation", 400);
        var executed = await InsertActionAsync("Completed", "Executed", 1);
        var before = await ReadActionAsync(open);
        await Task.Delay(SeveralCleanups);
        Assert.Equal(before, await ReadActionAsync(open));
        Assert.Contains(open, await RunAsync(Runbook(1)));

        Assert.Empty(await RunAsync(Runbook(3, executed)));
        Assert.Equal(open, Assert.Single(await RunAsync(Runbook(3, open))));
        Assert.Empty(await RunAsync(Runbook(3, open)));

        Assert.DoesNotContain(open, await RunAsync(Runbook(1)));
        await Task.Delay(SeveralCleanups);
        var noted = (await ReadActionAsync(open))!;
        Assert.Equal("ReconciledAt", Assert.Single(noted, p => p.Value != before![p.Key]).Key);

        // 31 days later.
        await fixture.ExecuteSqlAsync(
            """UPDATE "OrderActionSagaState" SET "ReconciledAt" = "ReconciledAt" - interval '31 days' WHERE "CorrelationId" = @id""", 1, Uuid(open));
        await WaitUntilCleanedAsync(open);
        var cleaned = (await ReadActionAsync(open))!;
        Assert.All(PersonalData, column => Assert.Null(cleaned[column]));
        Assert.Equal("RequiresReconciliation", cleaned["ExecutionOutcome"]);
        Assert.Null((await ReadActionAsync(executed))!["PersonalDataRemovedAt"]);
    }

    [Fact]
    public async Task ANoteOlderThanTheRecordedEnd_DoesNotCount()
    {
        // As left behind by the previous version, which does not clear the note when a late result arrives.
        var id = await InsertActionAsync("Failed", "RequiresReconciliation", 40);
        await fixture.ExecuteSqlAsync(
            """UPDATE "OrderActionSagaState" SET "ReconciledAt" = "CompletedAt" - interval '1 day' WHERE "CorrelationId" = @id""", 1, Uuid(id));

        Assert.Contains(id, await RunAsync(Runbook(1)));
        await Task.Delay(SeveralCleanups);
        Assert.Null((await ReadActionAsync(id))!["PersonalDataRemovedAt"]);
        Assert.Equal(id, Assert.Single(await RunAsync(Runbook(3, id))));
    }

    // ---- a clean-up that meets a change (research D1) -------------------------------------------------------

    [Fact]
    public async Task ACleanupThatWaitsForARowThatIsBeingCorrected_LeavesItAlone()
    {
        await using var connection = await fixture.OpenWorkflowDatabaseAsync();
        for (var attempt = 1; ; attempt++)
        {
            Assert.True(attempt <= 10, "The clean-up was faster than this test ten times.");
            var id = await InsertActionAsync("Failed", "Failed", 40);

            // As a late result does: the row gets a new end, and is held until the transaction ends.
            await using var transaction = await connection.BeginTransactionAsync();
            await using var correct = new NpgsqlCommand(
                """UPDATE "OrderActionSagaState" SET "CompletedAt" = now() WHERE "CorrelationId" = @id AND "PersonalDataRemovedAt" IS NULL""", connection, transaction);
            correct.Parameters.Add(Uuid(id));
            if (await correct.ExecuteNonQueryAsync() == 0) continue;

            await EventuallyAsync(CleanupWaitsAsync, "no clean-up waited for the row.");
            await transaction.CommitAsync();

            await Task.Delay(SeveralCleanups);
            var row = (await ReadActionAsync(id))!;
            Assert.Null(row["PersonalDataRemovedAt"]);
            Assert.All(PersonalData, column => Assert.NotNull(row[column]));
            output.WriteLine($"The clean-up waited in attempt {attempt}, and left the corrected record alone.");
            return;
        }
    }

    private async Task<bool> CleanupWaitsAsync()
    {
        await using var connection = await fixture.OpenWorkflowDatabaseAsync();
        await using var command = new NpgsqlCommand(
            """
            SELECT count(*) FROM pg_stat_activity
            WHERE wait_event_type = 'Lock' AND query LIKE 'UPDATE "OrderActionSagaState"%PersonalDataRemovedAt%' AND pid <> pg_backend_pid()
            """, connection);
        return await command.ExecuteScalarAsync() is long and > 0;
    }
}
