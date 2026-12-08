using BuildingBlocks.Persistence;
using BuildingBlocks.Results;
using TaxVision.Mobile.Application.Trips.Abstractions;
using TaxVision.Mobile.Domain.Trips;

namespace TaxVision.Mobile.Application.Trips.Commands;

/// <summary>Quita una tarifa de reembolso que empieza hoy o después. Los viajes que ya la usaron la conservan.</summary>
public sealed record RemoveMileageRateCommand(Guid TenantId, Guid UserId, Guid RateId);

public static class RemoveMileageRateHandler
{
    public static async Task<Result> Handle(
        RemoveMileageRateCommand cmd,
        ITripRepository trips,
        IStandardMileageRates rates,
        IUnitOfWork work,
        TimeProvider clock,
        CancellationToken ct
    )
    {
        var rate = await trips.FindRateAsync(cmd.TenantId, cmd.RateId, ct);
        if (rate is null)
            return Result.Failure(TripErrors.RateNotFound);
        var now = clock.GetUtcNow().UtcDateTime;
        var removed = rate.Remove(cmd.UserId, (await rates.BookAsync(cmd.TenantId, ct)).LocalDate(now), now);
        if (removed.IsFailure)
            return removed;
        await work.SaveChangesAsync(ct);
        return Result.Success();
    }
}
