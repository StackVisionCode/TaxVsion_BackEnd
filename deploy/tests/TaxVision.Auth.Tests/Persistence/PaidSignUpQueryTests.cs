using BuildingBlocks.Tenancy;
using Microsoft.EntityFrameworkCore;
using TaxVision.Auth.Infrastructure.Persistence;
using TaxVision.Auth.Onboarding.Application.Abstractions;
using TaxVision.Auth.Onboarding.Domain.TenantOnboardings;
using TaxVision.Auth.Onboarding.Infrastructure.Persistence.Repositories;
using TaxVision.Auth.Tests.Onboarding;

namespace TaxVision.Auth.Tests.Persistence;

/// <summary>La lista y los contadores de la consola usan la misma regla que el dominio (<c>PaidStageAt</c>).</summary>
public sealed class PaidSignUpQueryTests
{
    private static readonly DateTime Now = DateTime.UtcNow;
    private readonly string _database = Guid.NewGuid().ToString();

    private readonly TenantOnboarding[] _signUps =
    [
        OnboardingTestFactory.NewOnboarding(Now),
        PaidSignUps.LinkSent(Now),
        PaidSignUps.LinkSent(Now.AddDays(-30)),
        PaidSignUps.Expired(Now.AddDays(-40)),
        PaidSignUps.SettingUp(Now),
        PaidSignUps.Failed(Now),
        PaidSignUps.InReview(Now),
        Refunded(),
    ];

    [Fact]
    public async Task Each_view_returns_exactly_the_sign_ups_of_its_stage()
    {
        var repository = await SeededAsync();

        foreach (var stage in Enum.GetValues<PaidSignUpStage>())
        {
            var (items, total) = await repository.SearchAdminAsync(Filter(Enum.Parse<SignUpAdminView>($"{stage}")));

            var expected = _signUps.Where(s => s.PaidStageAt(Now) == stage).Select(s => s.Id).Order();
            Assert.Equal(expected, items.Select(s => s.Id).Order());
            Assert.Equal(items.Count, total);
            Assert.NotEmpty(items);
        }
    }

    [Fact]
    public async Task Unfinished_is_every_paid_sign_up_without_a_ready_office()
    {
        var repository = await SeededAsync();

        var (items, total) = await repository.SearchAdminAsync(Filter(SignUpAdminView.Unfinished));

        Assert.Equal(6, total);
        Assert.All(items, s => Assert.NotNull(s.PaidStageAt(Now)));
    }

    [Fact]
    public async Task Counts_add_up_to_the_unfinished_view()
    {
        var repository = await SeededAsync();

        Assert.Equal(new PaidSignUpCounts(1, 2, 2, 1), await repository.CountPaidUnfinishedAsync(Now));
    }

    [Fact]
    public async Task Search_matches_the_email_the_office_and_the_subdomain()
    {
        var repository = await SeededAsync();
        var email = _signUps[0].Email;

        Assert.Equal(_signUps.Length, (await repository.SearchAdminAsync(Filter(null, email[..5]))).TotalCount);
        Assert.Equal(3, (await repository.SearchAdminAsync(Filter(null, "Castillo Tax"))).TotalCount);
        Assert.Equal(3, (await repository.SearchAdminAsync(Filter(null, "castillotax"))).TotalCount);
        Assert.Equal(0, (await repository.SearchAdminAsync(Filter(null, "nobody-here"))).TotalCount);
    }

    private static SignUpAdminFilter Filter(SignUpAdminView? view, string? search = null) =>
        new(Status: null, view, search, Now, Page: 1, PageSize: 50);

    private static TenantOnboarding Refunded()
    {
        var onboarding = PaidSignUps.Expired(Now);
        onboarding.MarkRefunded("Customer never finished.");
        return onboarding;
    }

    private async Task<TenantOnboardingRepository> SeededAsync()
    {
        await using (var seed = NewContext())
        {
            seed.TenantOnboardings.AddRange(_signUps);
            await seed.SaveChangesAsync();
        }
        return new TenantOnboardingRepository(NewContext());
    }

    private AuthDbContext NewContext() =>
        new(new DbContextOptionsBuilder<AuthDbContext>().UseInMemoryDatabase(_database).Options, new NoTenant());

    private sealed class NoTenant : ITenantContext
    {
        public Guid TenantId => Guid.Empty;
        public bool HasTenant => false;

        public void SetTenant(Guid id) { }
    }
}
