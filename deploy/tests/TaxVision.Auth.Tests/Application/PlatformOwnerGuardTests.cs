using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Abstractions;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Application.Users.Commands;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Tests.Application;

/// <summary>V2-F1-L04: nunca cero Owners, nadie se da roles a sí mismo y solo un Owner toca a otro Owner.</summary>
public sealed class PlatformOwnerGuardTests
{
    private static readonly Guid OwnerA = Guid.NewGuid();
    private static readonly Guid OwnerB = Guid.NewGuid();
    private static readonly Guid Administrator = Guid.NewGuid();

    [Fact]
    public async Task Last_owner_cannot_be_deactivated()
    {
        // El llamador figura como Owner pero ya no cuenta como activo: queda uno solo.
        var owners = new FakePlatformOwners([OwnerA, OwnerB], activeCount: 1);

        var result = await PlatformOwnerGuard.EnsureCanRemoveAsync(
            PlatformTenant.Id,
            OwnerA,
            OwnerB,
            owners,
            new CountingLock(),
            CancellationToken.None
        );

        Assert.Equal(PlatformOwnerGuard.LastOwner.Code, result.Error.Code);
    }

    [Fact]
    public async Task Last_owner_cannot_be_offboarded()
    {
        var owners = new FakePlatformOwners([OwnerA, OwnerB], activeCount: 1);
        var adminLock = new CountingLock();

        var result = await PlatformOwnerGuard.EnsureCanRemoveAsync(
            PlatformTenant.Id,
            OwnerA,
            OwnerB,
            owners,
            adminLock,
            CancellationToken.None
        );

        Assert.True(result.IsFailure);
        Assert.Equal(1, adminLock.Acquired); // Se cuenta bajo el candado de la oficina.
    }

    [Fact]
    public void Last_owner_cannot_lose_the_role() =>
        Assert.Equal(
            PlatformOwnerGuard.LastOwner.Code,
            PlatformOwnerGuard.EnsureAnotherOwnerRemains(activeOwners: 1).Error.Code
        );

    [Fact]
    public async Task Operator_cannot_change_own_roles()
    {
        // Corta antes de tocar datos: no hacen falta dependencias.
        var result = await AssignUserRolesHandler.Handle(
            new AssignUserRolesCommand(PlatformTenant.Id, Administrator, [], Administrator),
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            null!,
            CancellationToken.None
        );

        Assert.Equal("User.SelfAction", result.Error.Code);
    }

    [Fact]
    public async Task Administrator_cannot_deactivate_an_owner()
    {
        var owners = new FakePlatformOwners([OwnerA, OwnerB], activeCount: 2);

        var remove = await PlatformOwnerGuard.EnsureCanRemoveAsync(
            PlatformTenant.Id,
            Administrator,
            OwnerA,
            owners,
            new CountingLock(),
            CancellationToken.None
        );
        var manage = await PlatformOwnerGuard.EnsureCanManageAsync(
            PlatformTenant.Id,
            Administrator,
            OwnerA,
            owners,
            CancellationToken.None
        );

        Assert.Equal(PlatformOwnerGuard.OwnerTargetRequiresOwner.Code, remove.Error.Code);
        Assert.Equal(PlatformOwnerGuard.OwnerTargetRequiresOwner.Code, manage.Error.Code);
    }

    [Fact]
    public async Task Owner_can_deactivate_another_owner_when_one_remains()
    {
        var owners = new FakePlatformOwners([OwnerA, OwnerB], activeCount: 2);

        var result = await PlatformOwnerGuard.EnsureCanRemoveAsync(
            PlatformTenant.Id,
            OwnerA,
            OwnerB,
            owners,
            new CountingLock(),
            CancellationToken.None
        );

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task Owner_role_cannot_be_assigned_through_role_assignment()
    {
        var owners = new FakePlatformOwners([OwnerA], activeCount: 1);
        var ownerRole = OwnerRole();
        var other = Role.Create(PlatformTenant.Id, "Support", null).Value;

        // Agregarlo a quien no lo tiene, o quitárselo a quien lo tiene: los dos por el endpoint dedicado.
        var add = await PlatformOwnerGuard.EnsureOwnerUnchangedAsync(
            PlatformTenant.Id,
            Administrator,
            [ownerRole, other],
            owners,
            CancellationToken.None
        );
        var remove = await PlatformOwnerGuard.EnsureOwnerUnchangedAsync(
            PlatformTenant.Id,
            OwnerA,
            [other],
            owners,
            CancellationToken.None
        );
        var keep = await PlatformOwnerGuard.EnsureOwnerUnchangedAsync(
            PlatformTenant.Id,
            OwnerA,
            [ownerRole, other],
            owners,
            CancellationToken.None
        );

        Assert.Equal(PlatformOwnerGuard.OwnerViaDedicatedEndpoint.Code, add.Error.Code);
        Assert.Equal(PlatformOwnerGuard.OwnerViaDedicatedEndpoint.Code, remove.Error.Code);
        Assert.True(keep.IsSuccess);
    }

    [Fact]
    public void Owner_role_cannot_be_invited()
    {
        var result = PlatformOwnerGuard.EnsureNotOwnerRole([OwnerRole()]);

        Assert.Equal(PlatformOwnerGuard.OwnerViaDedicatedEndpoint.Code, result.Error.Code);
        Assert.True(
            PlatformOwnerGuard.EnsureNotOwnerRole([Role.Create(PlatformTenant.Id, "Support", null).Value]).IsSuccess
        );
    }

    [Fact]
    public async Task Office_tenants_are_not_affected()
    {
        // Fuera de la oficina de plataforma la guardia no consulta nada.
        var office = Guid.NewGuid();
        var owners = new FakePlatformOwners([OwnerA], activeCount: 1);

        Assert.True(
            (
                await PlatformOwnerGuard.EnsureCanRemoveAsync(
                    office,
                    Administrator,
                    OwnerA,
                    owners,
                    new CountingLock(),
                    CancellationToken.None
                )
            ).IsSuccess
        );
        Assert.True(
            (
                await PlatformOwnerGuard.EnsureCanManageAsync(
                    office,
                    Administrator,
                    OwnerA,
                    owners,
                    CancellationToken.None
                )
            ).IsSuccess
        );
        Assert.Equal(0, owners.Queries);
    }

    private static Role OwnerRole() =>
        Role.Create(PlatformTenant.Id, Role.SystemPlatformOwner, null, isSystem: true).Value;

    internal sealed class FakePlatformOwners(IReadOnlyCollection<Guid> owners, int activeCount) : IPlatformOwners
    {
        public int Queries { get; private set; }

        public Task<bool> IsOwnerAsync(Guid userId, CancellationToken ct)
        {
            Queries++;
            return Task.FromResult(owners.Contains(userId));
        }

        public Task<int> CountActiveAsync(CancellationToken ct)
        {
            Queries++;
            return Task.FromResult(activeCount);
        }

        public Task<IReadOnlyList<Guid>> GetActiveIdsAsync(CancellationToken ct)
        {
            Queries++;
            return Task.FromResult<IReadOnlyList<Guid>>(owners.ToList());
        }
    }

    private sealed class CountingLock : ITenantAdminLock
    {
        public int Acquired { get; private set; }

        public Task AcquireAsync(Guid tenantId, CancellationToken ct)
        {
            Acquired++;
            return Task.CompletedTask;
        }
    }
}
