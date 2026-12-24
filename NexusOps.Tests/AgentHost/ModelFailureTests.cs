using System.Diagnostics;
using System.Net;
using System.Text.Json;
using Microsoft.Agents.AI;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.AgentHost.Model;
using NexusOps.AgentHost.Services;
using NexusOps.Tests.AgentHost.ChatGuardrails;

namespace NexusOps.Tests.AgentHost;

/// <summary>
/// Feature 043 US2 (FR-009 to FR-011, FR-013, FR-014, FR-028; research D5, D6): what the log, the metric and the
/// caller see when the model fails, through the real client of the model and the real chat endpoint.
/// </summary>
public sealed class ModelFailureTests(ModelFailureTests.EveryFailure every) : IClassFixture<ModelFailureTests.EveryFailure>
{
    private sealed record Row(string Name, string Behaviour, string Kind, int? Status, string? Address = null, int Tries = 1, int Limit = 45);

    private static readonly Row[] Rows =
    [
        new("400", "400", "refused", 400),
        new("401", "401", "refused", 401),
        new("404", "404", "refused", 404),
        new("429", "429", "refused", 429, Tries: 4),
        new("500", "500", "refused", 500, Tries: 4),
        new("503 with a page", "503 with a page", "refused", 503, Tries: 4),
        new("429, wait a minute", "429, wait a minute", "refused", 429, Limit: 5),
        new("content filter", "content_filter", "prompt_refused", 400),
        new("prompt too long", "context_length_exceeded", "prompt_refused", 400),
        new("silent", "silent", "no_answer", null, Limit: 5),
        new("broken off", "broken off", "broken_off", null, Tries: 4),
        new("closed", "closed", "broken_off", null, Tries: 4),
        new("not json", "not json", "failed", null),
        new("empty", "empty", "failed", null),
        new("marked as failed", "failed", "failed", null),
        new("nobody listens", "ok", "unreachable", null, "http://127.0.0.1:1/", Tries: 0),
        new("no such name", "ok", "unreachable", null, "http://nothing.invalid/", Tries: 0),
        new("no secure connection", "ok", "unreachable", null, "https://127.0.0.1:{port}/", Tries: 0),
    ];

    public static TheoryData<string> Names => [.. Rows.Select(r => r.Name)];

    public sealed record Seen(
        HttpStatusCode Status, string Title, string SessionId, IReadOnlyList<CapturingLoggerProvider.Entry> Failures, IReadOnlyList<string?> Counted,
        string Everything, int Port, int Calls, (HttpStatusCode, string?) Health, TimeSpan Took, int Charges);

    /// <summary>Each failure once, all at the same time: the client's own waits between its tries take seconds.</summary>
    public sealed class EveryFailure : IAsyncLifetime
    {
        public Dictionary<string, Seen> Results { get; } = [];

        public async Task InitializeAsync()
        {
            foreach (var (name, seen) in await Task.WhenAll(Rows.Select(RunAsync)))
            {
                Results[name] = seen;
            }
        }

        private static async Task<(string, Seen)> RunAsync(Row row)
        {
            await using var rig = await ModelRig.StartAsync(row.Address, row.Limit);
            var watch = Stopwatch.StartNew();
            using var response = await rig.ChatAsync(row.Behaviour);
            var took = watch.Elapsed;
            var body = await ChatGuardrailTestHost.ReadJsonAsync(response);
            var health = await rig.HealthAsync();
            var everything = string.Join('\n', rig.Logs.Entries.Select(e => $"{e.Message} {e.Exception} {string.Join(' ', e.State)}")
                .Concat(rig.Logs.Scopes).Concat(rig.Counted).Append(body.GetRawText()));
            return (row.Name, new Seen(
                response.StatusCode, body.GetProperty("title").GetString()!, body.GetProperty("sessionId").GetString()!, rig.Failures, rig.Counted,
                everything, rig.Model.Address.Port, rig.Model.Calls, health, took, rig.Host.Tally.CallerPublishCount));
        }

