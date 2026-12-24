using System.Diagnostics;
using System.Globalization;
using MassTransit;
using NexusOps.Contracts.Bus;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;
using NexusOps.Contracts.Messages;
using Npgsql;
using NpgsqlTypes;
using Xunit.Abstractions;

namespace NexusOps.IntegrationTests;

/// <summary>
/// Feature 032 on the real bus, under 028's rights (quickstart.md §2, FR-034): an action that nobody
/// decides expires (case 1), 100 approvals that meet their deadline each end one way (case 2), an
/// execution that never reports back ends as unconfirmed (case 3), the list of pending actions
/// (case 4), and a rejection keeps its reason (case 5).
/// <para>
/// The fixture starts the orchestrator with a periodic check every second and an execution limit of 30 s
/// (<see cref="WorkflowOrchestratorFixture.SweepIntervalSeconds"/>). Every case reads its notifications as
/// <c>notification-service</c> through <see cref="NotificationTap"/>, picks its own actions out by
/// reference, and checks that the broker logged no new <c>access_refused</c> (FR-031, SC-009). Cases move a
/// deadline or a state by SQL, with a time from this process's own clock, and the statement asserts how many
/// rows it changed. Each case has its own seed orders, so none depends on another's data: ORD-0001,
/// ORD-0009 (whose refund is always refused, so it never changes), ORD-0003, ORD-0008 and ORD-0009 again.
/// </para>
/// <para>
/// A failure message names states, counts and outcomes, never a name or a reason.
/// </para>
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class ApprovalLifecycleTests(WorkflowOrchestratorFixture fixture, ITestOutputHelper output)
{
    private static readonly CallerIdentity Alice = new("dotnet-user-jwts", "alice", "alice");
    private static readonly CallerIdentity Bob = new("dotnet-user-jwts", "bob", "bob");

    private static readonly TimeSpan RowWait = TimeSpan.FromSeconds(30);
    private static readonly TimeSpan NotificationWait = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Long enough for three or more periodic checks at the fixture's interval of one second. "Exactly one"
    /// of anything is proved after this wait and not before it, because a second outcome would come from a
    /// later check.
    /// </summary>
    private static readonly TimeSpan SeveralChecks = TimeSpan.FromSeconds(5);

    private const string RowTable = "\"OrderActionSagaState\"";

    // ---- helpers ---------------------------------------------------------------------------------------

    private static NpgsqlParameter Id(Guid reference) => new("id", NpgsqlDbType.Uuid) { Value = reference };

    private static NpgsqlParameter Time(string name, DateTimeOffset moment) =>
        new(name, NpgsqlDbType.TimestampTz) { Value = moment.UtcDateTime };

    private static string Clock(DateTimeOffset moment) =>
        moment.UtcDateTime.ToString("yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture);

    private async Task<Guid> RequestRefundAsync(string orderId, decimal amount, string reason, CallerIdentity requester)
    {
        var request = (await fixture.RefundClient.GetResponse<OrderActionRequestResult>(
            new RequestOrderRefund(orderId, amount, reason, requester))).Message;
        Assert.Equal(OrderActionStatus.AwaitingApproval, request.Status);
        return request.ApprovalReference;
    }

    /// <summary>Waits until the action's row is in <paramref name="state"/>, and returns it. A wait that ends without it says what it last saw.</summary>
    private async Task<WorkflowOrchestratorFixture.OrderActionRow> WaitForStateAsync(Guid reference, string state, TimeSpan timeout)
    {
        var clock = Stopwatch.StartNew();
        string lastSeen = "no row";
        while (clock.Elapsed < timeout)
        {
            var row = await fixture.ReadOrderActionRowAsync(reference);
            if (row is not null)
            {
                lastSeen = row.CurrentState;
                if (row.CurrentState == state)
                {
                    return row;
                }
            }

            await Task.Delay(200);
        }

        Assert.Fail($"The action was not in '{state}' after {timeout.TotalSeconds:0} s; the last state seen was '{lastSeen}'.");
        return null!;
    }

    private async Task<int> RefusalCountAsync()
    {
        var refusals = await fixture.ReadBrokerRefusalsAsync();
        output.WriteLine($"access_refused lines in the broker log: {refusals.Count}");
        return refusals.Count;
    }

    private async Task AssertNoNewRefusalsAsync(int before)
    {
        var refusals = await fixture.ReadBrokerRefusalsAsync();
        output.WriteLine($"access_refused lines in the broker log after the case: {refusals.Count}");
        Assert.True(
            refusals.Count == before,
            $"The broker logged {refusals.Count - before} new access_refused line(s) during the case:{Environment.NewLine}"
            + string.Join(Environment.NewLine, refusals.Skip(before).Take(3)));
    }

    // ---- case 1: an action expires (T050; FR-002, FR-005, FR-006, SC-001) ----------------------------------

    [Fact]
    public async Task UndecidedAction_Expires_AndALateApprovalIsAnsweredExpired()
    {
        // ORD-0001: an order that could be refunded, and that no other test changes.
        const string orderId = "ORD-0001";

        var tap = await fixture.GetNotificationTapAsync();
        var refusalsBefore = await RefusalCountAsync();
        var orderBefore = await fixture.GetOrderAsync(orderId);

        var reference = await RequestRefundAsync(orderId, 10.00m, "integration test: feature 032, case 1", Alice);
        await WaitForStateAsync(reference, "AwaitingApproval", RowWait);

        // The window closed a minute ago, by this process's clock.
        var deadline = DateTimeOffset.UtcNow.AddMinutes(-1);
        await fixture.ExecuteSqlAsync(
            $"UPDATE {RowTable} SET \"ApprovalExpiresAt\" = @due WHERE \"CorrelationId\" = @id AND \"CurrentState\" = 'AwaitingApproval'",
            expectedRows: 1, Time("due", deadline), Id(reference));

        // The periodic check finds it within a few seconds; 30 s is the bound, not the expectation.
        var expired = await WaitForStateAsync(reference, "Expired", RowWait);
        Assert.Null(expired.DecidedBySubject);
        Assert.Null(expired.DecidedAt);
        Assert.Null(expired.ExecutionOutcome);
        Assert.Null(expired.ReconciliationReason);
        Assert.NotNull(expired.CompletedAt);

        var notices = await tap.WaitForAsync(reference, 1, NotificationWait);
        var notice = Assert.Single(notices);
        Assert.Equal("Expired", notice.Outcome);
        Assert.Equal("Refund", notice.ActionType);
        Assert.Equal(orderId, notice.OrderId);
        Assert.Equal($"The refund for order {orderId} expired without a decision. Nothing was executed.", notice.Message);

        // bob's approval comes after the window closed, and is answered Expired with the closing time.
        var late = (await fixture.ApproveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(reference, Bob))).Message;
        Assert.Equal(OrderActionDecisionOutcome.Expired, late.DecisionStatus);
        Assert.Null(late.ExecutionOutcome);
        Assert.Equal(
            $"The approval window for this action closed at {Clock(expired.ApprovalExpiresAt!.Value)} UTC without a decision. Nothing was executed. Request the action again.",
            late.Message);

        // The deadline that was stored is the one this test set, to the second.
        Assert.Equal(Clock(deadline), Clock(expired.ApprovalExpiresAt!.Value));

        var after = await fixture.ReadOrderActionRowAsync(reference);
        Assert.Equal("Expired", after!.CurrentState);
        Assert.Null(after.DecidedBySubject);

        var orderAfter = await fixture.GetOrderAsync(orderId);
        Assert.Equal(orderBefore.Status, orderAfter.Status);
        Assert.Equal(orderBefore.RefundedAmount, orderAfter.RefundedAmount);

        // Still one notification, after several more checks.
        await Task.Delay(SeveralChecks);
        Assert.Single(tap.For(reference));

        await AssertNoNewRefusalsAsync(refusalsBefore);
    }

    // ---- case 2: 100 approvals that meet their deadline (T051; FR-004, FR-027, SC-002) ----------------------

    private sealed record Answer(OrderActionDecisionResult? Result, string? Failure);

    private async Task<Answer> SendApprovalAsync(Guid reference)
    {
        try
        {
            var response = await fixture.ApproveClient.GetResponse<OrderActionDecisionResult>(
                new ApproveOrderAction(reference, Bob), CancellationToken.None, RequestTimeout.After(s: 60));
            return new Answer(response.Message, null);
        }
        catch (Exception ex)
        {
            // The type only: the test reports it, and nothing else about the request.
            return new Answer(null, ex.GetType().Name);
        }
    }

    /// <summary>
    /// Waits until the wall clock reaches <paramref name="moment"/>, in steps of at most 15 ms. One long
    /// <c>Task.Delay</c> came back 750 ms early on the development machine in the design spike, and every
    /// approval then fell on one side of its deadline.
    /// </summary>
    private static async Task WaitUntilAsync(DateTimeOffset moment)
    {
        var step = TimeSpan.FromMilliseconds(15);
        while (true)
        {
            var remaining = moment - DateTimeOffset.UtcNow;
            if (remaining <= TimeSpan.Zero)
            {
                return;
            }

            await Task.Delay(remaining < step ? remaining : step);
        }
    }

    [Fact]
    public async Task HundredApprovalsAtTheirDeadline_EachEndsOneWay_WithOneNotification()
    {
        // ORD-0009: cancelled in the seed data, so its refund is always refused and the order never changes.
        const string orderId = "ORD-0009";
        const int count = 100;
        var offsetSpread = TimeSpan.FromMilliseconds(1000);
        var deadlineSpacing = TimeSpan.FromMilliseconds(20);

        // Feature 041 (research D8): 85 approvals race their deadline closely, as described below. On a slow
        // machine they can all fall on one side of it, so 10 more go out long before their deadline and 5 long
        // after it. These 15 have only one right end, whatever the machine does within several seconds.
        var earlyMargin = TimeSpan.FromSeconds(15);
        var lateMargin = TimeSpan.FromSeconds(3);
        static bool IsEarly(int index) => index % 10 == 0;
        static bool IsLate(int index) => index % 20 == 5;
        var close = Enumerable.Range(0, count).Where(index => !IsEarly(index) && !IsLate(index)).ToArray();
        Assert.Equal((10, 5, 85), (Enumerable.Range(0, count).Count(IsEarly), Enumerable.Range(0, count).Count(IsLate), close.Length));

        var tap = await fixture.GetNotificationTapAsync();
        var refusalsBefore = await RefusalCountAsync();
        await using var orchestrator = await OrchestratorTestBus.StartAsync(
            await fixture.GetBusConnectionStringAsync(BusParticipant.WorkflowOrchestrator));

        // A warm-up: one action approved and refused first, so that the first of the 100 does not pay for
        // the cold paths (the model, the consumers, the connection pools).
        var warmUp = await RequestRefundAsync(orderId, 10.00m, "integration test: feature 032, case 2 warm-up", Alice);
        var warmAnswer = (await fixture.ApproveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(warmUp, Bob))).Message;
        Assert.Equal(OrderActionDecisionOutcome.Approved, warmAnswer.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.Failed, warmAnswer.ExecutionOutcome);

        // The 100 requests, ten at a time so that the validation leg is not flooded.
        var references = new Guid[count];
        using (var gate = new SemaphoreSlim(10))
        {
            await Task.WhenAll(Enumerable.Range(0, count).Select(async index =>
            {
                await gate.WaitAsync();
                try
                {
                    references[index] = await RequestRefundAsync(orderId, 10.00m, "integration test: feature 032, case 2", Alice);
                }
                finally
                {
                    gate.Release();
                }
            }));
        }

        // The timed part starts only when all 100 wait for a decision.
        var waiting = Stopwatch.StartNew();
        IReadOnlyDictionary<Guid, WorkflowOrchestratorFixture.OrderActionRow> rows;
        while (true)
        {
            rows = await fixture.ReadOrderActionRowsAsync(references);
            if (rows.Count == count && rows.Values.All(r => r.CurrentState == "AwaitingApproval"))
            {
                break;
            }

            Assert.True(
                waiting.Elapsed < TimeSpan.FromSeconds(60),
                $"After 60 s, {rows.Count(r => r.Value.CurrentState == "AwaitingApproval")} of {count} actions were waiting for a decision "
                + $"({rows.Count} rows; states: {Histogram(rows)}).");
            await Task.Delay(200);
        }

        // One statement gives the 100 actions deadlines 20 ms apart, beginning a few seconds from now; the early ones' are later.
        var first = DateTimeOffset.UtcNow.AddSeconds(6);
        var deadlines = Enumerable.Range(0, count).Select(index => first + index * deadlineSpacing + (IsEarly(index) ? earlyMargin : TimeSpan.Zero)).ToArray();
        await fixture.ExecuteSqlAsync(
            $"""
            UPDATE {RowTable} AS s SET "ApprovalExpiresAt" = d.due
            FROM unnest(@ids, @dues) AS d(id, due)
            WHERE s."CorrelationId" = d.id AND s."CurrentState" = 'AwaitingApproval'
            """,
            expectedRows: count,
            new NpgsqlParameter("ids", NpgsqlDbType.Array | NpgsqlDbType.Uuid) { Value = references },
            new NpgsqlParameter("dues", NpgsqlDbType.Array | NpgsqlDbType.TimestampTz) { Value = deadlines.Select(d => d.UtcDateTime).ToArray() });

        // The approval of each close action goes out between 500 ms before its deadline and 500 ms after it. The
        // 85 offsets are evenly spaced, and dealt out in a mixed order from a fixed seed.
        var dealt = close
            .Select((_, step) => TimeSpan.FromMilliseconds(-offsetSpread.TotalMilliseconds / 2 + step * offsetSpread.TotalMilliseconds / (close.Length - 1)))
            .ToArray();
        var random = new Random(32);
        for (var i = dealt.Length - 1; i > 0; i--)
        {
            var j = random.Next(i + 1);
            (dealt[i], dealt[j]) = (dealt[j], dealt[i]);
        }

        var offsets = Enumerable.Range(0, count).Select(index => IsEarly(index) ? -earlyMargin : lateMargin).ToArray();
        for (var i = 0; i < close.Length; i++)
        {
            offsets[close[i]] = dealt[i];
        }

        // Two events per action: bob's approval around the deadline, and an overdue message exactly at it, which
        // stands for the periodic check of a second orchestrator (FR-027).
        var events = Enumerable.Range(0, count)
            .SelectMany(index => new[]
            {
                (At: deadlines[index] + offsets[index], Index: index, Approval: true),
                (At: deadlines[index], Index: index, Approval: false),
            })
            .OrderBy(e => e.At)
            .ToList();

        var answers = new Task<Answer>[count];
        var publishes = new List<Task>(count);
        var latest = TimeSpan.Zero;
        foreach (var scheduled in events)
        {
            await WaitUntilAsync(scheduled.At);
            var late = DateTimeOffset.UtcNow - scheduled.At;
            if (late > latest)
            {
                latest = late;
            }

            if (scheduled.Approval)
            {
                answers[scheduled.Index] = SendApprovalAsync(references[scheduled.Index]);
            }
            else
            {
                publishes.Add(orchestrator.Publish(new OrderActionOverdue(references[scheduled.Index])));
            }
        }

        output.WriteLine($"The slowest event went out {latest.TotalMilliseconds:0} ms after its moment.");

        await Task.WhenAll(publishes);
        var results = await Task.WhenAll(answers);

        // Every row ends, and the notifications arrive.
        var ending = Stopwatch.StartNew();
        while (true)
        {
            rows = await fixture.ReadOrderActionRowsAsync(references);
            var open = rows.Count(r => r.Value.CurrentState is "Validating" or "AwaitingApproval" or "Executing");
            if (rows.Count == count && open == 0)
            {
                break;
            }

            Assert.True(
                ending.Elapsed < TimeSpan.FromSeconds(90),
                $"After 90 s, {open} of {count} actions had not ended ({rows.Count} rows; states: {Histogram(rows)}).");
            await Task.Delay(250);
        }

        while (references.Count(reference => tap.For(reference).Count == 0) > 0)
        {
            Assert.True(
                ending.Elapsed < TimeSpan.FromSeconds(120),
                $"After 120 s, {references.Count(reference => tap.For(reference).Count == 0)} of {count} actions had no notification "
                + $"(the tap read {tap.Total} in all, {tap.Unreadable} unreadable).");
            await Task.Delay(250);
        }

        // Then a few more checks: a second outcome, if there were one, would come from one of them.
        await Task.Delay(SeveralChecks);
        rows = await fixture.ReadOrderActionRowsAsync(references);

        var approved = 0;
        var expired = 0;
        var closeApproved = 0;
        var problems = new List<string>();
        for (var index = 0; index < count; index++)
        {
            var reference = references[index];
            var answer = results[index];
            var notices = tap.For(reference);
            if (!rows.TryGetValue(reference, out var row))
            {
                problems.Add($"#{index}: no row");
                continue;
            }

            if (answer.Result is null)
            {
                problems.Add($"#{index}: the approval got no answer ({answer.Failure})");
                continue;
            }

            if ((IsEarly(index) && answer.Result.DecisionStatus != OrderActionDecisionOutcome.Approved)
                || (IsLate(index) && answer.Result.DecisionStatus != OrderActionDecisionOutcome.Expired))
            {
                problems.Add(
                    $"#{index}: its approval was planned {offsets[index].TotalSeconds:+0;-0} s from its deadline, but the answer was "
                    + $"{answer.Result.DecisionStatus} (the slowest event went out {latest.TotalMilliseconds:0} ms late)");
                continue;
            }

            switch (answer.Result.DecisionStatus)
            {
                case OrderActionDecisionOutcome.Approved:
                    approved++;
                    closeApproved += IsEarly(index) ? 0 : 1;
                    if (answer.Result.ExecutionOutcome != OrderActionExecutionOutcome.Failed
                        || row.CurrentState != "Failed"
                        || row.DecidedBySubject != Bob.Subject
                        || row.ExecutionOutcome != nameof(OrderActionExecutionOutcome.Failed)
                        || notices.Count != 1
                        || notices[0].Outcome != "Failed")
                    {
                        problems.Add(
                            $"#{index}: approved, but the answer's outcome is {answer.Result.ExecutionOutcome}, the row is {row.CurrentState}"
                            + $" / {row.ExecutionOutcome ?? "no outcome"} / {(row.DecidedBySubject is null ? "no decider" : "a decider")},"
                            + $" and there are {notices.Count} notification(s) [{string.Join(", ", notices.Select(n => n.Outcome))}]");
                    }

                    break;

                case OrderActionDecisionOutcome.Expired:
                    expired++;
                    if (row.CurrentState != "Expired"
                        || row.DecidedBySubject is not null
                        || row.DecidedAt is not null
                        || row.ExecutionOutcome is not null
                        || notices.Count != 1
                        || notices[0].Outcome != "Expired")
                    {
                        problems.Add(
                            $"#{index}: expired, but the row is {row.CurrentState} / {row.ExecutionOutcome ?? "no outcome"} / "
                            + $"{(row.DecidedBySubject is null ? "no decider" : "a decider")}, and there are {notices.Count} notification(s) "
                            + $"[{string.Join(", ", notices.Select(n => n.Outcome))}]");
                    }

                    break;

                default:
                    problems.Add($"#{index}: the answer was {answer.Result.DecisionStatus}");
                    break;
            }
        }

        output.WriteLine($"Approved before the deadline: {approved}. Expired first: {expired}. Of the {close.Length} close ones, {closeApproved} were approved.");
        Assert.True(problems.Count == 0, $"{problems.Count} of {count} actions ended inconsistently:{Environment.NewLine}{string.Join(Environment.NewLine, problems.Take(10))}");
        Assert.True(
            approved > 0 && expired > 0,
            $"Both sides of the deadline must win at least once; {approved} approvals won and {expired} expiries won.");
        Assert.Equal(count, approved + expired);

        Assert.Equal("cancelled", (await fixture.GetOrderAsync(orderId)).Status);
        await AssertNoNewRefusalsAsync(refusalsBefore);
    }

    private static string Histogram(IReadOnlyDictionary<Guid, WorkflowOrchestratorFixture.OrderActionRow> rows) =>
        string.Join(", ", rows.Values.GroupBy(r => r.CurrentState).OrderBy(g => g.Key).Select(g => $"{g.Key}: {g.Count()}"));

    // ---- case 3: an execution with no message left (T052; FR-008 to FR-010, FR-013) ------------------------

    [Fact]
    public async Task ExecutionThatNeverReportsBack_EndsAsUnconfirmed_WithOneNotification()
    {
        // ORD-0003: an order that no other test changes (the investigation test only reads it).
        const string orderId = "ORD-0003";

        var tap = await fixture.GetNotificationTapAsync();
        var refusalsBefore = await RefusalCountAsync();
        var orderBefore = await fixture.GetOrderAsync(orderId);

        var reference = await RequestRefundAsync(orderId, 10.00m, "integration test: feature 032, case 3", Alice);
        await WaitForStateAsync(reference, "AwaitingApproval", RowWait);

        // As if bob had approved an hour ago and the execution message had been lost.
        await fixture.ExecuteSqlAsync(
            $"""
            UPDATE {RowTable} SET "CurrentState" = 'Executing', "DecidedAt" = @decided,
                "DecidedByIssuer" = @issuer, "DecidedBySubject" = @subject, "DecidedByName" = @display
            WHERE "CorrelationId" = @id AND "CurrentState" = 'AwaitingApproval'
            """,
            expectedRows: 1,
            Time("decided", DateTimeOffset.UtcNow.AddHours(-1)),
            new NpgsqlParameter("issuer", Bob.Issuer), new NpgsqlParameter("subject", Bob.Subject), new NpgsqlParameter("display", Bob.DisplayName),
            Id(reference));

        // The limit of 30 s may start with the orchestrator, which started a while ago, so this is quick; 90 s is the bound.
        var ended = await WaitForStateAsync(reference, "Failed", TimeSpan.FromSeconds(90));
        Assert.Equal(nameof(OrderActionExecutionOutcome.RequiresReconciliation), ended.ExecutionOutcome);
        Assert.Equal(ReconciliationReasons.ExecutionUnconfirmed, ended.ReconciliationReason);
        Assert.NotNull(ended.CompletedAt);

        var description =
            $"Refund for order {orderId}: the execution did not report back within its limit ({WorkflowOrchestratorFixture.ExecutionTimeoutSeconds} s), "
            + "so none, some or all of the change may have been made. Check the order before acting.";
        Assert.Equal(description, ended.ExecutionDetail);

        var notices = await tap.WaitForAsync(reference, 1, NotificationWait);
        var notice = Assert.Single(notices);
        Assert.Equal(nameof(OrderActionExecutionOutcome.RequiresReconciliation), notice.Outcome);
        Assert.Equal(description, notice.Message);

        // A later approval is told what was recorded, with the description.
        var later = (await fixture.ApproveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(reference, Bob))).Message;
        Assert.Equal(OrderActionDecisionOutcome.AlreadyDecided, later.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.RequiresReconciliation, later.ExecutionOutcome);
        Assert.Equal($"This action has already been decided. Outcome: RequiresReconciliation. {description}", later.Message);

        // Nothing was executed, so the order is as it was, and the periodic check does not end the action twice.
        var orderAfter = await fixture.GetOrderAsync(orderId);
        Assert.Equal(orderBefore.Status, orderAfter.Status);
        Assert.Equal(orderBefore.RefundedAmount, orderAfter.RefundedAmount);

        await Task.Delay(SeveralChecks);
        Assert.Single(tap.For(reference));

        await AssertNoNewRefusalsAsync(refusalsBefore);
    }

    // ---- case 4: the list (T053; FR-015 to FR-018, FR-020, SC-004) -----------------------------------------

    [Fact]
    public async Task ListOfPendingActions_MarksEachForTheCaller_InOrder_AndDropsWhatWasDecided()
    {
        const decimal amount = 10.00m;
        var reasonOfFirst = $"integration test: feature 032, case 4, {Guid.NewGuid():N}";

        var tap = await fixture.GetNotificationTapAsync();
        var refusalsBefore = await RefusalCountAsync();
        var before = DateTimeOffset.UtcNow;

        // alice's own request on ORD-0008, bob's on ORD-0009, and another of alice's on ORD-0009. One at a
        // time, so that their requests come in this order.
        var first = await RequestRefundAsync("ORD-0008", amount, reasonOfFirst, Alice);
        await WaitForStateAsync(first, "AwaitingApproval", RowWait);
        var second = await RequestRefundAsync("ORD-0009", amount, "integration test: feature 032, case 4, bob's own", Bob);
        await WaitForStateAsync(second, "AwaitingApproval", RowWait);
        var third = await RequestRefundAsync("ORD-0009", amount, "integration test: feature 032, case 4, no requester", Alice);
        await WaitForStateAsync(third, "AwaitingApproval", RowWait);

        // No requester is recorded for the third, as for an action that waited across feature 025's upgrade.
        await fixture.ExecuteSqlAsync(
            $"""
            UPDATE {RowTable} SET "RequestedByIssuer" = NULL, "RequestedBySubject" = NULL, "RequestedByName" = NULL
            WHERE "CorrelationId" = @id AND "CurrentState" = 'AwaitingApproval'
            """,
            expectedRows: 1, Id(third));

        // bob's list holds the three, in the order they were requested.
        var list = (await fixture.ListClient.GetResponse<PendingOrderActionList>(new ListPendingOrderActions(Bob))).Message;
        var ours = new[] { first, second, third };
        var position = ours.Select(reference => list.Items.ToList().FindIndex(i => i.ApprovalReference == reference)).ToArray();
        Assert.True(
            position.All(p => p >= 0),
            $"bob's list holds {position.Count(p => p >= 0)} of the 3 actions (it has {list.Items.Count} items and {list.TotalPending} pending in all).");
        Assert.True(position[0] < position[1] && position[1] < position[2], $"The three are listed in positions {string.Join(", ", position)}; expected them in the order they were requested.");
        Assert.True(list.TotalPending >= 3 && list.TotalPending >= list.Items.Count, $"The list says {list.TotalPending} are pending and shows {list.Items.Count}.");

        PendingOrderAction Item(Guid reference) => list.Items[list.Items.ToList().FindIndex(i => i.ApprovalReference == reference)];

        var one = Item(first);
        Assert.Null(one.CannotApprove);
        Assert.Equal(OrderActionType.Refund, one.ActionType);
        Assert.Equal("ORD-0008", one.OrderId);
        Assert.Equal(amount, one.Amount);
        Assert.Equal(Alice.DisplayName, one.RequestedByName);
        Assert.True(one.Reason == reasonOfFirst, "The first item does not carry the reason of the request.");

        var two = Item(second);
        Assert.Equal(CannotApproveReasons.OwnRequest, two.CannotApprove);
        Assert.Equal(Bob.DisplayName, two.RequestedByName);

        var three = Item(third);
        Assert.Equal(CannotApproveReasons.RequesterUnknown, three.CannotApprove);
        Assert.Null(three.RequestedByName);

        // About 24 hours after the request (the default window), by this process's clock and by the item's own.
        foreach (var item in new[] { one, two, three })
        {
            Assert.True(
                Math.Abs((item.ExpiresAt - item.RequestedAt - TimeSpan.FromHours(24)).TotalSeconds) < 60,
                $"An item expires {(item.ExpiresAt - item.RequestedAt).TotalHours:0.00} hours after its request; expected about 24.");
            Assert.True(
                item.RequestedAt >= before - TimeSpan.FromSeconds(5) && item.RequestedAt <= DateTimeOffset.UtcNow + TimeSpan.FromSeconds(5),
                "An item's request time is not between the start of the case and now.");
        }

        // bob approves the first, by the reference he finds in the list through its reason.
        var found = list.Items.Where(i => i.Reason == reasonOfFirst).ToList();
        Assert.True(found.Count == 1, $"{found.Count} items carry the reason of the first request; expected 1.");
        var approval = (await fixture.ApproveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(found[0].ApprovalReference, Bob))).Message;
        Assert.Equal(OrderActionDecisionOutcome.Approved, approval.DecisionStatus);
        Assert.Equal(OrderActionExecutionOutcome.Executed, approval.ExecutionOutcome);

        // The next list no longer holds it, and still holds the other two.
        var next = (await fixture.ListClient.GetResponse<PendingOrderActionList>(new ListPendingOrderActions(Bob))).Message;
        Assert.DoesNotContain(next.Items, i => i.ApprovalReference == first);
        Assert.Contains(next.Items, i => i.ApprovalReference == second);
        Assert.Contains(next.Items, i => i.ApprovalReference == third);

        // He rejects the other two: his own, and the one with no requester.
        foreach (var reference in new[] { second, third })
        {
            var rejection = (await fixture.RejectClient.GetResponse<OrderActionDecisionResult>(
                new RejectOrderAction(reference, Reason: null, Bob))).Message;
            Assert.Equal(OrderActionDecisionOutcome.Rejected, rejection.DecisionStatus);
        }

        var last = (await fixture.ListClient.GetResponse<PendingOrderActionList>(new ListPendingOrderActions(Bob))).Message;
        Assert.DoesNotContain(last.Items, i => ours.Contains(i.ApprovalReference));

        // ORD-0008 is refunded, once.
        var order = await fixture.GetOrderAsync("ORD-0008");
        Assert.Equal("refunded", order.Status);
        Assert.Equal(amount, order.RefundedAmount);

        Assert.Equal("Executed", Assert.Single(await tap.WaitForAsync(first, 1, NotificationWait)).Outcome);

        await AssertNoNewRefusalsAsync(refusalsBefore);
    }

    // ---- feature 043: an approver of another identity provider (FR-022) --------------------------------------

    [Fact]
    public async Task AnActionFromAnotherProvider_IsMarked_CannotBeApproved_AndCanBeRejected()
    {
        const string orderId = "ORD-0009";
        var refusalsBefore = await RefusalCountAsync();
        var orderBefore = await fixture.GetOrderAsync(orderId);
        var reference = await RequestRefundAsync(orderId, 1.00m, "integration test: feature 043, another provider", Alice);
        await WaitForStateAsync(reference, "AwaitingApproval", RowWait);
        // The same person after a change of provider: another issuer, and a new subject.
        var aliceElsewhere = new CallerIdentity("https://new-provider.example", "a-new-subject", "alice");

        var item = Assert.Single(
            (await fixture.ListClient.GetResponse<PendingOrderActionList>(new ListPendingOrderActions(aliceElsewhere))).Message.Items,
            i => i.ApprovalReference == reference);
        Assert.Equal(CannotApproveReasons.OtherProvider, item.CannotApprove);

        var refused = (await fixture.ApproveClient.GetResponse<OrderActionDecisionResult>(new ApproveOrderAction(reference, aliceElsewhere))).Message;
        Assert.Equal(OrderActionDecisionOutcome.RequesterFromAnotherProvider, refused.DecisionStatus);
        var row = await fixture.ReadOrderActionRowAsync(reference);
        Assert.Equal("AwaitingApproval", row!.CurrentState);
        Assert.Null(row.DecidedAt);

        var rejected = (await fixture.RejectClient.GetResponse<OrderActionDecisionResult>(
            new RejectOrderAction(reference, "requested under the old provider", aliceElsewhere))).Message;
        Assert.Equal(OrderActionDecisionOutcome.Rejected, rejected.DecisionStatus);

        var orderAfter = await fixture.GetOrderAsync(orderId);
        Assert.Equal(orderBefore.Status, orderAfter.Status);
        Assert.Equal(orderBefore.RefundedAmount, orderAfter.RefundedAmount);
        await AssertNoNewRefusalsAsync(refusalsBefore);
    }

    // ---- case 5: a rejection with a reason (T054; FR-021, FR-023, SC-006) ----------------------------------

    [Fact]
    public async Task RejectionReason_IsKeptWordForWord_InTheRowAndTheNotification()
    {
        // ORD-0009 again: a refund that is rejected changes nothing in any case.
        const string orderId = "ORD-0009";

        // A line break, an emoji (a surrogate pair) and quotes, with a mark that makes it this case's own.
        var reason = $"Duplicate of ORD-0004:\nrefund \"already\" sent \U0001F600, it's 'settled' {Guid.NewGuid():N}";

        var tap = await fixture.GetNotificationTapAsync();
        var refusalsBefore = await RefusalCountAsync();

        var reference = await RequestRefundAsync(orderId, 10.00m, "integration test: feature 032, case 5", Alice);
        await WaitForStateAsync(reference, "AwaitingApproval", RowWait);

        var rejection = (await fixture.RejectClient.GetResponse<OrderActionDecisionResult>(
            new RejectOrderAction(reference, reason, Bob))).Message;
        Assert.Equal(OrderActionDecisionOutcome.Rejected, rejection.DecisionStatus);
        Assert.Equal($"The refund for order {orderId} was rejected.", rejection.Message);
        Assert.False(rejection.Message.Contains(reason, StringComparison.Ordinal), "The approver's own answer repeats the reason.");

        // The row has it word for word, beside the decider.
        var row = await fixture.ReadOrderActionRowAsync(reference);
        Assert.NotNull(row);
        Assert.Equal("Rejected", row!.CurrentState);
        Assert.Equal(Bob.Subject, row.DecidedBySubject);
        Assert.True(row.RejectionReason == reason, "The stored reason is not the reason that was sent.");

        // So does the notification, which ends with it.
        await tap.WaitForAsync(reference, 1, NotificationWait);
        await Task.Delay(SeveralChecks);
        var notice = Assert.Single(tap.For(reference));
        Assert.Equal("Rejected", notice.Outcome);
        Assert.True(
            notice.Message == $"The refund for order {orderId} was rejected. Reason: {reason}",
            "The notification is not the text for a rejection followed by the reason, word for word.");

        Assert.Equal("cancelled", (await fixture.GetOrderAsync(orderId)).Status);
        await AssertNoNewRefusalsAsync(refusalsBefore);
    }
}
