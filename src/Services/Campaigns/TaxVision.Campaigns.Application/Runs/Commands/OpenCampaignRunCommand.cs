using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.FreeChannels;
using TaxVision.Campaigns.Application.Runs.Abstractions;
using TaxVision.Campaigns.Application.Scheduling.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.FreeChannels;
using TaxVision.Campaigns.Domain.Runs;
using TaxVision.Campaigns.Domain.Scheduling;
using Wolverine;

namespace TaxVision.Campaigns.Application.Runs.Commands;

/// <summary>Agendado, slot y claim que disparan el run (Id determinista, ver <c>ScheduledRunId</c>).</summary>
public sealed record ScheduledSlot(Guid ScheduleId, DateTime SlotUtc, Guid LeaseToken);

/// <summary>
/// Paso 1 del patrón BB-8: el run queda confirmado en <c>Created</c> antes de llamar al Wallet, así la reserva lleva una
/// referencia que sobrevive a cualquier fallo posterior.
/// </summary>
public sealed record OpenCampaignRunCommand(
    Guid TenantId,
    Guid CampaignId,
    Guid TriggeredByUserId,
    string TriggerKind,
    IReadOnlyCollection<RunRecipientDraft> Units,
    ScheduledSlot? Slot = null
);

/// <summary><paramref name="AwaitsFunding"/> es falso si el run cerró al materializar (todo Skipped).</summary>
public sealed record OpenedCampaignRun(CampaignRunResponse Run, WalletUnitCounts Billable, bool AwaitsFunding)
{
    public static OpenedCampaignRun From(CampaignRun run) =>
        new(
            CampaignRunResponse.From(run),
            CampaignRunFunding.CountBillableUnits(run),
            run.Status == CampaignRunStatus.Created
        );
}

public static class OpenCampaignRunHandler
{
    public static async Task<Result<OpenedCampaignRun>> Handle(
        OpenCampaignRunCommand command,
        ICampaignRunRepository runs,
        ICampaignScheduleRepository schedules,
        IUnitOfWork unitOfWork,
        IOfficeTimeZone zones,
        FreeChannelGuard freeChannels,
        IMessageBus bus,
        CancellationToken ct
    )
    {
        var schedule = await LeasedScheduleAsync(command, schedules, zones, ct);
        if (command.Slot is not null && schedule is null)
            return Result.Failure<OpenedCampaignRun>(CampaignScheduleErrors.LeaseLost);

        // CMP-016/017/019: límites de Push e In-App antes de materializar; CMP-014/015: cuota del mes por canal.
        var units = await freeChannels.ApplyAsync(command, ct);
        var opened = units.IsSuccess
            ? await StartWithQuotaAsync(command, units.Value, freeChannels, ct)
            : Result.Failure<(CampaignRun, FreeChannelQuotaMessages)>(units.Error);
        if (opened.IsFailure)
            return Result.Failure<OpenedCampaignRun>(opened.Error);

        var (run, quotaMessages) = opened.Value;
        await runs.AddAsync(run, ct);

        // Sin nada que enviar no hay reserva: el run cerró y el agendado avanza en esta misma transacción.
        if (run.Status != CampaignRunStatus.Created)
        {
            run.AnnounceStart();
            schedule?.MarkFired(run.Id, DateTime.UtcNow, runIsTerminal: true);
        }

        await unitOfWork.SaveChangesAsync(ct);
        await quotaMessages.PublishAsync(bus);
        return Result.Success(OpenedCampaignRun.From(run));
    }

    private static async Task<CampaignSchedule?> LeasedScheduleAsync(
        OpenCampaignRunCommand command,
        ICampaignScheduleRepository schedules,
        IOfficeTimeZone zones,
        CancellationToken ct
    )
    {
        if (command.Slot is not { } slot)
            return null;
        var schedule = await schedules.GetByIdAsync(command.TenantId, slot.ScheduleId, ct);
        if (schedule is null || !schedule.HoldsLease(slot.LeaseToken, slot.SlotUtc))
            return null;
        // P10: el agendado vivo toma su ancla aquí; esta unidad la guarda antes de aplicar el fondeo.
        schedule.AnchorToOfficeZone(await zones.ResolveAsync(command.TenantId, ct));
        return schedule;
    }

    // Reserva con el Id del run. Un agendado sin cuota en un canal lo deja Skipped(quota_exceeded) y sale con los
    // demás: su Id es determinista, así que las reservas de los otros canales siguen valiendo.
    private static async Task<Result<(CampaignRun, FreeChannelQuotaMessages)>> StartWithQuotaAsync(
        OpenCampaignRunCommand command,
        IReadOnlyCollection<RunRecipientDraft> units,
        FreeChannelGuard freeChannels,
        CancellationToken ct
    )
    {
        var started = Start(command, units);
        if (started.IsFailure)
            return Result.Failure<(CampaignRun, FreeChannelQuotaMessages)>(started.Error);

        var reserved = await freeChannels.ReserveQuotaAsync(started.Value, manual: command.Slot is null, ct);
        if (reserved.IsFailure)
            return Result.Failure<(CampaignRun, FreeChannelQuotaMessages)>(reserved.Error);
        if (reserved.Value.Exceeded.Count == 0)
            return Result.Success((started.Value, reserved.Value.Messages));

        var restarted = Start(command, SkipChannels(units, reserved.Value.Exceeded));
        return restarted.IsFailure
            ? Result.Failure<(CampaignRun, FreeChannelQuotaMessages)>(restarted.Error)
            : Result.Success((restarted.Value, reserved.Value.Messages));
    }

    private static List<RunRecipientDraft> SkipChannels(
        IReadOnlyCollection<RunRecipientDraft> units,
        IReadOnlyList<CampaignChannel> channels
    ) =>
        units
            .Select(unit =>
                unit.SkipReason is null && channels.Contains(unit.Channel)
                    ? unit with
                    {
                        SkipReason = FreeCampaignChannels.QuotaExceededReason,
                    }
                    : unit
            )
            .ToList();

    private static Result<CampaignRun> Start(
        OpenCampaignRunCommand command,
        IReadOnlyCollection<RunRecipientDraft> units
    ) =>
        command.Slot is { } scheduled
            ? CampaignRun.StartScheduled(
                command.TenantId,
                command.CampaignId,
                command.TriggeredByUserId,
                scheduled.ScheduleId,
                scheduled.SlotUtc,
                units
            )
            : CampaignRun.Start(
                command.TenantId,
                command.CampaignId,
                command.TriggeredByUserId,
                command.TriggerKind,
                units
            );
}
