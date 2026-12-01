using System.Security.Cryptography;
using BuildingBlocks.Domain;
using BuildingBlocks.Results;

namespace TaxVision.Campaigns.Domain.Unsubscribes;

/// <summary>
/// MAIL-02 (SCR-PE): suscripción al correo de campañas de un destinatario de la oficina (por correo normalizado y,
/// si se sabe, su cliente). Lleva un token opaco y aleatorio para el enlace de baja: no revela el correo ni la
/// oficina y no se puede adivinar. La baja es idempotente y Campaigns la respeta al armar cada audiencia.
/// </summary>
public sealed class EmailUnsubscribe : AggregateRoot
{
    public const int TokenBytes = 32;
    public const int MaxTokenLength = 64;

    private EmailUnsubscribe() { }

    public string Email { get; private set; } = default!;
    public Guid? CustomerId { get; private set; }
    public string Token { get; private set; } = default!;
    public DateTime CreatedAtUtc { get; private set; }
    public DateTime? UnsubscribedAtUtc { get; private set; }
    public EmailUnsubscribeSource? Source { get; private set; }

    public bool IsUnsubscribed => UnsubscribedAtUtc is not null;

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
            Token = NewToken(),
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

    // 256 bits en base64url: sin datos del destinatario dentro.
    private static string NewToken() =>
        Convert
            .ToBase64String(RandomNumberGenerator.GetBytes(TokenBytes))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
}
