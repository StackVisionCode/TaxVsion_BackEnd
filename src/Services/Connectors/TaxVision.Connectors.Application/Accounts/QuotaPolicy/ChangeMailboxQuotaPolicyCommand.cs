using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Connectors.Domain.Accounts;
using Wolverine;

namespace TaxVision.Connectors.Application.Accounts.QuotaPolicy;

/// <summary>
/// PlatformAdmin cambia el modo del tope de buzones y/o el tope diario de automáticos por buzón (SCR-PC), con motivo.
/// Lo que no viene no cambia.
/// </summary>
public sealed record ChangeMailboxQuotaPolicyCommand(
    string? Reason,
    Guid ActorUserId,
    MailboxCapacityMode? Mode,
    int? AutomatedDailyCap = null
);

public static class ChangeMailboxQuotaPolicyHandler
{
    public static async Task<Result<MailboxQuotaPolicyResponse>> Handle(
        ChangeMailboxQuotaPolicyCommand command,
        IMailboxQuotaPolicyRepository policies,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        // Se valida antes de tocar la política: Wolverine guarda el DbContext aunque el handler falle.
        var allowed = MailboxQuotaPolicy.ValidateChange(command.Reason, command.ActorUserId);
        if (allowed.IsFailure)
            return Result.Failure<MailboxQuotaPolicyResponse>(allowed.Error);

        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await policies.GetAsync(ct);
        var policy = stored ?? MailboxQuotaPolicy.CreateDefault(now);
        var changed = ApplyChanges(policy, command, now);
        if (changed.IsFailure)
            return Result.Failure<MailboxQuotaPolicyResponse>(changed.Error);

        if (stored is null)
            await policies.AddAsync(policy, ct);
        // El evento de dominio sale con este commit (UseTaxVisionDomainEvents) e invalida la caché.
        await unitOfWork.SaveChangesAsync(ct);
        // Inv. 08 F3: guardado el cambio, el modo nuevo va a Subscription por el outbox.
        if (command.Mode is not null)
            await bus.PublishAsync(MailboxQuotaModeSource.Announcement(policy.Mode, policy.UpdatedAtUtc));
        return Result.Success(MailboxQuotaPolicyResponse.From(policy, stored: true));
    }

    // El modo y el tope, cada uno por su método con nombre; sin nada que cambiar, error.
    private static Result ApplyChanges(MailboxQuotaPolicy policy, ChangeMailboxQuotaPolicyCommand c, DateTime now)
    {
        if (c.Mode is null && c.AutomatedDailyCap is null)
            return Result.Failure(MailboxQuotaPolicyErrors.NoChange);
        if (c.Mode is { } mode)
        {
            var applied = ApplyMode(policy, mode, c, now);
            if (applied.IsFailure)
                return applied;
        }
        return c.AutomatedDailyCap is { } cap
            ? policy.ChangeAutomatedDailyCap(cap, c.Reason!, c.ActorUserId, now)
            : Result.Success();
    }

    private static Result ApplyMode(
        MailboxQuotaPolicy policy,
        MailboxCapacityMode mode,
        ChangeMailboxQuotaPolicyCommand c,
        DateTime now
    ) =>
        mode switch
        {
            MailboxCapacityMode.Enforce => policy.StartEnforcing(c.Reason!, c.ActorUserId, now),
            MailboxCapacityMode.Measure => policy.BackToMeasuring(c.Reason!, c.ActorUserId, now),
            _ => policy.TurnOff(c.Reason!, c.ActorUserId, now),
        };
}
