using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CommunicationIntegrationEvents;

[MessageIdentity("communication.call.accepted.v1")]
public sealed record CallAcceptedIntegrationEvent : IntegrationEvent
{
    public required Guid CallId { get; init; }
    public required Guid CallerUserId { get; init; }
    public required Guid CalleeUserId { get; init; }
    public required string Kind { get; init; }
    public required DateTime AcceptedAtUtc { get; init; }
}
