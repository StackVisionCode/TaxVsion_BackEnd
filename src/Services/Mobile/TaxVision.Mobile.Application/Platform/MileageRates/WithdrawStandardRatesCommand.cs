using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;
using Wolverine;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>Retira tasas publicadas por error (p. ej. con la fecha equivocada): todas o ninguna.</summary>
public sealed record WithdrawStandardRatesCommand(IReadOnlyList<Guid>? RateIds, string? Reason, MileageOperator Actor);

public static class WithdrawStandardRatesHandler
{
    public static async Task<Result<IReadOnlyList<StandardRateItem>>> Handle(
        WithdrawStandardRatesCommand command,
        IStandardMileageRates rates,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var selected = await StandardRateChange.SelectAsync(command.RateIds, rates, ct);
        if (selected.IsFailure)
            return Result.Failure<IReadOnlyList<StandardRateItem>>(selected.Error);
        var before = selected.Value.Select(StandardRateChange.Snapshot).ToArray();
        foreach (var rate in selected.Value)
        {
            // Un fallo es igual para todas: sale en la primera, antes de cambiar nada.
            var withdrawn = rate.Withdraw(command.Reason, command.Actor.UserId, clock.GetUtcNow().UtcDateTime);
            if (withdrawn.IsFailure)
                return Result.Failure<IReadOnlyList<StandardRateItem>>(withdrawn.Error);
        }
        var audit = StandardRateChange.Audit(
            command.Actor,
            MobileOperatorAudit.MileageRateWithdrawn,
            before,
            selected.Value,
            command.Reason
        );
        await unitOfWork.SaveChangesAsync(ct);
        await MobileOperatorAudit.PublishAsync(bus, audit);
        return Result.Success(StandardRateItem.From(selected.Value, await rates.AllAsync(ct)));
    }
}
