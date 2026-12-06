using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CommunicationIntegrationEvents;
using BuildingBlocks.Tenancy;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers.Communication;

/// <summary>
/// Ticket reasignado: campana al agente nuevo, en el tenant de los agentes. Sin asunto ni texto del chat.
/// </summary>
public static class SupportTicketReassignedConsumer
{
    public static async Task Handle(
        SupportTicketReassignedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            // Eventos viejos no traen el agente nuevo; nadie se avisa a sí mismo.
            if (evt.TicketId == Guid.Empty || evt.NewAgentUserId == Guid.Empty)
                return;
            if (evt.NewAgentUserId == evt.ReassignedByUserId)
                return;

            var agentTenantId = evt.AgentTenantId is { } id && id != Guid.Empty ? id : PlatformTenant.Id;

            await dispatcher.DispatchAsync(
                new NotificationIntent(
                    NotificationKinds.CommunicationSupportReassigned,
                    agentTenantId,
                    new NotificationTarget(evt.NewAgentUserId),
                    evt.EventId,
                    "communication.support.reassigned.v1",
                    evt.OccurredOn,
                    correlation.CorrelationId,
                    InApp: new InAppContent(
                        ResourceId: evt.TicketId.ToString(),
                        FallbackTitle: "A support ticket was assigned to you",
                        FallbackBody: "Open the ticket to continue helping the office."
                    )
                ),
                ct
            );
        }
    }
}
