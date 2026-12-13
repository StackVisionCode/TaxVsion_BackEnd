using System.Globalization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.SubscriptionIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// CP-03 (D-12): la oficina canceló o no pagó y se cierra en la fecha del aviso (30, 7 y 1 día antes; 7 y 1 si venció la
/// prueba sin pago, D-78). Avisa al dueño y a todos los administradores (<c>settings.manage</c>) por correo y campana.
/// Sin validar plan ni módulos: la suscripción ya terminó. Cada aviso trae su propio <c>EventId</c>; el dispatcher deduplica por evento y destinatario.
/// </summary>
public static class OfficeClosureNoticeDueConsumer
{
    public const string EmailEventKey = "subscription.office_closure_notice_due.v1";

    public static async Task Handle(
        OfficeClosureNoticeDueIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        ICorrelationContext correlation,
        ILogger<OfficeClosureNoticeDueIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (evt.OfficeTenantId == Guid.Empty || evt.OfficeTenantId == PlatformTenant.Id)
                return;

            var owner = await recipientResolver.ResolveAsync(
                new TenantOwnerAudience(evt.OfficeTenantId),
                RecipientValidation.None,
                ct
            );
            var admins = await recipientResolver.ResolveAsync(
                new ByPermission(evt.OfficeTenantId, OfficeComplianceRecipients.SettingsManagePermission),
                RecipientValidation.None,
                ct
            );
            var recipients = (owner.IsSuccess ? owner.Value : [])
                .Concat(admins.IsSuccess ? admins.Value : [])
                .Distinct()
                .ToArray();
            if (recipients.Length == 0)
            {
                logger.LogWarning(
                    "Office closure notice {EventId} for tenant {TenantId} has no administrator to receive it.",
                    evt.EventId,
                    evt.OfficeTenantId
                );
                return;
            }

            var closesOn = DateOnly.FromDateTime(evt.ClosesAtUtc);
            var alert = new OfficeAdminAlert(
                evt.OfficeTenantId,
                evt.EventId,
                OfficeClosureNoticeDueIntegrationEvent.MessageType,
                evt.OccurredOn,
                NotificationKinds.SubscriptionOfficeClosureNoticeDue,
                EmailEventKey,
                new Dictionary<string, object?>
                {
                    ["is_non_payment"] = evt.Cause == "NonPayment",
                    // D-78: la prueba vencida sin pago tiene su propio texto (no es impago).
                    ["is_trial_ended"] = evt.Cause == "TrialExpired",
                    ["closes_date"] = ScribeDates.Date(closesOn),
                    ["days_before"] = evt.DaysBefore.ToString(CultureInfo.InvariantCulture),
                },
                new Dictionary<string, string>
                {
                    ["closesOn"] = closesOn.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
                    ["daysBefore"] = evt.DaysBefore.ToString(CultureInfo.InvariantCulture),
                },
                evt.OfficeTenantId.ToString()
            );
            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(alert, recipients, ct);
        }
    }
}
