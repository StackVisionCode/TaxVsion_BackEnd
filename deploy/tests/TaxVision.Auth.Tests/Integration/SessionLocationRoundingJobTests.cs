using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting.Internal;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Api.Bootstrap;
using TaxVision.Auth.Domain.Sessions;
using TaxVision.Auth.Domain.Users;
using TaxVision.Auth.Infrastructure.Persistence;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// D-113 (PB-16): las sesiones guardadas antes de D-58 tienen coordenadas con 2 decimales. El job de arranque las
/// redondea con la misma regla (1 decimal); empieza en simulación y es idempotente. Corre en una base temporal.
/// </summary>
public sealed class SessionLocationRoundingJobTests : IAsyncLifetime
{
    private static readonly DateTime ResolvedAt = new(2026, 10, 1, 12, 0, 0, DateTimeKind.Utc);

    private AuthTestDatabase _database = null!;
    private Guid _old;
    private Guid _oldSecond;
    private Guid _recent;
    private Guid _withoutLocation;

    public async Task InitializeAsync()
    {
        _database = await AuthTestDatabase.CreateAsync();
        var tenantId = Guid.NewGuid();
        var user = User.Register(
            tenantId,
            "Session",
            "Holder",
            $"{Guid.NewGuid():N}@example.test",
            "hash",
            UserActorType.TenantEmployee
        ).Value;
        var old = Start(tenantId, user.Id, Location("US", "California", "Mountain View", 37.42, -122.08));
        var oldSecond = Start(tenantId, user.Id, Location("DO", null, "Santo Domingo", 18.47, -69.93));
        var recent = Start(tenantId, user.Id, Location("US", "Texas", "Austin", 30.3, -97.7));
        var withoutLocation = Start(tenantId, user.Id, null);
        (_old, _oldSecond, _recent, _withoutLocation) = (old.Id, oldSecond.Id, recent.Id, withoutLocation.Id);

        await using (var db = _database.NewContext(tenantId))
        {
            db.Users.Add(user);
            db.UserSessions.AddRange(old, oldSecond, recent, withoutLocation);
            await db.SaveChangesAsync();
        }

        // Como quedaron las de antes de D-58: 2 decimales.
        await using (var db = _database.NewContext(tenantId))
        {
            await SetCoordinatesAsync(db, _old, 37.42, -122.08);
            await SetCoordinatesAsync(db, _oldSecond, 18.47, -69.93);
        }
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact(Timeout = 120_000)]
    public async Task Old_sessions_are_rounded_only_outside_the_simulation_and_only_once()
    {
        var job = Job();

        var dryRun = await job.RunAsync(dryRun: true, CancellationToken.None);

        Assert.Equal((true, 2, 0, 0), (dryRun.DryRun, dryRun.Pending, dryRun.Rounded, dryRun.Failed));
        Assert.Equal((37.42, -122.08), Coordinates(await LocationAsync(_old)));

        var real = await job.RunAsync(dryRun: false, CancellationToken.None);

        Assert.Equal((false, 2, 2, 0), (real.DryRun, real.Pending, real.Rounded, real.Failed));
        var old = await LocationAsync(_old);
        Assert.Equal((37.4, -122.1), Coordinates(old));
        Assert.Equal(
            ("US", "California", "Mountain View", SessionLocation.DbIpSource, ResolvedAt),
            (old!.CountryCode, old.Region, old.City, old.Source, old.ResolvedAtUtc)
        );
        Assert.Equal((18.5, -69.9), Coordinates(await LocationAsync(_oldSecond)));
        Assert.Equal((30.3, -97.7), Coordinates(await LocationAsync(_recent)));
        Assert.Null(await LocationAsync(_withoutLocation));

        var again = await job.RunAsync(dryRun: false, CancellationToken.None);

        Assert.Equal((0, 0, 0), (again.Pending, again.Rounded, again.Failed));
    }

    private static UserSession Start(Guid tenantId, Guid userId, SessionLocation? location) =>
        UserSession.Start(tenantId, userId, "Chrome", "agent", "203.0.113.10", location: location);

    private static SessionLocation Location(
        string country,
        string? region,
        string city,
        double latitude,
        double longitude
    ) => SessionLocation.Create(country, region, city, latitude, longitude, ResolvedAt).Value;

    private static Task SetCoordinatesAsync(AuthDbContext db, Guid sessionId, double latitude, double longitude) =>
        db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE UserSessions SET LocationLatitude = {latitude}, LocationLongitude = {longitude} WHERE Id = {sessionId}"
        );

    private static (double?, double?) Coordinates(SessionLocation? location) =>
        (location?.Latitude, location?.Longitude);

    private async Task<SessionLocation?> LocationAsync(Guid sessionId)
    {
        await using var db = _database.NewContext(Guid.Empty);
        var session = await db.UserSessions.IgnoreQueryFilters().AsNoTracking().SingleAsync(s => s.Id == sessionId);
        return session.Location;
    }

    private SessionLocationRoundingJob Job()
    {
        var services = new ServiceCollection();
        services.AddScoped<AuthDbContext>(_ => _database.NewContext(Guid.Empty));
        services.Configure<SessionLocationRoundingOptions>(o => o.BatchSize = 1);
        var provider = services.BuildServiceProvider();
        return new SessionLocationRoundingJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            new ApplicationLifetime(NullLogger<ApplicationLifetime>.Instance),
            provider.GetRequiredService<IOptions<SessionLocationRoundingOptions>>(),
            NullLogger<SessionLocationRoundingJob>.Instance
        );
    }
}
