namespace TaxVision.Auth.Domain.Platform;

/// <summary>
/// Códigos USPS de 2 letras: 50 estados, DC, territorios, estados asociados y correo militar. Misma lista que Tenant
/// (<c>TaxVision.Tenant.Domain.ValueObjects.UsStateCodes</c>); Auth no lee su dominio.
/// </summary>
public static class UsStateCodes
{
    private static readonly HashSet<string> Codes = new(StringComparer.Ordinal)
    {
        "AL",
        "AK",
        "AZ",
        "AR",
        "CA",
        "CO",
        "CT",
        "DE",
        "FL",
        "GA",
        "HI",
        "ID",
        "IL",
        "IN",
        "IA",
        "KS",
        "KY",
        "LA",
        "ME",
        "MD",
        "MA",
        "MI",
        "MN",
        "MS",
        "MO",
        "MT",
        "NE",
        "NV",
        "NH",
        "NJ",
        "NM",
        "NY",
        "NC",
        "ND",
        "OH",
        "OK",
        "OR",
        "PA",
        "RI",
        "SC",
        "SD",
        "TN",
        "TX",
        "UT",
        "VT",
        "VA",
        "WA",
        "WV",
        "WI",
        "WY",
        "DC",
        "AS",
        "GU",
        "MP",
        "PR",
        "VI",
        "UM",
        "FM",
        "MH",
        "PW",
        "AA",
        "AE",
        "AP",
    };

    /// <summary>Compara en mayúsculas: el llamador normaliza antes.</summary>
    public static bool IsValid(string code) => Codes.Contains(code);
}
