using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CommunicationIntegrationEvents;

[MessageIdentity("communication.call.ended.v1")]
public sealed record CallEndedIntegrationEvent : IntegrationEvent
{
    public required Guid CallId { get; init; }
    public required Guid CallerUserId { get; init; }
    public required Guid CalleeUserId { get; init; }
    public required string Kind { get; init; }

    // Hangup, Missed, Rejected, Cancelled, IceFailed, MaxDurationReached o Abandoned.
    public required string EndReason { get; init; }
    public required DateTime EndedAtUtc { get; init; }
}
