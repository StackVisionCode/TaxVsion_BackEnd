using System.Security.Cryptography;
using System.Text;

namespace TaxVision.Customer.Application.Customers.Exports;

/// <summary>
/// CP-08 (D-45): enlace de 24 horas a la exportación con los identificadores completos. El token opaco (256 bits) es
/// la credencial de la descarga; se guarda solo su hash. El archivo, además, pide una contraseña que se muestra una vez.
/// </summary>
public static class FullTaxIdExportLinks
{
    public const string DownloadPathPrefix = "/customers/exports/directory/";
    public const string ArchiveName = "client-directory-full.zip";
    public static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);

    // Sin 0/O, 1/l/I: se copia a mano.
    private const string PasswordAlphabet = "ABCDEFGHJKMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";
    private const int PasswordLength = 20;

    public static string NewToken() =>
        Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string NewPassword() => RandomNumberGenerator.GetString(PasswordAlphabet, PasswordLength);

    public static string Hash(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(token))).ToLowerInvariant();

    /// <summary>Descarta lo que no puede ser un token antes de buscarlo.</summary>
    public static bool IsWellFormed(string? token) =>
        token is { Length: 43 } && token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');
}
