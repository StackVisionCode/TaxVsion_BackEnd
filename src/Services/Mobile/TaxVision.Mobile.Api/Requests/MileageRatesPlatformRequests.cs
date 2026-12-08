namespace TaxVision.Mobile.Api.Requests;

/// <summary>Publica una tasa del IRS. El enlace tiene que ser de irs.gov.</summary>
public sealed record PublishStandardRateRequest(
    string? Purpose,
    DateOnly EffectiveFrom,
    decimal RatePerMile,
    string? Source,
    string? SourceUrl
);

public sealed record CorrectStandardRateRequest(decimal RatePerMile, string? Source, string? SourceUrl, string? Reason);

public sealed record WithdrawStandardRateRequest(string? Reason);

public sealed record RecalculateDeductionsRequest(string? Purpose, int Year, string? Reason);

public sealed record ChangeMileagePolicyRequest(int MinimumRetentionYears, string? Reason);
