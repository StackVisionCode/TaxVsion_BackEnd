using System.Reflection;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Api.Bootstrap;
using TaxVision.Auth.Application.Operators.BreakGlass;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Infrastructure;

/// <summary>SEC-04: la cuenta de emergencia nace solo sin Owners activos, con el rol Owner, marca y caducidad.</summary>
public sealed class PlatformAdminEmergencyAccessServiceTests : IAsyncLifetime
{
    private BreakGlassTestHost _host = null!;
    private readonly CapturingLogger<PlatformAdminEmergencyAccessService> _logger = new();

    public async Task InitializeAsync() => _host = await BreakGlassTestHost.CreateAsync();

    public async Task DisposeAsync() => await _host.DisposeAsync();

    [Fact]
    public async Task Does_nothing_when_an_owner_is_active()
    {
        await _host.AddOperatorAsync("owner@taxoffix.test", owner: true);

        await RunAsync();

        Assert.Null(await _host.FindByEmailAsync(BreakGlassTestHost.Email));
        Assert.Empty(_host.Published);
    }

    [Fact]
    public async Task Creates_owner_with_break_glass_marker()
    {
        var other = await _host.AddOperatorAsync("support@taxoffix.test", owner: false);
        var before = DateTime.UtcNow;

        await RunAsync();

        var account = await _host.FindByEmailAsync(BreakGlassTestHost.Email);
        Assert.NotNull(account);
        Assert.True(account.IsActive);
        Assert.True(account.IsBreakGlass);
        Assert.Equal(UserActorType.PlatformAdmin, account.ActorType);
        Assert.InRange(account.BreakGlassExpiresAtUtc!.Value, before.AddHours(4), DateTime.UtcNow.AddHours(4));
        Assert.Null(account.BreakGlassReviewedAtUtc);
        Assert.True(await _host.IsOwnerAsync(account.Id));

        var rolesChanged = Assert.Single(_host.Published.OfType<UserRolesChangedIntegrationEvent>());
        Assert.Contains(Role.SystemPlatformOwner, rolesChanged.RoleNames);
        Assert.Single(_host.Published.OfType<UserRegisteredIntegrationEvent>());
        var audit = Assert.Single(_host.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(BreakGlassNotices.CreatedAction, audit.Action);
        Assert.Equal(account.Id.ToString(), audit.ResourceId);
        AssertAlerted(SecurityAlertType.BreakGlassCreated, other.Id, account.Id);
    }

    [Fact]
    public async Task Logs_masked_email()
    {
        await RunAsync();

        Assert.NotEmpty(_logger.Messages);
        Assert.DoesNotContain(_logger.Messages, message => message.Contains(BreakGlassTestHost.Email));
        Assert.Contains(_logger.Messages, message => message.Contains("r***@taxoffix.test"));
    }

    [Fact]
    public async Task Reactivates_an_expired_emergency_account_with_a_new_window()
    {
        var previous = await _host.AddBreakGlassAsync(DateTime.UtcNow.AddDays(-2), active: false);
        await RemoveOwnerLinkAsync(previous.Id);

        await RunAsync();

        var account = await _host.FindAsync(previous.Id);
        Assert.NotNull(account);
        Assert.True(account.IsActive);
        Assert.True(account.BreakGlassExpiresAtUtc > DateTime.UtcNow.AddHours(3));
        Assert.True(await _host.IsOwnerAsync(account.Id));
        var audit = Assert.Single(_host.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(BreakGlassNotices.ReactivatedAction, audit.Action);
        Assert.Single(_host.Published.OfType<UserReactivatedIntegrationEvent>());
        AssertAlerted(SecurityAlertType.BreakGlassCreated, account.Id);
    }

    [Fact]
    public async Task Leaves_a_normal_operator_with_the_same_email_untouched()
    {
        var normal = await _host.AddOperatorAsync(BreakGlassTestHost.Email, owner: false, active: false);

        await RunAsync();

        var account = await _host.FindAsync(normal.Id);
        Assert.NotNull(account);
        Assert.False(account.IsActive);
        Assert.False(account.IsBreakGlass);
        Assert.Empty(_host.Published);
        Assert.DoesNotContain(_logger.Messages, message => message.Contains(BreakGlassTestHost.Email));
    }

    [Fact]
    public async Task Expiry_never_goes_beyond_four_hours()
    {
        await RunAsync(expiryHours: 12);

        var account = await _host.FindByEmailAsync(BreakGlassTestHost.Email);
        Assert.NotNull(account);
        Assert.True(account.BreakGlassExpiresAtUtc <= DateTime.UtcNow.AddHours(4));
    }

    private void AssertAlerted(string alertType, params Guid[] recipients)
    {
        var alerts = _host.Published.OfType<SecurityAlertIntegrationEvent>().ToList();
        Assert.All(alerts, alert => Assert.Equal(alertType, alert.AlertType));
        Assert.Equal(recipients.Order(), alerts.Select(alert => alert.UserId).Order());
    }

    private async Task RemoveOwnerLinkAsync(Guid userId)
    {
        await using var scope = _host.Provider.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<TaxVision.Auth.Infrastructure.Persistence.AuthDbContext>();
        db.UserRoles.RemoveRange(db.UserRoles.Where(link => link.UserId == userId));
        await db.SaveChangesAsync();
    }

    private Task RunAsync(int expiryHours = 4)
    {
        var service = new PlatformAdminEmergencyAccessService(
            _host.ScopeFactory,
            Options.Create(
                new PlatformEmergencyAccessOptions
                {
                    Enabled = true,
                    Email = BreakGlassTestHost.Email,
                    Name = "Rescue",
                    LastName = "Account",
                    PasswordHash = BreakGlassTestHost.PasswordHash,
                    ExpiryHours = expiryHours,
                }
            ),
            BreakGlassTestHost.AuditOn,
            new BreakGlassTestHost.NoopLifetime(),
            _logger
        );
        var execute = typeof(PlatformAdminEmergencyAccessService).GetMethod(
            "ExecuteAsync",
            BindingFlags.NonPublic | BindingFlags.Instance
        )!;
        return (Task)execute.Invoke(service, [CancellationToken.None])!;
    }
}
