using System.Collections.Concurrent;
using System.Net.Http.Headers;
using MassTransit;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Hosting.Server;
using Microsoft.AspNetCore.Hosting.Server.Features;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using NexusOps.AgentHost.Authentication;
using NexusOps.AgentHost.Endpoints;
using NexusOps.AgentHost.Messaging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Messages;
using NexusOps.Tests.AgentHost.Authentication;

namespace NexusOps.Tests.AgentHost;

/// <summary>
/// A loopback host for the approval endpoints (features 013 and 025): the real endpoints and the real
/// authentication, over MassTransit's in-memory transport, with fake consumers standing in for the
/// saga. A consumer records every message it receives, and answers through its responder, if the test
/// set one. Without a responder it never answers, so the request times out. No broker, no
/// credentials.
/// </summary>
public sealed class ApprovalTestHost : IAsyncDisposable
{
    private readonly WebApplication _app;
    private readonly Recorder _recorder;

    public HttpClient Http { get; }
    public IServiceProvider Services => _app.Services;

    /// <summary>
    /// Answers an <see cref="ApproveOrderAction"/>. Null, the default, never answers. Settable after
    /// start, so a test can change its mind.
    /// </summary>
    public Func<ApproveOrderAction, OrderActionDecisionResult>? ApproveResponder
    {
        get => _recorder.Approve;
        set => _recorder.Approve = value;
    }

    /// <summary>As <see cref="ApproveResponder"/>, for <see cref="RejectOrderAction"/>.</summary>
    public Func<RejectOrderAction, OrderActionDecisionResult>? RejectResponder
    {
        get => _recorder.Reject;
        set => _recorder.Reject = value;
    }

    /// <summary>
    /// Answers a <see cref="ListPendingOrderActions"/>. Null, the default, never answers; one that throws
    /// makes the consumer fault, so the request fails.
    /// </summary>
    public Func<ListPendingOrderActions, PendingOrderActionList>? ListResponder
    {
        get => _recorder.List;
        set => _recorder.List = value;
    }

    /// <summary>The <see cref="ListPendingOrderActions"/> messages received.</summary>
    public IReadOnlyList<ListPendingOrderActions> Lists => [.. _recorder.Messages.OfType<ListPendingOrderActions>()];

    /// <summary>Every message the fake consumers received, of all kinds, in arrival order.</summary>
    public IReadOnlyList<object> Received => [.. _recorder.Messages];

    /// <summary>The <see cref="ApproveOrderAction"/> messages received.</summary>
    public IReadOnlyList<ApproveOrderAction> Approvals => [.. _recorder.Messages.OfType<ApproveOrderAction>()];

    /// <summary>The <see cref="RejectOrderAction"/> messages received.</summary>
    public IReadOnlyList<RejectOrderAction> Rejections => [.. _recorder.Messages.OfType<RejectOrderAction>()];

    /// <summary>The credential sent when a test passes none: an approver token for <see cref="TestCallers.Bob"/>.</summary>
    public static TestCredential DefaultCredential { get; } =
        TestCredential.Bearer(TestJwt.Token(TestCallers.Bob, Roles.Approver));

    private ApprovalTestHost(WebApplication app, Recorder recorder, HttpClient http)
    {
        _app = app;
        _recorder = recorder;
        Http = http;
    }

