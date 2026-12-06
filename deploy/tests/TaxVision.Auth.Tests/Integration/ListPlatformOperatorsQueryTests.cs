using System.Text.Json;
using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Application.Platform.Attestations;
using TaxVision.Auth.Domain.Roles;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Infrastructure.Persistence.Repositories;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>V2-F1-L12 contra SQL Server: solo la oficina de plataforma, con roles, último acceso como fecha y sin IP.</summary>
[Collection(PlatformOperatorsCollection.Name)]
public sealed class ListPlatformOperatorsQueryTests : IAsyncLifetime
{
    private const string SessionIp = "203.0.113.77";
    private readonly string _marker = $"dir{Guid.NewGuid():N}"[..14];
    private User _operator = null!;
    private User _office = null!;
    private Role _role = null!;

    public async Task InitializeAsync()
    {
        _operator = User.Register(
            PlatformTenant.Id,
            "Olga",
            _marker,
            $"op.{_marker}@example.test",
            "hash",
            UserActorType.PlatformAdmin
        ).Value;
        _office = User.Register(
            Guid.NewGuid(),
            "Eva",
            _marker,
            $"office.{_marker}@example.test",
            "hash",
            UserActorType.TenantEmployee
        ).Value;
        _role = Role.Create(
            PlatformTenant.Id,
            $"Dir {_marker}",
            null,
            targetActorType: UserActorType.PlatformAdmin
        ).Value;
        await using var db = NewContext();
        db.Users.AddRange(_operator, _office);
        db.Roles.Add(_role);
        db.UserRoles.Add(UserRole.Create(_operator.Id, _role.Id, null));
        db.UserSessions.Add(UserSession.Start(PlatformTenant.Id, _operator.Id, "Laptop", "agent", SessionIp));
        await db.SaveChangesAsync();
    }

    public async Task DisposeAsync()
    {
        await using var db = NewContext();
        var userIds = new[] { _operator.Id, _office.Id };
        await db
            .UserSessions.IgnoreQueryFilters()
            .Where(session => userIds.Contains(session.UserId))
            .ExecuteDeleteAsync();
        await db.UserRoles.Where(link => userIds.Contains(link.UserId)).ExecuteDeleteAsync();
        await db.Users.IgnoreQueryFilters().Where(user => userIds.Contains(user.Id)).ExecuteDeleteAsync();
        await db.Roles.IgnoreQueryFilters().Where(role => role.Id == _role.Id).ExecuteDeleteAsync();
    }

    [Fact]
    public async Task Returns_only_platform_operators()
    {
        await using var db = NewContext();
        var directory = NewDirectory(db);

        var page = await directory.ListAsync(1, 100, _marker, null, default);

        var found = Assert.Single(page.Items);
        Assert.Equal(_operator.Id, found.Id);
        Assert.Equal($"Dir {_marker}", Assert.Single(found.Roles).Name);
        Assert.Null(await directory.GetAsync(_office.Id, default));
        Assert.Equal(_operator.Id, (await directory.GetAsync(_operator.Id, default))!.Id);
    }

    [Fact]
    public async Task Never_returns_ip()
    {
        await using var db = NewContext();
        var directory = NewDirectory(db);

        var found = await directory.GetAsync(_operator.Id, default);

        Assert.Equal(DateOnly.FromDateTime(DateTime.UtcNow), found!.LastAccessDate);
        Assert.DoesNotContain(SessionIp, JsonSerializer.Serialize(found));
    }

    // V2-F4-L05: campos del directorio para la consola.
    [Fact]
    public async Task Returns_the_console_directory_fields()
    {
        await using var db = NewContext();

        var off = await NewDirectory(db).GetAsync(_operator.Id, default);
        var on = await NewDirectory(db, attestationEnabled: true).GetAsync(_operator.Id, default);

        Assert.False(off!.IsOwner);
        Assert.False(off.IsBreakGlass);
        Assert.Null(off.BreakGlassExpiresAtUtc);
        Assert.Null(off.BreakGlassReviewedAtUtc);
        Assert.NotNull(off.LastAccessAtUtc);
        Assert.InRange(off.LastAccessAtUtc!.Value, DateTime.UtcNow.AddMinutes(-5), DateTime.UtcNow.AddMinutes(5));
        Assert.Equal(DateOnly.FromDateTime(off.LastAccessAtUtc.Value), off.LastAccessDate);
        Assert.InRange((off.CreatedAtUtc - _operator.CreatedAtUtc).Duration(), TimeSpan.Zero, TimeSpan.FromSeconds(1));
        // Bandera apagada: sin estado del aviso; encendida, quien nunca firmó queda Missing.
        Assert.Null(off.AttestationStatus);
        Assert.Equal(OperatorAttestationStatuses.Missing, on!.AttestationStatus);
    }

    // Lectura: el Owner que ya exista en la base local sale marcado (sin crear ni cambiar nada).
    [Fact]
    public async Task Marks_the_platform_owner()
    {
        await using var db = NewContext();
        var ownerId = await db
            .UserRoles.Where(link =>
                db.Roles.IgnoreQueryFilters()
                    .Any(role =>
                        role.Id == link.RoleId
                        && role.TenantId == PlatformTenant.Id
                        && role.IsSystem
                        && role.Name == Role.SystemPlatformOwner
                    )
            )
            .Select(link => (Guid?)link.UserId)
            .FirstOrDefaultAsync();
        if (ownerId is null)
            return;

        var owner = await NewDirectory(db).GetAsync(ownerId.Value, default);

        Assert.True(owner!.IsOwner);
    }

    private static PlatformOperatorDirectory NewDirectory(AuthDbContext db, bool attestationEnabled = false) =>
        new(db, Options.Create(new PlatformAttestationOptions { Enabled = attestationEnabled }));

    private static AuthDbContext NewContext() =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new OfficeTenantContext()
        );

    // Contexto de otra oficina: la consulta debe fijar el tenant de plataforma por sí misma.
    private sealed class OfficeTenantContext : ITenantContext
    {
        public Guid TenantId { get; } = Guid.NewGuid();
        public bool HasTenant => true;

        public void SetTenant(Guid id) { }
    }
}