        public Task DisposeAsync() => Task.CompletedTask;
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void EachKind_IsLoggedOnce_CountedOnce_AndAnsweredAsBefore(string name)
    {
        var row = Rows.Single(r => r.Name == name);
        var seen = every.Results[name];

        var entry = Assert.Single(seen.Failures);
        Assert.Equal($"chat.model_failed {row.Kind} {row.Status?.ToString() ?? "none"} {SessionLogToken.For(seen.SessionId)}", entry.Message);
        Assert.Equal(row.Kind == "prompt_refused" ? LogLevel.Warning : LogLevel.Error, entry.Level);
        Assert.Null(entry.Exception);
        Assert.Equal($"nexusops.chat.model_failures 1 [kind, {row.Kind}]", Assert.Single(seen.Counted));

        Assert.Equal(HttpStatusCode.InternalServerError, seen.Status);
        Assert.Equal("The agent could not complete the request.", seen.Title);
        Assert.Equal((HttpStatusCode.OK, row.Kind == "prompt_refused" ? "healthy" : "degraded"), seen.Health);
        Assert.Equal(row.Tries, seen.Calls);
        Assert.True(seen.Charges >= 2, "the failed chat was not charged to its caller"); // the look at the start, and the charge
    }

    [Theory]
    [MemberData(nameof(Names))]
    public void NothingTheServiceWrites_HoldsThePromptTheProvidersTextTheAddressOrTheKey(string name)
    {
        var seen = every.Results[name];

        Assert.DoesNotContain(ModelStandIn.Prompt, seen.Everything);
        Assert.DoesNotContain(ModelStandIn.ProviderText, seen.Everything);
        Assert.DoesNotContain(ModelRig.Key, seen.Everything);
        Assert.DoesNotContain($":{seen.Port}", seen.Everything);
        Assert.DoesNotContain("nothing.invalid", seen.Everything);
    }

    [Theory]
    [InlineData("silent")]
    [InlineData("429, wait a minute")]
    public void ACallEndsAtTheLimit_AlsoWhileTheClientOnlyWaitsToTryAgain(string name) =>
        Assert.InRange(every.Results[name].Took.TotalSeconds, 4.9, 15);

    [Fact]
    public async Task AnAnswer_AndOneCutShortByAContentFilter_AreNoFailures()
    {
        await using var rig = await ModelRig.StartAsync();

        foreach (var behaviour in new[] { "ok", "cut short" })
        {
            using var response = await rig.ChatAsync(behaviour);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("fine", (await ChatGuardrailTestHost.ReadJsonAsync(response)).GetProperty("response").GetString());
        }

        Assert.Empty(rig.Failures);
        Assert.Empty(rig.Counted);
        Assert.Empty(rig.Logs.Named("chat.model_recovered"));
    }

    [Fact]
    public async Task ACallerWhoHangsUp_IsNoModelFailure()
    {
        await using var rig = await ModelRig.StartAsync();
        using var hangUp = new CancellationTokenSource();
        using var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat")
        {
            Content = System.Net.Http.Json.JsonContent.Create(new { prompt = ModelStandIn.PromptFor("silent") }),
            Headers = { Authorization = new("Bearer", ChatGuardrailTestHost.DefaultCredential.Token) }
        };
        var chat = rig.Host.Http.SendAsync(request, hangUp.Token);
        await Eventually(() => rig.Model.Calls == 1);

        hangUp.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => chat);

        // The charge is the last thing that a cancelled chat does.
        await Eventually(() => rig.Host.Tally.CallerPublishCount == 2);
        await Task.Delay(100);
        Assert.Empty(rig.Failures);
        Assert.Empty(rig.Counted);
        Assert.Equal((HttpStatusCode.OK, "healthy"), await rig.HealthAsync());
    }

    [Fact]
    public async Task AFailingTool_AndStoresThatAreDown_AreNoModelFailures()
    {
        await using var rig = await ModelRig.StartAsync();
        rig.Store.IsUnavailable = true;
        rig.Host.Tally.Failing = true;

        using var response = await rig.ChatAsync("tool, then ok", Guid.NewGuid().ToString());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(2, rig.Model.Calls);
        Assert.Empty(rig.Failures);
        Assert.Empty(rig.Counted);
        Assert.Equal((HttpStatusCode.OK, "healthy"), await rig.HealthAsync());
    }

