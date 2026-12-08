using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;
using Wolverine;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>
/// Recalcula un lote de viajes cerrados. Repetirlo no hace daño: cada llamada toma los que sigan desactualizados y deja
/// el antes y el después de cada viaje.
/// </summary>
public sealed record RecalculateDeductionsCommand(string? Purpose, int Year, string? Reason, MileageOperator Actor);

public sealed record DeductionRecalculationResult(int Updated, bool HasMore);

public static class RecalculateDeductionsHandler
{
    public const int BatchSize = 500;

    public static async Task<Result<DeductionRecalculationResult>> Handle(
        RecalculateDeductionsCommand command,
        ITripDeductionRecalculation recalculation,
        ITripRepository trips,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        if (DeductionRecalculationInput.Validate(command.Purpose, command.Year) is { } invalid)
            return Result.Failure<DeductionRecalculationResult>(invalid);
        if (!StandardMileageRate.IsValidReason(command.Reason))
            return Result.Failure<DeductionRecalculationResult>(StandardMileageRateErrors.InvalidReason);
        if (command.Actor.UserId == Guid.Empty)
            return Result.Failure<DeductionRecalculationResult>(StandardMileageRateErrors.ActorRequired);

        // Uno de más para saber si queda otro lote.
        var found = await recalculation.FindAsync(command.Purpose!, command.Year, BatchSize + 1, ct);
        var batch = found.Take(BatchSize).ToArray();
        if (batch.Length == 0)
            return Result.Success(new DeductionRecalculationResult(0, false));
        var audit = MobileOperatorAudit.Build(
            command.Actor.Stamp,
            MobileOperatorAudit.DeductionsRecalculated,
            MobileOperatorAudit.MileageRateResource,
            $"{command.Purpose}:{command.Year}",
            new { trips = batch.Length, amount = batch.Sum(o => o.AmountBefore) },
            new { trips = batch.Length, amount = batch.Sum(o => o.AmountAfter) },
            command.Reason
        );
        if (audit.IsFailure)
            return Result.Failure<DeductionRecalculationResult>(audit.Error);

        var loaded = await recalculation.LoadAsync(batch.Select(o => o.TripId).ToArray(), ct);
        foreach (var outdated in batch)
            Recalculate(loaded[outdated.TripId], outdated.NewRate, command, trips, clock.GetUtcNow().UtcDateTime);
        await unitOfWork.SaveChangesAsync(ct);
        await MobileOperatorAudit.PublishAsync(bus, audit.Value);
        return Result.Success(new DeductionRecalculationResult(batch.Length, found.Count > BatchSize));
    }

    private static void Recalculate(
        Trip trip,
        StandardMileageRate? rate,
        RecalculateDeductionsCommand command,
        ITripRepository trips,
        DateTime now
    )
    {
        var before = new TripDeduction(
            TripDeductionStatus.Calculated,
            RatePerMile: trip.DeductionRatePerMile,
            Amount: trip.DeductionAmount
        );
        trip.FixDeduction(rate, now);
        trips.AddDeductionChange(
            TripDeductionChange.Record(
                trip,
                TripDeductionChange.RateRecalculated,
                trip.Purpose,
                before,
                command.Reason!.Trim(),
                command.Actor.UserId,
                now
            )
        );
    }
}
