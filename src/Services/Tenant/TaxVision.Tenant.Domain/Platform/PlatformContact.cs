using System.Text.RegularExpressions;
using BuildingBlocks.Results;

namespace TaxVision.Tenant.Domain.Platform;

/// <summary>
/// Contacto público de la plataforma: correo general, teléfono y dirección postal. Todo es opcional,
/// pero una dirección va completa (calle, ciudad, estado y código postal) o no va.
/// </summary>
public sealed partial record PlatformContact
{
    public const int MaxLineLength = 100;
    public const int MaxCityLength = 60;
    public const int MaxStateLength = 60;
    public const int MaxPostalCodeLength = 20;

    public static PlatformContact Empty { get; } = new();

    private PlatformContact() { }

    public string? ContactEmail { get; private init; }

    /// <summary>E.164 (+17282150020).</summary>
    public string? Phone { get; private init; }

    public PlatformContactAddress? Address { get; private init; }

    public static Result<PlatformContact> Create(
        string? contactEmail,
        string? phone,
        string? line1,
        string? line2,
        string? city,
        string? state,
        string? postalCode,
        string? country
    )
    {
        var email = Clean(contactEmail)?.ToLowerInvariant();
        if (email is not null && (email.Length > PlatformSettings.MaxEmailLength || !EmailPattern().IsMatch(email)))
            return Invalid("PlatformSettings.ContactEmail", "Contact email must be a valid email address.");

        var e164 = NormalizePhone(Clean(phone));
        if (Clean(phone) is not null && e164 is null)
            return Invalid(
                "PlatformSettings.Phone",
                "Phone must be a valid number, like (728) 215-0020 or +52 55 1234 5678."
            );

        var address = BuildAddress(line1, line2, city, state, postalCode, country);
        if (address.IsFailure)
            return Result.Failure<PlatformContact>(address.Error);

        return Result.Success(
            new PlatformContact
            {
                ContactEmail = email,
                Phone = e164,
                Address = address.Value,
            }
        );
    }

    /// <summary>Rearma el contacto desde las columnas guardadas (sin validar otra vez).</summary>
    public static PlatformContact FromStored(
        string? contactEmail,
        string? phone,
        string? line1,
        string? line2,
        string? city,
        string? state,
        string? postalCode,
        string? country
    ) =>
        new()
        {
            ContactEmail = contactEmail,
            Phone = phone,
            Address = line1 is null
                ? null
                : new PlatformContactAddress(line1, line2, city ?? "", state ?? "", postalCode ?? "", country ?? "US"),
        };

    private static Result<PlatformContactAddress?> BuildAddress(
        string? line1,
        string? line2,
        string? city,
        string? state,
        string? postalCode,
        string? country
    )
    {
        var parts = new[] { Clean(line1), Clean(line2), Clean(city), Clean(state), Clean(postalCode) };
        if (parts.All(part => part is null))
            return Result.Success<PlatformContactAddress?>(null);

        var (l1, l2, c, s, zip) = (
            parts[0],
            parts[1],
            parts[2],
            parts[3]?.ToUpperInvariant(),
            parts[4]?.ToUpperInvariant()
        );
        if (l1 is null || c is null || s is null || zip is null)
            return InvalidAddress("Address needs street, city, state and postal code.");
        if (l1.Length > MaxLineLength || (l2?.Length ?? 0) > MaxLineLength)
            return InvalidAddress($"Each address line must be at most {MaxLineLength} characters.");
        if (c.Length > MaxCityLength || s.Length > MaxStateLength || zip.Length > MaxPostalCodeLength)
            return InvalidAddress("City, state or postal code is too long.");

        var countryCode = Clean(country)?.ToUpperInvariant() ?? "US";
        if (!CountryPattern().IsMatch(countryCode))
            return InvalidAddress("Country must be a two-letter code, like US.");

        return Result.Success<PlatformContactAddress?>(new PlatformContactAddress(l1, l2, c, s, zip, countryCode));
    }

    // 10 dígitos = EE. UU. (+1); con "+" se respeta el código de país.
    private static string? NormalizePhone(string? phone)
    {
        if (phone is null)
            return null;
        var digits = new string(phone.Where(char.IsDigit).ToArray());
        if (phone.StartsWith('+'))
            return digits.Length is >= 8 and <= 15 && digits[0] != '0' ? $"+{digits}" : null;
        if (digits.Length == 10)
            return $"+1{digits}";
        if (digits.Length == 11 && digits[0] == '1')
            return $"+{digits}";
        return null;
    }

    private static string? Clean(string? value) => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static Result<PlatformContact> Invalid(string code, string message) =>
        Result.Failure<PlatformContact>(new Error(code, message));

    private static Result<PlatformContactAddress?> InvalidAddress(string message) =>
        Result.Failure<PlatformContactAddress?>(new Error("PlatformSettings.Address", message));

    [GeneratedRegex(@"^[^@\s]+@(?:[a-z0-9](?:[a-z0-9-]{0,61}[a-z0-9])?\.)+[a-z]{2,63}$")]
    private static partial Regex EmailPattern();

    [GeneratedRegex("^[A-Z]{2}$")]
    private static partial Regex CountryPattern();
}

/// <summary>Dirección postal de la plataforma.</summary>
public sealed record PlatformContactAddress(
    string Line1,
    string? Line2,
    string City,
    string State,
    string PostalCode,
    string Country
);
