using BuildingBlocks.Domain;

namespace TaxVision.Notification.Domain.Emailing.Campaigns;

public enum CampaignDispatchSendStatus
{
    /// <summary>Se va a llamar al proveedor, o ya se llamó y el resultado no quedó registrado.</summary>
    Reserved,
    Accepted,
    Failed,

    /// <summary>No correspondía enviar (Push: preferencia apagada, sin dispositivo, usuario inactivo).</summary>
    Skipped,
}

/// <summary>
/// Un envío de campaña por <c>DispatchId</c> (NOT-09). El inbox deduplica por id de mensaje: si el mismo DispatchId
/// llega en otro sobre, esta fila impide el segundo envío. <see cref="CampaignDispatchSendStatus.Reserved"/> sin
/// resultado nunca se reenvía.
/// </summary>
public sealed class CampaignDispatchSend : TenantEntity
{
    public const int DispatchIdMaxLength = 80;
    public const int ProviderMessageIdMaxLength = 200;
    public const int FailureReasonMaxLength = 200;

    private CampaignDispatchSend() { }

    public string DispatchId { get; private set; } = default!;
    public CampaignDispatchSendStatus Status { get; private set; }
    public string? ProviderMessageId { get; private set; }
    public string? FailureReason { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? CompletedAtUtc { get; private set; }

    /// <summary>In-App: campaña y run de la unidad, para informar un rechazo posterior de Communication.</summary>
    public Guid? CampaignId { get; private set; }

    /// <inheritdoc cref="CampaignId"/>
    public Guid? RunId { get; private set; }

    /// <summary>Motivo con el que Campaigns ve un aviso In-App que Communication rechazó.</summary>
    public const string ContentRejectedReason = "content_rejected";

    public static CampaignDispatchSend Reserve(Guid tenantId, string dispatchId, DateTime nowUtc)
    {
        var send = new CampaignDispatchSend
        {
            DispatchId = dispatchId,
            Status = CampaignDispatchSendStatus.Reserved,
            CreatedAtUtc = nowUtc,
        };
        send.SetTenant(tenantId);
        return send;
    }

    /// <summary>Reserva de un aviso In-App: guarda la campaña y el run para poder informar un rechazo tardío.</summary>
    public static CampaignDispatchSend ReserveInApp(
        Guid tenantId,
        string dispatchId,
        Guid campaignId,
        Guid runId,
        DateTime nowUtc
    )
    {
        var send = Reserve(tenantId, dispatchId, nowUtc);
        send.CampaignId = campaignId;
        send.RunId = runId;
        return send;
    }

    /// <summary>
    /// Communication rechazó el aviso ya aceptado: pasa a <c>Failed(content_rejected)</c>. Solo una vez y solo desde
    /// <see cref="CampaignDispatchSendStatus.Accepted"/>; devuelve si cambió.
    /// </summary>
    public bool RejectContent(DateTime nowUtc)
    {
        if (Status != CampaignDispatchSendStatus.Accepted)
            return false;
        MarkFailed(ContentRejectedReason, nowUtc);
        return true;
    }

    public void MarkAccepted(string? providerMessageId, DateTime nowUtc)
    {
        Status = CampaignDispatchSendStatus.Accepted;
        ProviderMessageId = Fit(providerMessageId, ProviderMessageIdMaxLength);
        CompletedAtUtc = nowUtc;
    }

    public void MarkFailed(string? reason, DateTime nowUtc)
    {
        Status = CampaignDispatchSendStatus.Failed;
        FailureReason = Fit(reason, FailureReasonMaxLength);
        CompletedAtUtc = nowUtc;
    }

    /// <summary>No se envió por una regla (no un fallo): el motivo queda en <see cref="FailureReason"/>.</summary>
    public void MarkSkipped(string reason, DateTime nowUtc)
    {
        Status = CampaignDispatchSendStatus.Skipped;
        FailureReason = Fit(reason, FailureReasonMaxLength);
        CompletedAtUtc = nowUtc;
    }

    private static string? Fit(string? value, int maxLength) =>
        value is { Length: > 0 } && value.Length > maxLength ? value[..maxLength] : value;
}
