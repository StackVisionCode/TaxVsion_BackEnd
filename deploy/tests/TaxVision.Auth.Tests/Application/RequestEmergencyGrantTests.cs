using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Application.Platform.EmergencyGrants;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Tests.Domain;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F3-L02: pedir una concesión exige un incidente abierto que incluya esa oficina y, con el aviso §7216 encendido,
/// la firma vigente hecha desde EE. UU. Aprobar activa, sube la versión de permisos del solicitante y publica después
/// de guardar.
/// </summary>
public sealed class RequestEmergencyGrantTests
{
    private const string Reason = EmergencyAccessGrantTests.Reason;
    private static readonly Guid Office = EmergencyAccessGrantTests.Office;

    [Fact]
    public async Task Requires_open_incident_for_that_office()
    {
        var context = new Context();

        var missing = await context.RequestAsync(Guid.NewGuid());
        Assert.Equal(EmergencyGrantErrors.IncidentNotOpen, missing.Error);

        var closed = SecurityIncidentTests.Notifying(SecurityIncidentTests.Office(Office, ("CA", 4)));
        Assert.True(closed.RequestOfficeNotices(SecurityIncidentTests.Now).IsSuccess);
        Assert.True(closed.Close(SecurityIncidentTests.Summary, Guid.NewGuid(), SecurityIncidentTests.Now).IsSuccess);
        context.Incidents.Incidents.Add(closed);
        Assert.Equal(EmergencyGrantErrors.IncidentNotOpen, (await context.RequestAsync(closed.Id)).Error);

        var otherOffice = SecurityIncidentTests.Recorded();
        Assert.True(
            otherOffice
                .UpdateScope([SecurityIncidentTests.Office(SecurityIncidentTests.OfficeA, ("CA", 4))], DateTime.UtcNow)
                .IsSuccess
        );
        context.Incidents.Incidents.Add(otherOffice);
        Assert.Equal(EmergencyGrantErrors.OfficeNotInIncident, (await context.RequestAsync(otherOffice.Id)).Error);

        Assert.Empty(context.Grants.Grants);
        Assert.Empty(context.Bus.Published);

        var open = context.OpenIncident();
        var requested = await context.RequestAsync(open.Id);

        Assert.True(requested.IsSuccess, requested.IsFailure ? requested.Error.Message : null);
        var grant = Assert.Single(context.Grants.Grants);
        Assert.Equal(EmergencyAccessGrantStatus.Requested, grant.Status);
        Assert.Equal(open.Id, grant.IncidentId);
        Assert.Equal(PlatformTenant.Id, grant.TenantId);
        // Guarda antes de publicar la auditoría; pedir no cambia permisos.
        Assert.Equal([0], context.UnitOfWork.PublishedAtSave);
        var audit = AuthOperatorStamps.SingleAudit(context.Bus.Published);
        Assert.Equal(EmergencyGrantAudit.Requested, audit.Action);
        Assert.Equal(Office, audit.TargetTenantId);
        Assert.Equal("SEC-42", audit.TicketId);
        Assert.Empty(context.Bus.Published.OfType<UserRolesChangedIntegrationEvent>());

        Assert.Equal(EmergencyGrantErrors.AlreadyOpen, (await context.RequestAsync(open.Id)).Error);
    }

    [Fact]
    public async Task Requires_current_attestation_in_the_us()
    {
        // Con la bandera apagada no se pide la firma (igual que L06).
        var off = new Context(attestationEnabled: false);
        Assert.True((await off.RequestAsync(off.OpenIncident().Id)).IsSuccess);

        var on = new Context(attestationEnabled: true);
        var incident = on.OpenIncident();
        // Encendida pero sin versión publicada: tampoco hay nada que firmar.
        Assert.True((await on.RequestAsync(incident.Id)).IsSuccess);

        on = new Context(attestationEnabled: true);
        incident = on.OpenIncident();
        var notice = on.PublishNotice();
        Assert.Equal(AttestationErrors.Required, (await on.RequestAsync(incident.Id)).Error);

        on.Sign(EmergencyAccessGrantTests.Requester, notice, inUnitedStates: false);
        Assert.Equal(AttestationErrors.OutsideUnitedStates, (await on.RequestAsync(incident.Id)).Error);
        Assert.Empty(on.Grants.Grants);

        on.Attestations.Attestations.Clear();
        on.Sign(EmergencyAccessGrantTests.Requester, notice, inUnitedStates: true);
        var requested = await on.RequestAsync(incident.Id);
        Assert.True(requested.IsSuccess, requested.IsFailure ? requested.Error.Message : null);

        // El aprobador también necesita la firma vigente desde EE. UU.
        Assert.Equal(AttestationErrors.Required, (await on.ApproveAsync(requested.Value.Id)).Error);
        on.Sign(EmergencyAccessGrantTests.Approver, notice, inUnitedStates: true);
        Assert.True((await on.ApproveAsync(requested.Value.Id)).IsSuccess);
    }

