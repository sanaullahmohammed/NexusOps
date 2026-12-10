using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using NexusOps.AgentHost.Configuration;
using NexusOps.AgentHost.Services;

namespace NexusOps.Tests.Sessions;

/// <summary>021 FR-001 to FR-003: a save is one atomic append, so overlapping saves lose nothing.</summary>
public class SessionStoreAtomicityTests
{
    private static readonly SessionOwner Owner = SessionOwner.For(TestCallers.Alice);
    private static string KeyOf(string id) => $"nexusops:session:v3:{Owner}:{id}";

    private static (RedisConversationStore Store, InMemorySessionListStore List) Create(ConversationSessionOptions? o = null)
    {
        var list = new InMemorySessionListStore();
        var opts = o ?? new ConversationSessionOptions();
        opts.StoreTimeoutMilliseconds = 30000;
        return (new RedisConversationStore(list, Options.Create(opts), NullLogger<RedisConversationStore>.Instance), list);
    }

    private static ConversationTurn T(string content, string role = "user") => new(role, content, DateTimeOffset.UtcNow);

    [Fact]
    public async Task OverlappingSaves_KeepEveryMessage_AcrossOneHundredRounds()
    {
        var random = new Random(21);
        var (store, list) = Create();
        var options = new ConversationSessionOptions { MaxTurns = 20, StoreTimeoutMilliseconds = 30000 };

        for (var round = 0; round < 100; round++)
        {
            var id = Guid.NewGuid().ToString();
            Assert.True(await store.AppendTurnsAsync(Owner, id, [T("base-u"), T("base-a", "assistant")], options));

            list.HoldAppends();
            var a = store.AppendTurnsAsync(Owner, id, [T("uA"), T("aA", "assistant")], options);
            var b = store.AppendTurnsAsync(Owner, id, [T("uB"), T("aB", "assistant")], options);
            await list.WaitForPendingAppendsAsync(2).WaitAsync(TimeSpan.FromSeconds(10));

            var first = random.Next(2);
            list.ReleaseAppend(first);
            list.ReleaseAppend(1 - first);
            Assert.True(await a.WaitAsync(TimeSpan.FromSeconds(10)));
            Assert.True(await b.WaitAsync(TimeSpan.FromSeconds(10)));

            var result = await store.GetHistoryAsync(Owner, id);
            Assert.Equal(HistoryOutcome.Found, result.Outcome);
            var contents = result.Turns.Select(t => t.Content).ToList();
            Assert.Equal(6, contents.Count);
            Assert.Equal(["base-u", "base-a"], contents.Take(2));

            // Each turn's pair is adjacent and in order.
            var uA = contents.IndexOf("uA");
            var uB = contents.IndexOf("uB");
            Assert.Equal("aA", contents[uA + 1]);
            Assert.Equal("aB", contents[uB + 1]);
            Assert.Equal("user", result.Turns[uA].Role);
            Assert.Equal("assistant", result.Turns[uA + 1].Role);

            // Arrival order is release order.
            Assert.True(first == 0 ? uA < uB : uB < uA);
            list.ReleaseAll();

            // A released append is never applied again by ReleaseAll.
            Assert.Equal(6, list.ElementsOf(KeyOf(id)).Count);
        }
    }

    [Fact]
    public async Task OneSave_IsExactlyOneAppend()
    {
        var (store, list) = Create();
        var options = new ConversationSessionOptions { StoreTimeoutMilliseconds = 30000 };

        await store.AppendTurnsAsync(Owner, "s", [T("u"), T("a", "assistant")], options);

        Assert.Equal(1, list.CallCount(SessionListOp.Append));
        Assert.Equal(0, list.CallCount(SessionListOp.Read));
        Assert.Equal(0, list.CallCount(SessionListOp.Delete));
        Assert.Single(list.Calls);
    }

    [Fact]
    public async Task OverlappingSaves_PastTheCap_KeepTheNewestMessages_OldestFirstDropped()
    {
        var options = new ConversationSessionOptions { MaxTurns = 4, StoreTimeoutMilliseconds = 30000 };
        var (store, list) = Create(options);
        var id = Guid.NewGuid().ToString();
        await store.AppendTurnsAsync(Owner, id, [T("s1"), T("s2", "assistant"), T("s3"), T("s4", "assistant")], options);

        list.HoldAppends();
        var a = store.AppendTurnsAsync(Owner, id, [T("uA"), T("aA", "assistant")], options);
        var b = store.AppendTurnsAsync(Owner, id, [T("uB"), T("aB", "assistant")], options);
        await list.WaitForPendingAppendsAsync(2).WaitAsync(TimeSpan.FromSeconds(10));
        list.ReleaseAppend(0);
        list.ReleaseAppend(1);
        await Task.WhenAll(a, b).WaitAsync(TimeSpan.FromSeconds(10));

        var contents = (await store.GetHistoryAsync(Owner, id)).Turns.Select(t => t.Content);
        Assert.Equal(["uA", "aA", "uB", "aB"], contents);
    }

    [Fact]
    public async Task AUserOnlySave_IsStoredAlone_AndLeavesAConcurrentPairIntact()
    {
        var (store, list) = Create();
        var options = new ConversationSessionOptions { StoreTimeoutMilliseconds = 30000 };
        var id = Guid.NewGuid().ToString();

        list.HoldAppends();
        var pair = store.AppendTurnsAsync(Owner, id, [T("uA"), T("aA", "assistant")], options);
        var alone = store.AppendTurnsAsync(Owner, id, [T("uOnly")], options);
        await list.WaitForPendingAppendsAsync(2).WaitAsync(TimeSpan.FromSeconds(10));
        list.ReleaseAppend(1);
        list.ReleaseAppend(0);
        await Task.WhenAll(pair, alone).WaitAsync(TimeSpan.FromSeconds(10));

        Assert.Equal(["uOnly", "uA", "aA"], (await store.GetHistoryAsync(Owner, id)).Turns.Select(t => t.Content));
    }

    [Fact]
    public async Task ASave_SetsTheWindow_InTheSameCall()
    {
        var options = new ConversationSessionOptions { MaxTurns = 7, SlidingExpirationMinutes = 12, StoreTimeoutMilliseconds = 30000 };
        var (store, list) = Create(options);

        await store.AppendTurnsAsync(Owner, "s", [T("u")], options);

        Assert.Equal(TimeSpan.FromMinutes(12), list.TtlOf(KeyOf("s")));
        Assert.Equal(1, list.CallCount(SessionListOp.Append));
        Assert.Single(list.ElementsOf(KeyOf("s")));
    }
}
