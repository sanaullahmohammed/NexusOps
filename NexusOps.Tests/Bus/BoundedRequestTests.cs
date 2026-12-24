using System.Diagnostics;
using System.Net.Http.Json;
using System.Reflection;
using System.Text.Json;
using MassTransit;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.AgentHost.Messaging;
using NexusOps.Contracts.Dtos;
using NexusOps.Contracts.Identity;
using NexusOps.Contracts.Messages;
using NexusOps.Messaging;
using NexusOps.Tests.AgentHost;

namespace NexusOps.Tests.Bus;

/// <summary>
/// Feature 028 T042a (FR-013): a request whose send the broker refuses must end at the caller's own
/// bound. MassTransit starts its request timeout only once the send completes, and a refused send
/// retries until a token fires (spike E6/E7), so <see cref="BoundedRequest.GetBoundedResponse"/> links
/// its own timer into the token. The fake client below never completes a send, as a refused publish
/// does not.
/// </summary>
public class BoundedRequestTests
{
    private static readonly CallerIdentity Bob = new("test", "bob", "bob");

    private static ApproveOrderAction Message => new(Guid.NewGuid(), Bob);

    private static OrderActionDecisionResult Result(Guid reference) =>
        new(reference, OrderActionDecisionOutcome.Approved, OrderActionExecutionOutcome.Executed, string.Empty);

    [Fact]
    public async Task SendThatNeverCompletes_ThrowsRequestTimeoutException_WithinTheBound()
    {
        var client = FakeRequestClient.Hanging<ApproveOrderAction>();
        var timeout = TimeSpan.FromMilliseconds(300);

        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAsync<RequestTimeoutException>(
            () => client.GetBoundedResponse<ApproveOrderAction, OrderActionDecisionResult>(Message, timeout, CancellationToken.None));
        clock.Stop();

        Assert.True(clock.Elapsed < timeout + TimeSpan.FromSeconds(1), $"Took {clock.Elapsed}.");
    }

    [Fact]
    public async Task CancelledCallerToken_PropagatesAsOperationCanceled_NotAsATimeout()
    {
        var client = FakeRequestClient.Hanging<ApproveOrderAction>();
        using var caller = new CancellationTokenSource(TimeSpan.FromMilliseconds(100));

        var thrown = await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetBoundedResponse<ApproveOrderAction, OrderActionDecisionResult>(Message, TimeSpan.FromSeconds(30), caller.Token));

        Assert.IsNotType<RequestTimeoutException>(thrown);
        Assert.True(caller.IsCancellationRequested);
    }

    [Fact]
    public async Task AlreadyCancelledCallerToken_PropagatesWithoutWaitingForTheBound()
    {
        var client = FakeRequestClient.Hanging<ApproveOrderAction>();
        using var caller = new CancellationTokenSource();
        await caller.CancelAsync();

        var clock = Stopwatch.StartNew();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetBoundedResponse<ApproveOrderAction, OrderActionDecisionResult>(Message, TimeSpan.FromSeconds(30), caller.Token));

        Assert.True(clock.Elapsed < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task NormalResponse_PassesThroughUnchanged()
    {
        var reference = Guid.NewGuid();
        var client = FakeRequestClient.Responding<ApproveOrderAction, OrderActionDecisionResult>(Result(reference));

        var response = await client.GetBoundedResponse<ApproveOrderAction, OrderActionDecisionResult>(
            Message, TimeSpan.FromSeconds(5), CancellationToken.None);

        Assert.Equal(reference, response.Message.ApprovalReference);
        Assert.Equal(OrderActionDecisionOutcome.Approved, response.Message.DecisionStatus);
    }

    [Fact]
    public async Task ARequestTimeoutRaisedByTheClientItself_IsNotWrapped()
    {
        var client = FakeRequestClient.Throwing<ApproveOrderAction>(new RequestTimeoutException("client-own"));

        var thrown = await Assert.ThrowsAsync<RequestTimeoutException>(
            () => client.GetBoundedResponse<ApproveOrderAction, OrderActionDecisionResult>(Message, TimeSpan.FromSeconds(5), CancellationToken.None));

        Assert.Contains("client-own", thrown.Message);
    }

    [Fact]
    public async Task TheBound_IsAlsoTheTimeoutAndTheMessagesTimeToLive_InMassTransit()
    {
        await using var provider = new ServiceCollection()
            .AddMassTransitTestHarness(x =>
            {
                x.AddConsumer<LifetimeRecorder>();
                x.AddRequestClient<ApproveOrderAction>(RequestTimeout.After(s: 1));
            })
            .BuildServiceProvider(true);
        await provider.GetRequiredService<MassTransit.Testing.ITestHarness>().Start();
        using var scope = provider.CreateScope();
        var client = scope.ServiceProvider.GetRequiredService<IRequestClient<ApproveOrderAction>>();

        // The answer comes after the client's own second: the bound replaces it.
        var response = await client.GetBoundedResponse<ApproveOrderAction, OrderActionDecisionResult>(
            Message, TimeSpan.FromSeconds(42), CancellationToken.None);

        // How long the message lives, as its consumer saw it. The two times are taken at different moments, which a
        // busy machine moves apart.
        Assert.InRange(double.Parse(response.Message.Message, System.Globalization.CultureInfo.InvariantCulture), 40, 60);
    }

    private sealed class LifetimeRecorder : IConsumer<ApproveOrderAction>
    {
        public async Task Consume(ConsumeContext<ApproveOrderAction> context)
        {
            await Task.Delay(1500);
            var lives = (context.ExpirationTime!.Value.ToUniversalTime() - context.SentTime!.Value.ToUniversalTime()).TotalSeconds;
            await context.RespondAsync(new OrderActionDecisionResult(
                context.Message.ApprovalReference, OrderActionDecisionOutcome.Approved, OrderActionExecutionOutcome.Executed,
                lives.ToString(System.Globalization.CultureInfo.InvariantCulture)));
        }
    }

    [Fact]
    public async Task RejectEndpoint_Returns504_WithinTheBound_WhenTheSendNeverCompletes()
    {
        await using var host = await ApprovalTestHost.StartAsync(
            services: s => s.AddScoped(_ => FakeRequestClient.Hanging<RejectOrderAction>()));
        var id = Guid.NewGuid();

        var clock = Stopwatch.StartNew();
        var response = await host.PostAsync("reject", id);
        clock.Stop();

        Assert.Equal(System.Net.HttpStatusCode.GatewayTimeout, response.StatusCode);
        var problem = await response.Content.ReadFromJsonAsync<JsonElement>();
        Assert.Contains("could not be confirmed", problem.GetProperty("detail").GetString());
        Assert.True(
            clock.Elapsed < TimeSpan.FromSeconds(new RequestTimeoutOptions().RejectSeconds + 1),
            $"Took {clock.Elapsed}.");
    }
}

