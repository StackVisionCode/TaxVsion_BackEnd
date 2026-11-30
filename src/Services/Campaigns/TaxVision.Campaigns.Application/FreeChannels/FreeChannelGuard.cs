using BuildingBlocks.Results;
using BuildingBlocks.TimeZones;
using Microsoft.Extensions.Logging;
using TaxVision.Campaigns.Application.Campaigns.Channels;
using TaxVision.Campaigns.Application.ChannelControl.Abstractions;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Application.Scheduling.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Scheduling;

namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>
/// Límites técnicos de Push e In-App (CMP-016/017/019) con los valores de la política de plataforma. El canal
/// restringido siempre se aplica; los topes (horas silenciosas, concurrencia, tope por destinatario, recurrencia)
/// siguen el modo de la política: en <c>Measure</c> se registra lo que habrían hecho y el envío no cambia.
/// </summary>
public sealed class FreeChannelGuard(
    ICampaignRunRepository runs,
    ICampaignChannelControlRepository controls,
    IOfficeTimeZone zones,
    CampaignChannelAvailability availability,
    IFreeChannelLimitsReader policy,
    IFreeChannelEntitlementsReader entitlements,
    FreeChannelQuota quota,
    TimeProvider clock,
    ILogger<FreeChannelGuard> logger
)
{
    private static readonly CampaignChannel[] Channels = [CampaignChannel.Push, CampaignChannel.InApp];

    /// <summary>Unidades del run después de los límites, o el motivo por el que no se abre.</summary>
    public async Task<Result<IReadOnlyCollection<RunRecipientDraft>>> ApplyAsync(
        OpenCampaignRunCommand command,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        // Interruptores de plataforma primero: aplica a todo camino que abre un run.
        var usable = await availability.ApplyToAsync(command.Units, manual: command.Slot is null, ct);
        if (usable.IsFailure)
            return usable;
        var units = await SkipBlockedChannelsAsync(command, usable.Value, now, ct);
        if (units.IsFailure || !HasPending(units.Value, FreeCampaignChannels.All))
            return units;

        var limits = await policy.GetAsync(ct);
        var zone = await zones.ResolveAsync(command.TenantId, ct);
        var allowed = CheckQuietHours(command, units.Value, limits, now, zone);
        if (allowed.IsSuccess)
            allowed = await CheckConcurrencyAsync(command.TenantId, limits, ct);
        if (allowed.IsFailure)
            return Result.Failure<IReadOnlyCollection<RunRecipientDraft>>(allowed.Error);

        return Result.Success(
            await CapRecipientsAsync(command.TenantId, units.Value, limits, FrequencyWindow.At(now, zone), ct)
        );
    }

    /// <summary>
    /// CMP-014/015: reserva la cuota del mes de cada canal con el Id del run ya armado (ver
    /// <see cref="FreeChannelQuota.ReserveAsync"/>).
    /// </summary>
    public Task<Result<FreeChannelQuotaReservation>> ReserveQuotaAsync(
        CampaignRun run,
        bool manual,
        CancellationToken ct
    ) => quota.ReserveAsync(run, manual, ct);

    /// <summary>
    /// Vista previa: lo que la apertura dejaría fuera, sin abrir nada (canal restringido y, si se aplica, el tope por
    /// destinatario). No registra métricas: todavía nadie envió.
    /// </summary>
    public async Task<IReadOnlyCollection<RunRecipientDraft>> PreviewAsync(
        Guid tenantId,
        IReadOnlyCollection<RunRecipientDraft> units,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        foreach (var channel in Channels)
            if (HasPending(units, channel) && await BlockingControlAsync(tenantId, channel, now, ct) is not null)
                units = Skip(units, unit => unit.Channel == channel, FreeCampaignChannels.ChannelBlockedReason);
        if (!HasPending(units, FreeCampaignChannels.All))
            return units;

        var limits = await policy.GetAsync(ct);
        if (!limits.Enforces)
            return units;
        var window = FrequencyWindow.At(now, await zones.ResolveAsync(tenantId, ct));
        var capped = await FindCappedAsync(tenantId, units, limits, window, ct);
        return capped.Count == 0
            ? units
            : Skip(
                units,
                unit => capped.Contains((unit.ContactRef, unit.Channel)),
                FreeCampaignChannels.FrequencyCapReason
            );
    }

    /// <summary>Agendado: hasta cuándo espera un slot con Push dentro de las horas silenciosas. Null = sale ahora.</summary>
    public async Task<DateTime?> QuietHoursDeferralAsync(
        Guid tenantId,
        CampaignChannel channels,
        DateTime slotUtc,
        CancellationToken ct
    )
    {
        if (!(await availability.UsableAsync(channels, ct)).HasFlag(CampaignChannel.Push))
            return null;
        var limits = await policy.GetAsync(ct);
        var opening = limits.PushQuietHours.NextOpening(slotUtc, await zones.ResolveAsync(tenantId, ct));
        if (opening is not { } until)
            return null;
        Record("quiet_hours", limits, tenantId, $"scheduled push deferred to {until:o}", 1);
        return limits.Enforces ? until : null;
    }

    /// <summary>
    /// Recurrencia mínima de la política para un agendado nuevo y los canales a los que se aplica (ninguno mientras
    /// se mide).
    /// </summary>
    public async Task<(CampaignChannel Channels, MinimumRecurrence Minimum)> RecurrenceRuleAsync(
        Guid tenantId,
        CampaignChannel channels,
        RecurrenceFrequency frequency,
        int? intervalMinutes,
        CancellationToken ct
    )
    {
        var limits = await policy.GetAsync(ct);
        if (!limits.MinimumRecurrence.IsViolatedBy(frequency, intervalMinutes, channels))
            return (channels, limits.MinimumRecurrence);
        Record("recurrence_too_short", limits, tenantId, $"{frequency} every {intervalMinutes} min", 1);
        return (limits.Enforces ? channels : CampaignChannel.None, limits.MinimumRecurrence);
    }

    // Manual en un canal restringido → error; agendado → solo ese canal queda Skipped(channel_blocked).
    private async Task<Result<IReadOnlyCollection<RunRecipientDraft>>> SkipBlockedChannelsAsync(
        OpenCampaignRunCommand command,
        IReadOnlyCollection<RunRecipientDraft> units,
        DateTime now,
        CancellationToken ct
    )
    {
        foreach (var channel in Channels)
        {
            if (!HasPending(units, channel))
                continue;
            var control = await BlockingControlAsync(command.TenantId, channel, now, ct);
            if (control is null)
                continue;
            if (command.Slot is null)
                return Result.Failure<IReadOnlyCollection<RunRecipientDraft>>(
                    CampaignErrors.ChannelBlocked(
                        channel,
                        control.EffectiveState(now).ToString(),
                        control.BlockedUntilUtc
                    )
                );
            units = Skip(units, unit => unit.Channel == channel, FreeCampaignChannels.ChannelBlockedReason);
        }
        return Result.Success(units);
    }

    private async Task<CampaignChannelControl?> BlockingControlAsync(
        Guid tenantId,
        CampaignChannel channel,
        DateTime now,
        CancellationToken ct
    )
    {
        var control = await controls.GetAsync(tenantId, channel, ct);
        return control is not null && control.BlocksNewRuns(now) ? control : null;
    }

    // Solo el envío manual: el agendado ya se aplazó en ScheduledRunOpener.
    private Result CheckQuietHours(
        OpenCampaignRunCommand command,
        IReadOnlyCollection<RunRecipientDraft> units,
        FreeChannelLimits limits,
        DateTime now,
        ResolvedTimeZone zone
    )
    {
        if (command.Slot is not null || !HasPending(units, CampaignChannel.Push))
            return Result.Success();
        return limits.PushQuietHours.NextOpening(now, zone) is { } opensAt
            ? Limit(
                "quiet_hours",
                limits,
                command.TenantId,
                $"opens at {opensAt:o}",
                CampaignErrors.PushQuietHours(opensAt)
            )
            : Result.Success();
    }

    // CMP-018: el tope sale de la foto de derechos (excepción hasta 5); su modo sigue a la política.
    private async Task<Result> CheckConcurrencyAsync(Guid tenantId, FreeChannelLimits limits, CancellationToken ct)
    {
        await runs.LockFreeChannelOpeningsAsync(tenantId, ct);
        var max = (await entitlements.GetAsync(tenantId, ct)).MaxConcurrentRuns;
        var open = await runs.CountOpenFreeChannelRunsAsync(tenantId, ct);
        return FreeChannelConcurrency.AllowsAnother(open, max)
            ? Result.Success()
            : Limit("concurrency", limits, tenantId, $"{open} open runs", CampaignErrors.ConcurrencyExceededFor(max));
    }

    // Un cliente sobre el tope del canal se omite; los demás siguen.
    private async Task<IReadOnlyCollection<RunRecipientDraft>> CapRecipientsAsync(
        Guid tenantId,
        IReadOnlyCollection<RunRecipientDraft> units,
        FreeChannelLimits limits,
        FrequencyWindow window,
        CancellationToken ct
    )
    {
        var capped = await FindCappedAsync(tenantId, units, limits, window, ct);
        if (capped.Count == 0)
            return units;
        Record(
            FreeCampaignChannels.FrequencyCapReason,
            limits,
            tenantId,
            $"{capped.Count} recipients over the cap",
            capped.Count
        );
        return limits.Enforces
            ? Skip(
                units,
                unit => capped.Contains((unit.ContactRef, unit.Channel)),
                FreeCampaignChannels.FrequencyCapReason
            )
            : units;
    }

    // Clientes que ya recibieron el tope del canal en la ventana (consulta agregada por canal).
    private async Task<HashSet<(string ContactRef, CampaignChannel Channel)>> FindCappedAsync(
        Guid tenantId,
        IReadOnlyCollection<RunRecipientDraft> units,
        FreeChannelLimits limits,
        FrequencyWindow window,
        CancellationToken ct
    )
    {
        var capped = new HashSet<(string ContactRef, CampaignChannel Channel)>();
        foreach (var channel in Channels)
        {
            var refs = units
                .Where(unit => unit.Channel == channel && unit.SkipReason is null)
                .Select(unit => unit.ContactRef)
                .Distinct(StringComparer.Ordinal)
                .ToList();
            if (refs.Count == 0)
                continue;
            var cap = limits.CapFor(channel)!;
            var sent = await runs.CountRecentSendsAsync(tenantId, channel, refs, window, ct);
            foreach (var (contactRef, count) in sent)
                if (cap.IsReachedBy(count))
                    capped.Add((contactRef, channel));
        }
        return capped;
    }

    private Result Limit(string limit, FreeChannelLimits limits, Guid tenantId, string detail, Error error)
    {
        Record(limit, limits, tenantId, detail, 1);
        return limits.Enforces ? Result.Failure(error) : Result.Success();
    }

    private void Record(string limit, FreeChannelLimits limits, Guid tenantId, string detail, int count)
    {
        CampaignsMetrics.RecordFreeChannelLimit(limit, limits.Mode.ToString(), count);
        logger.LogInformation(
            "Free channel limit {Limit} hit in {Mode} mode for tenant {TenantId}: {Detail}",
            limit,
            limits.Mode,
            tenantId,
            detail
        );
    }

    private static bool HasPending(IReadOnlyCollection<RunRecipientDraft> units, CampaignChannel channels) =>
        units.Any(unit => (unit.Channel & channels) != CampaignChannel.None && unit.SkipReason is null);

    private static IReadOnlyCollection<RunRecipientDraft> Skip(
        IReadOnlyCollection<RunRecipientDraft> units,
        Func<RunRecipientDraft, bool> applies,
        string reason
    ) =>
        units
            .Select(unit => unit.SkipReason is null && applies(unit) ? unit with { SkipReason = reason } : unit)
            .ToList();
}
