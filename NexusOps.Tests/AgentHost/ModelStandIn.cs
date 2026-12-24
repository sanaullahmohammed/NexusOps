using System.Diagnostics.Metrics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using NexusOps.AgentHost.Extensions;
using NexusOps.AgentHost.Model;
using NexusOps.AgentHost.Services;
using NexusOps.Contracts.Identity;
using NexusOps.Tests.AgentHost.Authentication;
using NexusOps.Tests.AgentHost.ChatGuardrails;
using NexusOps.Tests.Sessions;

namespace NexusOps.Tests.AgentHost;

/// <summary>
/// A loopback stand-in for the Responses API that fails as the prompt says (feature 043, research D5). Its
/// texts quote the prompt, as real providers do.
/// </summary>
internal sealed partial class ModelStandIn : IAsyncDisposable
{
    public const string Prompt = "SECRET-PROMPT";
    public const string ProviderText = "PROVIDER-TEXT";

    private readonly WebApplication _app;
    private int _calls;

    public Uri Address { get; }

    /// <summary>The requests received, each try counted.</summary>
    public int Calls => Volatile.Read(ref _calls);

    /// <summary>When the latest one arrived, as <see cref="System.Diagnostics.Stopwatch.GetTimestamp"/>.</summary>
    public long LastCallAt { get; private set; }

    private ModelStandIn(WebApplication app, Uri address)
    {
        _app = app;
        Address = address;
    }

    /// <summary>A prompt that makes the stand-in behave as <paramref name="behaviour"/>.</summary>
    public static string PromptFor(string behaviour) => $"{Prompt} behave={behaviour};";

    public static async Task<ModelStandIn> StartAsync()
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        var app = builder.Build();
        ModelStandIn? self = null;
        app.Run(context => self!.AnswerAsync(context));
        await app.StartAsync();
        self = new ModelStandIn(app, new Uri(app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First()));
        return self;
    }

    [GeneratedRegex("behave=(?<how>[^;]+);")]
    private static partial Regex Behaviour();

    private async Task AnswerAsync(HttpContext context)
    {
        LastCallAt = System.Diagnostics.Stopwatch.GetTimestamp();
        Interlocked.Increment(ref _calls);
        using var reader = new StreamReader(context.Request.Body);
        var request = await reader.ReadToEndAsync();
        var how = Behaviour().Match(request).Groups["how"].Value;
        var streamed = request.Contains("\"stream\":true");

        // "tool, then X": the first call asks for the tool, and the one with its result behaves as X.
        if (how.StartsWith("tool, then ", StringComparison.Ordinal))
        {
            how = request.Contains("function_call_output") ? how["tool, then ".Length..] : "tool";
        }

        switch (how)
        {
            case "400" or "401" or "404":
                await RefuseAsync(int.Parse(how), "invalid_request");
                break;
            case "429" or "500":
                context.Response.Headers.RetryAfter = "1";
                await RefuseAsync(int.Parse(how), "busy");
                break;
            case "503 with a page":
                context.Response.Headers.RetryAfter = "1";
                await SendAsync(503, $"<html>{ProviderText} {Prompt}</html>");
                break;
            case "429, wait a minute":
                context.Response.Headers.RetryAfter = "60";
                await RefuseAsync(429, "busy");
                break;
            case "content_filter" or "context_length_exceeded":
                await RefuseAsync(400, how);
                break;
            case "silent":
                await Task.Delay(Timeout.Infinite, context.RequestAborted).ContinueWith(_ => { });
                break;
            case "broken off":
                context.Response.ContentLength = 5000;
                await context.Response.WriteAsync(Response("completed", Message)[..100]);
                await context.Response.Body.FlushAsync();
                context.Abort();
                break;
            case "closed":
                context.Abort();
                break;
            case "not json":
                await SendAsync(200, $"{ProviderText} {Prompt}");
                break;
            case "empty":
                await SendAsync(200, "");
                break;
            case "failed":
                await AnswerAsync("response.failed", Response("failed", "", $$"""
                    "error":{"code":"server_error","message":"{{ProviderText}} {{Prompt}}"},
                    """));
                break;
            case "cut short":
                await AnswerAsync("response.incomplete", Response("incomplete", Message, """
                    "incomplete_details":{"reason":"content_filter"},
                    """));
                break;
            case "tool":
                await AnswerAsync("response.completed", Response("completed",
                    """{"type":"function_call","id":"fc-1","call_id":"call-1","name":"broken","arguments":"{}","status":"completed"}"""));
                break;
            default:
                await AnswerAsync("response.completed", Response("completed", Message));
                break;
        }

        Task RefuseAsync(int status, string code) => SendAsync(status, JsonSerializer.Serialize(
            new { error = new { message = $"{ProviderText}: {Prompt} was refused", type = "invalid_request_error", param = "prompt", code } }));

        Task AnswerAsync(string type, string response)
        {
            if (!streamed)
            {
                return SendAsync(200, response);
            }
            context.Response.ContentType = "text/event-stream";
            return context.Response.WriteAsync($$"""
                event: {{type}}
                data: {"type":"{{type}}","sequence_number":0,"response":{{response.ReplaceLineEndings("")}}}


                """.ReplaceLineEndings("\n"));
        }

        Task SendAsync(int status, string body)
        {
            context.Response.StatusCode = status;
            context.Response.ContentType = "application/json";
            return context.Response.WriteAsync(body);
        }
    }

    private const string Message =
        """{"id":"msg_1","type":"message","status":"completed","role":"assistant","content":[{"type":"output_text","text":"fine","annotations":[]}]}""";

    private static string Response(string status, string output, string more = "") => $$"""
        {"id":"resp_1","object":"response","created_at":1,"status":"{{status}}",{{more}}"model":"m","output":[{{output}}],
        "usage":{"input_tokens":3,"input_tokens_details":{"cached_tokens":0},"output_tokens":2,"output_tokens_details":{"reasoning_tokens":0},"total_tokens":5},
        "parallel_tool_calls":true,"tool_choice":"auto","tools":[]}
        """;

    public ValueTask DisposeAsync() => _app.DisposeAsync();
}

