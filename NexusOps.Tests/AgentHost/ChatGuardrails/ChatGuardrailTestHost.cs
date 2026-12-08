using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.AgentHost.Endpoints;
using NexusOps.AgentHost.Guardrails;
using NexusOps.AgentHost.Services;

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
        Action<IServiceCollection>? services = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        // Hermetic: no appsettings or environment variables, only the test's settings. The URL is
        // set after clearing, since clearing would otherwise drop it and every host would bind 5000.
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(settings ?? new Dictionary<string, string?>());
        builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        logging?.Invoke(builder.Logging);

        var agent = new FakeChatAgentService();
        var clock = new ManualTimeProvider(now ?? DefaultNow);
        tally ??= new FakeTokenTallyStore();

        builder.Services.AddRouting();
        builder.Services.AddProblemDetails();
        builder.Services.AddSingleton<IAgentService>(agent);
        builder.Services.AddSingleton<ITokenTallyStore>(tally);
        builder.Services.AddSingleton<TimeProvider>(clock);
        builder.Services.AddChatGuardrails(builder.Configuration);
        services?.Invoke(builder.Services);

        var app = builder.Build();
        app.UseChatGuardrails();
        app.MapChatEndpoints();
        app.MapGet("/ping", () => "pong");
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        var http = new HttpClient { BaseAddress = new Uri(address) };
        return new ChatGuardrailTestHost(app, agent, tally, clock, http);
    }

    public Task<HttpResponseMessage> PostChatAsync(string prompt = "hello", string? forwardedFor = null, string? sessionId = null)
    {
        var request = new HttpRequestMessage(HttpMethod.Post, "/api/chat")
        {
            Content = JsonContent.Create(new { prompt, sessionId })
        };
        if (forwardedFor is not null)
        {
            request.Headers.Add("X-Forwarded-For", forwardedFor);
        }
        return Http.SendAsync(request);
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

    /// <summary>Calls that have entered <see cref="SendAsync"/> and are waiting at the gate.</summary>
    public int Waiting => Volatile.Read(ref _waiting);
    private int _waiting;

    /// <summary>When set, the next calls throw this instead of answering (after the gate, if any).</summary>
    public Exception? Throw { get; set; }

    /// <summary>Makes every following call wait until <see cref="Release"/>.</summary>
    public void Hold() => _gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    public void Release() => _gate?.TrySetResult();

    public async Task<(string Response, string SessionId, IReadOnlyList<string> ToolsInvoked)> SendAsync(
        string prompt, string? sessionId, CancellationToken cancellationToken = default)
    {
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
        return ("ok", sessionId ?? Guid.NewGuid().ToString(), []);
    }
}

/// <summary>An in-memory <see cref="ITokenTallyStore"/> that can be made to fail or hang.</summary>
public sealed class FakeTokenTallyStore : ITokenTallyStore
{
    /// <summary>The field <see cref="Set"/> writes, standing for every other AgentHost instance.</summary>
    public const string OtherInstances = "other-instances";

    private readonly Dictionary<DateOnly, Dictionary<string, long>> _days = [];
    private readonly Lock _lock = new();

    /// <summary>When true, every call throws, simulating an unreachable Redis.</summary>
    public bool Failing { get; set; }

    /// <summary>
    /// When true, every call stalls for <see cref="HangFor"/> and then still applies, like a command
    /// StackExchange.Redis has already written to a stalled server: the caller gave up, Redis did not.
    /// </summary>
    public bool Hanging { get; set; }

    public TimeSpan HangFor { get; set; } = TimeSpan.FromSeconds(10);

    /// <summary>Every instance total a successful publish sent, in order.</summary>
    public List<long> Published { get; } = [];

    public int PublishCount
    {
        get { lock (_lock) { return Published.Count; } }
    }

    public void Set(DateOnly day, long total)
    {
        lock (_lock) { Fields(day)[OtherInstances] = total; }
    }

    public long Total(DateOnly day)
    {
        lock (_lock) { return _days.TryGetValue(day, out var fields) ? fields.Values.Sum() : 0; }
    }

    public async Task<TallyReading> PublishAsync(DateOnly day, string instance, long instanceTotal, CancellationToken cancellationToken = default)
    {
        if (Hanging)
        {
            await Task.Delay(HangFor, cancellationToken);
        }
        if (Failing)
        {
            throw new InvalidOperationException("simulated Redis outage");
        }
        lock (_lock)
        {
            Published.Add(instanceTotal);
            var fields = Fields(day);
            var stored = Math.Max(fields.GetValueOrDefault(instance), instanceTotal);
            fields[instance] = stored;
            return new TallyReading(fields.Values.Sum(), stored);
        }
    }

    private Dictionary<string, long> Fields(DateOnly day)
    {
        if (!_days.TryGetValue(day, out var fields))
        {
            _days[day] = fields = [];
        }
        return fields;
    }
}
