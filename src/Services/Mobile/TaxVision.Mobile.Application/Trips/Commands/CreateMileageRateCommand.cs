using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Trips.Commands;

/// <summary>La oficina crea una tarifa de reembolso.</summary>
public sealed record CreateMileageRateCommand(Guid TenantId, Guid UserId, CreateRateInput Input);

public static class CreateMileageRateHandler
{
    public static async Task<Result<MileageRateResponse>> Handle(
        CreateMileageRateCommand cmd,
        ITripRepository trips,
        IStandardMileageRates rates,
        IUnitOfWork work,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var now = clock.GetUtcNow().UtcDateTime;
        var today = (await rates.BookAsync(cmd.TenantId, ct)).LocalDate(now);
        var created = MileageRate.Create(
            cmd.TenantId,
            cmd.Input.Purpose,
            cmd.Input.EffectiveFrom,
            cmd.Input.RatePerMile,
            cmd.Input.Currency,
            cmd.UserId,
            today,
            now
        );
        if (created.IsFailure)
            return Result.Failure<MileageRateResponse>(created.Error);
        trips.AddRate(created.Value);
        await work.SaveChangesAsync(ct);
        return Result.Success(MileageRateResponse.From(created.Value, today));
    }
}
