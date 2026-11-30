using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Campaigns.Application.FreeChannels.Abstractions;
using TaxVision.Campaigns.Domain.FreeChannels;

namespace TaxVision.Campaigns.Application.FreeChannels;

/// <summary>
/// PlatformAdmin cambia uno o varios valores de la política con un motivo. Los campos que no vienen se quedan como
/// están; cada valor que cambia pasa por su método con nombre y deja su entrada en el historial.
/// </summary>
public sealed record ChangeFreeChannelPolicyCommand(
    string? Reason,
    Guid ActorUserId,
    FreeChannelsMode? Mode = null,
    int? PushPerDay = null,
    int? PushPerSevenDays = null,
    int? InAppPerDay = null,
    int? InAppPerSevenDays = null,
    TimeOnly? QuietHoursStart = null,
    TimeOnly? QuietHoursEnd = null,
    int? MinimumRecurrenceHours = null,
    int? DeviceFreshnessDays = null,
    bool? InvalidTokenSignalEnabled = null,
    bool? PushEnabled = null,
    bool? InAppEnabled = null
);

public static class ChangeFreeChannelPolicyHandler
{
    public static async Task<Result<FreeChannelPolicyResponse>> Handle(
        ChangeFreeChannelPolicyCommand command,
        IFreeChannelPolicyRepository policies,
        IUnitOfWork unitOfWork,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Todo se valida antes de tocar la política: Wolverine guarda el DbContext aunque el handler falle.
        var allowed = FreeChannelPolicy.ValidateChange(command.Reason, command.ActorUserId);
        if (allowed.IsFailure)
            return Result.Failure<FreeChannelPolicyResponse>(allowed.Error);

        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await policies.GetAsync(ct);
        var policy = stored ?? FreeChannelPolicy.CreateDefault(now);
        var desired = DesiredLimits(command, policy.Limits);
        if (desired.IsFailure)
            return Result.Failure<FreeChannelPolicyResponse>(desired.Error);
        if (ApplyChanges(policy, desired.Value, command, now) == 0)
            return Result.Failure<FreeChannelPolicyResponse>(FreeChannelPolicyErrors.NoChange);

        if (stored is null)
            await policies.AddAsync(policy, ct);
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(FreeChannelPolicyResponse.From(policy, stored: true));
    }

    // Los valores pedidos sobre los vigentes, cada uno por su objeto de valor (rangos duros del dominio).
    private static Result<FreeChannelLimits> DesiredLimits(ChangeFreeChannelPolicyCommand c, FreeChannelLimits now)
    {
        var push = FrequencyCap.Create(
            c.PushPerDay ?? now.PushCap.PerDay,
            c.PushPerSevenDays ?? now.PushCap.PerSevenDays
        );
        var inApp = FrequencyCap.Create(
            c.InAppPerDay ?? now.InAppCap.PerDay,
            c.InAppPerSevenDays ?? now.InAppCap.PerSevenDays
        );
        var quiet = QuietHoursWindow.Create(
            c.QuietHoursStart ?? now.PushQuietHours.Starts,
            c.QuietHoursEnd ?? now.PushQuietHours.Ends
        );
        var recurrence = c.MinimumRecurrenceHours is { } hours
            ? MinimumRecurrence.FromHours(hours)
            : Result.Success(now.MinimumRecurrence);
        var freshness = c.DeviceFreshnessDays is { } days
            ? DeviceFreshness.FromDays(days)
            : Result.Success(now.DeviceFreshness);

        var failed = new Result[] { push, inApp, quiet, recurrence, freshness }.FirstOrDefault(r => r.IsFailure);
        return failed is not null
            ? Result.Failure<FreeChannelLimits>(failed.Error)
            : Result.Success(
                new FreeChannelLimits(
                    c.Mode ?? now.Mode,
                    push.Value,
                    inApp.Value,
                    quiet.Value,
                    recurrence.Value,
                    freshness.Value,
                    c.InvalidTokenSignalEnabled ?? now.InvalidTokenSignalEnabled,
                    c.PushEnabled ?? now.PushEnabled,
                    c.InAppEnabled ?? now.InAppEnabled
                )
            );
    }

    // Solo lo que cambia, por su método con nombre. Devuelve cuántos valores cambiaron.
    private static int ApplyChanges(
        FreeChannelPolicy policy,
        FreeChannelLimits desired,
        ChangeFreeChannelPolicyCommand c,
        DateTime now
    )
    {
        var current = policy.Limits;
        var (reason, actor) = (c.Reason!, c.ActorUserId);
        var applied = new List<Result>();
        if (desired.Mode != current.Mode)
            applied.Add(
                desired.Enforces
                    ? policy.StartEnforcing(reason, actor, now)
                    : policy.BackToMeasuring(reason, actor, now)
            );
        if (desired.PushCap != current.PushCap)
            applied.Add(policy.ChangePushFrequencyCap(desired.PushCap, reason, actor, now));
        if (desired.InAppCap != current.InAppCap)
            applied.Add(policy.ChangeInAppFrequencyCap(desired.InAppCap, reason, actor, now));
        if (desired.PushQuietHours != current.PushQuietHours)
            applied.Add(policy.ChangePushQuietHours(desired.PushQuietHours, reason, actor, now));
        if (desired.MinimumRecurrence != current.MinimumRecurrence)
            applied.Add(policy.ChangeMinimumRecurrence(desired.MinimumRecurrence, reason, actor, now));
        if (desired.DeviceFreshness != current.DeviceFreshness)
            applied.Add(policy.ChangeDeviceFreshness(desired.DeviceFreshness, reason, actor, now));
        if (desired.InvalidTokenSignalEnabled != current.InvalidTokenSignalEnabled)
            applied.Add(
                desired.InvalidTokenSignalEnabled
                    ? policy.EnableInvalidTokenSignal(reason, actor, now)
                    : policy.DisableInvalidTokenSignal(reason, actor, now)
            );
        if (desired.PushEnabled != current.PushEnabled)
            applied.Add(
                desired.PushEnabled ? policy.EnablePush(reason, actor, now) : policy.DisablePush(reason, actor, now)
            );
        if (desired.InAppEnabled != current.InAppEnabled)
            applied.Add(
                desired.InAppEnabled ? policy.EnableInApp(reason, actor, now) : policy.DisableInApp(reason, actor, now)
            );
        return applied.Count(r => r.IsSuccess);
    }
}