    [Fact]
    public async Task Requester_must_be_an_active_operator_with_mfa()
    {
        var context = new Context();
        context.RequesterUser.DisableMfa();

        var result = await context.RequestAsync(context.OpenIncident().Id);

        Assert.Equal(EmergencyGrantErrors.RequesterNotAllowed, result.Error);
    }

    [Fact]
    public async Task Approval_activates_and_publishes_after_saving()
    {
        var context = new Context();
        var requested = await context.RequestAsync(context.OpenIncident().Id);
        context.Bus.Published.Clear();
        context.UnitOfWork.PublishedAtSave.Clear();
        var versionBefore = context.RequesterUser.PermissionsVersion;

        var approved = await context.ApproveAsync(requested.Value.Id);

        Assert.True(approved.IsSuccess, approved.IsFailure ? approved.Error.Message : null);
        Assert.Equal(EmergencyAccessGrantStatus.Active, approved.Value.Status);
        Assert.Equal(versionBefore + 1, context.RequesterUser.PermissionsVersion);
        Assert.Equal([0], context.UnitOfWork.PublishedAtSave);

        var roles = Assert.Single(context.Bus.Published.OfType<UserRolesChangedIntegrationEvent>());
        Assert.Equal(EmergencyAccessGrantTests.Requester, roles.UserId);
        Assert.Equal(context.RequesterUser.PermissionsVersion, roles.PermissionsVersion);
        Assert.Contains(PlatformPermissions.SecurityIncidentContain, roles.PermissionCodes);

        var changed = Assert.Single(context.Bus.Published.OfType<EmergencyAccessGrantChangedIntegrationEvent>());
        Assert.Equal(Office, changed.TenantId);
        Assert.Equal(nameof(EmergencyAccessGrantStatus.Active), changed.Status);
        Assert.Equal(
            EmergencyGrantChanges.EventIdFor(requested.Value.Id, EmergencyAccessGrantStatus.Active),
            changed.EventId
        );

        var alerts = context.Bus.Published.OfType<SecurityAlertIntegrationEvent>().ToList();
        Assert.Equal([Owner], alerts.Select(alert => alert.UserId));
        Assert.All(alerts, alert => Assert.Equal(SecurityAlertType.EmergencyGrantActivated, alert.AlertType));

        var audit = AuthOperatorStamps.SingleAudit(context.Bus.Published);
        Assert.Equal(EmergencyGrantAudit.Approved, audit.Action);

        // Ya activa: no se aprueba dos veces.
        Assert.Equal(EmergencyGrantErrors.NotPending, (await context.ApproveAsync(requested.Value.Id)).Error);
    }

    [Fact]
    public async Task Approver_without_the_approve_permission_is_rejected()
    {
        var context = new Context();
        var requested = await context.RequestAsync(context.OpenIncident().Id);
        context.Roles.Codes.Remove(EmergencyAccessGrantTests.Approver);

        var approved = await context.ApproveAsync(requested.Value.Id);

        Assert.Equal(EmergencyGrantErrors.ApproverNotAllowed, approved.Error);
        Assert.Equal(EmergencyAccessGrantStatus.Requested, context.Grants.Grants[0].Status);
    }

    private static readonly Guid Owner = Guid.Parse("7a1d2e3f-4b5c-4d6e-8f90-a1b2c3d4e599");

