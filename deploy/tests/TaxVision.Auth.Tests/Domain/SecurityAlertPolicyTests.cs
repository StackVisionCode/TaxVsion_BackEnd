using TaxVision.Auth.Domain.Platform;
using TaxVision.Auth.Domain.Roles;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>SP-37: umbrales de las alertas de seguridad, editables en la consola con motivo.</summary>
public sealed class SecurityAlertPolicyTests
{
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

    private static SecurityAlertThresholds Valid() => new(8, 40, 20, 25, 15, true, false);

    [Fact]
    public void Change_applies_the_new_thresholds()
    {
        var policy = SecurityAlertPolicy.CreateDefault(Now);
        var actor = Guid.NewGuid();

        var result = policy.Change(Valid(), "Tighter limits after review", actor, Now.AddMinutes(5));

        Assert.True(result.IsSuccess);
        Assert.Equal(8, policy.FailedLoginsPerAccount);
        Assert.Equal(40, policy.FailedLoginsPerIp);
        Assert.Equal(TimeSpan.FromMinutes(20), policy.FailedLoginWindow);
        Assert.Equal(25, policy.AccessDeniedPerUser);
        Assert.Equal(TimeSpan.FromMinutes(15), policy.AccessDeniedWindow);
        Assert.False(policy.AlertOnSupportActions);
        Assert.Equal(actor, policy.UpdatedBy);
        Assert.Equal(Now.AddMinutes(5), policy.UpdatedAtUtc);
    }

    [Theory]
    [InlineData(2, 30, 15, 30, 10, "SecurityAlertPolicy.ThresholdOutOfRange")]
    [InlineData(10, 10_001, 15, 30, 10, "SecurityAlertPolicy.ThresholdOutOfRange")]
    [InlineData(10, 30, 15, 1, 10, "SecurityAlertPolicy.ThresholdOutOfRange")]
    [InlineData(10, 30, 0, 30, 10, "SecurityAlertPolicy.WindowOutOfRange")]
    [InlineData(10, 30, 1_441, 30, 10, "SecurityAlertPolicy.WindowOutOfRange")]
    [InlineData(10, 30, 15, 30, 61, "SecurityAlertPolicy.WindowOutOfRange")]
    public void Change_rejects_values_out_of_range(
        int perAccount,
        int perIp,
        int loginWindow,
        int deniedPerUser,
        int deniedWindow,
        string code
    )
    {
        var policy = SecurityAlertPolicy.CreateDefault(Now);

        var result = policy.Change(
            new SecurityAlertThresholds(perAccount, perIp, loginWindow, deniedPerUser, deniedWindow, true, true),
            "Reason long enough",
            Guid.NewGuid(),
            Now
        );

        Assert.True(result.IsFailure);
        Assert.Equal(code, result.Error.Code);
        Assert.Equal(10, policy.FailedLoginsPerAccount);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    public void Change_requires_a_reason(string? reason)
    {
        var result = SecurityAlertPolicy.CreateDefault(Now).Change(Valid(), reason, Guid.NewGuid(), Now);

        Assert.Equal(SecurityAlertPolicyErrors.ReasonRequired, result.Error);
    }

    [Fact]
    public void Threshold_alert_repeats_at_most_once_per_subject_and_window_slice()
    {
        var user = Guid.NewGuid();
        var alert = new SecurityAlertCandidate(
            SecurityAlertKind.FailedLoginsByAccount,
            Guid.NewGuid(),
            user,
            null,
            12,
            15
        );

        Assert.Equal($"user:{user:N}", alert.SubjectKey);
        Assert.Equal(alert.DedupeKey(Now), alert.DedupeKey(Now.AddMinutes(14)));
        Assert.NotEqual(alert.DedupeKey(Now), alert.DedupeKey(Now.AddMinutes(15)));
        Assert.StartsWith("failed_logins_by_account:user:", alert.DedupeKey(Now), StringComparison.Ordinal);
    }

    [Fact]
    public void Ip_alert_is_keyed_by_ip_and_fact_alert_by_its_reference()
    {
        var byIp = new SecurityAlertCandidate(SecurityAlertKind.FailedLoginsByIp, null, null, "203.0.113.9", 40, 15);
        var reference = Guid.NewGuid();
        var granted = new SecurityAlertCandidate(
            SecurityAlertKind.PrivilegedRoleGranted,
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            1,
            0,
            reference
        );

        Assert.Equal("ip:203.0.113.9", byIp.SubjectKey);
        Assert.Equal($"privileged_role_granted:{reference:N}", granted.DedupeKey(Now));
        Assert.Equal(granted.DedupeKey(Now), granted.DedupeKey(Now.AddDays(3)));
    }

    [Fact]
    public void Privileged_role_counts_only_when_it_was_not_there_before()
    {
        string[] admin = [Role.SystemEmployee, Role.SystemTenantAdmin];

        Assert.Equal([Role.SystemTenantAdmin], SecurityAlertRules.GrantedPrivilegedRoles(admin, [Role.SystemEmployee]));
        Assert.Empty(SecurityAlertRules.GrantedPrivilegedRoles(admin, [Role.SystemTenantAdmin]));
        Assert.Empty(SecurityAlertRules.GrantedPrivilegedRoles([Role.SystemEmployee], null));
        Assert.Equal(
            [Role.SystemPlatformOwner],
            SecurityAlertRules.GrantedPrivilegedRoles([Role.SystemPlatformOwner], null)
        );
    }

    [Fact]
    public void Raise_keeps_the_candidate_and_its_dedupe_key()
    {
        var reference = Guid.NewGuid();
        var candidate = new SecurityAlertCandidate(
            SecurityAlertKind.SupportActionApplied,
            Guid.NewGuid(),
            Guid.NewGuid(),
            null,
            1,
            0,
            reference,
            "MfaReset"
        );

        var alert = PlatformSecurityAlert.Raise(candidate, Now);

        Assert.Equal(SecurityAlertKind.SupportActionApplied, alert.Kind);
        Assert.Equal($"support_action_applied:{reference:N}", alert.DedupeKey);
        Assert.Equal("MfaReset", alert.Detail);
        Assert.Equal(Now, alert.DetectedAtUtc);
    }
}
