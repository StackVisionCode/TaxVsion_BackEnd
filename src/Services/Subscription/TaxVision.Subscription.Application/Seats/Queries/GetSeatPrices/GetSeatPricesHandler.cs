using BuildingBlocks.Results;
using TaxVision.Subscription.Application.Abstractions;
using TaxVision.Subscription.Domain.Pricing;
using TaxVision.Subscription.Domain.Seats;

namespace TaxVision.Subscription.Application.Seats.Queries.GetSeatPrices;

public static class GetSeatPricesHandler
{
    public static async Task<Result<IReadOnlyList<SeatPriceResponse>>> Handle(
        GetSeatPricesQuery query,
        ISeatPricingRepository seatPricing,
        CancellationToken ct
    )
    {
        var pricing = await seatPricing.GetAsync(ct);
        if (pricing is null)
            return Result.Failure<IReadOnlyList<SeatPriceResponse>>(
                new Error("SeatPricing.NotFound", "Seat pricing catalog does not exist.")
            );

        var prices = new List<SeatPriceResponse>();
        foreach (var seatType in Enum.GetValues<SeatType>())
        {
            var contracted = pricing.ContractedPriceFor(seatType);
            prices.Add(
                new SeatPriceResponse(
                    seatType.ToString(),
                    SeatTypeNames.Of(seatType),
                    contracted.Monthly?.Amount,
                    contracted.Yearly?.Amount,
                    contracted.EditionId,
                    pricing.EditionVersionFor(seatType)
                )
            );
        }

        return Result.Success<IReadOnlyList<SeatPriceResponse>>(prices);
    }
}
