using NexusOps.Contracts.Bus;

namespace NexusOps.IntegrationTests;

/// <summary>
/// Every participant has a RabbitMQ user and its generated password works (feature 028). The tags and
/// the absence of administrator rights are checked offline against the generated document, and this
/// test does not use the management API.
/// </summary>
[Collection(IntegrationCollection.Name)]
public sealed class BusUsersExistTests(WorkflowOrchestratorFixture fixture)
{
    public static TheoryData<string> Participants()
    {
        var data = new TheoryData<string>();
        foreach (var participant in BusParticipant.All)
        {
            data.Add(participant);
        }

        return data;
    }

    [Theory]
    [MemberData(nameof(Participants))]
    public async Task Participant_CanConnectAsItself_AndCloseCleanly(string participant)
    {
        var connection = await RawBusClient.ConnectAsync(
            await fixture.GetBusConnectionStringAsync(participant), $"028-user-check-{participant}");

        Assert.True(connection.IsOpen);
        await RawBusClient.CloseAsync(connection);
        Assert.False(connection.IsOpen);
        connection.Dispose();
    }
}
