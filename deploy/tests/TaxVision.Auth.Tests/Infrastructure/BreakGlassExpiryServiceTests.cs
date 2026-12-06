using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TaxVision.Auth.Api.Bootstrap;
using TaxVision.Auth.Application.Operators.BreakGlass;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Infrastructure;

/// <summary>SEC-04: la cuenta de emergencia caduca sola (aunque no quede ningún Owner) y la revisión vencida avisa una vez.</summary>
public sealed class BreakGlassExpiryServiceTests : IAsyncLifetime
{
    private BreakGlassTestHost _host = null!;

    public async Task InitializeAsync() => _host = await BreakGlassTestHost.CreateAsync();

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Deactivates_after_expiry()
    {
        var now = DateTime.UtcNow;
        var other = await _host.AddOperatorAsync("support@taxoffix.test", owner: false);
        var account = await _host.AddBreakGlassAsync(now.AddHours(-5));

        await RunAsync(now);

        var expired = await _host.FindAsync(account.Id);
        Assert.NotNull(expired);
        Assert.False(expired.IsActive);
        Assert.Equal(UserDeactivationReason.BreakGlassExpired, expired.DeactivationReason);
        Assert.Equal(account.Id, Assert.Single(_host.Published.OfType<UserDeactivatedIntegrationEvent>()).UserId);
        var audit = Assert.Single(_host.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(BreakGlassNotices.ExpiredAction, audit.Action);
        var alerts = _host.Published.OfType<SecurityAlertIntegrationEvent>().ToList();
        Assert.All(alerts, alert => Assert.Equal(SecurityAlertType.BreakGlassExpired, alert.AlertType));
        Assert.Equal(new[] { other.Id, account.Id }.Order(), alerts.Select(alert => alert.UserId).Order());
    }

    [Fact]
    public async Task Expires_even_when_no_owner_remains()
    {
        var now = DateTime.UtcNow;
        var account = await _host.AddBreakGlassAsync(now.AddHours(-4).AddMinutes(-1));

        await RunAsync(now);

        Assert.False((await _host.FindAsync(account.Id))!.IsActive);
    }

    [Fact]
    public async Task Keeps_an_account_that_has_not_expired()
    {
        var now = DateTime.UtcNow;
        var account = await _host.AddBreakGlassAsync(now.AddHours(-1));

        await RunAsync(now);

        Assert.True((await _host.FindAsync(account.Id))!.IsActive);
        Assert.Empty(_host.Published);
    }

    [Fact]
    public async Task Review_overdue_notice_is_sent_once()
    {
        var now = DateTime.UtcNow;
        var other = await _host.AddOperatorAsync("support@taxoffix.test", owner: false);
        var account = await _host.AddBreakGlassAsync(now.AddHours(-25), active: false);

        await RunAsync(now);
        await RunAsync(now.AddMinutes(10));

        var alert = Assert.Single(_host.Published.OfType<SecurityAlertIntegrationEvent>());
        Assert.Equal(SecurityAlertType.BreakGlassReviewOverdue, alert.AlertType);
        Assert.Equal(other.Id, alert.UserId);
        var audit = Assert.Single(_host.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(BreakGlassNotices.ReviewOverdueAction, audit.Action);
        Assert.NotNull((await _host.FindAsync(account.Id))!.BreakGlassReviewOverdueNotifiedAtUtc);
    }

    [Fact]
    public async Task Reviewed_account_gets_no_overdue_notice()
    {
        var now = DateTime.UtcNow;
        var account = await _host.AddBreakGlassAsync(now.AddHours(-25), active: false);
        await ReviewAsync(account.Id, now.AddHours(-20));

        await RunAsync(now);

        Assert.Empty(_host.Published);
    }

    private async Task ReviewAsync(Guid accountId, DateTime at)
    {
        await using var scope = _host.Provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TaxVision.Auth.Infrastructure.Persistence.AuthDbContext>();
        var account = db.Users.IgnoreQueryFilters().Single(user => user.Id == accountId);
        Assert.True(account.RecordBreakGlassReview(Guid.NewGuid(), at).IsSuccess);
        await db.SaveChangesAsync();
    }

    private Task RunAsync(DateTime nowUtc) =>
        new BreakGlassExpiryService(
            _host.ScopeFactory,
            new BreakGlassTestHost.NoopLifetime(),
            BreakGlassTestHost.AuditOn,
            NullLogger<BreakGlassExpiryService>.Instance
        ).RunOnceAsync(nowUtc, CancellationToken.None);
}
