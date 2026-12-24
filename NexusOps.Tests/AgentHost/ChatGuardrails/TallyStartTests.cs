using System.Diagnostics;
using System.Net;
using System.Reflection;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.AgentHost.Guardrails;
using NexusOps.AgentHost.Services;
using StackExchange.Redis;

namespace NexusOps.Tests.AgentHost.ChatGuardrails;

/// <summary>
/// Feature 043 US4 (FR-019, research D4): a slow first write is no outage, a real outage is reported even without a
/// chat, and nobody waits for the connection.
/// </summary>
public class TallyStartTests
{
    private static async Task<(ChatGuardrailTestHost Host, CapturingLoggerProvider Logs)> StartAsync(FakeTokenTallyStore tally)
    {
        var logs = new CapturingLoggerProvider();
        return (await ChatGuardrailTestHost.StartAsync(tally: tally, logging: l => l.AddProvider(logs).SetMinimumLevel(LogLevel.Trace)), logs);
    }

    private static string[] TallyEvents(CapturingLoggerProvider logs) =>
        [.. logs.Entries.Select(e => e.Message.Split(' ')[0]).Where(m => m.StartsWith("chat_guardrail.tally_"))];

    [Fact]
    public async Task AFirstWriteOf400Milliseconds_LogsNothing_BeforeAndAfterTheFirstChat()
    {
        var writes = 0;
        var tally = new FakeTokenTallyStore
        {
            // Longer than a chat waits for a write.
            BeforeReply = _ => Interlocked.Increment(ref writes) == 1 ? Task.Delay(400) : Task.CompletedTask
        };
        var (host, logs) = await StartAsync(tally);
        await using var _ = host;

        (await host.PostChatAsync()).Dispose();
        await Task.Delay(700);
        (await host.PostChatAsync()).Dispose();

        Assert.True(writes >= 3, "the start wrote nothing");
        Assert.Empty(TallyEvents(logs));
    }

    [Fact]
    public async Task AnOutageAtTheStart_IsReportedOnce_After5Seconds_WithoutAChat_AndSoIsItsEnd()
    {
        var watch = Stopwatch.StartNew();
        var tally = new FakeTokenTallyStore { Failing = true };
        var (host, logs) = await StartAsync(tally);
        await using var _ = host;
        Assert.True(watch.Elapsed < DailyTokenBudget.WarmUpLimit, "the start waited for the tally");

        // A chat in the meantime fails to write too, and is not the one that reports it.
        (await host.PostChatAsync()).Dispose();
        Assert.Empty(TallyEvents(logs));

        while (TallyEvents(logs).Length == 0 && watch.Elapsed < TimeSpan.FromSeconds(15))
        {
            await Task.Delay(50);
        }
        Assert.InRange(watch.Elapsed.TotalSeconds, 4.5, 10);
        (await host.PostChatAsync()).Dispose();
        Assert.Equal(["chat_guardrail.tally_degraded"], TallyEvents(logs));

        tally.Failing = false;
        host.Clock.Advance(TimeSpan.FromSeconds(11)); // so that the next chat reads the count again
        (await host.PostChatAsync()).Dispose();
        Assert.Equal(["chat_guardrail.tally_degraded", "chat_guardrail.tally_recovered"], TallyEvents(logs));
    }

    [Fact]
    public async Task ATroubleThatEndsDuringTheStart_IsNeverReported()
    {
        var tally = new FakeTokenTallyStore { Failing = true };
        var (host, logs) = await StartAsync(tally);
        await using var _ = host;
        await Task.Delay(600);

        tally.Failing = false;
        await host.Services.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<TallyWarmUp>().Single().ExecuteTask!;
        (await host.PostChatAsync()).Dispose();

        Assert.Empty(TallyEvents(logs));
    }

    [Fact]
    public async Task AConnectionThatBlocks_HoldsUpNeitherTheStartNorAChat()
    {
        using var release = new ManualResetEventSlim();
        var watch = Stopwatch.StartNew();
        // The real classes for the count and for the conversations, on a connection that is never made.
        await using var rig = await ModelRig.StartAsync(services: s =>
        {
            s.AddSingleton<IConnectionMultiplexer>(_ =>
            {
                release.Wait(TimeSpan.FromSeconds(30));
                throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "never");
            });
            s.AddSingleton<ITokenTallyStore, RedisTokenTallyStore>();
            s.AddSingleton<ISessionListStore, RedisSessionListStore>();
            s.AddSingleton<IConversationStore, RedisConversationStore>();
        });
        try
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), $"the start took {watch.Elapsed}");

            // With a session, so that the conversation is read before the model is called.
            var started = Stopwatch.GetTimestamp();
            using var response = await rig.ChatAsync("ok", Guid.NewGuid().ToString());
            var total = Stopwatch.GetElapsedTime(started);

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var beforeTheModel = Stopwatch.GetElapsedTime(started, rig.Model.LastCallAt);
            // It waited for both stores, 0.25 s and 1 s, and again after the model. The connection blocks for 30 s.
            // The upper limits leave room for a busy machine; the live check measures the promised 1.5 s and 3 s.
            Assert.InRange(beforeTheModel.TotalSeconds, 1.2, 8);
            Assert.InRange(total.TotalSeconds, 2.4, 12);
        }
        finally
        {
            release.Set();
        }
    }

    [Fact]
    public async Task AConnectionThatFailed_IsTriedAgainAtTheNextUse_AndAGoodOneIsKept()
    {
        var attempts = 0;
        await using var provider = new ServiceCollection()
            .AddSingleton(_ => ++attempts == 1
                ? throw new RedisConnectionException(ConnectionFailureType.UnableToConnect, "not yet")
                : DispatchProxy.Create<IConnectionMultiplexer, EmptyProxy>())
            .AddSingleton<RedisConnection>()
            .BuildServiceProvider();
        var connection = provider.GetRequiredService<RedisConnection>();

        await Assert.ThrowsAsync<RedisConnectionException>(connection.GetDatabaseAsync);
        await connection.GetDatabaseAsync();
        await connection.GetDatabaseAsync();

        Assert.Equal(2, attempts);
    }

    public class EmptyProxy : DispatchProxy
    {
        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod!.ReturnType == typeof(ValueTask) ? ValueTask.CompletedTask : null;
    }
}
