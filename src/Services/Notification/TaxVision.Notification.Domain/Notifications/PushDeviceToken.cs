using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Notification.Domain.Notifications;

public enum PushPlatform
{
    Fcm,
    Apns,
    Web,

    /// <summary>Token de PushKit: solo para llamadas entrantes. Nunca recibe avisos normales.</summary>
    ApnsVoip,
}

/// <summary>
/// Token de dispositivo (FCM/APNs) de un usuario, para el canal
/// <see cref="NotificationChannel.Push"/>. Un token es unico por tenant — si
/// llega un token ya registrado (reinstalación, u otro usuario en el mismo
/// dispositivo compartido), <see cref="Reactivate"/> reasigna el owner en vez
/// de crear una fila duplicada.
/// </summary>
public sealed class PushDeviceToken : TenantEntity
{
    private PushDeviceToken() { }

    [UserReference(UserReferenceKind.Credential, HandledBy = "UserLifecyclePushDeviceConsumer")]
    public Guid UserId { get; private set; }
    public PushPlatform Platform { get; private set; }
    public string Token { get; private set; } = default!;

    /// <summary>F3-01 (CA-21): huella SHA-256 del token. Se busca por ella; el token se guarda cifrado.</summary>
    public string TokenHash { get; private set; } = default!;
    public string? DeviceId { get; private set; }
    public bool IsActive { get; private set; }
    public DateTime RegisteredAtUtc { get; private set; }
    public DateTime? RevokedAtUtc { get; private set; }

    /// <summary>Sesión de Auth que hizo la última alta (claim <c>sid</c>). Null en filas viejas o sin claim.</summary>
    public Guid? SessionId { get; private set; }

    /// <summary>Última alta vista; se refresca como mucho cada 12 h (el alta se repite en cada entrada).</summary>
    public DateTime? LastSeenAtUtc { get; private set; }

    /// <summary>
    /// La app sabe mostrar el timbre por su cuenta: no recibe el aviso normal de llamada entrante. Lo declara ella en
    /// cada alta, así que una versión vieja sigue con el aviso de siempre.
    /// </summary>
    public bool RingsCalls { get; private set; }

    /// <summary>Tope de la columna.</summary>
    public const int MaxTokenLength = 400;

    private static readonly TimeSpan LastSeenRefresh = TimeSpan.FromHours(12);

    /// <summary>Huella del token (hex en mayúsculas). Igual en cada alta del mismo token.</summary>
    public static string HashOf(string token) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token.Trim())));

    /// <summary>El token VoIP viaja en la ruta de APNs: solo hexadecimal.</summary>
    public static bool IsValidToken(PushPlatform platform, string? token)
    {
        var trimmed = token?.Trim();
        return !string.IsNullOrEmpty(trimmed)
            && trimmed.Length <= MaxTokenLength
            && (platform != PushPlatform.ApnsVoip || trimmed.All(char.IsAsciiHexDigit));
    }

    public static Result<PushDeviceToken> Register(
        Guid tenantId,
        Guid userId,
        PushPlatform platform,
        string token,
        string? deviceId,
        Guid? sessionId = null,
        DateTime? nowUtc = null,
        bool ringsCalls = false
    )
    {
        if (tenantId == Guid.Empty)
            return Result.Failure<PushDeviceToken>(new Error("PushDeviceToken.Tenant", "Tenant is required."));
        if (userId == Guid.Empty)
            return Result.Failure<PushDeviceToken>(new Error("PushDeviceToken.User", "User is required."));
        if (string.IsNullOrWhiteSpace(token))
            return Result.Failure<PushDeviceToken>(new Error("PushDeviceToken.Token", "Token is required."));

        var now = nowUtc ?? DateTime.UtcNow;
        var entity = new PushDeviceToken
        {
            Id = Guid.NewGuid(),
            UserId = userId,
            Platform = platform,
            Token = token.Trim(),
            TokenHash = HashOf(token),
            DeviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId.Trim(),
            IsActive = true,
            RegisteredAtUtc = now,
            SessionId = sessionId,
            LastSeenAtUtc = now,
            RingsCalls = ringsCalls,
        };
        entity.SetTenant(tenantId);
        return Result.Success(entity);
    }

    /// <summary>La sesión nueva se queda el token: un fin de sesión viejo que llegue tarde ya no lo apaga.</summary>
    public void Reactivate(
        Guid userId,
        PushPlatform platform,
        string? deviceId,
        Guid? sessionId = null,
        DateTime? nowUtc = null,
        bool ringsCalls = false
    )
    {
        UserId = userId;
        Platform = platform;
        DeviceId = string.IsNullOrWhiteSpace(deviceId) ? null : deviceId.Trim();
        IsActive = true;
        RevokedAtUtc = null;
        SessionId = sessionId;
        RingsCalls = ringsCalls;
        var now = nowUtc ?? DateTime.UtcNow;
        if (LastSeenAtUtc is not { } seen || now - seen >= LastSeenRefresh)
            LastSeenAtUtc = now;
    }

    /// <summary>
    /// CMP-030: el token tuvo actividad (alta o renovación) en los últimos <paramref name="maxIdle"/>. Vale también para
    /// los tokens sin <see cref="SessionId"/>, que no caen con el fin de sesión.
    /// </summary>
    public bool IsFreshAt(DateTime nowUtc, TimeSpan maxIdle) => (LastSeenAtUtc ?? RegisteredAtUtc) >= nowUtc - maxIdle;

    public void Revoke()
    {
        IsActive = false;
        RevokedAtUtc = DateTime.UtcNow;
    }
}
