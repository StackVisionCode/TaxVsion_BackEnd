using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Application.Platform.EmergencyGrants;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// V2-F3-L02 contra SQL Server: un operador pide la concesión para una oficina de un incidente abierto, otro con el rol
/// Owner la aprueba y el job la vence. Activar y vencer suben la versión de permisos del solicitante, publican
/// <c>UserRolesChanged</c>, el evento propio y la auditoría; la contención aparece y desaparece.
/// </summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class EmergencyGrantFlowTests : IAsyncLifetime
{
    private const string Reason = "Contain the compromised office sessions now.";

    private readonly Guid _office = Guid.NewGuid();
    private readonly FakeMessageBus _bus = new();
    private User _requester = null!;
    private User _approver = null!;
    private Guid _incidentId;

    public async Task InitializeAsync()
    {
        _requester = Operator("Rita");
        _approver = Operator("Abel");
        await using var db = NewContext();
        db.Tenants.Add(
            Tenant.Register(_office, "Grant Office", $"grant-{_office:N}"[..30], TenantKind.Customer, "UTC").Value
        );
        db.Users.Add(_requester);
        db.Users.Add(_approver);
        var incident = SecurityIncident
            .Record(
                "Local grant incident",
                DateTime.UtcNow.AddHours(-1),
                SecurityIncidentSeverity.High,
                SecurityIncidentDataEncryption.NotEncrypted,
                _approver.Id,
                DateTime.UtcNow
            )
            .Value;
        Assert.True(
            incident
                .UpdateScope(
                    [new AffectedOfficeInput(_office, TenantKind.Customer, new Dictionary<string, int> { ["CA"] = 3 })],
                    DateTime.UtcNow
                )
                .IsSuccess
        );
        db.SecurityIncidents.Add(incident);
        _incidentId = incident.Id;
        await db.SaveChangesAsync();

        var roles = new RoleRepository(db);
        var owner = await db
            .Roles.IgnoreQueryFilters()
            .Include(role => role.Permissions)
            .SingleAsync(role =>
                role.TenantId == PlatformTenant.Id && role.IsSystem && role.Name == Role.SystemPlatformOwner
            );
        // La base temporal solo migra: se sincroniza el Owner como hace el servicio al arrancar.
        owner.SetPermissions(
            PermissionCatalog.SystemRoleDefaults(Role.SystemPlatformOwner).Select(PermissionCatalog.IdOf).ToList(),
            seeding: true
        );
        await roles.ReplaceUserRolesAsync(_approver.Id, [owner.Id], null, default);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        // Solo datos de esta prueba en la base temporal.
        await using var db = NewContext();
        await db
            .EmergencyAccessGrants.IgnoreQueryFilters()
            .Where(g => g.RequesterUserId == _requester.Id)
            .ExecuteDeleteAsync();
        await db
            .SecurityIncidentOffices.IgnoreQueryFilters()
            .Where(o => o.IncidentId == _incidentId)
            .ExecuteDeleteAsync();
        await db.SecurityIncidents.IgnoreQueryFilters().Where(i => i.Id == _incidentId).ExecuteDeleteAsync();
        await db
            .UserRoles.IgnoreQueryFilters()
            .Where(link => link.UserId == _approver.Id || link.UserId == _requester.Id)
            .ExecuteDeleteAsync();
        await db
            .Users.IgnoreQueryFilters()
            .Where(user => user.Id == _approver.Id || user.Id == _requester.Id)
            .ExecuteDeleteAsync();
        await db.Tenants.Where(t => t.Id == _office).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Activation_and_expiry_publish_roles_changed_and_audit()
    {
        Guid grantId;
        await using (var db = NewContext())
        {
            var requested = await RequestEmergencyGrantHandler.Handle(
                new RequestEmergencyGrantCommand(
                    _requester.Id,
                    _office,
                    _incidentId,
                    60,
                    Reason,
                    "SEC-LOCAL",
                    new PlatformOperatorStamp(_requester.Id, "203.0.113.7", "trace-request")
                ),
                new UserRepository(db),
                new TenantRegistry(db),
                new SecurityIncidentRepository(db),
                new EmergencyAccessGrantRepository(db),
                Check(db),
                db,
                _bus,
                CancellationToken.None
            );
            Assert.True(requested.IsSuccess, requested.IsFailure ? requested.Error.Message : null);
            grantId = requested.Value.Id;
        }

        await using (var db = NewContext())
        {
            var approved = await ApproveEmergencyGrantHandler.Handle(
                new ApproveEmergencyGrantCommand(
                    grantId,
                    _approver.Id,
                    "Approved after reviewing the incident.",
                    new PlatformOperatorStamp(_approver.Id, "203.0.113.8", "trace-approve")
                ),
                new EmergencyAccessGrantRepository(db),
                new UserRepository(db),
                new RoleRepository(db),
                new SecurityIncidentRepository(db),
                new PlatformOwners(db),
                Check(db),
                new AvatarCorrelation(),
                db,
                _bus,
                CancellationToken.None
            );
            Assert.True(approved.IsSuccess, approved.IsFailure ? approved.Error.Message : null);
        }

        DateTime expiresAt;
        await using (var db = NewContext())
        {
            var grants = new EmergencyAccessGrantRepository(db);
            var active = await grants.GetActiveGrantForAsync(_requester.Id, _office, DateTime.UtcNow, default);
            Assert.NotNull(active);
            Assert.Null(await grants.GetActiveGrantForAsync(_requester.Id, Guid.NewGuid(), DateTime.UtcNow, default));
            expiresAt = active.ExpiresAtUtc!.Value;
            var requester = await new UserRepository(db).GetByIdAsync(_requester.Id);
            var (_, permissions) = await UserAccessResolver.ResolveAsync(requester!, new RoleRepository(db), grants);
            Assert.Contains(PlatformPermissions.SecurityIncidentContain, permissions);
            Assert.Equal(1, requester!.PermissionsVersion - _requester.PermissionsVersion);
            Assert.Contains(grantId, await grants.GetDueAsync(expiresAt, 50, default));
            Assert.DoesNotContain(grantId, await grants.GetDueAsync(expiresAt.AddMinutes(-1), 50, default));
        }

        await using (var db = NewContext())
        {
            var expired = await EmergencyGrantSweep.ExpireAsync(
                grantId,
                expiresAt.AddMinutes(1),
                new EmergencyAccessGrantRepository(db),
                new UserRepository(db),
                new RoleRepository(db),
                new PlatformOwners(db),
                new PlatformAuditOptions { Enabled = true },
                db,
                _bus,
                "trace-expiry",
                CancellationToken.None
            );
            Assert.True(expired);
        }

        await using (var db = NewContext())
        {
            var grants = new EmergencyAccessGrantRepository(db);
            var stored = await grants.GetAsync(grantId, default);
            Assert.Equal(EmergencyAccessGrantStatus.Expired, stored!.Status);
            Assert.Equal(PlatformTenant.Id, stored.TenantId);
            Assert.Equal(_approver.Id, stored.ApproverUserId);
            var requester = await new UserRepository(db).GetByIdAsync(_requester.Id);
            Assert.Equal(2, requester!.PermissionsVersion - _requester.PermissionsVersion);
            var (_, permissions) = await UserAccessResolver.ResolveAsync(requester, new RoleRepository(db), grants);
            Assert.DoesNotContain(PlatformPermissions.SecurityIncidentContain, permissions);
        }

        var rolesChanged = _bus.Published.OfType<UserRolesChangedIntegrationEvent>().ToList();
        Assert.Equal(2, rolesChanged.Count);
        Assert.All(rolesChanged, evt => Assert.Equal(_requester.Id, evt.UserId));
        Assert.Contains(PlatformPermissions.SecurityIncidentContain, rolesChanged[0].PermissionCodes);
        Assert.DoesNotContain(PlatformPermissions.SecurityIncidentContain, rolesChanged[1].PermissionCodes);
        Assert.True(rolesChanged[1].PermissionsVersion > rolesChanged[0].PermissionsVersion);

        Assert.Equal(
            [nameof(EmergencyAccessGrantStatus.Active), nameof(EmergencyAccessGrantStatus.Expired)],
            _bus.Published.OfType<EmergencyAccessGrantChangedIntegrationEvent>().Select(evt => evt.Status)
        );
        Assert.All(
            _bus.Published.OfType<EmergencyAccessGrantChangedIntegrationEvent>(),
            evt => Assert.Equal(_office, evt.TenantId)
        );
        Assert.Equal(
            [EmergencyGrantAudit.Requested, EmergencyGrantAudit.Approved, EmergencyGrantAudit.Expired],
            _bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>().Select(a => a.Action)
        );
        Assert.Contains(
            _bus.Published.OfType<SecurityAlertIntegrationEvent>(),
            alert => alert.UserId == _approver.Id && alert.AlertType == SecurityAlertType.EmergencyGrantActivated
        );
        Assert.Contains(
            _bus.Published.OfType<SecurityAlertIntegrationEvent>(),
            alert => alert.UserId == _approver.Id && alert.AlertType == SecurityAlertType.EmergencyGrantEnded
        );
    }

    private static OperatorAttestationCheck Check(AuthDbContext db) =>
        new(
            Options.Create(new PlatformAttestationOptions { Enabled = false }),
            new OperatorNoticeRepository(db),
            new OperatorAttestationRepository(db)
        );

    private static User Operator(string name)
    {
        var user = User.Register(
            PlatformTenant.Id,
            name,
            "Ops",
            $"{Guid.NewGuid():N}@example.test",
            "hash",
            UserActorType.PlatformAdmin
        ).Value;
        user.EnableMfa();
        return user;
    }

    // El tenant de plataforma en el contexto, como en una petición de operador.
    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new PlatformTenantContext()
        );

    private sealed class PlatformTenantContext : ITenantContext
    {
        public Guid TenantId => PlatformTenant.Id;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
