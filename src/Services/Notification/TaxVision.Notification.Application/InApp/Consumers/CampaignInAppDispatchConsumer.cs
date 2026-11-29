using BuildingBlocks.Common;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Application.Email.Sending.Campaign;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Emailing.Campaigns;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Domain.Preferences;
using Wolverine.Attributes;

namespace TaxVision.Notification.Application.InApp.Consumers;

/// <summary>
/// Ejecutor de canal <b>In-App</b> del orquestador Campaigns. Consume <c>campaign.dispatch.requested.v1</c> filtrando
/// <c>Channel==InApp</c> y deja un aviso en la bandeja del usuario de portal del cliente (vía Communication). El
/// propósito elige el kind y su preferencia; el texto es el del autor, personalizado solo con el nombre. El
/// <c>SourceEventId</c> sale de <c>RunId|CustomerId|InApp</c>: un reintento nunca crea dos avisos. Informa con la
/// verdad: lo que no sale vuelve <c>Skipped</c> con motivo. SIN dinero.
/// </summary>
public static class CampaignInAppDispatchConsumer
{
    public const string ContextActionKey = "campaignAction";
    private const string SourceEventType = "campaign.dispatch.requested.v1";

    // Comparte handler generado con Email y Push, que no llevan transacción. La reserva se guarda antes de publicar.
    [NonTransactional]
    public static async Task<CampaignDispatchResultIntegrationEvent?> Handle(
        DispatchCampaignMessage command,
        NotificationDispatcher dispatcher,
        IPlatformSettings platform,
        ICustomerPortalAccountProjectionRepository portalAccounts,
        ITenantAppAccess appAccess,
        ICampaignDispatchSendRepository sends,
        IUnitOfWork unitOfWork,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        var evt = command.Request;
        using (correlation.Push(Correlation.From(evt.CorrelationId ?? string.Empty, evt.EventId)))
        {
            if (!string.Equals(evt.Channel, "InApp", StringComparison.OrdinalIgnoreCase))
                return null; // otro canal — no es lo nuestro

            var existing = await sends.FindAsync(evt.TenantId, evt.DispatchId, ct);
            if (Replay(evt, existing) is { } replayed)
                return replayed;

            var (recipient, skipReason) = await ResolveRecipientAsync(evt, portalAccounts, appAccess, ct);
            if (recipient is not { } target)
                return ToResult(evt, "Skipped", skipReason);

            var send = existing ?? await ReserveAsync(evt, sends, unitOfWork, ct);
            var notice = BuildNotice(evt, target, platform);
            var outcome = await PublishAsync(evt, notice, dispatcher, ct);
            return await RecordAsync(evt, send, notice.SourceEventId, outcome, unitOfWork);
        }
    }

    private sealed record Recipient(Guid CustomerId, Guid UserId);

    // Gate (usuario activo y preferencia por propósito), log y evento a Communication.
    private static Task<InAppDispatchOutcome> PublishAsync(
        CampaignDispatchRequestedIntegrationEvent evt,
        InAppNotificationRequest notice,
        NotificationDispatcher dispatcher,
        CancellationToken ct
    ) =>
        dispatcher.RecordInAppWithOutcomeAsync(
            evt.TenantId,
            NotificationRecipient.ForUser(notice.RecipientUserId),
            notice.FallbackTitle,
            CategoryOf(evt.Purpose),
            notice.Kind,
            notice.SourceEventId,
            evt.CorrelationId,
            notice.RecipientUserId,
            notice,
            ct
        );

    // Resultado ya guardado: se repite sin volver a publicar. Una reserva sin resultado se reintenta: el mismo
    // SourceEventId no crea un segundo aviso.
    private static CampaignDispatchResultIntegrationEvent? Replay(
        CampaignDispatchRequestedIntegrationEvent evt,
        CampaignDispatchSend? existing
    ) =>
        existing?.Status switch
        {
            CampaignDispatchSendStatus.Accepted => ToResult(evt, "Accepted", null, existing.ProviderMessageId),
            CampaignDispatchSendStatus.Skipped => ToResult(evt, "Skipped", existing.FailureReason),
            CampaignDispatchSendStatus.Failed => ToResult(evt, "Failed", existing.FailureReason),
            _ => null,
        };

