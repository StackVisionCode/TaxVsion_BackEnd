using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Tests.Domain;

/// <summary>Estados de la conexión de External Drive: Active, Suspended, Revoked y Disconnected.</summary>
public sealed class TenantCloudConnectionStateTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 1, 10, 0, 0, DateTimeKind.Utc);

    private static TenantCloudConnection Active() =>
        TenantCloudConnection.Connect(Tenant, CloudProviderIds.Dropbox, "office@firm.com", "protected");

    [Fact]
    public void A_new_connection_is_active()
    {
        var connection = Active();

        Assert.Equal(CloudConnectionState.Active, connection.State);
        Assert.True(connection.IsActive);
        Assert.True(connection.HoldsToken);
    }

    [Fact]
    public void Suspending_keeps_the_token_and_opens_a_thirty_day_grace()
    {
        var connection = Active();

        var result = connection.Suspend(CloudConnectionStateReason.EntitlementLost, "system", Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(CloudConnectionState.Suspended, connection.State);
        Assert.Equal(CloudConnectionStateReason.EntitlementLost, connection.StateReason);
        Assert.Equal("protected", connection.ProtectedRefreshToken);
        Assert.Equal(Now.AddDays(30), connection.GraceEndsAtUtc);
        Assert.False(connection.IsActive);
        Assert.True(connection.HoldsToken);
    }

    [Fact]
    public void A_suspended_connection_never_takes_a_new_token()
    {
        var connection = Active();
        connection.Suspend(CloudConnectionStateReason.SubscriptionSuspended, "system", Now);

        connection.UpdateProtectedRefreshToken("rotated");

        Assert.Equal("protected", connection.ProtectedRefreshToken);
    }

    [Fact]
    public void Only_an_active_connection_can_be_suspended_and_only_for_a_loss_of_access()
    {
        var connection = Active();

        Assert.Equal(
            "CloudConnection.InvalidReason",
            connection.Suspend(CloudConnectionStateReason.GraceExpired, "system", Now).Error.Code
        );
        connection.Suspend(CloudConnectionStateReason.EntitlementLost, "system", Now);
        Assert.Equal(
            "CloudConnection.InvalidTransition",
            connection.Suspend(CloudConnectionStateReason.EntitlementLost, "system", Now).Error.Code
        );
    }

    [Fact]
    public void Reactivating_inside_the_grace_returns_to_active_without_a_new_authorization()
    {
        var connection = Active();
        connection.Suspend(CloudConnectionStateReason.EntitlementLost, "system", Now);

        var result = connection.Reactivate("system", Now.AddDays(29));

        Assert.True(result.IsSuccess);
        Assert.Equal(CloudConnectionState.Active, connection.State);
        Assert.Null(connection.StateReason);
        Assert.Null(connection.GraceEndsAtUtc);
        Assert.Equal("protected", connection.ProtectedRefreshToken);
    }

    [Fact]
    public void Reactivating_after_the_grace_is_refused()
    {
        var connection = Active();
        connection.Suspend(CloudConnectionStateReason.EntitlementLost, "system", Now);

        var result = connection.Reactivate("system", Now.AddDays(30));

        Assert.Equal("CloudConnection.GraceExpired", result.Error.Code);
        Assert.Equal(CloudConnectionState.Suspended, connection.State);
    }

    [Fact]
    public void An_active_connection_cannot_be_reactivated()
    {
        Assert.Equal("CloudConnection.InvalidTransition", Active().Reactivate("system", Now).Error.Code);
    }

    [Fact]
    public void Revoking_at_the_end_of_the_grace_erases_the_token()
    {
        var connection = Active();
        connection.Suspend(CloudConnectionStateReason.EntitlementLost, "system", Now);

        Assert.Equal(
            "CloudConnection.GraceNotOver",
            connection.Revoke(CloudConnectionStateReason.GraceExpired, "system", Now.AddDays(29)).Error.Code
        );
        var result = connection.Revoke(CloudConnectionStateReason.GraceExpired, "system", Now.AddDays(30));

        Assert.True(result.IsSuccess);
        Assert.Equal(CloudConnectionState.Revoked, connection.State);
        Assert.Equal(CloudConnectionStateReason.GraceExpired, connection.StateReason);
        Assert.Equal(string.Empty, connection.ProtectedRefreshToken);
        Assert.Equal(Now.AddDays(30), connection.RevokedAtUtc);
        Assert.False(connection.HoldsToken);
    }

    [Fact]
    public void A_rejected_token_revokes_an_active_connection_right_away()
    {
        var connection = Active();

        var result = connection.Revoke(CloudConnectionStateReason.ProviderRejected, "system", Now);

        Assert.True(result.IsSuccess);
        Assert.Equal(CloudConnectionState.Revoked, connection.State);
        Assert.Equal(string.Empty, connection.ProtectedRefreshToken);
    }

    [Fact]
    public void Disconnecting_works_from_any_state_with_a_token_and_records_the_user()
    {
        var user = Guid.NewGuid().ToString();
        foreach (var connection in new[] { Active(), Suspended() })
        {
            var result = connection.Disconnect(user, Now);

            Assert.True(result.IsSuccess);
            Assert.Equal(CloudConnectionState.Disconnected, connection.State);
            Assert.Equal(CloudConnectionStateReason.UserRequested, connection.StateReason);
            Assert.Equal(string.Empty, connection.ProtectedRefreshToken);
            Assert.Equal(user, result.Value.Actor);
        }
    }

    [Fact]
    public void Each_transition_returns_its_audit_entry_with_date_reason_and_actor()
    {
        var connection = Active();

        var entry = connection.Suspend(CloudConnectionStateReason.SubscriptionSuspended, "system", Now).Value;

        Assert.Equal(connection.Id, entry.ConnectionId);
        Assert.Equal(Tenant, entry.TenantId);
        Assert.Equal(CloudProviderIds.Dropbox, entry.Provider);
        Assert.Equal(CloudConnectionState.Active, entry.FromState);
        Assert.Equal(CloudConnectionState.Suspended, entry.ToState);
        Assert.Equal(CloudConnectionStateReason.SubscriptionSuspended, entry.Reason);
        Assert.Equal("system", entry.Actor);
        Assert.Equal(Now, entry.OccurredAtUtc);
    }

    [Fact]
    public void The_grace_warning_is_due_seven_days_before_and_only_once()
    {
        var connection = Suspended();

        Assert.False(connection.NeedsGraceWarning(Now.AddDays(22)));
        Assert.True(connection.NeedsGraceWarning(Now.AddDays(23)));
        connection.MarkGraceWarningSent(Now.AddDays(23));
        Assert.False(connection.NeedsGraceWarning(Now.AddDays(24)));
    }

    private static TenantCloudConnection Suspended()
    {
        var connection = Active();
        connection.Suspend(CloudConnectionStateReason.EntitlementLost, "system", Now);
        return connection;
    }
}
