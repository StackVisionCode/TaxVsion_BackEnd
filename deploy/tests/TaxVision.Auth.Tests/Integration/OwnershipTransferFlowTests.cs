using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Ownership;
using TaxVision.Auth.Domain.Audit;
using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// SP-16 (D-32) contra SQL Server: el dueño inicia la transferencia, el administrador con MFA la acepta, el dueño
/// anterior queda como administrador con aviso y la revierte dentro del plazo. Cada paso queda en la auditoría de la
/// oficina; si nadie la acepta, el job la vence.
/// </summary>
public sealed class OwnershipTransferFlowTests : IAsyncLifetime
{
    private readonly Guid _office = Guid.NewGuid();
    private readonly FakeMessageBus _bus = new();
    private User _owner = null!;
    private User _admin = null!;

    public async Task InitializeAsync()
    {
        _owner = User.Register(
            _office,
            "Ada",
            "Owner",
            $"{Guid.NewGuid():N}@example.test",
            "hash",
            UserActorType.TenantAdmin,
            onboardingId: Guid.NewGuid()
        ).Value;
        _admin = User.Register(
            _office,
            "Bea",
            "Admin",
            $"{Guid.NewGuid():N}@example.test",
            "hash",
            UserActorType.TenantAdmin
        ).Value;
        await using var db = NewContext();
        db.Tenants.Add(
            Tenant.Register(_office, "Transfer Office", $"own-{_office:N}"[..30], TenantKind.Customer, "UTC").Value
        );
        db.Users.AddRange(_owner, _admin);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        // Solo datos de esta prueba.
        await using var db = NewContext();
        await db.OwnershipTransfers.IgnoreQueryFilters().Where(t => t.TenantId == _office).ExecuteDeleteAsync();
        await db.AuthAuditLogs.IgnoreQueryFilters().Where(log => log.TenantId == _office).ExecuteDeleteAsync();
        await db.Users.IgnoreQueryFilters().Where(user => user.TenantId == _office).ExecuteDeleteAsync();
        await db.Tenants.Where(t => t.Id == _office).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Owner_transfers_new_owner_accepts_and_previous_owner_reverts()
    {
        Guid transferId;
        await using (var db = NewContext())
        {
            var started = await StartOwnershipTransferHandler.Handle(
                new StartOwnershipTransferCommand(_office, _owner.Id, _admin.Id),
                new UserRepository(db),
                new OwnershipRepository(db),
                new AuthAuditStore(db),
                new AvatarRequestContext(),
                new AvatarCorrelation(),
                db,
                _bus,
                CancellationToken.None
            );
            Assert.True(started.IsSuccess, started.IsFailure ? started.Error.Message : null);
            transferId = started.Value.Transfer!.Id;
            Assert.Equal(7, started.Value.RevertDays);
        }

        // Sin MFA no se acepta.
        await using (var db = NewContext())
        {
            var refused = await Accept(db, transferId);
            Assert.Equal(OwnershipErrors.MfaRequired.Code, refused.Error.Code);
            await db
                .Users.IgnoreQueryFilters()
                .Where(user => user.Id == _admin.Id)
                .ExecuteUpdateAsync(set => set.SetProperty(user => user.MfaEnabled, true));
        }

        await using (var db = NewContext())
        {
            var accepted = await Accept(db, transferId);
            Assert.True(accepted.IsSuccess, accepted.IsFailure ? accepted.Error.Message : null);
            Assert.Equal(_admin.Id, accepted.Value.OwnerUserId);
        }

        await using (var db = NewContext())
        {
            var users = new UserRepository(db);
            Assert.True((await users.GetByIdAsync(_admin.Id))!.IsOwner);
            var previous = (await users.GetByIdAsync(_owner.Id))!;
            Assert.False(previous.IsOwner);
            Assert.Equal(UserActorType.TenantAdmin, previous.ActorType);
            Assert.True(previous.IsActive);
        }

        await using (var db = NewContext())
        {
            var reverted = await RevertOwnershipTransferHandler.Handle(
                new RevertOwnershipTransferCommand(_office, _owner.Id, transferId),
                new UserRepository(db),
                new OwnershipRepository(db),
                new AuthAuditStore(db),
                new AvatarRequestContext(),
                new AvatarCorrelation(),
                db,
                _bus,
                CancellationToken.None
            );
            Assert.True(reverted.IsSuccess, reverted.IsFailure ? reverted.Error.Message : null);
        }

        await using (var db = NewContext())
        {
            var users = new UserRepository(db);
            Assert.True((await users.GetByIdAsync(_owner.Id))!.IsOwner);
            Assert.False((await users.GetByIdAsync(_admin.Id))!.IsOwner);
            var actions = await db
                .AuthAuditLogs.IgnoreQueryFilters()
                .Where(log => log.TenantId == _office && log.Action.StartsWith("auth.ownership."))
                .OrderBy(log => log.OccurredAtUtc)
                .Select(log => log.Action)
                .ToListAsync();
            Assert.Equal(
                [OwnershipAudit.TransferStarted, OwnershipAudit.TransferAccepted, OwnershipAudit.TransferReverted],
                actions
            );
        }

        var alerts = _bus.Published.OfType<SecurityAlertIntegrationEvent>().ToList();
        Assert.Contains(
            alerts,
            a => a.UserId == _admin.Id && a.AlertType == SecurityAlertType.OwnershipTransferRequested
        );
        Assert.Contains(alerts, a => a.UserId == _owner.Id && a.AlertType == SecurityAlertType.OwnershipTransferred);
        Assert.Contains(
            alerts,
            a => a.UserId == _admin.Id && a.AlertType == SecurityAlertType.OwnershipTransferReverted
        );
    }

    [Fact]
    public async Task Another_admin_cannot_start_a_transfer_and_an_unanswered_one_expires()
    {
        await using (var db = NewContext())
        {
            var refused = await StartOwnershipTransferHandler.Handle(
                new StartOwnershipTransferCommand(_office, _admin.Id, _owner.Id),
                new UserRepository(db),
                new OwnershipRepository(db),
                new AuthAuditStore(db),
                new AvatarRequestContext(),
                new AvatarCorrelation(),
                db,
                _bus,
                CancellationToken.None
            );
            Assert.Equal(OwnershipErrors.NotOwner.Code, refused.Error.Code);
        }

        Guid transferId;
        await using (var db = NewContext())
        {
            var started = await StartOwnershipTransferHandler.Handle(
                new StartOwnershipTransferCommand(_office, _owner.Id, _admin.Id),
                new UserRepository(db),
                new OwnershipRepository(db),
                new AuthAuditStore(db),
                new AvatarRequestContext(),
                new AvatarCorrelation(),
                db,
                _bus,
                CancellationToken.None
            );
            transferId = started.Value.Transfer!.Id;
        }

        var later = DateTime.UtcNow.AddDays(8);
        await using (var db = NewContext())
        {
            Assert.Contains(transferId, await new OwnershipRepository(db).GetDueTransferIdsAsync(later, 500, default));
            var expired = await OwnershipTransferSweep.ExpireAsync(
                transferId,
                later,
                new OwnershipRepository(db),
                new AuthAuditStore(db),
                db,
                "trace-expiry",
                CancellationToken.None
            );
            Assert.True(expired);
        }

        await using (var db = NewContext())
        {
            var stored = await new OwnershipRepository(db).GetTransferAsync(_office, transferId, default);
            Assert.Equal(OwnershipTransferStatus.Expired, stored!.Status);
            Assert.True(
                await db
                    .AuthAuditLogs.IgnoreQueryFilters()
                    .AnyAsync(log => log.TenantId == _office && log.Action == OwnershipAudit.TransferExpired)
            );
            Assert.True((await new UserRepository(db).GetByIdAsync(_owner.Id))!.IsOwner);
        }
    }

    private Task<BuildingBlocks.Results.Result<OwnershipStateResponse>> Accept(AuthDbContext db, Guid transferId) =>
        AcceptOwnershipTransferHandler.Handle(
            new AcceptOwnershipTransferCommand(_office, _admin.Id, transferId),
            new UserRepository(db),
            new OwnershipRepository(db),
            new AuthAuditStore(db),
            new AvatarRequestContext(),
            new AvatarCorrelation(),
            db,
            _bus,
            CancellationToken.None
        );

    private AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new OfficeContext(_office)
        );

    private sealed class OfficeContext(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
