using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;
using Wolverine;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>Cambia los años mínimos que se conserva el recorrido GPS.</summary>
public sealed record ChangeMileagePolicyCommand(int MinimumRetentionYears, string? Reason, MileageOperator Actor);

public static class ChangeMileagePolicyHandler
{
    public static async Task<Result<MileagePolicyResponse>> Handle(
        ChangeMileagePolicyCommand command,
        IMileagePolicyRepository policies,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var stored = await policies.GetAsync(ct);
        var policy = stored ?? MileagePolicy.CreateDefault(now);
        // Antes de tocar la regla: Wolverine guarda el DbContext aunque el handler falle.
        var audit = MobileOperatorAudit.Build(
            command.Actor.Stamp,
            MobileOperatorAudit.MileagePolicyChanged,
            MobileOperatorAudit.MileagePolicyResource,
            "mileage-policy",
            new { minimumRetentionYears = policy.MinimumRetentionYears },
            new { minimumRetentionYears = command.MinimumRetentionYears },
            command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure<MileagePolicyResponse>(audit.Error);
        var changed = policy.ChangeMinimumRetention(
            command.MinimumRetentionYears,
            command.Reason,
            command.Actor.UserId,
            now
        );
        if (changed.IsFailure)
            return Result.Failure<MileagePolicyResponse>(changed.Error);
        if (stored is null)
            policies.Add(policy);
        await unitOfWork.SaveChangesAsync(ct);
        await MobileOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(await MileagePolicyResponse.ReadAsync(policies, ct));
    }
}
