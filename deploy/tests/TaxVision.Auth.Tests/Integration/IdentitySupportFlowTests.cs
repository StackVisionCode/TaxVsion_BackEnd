using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Ownership;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.Ownership;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Tenants;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// PC-18 y SP-16 (D-31, D-32 paso 3) contra SQL Server: un operador registra el pedido con ticket y motivo, sale el
/// aviso al correo de la cuenta y solo otro operador lo aplica pasada la espera. El reset de MFA borra los factores y
/// exige configurarlo de nuevo; el cambio de dueño pasa el puesto y el dueño actual puede rechazarlo.
/// </summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class IdentitySupportFlowTests : IAsyncLifetime
{
    private const string Ticket = "SUP-2048";
    private const string Reason = "Video call done; the photo ID matched the account name.";

    private readonly Guid _office = Guid.NewGuid();
    private readonly FakeMessageBus _bus = new();
    private User _owner = null!;
    private User _admin = null!;
    private User _first = null!;
    private User _second = null!;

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
        _owner.EnableMfa();
        _admin = User.Register(
            _office,
            "Bea",
            "Admin",
            $"{Guid.NewGuid():N}@example.test",
            "hash",
            UserActorType.TenantAdmin
        ).Value;
        _admin.EnableMfa();
        _first = Operator("Rita");
        _second = Operator("Abel");

        await using var db = NewContext();
        db.Tenants.Add(
            Tenant.Register(_office, "Support Office", $"sup-{_office:N}"[..30], TenantKind.Customer, "UTC").Value
        );
        db.Users.AddRange(_owner, _first, _second);
        db.MfaMethods.Add(MfaMethod.Create(_office, _owner.Id, MfaMethodType.Totp, "cipher", null).Value);
        db.RecoveryCodes.Add(RecoveryCode.Create(_office, _owner.Id, "code-hash"));
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        // Solo datos de esta prueba.
        var ids = new[] { _owner.Id, _admin.Id, _first.Id, _second.Id };
        await using var db = NewContext();
        await db
            .IdentitySupportRequests.IgnoreQueryFilters()
            .Where(r => r.TargetTenantId == _office || ids.Contains(r.TargetUserId))
            .ExecuteDeleteAsync();
        await db.MfaMethods.IgnoreQueryFilters().Where(m => ids.Contains(m.UserId)).ExecuteDeleteAsync();
        await db.RecoveryCodes.IgnoreQueryFilters().Where(c => ids.Contains(c.UserId)).ExecuteDeleteAsync();
        await db
            .AuthAuditLogs.IgnoreQueryFilters()
            .Where(log => log.TenantId == _office || (log.TargetId != null && ids.Contains(log.TargetId.Value)))
            .ExecuteDeleteAsync();
        await db.UserRoles.IgnoreQueryFilters().Where(link => ids.Contains(link.UserId)).ExecuteDeleteAsync();
        await db.Users.IgnoreQueryFilters().Where(user => ids.Contains(user.Id)).ExecuteDeleteAsync();
        await db.Tenants.Where(t => t.Id == _office).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Owner_mfa_reset_waits_and_is_applied_by_another_operator()
    {
        Guid requestId;
        await using (var db = NewContext())
        {
            var requested = await RequestMfaReset(db, _first, _owner.Id);
            Assert.True(requested.IsSuccess, requested.IsFailure ? requested.Error.Message : null);
            Assert.Equal(IdentitySupportRequestStatus.Pending, requested.Value.Status);
            requestId = requested.Value.Id;
        }

        Assert.Contains(
            _bus.Published.OfType<SecurityAlertIntegrationEvent>(),
            a => a.UserId == _owner.Id && a.AlertType == SecurityAlertType.MfaResetRequestedBySupport
        );

        await using (var db = NewContext())
            Assert.Equal(IdentitySupportErrors.SameOperator.Code, (await Apply(db, _first, requestId)).Error.Code);
        await using (var db = NewContext())
            Assert.Equal(IdentitySupportErrors.WaitNotOver.Code, (await Apply(db, _second, requestId)).Error.Code);

        await PassTheWait(requestId);
        await using (var db = NewContext())
        {
            var applied = await Apply(db, _second, requestId);
            Assert.True(applied.IsSuccess, applied.IsFailure ? applied.Error.Message : null);
            Assert.Equal(IdentitySupportRequestStatus.Applied, applied.Value.Status);
        }

        await using (var db = NewContext())
        {
            var owner = (await new UserRepository(db).GetByIdAsync(_owner.Id))!;
            var mfa = new MfaRepository(db);
            Assert.False(owner.MfaEnabled);
            Assert.Empty(await mfa.GetMethodsAsync(owner.Id));
            Assert.Empty(await mfa.GetRecoveryCodesAsync(owner.Id));
            Assert.False((await MfaRequirement.DisposeAsync(owner, mfa, CancellationToken.None)).MustEnroll);
            var officeActions = await db
                .AuthAuditLogs.IgnoreQueryFilters()
                .Where(log => log.TenantId == _office && log.Action.StartsWith("auth.support."))
                .Select(log => log.Action)
                .ToListAsync();
            Assert.Contains(IdentitySupportAudit.OfficeMfaResetRequested, officeActions);
            Assert.Contains(IdentitySupportAudit.OfficeMfaResetApplied, officeActions);
        }

        Assert.Equal(
            [IdentitySupportAudit.MfaResetRequested, IdentitySupportAudit.MfaResetApplied],
            _bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>().Select(a => a.Action)
        );
        Assert.Contains(
            _bus.Published.OfType<SecurityAlertIntegrationEvent>(),
            a => a.UserId == _owner.Id && a.AlertType == SecurityAlertType.MfaResetBySupport
        );
    }

    [Fact]
    public async Task The_owner_can_ask_for_help_even_with_another_admin()
    {
        await AddAdminAsync();
        await using var db = NewContext();

        var requested = await RequestMfaReset(db, _first, _owner.Id);

        Assert.True(requested.IsSuccess, requested.IsFailure ? requested.Error.Message : null);
    }

    [Fact]
    public async Task A_cancelled_request_is_never_applied()
    {
        Guid requestId;
        await using (var db = NewContext())
            requestId = (await RequestMfaReset(db, _first, _owner.Id)).Value.Id;

        await using (var db = NewContext())
        {
            var cancelled = await CancelIdentitySupportRequestHandler.Handle(
                new CancelIdentitySupportRequestCommand(
                    _second.Id,
                    requestId,
                    "The owner objected by email.",
                    Stamp(_second)
                ),
                new UserRepository(db),
                new RoleRepository(db),
                new TenantRegistry(db),
                new OwnershipRepository(db),
                new AuthAuditStore(db),
                new AvatarRequestContext(),
                new AvatarCorrelation(),
                db,
                _bus,
                CancellationToken.None
            );
            Assert.True(cancelled.IsSuccess, cancelled.IsFailure ? cancelled.Error.Message : null);
        }

        await PassTheWait(requestId);
        await using (var db = NewContext())
            Assert.Equal(IdentitySupportErrors.NotPending.Code, (await Apply(db, _second, requestId)).Error.Code);
        await using (var db = NewContext())
            Assert.True((await new UserRepository(db).GetByIdAsync(_owner.Id))!.MfaEnabled);
    }

    [Fact]
    public async Task Owner_change_by_support_can_be_rejected_by_the_owner_and_otherwise_applies_after_the_wait()
    {
        await AddAdminAsync();

        Guid rejectedId;
        await using (var db = NewContext())
        {
            var requested = await RequestOwnerChange(db);
            Assert.True(requested.IsSuccess, requested.IsFailure ? requested.Error.Message : null);
            rejectedId = requested.Value.Id;
        }
        Assert.Contains(
            _bus.Published.OfType<SecurityAlertIntegrationEvent>(),
            a => a.UserId == _owner.Id && a.AlertType == SecurityAlertType.OwnerChangeRequestedBySupport
        );

        await using (var db = OfficeContext())
        {
            var state = await GetOwnershipStateHandler.Handle(
                new GetOwnershipStateQuery(_office, _owner.Id),
                new OwnershipRepository(db),
                CancellationToken.None
            );
            Assert.Equal(rejectedId, state.Value.SupportChange!.Id);

            var rejected = await RejectSupportOwnerChangeHandler.Handle(
                new RejectSupportOwnerChangeCommand(_office, _owner.Id, rejectedId),
                new UserRepository(db),
                new OwnershipRepository(db),
                new AuthAuditStore(db),
                new AvatarRequestContext(),
                new AvatarCorrelation(),
                db,
                _bus,
                CancellationToken.None
            );
            Assert.True(rejected.IsSuccess, rejected.IsFailure ? rejected.Error.Message : null);
        }

        await PassTheWait(rejectedId);
        await using (var db = NewContext())
            Assert.Equal(IdentitySupportErrors.NotPending.Code, (await Apply(db, _second, rejectedId)).Error.Code);

        Guid requestId;
        await using (var db = NewContext())
            requestId = (await RequestOwnerChange(db)).Value.Id;
        await PassTheWait(requestId);
        await using (var db = NewContext())
        {
            var applied = await Apply(db, _second, requestId);
            Assert.True(applied.IsSuccess, applied.IsFailure ? applied.Error.Message : null);
        }

        await using (var db = NewContext())
        {
            var users = new UserRepository(db);
            Assert.True((await users.GetByIdAsync(_admin.Id))!.IsOwner);
            var previous = (await users.GetByIdAsync(_owner.Id))!;
            Assert.False(previous.IsOwner);
            Assert.Equal(UserActorType.TenantAdmin, previous.ActorType);
            Assert.True(
                await db
                    .AuthAuditLogs.IgnoreQueryFilters()
                    .AnyAsync(log =>
                        log.TenantId == _office && log.Action == IdentitySupportAudit.OfficeOwnerChangeApplied
                    )
            );
        }
        Assert.Contains(
            _bus.Published.OfType<SecurityAlertIntegrationEvent>(),
            a => a.UserId == _owner.Id && a.AlertType == SecurityAlertType.OwnerChangedBySupport
        );
    }

    [Fact]
    public async Task Operator_mfa_reset_needs_the_operators_permission()
    {
        await using (var db = NewContext())
        {
            var refused = await RequestMfaReset(db, _first, _second.Id);
            Assert.Equal(IdentitySupportErrors.OperatorNotAllowed.Code, refused.Error.Code);
        }

        await GrantPlatformOwnerAsync(_first);
        await using (var db = NewContext())
        {
            var requested = await RequestMfaReset(db, _first, _second.Id);
            Assert.True(requested.IsSuccess, requested.IsFailure ? requested.Error.Message : null);
            Assert.Equal(PlatformTenant.Id, requested.Value.TargetTenantId);
        }
    }

    private Task<Result<IdentitySupportRequestResponse>> RequestMfaReset(AuthDbContext db, User actor, Guid targetId) =>
        RequestSupportMfaResetHandler.Handle(
            new RequestSupportMfaResetCommand(actor.Id, targetId, Ticket, Reason, Stamp(actor)),
            new UserRepository(db),
            new RoleRepository(db),
            new TenantRegistry(db),
            new OwnershipRepository(db),
            new AuthAuditStore(db),
            new AvatarRequestContext(),
            new AvatarCorrelation(),
            db,
            _bus,
            CancellationToken.None
        );

    private Task<Result<IdentitySupportRequestResponse>> RequestOwnerChange(AuthDbContext db) =>
        RequestSupportOwnerChangeHandler.Handle(
            new RequestSupportOwnerChangeCommand(_first.Id, _office, _admin.Id, Ticket, Reason, Stamp(_first)),
            new UserRepository(db),
            new RoleRepository(db),
            new TenantRegistry(db),
            new OwnershipRepository(db),
            new AuthAuditStore(db),
            new AvatarRequestContext(),
            new AvatarCorrelation(),
            db,
            _bus,
            CancellationToken.None
        );

    // Como en el servicio, el handler corre dentro de una transacción (la pide el bloqueo del usuario).
    private async Task<Result<IdentitySupportRequestResponse>> Apply(AuthDbContext db, User actor, Guid requestId)
    {
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await ApplyCore(db, actor, requestId);
        await transaction.CommitAsync();
        return result;
    }

    private Task<Result<IdentitySupportRequestResponse>> ApplyCore(AuthDbContext db, User actor, Guid requestId) =>
        ApplyIdentitySupportRequestHandler.Handle(
            new ApplyIdentitySupportRequestCommand(actor.Id, requestId, Stamp(actor)),
            new UserRepository(db),
            new RoleRepository(db),
            new TenantRegistry(db),
            new OwnershipRepository(db),
            new MfaRepository(db),
            new SqlUserLoginLock(db),
            new SessionAccessCutoff(
                new SessionRepository(db),
                new RecordingAccessTokenDenylist(),
                new RecordingSessionRevocationPublisher()
            ),
            new AuthAuditStore(db),
            new AvatarRequestContext(),
            new AvatarCorrelation(),
            db,
            _bus,
            CancellationToken.None
        );

    // La prueba no espera 24 h: adelanta la fecha de su propio pedido.
    private async Task PassTheWait(Guid requestId)
    {
        await using var db = NewContext();
        await db
            .IdentitySupportRequests.IgnoreQueryFilters()
            .Where(r => r.Id == requestId)
            .ExecuteUpdateAsync(set => set.SetProperty(r => r.EligibleAtUtc, DateTime.UtcNow.AddMinutes(-1)));
    }

    private async Task AddAdminAsync()
    {
        await using var db = NewContext();
        db.Users.Add(_admin);
        await db.SaveChangesAsync();
    }

    private async Task GrantPlatformOwnerAsync(User user)
    {
        await using var db = NewContext();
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
        await roles.ReplaceUserRolesAsync(user.Id, [owner.Id], null, default);
        await db.SaveChangesAsync();
    }

    private static PlatformOperatorStamp Stamp(User actor) => new(actor.Id, "203.0.113.9", "trace-support");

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

    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new FixedTenantContext(PlatformTenant.Id)
        );

    private AuthDbContext OfficeContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new FixedTenantContext(_office)
        );

    private sealed class FixedTenantContext(Guid tenantId) : ITenantContext
    {
        public Guid TenantId => tenantId;
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
