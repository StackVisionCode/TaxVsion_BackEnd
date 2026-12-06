using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Sms.Domain.Rates;

/// <summary>
/// Tarifa estimada por segmento en USD para un prefijo de destino (código de país sin "+", de 1 a 4 dígitos) o la
/// base <see cref="SmsRateCard.BasePrefix"/>. Es de la plataforma, no de una oficina; la cambia un operador.
/// </summary>
public sealed class SmsRate : TenantlessAggregateRoot
{
    public const int MaxPrefixLength = 4;
    public const decimal MaxPricePerSegment = 1m;

    private SmsRate() { }

    public string DestinationPrefix { get; private set; } = SmsRateCard.BasePrefix;
    public decimal PricePerSegmentUsd { get; private set; }
    public DateTime UpdatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que fijó la tarifa; null en el valor sembrado.")]
    public Guid? UpdatedByUserId { get; private set; }

    public static Result<SmsRate> Create(string? prefix, decimal pricePerSegmentUsd, Guid? actorUserId, DateTime nowUtc)
    {
        var valid = Validate(prefix, pricePerSegmentUsd);
        if (valid.IsFailure)
            return Result.Failure<SmsRate>(valid.Error);
        return Result.Success(
            new SmsRate
            {
                DestinationPrefix = prefix!.Trim(),
                PricePerSegmentUsd = pricePerSegmentUsd,
                UpdatedAtUtc = nowUtc,
                UpdatedByUserId = actorUserId,
            }
        );
    }

    public static Result Validate(string? prefix, decimal pricePerSegmentUsd)
    {
        var p = prefix?.Trim();
        var validPrefix =
            p == SmsRateCard.BasePrefix
            || (!string.IsNullOrEmpty(p) && p.Length <= MaxPrefixLength && p.All(char.IsAsciiDigit));
        if (!validPrefix)
            return Result.Failure(SmsRateErrors.InvalidPrefix);
        if (pricePerSegmentUsd is < 0 or > MaxPricePerSegment)
            return Result.Failure(SmsRateErrors.InvalidPrice);
        return Result.Success();
    }

    /// <summary>Cambia el precio. Devuelve false si ya era ese.</summary>
    public bool Reprice(decimal pricePerSegmentUsd, Guid actorUserId, DateTime nowUtc)
    {
        if (PricePerSegmentUsd == pricePerSegmentUsd)
            return false;
        PricePerSegmentUsd = pricePerSegmentUsd;
        UpdatedAtUtc = nowUtc;
        UpdatedByUserId = actorUserId;
        return true;
    }
}

/// <summary>Reglas del conjunto de tarifas: base obligatoria, prefijos únicos y elección por el prefijo más largo.</summary>
public static class SmsRateCard
{
    public const string BasePrefix = "*";
    public const int MaxRates = 250;

    public static Result Validate(IReadOnlyCollection<(string Prefix, decimal Price)> rates)
    {
        if (rates.Count > MaxRates)
            return Result.Failure(SmsRateErrors.TooMany);
        foreach (var (prefix, price) in rates)
        {
            var valid = SmsRate.Validate(prefix, price);
            if (valid.IsFailure)
                return valid;
        }
        var prefixes = rates.Select(r => r.Prefix.Trim()).ToList();
        if (prefixes.Distinct(StringComparer.Ordinal).Count() != prefixes.Count)
            return Result.Failure(SmsRateErrors.DuplicatePrefix);
        if (!prefixes.Contains(BasePrefix))
            return Result.Failure(SmsRateErrors.BaseRequired);
        return Result.Success();
    }

    /// <summary>Precio por segmento para un número E.164: el prefijo más largo que coincide, si no la base; null sin tarifas.</summary>
    public static decimal? PriceFor(string toE164, IEnumerable<SmsRate> rates)
    {
        var digits = toE164.TrimStart('+');
        SmsRate? best = null;
        foreach (var rate in rates)
        {
            var matches =
                rate.DestinationPrefix == BasePrefix
                    ? best is null
                    : digits.StartsWith(rate.DestinationPrefix, StringComparison.Ordinal)
                        && (
                            best is null
                            || best.DestinationPrefix == BasePrefix
                            || rate.DestinationPrefix.Length > best.DestinationPrefix.Length
                        );
            if (matches)
                best = rate;
        }
        return best?.PricePerSegmentUsd;
    }
}

public static class SmsRateErrors
{
    public static readonly Error InvalidPrefix = new(
        "SmsRate.InvalidPrefix",
        $"The destination prefix must be \"{SmsRateCard.BasePrefix}\" or 1 to {SmsRate.MaxPrefixLength} digits (country code without +)."
    );

    public static readonly Error InvalidPrice = new(
        "SmsRate.InvalidPrice",
        $"The price per segment must be between 0 and {SmsRate.MaxPricePerSegment} USD."
    );

    public static readonly Error BaseRequired = new(
        "SmsRate.BaseRequired",
        $"The rates must include the base rate \"{SmsRateCard.BasePrefix}\"."
    );

    public static readonly Error DuplicatePrefix = new("SmsRate.DuplicatePrefix", "Each prefix can appear only once.");

    public static readonly Error TooMany = new("SmsRate.TooMany", $"At most {SmsRateCard.MaxRates} rates are allowed.");

    public static readonly Error ActorRequired = new("SmsRate.ActorRequired", "The operator is required.");
}
