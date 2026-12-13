using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using TaxVision.Auth.Api.Jobs;
using TaxVision.Auth.Domain.TenantDomains;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Onboarding.Domain.SubdomainReservations;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>
/// D-117 (CP-14): las altas vencidas se borran 90 días después de vencer, con su reserva de subdominio. Las que
/// tienen un pago, las recientes y las que no vencieron se quedan. Empieza en simulación. Corre en una base temporal.
/// </summary>
public sealed class IncompleteSignupPurgeJobTests : IAsyncLifetime
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

    private AuthTestDatabase _database = null!;
    private Guid _oldUnpaid;
    private Guid _oldPaid;
    private Guid _recent;
    private Guid _oldPending;

    public async Task InitializeAsync()
    {
        _database = await AuthTestDatabase.CreateAsync();
        var oldUnpaid = Expired(Now.AddDays(-100));
        var oldPaid = Expired(Now.AddDays(-100));
        var recent = Expired(Now.AddDays(-10));
        var oldPending = Onboarding(Now.AddDays(-100));
        (_oldUnpaid, _oldPaid, _recent, _oldPending) = (oldUnpaid.Id, oldPaid.Id, recent.Id, oldPending.Id);
        var reservation = OnboardingSubdomainReservation
            .Create(
                SubdomainSlug.Create($"oak{Guid.NewGuid():N}"[..20]).Value,
                oldUnpaid.Id,
                oldUnpaid.Email,
                Now.AddDays(-100),
                TimeSpan.FromMinutes(30)
            )
            .Value;

        await using (var db = _database.NewContext(Guid.Empty))
        {
            db.TenantOnboardings.AddRange(oldUnpaid, oldPaid, recent, oldPending);
            db.OnboardingSubdomainReservations.Add(reservation);
            await db.SaveChangesAsync();
            await db.Database.ExecuteSqlInterpolatedAsync(
                $"UPDATE TenantOnboardings SET PaymentCompletedAtUtc = {Now.AddDays(-100)} WHERE Id = {oldPaid.Id}"
            );
        }
    }

    public async Task DisposeAsync() => await _database.DisposeAsync();

    [Fact(Timeout = 120_000)]
    public async Task Old_expired_sign_ups_without_payment_are_deleted_only_outside_the_simulation()
    {
        var job = Job();

        var dryRun = await job.RunOnceAsync(Now, dryRun: true, CancellationToken.None);

        Assert.Equal((true, 1, 0, 0), (dryRun.DryRun, dryRun.Due, dryRun.Deleted, dryRun.Failed));
        Assert.Equal(4, await CountAsync());

        var real = await job.RunOnceAsync(Now, dryRun: false, CancellationToken.None);

        Assert.Equal((false, 1, 1, 0), (real.DryRun, real.Due, real.Deleted, real.Failed));
        await using var db = _database.NewContext(Guid.Empty);
        var left = await db.TenantOnboardings.IgnoreQueryFilters().Select(o => o.Id).ToListAsync();
        Assert.Equal(new[] { _oldPaid, _recent, _oldPending }.Order(), left.Order());
        Assert.False(await db.OnboardingSubdomainReservations.AnyAsync(r => r.OnboardingId == _oldUnpaid));

        var again = await job.RunOnceAsync(Now, dryRun: false, CancellationToken.None);

        Assert.Equal((0, 0), (again.Due, again.Deleted));
    }

    private static TenantOnboarding Onboarding(DateTime createdAt) =>
        TenantOnboarding
            .Create($"{Guid.NewGuid():N}@example.test", createdAt, Guid.NewGuid(), "Ada", "Signup", null, createdAt)
            .Value;

    private static TenantOnboarding Expired(DateTime createdAt)
    {
        var onboarding = Onboarding(createdAt);
        Assert.True(onboarding.MarkExpired().IsSuccess);
        return onboarding;
    }

    private async Task<int> CountAsync()
    {
        await using var db = _database.NewContext(Guid.Empty);
        return await db.TenantOnboardings.IgnoreQueryFilters().CountAsync();
    }

    private IncompleteSignupPurgeJob Job()
    {
        var services = new ServiceCollection();
        services.AddScoped<AuthDbContext>(_ => _database.NewContext(Guid.Empty));
        services.Configure<IncompleteSignupPurgeOptions>(o => o.BatchSize = 1);
        var provider = services.BuildServiceProvider();
        return new IncompleteSignupPurgeJob(
            provider.GetRequiredService<IServiceScopeFactory>(),
            provider.GetRequiredService<IOptions<IncompleteSignupPurgeOptions>>(),
            NullLogger<IncompleteSignupPurgeJob>.Instance
        );
    }
}
