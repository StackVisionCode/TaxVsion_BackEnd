using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.OfficeExports;
using TaxVision.Auth.Domain.OfficeExports;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// Pedido de exportación contra SQL Server: la oficina bloqueada pide, el operador lo ve y lo libera, y el número, el
/// índice de «uno pendiente por oficina» y el choque entre dos operadores salen de la base.
/// </summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class OfficeExportFlowTests : IAsyncLifetime
{
    private readonly Guid _office = Guid.NewGuid();
    private readonly FakeMessageBus _bus = new();
    private readonly ClosedTenantExportWindow _window = new(
        Options.Create(new ClosedTenantExportOptions { Enabled = true })
    );
    private User _admin = null!;
    private User _operator = null!;

    public async Task InitializeAsync()
    {
        _admin = NewUser(_office, "Ada", UserActorType.TenantAdmin);
        _operator = NewUser(PlatformTenant.Id, "Rita", UserActorType.PlatformAdmin);
        _operator.EnableMfa();
        var office = Tenant
            .Register(_office, "Blocked Office", $"exp-{_office:N}"[..30], TenantKind.Customer, "UTC")
            .Value;
        office.SetBillingAccess(true, "Expired");

        await using var db = NewContext();
        db.Tenants.Add(office);
        db.Users.AddRange(_admin, _operator);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        // Solo datos de esta prueba.
        var ids = new[] { _admin.Id, _operator.Id };
        await using var db = NewContext();
        await db
            .OfficeExportRequests.IgnoreQueryFilters()
            .Where(request => request.OfficeTenantId == _office)
            .ExecuteDeleteAsync();
        await db.AuthAuditLogs.IgnoreQueryFilters().Where(log => log.TenantId == _office).ExecuteDeleteAsync();
        await db.Users.IgnoreQueryFilters().Where(user => ids.Contains(user.Id)).ExecuteDeleteAsync();
        await db.Tenants.Where(tenant => tenant.Id == _office).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task The_office_asks_and_the_operator_releases_the_downloads()
    {
        var sent = await SendAsync();
        Assert.True(sent.IsSuccess, sent.IsFailure ? sent.Error.Message : null);
        Assert.Equal(OfficeExportAccessState.Pending, sent.Value.State);

        OfficeExportRequestView pending;
        await using (var db = NewContext())
        {
            pending = Assert.Single(
                await ListOfficeExportRequestsHandler.Handle(
                    new ListOfficeExportRequestsQuery(OfficeExportRequestStatus.Pending, _office),
                    new OfficeExportRepository(db),
                    new TenantRegistry(db),
                    CancellationToken.None
                )
            );
            Assert.False((await db.Tenants.SingleAsync(t => t.Id == _office)).IsExportReleased(DateTime.UtcNow));
        }
        Assert.Equal(sent.Value.TicketNumber, pending.TicketNumber);
        Assert.Equal("Blocked Office", pending.OfficeName);
        Assert.Equal(_admin.Email, pending.RequestedByEmail);

        var released = await ReleaseAsync(pending.Id);
        Assert.True(released.IsSuccess, released.IsFailure ? released.Error.Message : null);

        await using (var db = NewContext())
        {
            var office = await db.Tenants.SingleAsync(t => t.Id == _office);
            Assert.True(office.IsExportReleased(DateTime.UtcNow));
            Assert.Null(office.ExportRequestPendingSinceUtc);
            Assert.Equal(2, await db.AuthAuditLogs.IgnoreQueryFilters().CountAsync(log => log.TenantId == _office));
        }
        Assert.Contains(
            _bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>(),
            action => action.Action == OfficeExportAudit.Released
        );
        // Ya respondido: una segunda respuesta no entra.
        Assert.Equal(OfficeExportErrors.NotPending.Code, (await ReleaseAsync(pending.Id)).Error.Code);
    }

    [Fact]
    public async Task The_database_keeps_a_single_pending_request_per_office()
    {
        Assert.True((await SendAsync()).IsSuccess);

        Assert.Equal(OfficeExportErrors.AlreadyPending.Code, (await SendAsync()).Error.Code);

        // Dos administradores a la vez: el segundo pasa la revisión y lo frena el índice.
        await using var db = NewContext();
        db.OfficeExportRequests.Add(
            OfficeExportRequest
                .Send(
                    _office,
                    _admin.Id,
                    OfficeExportOfficeState.Blocked,
                    OfficeExportPurpose.KeepRecords,
                    null,
                    DateTime.UtcNow
                )
                .Value
        );
        await Assert.ThrowsAsync<ConflictException>(() => db.SaveChangesAsync());
    }

    [Fact]
    public async Task Two_operators_answering_at_once_do_not_overwrite_each_other()
    {
        Assert.True((await SendAsync()).IsSuccess);
        await using var first = NewContext();
        await using var second = NewContext();
        var mine = (await new OfficeExportRepository(first).GetPendingAsync(_office, CancellationToken.None))!;
        var theirs = (await new OfficeExportRepository(second).GetPendingAsync(_office, CancellationToken.None))!;

        mine.Release(_operator.Id, DateTime.UtcNow.AddDays(7), null, DateTime.UtcNow);
        await first.SaveChangesAsync();
        theirs.Decline(_operator.Id, OfficeExportDeclineReason.SuspectedFraud, "Checked by phone.", DateTime.UtcNow);

        await Assert.ThrowsAsync<ConflictException>(() => second.SaveChangesAsync());
    }

    private async Task<Result<OfficeExportAccessResponse>> SendAsync()
    {
        await using var db = NewContext();
        return await SendOfficeExportRequestHandler.Handle(
            new SendOfficeExportRequestCommand(_admin.Id, OfficeExportPurpose.MoveToAnotherSystem, null),
            new UserRepository(db),
            new TenantRegistry(db),
            new OfficeExportRepository(db),
            _window,
            new AuthAuditStore(db),
            new AvatarRequestContext(),
            new AvatarCorrelation(),
            db,
            _bus,
            CancellationToken.None
        );
    }

    private async Task<Result<OfficeExportRequestView>> ReleaseAsync(Guid requestId)
    {
        await using var db = NewContext();
        return await ReleaseOfficeExportHandler.Handle(
            new ReleaseOfficeExportCommand(
                _operator.Id,
                requestId,
                "Called the owner back.",
                new PlatformOperatorStamp(_operator.Id, "203.0.113.9", "trace-export")
            ),
            new UserRepository(db),
            new TenantRegistry(db),
            new OfficeExportRepository(db),
            FixedPlatformSettings.For("taxoffix.test"),
            new AuthAuditStore(db),
            new AvatarRequestContext(),
            new AvatarCorrelation(),
            db,
            _bus,
            CancellationToken.None
        );
    }

    private static User NewUser(Guid tenantId, string name, UserActorType actorType) =>
        User.Register(tenantId, name, "Test", $"{Guid.NewGuid():N}@example.test", "hash", actorType).Value;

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
