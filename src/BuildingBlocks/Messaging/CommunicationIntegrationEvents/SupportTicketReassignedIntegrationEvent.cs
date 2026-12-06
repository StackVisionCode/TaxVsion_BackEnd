using Wolverine.Attributes;

namespace BuildingBlocks.Messaging.CommunicationIntegrationEvents;

/// <summary>
/// Communication (Node) reasignó un ticket de soporte. <c>TenantId</c> = oficina; el agente nuevo vive en
/// <see cref="AgentTenantId"/>. Solo ids. Sin <c>required</c>: los eventos viejos no traen estos campos.
/// </summary>
[MessageIdentity("communication.support.reassigned.v1")]
public sealed record SupportTicketReassignedIntegrationEvent : IntegrationEvent
{
    public Guid TicketId { get; init; }
    public Guid NewAgentUserId { get; init; }
    public Guid? PreviousAgentUserId { get; init; }
    public Guid ReassignedByUserId { get; init; }
    public Guid? AgentTenantId { get; init; }
}