    /// <param name="timeout">How long a request waits for an answer, in whole seconds (feature 043). Default 5 s.</param>
    /// <param name="approve">The initial <see cref="ApproveResponder"/>.</param>
    /// <param name="reject">The initial <see cref="RejectResponder"/>.</param>
    /// <param name="list">The initial <see cref="ListResponder"/>.</param>
    /// <param name="settings">Extra settings, applied after the TestJwt ones.</param>
    /// <param name="logging">Adds logging providers (a capturing provider, for log assertions).</param>
    /// <param name="services">Registers more services.</param>
    public static async Task<ApprovalTestHost> StartAsync(
        TimeSpan? timeout = null,
        Func<ApproveOrderAction, OrderActionDecisionResult>? approve = null,
        Func<RejectOrderAction, OrderActionDecisionResult>? reject = null,
        Func<ListPendingOrderActions, PendingOrderActionList>? list = null,
        IDictionary<string, string?>? settings = null,
        Action<ILoggingBuilder>? logging = null,
        Action<IServiceCollection>? services = null)
    {
        var builder = WebApplication.CreateSlimBuilder();
        builder.Configuration.Sources.Clear();
        builder.Configuration.AddInMemoryCollection(TestJwt.Settings());
        builder.Configuration.AddInMemoryCollection(settings ?? new Dictionary<string, string?>());
        builder.WebHost.UseSetting("urls", "http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        logging?.Invoke(builder.Logging);

        var recorder = new Recorder { Approve = approve, Reject = reject, List = list };
        var seconds = (int)(timeout ?? TimeSpan.FromSeconds(5)).TotalSeconds;

        builder.Services.AddRouting();
        builder.Services.AddSingleton(recorder);
        builder.Services.AddCallerAuthentication(builder.Configuration);
        builder.Services.AddMassTransit(x =>
        {
            x.AddConsumer<FakeApproveConsumer>();
            x.AddConsumer<FakeRejectConsumer>();
            x.AddConsumer<FakeListConsumer>();
            x.AddRequestClient<ApproveOrderAction>();
            x.AddRequestClient<RejectOrderAction>();
            x.AddRequestClient<ListPendingOrderActions>();
            x.UsingInMemory((ctx, cfg) => cfg.ConfigureEndpoints(ctx));
        });
        builder.Services.Configure<RequestTimeoutOptions>(o => o.ApproveSeconds = o.RejectSeconds = o.ListSeconds = seconds);
        services?.Invoke(builder.Services);

        var app = builder.Build();
        app.UseRouting();
        app.UseCallerPipeline();
        app.MapApprovalEndpoints();
        await app.StartAsync();

        var address = app.Services.GetRequiredService<IServer>().Features.Get<IServerAddressesFeature>()!.Addresses.First();
        return new ApprovalTestHost(app, recorder, new HttpClient { BaseAddress = new Uri(address) });
    }

    /// <summary>
    /// Posts <c>/api/approvals/{id}/{action}</c>. A null <paramref name="credential"/> sends
    /// <see cref="DefaultCredential"/>; <see cref="TestCredential.None"/> sends no header.
    /// </summary>
    public Task<HttpResponseMessage> PostAsync(string action, Guid id, TestCredential? credential = null, string? query = null, HttpContent? body = null)
    {
        var path = $"/api/approvals/{id}/{action}";
        if (!string.IsNullOrEmpty(query))
        {
            path += query.StartsWith('?') ? query : "?" + query;
        }

        var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = body };
        if ((credential ?? DefaultCredential).Token is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return Http.SendAsync(request);
    }

    /// <summary>
    /// Gets <c>/api/approvals{query}</c>, where <paramref name="query"/> is the whole query string,
    /// with or without its <c>?</c>. A null <paramref name="credential"/> sends <see cref="DefaultCredential"/>.
    /// </summary>
    public Task<HttpResponseMessage> GetAsync(string? query = null, TestCredential? credential = null)
    {
        var path = "/api/approvals";
        if (!string.IsNullOrEmpty(query))
        {
            path += query.StartsWith('?') ? query : "?" + query;
        }

        var request = new HttpRequestMessage(HttpMethod.Get, path);
        if ((credential ?? DefaultCredential).Token is { } token)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
        }

        return Http.SendAsync(request);
    }

    public async ValueTask DisposeAsync()
    {
        Http.Dispose();
        await _app.DisposeAsync();
    }

    private sealed class Recorder
    {
        public ConcurrentQueue<object> Messages { get; } = new();
        public Func<ApproveOrderAction, OrderActionDecisionResult>? Approve { get; set; }
        public Func<RejectOrderAction, OrderActionDecisionResult>? Reject { get; set; }
        public Func<ListPendingOrderActions, PendingOrderActionList>? List { get; set; }
    }

    private sealed class FakeApproveConsumer(Recorder recorder) : IConsumer<ApproveOrderAction>
    {
        public async Task Consume(ConsumeContext<ApproveOrderAction> context)
        {
            recorder.Messages.Enqueue(context.Message);
            if (recorder.Approve is { } respond)
            {
                await context.RespondAsync(respond(context.Message));
            }
        }
    }

    private sealed class FakeRejectConsumer(Recorder recorder) : IConsumer<RejectOrderAction>
    {
        public async Task Consume(ConsumeContext<RejectOrderAction> context)
        {
            recorder.Messages.Enqueue(context.Message);
            if (recorder.Reject is { } respond)
            {
                await context.RespondAsync(respond(context.Message));
            }
        }
    }

    private sealed class FakeListConsumer(Recorder recorder) : IConsumer<ListPendingOrderActions>
    {
        public async Task Consume(ConsumeContext<ListPendingOrderActions> context)
        {
            recorder.Messages.Enqueue(context.Message);
            if (recorder.List is { } respond)
            {
                await context.RespondAsync(respond(context.Message));
            }
        }
    }
}
