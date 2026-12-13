using TaxVision.Campaigns.Domain.Unsubscribes;

namespace TaxVision.Campaigns.Tests.Domain;

/// <summary>
/// MAIL-02 (SCR-PE): la baja del correo de campañas se registra por destinatario con un token opaco (no revela el
/// correo ni la oficina) y es idempotente.
/// </summary>
public sealed class EmailUnsubscribeTests
{
    private static readonly Guid TenantId = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 11, 30, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void The_token_is_random_and_reveals_nothing()
    {
        var row = EmailUnsubscribe.Issue(TenantId, "Client@Example.com", null, Now).Value;
        var first = row.IssueToken(Now);
        var second = row.IssueToken(Now);

        Assert.NotEqual(first, second);
        Assert.True(first.Length >= 40);
        Assert.DoesNotContain("client", first, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TenantId.ToString("N"), first, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("client@example.com", row.Email);
    }

    // CA-23: el token no se guarda; solo su hash, y cada uno enviado sigue sirviendo.
    [Fact]
    public void Only_the_hash_of_each_token_is_stored()
    {
        var row = EmailUnsubscribe.Issue(TenantId, "client@example.com", null, Now).Value;

        var first = row.IssueToken(Now);
        var second = row.IssueToken(Now.AddDays(7));

        Assert.Null(typeof(EmailUnsubscribe).GetProperty("Token"));
        Assert.Equal(
            [EmailUnsubscribe.HashToken(first), EmailUnsubscribe.HashToken(second)],
            row.Tokens.Select(t => t.TokenHash)
        );
        Assert.DoesNotContain(row.Tokens, t => t.TokenHash == first || t.TokenHash == second);
        Assert.Equal(64, EmailUnsubscribe.HashToken(first).Length);
    }

    [Fact]
    public void Unsubscribing_twice_is_idempotent()
    {
        var row = EmailUnsubscribe.Issue(TenantId, "client@example.com", Guid.NewGuid(), Now).Value;

        Assert.True(row.Unsubscribe(Now, EmailUnsubscribeSource.OneClick));
        Assert.False(row.Unsubscribe(Now.AddMinutes(5), EmailUnsubscribeSource.Link));

        Assert.True(row.IsUnsubscribed);
        Assert.Equal(Now, row.UnsubscribedAtUtc);
        Assert.Equal(EmailUnsubscribeSource.OneClick, row.Source);
    }

    [Fact]
    public void An_invalid_email_is_rejected()
    {
        Assert.True(EmailUnsubscribe.Issue(TenantId, "not-an-email", null, Now).IsFailure);
    }
}