/// <summary>The real chat endpoint, agent service and model client, in front of a <see cref="ModelStandIn"/>.</summary>
internal sealed class ModelRig : IAsyncDisposable
{
    public const string Key = "KEY-NOT-REAL";

    private readonly MeterListener _listener = new();
    private readonly List<string?> _counted = [];

    public required ModelStandIn Model { get; init; }
    public required ChatGuardrailTestHost Host { get; init; }
    public required CapturingLoggerProvider Logs { get; init; }
    public required FakeConversationStore Store { get; init; }

    public static async Task<ModelRig> StartAsync(
        string? address = null, int callTimeoutSeconds = 45, FakeTokenTallyStore? tally = null, Action<IServiceCollection>? services = null)
    {
        var model = await ModelStandIn.StartAsync();
        var logs = new CapturingLoggerProvider();
        var store = new FakeConversationStore();
        var settings = new Dictionary<string, string?>
        {
            ["AzureAI:Endpoint"] = address?.Replace("{port}", model.Address.Port.ToString()) ?? model.Address.ToString(),
            ["AzureAI:DeploymentName"] = "m",
            ["AzureAI:ApiKey"] = Key,
            ["AzureAI:CallTimeoutSeconds"] = callTimeoutSeconds.ToString(),
            ["ChatGuardrails:PerCallerPermitLimit"] = "1000"
        };
        var host = await ChatGuardrailTestHost.StartAsync(
            settings,
            tally: tally,
            logging: l => l.AddProvider(logs).SetMinimumLevel(LogLevel.Trace),
            services: s =>
            {
                s.AddSingleton<IList<AITool>>([AIFunctionFactory.Create(string () => throw new InvalidOperationException("boom"), "broken")]);
                s.AddSingleton<IConversationStore>(store);
                s.AddSingleton<IPendingApprovalReader>(NoOpPendingApprovalReader.Instance);
                s.AddAgentServices(new ConfigurationBuilder().AddInMemoryCollection(settings).Build());
                s.AddHealthChecks().AddCheck("self", () => Microsoft.Extensions.Diagnostics.HealthChecks.HealthCheckResult.Healthy(), tags: ["live", "ready"]);
                services?.Invoke(s);
            },
            map: app => app.MapDefaultEndpoints());
        var rig = new ModelRig { Model = model, Host = host, Logs = logs, Store = store };
        rig.Listen();
        return rig;
    }

    private void Listen()
    {
        var scope = Host.Services.GetRequiredService<IMeterFactory>();
        _listener.InstrumentPublished = (instrument, listener) =>
        {
            if (instrument.Meter.Name == ModelMetrics.MeterName && ReferenceEquals(instrument.Meter.Scope, scope))
            {
                listener.EnableMeasurementEvents(instrument);
            }
        };
        _listener.SetMeasurementEventCallback<long>((instrument, value, tags, _) =>
        {
            lock (_counted) { _counted.Add($"{instrument.Name} {value} {string.Join(' ', tags.ToArray())}"); }
        });
        _listener.Start();
    }

    /// <summary>Every measurement of the model's meter, with all its tags.</summary>
    public IReadOnlyList<string?> Counted
    {
        get { lock (_counted) { return [.. _counted]; } }
    }

    public Task<HttpResponseMessage> ChatAsync(string behaviour, string? sessionId = null, TestCredential? credential = null) =>
        Host.PostChatAsync(ModelStandIn.PromptFor(behaviour), sessionId: sessionId, credential: credential);

    public async Task<(HttpStatusCode Status, string? Health)> HealthAsync()
    {
        using var response = await Host.Http.GetAsync("/health");
        return (response.StatusCode, (await ChatGuardrailTestHost.ReadJsonAsync(response)).GetProperty("status").GetString());
    }

    public IReadOnlyList<CapturingLoggerProvider.Entry> Failures => [.. Logs.Named("chat.model_failed")];

    public async ValueTask DisposeAsync()
    {
        _listener.Dispose();
        await Host.DisposeAsync();
        await Model.DisposeAsync();
    }
}
