using System.Globalization;
using BuildingBlocks.Authorization;
using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CloudStorageIntegrationEvents;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers.Offboarding;
using TaxVision.Notification.Domain.Catalog;

namespace TaxVision.Notification.Application.Consumers;

/// <summary>
/// External Drive de la oficina se suspendió, faltan 7 días para revocarlo o se revocó (F4). Avisa al dueño y a quien
/// administra el almacenamiento, campana y correo en el idioma de cada uno. Nunca usa datos de la nube externa (el
/// correo de la cuenta no sale) y el único enlace es <c>/storage</c>. El token rechazado no se avisa aquí.
/// </summary>
public static class CloudConnectionStateChangedConsumer
{
    public const string SuspendedEmailKey = "storage.external_drive_suspended.v1";
    public const string GraceEndingEmailKey = "storage.external_drive_grace_ending.v1";
    public const string RevokedEmailKey = "storage.external_drive_revoked.v1";

    private const string SourceEventType = "cloudstorage.connection_state_changed.v1";

    public static async Task Handle(
        CloudConnectionStateChangedIntegrationEvent evt,
        NotificationDispatcher dispatcher,
        IRecipientResolver recipientResolver,
        IUserEmailResolver emails,
        IScribeRenderClient scribe,
        ITenantHostResolver hosts,
        IOptions<PortalOptions> portal,
        IRecipientLocale locales,
        ICorrelationContext correlation,
        ILogger<CloudConnectionStateChangedIntegrationEvent> logger,
        CancellationToken ct
    )
    {
        using (correlation.Push(Correlation.From(evt.CorrelationId, evt.EventId)))
        {
            if (NoticeOf(evt.Notice) is not { } notice || !HasTenant(evt, logger))
                return;

            var recipients = await OfficeAdminAlertSender.RecipientsAsync(
                evt.TenantId,
                CloudStoragePermissions.SettingsManage,
                recipientResolver,
                ct
            );
            if (recipients.Count == 0)
                return;

            var staffBase = TenantEmailLinks.StaffBase(await hosts.ResolveHostAsync(evt.TenantId, ct), portal.Value);
            var sender = new OfficeAdminAlertSender(dispatcher, emails, scribe, locales, correlation.CorrelationId);
            await sender.SendAsync(Alert(evt, notice, $"{staffBase.TrimEnd('/')}/storage"), recipients, ct);
        }
    }

    private sealed record Notice(string Kind, string EmailEventKey);

    private static Notice? NoticeOf(string? notice) =>
        notice switch
        {
            "Suspended" => new(NotificationKinds.ExternalDriveSuspended, SuspendedEmailKey),
            "GraceEnding" => new(NotificationKinds.ExternalDriveGraceEnding, GraceEndingEmailKey),
            "Revoked" => new(NotificationKinds.ExternalDriveRevoked, RevokedEmailKey),
            _ => null,
        };

    private static bool HasTenant(CloudConnectionStateChangedIntegrationEvent evt, ILogger logger)
    {
        if (evt.TenantId != Guid.Empty)
            return true;
        logger.LogWarning("External Drive notice {EventId} arrived without a tenant; ignored.", evt.EventId);
        return false;
    }

    private static OfficeAdminAlert Alert(
        CloudConnectionStateChangedIntegrationEvent evt,
        Notice notice,
        string storageUrl
    )
    {
        var provider = CloudConnectionReviewRequiredConsumer.ProviderName(evt.Provider);
        var variables = new Dictionary<string, object?> { ["provider_name"] = provider, ["storage_url"] = storageUrl };
        var parameters = new Dictionary<string, string> { ["provider"] = provider };
        if (evt.GraceEndsAtUtc is { } graceEnds)
        {
            variables["grace_ends_at"] = ScribeDates.Instant(graceEnds);
            parameters["graceEndsAt"] = graceEnds.ToString("O", CultureInfo.InvariantCulture);
        }

        return new OfficeAdminAlert(
            evt.TenantId,
            evt.EventId,
            SourceEventType,
            evt.OccurredOn,
            notice.Kind,
            notice.EmailEventKey,
            variables,
            parameters,
            evt.ConnectionId.ToString()
        );
    }
}
