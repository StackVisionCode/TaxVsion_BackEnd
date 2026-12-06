using BuildingBlocks.Tenancy;
using TaxVision.Auth.Domain.Users;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>SEC-04: marca, caducidad y revisión de la cuenta de emergencia como invariantes del agregado.</summary>
public sealed class UserBreakGlassTests
{
    private static readonly DateTime Now = new(2026, 12, 3, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Lifetime_is_capped_at_four_hours()
    {
        var result = Register(TimeSpan.FromHours(5));

        Assert.Equal(BreakGlassErrors.Lifetime.Code, result.Error.Code);
    }

    [Fact]
    public void A_normal_operator_cannot_become_break_glass()
    {
        var normal = User.Register(
            PlatformTenant.Id,
            "Carlos",
            "Diaz",
            "carlos@example.com",
            "hash",
            UserActorType.PlatformAdmin
        ).Value;
        Assert.True(normal.Deactivate(Guid.NewGuid(), Now).IsSuccess);

        var result = normal.ReactivateBreakGlass(Now, User.BreakGlassMaxLifetime);

        Assert.Equal(BreakGlassErrors.NotBreakGlass.Code, result.Error.Code);
        Assert.False(normal.IsActive);
    }

    [Fact]
    public void An_active_account_is_not_reactivated()
    {
        var account = Register(User.BreakGlassMaxLifetime).Value;

        var result = account.ReactivateBreakGlass(Now.AddHours(1), User.BreakGlassMaxLifetime);

        Assert.Equal(BreakGlassErrors.StillActive.Code, result.Error.Code);
        Assert.Equal(Now.AddHours(4), account.BreakGlassExpiresAtUtc);
    }

    [Fact]
    public void Cannot_expire_before_its_time()
    {
        var account = Register(User.BreakGlassMaxLifetime).Value;

        Assert.Equal(BreakGlassErrors.NotExpired.Code, account.ExpireBreakGlass(Now.AddHours(3)).Error.Code);
        Assert.True(account.ExpireBreakGlass(Now.AddHours(4)).IsSuccess);
        Assert.False(account.IsActive);
        Assert.Equal(UserDeactivationReason.BreakGlassExpired, account.DeactivationReason);
    }

    [Fact]
    public void Reactivation_starts_a_new_window_and_clears_the_review()
    {
        var account = Register(User.BreakGlassMaxLifetime).Value;
        Assert.True(account.ExpireBreakGlass(Now.AddHours(4)).IsSuccess);
        Assert.True(account.RecordBreakGlassReview(Guid.NewGuid(), Now.AddHours(5)).IsSuccess);

        var later = Now.AddDays(3);
        Assert.True(account.ReactivateBreakGlass(later, TimeSpan.FromHours(2)).IsSuccess);

        Assert.True(account.IsActive);
        Assert.Equal(later, account.BreakGlassActivatedAtUtc);
        Assert.Equal(later.AddHours(2), account.BreakGlassExpiresAtUtc);
        Assert.Null(account.BreakGlassReviewedAtUtc);
        Assert.Null(account.BreakGlassReviewedByUserId);
    }

    [Fact]
    public void Overdue_notice_only_after_the_review_window_and_once()
    {
        var account = Register(User.BreakGlassMaxLifetime).Value;

        Assert.True(account.MarkBreakGlassReviewOverdueNotified(Now.AddHours(23)).IsFailure);
        Assert.True(account.MarkBreakGlassReviewOverdueNotified(Now.AddHours(24)).IsSuccess);
        Assert.True(account.MarkBreakGlassReviewOverdueNotified(Now.AddHours(25)).IsFailure);
    }

    private static BuildingBlocks.Results.Result<User> Register(TimeSpan lifetime) =>
        User.RegisterBreakGlass("Rescue", "Account", "rescue@example.com", "hash", Now, lifetime);
}
