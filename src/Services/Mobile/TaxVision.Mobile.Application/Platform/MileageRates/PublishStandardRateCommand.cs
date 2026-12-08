using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;
using Wolverine;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>Publica una tasa nueva del IRS.</summary>
public sealed record PublishStandardRateCommand(
    string? Purpose,
    DateOnly EffectiveFrom,
    decimal RatePerMile,
    string? Source,
    string? SourceUrl,
    MileageOperator Actor
);

public static class PublishStandardRateHandler
{
    public static async Task<Result<StandardRateItem>> Handle(
        PublishStandardRateCommand command,
        IStandardMileageRates rates,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var all = await rates.AllAsync(ct);
        var purpose = command.Purpose ?? string.Empty;
        var published = StandardMileageRate.Publish(
            new(purpose, command.EffectiveFrom, command.RatePerMile, StandardMileageRate.UsDollar),
            command.Source,
            command.SourceUrl,
            all.Where(r => r.Purpose == purpose && r.EffectiveFrom == command.EffectiveFrom).ToArray(),
            command.Actor.UserId,
            clock.GetUtcNow().UtcDateTime
        );
        if (published.IsFailure)
            return Result.Failure<StandardRateItem>(published.Error);
        var rate = published.Value;
        var audit = StandardRateChange.Audit(command.Actor, MobileOperatorAudit.MileageRatePublished, rate, null, null);
        rates.Add(rate);
        await unitOfWork.SaveChangesAsync(ct);
        await MobileOperatorAudit.PublishAsync(bus, audit);
        return Result.Success(StandardRateItem.From(rate, [.. all, rate]));
    }
}