    [Fact]
    public async Task AFailureAfterATool_IsLogged_AndTheNextSuccessSaysOnceThatTheModelWorks()
    {
        await using var rig = await ModelRig.StartAsync();

        using (var failed = await rig.ChatAsync("tool, then 400"))
        {
            Assert.Equal(HttpStatusCode.InternalServerError, failed.StatusCode);
        }
        Assert.StartsWith("chat.model_failed refused 400 ", Assert.Single(rig.Failures).Message);

        rig.Host.Clock.Advance(TimeSpan.FromSeconds(42));
        (await rig.ChatAsync("ok")).Dispose();
        (await rig.ChatAsync("ok")).Dispose();

        var recovered = Assert.Single(rig.Logs.Named("chat.model_recovered"));
        Assert.Equal("chat.model_recovered refused 42", recovered.Message);
        Assert.Equal(LogLevel.Information, recovered.Level);
    }

    [Fact]
    public async Task TwoChatsAtTheSameTime_DoNotMixTheirReasons()
    {
        await using var rig = await ModelRig.StartAsync(callTimeoutSeconds: 5);

        var chats = await Task.WhenAll(new[] { "silent", "429, wait a minute", "silent", "429, wait a minute" }.Select(async behaviour =>
        {
            using var response = await rig.ChatAsync(behaviour);
            var token = SessionLogToken.For((await ChatGuardrailTestHost.ReadJsonAsync(response)).GetProperty("sessionId").GetString());
            return behaviour == "silent" ? $"chat.model_failed no_answer none {token}" : $"chat.model_failed refused 429 {token}";
        }));

        Assert.Equal(chats.Order(), rig.Failures.Select(f => f.Message).Order());
    }

    [Theory]
    [InlineData("ok", null)]
    [InlineData("400", "refused")]
    [InlineData("failed", "failed")]
    public async Task AStreamedAnswer_IsWatchedToo(string behaviour, string? kind)
    {
        await using var rig = await ModelRig.StartAsync();
        var agent = rig.Host.Services.GetRequiredService<AIAgent>();

        async Task RunAsync()
        {
            await foreach (var _ in agent.RunStreamingAsync([new ChatMessage(ChatRole.User, ModelStandIn.PromptFor(behaviour))]))
            {
            }
        }

        if (kind is null)
        {
            await RunAsync();
            Assert.Empty(rig.Counted);
            return;
        }
        var ex = await Assert.ThrowsAsync<ModelCallException>(RunAsync);
        Assert.Equal(kind, ex.Failure.Kind);
        Assert.Single(rig.Counted);
        Assert.Null(ex.InnerException);
    }

    private static async Task Eventually(Func<bool> condition)
    {
        var watch = Stopwatch.StartNew();
        while (!condition())
        {
            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(10), "not within 10 s");
            await Task.Delay(10);
        }
    }

    /// <summary>
    /// With a limit above the client's own 100 seconds for one try, the client gives up on silence before the
    /// watcher does.
    /// </summary>
    [Fact]
    public void SilenceThatTheClientItselfGivesUpOn_IsNoAnswerToo()
    {
        Assert.Equal(new ModelFailure(ModelFailure.NoAnswer), ModelFailure.From(new AggregateException(new TaskCanceledException(), new TaskCanceledException())));
        Assert.Equal(new ModelFailure(ModelFailure.NoAnswer), ModelFailure.From(new TimeoutException()));
    }

    [Fact]
    public void AfterSeveralTries_TheLastOneGivesTheKind()
    {
        var brokenOff = new IOException();
        var unreachable = new HttpRequestException(HttpRequestError.ConnectionError);

        Assert.Equal(new ModelFailure(ModelFailure.Unreachable), ModelFailure.From(new AggregateException(brokenOff, unreachable)));
        Assert.Equal(new ModelFailure(ModelFailure.BrokenOff), ModelFailure.From(new AggregateException(unreachable, brokenOff)));
    }
}
