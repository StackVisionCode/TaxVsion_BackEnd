using System.Security.Cryptography;
using System.Text;
using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.Unsubscribes;

/// <summary>
/// MAIL-02 (SCR-PE): suscripción al correo de campañas de un destinatario de la oficina (por correo normalizado y,
/// si se sabe, su cliente). Cada envío lleva un token opaco y aleatorio para el enlace de baja: no revela el correo ni
/// la oficina y no se puede adivinar. CA-23: solo se guarda el hash de cada token. La baja es idempotente y Campaigns
/// la respeta al armar cada audiencia.
/// </summary>
public sealed class EmailUnsubscribe : AggregateRoot
{
    public const int TokenBytes = 32;
    public const int MaxTokenLength = 64;

    private readonly List<EmailUnsubscribeToken> _tokens = [];

    private EmailUnsubscribe() { }

    public string Email { get; private set; } = default!;
    public Guid? CustomerId { get; private set; }
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UnsubscribedAtUtc { get; private set; }
    public EmailUnsubscribeSource? Source { get; private set; }

    public bool IsUnsubscribed => UnsubscribedAtUtc is not null;

    /// <summary>Hashes de los tokens enviados; todos siguen sirviendo para darse de baja.</summary>
    public IReadOnlyList<EmailUnsubscribeToken> Tokens => _tokens;

    public static Result<EmailUnsubscribe> Issue(Guid tenantId, string email, Guid? customerId, DateTime nowUtc)
    {
        var normalized = EmailAddress.Normalize(email);
        if (tenantId == Guid.Empty || normalized is null)
            return Result.Failure<EmailUnsubscribe>(
                new Error("EmailUnsubscribe.InvalidRecipient", "A valid email address is required.")
            );

        var row = new EmailUnsubscribe
        {
            Id = Guid.NewGuid(),
            Email = normalized,
            CustomerId = customerId,
            CreatedAtUtc = nowUtc,
        };
        row.SetTenant(tenantId);
        return Result.Success(row);
    }

    /// <summary>Registra la baja. Devuelve false si ya estaba dada de baja (no cambia nada).</summary>
    public bool Unsubscribe(DateTime nowUtc, EmailUnsubscribeSource source)
    {
        if (IsUnsubscribed)
            return false;
        UnsubscribedAtUtc = nowUtc;
        Source = source;
        return true;
    }

    /// <summary>PB-13: vuelve a suscribir desde el portal; la prueba se guarda aparte. False si no estaba de baja.</summary>
    public bool Resubscribe()
    {
        if (!IsUnsubscribed)
            return false;
        UnsubscribedAtUtc = null;
        Source = null;
        return true;
    }

    /// <summary>CA-23: token nuevo para el enlace de un envío. Se devuelve una sola vez; la fila guarda su hash.</summary>
    public string IssueToken(DateTime nowUtc)
    {
        var token = NewToken();
        _tokens.Add(EmailUnsubscribeToken.For(this, HashToken(token), nowUtc));
        return token;
    }

    /// <summary>SHA-256 en hexadecimal: el token es aleatorio de 256 bits, no hace falta sal.</summary>
    public static string HashToken(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    // 256 bits en base64url: sin datos del destinatario dentro.
    private static string NewToken() =>
        Convert
            .ToBase64String(RandomNumberGenerator.GetBytes(TokenBytes))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
