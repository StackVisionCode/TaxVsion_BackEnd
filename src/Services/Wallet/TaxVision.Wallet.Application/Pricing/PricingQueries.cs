using BuildingBlocks.Results;
using TaxVision.Wallet.Application.Wallet.Abstractions;
using TaxVision.Wallet.Domain.Pricing;

namespace TaxVision.Wallet.Application.Pricing;

// ─────────── GET /wallet/rates ───────────
public sealed record GetRatesQuery;

public static class GetRatesHandler
{
    public static async Task<Result<RatesView>> Handle(
        GetRatesQuery query,
        IPriceBookRepository priceBook,
        CancellationToken ct
    )
    {
        var active = await priceBook.GetActiveVersionAsync(ct);
        if (active is null)
            return Result.Failure<RatesView>(PricingErrors.NoActiveVersion);

        var rates = active
            .Rules.Select(r => new RateView(r.Channel.ToString(), r.UnitPriceMicros))
            .OrderBy(r => r.Channel)
            .ToList();
        return Result.Success(new RatesView(active.Version, active.EffectiveFromUtc, rates));
    }
}

// ─────────── GET /wallet/platform/pricing ───────────
public sealed record GetPlatformPricingQuery;

public static class GetPlatformPricingHandler
{
    /// <summary>Cuántas versiones del historial ve la consola.</summary>
    public const int HistorySize = 50;

    public static async Task<Result<PlatformPricingView>> Handle(
        GetPlatformPricingQuery query,
        IPriceBookRepository priceBook,
        CancellationToken ct
    )
    {
        var active = await priceBook.GetActiveVersionAsync(ct);
        var versions = await priceBook.ListVersionsAsync(HistorySize, ct);
        var history = versions
            .Select(v => new PriceBookVersionView(
                v.Version,
                v.EffectiveFromUtc,
                v.CreatedAtUtc,
                v.CreatedByUserId,
                v.Version == active?.Version,
                RatesOf(v)
            ))
            .ToList();
        var current = active is null ? null : new RatesView(active.Version, active.EffectiveFromUtc, RatesOf(active));
        return Result.Success(new PlatformPricingView(current, history));
    }

    private static List<RateView> RatesOf(PriceBookVersion version) =>
        version
            .Rules.Select(r => new RateView(r.Channel.ToString(), r.UnitPriceMicros))
            .OrderBy(r => r.Channel)
            .ToList();
}

// ─────────── POST /wallet/estimate ───────────
public sealed record EstimateQuery(Guid TenantId, PerChannelUnits Units);

public static class EstimateHandler
{
    public static async Task<Result<EstimateView>> Handle(
        EstimateQuery query,
        IPriceBookRepository priceBook,
        IWalletRepository wallets,
        CancellationToken ct
    )
    {
        var active = await priceBook.GetActiveVersionAsync(ct);
        if (active is null)
            return Result.Failure<EstimateView>(PricingErrors.NoActiveVersion);

        long cost = 0;
        var lines = new List<EstimateLine>();
        foreach (var (channel, units) in query.Units.NonZero())
        {
            var price = active.UnitPriceMicros(channel);
            if (price is null)
                return Result.Failure<EstimateView>(PricingErrors.ChannelNotPriced(channel.ToString()));
            var subtotal = units * price.Value;
            cost += subtotal;
            lines.Add(new EstimateLine(channel.ToString(), units, price.Value, subtotal));
        }

        var wallet = await wallets.GetByTenantAsync(query.TenantId, Domain.Wallet.Wallet.DefaultCurrency, ct);
        var available = wallet?.AvailableMicros ?? 0;
        var currency = wallet?.Currency ?? Domain.Wallet.Wallet.DefaultCurrency;
        var sufficient = available >= cost;

        return Result.Success(
            new EstimateView(
                active.Version,
                cost,
                available,
                sufficient,
                sufficient ? 0 : cost - available,
                currency,
                lines
            )
        );
    }
}
