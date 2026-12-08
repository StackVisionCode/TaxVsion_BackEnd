using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using TaxVision.Notification.Application.Push.Apple;

namespace TaxVision.Notification.Infrastructure.Push;

/// <summary>
/// JWT de proveedor de APNs. Apple rechaza uno por envío y uno de más de una hora: se reutiliza 45 minutos, o hasta que
/// la consola cambie la clave.
/// </summary>
public sealed class ApnsTokenProvider(TimeProvider clock, ILogger<ApnsTokenProvider> logger)
{
    private static readonly TimeSpan Lifetime = TimeSpan.FromMinutes(45);
    private readonly object _lock = new();
    private string? _token;
    private AppleCallPushCredentials? _signedWith;
    private DateTimeOffset _issuedAt;

    /// <summary>Null si la clave no sirve para firmar.</summary>
    public string? Get(AppleCallPushCredentials credentials)
    {
        lock (_lock)
        {
            var now = clock.GetUtcNow();
            if (_token is not null && _signedWith == credentials && now - _issuedAt < Lifetime)
                return _token;
            _token = Create(credentials, now);
            _signedWith = credentials;
            _issuedAt = now;
            return _token;
        }
    }

    /// <summary>Apple lo dio por vencido. Solo descarta ese: otro envío pudo renovarlo ya.</summary>
    public void Discard(string token)
    {
        lock (_lock)
        {
            if (_token == token)
                _token = null;
        }
    }

    private string? Create(AppleCallPushCredentials credentials, DateTimeOffset now)
    {
        try
        {
            return Sign(credentials, now);
        }
        catch (Exception ex) when (ex is ArgumentException or CryptographicException)
        {
            // Solo el tipo del error: nada de la clave llega al log.
            logger.LogError("The Apple call key could not be loaded: {Reason}", ex.GetType().Name);
            return null;
        }
    }

    internal static string Sign(AppleCallPushCredentials credentials, DateTimeOffset now)
    {
        using var key = ECDsa.Create();
        key.ImportFromPem(credentials.PrivateKey);
        var header = Encode(new Dictionary<string, object> { ["alg"] = "ES256", ["kid"] = credentials.KeyId });
        var claims = Encode(
            new Dictionary<string, object> { ["iss"] = credentials.TeamId, ["iat"] = now.ToUnixTimeSeconds() }
        );
        var content = $"{header}.{claims}";
        return $"{content}.{Base64Url(key.SignData(Encoding.ASCII.GetBytes(content), HashAlgorithmName.SHA256))}";
    }

    private static string Encode(Dictionary<string, object> value) =>
        Base64Url(JsonSerializer.SerializeToUtf8Bytes(value));

    private static string Base64Url(byte[] value) =>
        Convert.ToBase64String(value).TrimEnd('=').Replace('+', '-').Replace('/', '_');
}