    internal sealed class Context
    {
        private readonly PlatformAttestationOptions _options;

        public Context(bool attestationEnabled = false)
        {
            _options = new PlatformAttestationOptions { Enabled = attestationEnabled };
            UnitOfWork = new OrderedUnitOfWork(Bus);
            RequesterUser = Operator(EmergencyAccessGrantTests.Requester, "rita");
            ApproverUser = Operator(EmergencyAccessGrantTests.Approver, "abel");
            Users.Add(RequesterUser);
            Users.Add(ApproverUser);
            Tenants.Add(
                Tenant.Register(Office, "Emergency Office", "emergency-office", TenantKind.Customer, "UTC").Value
            );
            Roles.Codes[EmergencyAccessGrantTests.Approver] = [PlatformPermissions.SecurityEmergencyApprove];
        }

        public FakeMessageBus Bus { get; } = new();
        public OrderedUnitOfWork UnitOfWork { get; }
        public InMemoryUserRepository Users { get; } = new();
        public InMemoryTenantRegistry Tenants { get; } = new();
        public InMemorySecurityIncidentRepository Incidents { get; } = new();
        public InMemoryEmergencyAccessGrantRepository Grants { get; } = new();
        public InMemoryOperatorNoticeRepository Notices { get; } = new();
        public InMemoryOperatorAttestationRepository Attestations { get; } = new();
        public FixedPermissionsRoleRepository Roles { get; } = new();
        public User RequesterUser { get; }
        public User ApproverUser { get; }

        public SecurityIncident OpenIncident()
        {
            var incident = SecurityIncidentTests.Recorded();
            Assert.True(
                incident.UpdateScope([SecurityIncidentTests.Office(Office, ("CA", 4))], DateTime.UtcNow).IsSuccess
            );
            Incidents.Incidents.Add(incident);
            return incident;
        }

        public OperatorNoticeVersion PublishNotice()
        {
            var notice = OperatorAttestationTests.Published();
            Notices.Notices.Add(notice);
            return notice;
        }

        public void Sign(Guid userId, OperatorNoticeVersion notice, bool inUnitedStates) =>
            Attestations.Attestations.Add(
                OperatorAttestation
                    .Sign(userId, notice, notice.Id, "Test Operator", inUnitedStates, null, DateTime.UtcNow)
                    .Value
            );

        public Task<Result<EmergencyGrantResponse>> RequestAsync(Guid incidentId) =>
            RequestEmergencyGrantHandler.Handle(
                new RequestEmergencyGrantCommand(
                    EmergencyAccessGrantTests.Requester,
                    Office,
                    incidentId,
                    90,
                    Reason,
                    "SEC-42",
                    new PlatformOperatorStamp(EmergencyAccessGrantTests.Requester, "203.0.113.7", "trace-grant")
                ),
                Users,
                Tenants,
                Incidents,
                Grants,
                Check(),
                UnitOfWork,
                Bus,
                CancellationToken.None
            );

        public Task<Result<EmergencyGrantResponse>> ApproveAsync(Guid grantId) =>
            ApproveEmergencyGrantHandler.Handle(
                new ApproveEmergencyGrantCommand(
                    grantId,
                    EmergencyAccessGrantTests.Approver,
                    "Approved after reviewing the incident.",
                    new PlatformOperatorStamp(EmergencyAccessGrantTests.Approver, "203.0.113.8", "trace-approve")
                ),
                Grants,
                Users,
                Roles,
                Incidents,
                new FixedPlatformOwners(Owner),
                Check(),
                new AvatarCorrelation(),
                UnitOfWork,
                Bus,
                CancellationToken.None
            );

        private OperatorAttestationCheck Check() => new(Options.Create(_options), Notices, Attestations);

        private static User Operator(Guid id, string name)
        {
            var user = User.Register(
                PlatformTenant.Id,
                name,
                "Operator",
                $"{name}@taxoffix.test",
                "hash",
                UserActorType.PlatformAdmin
            ).Value;
            typeof(User).GetProperty(nameof(User.Id))!.SetValue(user, id);
            user.EnableMfa();
            return user;
        }
    }
}
