using System.Globalization;
using TaxVision.Customer.Application.Abstractions;
using TaxVision.Customer.Domain.FiscalProfiles;

namespace TaxVision.Customer.Application.Customers.FiscalProfiles;

/// <summary>
/// F3-01 (SP-30): el AGI se guarda cifrado. Mientras el job no mueva un valor viejo, se lee el de la columna en
/// claro; quien conserva el AGI actual al editar usa <see cref="CurrentCipher"/> para no perderlo.
/// </summary>
public static class FiscalAgi
{
    public static byte[]? Protect(decimal? agi, ISensitiveDataProtector protector) =>
        agi is null ? null : protector.Protect(agi.Value.ToString(CultureInfo.InvariantCulture));

    public static decimal? Read(CustomerFiscalProfile? profile, ISensitiveDataProtector protector) =>
        profile is null ? null : Read(profile.PriorYearAgiCipher, profile.LegacyPriorYearAgi, protector);

    public static decimal? Read(byte[]? cipher, decimal? legacy, ISensitiveDataProtector protector) =>
        cipher is null ? legacy : decimal.Parse(protector.Unprotect(cipher), CultureInfo.InvariantCulture);

    /// <summary>El AGI actual en forma cifrada, también si todavía estaba en claro.</summary>
    public static byte[]? CurrentCipher(CustomerFiscalProfile? profile, ISensitiveDataProtector protector) =>
        profile?.PriorYearAgiCipher ?? Protect(profile?.LegacyPriorYearAgi, protector);

    /// <summary>Pasa el valor en claro a cifrado. Devuelve false si no había nada que mover.</summary>
    public static bool MoveLegacy(CustomerFiscalProfile profile, ISensitiveDataProtector protector)
    {
        if (profile.LegacyPriorYearAgi is not { } legacy)
            return false;
        profile.MoveLegacyAgi(protector.Protect(legacy.ToString(CultureInfo.InvariantCulture)));
        return true;
    }
}
