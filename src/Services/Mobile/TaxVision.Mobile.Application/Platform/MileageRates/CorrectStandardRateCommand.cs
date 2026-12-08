using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;
using Wolverine;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>Corrige una tasa publicada: crea la versión siguiente. Los viajes cerrados no cambian solos.</summary>
public sealed record CorrectStandardRateCommand(
    Guid RateId,
    decimal RatePerMile,
    string? Source,
    string? SourceUrl,
    string? Reason,
    MileageOperator Actor
);

public static class CorrectStandardRateHandler
{
    public static async Task<Result<StandardRateItem>> Handle(
        CorrectStandardRateCommand command,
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
        var corrected = rate.Correct(
            command.RatePerMile,
            command.Source,
            command.SourceUrl,
            command.Reason,
            command.Actor.UserId,
            clock.GetUtcNow().UtcDateTime
        );
        if (corrected.IsFailure)
            return Result.Failure<StandardRateItem>(corrected.Error);
        var audit = StandardRateChange.Audit(
            command.Actor,
            MobileOperatorAudit.MileageRateCorrected,
            corrected.Value,
            before,
            command.Reason
        );
        rates.Add(corrected.Value);
        await unitOfWork.SaveChangesAsync(ct);
        await MobileOperatorAudit.PublishAsync(bus, audit);
        return Result.Success(StandardRateItem.From(corrected.Value, await rates.AllAsync(ct)));
    }
}
