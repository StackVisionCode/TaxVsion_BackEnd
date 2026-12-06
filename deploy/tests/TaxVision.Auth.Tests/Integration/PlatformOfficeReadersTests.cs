using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Invitations;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// V2-F5-L05/L07 contra SQL Server: el operador lee desde la oficina de plataforma, así que los lectores ignoran el
/// filtro ambiental y usan solo el tenant explícito; nunca clientes de portal en el personal.
/// </summary>
public sealed class PlatformOfficeReadersTests : IAsyncLifetime
{
    private static readonly Guid Office = Guid.NewGuid();
    private static readonly Guid OtherOffice = Guid.NewGuid();
    private AuthTestDatabase _database = null!;

    public async Task InitializeAsync() => _database = await AuthTestDatabase.CreateAsync();

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact]
    public async Task Reads_only_the_route_office_with_the_platform_context()
    {
        var admin = Person(Office, "ada", UserActorType.TenantAdmin);
        var employee = Person(Office, "eli", UserActorType.TenantEmployee);
        var client = Person(Office, "cid", UserActorType.CustomerPortal, Guid.NewGuid());
        var outsider = Person(OtherOffice, "oz", UserActorType.TenantEmployee);
        var staffInvite = Invite(Office, "new@office.test", UserActorType.TenantEmployee, null);
        var portalInvite = Invite(Office, "client@office.test", UserActorType.CustomerPortal, Guid.NewGuid());
        var otherInvite = Invite(OtherOffice, "other@office.test", UserActorType.TenantEmployee, null);
        var session = UserSession.Start(Office, employee.Id, "Chrome", "agent", "203.0.113.9");
        var outsiderSession = UserSession.Start(OtherOffice, outsider.Id, "Edge", "agent", "198.51.100.9");
        var failed = AuthAuditLog.Record(
            Office,
            employee.Id,
            AuthAuditAction.LoginFailed,
            false,
            "203.0.113.9",
            "a",
            "c"
        );
        var refreshed = AuthAuditLog.Record(Office, employee.Id, AuthAuditAction.TokenRefreshed, true, null, null, "c");
        var otherFailed = AuthAuditLog.Record(OtherOffice, null, AuthAuditAction.LoginFailed, false, null, null, "c");

        await using (var db = _database.NewContext(Guid.Empty))
        {
            db.Users.AddRange(admin, employee, client, outsider);
            db.Invitations.AddRange(staffInvite, portalInvite, otherInvite);
            db.UserSessions.AddRange(session, outsiderSession);
            db.AuthAuditLogs.AddRange(failed, refreshed, otherFailed);
            await db.SaveChangesAsync();
        }

        await using var read = _database.NewContext(PlatformTenant.Id);
        var members = new PlatformOfficeMembersReader(read);

        var staff = await members.ListStaffAsync(Office, 50, CancellationToken.None);
        Assert.Equal(new[] { admin.Id, employee.Id }.Order(), staff.Select(row => row.User.Id).Order());
        Assert.NotNull(staff.Single(row => row.User.Id == employee.Id).LastAccessAtUtc);

        var invitations = await members.ListStaffInvitationsAsync(Office, null, 1, 50, CancellationToken.None);
        Assert.Equal([staffInvite.Id], invitations.Items.Select(invitation => invitation.Id));

        var security = new PlatformSecurityReader(read);
        var sessions = await security.ListActiveSessionsAsync(Office, null, 1, 50, CancellationToken.None);
        Assert.Equal([session.Id], sessions.Items.Select(row => row.SessionId));
        var all = await security.ListActiveSessionsAsync(null, null, 1, 50, CancellationToken.None);
        Assert.Equal(2, all.TotalCount);

        var events = await security.ListSecurityEventsAsync(
            Office,
            [AuthAuditAction.LoginFailed],
            DateTime.UtcNow.AddDays(-1),
            DateTime.UtcNow.AddMinutes(1),
            1,
            50,
            CancellationToken.None
        );
        Assert.Equal([failed.Id], events.Items.Select(row => row.Id));
    }

    private static User Person(Guid tenantId, string name, UserActorType actorType, Guid? customerId = null) =>
        User.Register(tenantId, name, "Person", $"{name}@office.test", "hash", actorType, customerId).Value;

    private static Invitation Invite(Guid tenantId, string email, UserActorType actorType, Guid? customerId) =>
        Invitation
            .Create(
                tenantId,
                email,
                actorType,
                customerId,
                null,
                Convert.ToHexString(Guid.NewGuid().ToByteArray()) + Convert.ToHexString(Guid.NewGuid().ToByteArray()),
                DateTime.UtcNow.AddDays(3)
            )
            .Value;
}
