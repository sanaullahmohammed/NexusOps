using System.ClientModel.Primitives;
using System.Runtime.CompilerServices;

namespace NexusOps.AgentHost.Model;

/// <summary>
/// Notes the status of the latest try of a call to the model. The client waits as long as the provider asks
/// before it tries again, so when the time runs out, this tells a refusal, for example 429, from silence
/// (feature 043 D6).
/// </summary>
public sealed class LastStatusPolicy : PipelinePolicy
{
    // One box for each call to the model. It flows down into the tries, and concurrent calls do not share it.
    private static readonly AsyncLocal<StrongBox<int>?> Latest = new();

    /// <summary>Starts to note the status for the current call. The box holds 0 while a try has no answer.</summary>
    public static StrongBox<int> Begin() => Latest.Value = new StrongBox<int>();

    public override void Process(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        Note(0);
        ProcessNext(message, pipeline, currentIndex);
        Note(message.Response?.Status ?? 0);
    }

    public override async ValueTask ProcessAsync(PipelineMessage message, IReadOnlyList<PipelinePolicy> pipeline, int currentIndex)
    {
        Note(0);
        await ProcessNextAsync(message, pipeline, currentIndex);
        Note(message.Response?.Status ?? 0);
    }

    private static void Note(int status)
    {
        if (Latest.Value is { } box)
        {
            Volatile.Write(ref box.Value, status);
        }
    }
}
