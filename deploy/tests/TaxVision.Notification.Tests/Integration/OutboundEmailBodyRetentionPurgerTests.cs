using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Domain.Emailing.Sending;
using TaxVision.Notification.Infrastructure.Retention;

namespace TaxVision.Notification.Tests.Integration;

// F2-03 (CA-14, D-41): a los 90 días el correo enviado pierde su cuerpo; quedan asunto, estado y fechas.
public sealed class OutboundEmailBodyRetentionPurgerTests : IAsyncLifetime
{
    private readonly NotificationTempDatabase _database = new("mailbody_");

    public Task InitializeAsync() => _database.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Sent_emails_older_than_the_cutoff_lose_their_body()
    {
        var tenant = Guid.NewGuid();
        var oldSent = Email(tenant, sent: true);
        var oldQueued = Email(tenant, sent: false);
        var recentSent = Email(tenant, sent: true);
        await using (var seed = _database.NewContext())
        {
            seed.OutboundEmailMessages.AddRange(oldSent, oldQueued, recentSent);
            await seed.SaveChangesAsync();
            var old = DateTime.UtcNow.AddDays(-100);
            await seed
                .OutboundEmailMessages.IgnoreQueryFilters()
                .Where(m => m.Id == oldSent.Id || m.Id == oldQueued.Id)
                .ExecuteUpdateAsync(s => s.SetProperty(m => m.CreatedAtUtc, old));
        }

        int cleared;
        await using (var db = _database.NewContext())
            cleared = await new OutboundEmailBodyRetentionPurger(db).ClearBodiesAsync(
                DateTime.UtcNow.AddDays(-90),
                batchSize: 1,
                CancellationToken.None
            );

        Assert.Equal(1, cleared);
        await using var verify = _database.NewContext();
        var rows = await verify.OutboundEmailMessages.IgnoreQueryFilters().AsNoTracking().ToDictionaryAsync(m => m.Id);
        Assert.Equal(string.Empty, rows[oldSent.Id].HtmlBody);
        Assert.Equal(string.Empty, rows[oldSent.Id].TextBody);
        Assert.Equal("Your return is ready", rows[oldSent.Id].Subject);
        Assert.NotEqual(string.Empty, rows[oldQueued.Id].HtmlBody);
        Assert.NotEqual(string.Empty, rows[recentSent.Id].HtmlBody);
    }

    private static OutboundEmailMessage Email(Guid tenant, bool sent)
    {
        var message = OutboundEmailMessage
            .Create(
                tenant,
                "Your return is ready",
                "<p>Hi Ana, your SSN ends in 1234</p>",
                "Hi Ana",
                EmailPriority.Normal,
                [("ana@example.com", EmailRecipientKind.To, "Ana")],
                "[]",
                null,
                null,
                null,
                null
            )
            .Value;
        if (sent)
        {
            message.MarkSending();
            message.MarkSent("smtp", null);
        }

        return message;
    }
}
