using BuildingBlocks.Authorization;
using BuildingBlocks.Messaging.AuthIntegrationEvents;
using BuildingBlocks.Messaging.PlatformIntegrationEvents;
using BuildingBlocks.Results;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Operators.Commands;
using TaxVision.Auth.Application.Operators.Queries;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Tests.Application;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>V2-F1-L09: roles de la oficina de plataforma por sus propios comandos, con techo, versión y auditoría.</summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class PlatformRoleCommandsTests : IAsyncLifetime
{
    private readonly List<Guid> _roleIds = [];
    private User _operator = null!;
    private User _holder = null!;

    public async Task InitializeAsync()
    {
        _operator = NewOperator("Olga");
        _holder = NewOperator("Hugo");
        await using var db = NewContext();
        db.Users.AddRange(_operator, _holder);
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        var userIds = new[] { _operator.Id, _holder.Id };
        await db.UserRoles.Where(link => userIds.Contains(link.UserId)).ExecuteDeleteAsync();
        await db.Users.IgnoreQueryFilters().Where(user => userIds.Contains(user.Id)).ExecuteDeleteAsync();
        await db.Roles.IgnoreQueryFilters().Where(role => _roleIds.Contains(role.Id)).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Editing_a_template_fans_out_to_holders()
    {
        var template = Role.CreateFromTemplate(PlatformTenant.Id, PlatformRoleTemplates.Auditor).Value;
        template.SetPermissions([PermissionCatalog.IdOf(PlatformPermissions.AuditRead)]);
        await using (var db = NewContext())
        {
            db.Roles.Add(template);
            await db.SaveChangesAsync();
            await new RoleRepository(db).ReplaceUserRolesAsync(_holder.Id, [template.Id], null);
            await db.SaveChangesAsync();
        }
        _roleIds.Add(template.Id);
        var bus = new FakeMessageBus();

        var result = await UpdateAsync(
            new UpdatePlatformRoleCommand(
                template.Id,
                _operator.Id,
                "Auditor",
                "Read-only audit",
                [
                    PermissionCatalog.IdOf(PlatformPermissions.AuditRead),
                    PermissionCatalog.IdOf(PlatformPermissions.AuditExport),
                ],
                template.PermissionsVersion
            ),
            bus
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        var notice = Assert.Single(bus.Published.OfType<UserRolesChangedIntegrationEvent>());
        Assert.Equal(_holder.Id, notice.UserId);
        Assert.Contains(PlatformPermissions.AuditExport, notice.PermissionCodes);
        Assert.Single(bus.Published.OfType<RolePermissionsChangedIntegrationEvent>());
        var audit = Assert.Single(bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(PlatformRoleHandlers.UpdatedAction, audit.Action);
        Assert.Equal(_operator.Id, audit.OperatorUserId);
        Assert.Contains(PlatformPermissions.AuditExport, audit.AfterJson);
        Assert.DoesNotContain(PlatformPermissions.AuditExport, audit.BeforeJson);
    }

    // Un operador que no es Owner no amplía su propio rol con permisos que no tiene.
    [Fact]
    public async Task A_non_owner_cannot_widen_their_own_role()
    {
        var template = Role.CreateFromTemplate(PlatformTenant.Id, PlatformRoleTemplates.Auditor).Value;
        template.SetPermissions([PermissionCatalog.IdOf(PlatformPermissions.AuditRead)]);
        await using (var db = NewContext())
        {
            db.Roles.Add(template);
            await db.SaveChangesAsync();
            await new RoleRepository(db).ReplaceUserRolesAsync(_holder.Id, [template.Id], null);
            await db.SaveChangesAsync();
        }
        _roleIds.Add(template.Id);

        var result = await UpdateAsync(
            new UpdatePlatformRoleCommand(
                template.Id,
                _holder.Id,
                "Auditor",
                null,
                [
                    PermissionCatalog.IdOf(PlatformPermissions.AuditRead),
                    PermissionCatalog.IdOf(PlatformPermissions.SecurityAuthorizationModeManage),
                ],
                template.PermissionsVersion
            ),
            new FakeMessageBus(),
            NoPlatformOwners.Instance
        );

        Assert.Equal(PlatformGrantCeiling.AboveOwn.Code, result.Error.Code);
    }

    [Fact]
    public async Task Stale_version_is_rejected()
    {
        var created = await CreateAsync(
            "Stale",
            [PermissionCatalog.IdOf(PlatformPermissions.AuditRead)],
            new FakeMessageBus()
        );
        var bus = new FakeMessageBus();

        var result = await UpdateAsync(
            new UpdatePlatformRoleCommand(
                created.Id,
                _operator.Id,
                created.Name,
                null,
                [],
                created.PermissionsVersion - 1
            ),
            bus
        );

        Assert.Equal(PlatformRoleHandlers.VersionConflict.Code, result.Error.Code);
        Assert.Empty(bus.Published);
    }

    // El Owner es rol de sistema: nadie le quita owner.assign por esta vía, así que no hace falta otra guardia.
    [Fact]
    public async Task Owner_role_cannot_be_edited()
    {
        Guid ownerRoleId;
        int version;
        await using (var db = NewContext())
        {
            var owner = await db
                .Roles.IgnoreQueryFilters()
                .SingleAsync(role => role.TenantId == PlatformTenant.Id && role.Name == Role.SystemPlatformOwner);
            (ownerRoleId, version) = (owner.Id, owner.PermissionsVersion);
        }

        var update = await UpdateAsync(
            new UpdatePlatformRoleCommand(ownerRoleId, _operator.Id, "Owner", null, [], version),
            new FakeMessageBus()
        );
        var deactivate = await DeactivateAsync(ownerRoleId, new FakeMessageBus());

        Assert.Equal("Role.System", update.Error.Code);
        Assert.Equal("Role.System", deactivate.Error.Code);
    }

    [Fact]
    public async Task Office_permission_is_rejected()
    {
        var bus = new FakeMessageBus();

        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await CreatePlatformRoleHandler.Handle(
            new CreatePlatformRoleCommand(
                _operator.Id,
                $"Office {Guid.NewGuid():N}"[..20],
                null,
                [PermissionCatalog.IdOf(PermissionCatalog.CustomersView)]
            ),
            new RoleRepository(db),
            new PlatformOwnerGuardTests.FakePlatformOwners([_operator.Id], activeCount: 2),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            AuditOn(),
            db,
            bus,
            CancellationToken.None
        );
        await transaction.RollbackAsync();

        Assert.Equal(PermissionCeiling.ErrorCode, result.Error.Code);
        Assert.Empty(bus.Published);
    }

    // Conexiones de SMS, correo y drives: ni el Owner las pone en otro rol.
    [Theory]
    [InlineData(PlatformPermissions.SmsProvidersManage)]
    [InlineData(PlatformPermissions.ConnectorsProvidersManage)]
    [InlineData(PlatformPermissions.StorageProvidersManage)]
    public async Task Connection_permissions_cannot_go_to_another_role(string code)
    {
        var created = await CreateAsync(
            "Custom",
            [PermissionCatalog.IdOf(PlatformPermissions.AuditRead)],
            new FakeMessageBus()
        );
        var bus = new FakeMessageBus();

        var result = await UpdateAsync(
            new UpdatePlatformRoleCommand(
                created.Id,
                _operator.Id,
                created.Name,
                null,
                [PermissionCatalog.IdOf(PlatformPermissions.AuditRead), PermissionCatalog.IdOf(code)],
                created.PermissionsVersion
            ),
            bus
        );

        Assert.Equal(PlatformRoleHandlers.AdministratorOnly.Code, result.Error.Code);
        Assert.Empty(bus.Published);
    }

    [Fact]
    public async Task Editing_the_administrator_keeps_the_connection_permissions()
    {
        var fixedIds = PermissionCatalog.AdministratorOnlyCodes.Select(PermissionCatalog.IdOf).ToList();
        var administrator = Role.CreateFromTemplate(
            PlatformTenant.Id,
            PlatformRoleTemplates.PlatformAdministrator
        ).Value;
        administrator.Update($"Admin {Guid.NewGuid():N}"[..20], null);
        administrator.SetPermissions(fixedIds);
        await using (var db = NewContext())
        {
            db.Roles.Add(administrator);
            await db.SaveChangesAsync();
        }
        _roleIds.Add(administrator.Id);

        var result = await UpdateAsync(
            new UpdatePlatformRoleCommand(
                administrator.Id,
                _operator.Id,
                administrator.Name,
                null,
                [PermissionCatalog.IdOf(PlatformPermissions.AuditRead)],
                administrator.PermissionsVersion
            ),
            new FakeMessageBus()
        );

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        await using var check = NewContext();
        var saved = await check
            .Roles.IgnoreQueryFilters()
            .Include(role => role.Permissions)
            .SingleAsync(role => role.Id == administrator.Id);
        Assert.Equal(fixedIds.Count + 1, saved.Permissions.Count);
    }

    [Fact]
    public async Task Deactivating_a_role_is_audited()
    {
        var created = await CreateAsync(
            "Retired",
            [PermissionCatalog.IdOf(PlatformPermissions.AuditRead)],
            new FakeMessageBus()
        );
        var bus = new FakeMessageBus();

        var result = await DeactivateAsync(created.Id, bus);

        Assert.True(result.IsSuccess);
        var audit = Assert.Single(bus.Published.OfType<PlatformOperatorActionRecordedIntegrationEvent>());
        Assert.Equal(PlatformRoleHandlers.DeactivatedAction, audit.Action);
    }

    [Fact]
    public async Task Permissions_catalog_marks_platform_only_as_grantable()
    {
        await using var db = NewContext();

        var catalog = await GetPlatformPermissionsCatalogHandler.Handle(
            new GetPlatformPermissionsCatalogQuery(),
            new RoleRepository(db),
            CancellationToken.None
        );

        Assert.True(catalog.Single(permission => permission.Code == PlatformPermissions.RolesRead).Grantable);
        Assert.False(
            catalog.Single(permission => permission.Code == PlatformPermissions.SecurityIncidentContain).Grantable
        );
        Assert.False(catalog.Single(permission => permission.Code == PermissionCatalog.CustomersView).Grantable);
        Assert.False(catalog.Single(permission => permission.Code == PlatformPermissions.SmsProvidersManage).Grantable);
    }

    private async Task<PlatformRoleResponse> CreateAsync(
        string name,
        IReadOnlyList<Guid> permissionIds,
        FakeMessageBus bus
    )
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await CreatePlatformRoleHandler.Handle(
            new CreatePlatformRoleCommand(_operator.Id, $"{name} {Guid.NewGuid():N}"[..20], null, permissionIds),
            new RoleRepository(db),
            new PlatformOwnerGuardTests.FakePlatformOwners([_operator.Id], activeCount: 2),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            AuditOn(),
            db,
            bus,
            CancellationToken.None
        );
        await transaction.CommitAsync();
        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Message : null);
        _roleIds.Add(result.Value.Id);
        return result.Value;
    }

    private static async Task<Result> UpdateAsync(
        UpdatePlatformRoleCommand command,
        FakeMessageBus bus,
        IPlatformOwners? owners = null
    )
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await UpdatePlatformRoleHandler.Handle(
            command,
            new RoleRepository(db),
            new UserRepository(db),
            owners ?? new PlatformOwnerGuardTests.FakePlatformOwners([command.RequestedByUserId], activeCount: 2),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            AuditOn(),
            db,
            bus,
            CancellationToken.None
        );
        await transaction.CommitAsync();
        return result;
    }

    private async Task<Result> DeactivateAsync(Guid roleId, FakeMessageBus bus)
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var result = await DeactivatePlatformRoleHandler.Handle(
            new DeactivatePlatformRoleCommand(roleId, _operator.Id),
            new RoleRepository(db),
            new UserRepository(db),
            new FakeAuthAuditWriter(),
            new FakeRequestContext(),
            new FakeCorrelationContext(),
            AuditOn(),
            db,
            bus,
            CancellationToken.None
        );
        await transaction.CommitAsync();
        return result;
    }

    private static IOptions<PlatformAuditOptions> AuditOn() =>
        Options.Create(new PlatformAuditOptions { Enabled = true });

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
