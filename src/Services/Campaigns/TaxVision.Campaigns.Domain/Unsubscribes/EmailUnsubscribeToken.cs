using BuildingBlocks.Domain;

namespace TaxVision.Campaigns.Domain.Unsubscribes;

/// <summary>CA-23: hash de un token de baja enviado. El token en claro solo viaja en el correo.</summary>
public sealed class EmailUnsubscribeToken : TenantEntity
{
    public const int HashLength = 64;

    private EmailUnsubscribeToken() { }

    public Guid EmailUnsubscribeId { get; private set; }
    public string TokenHash { get; private set; } = default!;
    public DateTime IssuedAtUtc { get; private set; }

    internal static EmailUnsubscribeToken For(EmailUnsubscribe owner, string tokenHash, DateTime nowUtc)
    {
        var token = new EmailUnsubscribeToken
        {
            Id = Guid.NewGuid(),
            EmailUnsubscribeId = owner.Id,
            TokenHash = tokenHash,
            IssuedAtUtc = nowUtc,
        };
        token.SetTenant(owner.TenantId);
        return token;
    }
}
