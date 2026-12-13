using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.SubscriptionIntegrationEvents;

/// <summary>
/// D-61 (PW-26): el plan nuevo ya no da lo que el add-on extiende. El add-on quedó cancelado y sirve hasta
/// <see cref="AccessUntilUtc"/>; Notification avisa al owner.
/// </summary>
[MessageIdentity("subscription.addon_prerequisite_lost.v1")]
public sealed record AddOnPrerequisiteLostIntegrationEvent : IntegrationEvent
{
    public required Guid TenantAddOnId { get; init; }
    public required string AddOnCode { get; init; }
    public required string AddOnName { get; init; }
    public required string MissingKey { get; init; }
    public required DateTime AccessUntilUtc { get; init; }
}
