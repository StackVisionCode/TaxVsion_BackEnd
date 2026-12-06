using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// V2-F8-L10: un operador registró un aviso DMCA contra un archivo de la oficina y el archivo quedó retirado. Correo y
/// campana al dueño, a quien tiene <c>settings.manage</c> y al equipo legal (<c>cloudstorage.legal.manage</c>), sin
/// repetidos, con el id y la categoría del archivo, nunca su nombre, y cómo contranotificar. Es el único aviso del DMCA:
/// el evento viejo <c>FileBlockedByDmcaTakedown</c> ya no manda nada aquí. El <c>EventId</c> deduplica por destinatario.
/// </summary>
public static class DmcaNoticeRecordedConsumer
{
    public const string EmailEventKey = "cloudstorage.dmca_notice_recorded.v1";

    /// <summary>Quien administra la oficina, además del dueño.</summary>
    public const string AdminPermission = OfficeComplianceRecipients.SettingsManagePermission;

    /// <summary>El equipo legal de la oficina también recibe el aviso.</summary>
    public const string LegalPermission = CloudStoragePermissions.LegalManage;

    private const string SourceEventType = "cloudstorage.dmca_notice_recorded.v1";

    public static async Task Handle(
        DmcaNoticeRecordedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        IRecipientLocale locales,
        ICorrelationContext correlation,
        ILogger<DmcaNoticeRecordedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (evt.TenantId == Guid.Empty || evt.TenantId == PlatformTenant.Id)
            {
                logger.LogWarning("DMCA notice {NoticeId} arrived without a customer office; ignored.", evt.NoticeId);
                return;
            }

            var admins = await OfficeAdminAlertSender.RecipientsAsync(
                evt.TenantId,
                AdminPermission,
                recipientResolver,
                ct
            );
            var legal = await OfficeAlertRecipients.ResolveSubscribersAsync(
                evt.TenantId,
                LegalPermission,
                new RecipientValidation(
                    RequiredCapability: LegalPermission,
                    RequiredModule: PermissionModuleMap.ModuleFor(LegalPermission)
                ),
                recipientResolver,
                ct
            );
            var recipients = admins.Concat(legal).Distinct().ToArray();
            if (recipients.Length == 0)
            {
                logger.LogWarning(
                    "DMCA notice {NoticeId} for tenant {TenantId} has no administrator to receive it.",
                    evt.NoticeId,
                    evt.TenantId
                );
                return;
            }

            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(Alert(evt), recipients, ct);
        }
    }

    private static OfficeAdminAlert Alert(DmcaNoticeRecordedIntegrationEvent evt) =>
        new(
            evt.TenantId,
            evt.EventId,
            SourceEventType,
            evt.OccurredOn,
            NotificationKinds.CloudStorageDmcaNoticeRecorded,
            EmailEventKey,
            new Dictionary<string, object?>
            {
                ["recorded_at"] = ScribeDates.Instant(evt.RecordedAtUtc),
                ["notice_reference"] = evt.NoticeId.ToString(),
                ["file_reference"] = evt.FileId.ToString(),
                ["category"] = evt.Category,
            },
            new Dictionary<string, string>(),
            evt.FileId.ToString()
        );
}
