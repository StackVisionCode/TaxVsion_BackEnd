using BuildingBlocks.Platform.OperatorAudit;
using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Platform.Incidents;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Tests.Domain;

namespace TaxVision.Auth.Tests.Application;

/// <summary>
/// V2-F3-L07: cada escritura del registro deja su registro de auditoría con el sello del operador, después de guardar;
/// el alcance valida las oficinas contra el registro local de Auth (solo oficinas de cliente).
/// </summary>
public sealed class SecurityIncidentCommandsTests
{
    private const string Reason = "Recording the incident for the Safeguards plan.";

    private readonly InMemorySecurityIncidentRepository _incidents = new();
    private readonly InMemoryTenantRegistry _tenants = new();
    private readonly FakeMessageBus _bus = new();

    public SecurityIncidentCommandsTests()
    {
        _tenants.Add(Tenant(SecurityIncidentTests.OfficeA, TenantKind.Customer, "office-a"));
        _tenants.Add(Tenant(SecurityIncidentTests.OfficeB, TenantKind.Customer, "office-b"));
        _tenants.Add(Tenant(PlatformTenant.Id, TenantKind.Platform, PlatformTenant.SubDomain));
    }

    [Fact]
    public async Task Each_write_records_its_audit_action()
    {
        var recorded = await RecordSecurityIncidentHandler.Handle(
            new RecordSecurityIncidentCommand(
                AuthOperatorStamps.OperatorId,
                "Exposed backup bucket",
                SecurityIncidentTests.Now.AddDays(-1),
                SecurityIncidentSeverity.Critical,
                SecurityIncidentDataEncryption.NotEncrypted,
                Reason,
                AuthOperatorStamps.Operator
            ),
            _incidents,
            Save(),
            _bus,
            CancellationToken.None
        );
        Assert.True(recorded.IsSuccess, recorded.IsFailure ? recorded.Error.Message : null);
        var id = recorded.Value.Id;
        Assert.Equal(SecurityIncidentAudit.Recorded, LastAudit());

        Assert.True((await Scope(id, Office(SecurityIncidentTests.OfficeA, 600))).IsSuccess);
        Assert.Equal(SecurityIncidentAudit.ScopeUpdated, LastAudit());

        Assert.True((await Status(id, SecurityIncidentStatus.Contained)).IsSuccess);
        Assert.Equal(SecurityIncidentAudit.StatusChanged, LastAudit());
        Assert.True((await Status(id, SecurityIncidentStatus.Notifying)).IsSuccess);

        var notices = await RequestIncidentOfficeNoticesHandler.Handle(
            new RequestIncidentOfficeNoticesCommand(
                id,
                AuthOperatorStamps.OperatorId,
                Reason,
                AuthOperatorStamps.Operator
            ),
            _incidents,
            Save(),
            _bus,
            CancellationToken.None
        );
        Assert.True(notices.IsSuccess);
        Assert.Equal(SecurityIncidentAudit.OfficeNoticesRequested, LastAudit());

        var ftc = await RecordIncidentNoticeHandler.Handle(
            new RecordIncidentNoticeCommand(
                id,
                AuthOperatorStamps.OperatorId,
                SecurityIncidentNoticeKind.Ftc,
                SecurityIncidentTests.Now.AddDays(-1),
                "FTC-2026-0042",
                null,
                AuthOperatorStamps.Operator
            ),
            _incidents,
            Save(),
            _bus,
            CancellationToken.None
        );
        Assert.True(ftc.IsSuccess, ftc.IsFailure ? ftc.Error.Message : null);
        Assert.Equal(SecurityIncidentAudit.NoticeRecorded, LastAudit());

        var closed = await CloseSecurityIncidentHandler.Handle(
            new CloseSecurityIncidentCommand(
                id,
                AuthOperatorStamps.OperatorId,
                SecurityIncidentTests.Summary,
                AuthOperatorStamps.Operator
            ),
            _incidents,
            Save(),
            _bus,
            CancellationToken.None
        );
        Assert.True(closed.IsSuccess, closed.IsFailure ? closed.Error.Message : null);
        Assert.Equal(SecurityIncidentAudit.Closed, LastAudit());
        Assert.Equal(SecurityIncidentStatus.Closed, closed.Value.Status);
        Assert.True(closed.Value.FtcNoticeRequired);

        // Ni el título ni el resumen viajan en la auditoría.
        Assert.All(
            AuditRecords(),
            audit =>
            {
                Assert.DoesNotContain("Exposed backup bucket", audit.AfterJson ?? string.Empty);
                Assert.DoesNotContain(SecurityIncidentTests.Summary, audit.AfterJson ?? string.Empty);
            }
        );
        // Alta, alcance, dos cambios de estado, avisos, aviso a la FTC y cierre.
        Assert.Equal(7, AuditRecords().Count);
    }

