using TaxVision.Mobile.Domain.Access;

namespace TaxVision.Mobile.Tests.Domain;

/// <summary>Derecho de la oficina a la app del cliente: misma regla que Auth (heredado, pérdida, gracia, revisión).</summary>
public sealed class MobileAppAccessTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Lost = new(2026, 11, 1, 12, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void Without_the_key_the_app_is_inherited_and_allowed()
    {
        var access = MobileAppAccess.Create(Tenant, Lost);

        access.ApplyEntitlement(null, 1, subscriptionGrantsAccess: true, Lost, Lost);

        Assert.Null(access.ClientMobileAccess);
        Assert.Equal(MobileAppAccessStatus.Allowed, access.Resolve(Lost.AddYears(1)).Status);
    }

    [Fact]
    public void Losing_the_app_fixes_the_event_date_and_starts_a_thirty_day_grace()
    {
        var access = Included();

        access.ApplyEntitlement(false, 2, true, Lost, Lost.AddMinutes(3));

        Assert.Equal(Lost, access.LostAtUtc);
        var state = access.Resolve(Lost.AddDays(29));
        Assert.Equal(MobileAppAccessStatus.Grace, state.Status);
        Assert.Equal(Lost.AddDays(MobileAppAccess.GraceDays), state.GraceEndsAtUtc);
        Assert.Equal(MobileAppAccessStatus.NotIncluded, access.Resolve(Lost.AddDays(30)).Status);
    }

    [Fact]
    public void An_inherited_app_that_turns_false_also_gets_the_grace()
    {
        var access = MobileAppAccess.Create(Tenant, Lost);

        access.ApplyEntitlement(false, 2, true, Lost, Lost);

        Assert.Equal(Lost, access.LostAtUtc);
        Assert.Equal(MobileAppAccessStatus.Grace, access.Resolve(Lost.AddDays(1)).Status);
    }

    // Oficina nueva (revisión 1): nunca tuvo la app, así que no hay gracia.
    [Fact]
    public void A_new_office_without_the_app_is_not_included_and_gets_no_grace()
    {
        var access = MobileAppAccess.Create(Tenant, Lost);

        access.ApplyEntitlement(false, 1, true, Lost, Lost);

        Assert.Null(access.LostAtUtc);
        Assert.Equal(MobileAppAccessStatus.NotIncluded, access.Resolve(Lost.AddDays(1)).Status);
    }

    [Fact]
    public void A_repeated_false_keeps_the_first_loss_date()
    {
        var access = Included();
        access.ApplyEntitlement(false, 2, true, Lost, Lost);

        access.ApplyEntitlement(false, 3, true, Lost.AddDays(5), Lost.AddDays(5));

        Assert.Equal(Lost, access.LostAtUtc);
    }

    [Fact]
    public void Getting_the_app_back_clears_the_loss_date()
    {
        var access = Included();
        access.ApplyEntitlement(false, 2, true, Lost, Lost);

        access.ApplyEntitlement(true, 3, true, Lost.AddDays(2), Lost.AddDays(2));

        Assert.Null(access.LostAtUtc);
        Assert.Equal(MobileAppAccessStatus.Allowed, access.Resolve(Lost.AddDays(40)).Status);
    }

    [Fact]
    public void A_key_that_disappears_goes_back_to_inherited()
    {
        var access = Included();
        access.ApplyEntitlement(false, 2, true, Lost, Lost);

        access.ApplyEntitlement(null, 3, true, Lost.AddDays(2), Lost.AddDays(2));

        Assert.Null(access.LostAtUtc);
        Assert.Equal(MobileAppAccessStatus.Allowed, access.Resolve(Lost.AddDays(40)).Status);
    }

    [Fact]
    public void An_older_revision_does_not_overwrite()
    {
        var access = Included(revision: 5);

        var applied = access.ApplyEntitlement(false, 4, true, Lost, Lost);

        Assert.False(applied);
        Assert.True(access.ClientMobileAccess);
        Assert.Null(access.LostAtUtc);
        Assert.Equal(5, access.RevisionNumber);
    }

    [Fact]
    public void A_subscription_without_access_does_not_count_as_a_loss()
    {
        var access = Included();

        access.ApplyEntitlement(false, 2, subscriptionGrantsAccess: false, Lost, Lost);

        Assert.True(access.ClientMobileAccess);
        Assert.Null(access.LostAtUtc);
        Assert.Equal(2, access.RevisionNumber);
    }

    [Fact]
    public void In_grace_only_trips_started_before_the_loss_are_recorded()
    {
        var access = Included();
        access.ApplyEntitlement(false, 2, true, Lost, Lost);
        var state = access.Resolve(Lost.AddDays(1));

        Assert.True(state.AllowsTripStartedAt(Lost.AddMinutes(-1)));
        Assert.False(state.AllowsTripStartedAt(Lost));
        Assert.True(state.AllowsReading);
        Assert.False(state.AllowsWriting);
    }

    [Fact]
    public void Outside_the_grace_nothing_is_allowed()
    {
        var access = Included();
        access.ApplyEntitlement(false, 2, true, Lost, Lost);
        var state = access.Resolve(Lost.AddDays(31));

        Assert.False(state.AllowsReading);
        Assert.False(state.AllowsTripStartedAt(Lost.AddDays(-10)));
    }

    [Fact]
    public void The_error_carries_application_state_and_grace_end()
    {
        var access = Included();
        access.ApplyEntitlement(false, 2, true, Lost, Lost);

        var error = MobileAppAccessErrors.NotIncluded(access.Resolve(Lost.AddDays(1)));

        Assert.Equal("Mobile.ApplicationAccessNotIncluded", error.Code);
        Assert.Equal("client_mobile", error.Params!["application"]);
        Assert.Equal("Grace", error.Params["state"]);
        Assert.Equal(Lost.AddDays(30), error.Params["graceEndsAtUtc"]);

        var after = MobileAppAccessErrors.NotIncluded(access.Resolve(Lost.AddDays(31)));
        Assert.Equal("NotIncluded", after.Params!["state"]);
        Assert.False(after.Params.ContainsKey("graceEndsAtUtc"));
    }

    private static MobileAppAccess Included(long revision = 1)
    {
        var access = MobileAppAccess.Create(Tenant, Lost.AddDays(-60));
        access.ApplyEntitlement(true, revision, true, Lost.AddDays(-60), Lost.AddDays(-60));
        return access;
    }
}
