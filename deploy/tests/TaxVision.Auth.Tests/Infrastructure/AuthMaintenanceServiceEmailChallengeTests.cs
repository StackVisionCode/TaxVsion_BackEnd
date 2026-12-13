using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Api.Jobs;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Onboarding.Domain.EmailVerification;

namespace TaxVision.Auth.Tests.Infrastructure;

// F2-03 (CP-14, D-41): los desafíos de correo del alta vencidos hace más de 30 días se borran.
public sealed class AuthMaintenanceServiceEmailChallengeTests
{
    private sealed class NoTenantContext : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid tenantId) { }
    }

    [Fact]
    public async Task Email_challenges_expired_before_the_cutoff_are_purged()
    {
        var databaseName = Guid.NewGuid().ToString();
        var now = DateTime.UtcNow;
        var old = EmailVerificationChallenge
            .Create("old@x.com", "123456", now.AddDays(-40), TimeSpan.FromMinutes(10))
            .Value;
        var recent = EmailVerificationChallenge
            .Create("new@x.com", "654321", now.AddDays(-2), TimeSpan.FromMinutes(10))
            .Value;

        await using (var seed = CreateContext(databaseName))
        {
            await seed.EmailVerificationChallenges.AddRangeAsync(old, recent);
            await seed.SaveChangesAsync();
        }

        int purged;
        await using (var db = CreateContext(databaseName))
        {
            purged = await AuthMaintenanceService.PurgeExpiredEmailChallengesAsync(
                db,
                now.AddDays(-30),
                CancellationToken.None
            );
            await db.SaveChangesAsync();
        }

        await using var check = CreateContext(databaseName);
        Assert.Equal(1, purged);
        Assert.Equal(recent.Id, (await check.EmailVerificationChallenges.IgnoreQueryFilters().SingleAsync()).Id);
    }

    private static AuthDbContext CreateContext(string databaseName) =>
        new(
            new DbContextOptionsBuilder<AuthDbContext>().UseInMemoryDatabase(databaseName).Options,
            new NoTenantContext()
        );
}
