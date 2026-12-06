using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Platform.Incidents;
using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Platform.Events;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// V2-F3-L07 contra SQL Server: Seguridad registra un incidente con dos oficinas de prueba y 600 personas sin cifrar,
/// ve que aplica el aviso a la FTC, pide los avisos (un evento por oficina), registra el aviso a la FTC, cierra con
/// resumen y exporta. Siete acciones de auditoría; el incidente queda en las tres tablas y abierto para L02 hasta cerrar.
/// </summary>
public sealed class SecurityIncidentFlowTests : IAsyncLifetime
{
    private const string Reason = "Local test incident for the Safeguards plan.";

    private readonly Guid _officeA = Guid.NewGuid();
    private readonly Guid _officeB = Guid.NewGuid();
    private readonly FakeMessageBus _bus = new();
    private Guid _incidentId;

    public async Task InitializeAsync()
    {
        await using var db = NewContext();
        db.Tenants.Add(
            Tenant
                .Register(_officeA, "Incident Office A", $"inc-a-{_officeA:N}"[..30], TenantKind.Customer, "UTC")
                .Value
        );
        db.Tenants.Add(
            Tenant
                .Register(_officeB, "Incident Office B", $"inc-b-{_officeB:N}"[..30], TenantKind.Customer, "UTC")
                .Value
        );
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        // Solo datos de esta prueba en la base temporal.
        await using var db = NewContext();
        await db
            .SecurityIncidentNotices.IgnoreQueryFilters()
            .Where(n => n.IncidentId == _incidentId)
            .ExecuteDeleteAsync();
        await db
            .SecurityIncidentOffices.IgnoreQueryFilters()
            .Where(o => o.IncidentId == _incidentId)
            .ExecuteDeleteAsync();
        await db.SecurityIncidents.IgnoreQueryFilters().Where(i => i.Id == _incidentId).ExecuteDeleteAsync();
        await db.Tenants.Where(t => t.Id == _officeA || t.Id == _officeB).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Record_scope_notify_and_close_with_audit()
    {
        var recorded = await RunAsync(db =>
            RecordSecurityIncidentHandler.Handle(
                new RecordSecurityIncidentCommand(
                    AuthOperatorStamps.OperatorId,
                    "Local test incident",
                    DateTime.UtcNow.AddDays(-1),
                    SecurityIncidentSeverity.High,
                    SecurityIncidentDataEncryption.NotEncrypted,
                    Reason,
                    AuthOperatorStamps.Operator
                ),
                new SecurityIncidentRepository(db),
                db,
                _bus,
                CancellationToken.None
            )
        );
        _incidentId = recorded.Id;

        var scoped = await RunAsync(db =>
            UpdateSecurityIncidentScopeHandler.Handle(
                new UpdateSecurityIncidentScopeCommand(
                    _incidentId,
                    AuthOperatorStamps.OperatorId,
                    [
                        new AffectedOfficeRequest(
                            _officeA,
                            new Dictionary<string, int> { ["CA"] = 350, ["NV"] = 50 },
                            null
                        ),
                        new AffectedOfficeRequest(_officeB, new Dictionary<string, int> { ["TX"] = 200 }, null),
                    ],
                    Reason,
                    AuthOperatorStamps.Operator
                ),
                new SecurityIncidentRepository(db),
                new TenantRegistry(db),
                db,
                _bus,
                CancellationToken.None
            )
        );
        Assert.Equal(600, scoped.TotalAffected);
        Assert.True(scoped.FtcNoticeRequired);
        Assert.Equal(recorded.DiscoveredAtUtc.AddDays(30), scoped.FtcDeadlineUtc);

        await ChangeStatusAsync(SecurityIncidentStatus.Contained);
        await ChangeStatusAsync(SecurityIncidentStatus.Notifying);

        await using (var db = NewContext())
        {
            var repository = new SecurityIncidentRepository(db);
            var requested = await RequestIncidentOfficeNoticesHandler.Handle(
                new RequestIncidentOfficeNoticesCommand(
                    _incidentId,
                    AuthOperatorStamps.OperatorId,
                    Reason,
                    AuthOperatorStamps.Operator
                ),
                repository,
                db,
                _bus,
                CancellationToken.None
            );
            Assert.True(requested.IsSuccess, requested.IsFailure ? requested.Error.Message : null);
            var tracked = await repository.GetAsync(_incidentId, CancellationToken.None);
            Assert.Equal(
                new[] { _officeA, _officeB }.Order(),
                tracked!
                    .DomainEvents.OfType<SecurityIncidentOfficeNoticeRequested>()
                    .Select(e => e.OfficeTenantId)
                    .Order()
            );
        }

        await RunAsync(db =>
            RecordIncidentNoticeHandler.Handle(
                new RecordIncidentNoticeCommand(
                    _incidentId,
                    AuthOperatorStamps.OperatorId,
                    SecurityIncidentNoticeKind.Ftc,
                    DateTime.UtcNow.AddMinutes(-5),
                    "FTC-LOCAL-TEST",
                    null,
                    AuthOperatorStamps.Operator
                ),
                new SecurityIncidentRepository(db),
                db,
                _bus,
                CancellationToken.None
            )
        );

        await using (var db = NewContext())
            Assert.True(await new SecurityIncidentRepository(db).HasOpenIncidentForOfficeAsync(_officeA, default));

        var closed = await RunAsync(db =>
            CloseSecurityIncidentHandler.Handle(
                new CloseSecurityIncidentCommand(
                    _incidentId,
                    AuthOperatorStamps.OperatorId,
                    "Rotated the exposed key and both offices were notified.",
                    AuthOperatorStamps.Operator
                ),
                new SecurityIncidentRepository(db),
                db,
                _bus,
                CancellationToken.None
            )
        );
        Assert.Equal(SecurityIncidentStatus.Closed, closed.Status);

        var export = await RunAsync(db =>
            ExportSecurityIncidentScopeHandler.Handle(
                new ExportSecurityIncidentScopeCommand(
                    _incidentId,
                    AuthOperatorStamps.OperatorId,
                    AuthOperatorStamps.Operator
                ),
                new SecurityIncidentRepository(db),
                db,
                _bus,
                CancellationToken.None
            )
        );
        Assert.Equal(3, export.Rows.Count);

        await using (var db = NewContext())
        {
            var repository = new SecurityIncidentRepository(db);
            Assert.False(await repository.HasOpenIncidentForOfficeAsync(_officeA, default));
            var stored = await repository.GetAsync(_incidentId, CancellationToken.None);
            Assert.NotNull(stored);
            Assert.Equal(PlatformTenant.Id, stored.TenantId);
            Assert.All(stored.Offices, office => Assert.NotNull(office.NoticeRequestedAtUtc));
            Assert.All(stored.Offices, office => Assert.Equal(PlatformTenant.Id, office.TenantId));
            Assert.Equal(400, stored.Offices.Single(o => o.OfficeTenantId == _officeA).AffectedByState.Total);
            var notice = Assert.Single(stored.Notices);
            Assert.Equal(SecurityIncidentNoticeKind.Ftc, notice.Kind);
            Assert.Equal(AuthOperatorStamps.OperatorId, notice.RecordedByUserId);
        }

        var actions = _bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>().Select(a => a.Action);
        Assert.Equal(
            [
                SecurityIncidentAudit.Recorded,
                SecurityIncidentAudit.ScopeUpdated,
                SecurityIncidentAudit.StatusChanged,
                SecurityIncidentAudit.OfficeNoticesRequested,
                SecurityIncidentAudit.NoticeRecorded,
                SecurityIncidentAudit.Closed,
                SecurityIncidentAudit.Exported,
            ],
            actions.Distinct()
        );
    }

    private Task ChangeStatusAsync(SecurityIncidentStatus status) =>
        RunAsync(db =>
            ChangeSecurityIncidentStatusHandler.Handle(
                new ChangeSecurityIncidentStatusCommand(
                    _incidentId,
                    AuthOperatorStamps.OperatorId,
                    status,
                    Reason,
                    AuthOperatorStamps.Operator
                ),
                new SecurityIncidentRepository(db),
                db,
                _bus,
                CancellationToken.None
            )
        );

    private static async Task<T> RunAsync<T>(Func<AuthDbContext, Task<Result<T>>> handler)
    {
        await using var db = NewContext();
        var result = await handler(db);
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        return result.Value;
    }

    // Sin tenant en el contexto: los repositorios fijan el de plataforma.
    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new NoTenantContext()
        );

    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
