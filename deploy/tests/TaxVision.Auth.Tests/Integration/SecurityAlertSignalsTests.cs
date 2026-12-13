using System.Text.Json;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Ownership;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// SP-37 contra SQL Server: el barrido corre en la oficina de plataforma y cuenta la auditoría de todas las oficinas;
/// la clave única de la alerta frena el segundo aviso aunque dos réplicas lo intenten.
/// </summary>
public sealed class SecurityAlertSignalsTests : IAsyncLifetime
{
    private static readonly Guid Office = Guid.NewGuid();
    private static readonly Guid OtherOffice = Guid.NewGuid();
    private AuthTestDatabase _database = null!;

    public async Task InitializeAsync() => _database = await AuthTestDatabase.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    private static AuthAuditLog Failed(Guid tenant, Guid? user, string ip) =>
        AuthAuditLog.Record(tenant, user, AuthAuditAction.LoginFailed, false, ip, "agent", "c");

    private static AuthAuditLog RolesChanged(Guid tenant, Guid target, params string[] roles) =>
        AuthAuditLog.Record(
            tenant,
            Guid.NewGuid(),
            AuthAuditAction.UserRolesChanged,
            true,
            null,
            null,
            "c",
            targetType: "User",
            targetId: target,
            detailsJson: JsonSerializer.Serialize(new { roles })
        );

    [Fact]
    public async Task Counts_failed_sign_ins_of_every_office_by_account_and_by_ip()
    {
        var attacked = Guid.NewGuid();
        var other = Guid.NewGuid();
        await using (var db = _database.NewContext(Guid.Empty))
        {
            db.AuthAuditLogs.AddRange(
                Failed(Office, attacked, "198.51.100.7"),
                Failed(Office, attacked, "198.51.100.7"),
                AuthAuditLog.Record(Office, attacked, AuthAuditAction.MfaFailed, false, "198.51.100.8", null, "c"),
                Failed(OtherOffice, other, "198.51.100.7"),
                Failed(OtherOffice, null, "203.0.113.1"),
                AuthAuditLog.Record(Office, attacked, AuthAuditAction.LoginSucceeded, true, "198.51.100.7", null, "c")
            );
            await db.SaveChangesAsync();
        }

        await using var read = _database.NewContext(PlatformTenant.Id);
        var signals = new SecurityAlertSignals(read, new EmptyServices());
        var since = DateTime.UtcNow.AddMinutes(-5);

        var byAccount = await signals.FailedSignInsByAccountAsync(since, 3, CancellationToken.None);
        var byIp = await signals.FailedSignInsByIpAsync(since, 3, CancellationToken.None);
        var later = await signals.FailedSignInsByAccountAsync(DateTime.UtcNow.AddMinutes(1), 1, CancellationToken.None);

        var account = Assert.Single(byAccount);
        Assert.Equal((Office, attacked, 3), (account.TenantId!.Value, account.UserId!.Value, account.Count));
        var ip = Assert.Single(byIp);
        Assert.Equal(("198.51.100.7", 3), (ip.IpAddress, ip.Count));
        Assert.Empty(later);
        Assert.Empty(await signals.AccessDeniedByUserAsync(since, 1, CancellationToken.None));
    }

    [Fact]
    public async Task Role_change_carries_the_roles_of_the_previous_change_of_the_same_account()
    {
        var promoted = Guid.NewGuid();
        var fresh = Guid.NewGuid();
        await using (var db = _database.NewContext(Guid.Empty))
        {
            db.AuthAuditLogs.Add(RolesChanged(Office, promoted, Role.SystemEmployee));
            await db.SaveChangesAsync();
        }
        await Task.Delay(20);
        AuthAuditLog promotion;
        await using (var db = _database.NewContext(Guid.Empty))
        {
            promotion = RolesChanged(Office, promoted, Role.SystemEmployee, Role.SystemTenantAdmin);
            db.AuthAuditLogs.AddRange(promotion, RolesChanged(OtherOffice, fresh, Role.SystemTenantAdmin));
            await db.SaveChangesAsync();
        }

        await using var read = _database.NewContext(PlatformTenant.Id);
        var changes = await new SecurityAlertSignals(read, new EmptyServices()).RoleChangesAsync(
            DateTime.UtcNow.AddMinutes(-5),
            CancellationToken.None
        );

        var latest = changes.Single(change => change.AuditId == promotion.Id);
        Assert.Equal([Role.SystemEmployee], latest.PreviousRoles);
        Assert.Contains(Role.SystemTenantAdmin, latest.Roles);
        Assert.Null(changes.Single(change => change.TargetUserId == fresh).PreviousRoles);
        Assert.Equal(3, changes.Count);
    }

    [Fact]
    public async Task Accepted_transfer_names_the_new_owner()
    {
        var newOwner = Guid.NewGuid();
        await using (var db = _database.NewContext(Guid.Empty))
        {
            db.AuthAuditLogs.Add(
                AuthAuditLog.Record(
                    Office,
                    newOwner,
                    OwnershipAudit.TransferAccepted,
                    true,
                    null,
                    null,
                    "c",
                    targetType: OwnershipAudit.TargetType,
                    targetId: Guid.NewGuid(),
                    detailsJson: JsonSerializer.Serialize(new { fromUserId = Guid.NewGuid(), toUserId = newOwner })
                )
            );
            await db.SaveChangesAsync();
        }

        await using var read = _database.NewContext(PlatformTenant.Id);
        var facts = await new SecurityAlertSignals(read, new EmptyServices()).OwnershipTransfersAcceptedAsync(
            DateTime.UtcNow.AddMinutes(-5),
            CancellationToken.None
        );

        Assert.Equal((Office, newOwner), (Assert.Single(facts).TenantId, facts[0].UserId!.Value));
    }

    [Fact]
    public async Task The_same_alert_is_stored_once_and_listed_newest_first()
    {
        // Inicio de un tramo de 15 min + 1 min: los dos intentos caen en el mismo tramo.
        var slice = TimeSpan.FromMinutes(15).Ticks;
        var now = new DateTime(DateTime.UtcNow.Ticks - DateTime.UtcNow.Ticks % slice, DateTimeKind.Utc).AddMinutes(1);
        var candidate = new SecurityAlertCandidate(
            SecurityAlertKind.FailedLoginsByIp,
            null,
            null,
            "198.51.100.7",
            31,
            15
        );
        await using (var db = _database.NewContext(PlatformTenant.Id))
        {
            var store = new SecurityAlertStore(db);
            await store.AddAsync(PlatformSecurityAlert.Raise(candidate, now));
            await db.SaveChangesAsync();
            Assert.True(await store.ExistsAsync(candidate.DedupeKey(now)));
            Assert.True(await store.RaisedSinceAsync(candidate.Kind, candidate.SubjectKey, now.AddMinutes(-15)));
        }

        await using (var db = _database.NewContext(PlatformTenant.Id))
        {
            db.PlatformSecurityAlerts.Add(PlatformSecurityAlert.Raise(candidate, now.AddSeconds(1)));
            await Assert.ThrowsAnyAsync<Exception>(() => db.SaveChangesAsync());
        }

        await using var read = _database.NewContext(PlatformTenant.Id);
        var page = await new SecurityAlertStore(read).ListAsync(null, now.AddMinutes(-1), now.AddMinutes(1), 1, 50);
        Assert.Equal(1, page.TotalCount);
        Assert.Equal("198.51.100.7", page.Items[0].SubjectIp);
    }

    private sealed class EmptyServices : IServiceProvider
    {
        public object? GetService(Type serviceType) => null;
    }
}
