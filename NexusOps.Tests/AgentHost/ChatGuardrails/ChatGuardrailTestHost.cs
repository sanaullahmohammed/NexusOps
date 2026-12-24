using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Endpoints;
using NexusOps.AgentHost.Guardrails;
using NexusOps.AgentHost.Services;
using NexusOps.Contracts.Identity;
using NexusOps.Tests.AgentHost.Authentication;

namespace NexusOps.Tests.AgentHost.ChatGuardrails;

/// <summary>
/// A loopback host for feature 018: the real chat endpoint and the real guardrail wiring, with the
/// agent, the shared tally and the clock replaced by fakes. No model, no Redis, no credentials.
/// </summary>
public sealed class ChatGuardrailTestHost : IAsyncDisposable
{
    public static readonly DateTimeOffset DefaultNow = new(2026, 6, 15, 12, 0, 0, TimeSpan.Zero);

    private readonly WebApplication _app;

    public FakeChatAgentService Agent { get; }
    public FakeTokenTallyStore Tally { get; }
    public ManualTimeProvider Clock { get; }
    public HttpClient Http { get; }
    public IServiceProvider Services => _app.Services;

    private ChatGuardrailTestHost(WebApplication app, FakeChatAgentService agent, FakeTokenTallyStore tally, ManualTimeProvider clock, HttpClient http)
    {
        _app = app;
        Agent = agent;
        Tally = tally;
        Clock = clock;
        Http = http;
    }

    public static async Task<ChatGuardrailTestHost> StartAsync(
        IDictionary<string, string?>? settings = null,
        DateTimeOffset? now = null,
        FakeTokenTallyStore? tally = null,
        Action<ILoggingBuilder>? logging = null,
        Action<IServiceCollection>? services = null,
        Action<WebApplication>? map = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        // Hermetic: no appsettings or environment variables, only the test's settings. The URL is
        // set after clearing, since clearing would otherwise drop it and every host would bind 5000.
        builder.Configuration.Sources.Clear();
        // Feature 025: the real bearer handler, with the same in-memory settings user-jwts would
        // write. The test's own settings come after, so they can override these.
        builder.Configuration.AddInMemoryCollection(TestJwt.Settings());
        builder.Configuration.AddInMemoryCollection(settings ?? new Dictionary<string, string?>());
        builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        logging?.Invoke(builder.Logging);

        var agent = new FakeChatAgentService();
        var clock = new ManualTimeProvider(now ?? DefaultNow);
        tally ??= new FakeTokenTallyStore();

        builder.Services.AddRouting();
        builder.Services.AddProblemDetails();
        // As in Program.cs, so that enum values in a response are text (feature 037).
        builder.Services.ConfigureHttpJsonOptions(options =>
            options.SerializerOptions.Converters.Add(new JsonStringEnumConverter()));
        builder.Services.AddSingleton<IAgentService>(agent);
        builder.Services.AddSingleton<ITokenTallyStore>(tally);
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddChatGuardrails(builder.Configuration);
        builder.Services.AddCallerAuthentication(builder.Configuration);
        services?.Invoke(builder.Services);

        var app = builder.Build();
        app.UseCallerPipeline();
        app.MapChatEndpoints();
        app.MapGet("/ping", () => "pong");
        app.MapGet("/address", (HttpContext context) => context.Connection.RemoteIpAddress?.ToString());
        map?.Invoke(app);
        await app.StartAsync();

        // The first write at the start (feature 043) belongs to no test. With a store that is down from the
        // beginning it takes 5 s, and the test is about just that.
        if (!tally.Failing && !tally.Hanging && tally.BeforeReply is null && app.Services.GetRequiredService<ITokenTallyStore>() == tally)
        {
            await app.Services.GetServices<IHostedService>().OfType<TallyWarmUp>().Single().ExecuteTask!;
            tally.Published.Clear();
        }

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var http = new HttpClient { BaseAddress = new Uri(address) };
        return new ChatGuardrailTestHost(app, agent, tally, clock, http);
    }

