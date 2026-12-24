using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using MassTransit;
using MassTransit.Testing;
using Microsoft.Extensions.DependencyInjection;
using NexusOps.Contracts.Messages;

namespace NexusOps.Tests.Bus;

/// <summary>
/// <c>notification-service</c> is not a .NET program, so nothing compiles the message and its reader
/// together. This test compares what MassTransit writes for a <see cref="NotificationRequested"/> with one
/// captured message in the repository, and the service's own tests read the same file (feature 039, D6).
/// A change on either side alone fails one of the two.
/// </summary>
/// <remarks>To renew the file, copy the "written now" part of the failure into it.</remarks>
public sealed class NotificationFixtureTests
{
    private static readonly string FixturePath = Path.Combine(
        BusTestPaths.RepositoryRoot, "notification-service", "test", "fixtures", "notification-requested.json");

    /// <summary>What differs from one message or one computer to the next. The fixed values keep the name and the kind.</summary>
    private static readonly string[] VaryingIds = ["messageId", "conversationId"];
    private static readonly string[] VaryingAddresses = ["sourceAddress", "destinationAddress"];

    private static readonly JsonSerializerOptions Readable = new()
    {
        WriteIndented = true,
        Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
    };

    [Fact]
    public async Task The_message_MassTransit_writes_equals_the_captured_one()
    {
        var written = Normalised(await PublishAsync(new NotificationRequested(
            Guid.Parse("11111111-1111-4111-8111-111111111111"),
            "ORD-0004",
            "Refund",
            "Executed",
            "Refund of 25.00 for ORD-0004 executed — „done“.")));

        var captured = File.Exists(FixturePath) ? Normalised(await File.ReadAllTextAsync(FixturePath)) : "(no file)";

        Assert.True(written == captured, $"{FixturePath} differs from what MassTransit writes.\n--- written now\n{written}\n--- captured\n{captured}");
    }

    [Fact]
    public async Task The_captured_file_holds_only_the_fixed_values()
    {
        // Otherwise the file could carry the name of the computer it was captured on.
        var file = await File.ReadAllTextAsync(FixturePath);

        Assert.Equal(Normalised(file), file.TrimEnd().ReplaceLineEndings("\n"));
    }

    private static async Task<string> PublishAsync(NotificationRequested message)
    {
        var body = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var provider = new ServiceCollection()
            .AddMassTransitTestHarness(x => x.AddHandler((ConsumeContext<NotificationRequested> context) =>
            {
                body.TrySetResult(System.Text.Encoding.UTF8.GetString(context.ReceiveContext.GetBody()));
                return Task.CompletedTask;
            }))
            .BuildServiceProvider(true);

        var harness = provider.GetRequiredService<ITestHarness>();
        await harness.Start();
        await harness.Bus.Publish(message);
        return await body.Task.WaitAsync(TimeSpan.FromSeconds(30));
    }

    private static string Normalised(string json)
    {
        var envelope = JsonNode.Parse(json)!.AsObject();
        foreach (var name in VaryingIds)
        {
            Replace(envelope, name, "22222222-2222-4222-8222-222222222222");
        }

        foreach (var name in VaryingAddresses)
        {
            Replace(envelope, name, "rabbitmq://localhost/" + name);
        }

        Replace(envelope, "sentTime", "2026-01-01T00:00:00Z");
        if (envelope["host"] is JsonObject host)
        {
            foreach (var name in host.Select(p => p.Key).ToList())
            {
                host[name] = host[name]!.GetValueKind() == JsonValueKind.Number ? 1 : name;
            }
        }

        return envelope.ToJsonString(Readable).ReplaceLineEndings("\n");
    }

    /// <summary>Replaces a value that is there, so that a missing name or a null still shows as a difference.</summary>
    private static void Replace(JsonObject envelope, string name, string value)
    {
        if (envelope[name] is not null)
        {
            envelope[name] = value;
        }
    }
}
