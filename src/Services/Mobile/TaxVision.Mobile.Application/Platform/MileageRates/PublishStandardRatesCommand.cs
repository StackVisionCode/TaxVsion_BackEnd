using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;
using Wolverine;

namespace TaxVision.Mobile.Application.Platform.MileageRates;

/// <summary>Publica las tasas de un anuncio del IRS: todas o ninguna.</summary>
public sealed record PublishStandardRatesCommand(
    DateOnly EffectiveFrom,
    string? Source,
    string? SourceUrl,
    IReadOnlyList<StandardRateInput>? Rates,
    MileageOperator Actor
);

public sealed record StandardRateInput(string? Purpose, decimal RatePerMile);

public static class PublishStandardRatesHandler
{
    public static async Task<Result<IReadOnlyList<StandardRateItem>>> Handle(
        PublishStandardRatesCommand command,
        IStandardMileageRates rates,
        IUnitOfWork unitOfWork,
        IMessageBus bus,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var inputs = command.Rates ?? [];
        if (
            inputs.Count == 0
            || inputs.Any(i => i is null)
            || inputs.DistinctBy(i => i.Purpose).Count() != inputs.Count
        )
            return Result.Failure<IReadOnlyList<StandardRateItem>>(StandardMileageRateErrors.InvalidSelection);
        var all = await rates.AllAsync(ct);
        var now = clock.GetUtcNow().UtcDateTime;
        var published = new List<StandardMileageRate>();
        foreach (var input in inputs)
        {
            var rate = Publish(command, input, all, now);
            if (rate.IsFailure)
                return Result.Failure<IReadOnlyList<StandardRateItem>>(rate.Error);
            published.Add(rate.Value);
        }
        var audit = StandardRateChange.Audit(
            command.Actor,
            MobileOperatorAudit.MileageRatePublished,
            null,
            published,
            null
        );
        foreach (var rate in published)
            rates.Add(rate);
        await unitOfWork.SaveChangesAsync(ct);
        await MobileOperatorAudit.PublishAsync(bus, audit);
        return Result.Success(StandardRateItem.From(published, [.. all, .. published]));
    }

    private static Result<StandardMileageRate> Publish(
        PublishStandardRatesCommand command,
        StandardRateInput input,
        IReadOnlyList<StandardMileageRate> all,
        DateTime now
    )
    {
        var purpose = input.Purpose ?? string.Empty;
        return StandardMileageRate.Publish(
            new(purpose, command.EffectiveFrom, input.RatePerMile, StandardMileageRate.UsDollar),
            command.Source,
            command.SourceUrl,
            all.Where(r => r.Purpose == purpose && r.EffectiveFrom == command.EffectiveFrom).ToArray(),
            command.Actor.UserId,
            now
        );
    }
}
