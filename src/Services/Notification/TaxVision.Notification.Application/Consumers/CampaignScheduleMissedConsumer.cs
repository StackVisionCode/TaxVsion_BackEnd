using System.Globalization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// Una campaña programada venció con la oficina sin campañas y quedó en pausa: pide por la campana, a quien administra
/// o envía campañas, que la reanude o la cancele.
/// </summary>
public static class CampaignScheduleMissedConsumer
{
    private const string SourceEventType = "campaign.schedule_missed.v1";

    public static async Task Handle(
        CampaignScheduleMissedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver resolver,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var recipients = new List<Guid>();
            foreach (var permission in new[] { CampaignsPermissions.Manage, CampaignsPermissions.Send })
            {
                // Sin exigir el módulo: la oficina puede seguir suspendida; lo verá en la campana al volver.
                var resolved = await resolver.ResolveAsync(
                    new ByPermission(evt.TenantId, permission),
                    RecipientValidation.None,
                    ct
                );
                if (resolved.IsSuccess)
                    recipients.AddRange(resolved.Value);
            }

            foreach (var userId in recipients.Distinct())
                await dispatcher.DispatchAsync(Intent(evt, userId, correlation.CorrelationId), ct);
        }
    }

    private static NotificationIntent Intent(
        CampaignScheduleMissedIntegrationEvent evt,
        Guid userId,
        string correlationId
    ) =>
        new(
            NotificationKinds.CampaignsScheduleMissed,
            evt.TenantId,
            new NotificationTarget(userId),
            evt.EventId,
            SourceEventType,
            evt.OccurredOn,
            correlationId,
            InApp: new InAppContent(
                Params: new Dictionary<string, string>
                {
                    ["campaign"] = string.IsNullOrWhiteSpace(evt.CampaignName)
                        ? "Untitled campaign"
                        : evt.CampaignName.Trim(),
                    ["dueAt"] = evt.DueAtUtc.ToString("O", CultureInfo.InvariantCulture),
                },
                ResourceId: evt.CampaignId.ToString(),
                GroupKey: $"campaigns.schedule_missed:{evt.ScheduleId:N}"
            )
        );
}
