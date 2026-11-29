using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.ChannelControl.Abstractions;
using TaxVision.Campaigns.Domain.Campaigns;
using TaxVision.Campaigns.Domain.ChannelControl;

namespace TaxVision.Campaigns.Application.ChannelControl.Commands;

/// <summary>
/// PlatformAdmin fija o levanta una restricción del canal de una oficina, siempre con motivo. <paramref name="State"/>
/// <c>Available</c> la levanta; los estados de cuota no se fijan a mano.
/// </summary>
public sealed record SetCampaignChannelControlCommand(
    Guid TenantId,
    CampaignChannel Channel,
    CampaignChannelState State,
    string? ReasonCode,
    string? ReasonNote,
    DateTime? BlockedUntilUtc,
    Guid ActorUserId
);

public static class SetCampaignChannelControlHandler
{
    public static async Task<Result<CampaignChannelControlResponse>> Handle(
        SetCampaignChannelControlCommand command,
        ICampaignChannelControlRepository controls,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        if (command.State is CampaignChannelState.ApproachingLimit or CampaignChannelState.LimitReached)
            return Result.Failure<CampaignChannelControlResponse>(CampaignChannelControlErrors.StateNotSettable);
        var reason = ChannelControlReason.Create(command.ReasonCode, command.ReasonNote);
        if (reason.IsFailure)
            return Result.Failure<CampaignChannelControlResponse>(reason.Error);

        var control = await LoadOrOpenAsync(command, controls, now, ct);
        if (control.IsFailure)
            return Result.Failure<CampaignChannelControlResponse>(control.Error);

        var changed = Apply(control.Value, command, reason.Value, now);
        if (changed.IsFailure)
            return Result.Failure<CampaignChannelControlResponse>(changed.Error);

        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(CampaignChannelControlResponse.From(control.Value, now));
    }

    // Validar antes de agregar: Wolverine guarda el DbContext aunque el handler devuelva Failure.
    private static async Task<Result<CampaignChannelControl>> LoadOrOpenAsync(
        SetCampaignChannelControlCommand command,
        ICampaignChannelControlRepository controls,
        DateTime now,
        CancellationToken ct
    )
    {
        var existing = await controls.GetWithHistoryAsync(command.TenantId, command.Channel, ct);
        if (existing is not null)
            return Result.Success(existing);

        // Levantar un canal que nunca se restringió no crea fila.
        if (command.State == CampaignChannelState.Available)
            return Result.Failure<CampaignChannelControl>(CampaignChannelControlErrors.NotBlocked);
        var opened = CampaignChannelControl.Open(command.TenantId, command.Channel, now);
        if (opened.IsSuccess)
            await controls.AddAsync(opened.Value, ct);
        return opened;
    }

    // Cada estado va por su método con nombre; la restricción temporal dura 24 h si no trae fin.
    private static Result Apply(
        CampaignChannelControl control,
        SetCampaignChannelControlCommand command,
        ChannelControlReason reason,
        DateTime now
    )
    {
        var actor = ChannelControlActor.PlatformAdmin(command.ActorUserId);
        return command.State switch
        {
            CampaignChannelState.Available => control.Recover(reason, actor, now),
            CampaignChannelState.TemporarilyThrottled => control.Throttle(
                reason,
                command.BlockedUntilUtc ?? now.Add(CampaignChannelControl.SignalThrottle),
                actor,
                now
            ),
            CampaignChannelState.SuspendedForAbuse => control.SuspendForAbuse(reason, actor, now),
            CampaignChannelState.AdministrativelyDisabled => control.DisableAdministratively(reason, actor, now),
            _ => Result.Failure(CampaignChannelControlErrors.StateNotSettable),
        };
    }
}