    /// <summary>
    /// The credential sent when a test passes none: <see cref="TestCallers.Alice"/> with the chat role
    /// only. <see cref="TestCredential.None"/> sends no header.
    /// </summary>
    public static TestCredential DefaultCredential { get; } =
        TestCredential.Bearer(TestJwt.Token(TestCallers.Alice, Roles.Chat));

    /// <summary>Posts a chat. A null <paramref name="credential"/> sends <see cref="DefaultCredential"/>.</summary>
    public Task<HttpResponseMessage> PostChatAsync(string prompt = "hello", string? forwardedFor = null, string? sessionId = null, TestCredential? credential = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat")
        {
            Content = JsonContent.Create(new { prompt, sessionId })
        };
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }
        Authorize(request, credential);
        return Http.SendAsync(request);
    }

    /// <summary>
    /// Sends any request, for routes other than the chat post (US4's <c>DELETE</c>). A null
    /// <paramref name="credential"/> sends <see cref="DefaultCredential"/>.
    /// </summary>
    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, TestCredential? credential = null)
    {
        var request = new HttpRequestMessage(method, path);
        Authorize(request, credential);
        return Http.SendAsync(request);
    }

    private static void Authorize(HttpRequestMessage request, TestCredential? credential)
    {
        if ((credential ?? DefaultCredential).Token is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }
    }

    public static async Task<JsonElement> ReadJsonAsync(HttpResponseMessage response) =>
        await response.Content.ReadFromJsonAsync<JsonElement>();

    public static int? RetryAfterSeconds(HttpResponseMessage response) =>
        response.Headers.RetryAfter?.Delta is { } delta ? (int)delta.TotalSeconds : null;

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await _app.DisposeAsync();
    }
}

/// <summary>An <see cref="IAgentService"/> that counts calls and can hold them open on demand.</summary>
public sealed class FakeChatAgentService : IAgentService
{
    private int _callCount;
    private TaskCompletionSource? _gate;

    public int CallCount => Volatile.Read(ref _callCount);

    private readonly List<CallerIdentity> _callers = [];

    /// <summary>The caller of each call, in arrival order.</summary>
    public IReadOnlyList<CallerIdentity> Callers
    {
        get { lock (_callers) { return [.. _callers]; } }
    }

    /// <summary>Calls that have entered <see cref="SendAsync"/> and are waiting at the gate.</summary>
    public int Waiting => Volatile.Read(ref _waiting);
    private int _waiting;

    /// <summary>When set, the next calls throw this instead of answering (after the gate, if any).</summary>
    public Exception? Throw { get; set; }

    /// <summary>Makes every following call wait until <see cref="Release"/>.</summary>
    public void Hold() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => _gate?.TrySetResult();

    public async Task<ChatTurnResult> SendAsync(
        string prompt, string? sessionId, CallerIdentity caller, CancellationToken cancellationToken = default)
    {
        lock (_callers) { _callers.Add(caller); }
        Interlocked.Increment(ref _callCount);
        var gate = _gate;
        if (gate is not null)
        {
            Interlocked.Increment(ref _waiting);
            try { await gate.Task.WaitAsync(cancellationToken); }
            finally { Interlocked.Decrement(ref _waiting); }
        }
        if (Throw is { } ex)
        {
            throw ex;
        }
        return new ChatTurnResult("ok", sessionId ?? Guid.NewGuid().ToString(), [], []);
    }
}

/// <summary>
/// An in-memory <see cref="ITokenTallyStore"/> that keeps counts like the Redis script, and can be made
/// to fail, hang, answer late or lose its data.
/// </summary>
public sealed class FakeTokenTallyStore : ITokenTallyStore
{
    /// <summary>The field <see cref="Set(DateOnly, long)"/> writes, standing for every other AgentHost instance.</summary>
    public const string OtherInstances = "other-instances";

