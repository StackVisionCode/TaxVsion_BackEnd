using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Migrations;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// V2-F1-L05: la migración da el Owner a los operadores activos de la oficina de plataforma, sin IDs fijos.
/// Cada prueba corre la SQL en una transacción y la deshace: la base de integración es compartida.
/// </summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class AssignPlatformOwnerMigrationTests
{
    [Fact]
    public async Task Active_platform_admins_receive_owner_role()
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var active = await AddOperatorAsync(db, isActive: true);

        await db.Database.ExecuteSqlRawAsync(AssignPlatformOwnerToActiveOperators.UpSql);

        Assert.True(await HasOwnerRoleAsync(db, active.Id));
        var reloaded = await ReloadAsync(db, active.Id);
        Assert.Equal(active.PermissionsVersion + 1, reloaded.PermissionsVersion);
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Inactive_platform_admins_are_skipped()
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var inactive = await AddOperatorAsync(db, isActive: false);
        var office = User.Register(
            Guid.NewGuid(),
            "Office",
            "Admin",
            $"{Guid.NewGuid():N}@example.test",
            "hash",
            UserActorType.TenantAdmin
        ).Value;
        db.Users.Add(office);
        await db.SaveChangesAsync();

        await db.Database.ExecuteSqlRawAsync(AssignPlatformOwnerToActiveOperators.UpSql);

        Assert.False(await HasOwnerRoleAsync(db, inactive.Id));
        Assert.False(await HasOwnerRoleAsync(db, office.Id));
        await transaction.RollbackAsync();
    }

    [Fact]
    public async Task Running_twice_adds_nothing()
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var active = await AddOperatorAsync(db, isActive: true);

        await db.Database.ExecuteSqlRawAsync(AssignPlatformOwnerToActiveOperators.UpSql);
        await db.Database.ExecuteSqlRawAsync(AssignPlatformOwnerToActiveOperators.UpSql);

        Assert.Equal(1, await db.UserRoles.CountAsync(link => link.UserId == active.Id));
        Assert.Equal(active.PermissionsVersion + 1, (await ReloadAsync(db, active.Id)).PermissionsVersion);
        await transaction.RollbackAsync();
    }

    // PermissionsBackfillService toma a los activos sin PermissionsBackfilledAt y publica su UserRolesChanged.
    [Fact]
    public async Task Owners_are_queued_for_the_permissions_backfill()
    {
        await using var db = NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        var active = await AddOperatorAsync(db, isActive: true);
        active.MarkPermissionsBackfilled(DateTime.UtcNow);
        await db.SaveChangesAsync();

        await db.Database.ExecuteSqlRawAsync(AssignPlatformOwnerToActiveOperators.UpSql);

        Assert.Null((await ReloadAsync(db, active.Id)).PermissionsBackfilledAt);
        await transaction.RollbackAsync();
    }

    private static async Task<User> AddOperatorAsync(AuthDbContext db, bool isActive)
    {
        var user = User.Register(
            PlatformTenant.Id,
            "Owner",
            "Candidate",
            $"{Guid.NewGuid():N}@example.test",
            "hash",
            UserActorType.PlatformAdmin
        ).Value;
        if (!isActive)
            user.Deactivate(Guid.NewGuid(), DateTime.UtcNow);
        db.Users.Add(user);
        await db.SaveChangesAsync();
        return user;
    }

    private static Task<bool> HasOwnerRoleAsync(AuthDbContext db, Guid userId) =>
        db.UserRoles.AnyAsync(link =>
            link.UserId == userId
            && db.Roles.IgnoreQueryFilters()
                .Any(role =>
                    role.Id == link.RoleId
                    && role.TenantId == PlatformTenant.Id
                    && role.IsSystem
                    && role.Name == Role.SystemPlatformOwner
                )
        );

    private static Task<User> ReloadAsync(AuthDbContext db, Guid userId) =>
        db.Users.IgnoreQueryFilters().AsNoTracking().SingleAsync(user => user.Id == userId);

    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new NoTenant()
        );

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}

/// <summary>Pruebas que crean operadores en la base compartida: corren una tras otra.</summary>
[CollectionDefinition(Name)]
public sealed class PlatformOperatorsCollection
{
    public const string Name = "PlatformOperators";
}
