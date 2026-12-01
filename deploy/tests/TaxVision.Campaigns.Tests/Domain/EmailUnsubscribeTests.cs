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
        var first = EmailUnsubscribe.Issue(TenantId, "Client@Example.com", null, Now).Value;
        var second = EmailUnsubscribe.Issue(TenantId, "client@example.com", null, Now).Value;

        Assert.NotEqual(first.Token, second.Token);
        Assert.True(first.Token.Length >= 40);
        Assert.DoesNotContain("client", first.Token, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(TenantId.ToString("N"), first.Token, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("client@example.com", first.Email);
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