    [Fact]
    public async Task Scope_rejects_the_platform_office_and_unknown_offices()
    {
        var incident = SecurityIncidentTests.Recorded();
        _incidents.Incidents.Add(incident);

        var platform = await Scope(incident.Id, Office(PlatformTenant.Id, 3));
        var unknown = await Scope(incident.Id, Office(Guid.NewGuid(), 3));

        Assert.Equal(SecurityIncidentErrors.OfficeNotCustomer, platform.Error);
        Assert.Equal(SecurityIncidentErrors.OfficeNotFound, unknown.Error);
        Assert.Empty(incident.Offices);
        Assert.Empty(AuditRecords());
    }

    [Fact]
    public async Task Writes_require_a_reason()
    {
        var incident = SecurityIncidentTests.Recorded();
        _incidents.Incidents.Add(incident);

        var result = await ChangeSecurityIncidentStatusHandler.Handle(
            new ChangeSecurityIncidentStatusCommand(
                incident.Id,
                AuthOperatorStamps.OperatorId,
                SecurityIncidentStatus.Contained,
                "short",
                AuthOperatorStamps.Operator
            ),
            _incidents,
            Save(),
            _bus,
            CancellationToken.None
        );

        Assert.Equal(PlatformReason.Invalid, result.Error);
        Assert.Equal(SecurityIncidentStatus.Open, incident.Status);
    }

    private Task<BuildingBlocks.Results.Result<SecurityIncidentDetail>> Scope(
        Guid id,
        params AffectedOfficeRequest[] offices
    ) =>
        UpdateSecurityIncidentScopeHandler.Handle(
            new UpdateSecurityIncidentScopeCommand(
                id,
                AuthOperatorStamps.OperatorId,
                offices,
                Reason,
                AuthOperatorStamps.Operator
            ),
            _incidents,
            _tenants,
            Save(),
            _bus,
            CancellationToken.None
        );

    private Task<BuildingBlocks.Results.Result<SecurityIncidentDetail>> Status(
        Guid id,
        SecurityIncidentStatus status
    ) =>
        ChangeSecurityIncidentStatusHandler.Handle(
            new ChangeSecurityIncidentStatusCommand(
                id,
                AuthOperatorStamps.OperatorId,
                status,
                Reason,
                AuthOperatorStamps.Operator
            ),
            _incidents,
            Save(),
            _bus,
            CancellationToken.None
        );

    private OrderedUnitOfWork Save() => new(_bus);

    private List<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent> AuditRecords() =>
        _bus
            .Published.OfType<BuildingBlocks.Messaging.PlatformIntegrationEvents.PlatformOperatorActionRecordedIntegrationEvent>()
            .ToList();

    private string LastAudit() => AuditRecords()[^1].Action;

    private static AffectedOfficeRequest Office(Guid tenantId, int count) =>
        new(tenantId, new Dictionary<string, int> { ["CA"] = count }, null);

    private static Tenant Tenant(Guid id, TenantKind kind, string subDomain) =>
        TaxVision.Auth.Domain.Tenants.Tenant.Register(id, subDomain, subDomain, kind, "America/New_York").Value;
}