/// <summary>
/// An <see cref="IRequestClient{TRequest}"/> whose <c>GetResponse</c> behaves as the test says:
/// never completes until the token fires (a refused send), answers, or throws.
/// </summary>
internal class FakeRequestClient : DispatchProxy
{
    private Func<CancellationToken, Task>? _behaviour;
    private Type? _responseType;
    private object? _response;

    public static IRequestClient<TRequest> Hanging<TRequest>() where TRequest : class
    {
        var proxy = Create<IRequestClient<TRequest>, FakeRequestClient>();
        ((FakeRequestClient)(object)proxy)._behaviour = async token => await Task.Delay(Timeout.Infinite, token);
        return proxy;
    }

    public static IRequestClient<TRequest> Throwing<TRequest>(Exception exception) where TRequest : class
    {
        var proxy = Create<IRequestClient<TRequest>, FakeRequestClient>();
        ((FakeRequestClient)(object)proxy)._behaviour = _ => Task.FromException(exception);
        return proxy;
    }

    public static IRequestClient<TRequest> Responding<TRequest, TResponse>(TResponse message)
        where TRequest : class where TResponse : class
    {
        var proxy = Create<IRequestClient<TRequest>, FakeRequestClient>();
        var fake = (FakeRequestClient)(object)proxy;
        fake._responseType = typeof(TResponse);
        fake._response = ResponseProxy.Create(message);
        return proxy;
    }

    protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
    {
        if (targetMethod is not { Name: "GetResponse", IsGenericMethod: true } method
            || method.GetGenericArguments().Length != 1)
        {
            throw new NotSupportedException(targetMethod?.ToString());
        }

        var token = args!.OfType<CancellationToken>().Single();
        var responseType = method.GetGenericArguments()[0];

        return typeof(FakeRequestClient)
            .GetMethod(nameof(RunAsync), BindingFlags.Instance | BindingFlags.NonPublic)!
            .MakeGenericMethod(responseType)
            .Invoke(this, [token]);
    }

    private async Task<Response<T>> RunAsync<T>(CancellationToken token) where T : class
    {
        token.ThrowIfCancellationRequested();
        if (_behaviour is { } behaviour)
        {
            await behaviour(token);
        }

        return (Response<T>)_response!;
    }

    /// <summary>A <see cref="Response{T}"/> that carries only its message.</summary>
    private class ResponseProxy : DispatchProxy
    {
        private object? _message;

        public static object Create<T>(T message) where T : class
        {
            var proxy = Create<Response<T>, ResponseProxy>();
            ((ResponseProxy)(object)proxy)._message = message;
            return proxy;
        }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args) =>
            targetMethod?.Name == "get_Message"
                ? _message
                : targetMethod is { ReturnType.IsValueType: true } && targetMethod.ReturnType != typeof(void)
                    ? Activator.CreateInstance(targetMethod.ReturnType)
                    : null;
    }
}