    private readonly Dictionary<string, Dictionary<string, long>> _hashes = [];
    private readonly Lock _lock = new();

    /// <summary>When true, every call throws, simulating an unreachable Redis.</summary>
    public bool Failing { get; set; }

    /// <summary>When set, only the calls for a caller's own count throw (feature 043).</summary>
    public bool FailingForCallers { get; set; }

    /// <summary>
    /// When true, every call stalls for <see cref="HangFor"/> and then still applies, like a command
    /// StackExchange.Redis has already written to a stalled server: the caller gave up, Redis did not.
    /// </summary>
    public bool Hanging { get; set; }

    public TimeSpan HangFor { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Runs after a write was applied and before its reply arrives, with the caller of the key (feature 043).</summary>
    public Func<SessionOwner?, Task>? BeforeReply { get; set; }

    /// <summary>Every instance total a successful publish sent for the shared count, in order.</summary>
    public List<long> Published { get; } = [];

    /// <summary>Every successful publish for a caller's own count, in order (feature 043).</summary>
    public List<(string Caller, long Total)> PublishedForCallers { get; } = [];

    public int PublishCount
    {
        get { lock (_lock) { return Published.Count; } }
    }

    public int CallerPublishCount
    {
        get { lock (_lock) { return PublishedForCallers.Count; } }
    }

    public void Set(DateOnly day, long total)
    {
        lock (_lock) { Fields(day, null)[OtherInstances] = total; }
    }

    /// <summary>What the other instances charged to <paramref name="caller"/>.</summary>
    public void Set(DateOnly day, SessionOwner caller, long total)
    {
        lock (_lock) { Fields(day, caller)[OtherInstances] = total; }
    }

    public long Total(DateOnly day, SessionOwner? caller = null)
    {
        lock (_lock) { return _hashes.TryGetValue(Key(day, caller), out var fields) ? fields.Values.Sum() : 0; }
    }

    /// <summary>Everything the store holds, as text: the keys and the field names.</summary>
    public string Contents()
    {
        lock (_lock) { return string.Join('\n', _hashes.Select(h => h.Key + " " + string.Join(' ', h.Value.Keys))); }
    }

    /// <summary>A Redis that ended without saving: every count is gone.</summary>
    public void LoseEverything()
    {
        lock (_lock) { _hashes.Clear(); }
    }

    public Task ConnectAsync() => Task.CompletedTask;

    public async Task<TallyReading> PublishAsync(DateOnly day, SessionOwner? caller, string instance, long instanceTotal, CancellationToken cancellationToken = default)
    {
        if (Hanging)
        {
            await Task.Delay(HangFor, cancellationToken);
        }
        if (Failing || (FailingForCallers && caller is not null))
        {
            throw new InvalidOperationException("simulated Redis outage");
        }
        TallyReading reading;
        lock (_lock)
        {
            if (caller is null)
            {
                Published.Add(instanceTotal);
            }
            else
            {
                PublishedForCallers.Add((caller.ToString(), instanceTotal));
            }
            var fields = Fields(day, caller);
            var found = fields.GetValueOrDefault(instance);
            var stored = Math.Max(found, instanceTotal);
            if (stored > 0)
            {
                fields[instance] = stored;
            }
            reading = new TallyReading(fields.Values.Sum(), stored, found);
        }
        if (BeforeReply is { } hold)
        {
            await hold(caller);
        }
        return reading;
    }

    private static string Key(DateOnly day, SessionOwner? caller) => RedisTokenTallyStore.KeyFor(day, caller).ToString();

    private Dictionary<string, long> Fields(DateOnly day, SessionOwner? caller)
    {
        var key = Key(day, caller);
        if (!_hashes.TryGetValue(key, out var fields))
        {
            _hashes[key] = fields = [];
        }
        return fields;
    }
}