    /// <summary>Usuario de portal del cliente en esta oficina con acceso a portal o app, o el motivo para no enviar.</summary>
    private static async Task<(Recipient? Recipient, string? SkipReason)> ResolveRecipientAsync(
        CampaignDispatchRequestedIntegrationEvent evt,
        ICustomerPortalAccountProjectionRepository portalAccounts,
        ITenantAppAccess appAccess,
        CancellationToken ct
    )
    {
        if (
            !string.Equals(evt.RecipientKind, "Customer", StringComparison.OrdinalIgnoreCase)
            || !Guid.TryParse(evt.ContactRef, out var customerId)
            || customerId == Guid.Empty
        )
            return (null, "no_customer_account");

        var userId = await portalAccounts.GetActivePortalUserIdAsync(evt.TenantId, customerId, ct);
        if (userId is not { } portalUserId)
            return (null, "no_portal_account");

        // El aviso se ve en el portal o en la app: basta con una de las dos.
        var reachable =
            await appAccess.HasAccessAsync(evt.TenantId, PushPlatformAccess.ClientPortal, ct)
            || await appAccess.HasAccessAsync(evt.TenantId, PushPlatformAccess.ClientMobile, ct);
        return reachable ? (new Recipient(customerId, portalUserId), null) : (null, "app_access_unavailable");
    }

    private static async Task<CampaignDispatchSend> ReserveAsync(
        CampaignDispatchRequestedIntegrationEvent evt,
        ICampaignDispatchSendRepository sends,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var send = CampaignDispatchSend.ReserveInApp(
            evt.TenantId,
            evt.DispatchId,
            evt.CampaignId,
            evt.RunId,
            DateTime.UtcNow
        );
        await sends.AddAsync(send, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return send;
    }

    // Título y cuerpo literales del autor; el nombre es la única variable que se llena.
    private static InAppNotificationRequest BuildNotice(
        CampaignDispatchRequestedIntegrationEvent evt,
        Recipient recipient,
        IPlatformSettings platform
    )
    {
        var title = CampaignPersonalization.RenderForPush(evt.Subject, evt.RecipientName);
        var context = new Dictionary<string, string>();
        if (!string.IsNullOrWhiteSpace(evt.InAppAction))
            context[ContextActionKey] = evt.InAppAction;

        return new InAppNotificationRequest(
            IsOfficeUpdate(evt.Purpose) ? NotificationKinds.CampaignOfficeUpdate : NotificationKinds.CampaignPromotion,
            recipient.UserId,
            CampaignInAppNoticeId.For(evt.RunId, recipient.CustomerId),
            SourceEventType,
            DateTime.UtcNow,
            string.IsNullOrWhiteSpace(title) ? platform.Current.BrandName : title,
            CampaignPersonalization.RenderForPush(evt.Body, evt.RecipientName),
            ResourceId: evt.CampaignId.ToString(),
            ResourceContext: context,
            ExpiresAtUtc: evt.ExpiresAtUtc
        );
    }

    private static async Task<CampaignDispatchResultIntegrationEvent> RecordAsync(
        CampaignDispatchRequestedIntegrationEvent evt,
        CampaignDispatchSend send,
        Guid noticeId,
        InAppDispatchOutcome outcome,
        IUnitOfWork unitOfWork
    )
    {
        var now = DateTime.UtcNow;
        var (status, reason) = Classify(evt, outcome);
        if (status == "Accepted")
            send.MarkAccepted(noticeId.ToString(), now);
        else if (status == "Skipped")
            send.MarkSkipped(reason!, now);
        else
            send.MarkFailed(reason, now);
        // El aviso ya salió: el resultado se guarda aunque se cancele el mensaje.
        await unitOfWork.SaveChangesAsync(CancellationToken.None);
        return ToResult(evt, status, reason, status == "Accepted" ? send.ProviderMessageId : null);
    }

    private static (string Status, string? Reason) Classify(
        CampaignDispatchRequestedIntegrationEvent evt,
        InAppDispatchOutcome outcome
    ) =>
        outcome switch
        {
            { Decision: DeliveryGateDecision.RecipientInactive } => ("Skipped", "user_inactive"),
            { Decision: DeliveryGateDecision.PreferenceOff } => ("Skipped", PreferenceOffReason(evt.Purpose)),
            { Published: true } => ("Accepted", null),
            _ => ("Failed", InAppDispatch.KindNotInCatalog),
        };

    private static bool IsOfficeUpdate(string? purpose) =>
        string.Equals(purpose, "OfficeUpdate", StringComparison.OrdinalIgnoreCase);

    // Sin propósito (campaña anterior) cuenta como promoción: solo llega a quien no la apagó.
    private static NotificationCategory CategoryOf(string? purpose) =>
        IsOfficeUpdate(purpose) ? NotificationCategory.OfficeUpdates : NotificationCategory.Promotions;

    private static string PreferenceOffReason(string? purpose) =>
        IsOfficeUpdate(purpose) ? "office_updates_inapp_off" : "promotions_inapp_off";

    private static CampaignDispatchResultIntegrationEvent ToResult(
        CampaignDispatchRequestedIntegrationEvent evt,
        string outcome,
        string? reason,
        string? providerRef = null
    ) =>
        new()
        {
            TenantId = evt.TenantId,
            CorrelationId = evt.CorrelationId,
            CampaignId = evt.CampaignId,
            RunId = evt.RunId,
            DispatchId = evt.DispatchId,
            Outcome = outcome,
            ProviderRef = providerRef,
            Reason = reason,
        };
}
