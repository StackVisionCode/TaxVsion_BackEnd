using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Infrastructure.Persistence.Repositories;

namespace TaxVision.Auth.Tests.Integration;

/// <summary>Los filtros de altas cobradas se traducen a SQL Server y los contadores suman lo mismo que la lista. Solo lee.</summary>
public sealed class PaidSignUpQueryIntegrationTests
{
    [Fact]
    public async Task Every_view_runs_on_sql_server_and_matches_its_count()
    {
        var now = DateTime.UtcNow;
        await using var db = new AuthDbContext(
            new DbContextOptionsBuilder<AuthDbContext>().UseSqlServer(AuthIntegrationDatabase.ConnectionString).Options,
            new NoTenant()
        );
        var repository = new TenantOnboardingRepository(db);

        var counts = await repository.CountPaidUnfinishedAsync(now);

        Assert.Equal(counts.WaitingForCustomer, await TotalAsync(SignUpAdminView.WaitingForCustomer));
        Assert.Equal(counts.LinkExpired, await TotalAsync(SignUpAdminView.LinkExpired));
        Assert.Equal(counts.SettingUp, await TotalAsync(SignUpAdminView.SettingUp));
        Assert.Equal(counts.NeedsReview, await TotalAsync(SignUpAdminView.NeedsReview));
        Assert.Equal(
            counts.WaitingForCustomer + counts.LinkExpired + counts.SettingUp + counts.NeedsReview,
            await TotalAsync(SignUpAdminView.Unfinished)
        );
        Assert.Equal(0, await TotalAsync(SignUpAdminView.Unfinished, $"{Guid.NewGuid():N}"));
        Assert.NotNull(await repository.GetStalledProvisioningAsync(now.AddYears(-50), 1));

        async Task<int> TotalAsync(SignUpAdminView view, string? search = null) =>
            (await repository.SearchAdminAsync(new SignUpAdminFilter(null, view, search, now, 1, 5))).TotalCount;
    }

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
