using BuildingBlocks.Platform;
using Microsoft.EntityFrameworkCore;
using TaxVision.Postmaster.Domain.Feedback;
using TaxVision.Postmaster.Domain.Idempotency;
using TaxVision.Postmaster.Domain.Sending;
using TaxVision.Postmaster.Infrastructure.Retention;

namespace TaxVision.Postmaster.Tests.Integration;

/// <summary>
/// NR-17: los envíos de la demo pública (dirección y asunto del prospecto) siguen el plazo de la reserva: el del
/// código se borra a las 72 h y el resto a los 24 meses, con sus destinatarios, eventos, intentos, avisos e
/// idempotencia. Los demás envíos no se tocan.
/// </summary>
[Collection(PostmasterTemporaryDatabase.Collection)]
public sealed class DemoProspectSendRetentionPurgerTests : IAsyncLifetime
{
    private readonly PostmasterTemporaryDatabase _database = new("pmsdemo");

    public Task InitializeAsync() => _database.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact(Timeout = 120_000)]
    public async Task Demo_sends_are_deleted_with_their_children_when_their_term_ends()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        var expiredCode = await SeedAsync(DemoProspectRetention.VerificationCodeTemplate, now.AddHours(-73));
        var liveCode = await SeedAsync(DemoProspectRetention.VerificationCodeTemplate, now.AddHours(-71));
        var expiredConfirmed = await SeedAsync("demo.confirmed.v1", now.AddMonths(-25));
        var liveConfirmed = await SeedAsync("demo.confirmed.v1", now.AddMonths(-23));
        var office = await SeedAsync("invoice.sent.v1", now.AddMonths(-25));

        int purged;
        await using (var db = _database.NewContext())
            purged = await new DemoProspectSendRetentionPurger(db).PurgeAsync(
                now,
                batchSize: 1,
                CancellationToken.None
            );

        Assert.Equal(2, purged);
        var kept = new[] { liveCode, liveConfirmed, office }.Order().ToArray();
        await using var verify = _database.NewContext();
        Assert.Equal(kept, (await verify.SentMessages.IgnoreQueryFilters().Select(m => m.Id).ToListAsync()).Order());
        Assert.Equal(
            kept,
            (await verify.SentMessageRecipients.IgnoreQueryFilters().Select(r => r.SentMessageId).ToListAsync()).Order()
        );
        Assert.Equal(kept, (await verify.DeliveryFeedbackReceipts.Select(r => r.SentMessageId).ToListAsync()).Order());
        Assert.Equal(
            kept,
            (
                await verify.EmailIdempotencies.IgnoreQueryFilters().Select(i => i.SentMessageId!.Value).ToListAsync()
            ).Order()
        );
        Assert.DoesNotContain(
            await verify.SentMessageEvents.IgnoreQueryFilters().Select(e => e.SentMessageId).ToListAsync(),
            id => id == expiredCode || id == expiredConfirmed
        );
    }

    private async Task<Guid> SeedAsync(string templateKey, DateTime queuedAtUtc)
    {
        var tenantId = Guid.NewGuid();
        var key = Guid.NewGuid().ToString("N");
        var message = SentMessage
            .Queue(
                tenantId,
                key,
                "Your demo",
                "no-reply@example.test",
                EmailStream.Transactional,
                "system-smtp",
                null,
                null,
                null,
                null,
                templateKey,
                queuedAtUtc
            )
            .Value;
        message.AddRecipient($"{key}@example.test", RecipientType.To, null);
        message.MarkAsSending();
        message.MarkAsSent($"provider-{message.Id:N}", queuedAtUtc);
        var idempotency = EmailIdempotency.Reserve(tenantId, key, queuedAtUtc, TimeSpan.FromDays(7)).Value;
        idempotency.Complete(message.Id, queuedAtUtc);

        await using var db = _database.NewContext();
        db.SentMessages.Add(message);
        db.EmailIdempotencies.Add(idempotency);
        db.DeliveryFeedbackReceipts.Add(DeliveryFeedbackReceipt.Create("Smtp2Go", key, message.Id, queuedAtUtc));
        await db.SaveChangesAsync();
        return message.Id;
    }
}
