using Microsoft.EntityFrameworkCore;
using TaxVision.CloudStorage.Application.Abstractions;
using TaxVision.CloudStorage.Application.Providers;
using TaxVision.CloudStorage.Domain.Providers;
using TaxVision.CloudStorage.Infrastructure.Persistence;
using TaxVision.CloudStorage.Infrastructure.Persistence.Repositories;

namespace TaxVision.CloudStorage.Tests.ExternalDrive;

/// <summary>
/// Barrido de gracias: 7 días antes se avisa una vez; el día 30 se revoca en el proveedor (si falla, igual se
/// borra el token y se registra) y se avisa. Nunca se toca un archivo en la nube externa.
/// </summary>
public sealed class CloudConnectionGraceExpiryTests
{
    private static readonly Guid Tenant = Guid.NewGuid();
    private static readonly DateTime SuspendedAt = new(2026, 12, 1, 9, 0, 0, DateTimeKind.Utc);

    [Fact]
    public async Task Day_thirty_revokes_at_the_provider_erases_the_token_and_tells_the_admins()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var connection = await SuspendedAsync(db, CloudProviderIds.OneDrive);
        var revoker = new FakeTokenRevoker();

        var notices = await Sweep(db, revoker, SuspendedAt.AddDays(30));

        Assert.Equal(CloudConnectionState.Revoked, connection.State);
        Assert.Equal(CloudConnectionStateReason.GraceExpired, connection.StateReason);
        Assert.Equal(string.Empty, connection.ProtectedRefreshToken);
        Assert.Equal([CloudProviderIds.OneDrive], revoker.Calls);
        var notice = Assert.Single(notices);
        Assert.Equal(CloudConnectionNoticeKind.Revoked, notice.Kind);
        var audit = await db.CloudConnectionAuditEntries.IgnoreQueryFilters().SingleAsync();
        Assert.Equal(CloudConnectionState.Revoked, audit.ToState);
        Assert.Equal("system", audit.Actor);
    }

    [Fact]
    public async Task A_failed_provider_revocation_still_erases_the_token_and_is_recorded()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var connection = await SuspendedAsync(db, CloudProviderIds.Dropbox);

        await Sweep(db, new FakeTokenRevoker(CloudProviderRevocationOutcome.Failed), SuspendedAt.AddDays(31));

        Assert.Equal(CloudConnectionState.Revoked, connection.State);
        Assert.Equal(string.Empty, connection.ProtectedRefreshToken);
        var audit = await db.CloudConnectionAuditEntries.IgnoreQueryFilters().SingleAsync();
        Assert.Contains("Failed", audit.Detail);
    }

    [Fact]
    public async Task Seven_days_before_the_end_the_admins_are_warned_once()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var connection = await SuspendedAsync(db, CloudProviderIds.GoogleDrive);
        var revoker = new FakeTokenRevoker();

        var first = await Sweep(db, revoker, SuspendedAt.AddDays(23));
        var second = await Sweep(db, revoker, SuspendedAt.AddDays(24));

        Assert.Equal(CloudConnectionNoticeKind.GraceEnding, Assert.Single(first).Kind);
        Assert.Empty(second);
        Assert.Equal(CloudConnectionState.Suspended, connection.State);
        Assert.Empty(revoker.Calls);
    }

    [Fact]
    public async Task Inside_the_grace_nothing_changes()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var connection = await SuspendedAsync(db, CloudProviderIds.GoogleDrive);

        var notices = await Sweep(db, new FakeTokenRevoker(), SuspendedAt.AddDays(10));

        Assert.Empty(notices);
        Assert.Equal("refresh-token", connection.ProtectedRefreshToken);
    }

    [Fact]
    public async Task The_sweep_finds_the_offices_whose_grace_is_due()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        await SuspendedAsync(db, CloudProviderIds.GoogleDrive);
        await ExternalDriveTestKit.ConnectAsync(db, Guid.NewGuid());

        var due = await new TenantCloudConnectionRepository(db).ListTenantsDueForSweepAsync(
            SuspendedAt.AddDays(23),
            CancellationToken.None
        );

        Assert.Equal([Tenant], due);
        Assert.Empty(
            await new TenantCloudConnectionRepository(db).ListTenantsDueForSweepAsync(
                SuspendedAt.AddDays(22),
                CancellationToken.None
            )
        );
    }

    [Fact]
    public async Task A_token_rejected_during_a_copy_is_told_once_by_the_sweep()
    {
        await using var db = ExternalDriveTestKit.NewDb();
        var connection = await ExternalDriveTestKit.ConnectAsync(db, Tenant, CloudProviderIds.Dropbox);
        connection.Revoke(CloudConnectionStateReason.ProviderRejected, "system", SuspendedAt);
        await db.SaveChangesAsync();

        Assert.Equal(
            [Tenant],
            await new TenantCloudConnectionRepository(db).ListTenantsDueForSweepAsync(
                SuspendedAt,
                CancellationToken.None
            )
        );
        var first = await Sweep(db, new FakeTokenRevoker(), SuspendedAt.AddMinutes(1));
        var second = await Sweep(db, new FakeTokenRevoker(), SuspendedAt.AddMinutes(2));

        Assert.Equal(CloudConnectionNoticeKind.ProviderRejected, Assert.Single(first).Kind);
        Assert.Empty(second);
        Assert.False(connection.AdminNoticePending);
    }

    private static async Task<IReadOnlyList<CloudConnectionNotice>> Sweep(
        CloudStorageDbContext db,
        ICloudProviderTokenRevoker revoker,
        DateTime nowUtc
    )
    {
        var notices = await new CloudConnectionLifecycle(
            new TenantCloudConnectionRepository(db),
            revoker
        ).SweepGraceAsync(Tenant, nowUtc, CancellationToken.None);
        await db.SaveChangesAsync();
        return notices;
    }

    private static async Task<TenantCloudConnection> SuspendedAsync(CloudStorageDbContext db, string provider)
    {
        var connection = await ExternalDriveTestKit.ConnectAsync(db, Tenant, provider);
        connection.Suspend(CloudConnectionStateReason.EntitlementLost, "system", SuspendedAt);
        await db.SaveChangesAsync();
        return connection;
    }
}
