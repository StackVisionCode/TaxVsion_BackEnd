using BuildingBlocks.Results;

namespace TaxVision.Subscription.Application.Subscriptions;

/// <summary>
/// Resultado de medir el encaje. Solo un downgrade puede no caber: al subir de plan el cupo nunca baja.
/// </summary>
public sealed record PlanChangeFit(
    bool IsDowngrade,
    DowngradeCapacity Capacity,
    IReadOnlyList<PlanChangeConsequence>? Consequences
)
{
    public bool ExceedsSeats => IsDowngrade && !Capacity.Fits;

    public PlanChangeConsequence? FirstOverCapacity =>
        IsDowngrade ? Consequences?.FirstOrDefault(consequence => consequence.Blocking) : null;

    /// <summary>El código por el que no cabe, o null si cabe.</summary>
    public string? BlockedCode =>
        ExceedsSeats ? DowngradeFit.ExceedsSeatsCode
        : FirstOverCapacity is not null ? PlanChangeConsequences.ExceedsCapacityCode
        : null;

    public Result Ensure()
    {
        if (ExceedsSeats)
            return DowngradeFit.Ensure(Capacity);
        if (FirstOverCapacity is not { } over)
            return Result.Success();
        return Result.Failure(
            new Error(
                PlanChangeConsequences.ExceedsCapacityCode,
                $"Your office uses {over.Used} of '{over.Key}' and the new plan allows {over.To}."
            ).WithParams(("key", over.Key), ("used", over.Used), ("limit", over.To))
        );
    }
}
