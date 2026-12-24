namespace NexusOps.IntegrationTests;

/// <summary>
/// Feature 043 FR-020 (research D3): how the AppHost starts Redis, which holds the conversations and the daily token
/// count. Redis is not started here: the values were read from the application model.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class RedisSettingsTests(WorkflowOrchestratorFixture fixture)
{
    [Fact]
    public void Redis_SavesASecondAfterAChange_AndHasNoAppendOnlyFile()
    {
        var command = string.Join(' ', fixture.RedisArguments);

        Assert.Contains("--save 1 1", command);
        // One interval only: with a second one of 60 s, the loss could be as large as before.
        Assert.Equal(2, command.Split("--save").Length);
        // Switched on by an argument, Redis starts empty over an existing volume.
        Assert.DoesNotContain("appendonly", command);
    }
}
