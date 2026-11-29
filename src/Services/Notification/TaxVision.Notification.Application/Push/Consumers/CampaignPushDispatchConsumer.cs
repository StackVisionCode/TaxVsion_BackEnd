using BuildingBlocks.Common;
using BuildingBlocks.Messaging;
using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Platform;
using Microsoft.Extensions.Options;
using TaxVision.Notification.Application.Abstractions;
using TaxVision.Notification.Application.Common;
using TaxVision.Notification.Application.Consumers;
using TaxVision.Notification.Application.Email.Sending.Campaign;
using TaxVision.Notification.Domain.Catalog;
using TaxVision.Notification.Domain.Emailing.Campaigns;
using TaxVision.Notification.Domain.Preferences;
using Wolverine.Attributes;

namespace TaxVision.Notification.Application.Push.Consumers;

/// <summary>
/// Ejecutor de canal <b>Push</b> del orquestador Campaigns. Consume <c>campaign.dispatch.requested.v1</c> filtrando
/// <c>Channel==Push</c> y responde <c>campaign.dispatch.result.v1</c>. Con <c>RecipientKind = Customer</c> el
/// <c>ContactRef</c> es el cliente y se resuelve su usuario de portal en esta oficina; sin <c>RecipientKind</c>
/// (evento anterior) es un <c>UserId</c>. El propósito elige el kind y su preferencia. Informa con la verdad: lo que no
/// sale vuelve <c>Skipped</c> con motivo, nunca <c>Accepted</c>. Una sola vez por <c>DispatchId</c>. SIN dinero.
/// </summary>
public static class CampaignPushDispatchConsumer
{
    public const string OutcomeUnknownReason = "outcome_unknown";

    // Un aviso de campaña pasado un día ya no sirve.
    private static readonly TimeSpan CampaignLifetime = TimeSpan.FromHours(24);

    // CMP-030: sin ventana en el dispatch (publicador anterior), 30 días sin actividad dejan fuera al dispositivo.
    private static readonly TimeSpan DefaultDeviceMaxIdle = TimeSpan.FromDays(30);

    // Comparte handler generado con el canal Email, que no lleva transacción. La reserva se guarda antes de enviar.
    [NonTransactional]
    public static async Task<CampaignDispatchResultIntegrationEvent?> Handle(
        DispatchCampaignMessage command,
        NotificationDispatcher dispatcher,
        IPlatformSettings platform,
        ICustomerPortalAccountProjectionRepository portalAccounts,
        ICampaignDispatchSendRepository sends,
        IUnitOfWork unitOfWork,
        IOptions<CampaignDispatchOptions> options,
        ICorrelationContext correlation,
        CancellationToken ct
    )
    {
        // Llega por el carril masivo (N8-03).
        var evt = command.Request;
        using (correlation.Push(Correlation.From(evt.CorrelationId ?? string.Empty, evt.EventId)))
        {
            if (!string.Equals(evt.Channel, "Push", StringComparison.OrdinalIgnoreCase))
                return null; // otro canal — no es lo nuestro

            var (userId, skipReason) = await ResolveRecipientAsync(evt, portalAccounts, ct);
            if (userId is not { } recipientUserId)
                return ToResult(evt, "Skipped", skipReason);

            var existing = await sends.FindAsync(evt.TenantId, evt.DispatchId, ct);
            if (existing is not null)
                return await ReplayAsync(evt, existing, unitOfWork, options.Value, ct);

            var send = CampaignDispatchSend.Reserve(evt.TenantId, evt.DispatchId, DateTime.UtcNow);
            await sends.AddAsync(send, ct);
            await unitOfWork.SaveChangesAsync(ct);

            var outcome = await dispatcher.DispatchPushAsync(BuildRequest(evt, recipientUserId, platform), ct);
            return await RecordAsync(evt, send, outcome, unitOfWork);
        }
    }

    /// <summary>Usuario de portal del cliente en esta oficina, o el motivo por el que no hay a quién enviar.</summary>
    private static async Task<(Guid? UserId, string? SkipReason)> ResolveRecipientAsync(
        CampaignDispatchRequestedIntegrationEvent evt,
        ICustomerPortalAccountProjectionRepository portalAccounts,
        CancellationToken ct
    )
    {
        if (!string.Equals(evt.RecipientKind, "Customer", StringComparison.OrdinalIgnoreCase))
            return Guid.TryParse(evt.ContactRef, out var legacyUserId) && legacyUserId != Guid.Empty
                ? (legacyUserId, null)
                : (null, "push_requires_user_id");

        if (!Guid.TryParse(evt.ContactRef, out var customerId) || customerId == Guid.Empty)
            return (null, "no_customer_account");
        var portalUserId = await portalAccounts.GetActivePortalUserIdAsync(evt.TenantId, customerId, ct);
        return portalUserId is { } id ? (id, null) : (null, "no_portal_account");
    }

