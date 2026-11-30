using BuildingBlocks.Common;
using BuildingBlocks.Quotas;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Application.Scheduling.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;

namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>
/// Cuota gratuita del mes de Push e In-App sobre el libro común (CMP-014/015): reserva al abrir el run
/// (<c>RunId:canal</c>), una confirmación al cerrar con los aceptados y liberación si el run se rechaza. El límite sale
/// de la foto de derechos en cada operación y el modo, de la política de plataforma: en <c>Measure</c> cuenta siempre y
/// solo registra lo que habría denegado.
/// </summary>
public sealed class FreeChannelQuota(
    IQuotaLedger ledger,
    IFreeChannelEntitlementsReader entitlements,
    IOfficeTimeZone zones,
    IFreeChannelLimitsReader policy,
    FreeChannelUsageThrottle throttle,
    ICorrelationContext correlation,
    IOptions<FreeChannelQuotaOptions> options,
    TimeProvider clock,
    ILogger<FreeChannelQuota> logger
)
{
    private static readonly CampaignChannel[] Channels = [CampaignChannel.Push, CampaignChannel.InApp];
    private static readonly string OperationMismatchCode = QuotaErrors.OperationMismatch("key", "operation").Code;

    public static string OperationIdFor(Guid runId, CampaignChannel channel) => $"{runId:D}:{channel}";

    /// <summary>
    /// Reserva las unidades de cada canal que salen. Manual sin cuota → <c>Campaign.Quota.Exceeded</c> y nada queda
    /// reservado; agendado sin cuota → el canal vuelve en <see cref="FreeChannelQuotaReservation.Exceeded"/>.
    /// </summary>
    public async Task<Result<FreeChannelQuotaReservation>> ReserveAsync(
        CampaignRun run,
        bool manual,
        CancellationToken ct
    )
    {
        var context = await ContextAsync(run.TenantId, ct);
        var reserved = new List<FreeChannelUsageChange>();
        var exceeded = new List<CampaignChannel>();
        foreach (var channel in Channels)
        {
            var needed = PendingUnits(run, channel);
            if (needed == 0)
                continue;
            var outcome = await ReserveChannelAsync(run, channel, needed, context, ct);
            // La reserva sigue viva con otro período (el run se retoma en el mes siguiente): ya cuenta.
            if (outcome.IsFailure && outcome.Error.Code == OperationMismatchCode)
                continue;
            if (outcome.IsSuccess && outcome.Value.IsAllowed)
            {
                AddReserved(reserved, channel, needed, outcome.Value, context);
                continue;
            }

            if (outcome.IsSuccess && !manual)
            {
                exceeded.Add(channel);
                continue;
            }

            await ReleaseReservedAsync(run, reserved, ct);
            return Result.Failure<FreeChannelQuotaReservation>(
                outcome.IsFailure ? outcome.Error : ExceededError(channel, needed, outcome.Value, context)
            );
        }

        // Una reserva repetida (mismo run, todavía viva) no cambió el contador: no hay nada que publicar.
        var messages = FreeChannelUsageSignals.For(
            run.TenantId,
            reserved.FindAll(change => change.ConsumedBefore != change.Usage.Consumed),
            context.Enforces,
            throttle,
            correlation.CorrelationId
        );
        return Result.Success(new FreeChannelQuotaReservation(exceeded, messages));
    }

    /// <summary>Cierre del run: confirma los aceptados de cada canal y libera el resto. Repetirlo no cambia nada.</summary>
    public async Task<FreeChannelQuotaMessages> CommitAsync(
        Guid tenantId,
        Guid runId,
        IReadOnlyDictionary<CampaignChannel, int> accepted,
        CancellationToken ct
    )
    {
        var context = await ContextAsync(tenantId, ct);
        var changes = new List<FreeChannelUsageChange>();
        foreach (var channel in Channels)
        {
            var key = FreeChannelEntitlementKeys.QuotaKeyFor(channel)!;
            var operationId = OperationIdFor(runId, channel);
            var committed = await ledger.CommitAsync(
                tenantId,
                key,
                operationId,
                accepted.GetValueOrDefault(channel),
                ct
            );
            // Más aceptados que reservados no debería pasar: se confirma lo reservado.
            if (committed.IsFailure && committed.Error.Code == "Quota.CommitExceedsReservation")
                committed = await ledger.CommitAsync(tenantId, key, operationId, null, ct);
            AddSettled(changes, channel, committed, context);
        }

        return FreeChannelUsageSignals.For(tenantId, changes, notify: false, throttle, correlation.CorrelationId);
    }

    /// <summary>Run rechazado antes de enviar: devuelve todo lo reservado. Repetirlo no cambia nada.</summary>
    public async Task<FreeChannelQuotaMessages> ReleaseAsync(Guid tenantId, Guid runId, CancellationToken ct)
    {
        var context = await ContextAsync(tenantId, ct);
        var changes = new List<FreeChannelUsageChange>();
        foreach (var channel in Channels)
        {
            var released = await ledger.ReleaseAsync(
                tenantId,
                FreeChannelEntitlementKeys.QuotaKeyFor(channel)!,
                OperationIdFor(runId, channel),
                ct
            );
            AddSettled(changes, channel, released, context);
        }

        return FreeChannelUsageSignals.For(tenantId, changes, notify: false, throttle, correlation.CorrelationId);
    }

    /// <summary>
    /// Resumen del mes en curso de cada canal con uso, sin regular (republicación: al vencer una reserva y una vez al
    /// día). Sin uso no sale nada.
    /// </summary>
    public async Task<FreeChannelQuotaMessages> RepublishAsync(Guid tenantId, CancellationToken ct)
    {
        var context = await ContextAsync(tenantId, ct);
        var summaries = new List<object>();
        foreach (var channel in Channels)
        {
            var usage = await UsageAsync(tenantId, channel, context, ct);
            if (usage.UpdatedAtUtc is null)
                continue;
            throttle.MarkPublished(tenantId, usage.Key, context.Period.Key);
            summaries.Add(
                FreeChannelUsageSignals.Summary(
                    tenantId,
                    usage.Key,
                    context.Period.Key,
                    context.Period.StartUtc,
                    context.Period.EndUtc,
                    usage,
                    correlation.CorrelationId
                )
            );
        }

        return new FreeChannelQuotaMessages(summaries, []);
    }

    /// <summary>Uso del mes en curso del canal, su límite, el reinicio y el estado derivado.</summary>
    public async Task<FreeChannelQuotaStatus> StatusAsync(Guid tenantId, CampaignChannel channel, CancellationToken ct)
    {
        var context = await ContextAsync(tenantId, ct);
        var limit = context.Entitlements.RecipientsFor(channel);
        var usage = await UsageAsync(tenantId, channel, context, ct);
        return new FreeChannelQuotaStatus(
            usage.Consumed,
            limit,
            context.Period.EndUtc,
            FreeChannelQuotaThreshold.StateFor(usage.Consumed, limit)
        );
    }

    /// <summary>Vista previa: lo que queda y si <paramref name="needed"/> no cabe (solo marca con límites aplicados).</summary>
    public async Task<FreeChannelQuotaPreview> PreviewAsync(
        Guid tenantId,
        CampaignChannel channel,
        long needed,
        CancellationToken ct
    )
    {
        var context = await ContextAsync(tenantId, ct);
        var limit = context.Entitlements.RecipientsFor(channel);
        var remaining = (await UsageAsync(tenantId, channel, context, ct)).Remaining(limit) ?? 0;
        return new FreeChannelQuotaPreview(remaining, limit, context.Enforces && needed > remaining);
    }

    private async Task<QuotaContext> ContextAsync(Guid tenantId, CancellationToken ct)
    {
        var values = await entitlements.GetAsync(tenantId, ct);
        var zone = await zones.ResolveAsync(tenantId, ct);
        var limits = await policy.GetAsync(ct);
        var period = UsagePeriod.MonthOf(clock.GetUtcNow().UtcDateTime, values.PeriodAnchorUtc, zone);
        return new QuotaContext(values, period, zone, limits.Enforces, clock.GetUtcNow().UtcDateTime);
    }

    private Task<QuotaUsage> UsageAsync(
        Guid tenantId,
        CampaignChannel channel,
        QuotaContext context,
        CancellationToken ct
    ) => ledger.GetUsageAsync(tenantId, FreeChannelEntitlementKeys.QuotaKeyFor(channel)!, context.Period.Key, ct);

    private async Task<Result<QuotaReservationOutcome>> ReserveChannelAsync(
        CampaignRun run,
        CampaignChannel channel,
        long needed,
        QuotaContext context,
        CancellationToken ct
    )
    {
        var request = QuotaReservationRequest.Create(
            run.TenantId,
            FreeChannelEntitlementKeys.QuotaKeyFor(channel)!,
            context.Period.Key,
            needed,
            OperationIdFor(run.Id, channel),
            context.Entitlements.RecipientsFor(channel),
            context.Enforces ? QuotaEnforcementMode.Enforce : QuotaEnforcementMode.Measure,
            // Sin cierre (run atascado), el barrido de runs la libera al vencer.
            context.NowUtc.AddHours(options.Value.ReservationLifetimeHours)
        );
        if (request.IsFailure)
            return Result.Failure<QuotaReservationOutcome>(request.Error);

        var outcome = await ledger.TryReserveAsync(request.Value, ct);
        if (outcome.IsSuccess && outcome.Value.LimitExceeded)
            Record(run.TenantId, channel, needed, outcome.Value, context);
        return outcome;
    }

    private static void AddReserved(
        List<FreeChannelUsageChange> changes,
        CampaignChannel channel,
        long needed,
        QuotaReservationOutcome outcome,
        QuotaContext context
    )
    {
        // Una reserva repetida (mismo run) no cambia el contador.
        var before =
            outcome.Decision == QuotaReserveDecision.Reserved
                ? outcome.Usage.Consumed - needed
                : outcome.Usage.Consumed;
        changes.Add(
            new FreeChannelUsageChange(
                channel,
                FreeChannelEntitlementKeys.QuotaKeyFor(channel)!,
                outcome.Usage,
                before,
                context.Entitlements.RecipientsFor(channel),
                context.Period
            )
        );
    }

    // Sin reserva (run anterior a la cuota o canal sin unidades) o ya cerrada: nada que publicar.
    private static void AddSettled(
        List<FreeChannelUsageChange> changes,
        CampaignChannel channel,
        Result<QuotaUsage> settled,
        QuotaContext context
    )
    {
        if (settled.IsFailure || context.PeriodOf(settled.Value.PeriodKey) is not { } period)
            return;
        changes.Add(
            new FreeChannelUsageChange(
                channel,
                settled.Value.Key,
                settled.Value,
                settled.Value.Consumed,
                context.Entitlements.RecipientsFor(channel),
                period
            )
        );
    }

    // El envío manual no sale a medias: lo que ya se reservó para otro canal se devuelve.
    private async Task ReleaseReservedAsync(
        CampaignRun run,
        List<FreeChannelUsageChange> reserved,
        CancellationToken ct
    )
    {
        foreach (var change in reserved)
            await ledger.ReleaseAsync(run.TenantId, change.Key, OperationIdFor(run.Id, change.Channel), ct);
    }

    private static Error ExceededError(
        CampaignChannel channel,
        long needed,
        QuotaReservationOutcome outcome,
        QuotaContext context
    ) =>
        CampaignErrors.QuotaExceeded(
            channel,
            needed,
            outcome.Usage.Remaining(context.Entitlements.RecipientsFor(channel)) ?? 0,
            context.Period.EndUtc
        );

    private void Record(
        Guid tenantId,
        CampaignChannel channel,
        long needed,
        QuotaReservationOutcome outcome,
        QuotaContext context
    )
    {
        var mode = context.Enforces ? FreeChannelsMode.Enforce : FreeChannelsMode.Measure;
        CampaignsMetrics.RecordFreeChannelLimit("quota", mode.ToString(), 1);
        logger.LogInformation(
            "Free channel limit {Limit} hit in {Mode} mode for tenant {TenantId}: {Channel} needs {Needed}, used {Used} of {Quota}",
            "quota",
            mode,
            tenantId,
            channel,
            needed,
            outcome.Usage.Consumed,
            outcome.Limit
        );
    }

    private static long PendingUnits(CampaignRun run, CampaignChannel channel)
    {
        long count = 0;
        foreach (var unit in run.Recipients)
            if (unit.Channel == channel && unit.State != DispatchState.Skipped)
                count++;
        return count;
    }

    private sealed record QuotaContext(
        FreeChannelEntitlements Entitlements,
        UsagePeriod Period,
        BuildingBlocks.TimeZones.ResolvedTimeZone Zone,
        bool Enforces,
        DateTime NowUtc
    )
    {
        // El cierre puede caer ya en el mes siguiente: se busca el período de la reserva en este o en el anterior.
        public UsagePeriod? PeriodOf(string periodKey)
        {
            if (Period.Key == periodKey)
                return Period;
            var previous = UsagePeriod.MonthOf(Period.StartUtc.AddTicks(-1), Entitlements.PeriodAnchorUtc, Zone);
            return previous.Key == periodKey ? previous : null;
        }
    }
}
