using System.Security.Cryptography;
using System.Text;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;

namespace TaxVision.Auth.Infrastructure.Security;

public sealed class BreachedPasswordOptions
{
    public const string SectionName = "BreachedPasswords";

    public bool Enabled { get; set; } = true;
    public string BaseUrl { get; set; } = "https://api.pwnedpasswords.com/";
    public int TimeoutSeconds { get; set; } = 3;
}

/// <summary>
/// F3-03 (SP-26): consulta por rango (k-anonimato) de Have I Been Pwned. Solo salen los 5 primeros caracteres del
/// SHA-1 de la contraseña; la contraseña y el resto del hash nunca salen. La respuesta trae relleno (conteo 0).
/// </summary>
public sealed class PwnedPasswordsCheck(
    HttpClient http,
    IOptions<BreachedPasswordOptions> options,
    ILogger<PwnedPasswordsCheck> logger
) : IBreachedPasswordCheck
{
    public async Task<bool> IsBreachedAsync(string password, CancellationToken ct)
    {
        if (!options.Value.Enabled || string.IsNullOrEmpty(password))
            return false;

        var hash = Convert.ToHexString(SHA1.HashData(Encoding.UTF8.GetBytes(password)));
        var (prefix, suffix) = (hash[..5], hash[5..]);
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, $"range/{prefix}");
            request.Headers.TryAddWithoutValidation("Add-Padding", "true");
            using var response = await http.SendAsync(request, ct);
            if (!response.IsSuccessStatusCode)
            {
                logger.LogWarning(
                    "Breached password check answered {Status}; the password is not blocked.",
                    (int)response.StatusCode
                );
                return false;
            }

            var body = await response.Content.ReadAsStringAsync(ct);
            foreach (var line in body.Split('\n'))
            {
                var parts = line.Trim().Split(':');
                if (
                    parts.Length == 2
                    && parts[0].Equals(suffix, StringComparison.OrdinalIgnoreCase)
                    && long.TryParse(parts[1], out var count)
                )
                    return count > 0;
            }
            return false;
        }
        catch (Exception exception)
            when (exception is HttpRequestException or TaskCanceledException && !ct.IsCancellationRequested)
        {
            logger.LogWarning(exception, "Breached password check unavailable; the password is not blocked.");
            return false;
        }
    }
}
