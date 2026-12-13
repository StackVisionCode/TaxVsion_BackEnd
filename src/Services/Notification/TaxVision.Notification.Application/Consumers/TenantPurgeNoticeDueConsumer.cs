using System.Globalization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.TenantIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// V2-F5-L09: la oficina cerrada se purga pronto (30 días antes y el día de la purga). Avisa al dueño de la oficina,
/// por correo (plantilla de sistema en Scribe) y campana. CP-11: sin dueño activo, a los administradores; sin nadie, solo
/// correo al contacto de la oficina. Sin validar permisos ni módulos: la oficina cerrada ya no tiene plan. Tenant fija
/// el <c>EventId</c> por etapa; el dispatcher deduplica por evento y destinatario.
/// </summary>
public static class TenantPurgeNoticeDueConsumer
{
    public const string EmailEventKey = "tenant.purge_notice_due.v1";

    public static async Task Handle(
        TenantPurgeNoticeDueIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        ICorrelationContext correlation,
        ILogger<TenantPurgeNoticeDueIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            var isPurgeDay = evt.Stage == TenantPurgeNoticeStages.PurgeDay;
            if (
                evt.OfficeTenantId == Guid.Empty
                || evt.OfficeTenantId == PlatformTenant.Id
                || (!isPurgeDay && evt.Stage != TenantPurgeNoticeStages.Upcoming)
            )
            {
                logger.LogWarning(
                    "Purge notice {EventId} skipped: office {TenantId}, stage {Stage}.",
                    evt.EventId,
                    evt.OfficeTenantId,
                    evt.Stage
                );
                return;
            }

            var recipients = await RecipientsAsync(evt.OfficeTenantId, recipientResolver, ct);
            if (recipients.Count == 0 && string.IsNullOrWhiteSpace(evt.FallbackEmail))
            {
                logger.LogWarning(
                    "Purge notice {EventId} for tenant {TenantId} has no owner, administrator or office email to receive it.",
                    evt.EventId,
                    evt.OfficeTenantId
                );
                return;
            }

            var purgeOn = DateOnly.FromDateTime(evt.PurgeScheduledAtUtc);
            var alert = new OfficeAdminAlert(
                evt.OfficeTenantId,
                evt.EventId,
                TenantPurgeNoticeDueIntegrationEvent.MessageType,
                evt.OccurredOn,
                NotificationKinds.TenantPurgeNoticeDue,
                EmailEventKey,
                new Dictionary<string, object?>
                {
                    ["is_purge_day"] = isPurgeDay,
                    ["purge_date"] = ScribeDates.Date(purgeOn),
                    ["closed_date"] = ScribeDates.Date(DateOnly.FromDateTime(evt.ClosedAtUtc)),
                },
                new Dictionary<string, string>
                {
                    ["purgeOn"] = purgeOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["stage"] = evt.Stage,
                },
                evt.OfficeTenantId.ToString()
            );
            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            if (recipients.Count > 0)
                await sender.SendAsync(alert, recipients, ct);
            else
                await sender.SendToAddressAsync(alert, evt.FallbackEmail!.Trim(), ct);
        }
    }

    // CP-11: el dueño; si no queda, los administradores.
    private static async Task<IReadOnlyList<Guid>> RecipientsAsync(
        Guid officeTenantId,
        IRecipientResolver recipientResolver,
        CancellationToken ct
    )
    {
        var owner = await recipientResolver.ResolveAsync(
            new TenantOwnerAudience(officeTenantId),
            RecipientValidation.None,
            ct
        );
        if (owner.IsSuccess && owner.Value.Count > 0)
            return owner.Value;

        var admins = await recipientResolver.ResolveAsync(
            new ByPermission(officeTenantId, OfficeComplianceRecipients.SettingsManagePermission),
            RecipientValidation.None,
            ct
        );
        return admins.IsSuccess ? admins.Value : [];
    }
}
