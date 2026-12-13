using BuildingBlocks.Tenancy;
using TaxVision.Auth.Application.Common;
using TaxVision.Auth.Domain.Mfa;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Application;

/// <summary>SEC-04: la cuenta de emergencia siempre pasa por segundo factor, salvo con el interruptor global apagado.</summary>
public sealed class MfaRequirementTests
{
    private readonly User _account = User.RegisterBreakGlass(
        "Rescue",
        "Account",
        "rescue@example.com",
        "hash",
        DateTime.UtcNow,
        User.BreakGlassMaxLifetime
    ).Value;

    [Fact]
    public async Task Break_glass_account_must_enroll_even_with_the_office_policy_off()
    {
        var mfa = new InMemoryMfaRepository { Policy = TenantMfaPolicy.CreateDefault(PlatformTenant.Id) };

        var disposition = await MfaRequirement.DisposeAsync(_account, mfa, CancellationToken.None);

        Assert.True(disposition.MustEnroll);
        Assert.False(disposition.ChallengeRequired);
    }

    // D-09: el dueño y los administradores deciden; sin MFA siempre entran.
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Office_admin_without_mfa_is_always_let_in(bool withPolicy)
    {
        var admin = OfficeAdmin();
        var mfa = new InMemoryMfaRepository
        {
            Policy = withPolicy ? TenantMfaPolicy.CreateDefault(admin.TenantId) : null,
        };

        var disposition = await MfaRequirement.DisposeAsync(admin, mfa, CancellationToken.None);

        Assert.False(disposition.MustEnroll);
        Assert.False(disposition.ChallengeRequired);
    }

    [Fact]
    public async Task Office_admin_with_mfa_on_still_gets_the_challenge()
    {
        var admin = OfficeAdmin();
        var mfa = new InMemoryMfaRepository { Policy = TenantMfaPolicy.CreateDefault(admin.TenantId) };
        mfa.Enroll(admin);

        var disposition = await MfaRequirement.DisposeAsync(admin, mfa, CancellationToken.None);

        Assert.True(disposition.ChallengeRequired);
    }

    [Fact]
    public async Task Office_admin_can_turn_mfa_off()
    {
        var admin = OfficeAdmin();
        var mfa = new InMemoryMfaRepository { Policy = TenantMfaPolicy.CreateDefault(admin.TenantId) };

        Assert.False(await MfaRequirement.IsRequiredByPolicyAsync(admin, mfa, CancellationToken.None));
    }

    private static User OfficeAdmin() =>
        User.Register(Guid.NewGuid(), "Bea", "Admin", "bea@example.com", "hash", UserActorType.TenantAdmin).Value;

    [Fact]
    public async Task Break_glass_account_with_a_confirmed_factor_gets_the_challenge()
    {
        var mfa = new InMemoryMfaRepository();
        mfa.Enroll(_account);

        var disposition = await MfaRequirement.DisposeAsync(_account, mfa, CancellationToken.None);

        Assert.True(disposition.ChallengeRequired);
    }

    [Fact]
    public async Task The_global_switch_still_turns_it_off()
    {
        var disposition = await MfaRequirement.DisposeAsync(
            _account,
            new InMemoryMfaRepository(),
            CancellationToken.None,
            enforced: false
        );

        Assert.False(disposition.MustEnroll);
        Assert.False(disposition.ChallengeRequired);
    }
}
