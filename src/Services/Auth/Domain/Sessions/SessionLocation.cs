using BuildingBlocks.Results;

namespace TaxVision.Auth.Domain.Sessions;

/// <summary>
/// Ubicación aproximada de una sesión, resuelta por su IP al crearla. Sin país no hay ubicación; las
/// coordenadas solo se guardan si son creíbles (nunca 0,0) y redondeadas a 1 decimal (~11 km, D-58).
/// </summary>
public sealed class SessionLocation
{
    public const string DbIpSource = "DB-IP";
    private const int MaxTextLength = 128;

    private SessionLocation() { }

    public string CountryCode { get; private set; } = default!;
    public string? Region { get; private set; }
    public string? City { get; private set; }
    public double? Latitude { get; private set; }
    public double? Longitude { get; private set; }
    public string Source { get; private set; } = DbIpSource;
    public DateTime ResolvedAtUtc { get; private set; }

    public static Result<SessionLocation> Create(
        string? countryCode,
        string? region,
        string? city,
        double? latitude,
        double? longitude,
        DateTime resolvedAtUtc
    )
    {
        var country = countryCode?.Trim().ToUpperInvariant();
        if (country is not { Length: 2 } || !country.All(char.IsAsciiLetterUpper))
            return Result.Failure<SessionLocation>(
                new Error("SessionLocation.Country", "Country must be two letters.")
            );

        var credible =
            latitude is >= -90 and <= 90 && longitude is >= -180 and <= 180 && !(latitude == 0 && longitude == 0);

        return Result.Success(
            new SessionLocation
            {
                CountryCode = country,
                Region = Text(region),
                City = Text(city),
                Latitude = credible ? RoundCoordinate(latitude) : null,
                Longitude = credible ? RoundCoordinate(longitude) : null,
                Source = DbIpSource,
                ResolvedAtUtc = resolvedAtUtc,
            }
        );
    }

    /// <summary>Regla de D-58: 1 decimal (~11 km).</summary>
    public static double? RoundCoordinate(double? value) => value is { } exact ? Math.Round(exact, 1) : null;

    /// <summary>D-113: aplica la regla de D-58 a las coordenadas guardadas antes de ella. True si cambió algo.</summary>
    internal bool RoundCoordinates()
    {
        var latitude = RoundCoordinate(Latitude);
        var longitude = RoundCoordinate(Longitude);
        if (latitude == Latitude && longitude == Longitude)
            return false;
        Latitude = latitude;
        Longitude = longitude;
        return true;
    }

    private static string? Text(string? value)
    {
        var trimmed = value?.Trim();
        if (string.IsNullOrEmpty(trimmed))
            return null;
        return trimmed.Length <= MaxTextLength ? trimmed : trimmed[..MaxTextLength];
    }
}
