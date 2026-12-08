using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;
using Wolverine;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>
/// Corrige tasas publicadas que comparten valor (médica y mudanza): crea la versión siguiente de cada una. Los viajes
/// cerrados no cambian solos.
/// </summary>
public sealed record CorrectStandardRatesCommand(
    IReadOnlyList<Guid>? RateIds,
    decimal RatePerMile,
    string? Source,
    string? SourceUrl,
    string? Reason,
    MileageOperator Actor
);

public static class CorrectStandardRatesHandler
{
    public static async Task<Result<IReadOnlyList<StandardRateItem>>> Handle(
        CorrectStandardRatesCommand command,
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
        var corrected = new List<StandardMileageRate>();
        foreach (var rate in selected.Value)
        {
            var next = rate.Correct(
                command.RatePerMile,
                command.Source,
                command.SourceUrl,
                command.Reason,
                command.Actor.UserId,
                clock.GetUtcNow().UtcDateTime
            );
            if (next.IsSuccess)
                corrected.Add(next.Value);
            // Los demás fallos son iguales para todas: salen en la primera, antes de cambiar nada.
            else if (next.Error != StandardMileageRateErrors.NoChange)
                return Result.Failure<IReadOnlyList<StandardRateItem>>(next.Error);
        }
        if (corrected.Count == 0)
            return Result.Failure<IReadOnlyList<StandardRateItem>>(StandardMileageRateErrors.NoChange);
        var audit = StandardRateChange.Audit(
            command.Actor,
            MobileOperatorAudit.MileageRateCorrected,
            before,
            corrected,
            command.Reason
        );
        foreach (var rate in corrected)
            rates.Add(rate);
        await unitOfWork.SaveChangesAsync(ct);
        await MobileOperatorAudit.PublishAsync(bus, audit);
        return Result.Success(StandardRateItem.From(corrected, await rates.AllAsync(ct)));
    }
}
