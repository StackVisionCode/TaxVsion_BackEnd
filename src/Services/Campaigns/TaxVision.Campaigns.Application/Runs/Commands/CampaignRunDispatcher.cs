using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.Campaigns.Abstractions;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Application.Senders.Abstractions;
using TaxVision.Campaigns.Application.Unsubscribes;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.Runs.Commands;

/// <summary>Arma el fan-out del run: contenido por canal, remitente y un aviso por unidad, que sale después de guardar.</summary>
public sealed class CampaignRunDispatcher(
    ICampaignRepository campaigns,
    ISenderProfileRepository senderProfiles,
    IFreeChannelLimitsReader freeChannelPolicy,
    FreeChannelQuota quota,
    IEmailUnsubscribeRepository? unsubscribes = null,
    IOfficeFooterRefRepository? offices = null
)
{
    public Task<Campaign?> GetCampaignAsync(Guid tenantId, Guid campaignId, CancellationToken ct) =>
        campaigns.GetByIdAsync(tenantId, campaignId, ct);

    /// <summary>
    /// CMP-014/015: antes de despachar, la cuota de Push e In-App del run vuelve a reservarse con el mismo
    /// <c>OperationId</c> (si la reserva sigue viva no cambia nada; si venció, se reserva de nuevo). Sin cuota: un run
    /// manual devuelve <c>Campaign.Quota.Exceeded</c>; uno agendado deja ese canal <c>Skipped(quota_exceeded)</c>.
    /// </summary>
    public async Task<Result<FreeChannelQuotaMessages>> EnsureQuotaAsync(CampaignRun run, CancellationToken ct)
    {
        var reserved = await quota.ReserveAsync(run, manual: run.ScheduleId is null, ct);
        if (reserved.IsFailure)
            return Result.Failure<FreeChannelQuotaMessages>(reserved.Error);

        foreach (var channel in reserved.Value.Exceeded)
            run.SkipPendingUnits(channel, FreeCampaignChannels.QuotaExceededReason);
        return Result.Success(reserved.Value.Messages);
    }

    /// <summary>Pasa el run a despacho y arma un aviso por unidad, que sale después de guardar.</summary>
    public async Task<IReadOnlyList<CampaignDispatchRequestedIntegrationEvent>> StartDispatchingAsync(
        CampaignRun run,
        Campaign campaign,
        string? correlationId,
        CancellationToken ct
    )
    {
        run.MarkFundsReserved();

        // Resuelve el remitente (SenderRef opaco) por canal desde la selección de la campaña. Solo perfiles
        // Active cuentan; un canal sin selección va con SenderRef null (el ejecutor usa su default).
        var senderRefByChannel = await ResolveSenderRefsAsync(campaign, ct);
        // CMP-030: la ventana de frescura de la política viaja en cada dispatch Push; Notification la aplica.
        var freshness = (await freeChannelPolicy.GetAsync(ct)).DeviceFreshness;

        // Run.started y, si ya cerró al materializar, run.completed: salen de sus handlers de dominio.
        run.AnnounceStart();

        var pending = run.Recipients.Where(r => r.State == DispatchState.Pending).ToList();
        var notices = new CustomerNotices(run.Id, campaign, pending);
        // MAIL-02: token de baja por destinatario de correo y datos del pie, guardados con el run antes de publicar.
        var footer = await EmailFooterAsync(run, pending, ct);
        var dispatches = new List<CampaignDispatchRequestedIntegrationEvent>();
        foreach (var recipient in pending)
        {
            // Contenido POR CANAL: usa el override del canal si existe; si no, cae al Message/Subject base
            // (compatibilidad). Para Push el título viaja en Subject (el evento solo tiene Subject+Body).
            var (subject, body) = ResolveChannelContent(campaign, recipient.Channel);
            dispatches.Add(
                notices.Complete(
                    freshness,
                    new CampaignDispatchRequestedIntegrationEvent
                    {
                        TenantId = run.TenantId,
                        CorrelationId = correlationId,
                        CampaignId = run.CampaignId,
                        RunId = run.Id,
                        RecipientId = recipient.Id,
                        AttemptNo = recipient.AttemptNo,
                        DispatchId = recipient.DispatchId,
                        Channel = recipient.Channel.ToString(),
                        ContactRef = recipient.ContactRef,
                        Email = recipient.Email,
                        PhoneE164 = recipient.PhoneE164,
                        RecipientName = recipient.Name,
                        SenderRef = senderRefByChannel.GetValueOrDefault(recipient.Channel),
                        // Snapshot inmutable del contenido resuelto por canal (Scribe = fase posterior).
                        Subject = subject,
                        Body = body,
                        UnsubscribeToken = footer.TokenFor(recipient),
                        OfficeName = recipient.Channel == CampaignChannel.Email ? footer.Office?.OfficeName : null,
                        OfficePostalAddress =
                            recipient.Channel == CampaignChannel.Email ? footer.Office?.PostalAddress : null,
                    }
                )
            );
            run.MarkDispatched(recipient.Id);
        }

        return dispatches;
    }

    private sealed record EmailFooter(
        IReadOnlyDictionary<string, string> Tokens,
        TaxVision.Campaigns.Domain.Offices.OfficeFooterRef? Office
    )
    {
        public string? TokenFor(CampaignRecipient recipient) =>
            recipient.Channel == CampaignChannel.Email && recipient.Email is not null
                ? Tokens.GetValueOrDefault(recipient.Email)
                : null;
    }

    private async Task<EmailFooter> EmailFooterAsync(
        CampaignRun run,
        IReadOnlyList<CampaignRecipient> pending,
        CancellationToken ct
    )
    {
        var emails = pending
            .Where(r => r.Channel == CampaignChannel.Email && r.Email is not null)
            .Select(r => r.Email!)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (emails.Count == 0 || unsubscribes is null)
            return new EmailFooter(new Dictionary<string, string>(), null);
        var tokens = await UnsubscribeTokens.EnsureAsync(run.TenantId, emails, unsubscribes, DateTime.UtcNow, ct);
        var office = offices is null ? null : await offices.GetAsync(run.TenantId, ct);
        return new EmailFooter(tokens, office);
    }

    /// <summary>
    /// Resuelve (Subject, Body) para un canal: usa el <see cref="CampaignContent"/> propio del canal si existe
    /// (para Push el título se mapea a Subject, ya que el evento solo lleva Subject+Body), o cae al
    /// <c>Subject</c>/<c>Message</c> base de la campaña (compatibilidad con campañas sin contenido por canal).
    /// In-App manda su aviso ya validado.
    /// </summary>
    private static (string? Subject, string Body) ResolveChannelContent(Campaign campaign, CampaignChannel channel)
    {
        if (channel == CampaignChannel.InApp && campaign.InAppNoticeForDelivery() is { IsSuccess: true } inApp)
            return (inApp.Value.Title, inApp.Value.Body);
        var content = campaign.GetContentFor(channel);
        if (content is null)
            return (campaign.Subject, campaign.Message);
        return (content.Subject ?? content.Title, content.Body);
    }

    /// <summary>Mapa canal → <c>SenderRef</c> a partir de la selección de la campaña (solo perfiles Active).</summary>
    private async Task<IReadOnlyDictionary<CampaignChannel, string?>> ResolveSenderRefsAsync(
        Campaign campaign,
        CancellationToken ct
    )
    {
        if (campaign.Senders.Count == 0)
            return new Dictionary<CampaignChannel, string?>();

        var ids = campaign.Senders.Select(s => s.SenderProfileId).Distinct().ToList();
        var profiles = await senderProfiles.GetManyByIdsAsync(campaign.TenantId, ids, ct);
        var refById = profiles.Where(p => p.IsActive).ToDictionary(p => p.Id, p => p.SenderRef);

        var map = new Dictionary<CampaignChannel, string?>();
        foreach (var selection in campaign.Senders)
            if (refById.TryGetValue(selection.SenderProfileId, out var senderRef))
                map[selection.Channel] = senderRef;
        return map;
    }
}
