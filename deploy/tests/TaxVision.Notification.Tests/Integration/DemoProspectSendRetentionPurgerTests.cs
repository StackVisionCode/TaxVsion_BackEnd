using BuildingBlocks.Platform;
using Microsoft.EntityFrameworkCore;
using TaxVision.Notification.Domain.Notifications;
using TaxVision.Notification.Infrastructure.Retention;

namespace TaxVision.Notification.Tests.Integration;

/// <summary>
/// NR-17: los registros de los correos de la demo pública (datos del prospecto) siguen el plazo de la reserva: el del
/// código se borra a las 72 h y el resto a los 24 meses. Los demás correos quedan para la retención general.
/// </summary>
public sealed class DemoProspectSendRetentionPurgerTests : IAsyncLifetime
{
    private readonly NotificationTempDatabase _database = new("notdemo_");

    public Task InitializeAsync() => _database.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Demo_send_records_are_deleted_when_their_term_ends()
    {
        var now = new DateTime(2026, 12, 4, 12, 0, 0, DateTimeKind.Utc);
        var tenant = Guid.NewGuid();
        var expiredCode = Log(tenant, DemoProspectRetention.VerificationCodeTemplate, now.AddHours(-73));
        var liveCode = Log(tenant, DemoProspectRetention.VerificationCodeTemplate, now.AddHours(-71));
        var expiredConfirmed = Log(tenant, "demo.confirmed.v1", now.AddMonths(-25));
        var liveConfirmed = Log(tenant, "demo.confirmed.v1", now.AddMonths(-23));
        var expiredHost = Log(tenant, "demo.new_booking.v1", now.AddMonths(-24).AddDays(-1));
        var office = Log(tenant, "invoice.sent.v1", now.AddMonths(-25));
        expiredCode.AddDispatchAttempt(NotificationChannel.Email);
        await using (var seed = _database.NewContext())
        {
            seed.NotificationLogs.AddRange(expiredCode, liveCode, expiredConfirmed, liveConfirmed, expiredHost, office);
            await seed.SaveChangesAsync();
        }

        int purged;
        await using (var db = _database.NewContext())
            purged = await new DemoProspectSendRetentionPurger(db).PurgeAsync(
                now,
                batchSize: 1,
                CancellationToken.None
            );

        Assert.Equal(3, purged);
        await using var verify = _database.NewContext();
        var left = await verify.NotificationLogs.IgnoreQueryFilters().Select(l => l.Id).ToListAsync();
        Assert.Equal(new[] { liveCode.Id, liveConfirmed.Id, office.Id }.Order(), left.Order());
        Assert.Empty(await verify.NotificationDispatchAttempts.IgnoreQueryFilters().ToListAsync());
    }

    private static NotificationLog Log(Guid tenantId, string templateKey, DateTime createdAtUtc)
    {
        var log = NotificationLog
            .Create(
                tenantId,
                NotificationChannel.Email,
                NotificationRecipient.ForEmail($"{Guid.NewGuid():N}@example.com").Value,
                "Subject",
                templateKey,
                null,
                null
            )
            .Value;
        typeof(NotificationLog).GetProperty(nameof(NotificationLog.CreatedAtUtc))!.SetValue(log, createdAtUtc);
        return log;
    }
}
