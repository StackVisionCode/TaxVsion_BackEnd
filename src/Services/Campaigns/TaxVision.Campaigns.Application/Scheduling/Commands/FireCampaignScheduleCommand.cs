using BuildingBlocks.Messaging.CampaignsIntegrationEvents;
using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Campaigns.Application.Campaigns.Abstractions;
using TaxVision.Campaigns.Application.Runs;
using TaxVision.Campaigns.Application.Runs.Commands;
using TaxVision.Campaigns.Application.Scheduling.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Scheduling;
using Wolverine;
using Wolverine.Attributes;

namespace TaxVision.Campaigns.Application.Scheduling.Commands;

/// <summary>Dispara el slot <paramref name="SlotUtc"/> de un agendado reclamado con <paramref name="LeaseToken"/>.</summary>
public sealed record FireCampaignScheduleCommand(Guid TenantId, Guid ScheduleId, Guid LeaseToken, DateTime SlotUtc);

/// <summary>Difiere el slot por la ventana de SMS (P12): no abre run ni avanza el agendado.</summary>
public sealed record DeferScheduledSlotCommand(
    Guid TenantId,
    Guid ScheduleId,
    Guid LeaseToken,
    DateTime SlotUtc,
    DateTime DeferToUtc
);

public static class DeferScheduledSlotHandler
{
    public static async Task<Result> Handle(
        DeferScheduledSlotCommand command,
        ICampaignScheduleRepository schedules,
        IUnitOfWork unitOfWork,
        CancellationToken ct
    )
    {
        var schedule = await schedules.GetByIdAsync(command.TenantId, command.ScheduleId, ct);
        if (schedule is null || !schedule.HoldsLease(command.LeaseToken, command.SlotUtc))
            return Result.Failure(CampaignScheduleErrors.LeaseLost);

        schedule.DeferTo(command.DeferToUtc);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>Salta el slot sin run: regla de negocio o audiencia que no respondió a tiempo. Avanza el agendado.</summary>
public sealed record SkipScheduledSlotCommand(Guid TenantId, Guid ScheduleId, Guid LeaseToken, DateTime SlotUtc);

public static class SkipScheduledSlotHandler
{
    public static async Task<Result> Handle(
        SkipScheduledSlotCommand command,
        ICampaignScheduleRepository schedules,
        IUnitOfWork unitOfWork,
        IOfficeTimeZone zones,
        CancellationToken ct
    )
    {
        var schedule = await schedules.GetByIdAsync(command.TenantId, command.ScheduleId, ct);
        if (schedule is null || !schedule.HoldsLease(command.LeaseToken, command.SlotUtc))
            return Result.Failure(CampaignScheduleErrors.LeaseLost);

        // P10: un agendado vivo sin ancla toma la de su próximo envío antes de avanzar.
        schedule.AnchorToOfficeZone(await zones.ResolveAsync(command.TenantId, ct));
        schedule.MarkFired(Guid.Empty, DateTime.UtcNow);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success();
    }
}

/// <summary>El único venció con la oficina sin campañas: queda en pausa y avisa; solo sale si la oficina la reanuda.</summary>
public sealed record PauseMissedSlotCommand(Guid TenantId, Guid ScheduleId, Guid LeaseToken, DateTime SlotUtc);

public static class PauseMissedSlotHandler
{
    public static async Task<Result> Handle(
        PauseMissedSlotCommand command,
        ICampaignScheduleRepository schedules,
        ICampaignRepository campaigns,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var schedule = await schedules.GetByIdAsync(command.TenantId, command.ScheduleId, ct);
        if (schedule is null || !schedule.HoldsLease(command.LeaseToken, command.SlotUtc))
            return Result.Failure(CampaignScheduleErrors.LeaseLost);

        var paused = schedule.PauseForMissedSlot();
        if (paused.IsFailure)
            return paused;

        var campaign = await campaigns.GetByIdAsync(command.TenantId, schedule.CampaignId, ct);
        await unitOfWork.SaveChangesAsync(ct);

        // Una campaña borrada o archivada no se puede enviar: no hay nada que confirmar.
        if (campaign is null || campaign.Status == CampaignStatus.Archived)
            return Result.Success();

        await bus.PublishAsync(
            new CampaignScheduleMissedIntegrationEvent
            {
                TenantId = command.TenantId,
                CorrelationId = command.LeaseToken.ToString("N"),
                OccurredOn = DateTime.UtcNow,
                ScheduleId = schedule.Id,
                CampaignId = campaign.Id,
                CampaignName = campaign.Name,
                DueAtUtc = command.SlotUtc,
            }
        );
        return Result.Success();
    }
}

/// <summary>
/// Orquestador sin transacción (patrón BB-8). El run del slot se confirma en <c>Created</c>, el Wallet reserva sin
/// transacción abierta y el resultado se aplica en otra unidad, donde run, unidades, avance del agendado y sobres se
/// confirman juntos (CMP-01). El Id del run es determinista por slot: otro claim retoma el mismo run y la misma reserva.
/// </summary>
public static class FireCampaignScheduleHandler
{
    [NonTransactional]
    public static async Task<Result<CampaignRunResponse>> Handle(
        FireCampaignScheduleCommand command,
        ICampaignScheduleRepository schedules,
        ScheduledRunOpener runOpener,
        IOptions<CampaignSchedulerOptions> schedulerOptions,
        CampaignRunStarter starter,
        IMessageBus bus,
        ILogger<CampaignSchedule> logger,
        CancellationToken ct
    )
    {
        var schedule = await schedules.GetByIdAsync(command.TenantId, command.ScheduleId, ct);
        if (schedule is null || !schedule.HoldsLease(command.LeaseToken, command.SlotUtc))
        {
            logger.LogInformation(
                "Schedule {ScheduleId} slot {Slot:o} is no longer held by this claim; skipping.",
                command.ScheduleId,
                command.SlotUtc
            );
            return Result.Failure<CampaignRunResponse>(CampaignScheduleErrors.LeaseLost);
        }

        // Oficina sin el módulo: el recurrente salta al próximo slot; el único queda en pausa hasta que lo confirmen.
        if (!await starter.HasCampaignsModuleAsync(schedule.TenantId, ct))
        {
            CampaignsMetrics.RecordScheduleFireSkipped("module_disabled");
            if (schedule.Kind == ScheduleKind.Recurring)
                return await SkipAsync(command, CampaignScheduleErrors.ModuleDisabled, bus, ct);

            await bus.InvokeAsync<Result>(
                new PauseMissedSlotCommand(command.TenantId, command.ScheduleId, command.LeaseToken, command.SlotUtc),
                ct
            );
            return Result.Failure<CampaignRunResponse>(CampaignScheduleErrors.ModuleDisabled);
        }

        var withinMaxDelay = DateTime.UtcNow - command.SlotUtc <= schedulerOptions.Value.MaxFireDelay;
        var slot = new ScheduledSlot(schedule.Id, command.SlotUtc, command.LeaseToken);
        var opened = await runOpener.OpenAsync(schedule, slot, bus, ct);

        if (opened.IsFailure && opened.Error == CampaignRunErrors.AudienceIncomplete)
        {
            // CMP-06: sin directorio completo no se envía a una parte. Se reintenta el slot hasta MaxFireDelay.
            if (withinMaxDelay)
                throw new CustomerAudienceUnavailableException(schedule.Id, command.SlotUtc);

            logger.LogError(
                "Schedule {ScheduleId} slot {Slot:o} skipped: client directory unavailable for over {MaxDelay}.",
                schedule.Id,
                command.SlotUtc,
                schedulerOptions.Value.MaxFireDelay
            );
            CampaignsMetrics.RecordScheduleFireSkipped("audience_incomplete");
            return await SkipAsync(command, opened.Error, bus, ct);
        }

        // Lease perdido o slot diferido por la ventana de SMS o las horas silenciosas de Push: no se salta ni se avanza.
        if (
            opened.IsFailure
            && (
                opened.Error == CampaignScheduleErrors.LeaseLost
                || opened.Error == CampaignScheduleErrors.OutsideSmsWindow
                || opened.Error == CampaignScheduleErrors.InsidePushQuietHours
            )
        )
            return Result.Failure<CampaignRunResponse>(opened.Error);

        // CMP-016/018: la oficina ya tiene abiertos todos los runs con Push o In-App que permite; el slot espera.
        if (opened.IsFailure && opened.Error == CampaignErrors.ConcurrencyExceeded)
            return await WaitForConcurrencyAsync(command, opened.Error, bus, ct);

        if (opened.IsFailure)
        {
            // Regla de negocio (sin audiencia, campaña archivada): avanza sin run activo.
            logger.LogWarning(
                "Schedule {ScheduleId} (campaign {CampaignId}) fire failed: {Error}. Advancing.",
                schedule.Id,
                schedule.CampaignId,
                opened.Error.Code
            );
            return await SkipAsync(command, opened.Error, bus, ct);
        }

        if (!opened.Value.AwaitsFunding)
            return Result.Success(opened.Value.Run);

        var runId = opened.Value.Run.Id;
        var funding = await starter.ReserveAutomaticAsync(
            schedule.TenantId,
            schedule.CampaignId,
            runId,
            opened.Value.Billable,
            ct
        );

        if (funding.Outcome == RunFundingOutcome.WalletUnavailable)
        {
            // Transitorio: el slot no avanza. El lease vence y el próximo claim retoma el run con la misma referencia.
            if (withinMaxDelay)
            {
                logger.LogWarning(
                    "Schedule {ScheduleId} slot {Slot:o} waits for the Wallet; will retry.",
                    schedule.Id,
                    command.SlotUtc
                );
                return Result.Failure<CampaignRunResponse>(CampaignRunErrors.WalletUnavailable);
            }

            logger.LogError(
                "Schedule {ScheduleId} slot {Slot:o} gave up: Wallet unavailable for over {MaxDelay}.",
                schedule.Id,
                command.SlotUtc,
                schedulerOptions.Value.MaxFireDelay
            );
            CampaignsMetrics.RecordScheduleFireSkipped("wallet_unavailable");
        }

        var applied = await starter.ApplyFundingAsync(schedule.TenantId, runId, funding, slot, bus, ct);
        if (applied.IsSuccess)
            logger.LogInformation(
                "Fired schedule {ScheduleId} (campaign {CampaignId}) → run {RunId}.",
                schedule.Id,
                schedule.CampaignId,
                runId
            );
        return applied;
    }

    // Reintento del slot al cabo de unos minutos, cuando haya terminado alguno de los runs abiertos.
    private static readonly TimeSpan ConcurrencyRetry = TimeSpan.FromMinutes(15);

    private static async Task<Result<CampaignRunResponse>> WaitForConcurrencyAsync(
        FireCampaignScheduleCommand command,
        Error reason,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        await bus.InvokeAsync<Result>(
            new DeferScheduledSlotCommand(
                command.TenantId,
                command.ScheduleId,
                command.LeaseToken,
                command.SlotUtc,
                DateTime.UtcNow.Add(ConcurrencyRetry)
            ),
            ct
        );
        return Result.Failure<CampaignRunResponse>(reason);
    }

    private static async Task<Result<CampaignRunResponse>> SkipAsync(
        FireCampaignScheduleCommand command,
        Error reason,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var skipped = await bus.InvokeAsync<Result>(
            new SkipScheduledSlotCommand(command.TenantId, command.ScheduleId, command.LeaseToken, command.SlotUtc),
            ct
        );
        return Result.Failure<CampaignRunResponse>(skipped.IsFailure ? skipped.Error : reason);
    }
}
