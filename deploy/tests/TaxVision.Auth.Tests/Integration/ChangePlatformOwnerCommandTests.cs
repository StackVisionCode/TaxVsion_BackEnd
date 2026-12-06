using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>V2-F1-L04: conceder el Owner guarda el rol y publica permisos, auditoría y aviso a los Owners.</summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class ChangePlatformOwnerCommandTests : IAsyncLifetime
{
    private User _owner = null!;
    private User _operator = null!;

    public async Task InitializeAsync()
    {
        _owner = NewOperator("Olga");
        _operator = NewOperator("Pablo");
        await using var db = NewContext();
        db.Users.AddRange(_owner, _operator);
        await db.SaveChangesAsync();
        var ownerRole = await OwnerRoleAsync(db);
        await new RoleRepository(db).ReplaceUserRolesAsync(_owner.Id, [ownerRole.Id], null);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        var ids = new[] { _owner.Id, _operator.Id };
        await db.UserRoles.Where(link => ids.Contains(link.UserId)).ExecuteDeleteAsync();
        await db.Users.IgnoreQueryFilters().Where(user => ids.Contains(user.Id)).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Grant_publishes_roles_changed_and_audit()
    {
        var bus = new FakeMessageBus();

        var result = await HandleAsync(
            new ChangePlatformOwnerCommand(_operator.Id, _owner.Id, true, "New owner for support", "SUP-42"),
            bus
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
        var rolesChanged = Assert.Single(bus.Published.OfType<UserRolesChangedIntegrationEvent>());
        Assert.Equal(_operator.Id, rolesChanged.UserId);
        Assert.Contains(Role.SystemPlatformOwner, rolesChanged.RoleNames);

        var audit = Assert.Single(bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(ChangePlatformOwnerHandler.GrantedAction, audit.Action);
        Assert.Equal(_owner.Id, audit.OperatorUserId);
        Assert.Equal(_operator.Id.ToString(), audit.ResourceId);
        Assert.Equal("New owner for support", audit.Reason);
        Assert.Equal("{\"owner\":false}", audit.BeforeJson);
        Assert.Equal("{\"owner\":true}", audit.AfterJson);

        var alerted = bus.Published.OfType<SecurityAlertIntegrationEvent>().Select(alert => alert.UserId).ToHashSet();
        Assert.Contains(_owner.Id, alerted);
        Assert.Contains(_operator.Id, alerted);

        await using var db = NewContext();
        Assert.True(await new PlatformOwners(db).IsOwnerAsync(_operator.Id, CancellationToken.None));
    }

    [Fact]
    public async Task Revoke_of_the_only_other_owner_keeps_one()
    {
        await HandleAsync(
            new ChangePlatformOwnerCommand(_operator.Id, _owner.Id, true, "New owner for support", null),
            new FakeMessageBus()
        );

        var revoke = await HandleAsync(
            new ChangePlatformOwnerCommand(_owner.Id, _operator.Id, false, "Rotating the owner role", null),
            new FakeMessageBus()
        );

        Assert.True(revoke.IsSuccess);
        await using var db = NewContext();
        Assert.False(await new PlatformOwners(db).IsOwnerAsync(_owner.Id, CancellationToken.None));
        Assert.True(await new PlatformOwners(db).CountActiveAsync(CancellationToken.None) >= 1);
    }

    [Fact]
    public async Task Owner_cannot_grant_to_self_and_non_owner_cannot_grant()
    {
        var self = await HandleAsync(
            new ChangePlatformOwnerCommand(_owner.Id, _owner.Id, true, "Granting to myself", null),
            new FakeMessageBus()
        );
        var byOperator = await HandleAsync(
            new ChangePlatformOwnerCommand(_owner.Id, _operator.Id, false, "Removing the owner", null),
            new FakeMessageBus()
        );

        Assert.Equal(PlatformOwnerGuard.SelfAssignment.Code, self.Error.Code);
        Assert.Equal(PlatformOwnerGuard.OwnerRequired.Code, byOperator.Error.Code);
    }

    private static async Task<Result> HandleAsync(ChangePlatformOwnerCommand command, FakeMessageBus bus)
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await ChangePlatformOwnerHandler.Handle(
            command,
            new UserRepository(db),
            new RoleRepository(db),
            new PlatformOwners(db),
            new SqlTenantAdminLock(db, Options.Create(new TenantAdminLockOptions())),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            Options.Create(new PlatformAuditOptions { Enabled = true }),
            db,
            bus,
            CancellationToken.None
        );
        await transaction.CommitAsync();
        return result;
    }

    private static async Task<Role> OwnerRoleAsync(AuthDbContext db) =>
        await db
            .Roles.IgnoreQueryFilters()
            .SingleAsync(role => role.TenantId == PlatformTenant.Id && role.Name == Role.SystemPlatformOwner);

    private static User NewOperator(string name) =>
        User.Register(
            PlatformTenant.Id,
            name,
            "Operator",
            $"{Guid.NewGuid():N}@example.test",
            "hash",
            UserActorType.PlatformAdmin
        ).Value;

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
