using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Connectors.Domain.Accounts;

namespace TaxVision.Connectors.Application.Accounts.QuotaPolicy;

/// <summary>PlatformAdmin cambia el modo del tope de buzones con un motivo.</summary>
public sealed record ChangeMailboxQuotaPolicyCommand(string? Reason, Guid ActorUserId, MailboxCapacityMode Mode);

public static class ChangeMailboxQuotaPolicyHandler
{
    public static async Task<Result<MailboxQuotaPolicyResponse>> Handle(
        ChangeMailboxQuotaPolicyCommand command,
        IMailboxQuotaPolicyRepository policies,
        IUnitOfWork unitOfWork,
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
        var changed = ApplyMode(policy, command, now);
        if (changed.IsFailure)
            return Result.Failure<MailboxQuotaPolicyResponse>(changed.Error);

        if (stored is null)
            await policies.AddAsync(policy, ct);
        // El evento de dominio sale con este commit (UseTaxVisionDomainEvents) e invalida la caché.
        await unitOfWork.SaveChangesAsync(ct);
        return Result.Success(MailboxQuotaPolicyResponse.From(policy, stored: true));
    }

    // Cada modo por su método con nombre.
    private static Result ApplyMode(MailboxQuotaPolicy policy, ChangeMailboxQuotaPolicyCommand c, DateTime now) =>
        c.Mode switch
        {
            MailboxCapacityMode.Enforce => policy.StartEnforcing(c.Reason!, c.ActorUserId, now),
            MailboxCapacityMode.Measure => policy.BackToMeasuring(c.Reason!, c.ActorUserId, now),
            _ => policy.TurnOff(c.Reason!, c.ActorUserId, now),
        };
}
