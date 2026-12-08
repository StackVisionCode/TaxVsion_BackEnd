using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Mobile.Domain.Trips;

/// <summary>
/// Versión de una tasa estándar del IRS (catálogo global, de ninguna oficina). Una versión publicada no se edita:
/// corregirla crea la siguiente y la anterior queda como historial.
/// </summary>
public sealed class StandardMileageRate
{
    public const string UsDollar = "USD";
    public const decimal MaxRatePerMile = 10m;
    public const int MaxSourceLength = 128;
    public const int MaxUrlLength = 300;
    public const int MaxReasonLength = 500;

    private StandardMileageRate() { }

    public Guid Id { get; private set; }
    public string Purpose { get; private set; } = string.Empty;
    public DateOnly EffectiveFrom { get; private set; }
    public decimal RatePerMile { get; private set; }
    public string Currency { get; private set; } = string.Empty;

    /// <summary>Documento del IRS que fija la tasa.</summary>
    public string Source { get; private set; } = string.Empty;
    public string? SourceUrl { get; private set; }
    public int Version { get; private set; }
    public StandardMileageRateStatus Status { get; private set; }

    /// <summary>Motivo de la corrección; vacío en la primera versión.</summary>
    public string? Reason { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que publicó la versión; vacío si vino sembrada.")]
    public Guid? CreatedBy { get; private set; }
    public string? ClosedReason { get; private set; }
    public DateTime? ClosedAtUtc { get; private set; }

    [UserReference(UserReferenceKind.Provenance, Note = "Operador que corrigió o retiró la versión.")]
    public Guid? ClosedBy { get; private set; }

    /// <summary>Fila sembrada. Id estable por propósito y fecha, para que la siembra sea idempotente.</summary>
    public static StandardMileageRate Seed(RatePeriod period, string source, string url, DateTime createdAtUtc) =>
        new()
        {
            Id = StableId(period.Purpose, period.EffectiveFrom),
            Purpose = period.Purpose,
            EffectiveFrom = period.EffectiveFrom,
            RatePerMile = period.RatePerMile,
            Currency = period.Currency,
            Source = source,
            SourceUrl = url,
            Version = 1,
            Status = StandardMileageRateStatus.Published,
            CreatedAtUtc = createdAtUtc,
        };

    /// <param name="previous">Versiones que ya existen para ese propósito y fecha (p. ej. retiradas).</param>
    public static Result<StandardMileageRate> Publish(
        RatePeriod period,
        string? source,
        string? url,
        IReadOnlyList<StandardMileageRate> previous,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (!TripPurpose.IsDeductible(period.Purpose))
            return Result.Failure<StandardMileageRate>(StandardMileageRateErrors.InvalidPurpose);
        if (period.EffectiveFrom.Year < 2000 || period.EffectiveFrom.Year > nowUtc.Year + 1)
            return Result.Failure<StandardMileageRate>(StandardMileageRateErrors.InvalidDate);
        if (Validate(period.RatePerMile, source, url, actorUserId) is { } invalid)
            return Result.Failure<StandardMileageRate>(invalid);
        if (previous.Any(p => p.Status == StandardMileageRateStatus.Published))
            return Result.Failure<StandardMileageRate>(StandardMileageRateErrors.AlreadyPublished);
        var version = previous.Count == 0 ? 1 : previous.Max(p => p.Version) + 1;
        return Result.Success(
            NewVersion(period with { Currency = UsDollar }, source!, url!, version, null, actorUserId, nowUtc)
        );
    }

    /// <summary>Cierra esta versión y devuelve la que la reemplaza. Si algo no vale, no cambia nada.</summary>
    public Result<StandardMileageRate> Correct(
        decimal ratePerMile,
        string? source,
        string? url,
        string? reason,
        Guid actorUserId,
        DateTime nowUtc
    )
    {
        if (Status != StandardMileageRateStatus.Published)
            return Result.Failure<StandardMileageRate>(StandardMileageRateErrors.NotPublished);
        if (Validate(ratePerMile, source, url, actorUserId) is { } invalid)
            return Result.Failure<StandardMileageRate>(invalid);
        if (!IsValidReason(reason))
            return Result.Failure<StandardMileageRate>(StandardMileageRateErrors.InvalidReason);
        if (ratePerMile == RatePerMile && source!.Trim() == Source && url!.Trim() == SourceUrl)
            return Result.Failure<StandardMileageRate>(StandardMileageRateErrors.NoChange);
        Close(StandardMileageRateStatus.Superseded, reason!, actorUserId, nowUtc);
        return Result.Success(
            NewVersion(
                new(Purpose, EffectiveFrom, ratePerMile, Currency),
                source!,
                url!,
                Version + 1,
                reason!.Trim(),
                actorUserId,
                nowUtc
            )
        );
    }

    /// <summary>Retira una tasa publicada por error (p. ej. con la fecha equivocada).</summary>
    public Result Withdraw(string? reason, Guid actorUserId, DateTime nowUtc)
    {
        if (Status != StandardMileageRateStatus.Published)
            return Result.Failure(StandardMileageRateErrors.NotPublished);
        if (!IsValidReason(reason))
            return Result.Failure(StandardMileageRateErrors.InvalidReason);
        if (actorUserId == Guid.Empty)
            return Result.Failure(StandardMileageRateErrors.ActorRequired);
        Close(StandardMileageRateStatus.Withdrawn, reason!, actorUserId, nowUtc);
        return Result.Success();
    }

    public static bool IsValidReason(string? reason) =>
        !string.IsNullOrWhiteSpace(reason) && reason.Trim().Length <= MaxReasonLength;

    private void Close(StandardMileageRateStatus status, string reason, Guid actorUserId, DateTime nowUtc)
    {
        Status = status;
        ClosedReason = reason.Trim();
        ClosedBy = actorUserId;
        ClosedAtUtc = nowUtc;
    }

    private static Error? Validate(decimal rate, string? source, string? url, Guid actorUserId)
    {
        if (rate <= 0 || rate > MaxRatePerMile || decimal.Round(rate, 4) != rate)
            return StandardMileageRateErrors.InvalidRate;
        if (string.IsNullOrWhiteSpace(source) || source.Trim().Length > MaxSourceLength)
            return StandardMileageRateErrors.InvalidDocument;
        if (!IsIrsUrl(url))
            return StandardMileageRateErrors.InvalidUrl;
        return actorUserId == Guid.Empty ? StandardMileageRateErrors.ActorRequired : null;
    }

    // Solo enlaces del IRS: una tarifa propia no puede pasar por oficial.
    private static bool IsIrsUrl(string? url) =>
        url?.Trim() is { Length: > 0 and <= MaxUrlLength } value
        && Uri.TryCreate(value, UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttps
        && uri.UserInfo.Length == 0
        && (uri.Host == "irs.gov" || uri.Host.EndsWith(".irs.gov", StringComparison.Ordinal));

    private static StandardMileageRate NewVersion(
        RatePeriod period,
        string source,
        string url,
        int version,
        string? reason,
        Guid actorUserId,
        DateTime nowUtc
    ) =>
        new()
        {
            Id = Guid.NewGuid(),
            Purpose = period.Purpose,
            EffectiveFrom = period.EffectiveFrom,
            RatePerMile = period.RatePerMile,
            Currency = period.Currency,
            Source = source.Trim(),
            SourceUrl = url.Trim(),
            Version = version,
            Status = StandardMileageRateStatus.Published,
            Reason = reason,
            CreatedBy = actorUserId,
            CreatedAtUtc = nowUtc,
        };

    private static Guid StableId(string purpose, DateOnly from)
    {
        var hash = System.Security.Cryptography.SHA256.HashData(
            System.Text.Encoding.UTF8.GetBytes($"irs-standard-rate:{purpose}:{from:yyyy-MM-dd}")
        );
        return new Guid(hash.AsSpan(0, 16));
    }
}
