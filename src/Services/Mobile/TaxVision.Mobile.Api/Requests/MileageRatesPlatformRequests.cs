using TaxVision.Mobile.Application.Platform.MileageRates;

namespace TaxVision.Mobile.Api.Requests;

/// <summary>Publica las tasas de un anuncio del IRS. El enlace tiene que ser de irs.gov.</summary>
public sealed record PublishStandardRatesRequest(
    DateOnly EffectiveFrom,
    string? Source,
    string? SourceUrl,
    IReadOnlyList<StandardRateInput>? Rates
);

/// <summary>Corrige a la vez tasas que comparten valor (médica y mudanza).</summary>
public sealed record CorrectStandardRatesRequest(
    IReadOnlyList<Guid>? RateIds,
    decimal RatePerMile,
    string? Source,
    string? SourceUrl,
    string? Reason
);

public sealed record WithdrawStandardRatesRequest(IReadOnlyList<Guid>? RateIds, string? Reason);

public sealed record RecalculateDeductionsRequest(string? Purpose, int Year, string? Reason);

public sealed record ChangeMileagePolicyRequest(int MinimumRetentionYears, string? Reason);
