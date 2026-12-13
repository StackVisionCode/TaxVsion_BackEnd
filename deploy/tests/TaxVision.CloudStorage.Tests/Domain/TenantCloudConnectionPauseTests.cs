using TaxVision.CloudStorage.Domain.Providers;

namespace TaxVision.CloudStorage.Tests.Domain;

/// <summary>
/// D-93: la conexión de quien deja la oficina se pausa (no copia, conserva el token) hasta que un administrador
/// decida; y una conexión de OneDrive con el permiso amplio de antes pide reconectar sin dejar de copiar.
/// </summary>
public sealed class TenantCloudConnectionPauseTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime Now = new(2026, 12, 11, 12, 0, 0, DateTimeKind.Utc);

    private static TenantCloudConnection Active(string provider = CloudProviderIds.Dropbox) =>
        TenantCloudConnection.Connect(Tenant, provider, "office@firm.com", "token", Guid.NewGuid());

    [Fact]
    public void Pausing_an_active_connection_stops_copies_and_keeps_the_token()
    {
        var connection = Active();

        var paused = connection.Pause(CloudConnectionReviewReasons.ConnectedByOffboardedUser, "system", Now);

        Assert.True(paused.IsSuccess);
        Assert.Equal(CloudConnectionState.Paused, connection.State);
        Assert.Equal(CloudConnectionStateReason.ConnectorLeft, connection.StateReason);
        Assert.False(connection.IsActive);
        Assert.True(connection.HoldsToken);
        Assert.Equal("token", connection.ProtectedRefreshToken);
        Assert.True(connection.NeedsReview);
    }

    [Fact]
    public void An_admin_can_resume_a_connection_set_up_by_someone_who_left()
    {
        var connection = Active();
        connection.Pause(CloudConnectionReviewReasons.ConnectedByOffboardedUser, "system", Now);

        var resumed = connection.Resume("admin", Now.AddHours(1));

        Assert.True(resumed.IsSuccess);
        Assert.Equal(CloudConnectionState.Active, connection.State);
        Assert.False(connection.NeedsReview);
        Assert.Equal(CloudConnectionStateReason.ResumedByOffice, resumed.Value.Reason);
    }

    [Theory]
    [InlineData(CloudConnectionReviewReasons.AccountOfOffboardedUser)]
    [InlineData(CloudConnectionReviewReasons.AccountOfDeactivatedUser)]
    public void The_personal_account_of_someone_who_left_cannot_be_resumed(string reason)
    {
        var connection = Active();
        connection.Pause(reason, "system", Now);

        var resumed = connection.Resume("admin", Now.AddHours(1));

        Assert.True(resumed.IsFailure);
        Assert.Equal(CloudConnectionState.Paused, connection.State);
    }

    [Fact]
    public void Only_a_paused_connection_can_be_resumed()
    {
        Assert.True(Active().Resume("admin", Now).IsFailure);
    }

    [Fact]
    public void A_legacy_onedrive_connection_requires_reconnecting_but_keeps_copying()
    {
        var legacy = Active(CloudProviderIds.OneDrive);
        var current = TenantCloudConnection.Connect(
            Tenant,
            CloudProviderIds.OneDrive,
            "office@firm.com",
            "token",
            Guid.NewGuid(),
            CloudProviderScopes.OneDrive
        );

        Assert.True(legacy.RequiresReconnect);
        Assert.True(legacy.IsActive);
        Assert.Equal(CloudProviderScopes.LegacyOneDrive, legacy.RefreshScopes);
        Assert.False(current.RequiresReconnect);
        Assert.Equal(CloudProviderScopes.OneDrive, current.RefreshScopes);
        Assert.False(Active(CloudProviderIds.GoogleDrive).RequiresReconnect);
        Assert.False(Active(CloudProviderIds.Dropbox).RequiresReconnect);
    }

    [Fact]
    public void The_reconnect_notice_is_sent_once()
    {
        var legacy = Active(CloudProviderIds.OneDrive);
        Assert.True(legacy.NeedsReconnectNotice);

        legacy.MarkReconnectNoticeSent(Now);

        Assert.False(legacy.NeedsReconnectNotice);
        Assert.True(legacy.RequiresReconnect);
    }

    [Fact]
    public void Onedrive_now_asks_only_for_its_app_folder()
    {
        var scopes = CloudProviderScopes.OneDrive.Split(' ');

        Assert.Contains("Files.ReadWrite.AppFolder", scopes);
        Assert.DoesNotContain("Files.ReadWrite", scopes);
    }
}