    private static PushDispatchRequest BuildRequest(
        CampaignDispatchRequestedIntegrationEvent evt,
        Guid userId,
        IPlatformSettings platform
    )
    {
        var isOfficeUpdate = IsOfficeUpdate(evt.Purpose);
        var kind = isOfficeUpdate ? NotificationKinds.CampaignOfficeUpdate : NotificationKinds.CampaignPromotion;
        var category = isOfficeUpdate ? NotificationCategory.OfficeUpdates : NotificationCategory.Promotions;
        // Personalización sin correo ni teléfono: el aviso se ve en la pantalla bloqueada.
        var title = CampaignPersonalization.RenderForPush(evt.Subject, evt.RecipientName);
        var data = new Dictionary<string, string>
        {
            ["kind"] = kind,
            ["tenantId"] = evt.TenantId.ToString(),
            ["recipientUserId"] = userId.ToString(),
        };
        if (!string.IsNullOrWhiteSpace(evt.ActionPath))
            data["actionPath"] = evt.ActionPath;

        return new PushDispatchRequest(
            evt.TenantId,
            userId,
            string.IsNullOrWhiteSpace(title) ? platform.Current.BrandName : title,
            CampaignPersonalization.RenderForPush(evt.Body, evt.RecipientName) ?? string.Empty,
            category,
            kind,
            kind,
            RelatedEventId: null,
            CorrelationId: evt.CorrelationId,
            Data: data,
            Tag: evt.CollapseKey,
            TimeToLive: LifetimeOf(evt),
            Priority: PushPriority.Normal,
            DeviceMaxIdle: evt.DeviceMaxIdleDays is { } days ? TimeSpan.FromDays(days) : DefaultDeviceMaxIdle,
            RequireAppAccess: true
        );
    }

    // 24 h o lo que le quede al aviso, lo menor. Vencido: FCM lo entrega ahora o lo descarta.
    private static TimeSpan LifetimeOf(CampaignDispatchRequestedIntegrationEvent evt)
    {
        if (evt.ExpiresAtUtc is not { } expiresAt)
            return CampaignLifetime;
        var left = expiresAt - DateTime.UtcNow;
        return left < TimeSpan.Zero ? TimeSpan.Zero
            : left < CampaignLifetime ? left
            : CampaignLifetime;
    }

    private static async Task<CampaignDispatchResultIntegrationEvent> RecordAsync(
        CampaignDispatchRequestedIntegrationEvent evt,
        CampaignDispatchSend send,
        PushDispatchOutcome outcome,
        IUnitOfWork unitOfWork
    )
    {
        var now = DateTime.UtcNow;
        var (status, reason) = Classify(evt, outcome);
        switch (status)
        {
            case "Accepted":
                send.MarkAccepted(null, now);
                break;
            case "Skipped":
                send.MarkSkipped(reason!, now);
                break;
            default:
                send.MarkFailed(reason, now);
                break;
        }
        // El proveedor ya contestó: el resultado se guarda aunque se cancele el mensaje.
        await unitOfWork.SaveChangesAsync(CancellationToken.None);
        return ToResult(evt, status, reason, outcome.DevicesAttempted, outcome.DevicesAccepted);
    }

    private static (string Status, string? Reason) Classify(
        CampaignDispatchRequestedIntegrationEvent evt,
        PushDispatchOutcome outcome
    ) =>
        outcome switch
        {
            { Suppressed: DeliveryGateDecision.RecipientInactive } => ("Skipped", "user_inactive"),
            { Suppressed: DeliveryGateDecision.PreferenceOff } => ("Skipped", PreferenceOffReason(evt.Purpose)),
            { Error: null } => ("Accepted", null),
            { Error.Code: "Notification.NoPushDevices" } => ("Skipped", PushDispatch.NoDeviceReason),
            { Error.Code: PushErrorCodes.TokenInvalid } => ("Failed", "token_invalid"),
            _ => ("Failed", outcome.Error!.Code),
        };

    // El mismo DispatchId en otro sobre: devuelve lo que ya pasó, sin volver a enviar.
    private static async Task<CampaignDispatchResultIntegrationEvent> ReplayAsync(
        CampaignDispatchRequestedIntegrationEvent evt,
        CampaignDispatchSend existing,
        IUnitOfWork unitOfWork,
        CampaignDispatchOptions options,
        CancellationToken ct
    )
    {
        switch (existing.Status)
        {
            case CampaignDispatchSendStatus.Accepted:
                return ToResult(evt, "Accepted", null);
            case CampaignDispatchSendStatus.Skipped:
                return ToResult(evt, "Skipped", existing.FailureReason);
            case CampaignDispatchSendStatus.Failed:
                return ToResult(evt, "Failed", existing.FailureReason);
        }

        if (DateTime.UtcNow - existing.CreatedAtUtc < options.OutcomeUnknownAfter)
            throw new DependencyNotReadyException(
                nameof(CampaignDispatchSend),
                $"Dispatch {evt.DispatchId} has no result yet."
            );

        existing.MarkFailed(OutcomeUnknownReason, DateTime.UtcNow);
        await unitOfWork.SaveChangesAsync(ct);
        return ToResult(evt, "Failed", OutcomeUnknownReason);
    }

    private static bool IsOfficeUpdate(string? purpose) =>
        string.Equals(purpose, "OfficeUpdate", StringComparison.OrdinalIgnoreCase);

    private static string PreferenceOffReason(string? purpose) =>
        IsOfficeUpdate(purpose) ? "office_updates_push_off" : "promotions_push_off";

    private static CampaignDispatchResultIntegrationEvent ToResult(
        CampaignDispatchRequestedIntegrationEvent evt,
        string outcome,
        string? reason,
        int? devicesAttempted = null,
        int? devicesAccepted = null
    ) =>
        new()
        {
            TenantId = evt.TenantId,
            CorrelationId = evt.CorrelationId,
            CampaignId = evt.CampaignId,
            RunId = evt.RunId,
            DispatchId = evt.DispatchId,
            Outcome = outcome,
            ProviderRef = null,
            Reason = reason,
            DevicesAttempted = devicesAttempted,
            DevicesAccepted = devicesAccepted,
        };
}
