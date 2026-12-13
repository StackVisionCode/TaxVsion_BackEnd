using System.Globalization;
using System.Text;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using TaxVision.Customer.Application.Abstractions;

namespace TaxVision.Customer.Infrastructure.Persistence;

/// <summary>
/// F3-01 (D-67): la fecha de nacimiento se guarda cifrada en <c>DateOfBirthCipher</c>. La columna vieja en claro
/// (<c>DateOfBirth</c>) queda como propiedad sombra hasta que el job la mueve, y <see cref="Index"/> guarda la huella
/// con la que se buscan duplicados.
/// </summary>
internal static class DateOfBirthColumns
{
    public const string Cipher = "DateOfBirthCipher";
    public const string Legacy = "LegacyDateOfBirth";
    public const string LegacyColumn = "DateOfBirth";
    public const string Index = "DateOfBirthIndex";

    // Sin protector (diseño y pruebas viejas) la huella es el texto: nunca pasa en el servicio.
    private const string PlainPrefix = "plain:";

    public static string Text(DateOnly date) => date.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture);

    public static string IndexOf(ISensitiveDataProtector? protector, DateOnly date, Guid tenantId) =>
        protector?.ComputeBlindIndex(Text(date), tenantId) ?? PlainPrefix + Text(date);

    public static IReadOnlyCollection<string> IndexCandidates(
        ISensitiveDataProtector? protector,
        DateOnly date,
        Guid tenantId
    ) => protector?.ComputeBlindIndexCandidates(Text(date), tenantId) ?? [PlainPrefix + Text(date)];
}

/// <summary>Cifra la fecha al guardar y la descifra al leer. Diez bytes son la fecha en texto (sin protector).</summary>
internal sealed class DateOfBirthConverter(ISensitiveDataProtector? protector)
    : ValueConverter<DateOnly, byte[]>(date => Write(protector, date), stored => Read(protector, stored))
{
    private const int PlainLength = 10;

    private static byte[] Write(ISensitiveDataProtector? protector, DateOnly date) =>
        protector?.Protect(DateOfBirthColumns.Text(date)) ?? Encoding.UTF8.GetBytes(DateOfBirthColumns.Text(date));

    private static DateOnly Read(ISensitiveDataProtector? protector, byte[] stored)
    {
        if (stored.Length == PlainLength)
            return Parse(Encoding.UTF8.GetString(stored));
        if (protector is null)
            throw new InvalidOperationException("An encrypted birth date needs the sensitive data protector.");
        return Parse(protector.Unprotect(stored));
    }

    private static DateOnly Parse(string text) => DateOnly.ParseExact(text, "yyyy-MM-dd", CultureInfo.InvariantCulture);
}
