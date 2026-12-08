using System.Text.Json;
using BuildingBlocks.Messaging.CommunicationIntegrationEvents;
using Xunit;

namespace TaxVision.BuildingBlocks.Tests.Messaging;

/// <summary>Los eventos de llamada que publica Communication (Node) llegan completos al contrato .NET.</summary>
public sealed class CallLifecycleContractTests
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private static readonly Guid CalleeId = Guid.Parse("7e8f9a0b-4444-4d5e-8f60-000000000004");

    [Fact]
    public void Started_carries_until_when_it_rings()
    {
        var evt = Read<CallStartedIntegrationEvent>("started");

        Assert.Equal(CalleeId, evt.CalleeUserId);
        Assert.Null(evt.ConversationId);
        Assert.Equal(new DateTime(2026, 12, 7, 21, 0, 0, DateTimeKind.Utc), evt.RingingAtUtc);
        Assert.Equal(new DateTime(2026, 12, 7, 21, 1, 0, DateTimeKind.Utc), evt.RingExpiresAtUtc);
    }

    [Fact]
    public void Accepted_and_ended_map_to_their_contract()
    {
        var accepted = Read<CallAcceptedIntegrationEvent>("accepted");
        var ended = Read<CallEndedIntegrationEvent>("ended");

        Assert.Equal(CalleeId, accepted.CalleeUserId);
        Assert.Equal(new DateTime(2026, 12, 7, 21, 0, 10, DateTimeKind.Utc), accepted.AcceptedAtUtc);
        Assert.Equal(CalleeId, ended.CalleeUserId);
        Assert.Equal("Cancelled", ended.EndReason);
        Assert.Equal(new DateTime(2026, 12, 7, 21, 0, 20, DateTimeKind.Utc), ended.EndedAtUtc);
    }

    private static T Read<T>(string name)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null && !File.Exists(Path.Combine(directory.FullName, "TaxVision.slnx")))
            directory = directory.Parent;
        Assert.NotNull(directory);
        var fixtures = Path.Combine(directory.FullName, "src", "BuildingBlocks", "Messaging", "Contracts", "Fixtures");
        return JsonSerializer.Deserialize<T>(
            File.ReadAllText(Path.Combine(fixtures, $"communication.call.{name}.v1.json")),
            Json
        )!;
    }
}
