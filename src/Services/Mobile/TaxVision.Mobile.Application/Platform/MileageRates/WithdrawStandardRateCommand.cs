using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;
using Wolverine;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>Retira una tasa publicada por error (p. ej. con la fecha equivocada).</summary>
public sealed record WithdrawStandardRateCommand(Guid RateId, string? Reason, MileageOperator Actor);

public static class WithdrawStandardRateHandler
{
    public static async Task<Result<StandardRateItem>> Handle(
        WithdrawStandardRateCommand command,
        IStandardMileageRates rates,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var rate = await rates.FindAsync(command.RateId, ct);
        if (rate is null)
            return Result.Failure<StandardRateItem>(StandardMileageRateErrors.NotFound);
        var before = StandardRateChange.Snapshot(rate);
        var withdrawn = rate.Withdraw(command.Reason, command.Actor.UserId, clock.GetUtcNow().UtcDateTime);
        if (withdrawn.IsFailure)
            return Result.Failure<StandardRateItem>(withdrawn.Error);
        var audit = StandardRateChange.Audit(
            command.Actor,
            MobileOperatorAudit.MileageRateWithdrawn,
            rate,
            before,
            command.Reason
        );
        await unitOfWork.SaveChangesAsync(ct);
        await MobileOperatorAudit.PublishAsync(bus, audit);
        return Result.Success(StandardRateItem.From(rate, await rates.AllAsync(ct)));
    }
}
