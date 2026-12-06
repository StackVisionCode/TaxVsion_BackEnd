using TaxVision.Auth.Domain.Platform;

namespace TaxVision.Auth.Tests.Domain;

/// <summary>V2-F1-L13 (DV2-11): modo del «pasa todo» con motivo, versión e historial; Enforce exige un Owner con MFA.</summary>
public sealed class PlatformAuthorizationPolicyTests
{
    private const string Reason = "Start measuring the platform bypass";
    private static readonly Guid Actor = Guid.NewGuid();
    private readonly PlatformAuthorizationPolicy _policy = PlatformAuthorizationPolicy.CreateDefault(DateTime.UtcNow);

    [Fact]
    public void Default_mode_is_enforce()
    {
        Assert.Equal(PlatformAuthorizationMode.Enforce, _policy.GlobalMode);
        Assert.Equal(1, _policy.Version);
    }

    [Fact]
    public void Enforce_requires_an_active_owner()
    {
        _policy.Change(PlatformAuthorizationMode.Legacy, null, Reason, Actor, 1, DateTime.UtcNow);
        var global = _policy.Change(PlatformAuthorizationMode.Enforce, null, Reason, Actor, 0, DateTime.UtcNow);
        var service = _policy.Change(
            PlatformAuthorizationMode.Observe,
            Services(("Customer", PlatformAuthorizationMode.Enforce)),
            Reason,
            Actor,
            0,
            DateTime.UtcNow
        );

        Assert.Equal(PlatformAuthorizationPolicyErrors.EnforceRequiresOwner.Code, global.Error.Code);
        Assert.Equal("Platform.EnforceRequiresOwner", service.Error.Code);
        Assert.Equal(PlatformAuthorizationMode.Legacy, _policy.GlobalMode);
        Assert.Equal(2, _policy.Version);
        Assert.Single(_policy.Changes);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("   ")]
    [InlineData("short")]
    public void Change_requires_reason(string? reason)
    {
        var result = _policy.Change(PlatformAuthorizationMode.Observe, null, reason, Actor, 1, DateTime.UtcNow);

        Assert.Equal("Platform.ReasonInvalid", result.Error.Code);
        Assert.Equal(PlatformAuthorizationMode.Enforce, _policy.GlobalMode);
    }

    [Fact]
    public void Change_bumps_version_and_keeps_history()
    {
        var result = _policy.Change(
            PlatformAuthorizationMode.Observe,
            Services(("Customer", PlatformAuthorizationMode.Enforce)),
            Reason,
            Actor,
            1,
            DateTime.UtcNow
        );

        Assert.True(result.IsSuccess);
        Assert.Equal(2, _policy.Version);
        Assert.Equal(PlatformAuthorizationMode.Enforce, _policy.ServiceModes["Customer"]);
        var change = Assert.Single(_policy.Changes);
        Assert.Equal(2, change.Version);
        Assert.Contains("Enforce", change.Before);
        Assert.Contains("Customer", change.After);
        Assert.Equal(Reason, change.Reason);
        Assert.Equal(Actor, _policy.ChangedByUserId);
    }

    [Fact]
    public void Same_modes_is_no_change()
    {
        var result = _policy.Change(PlatformAuthorizationMode.Enforce, null, Reason, Actor, 1, DateTime.UtcNow);

        Assert.Equal(PlatformAuthorizationPolicyErrors.NoChange.Code, result.Error.Code);
        Assert.Equal(1, _policy.Version);
    }

    [Theory]
    [InlineData("")]
    [InlineData("bad name")]
    [InlineData("Customer;drop")]
    public void Invalid_service_name_is_rejected(string service)
    {
        var result = _policy.Change(
            PlatformAuthorizationMode.Observe,
            Services((service, PlatformAuthorizationMode.Observe)),
            Reason,
            Actor,
            1,
            DateTime.UtcNow
        );

        Assert.Equal(PlatformAuthorizationPolicyErrors.InvalidService.Code, result.Error.Code);
    }

    [Fact]
    public void Undefined_mode_is_rejected()
    {
        var result = _policy.Change((PlatformAuthorizationMode)42, null, Reason, Actor, 1, DateTime.UtcNow);

        Assert.Equal(PlatformAuthorizationPolicyErrors.InvalidMode.Code, result.Error.Code);
    }

    private static Dictionary<string, PlatformAuthorizationMode> Services(
        params (string Name, PlatformAuthorizationMode Mode)[] modes
    ) => modes.ToDictionary(mode => mode.Name, mode => mode.Mode);
}
